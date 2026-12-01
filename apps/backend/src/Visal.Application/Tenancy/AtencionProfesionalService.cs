using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tenancy;

// Ola 4c (P0): contexto corto por operacion (using var db = dbFactory.Create();) en vez del IApplicationDbContext scoped.
public sealed class AtencionProfesionalService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IConfiguracionClinicaService clinica) : IAtencionProfesionalService
{
    /// <summary>Proyeccion liviana de HistoriaClinica para elegir la mas reciente por
    /// paciente sin transferir el jsonb ValoresJson (que aqui no se usa).</summary>
    private sealed record HcLite(Guid Id, Guid PacienteId, DateTimeOffset? FechaCierre, DateTimeOffset? FechaApertura);

    public async Task<IReadOnlyList<MiServicioAsignadoDto>> GetMisServiciosAsync(Guid platformUserId, bool incluirCompletados = true, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Datos del usuario logueado: nivel de tenant (Owner/Advisor) + Rol con permisos.
        var tu = await db.TenantUsers.AsNoTracking()
            .FirstOrDefaultAsync(u => u.PlatformUserId == platformUserId, ct);
        if (tu is null) { return Array.Empty<MiServicioAsignadoDto>(); }

        // Admin = TenantRole.Owner o Rol.Nombre en {"Administrador","Profesional Administrativo"}.
        // Los admin ven TODOS los turnos del tenant (vista supervisora); los demas
        // (especialistas de campo) ven solo lo coordinado a su propio profesional vinculado.
        // "Profesional Administrativo" es un rol operativo: el usuario tiene profesional_id
        // (lo usa como firmante en HC) pero necesita ver todo, no solo lo suyo.
        var rolNombre = tu.RolId is Guid rolId
            ? await db.Roles.AsNoTracking().Where(r => r.Id == rolId).Select(r => r.Nombre).FirstOrDefaultAsync(ct)
            : null;
        var esAdmin = tu.TenantRole == TenantRole.Owner
                    || string.Equals(rolNombre, "Administrador", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(rolNombre, "Profesional Administrativo", StringComparison.OrdinalIgnoreCase);

        // Construimos la query base (filtrada por tenant via el global filter de EF).
        var turnosQ = db.AsignacionTurnos.AsNoTracking().AsQueryable();
        // Turnos anulados por un cierre de periodo: sesiones pendientes que ya no se atienden.
        turnosQ = turnosQ.Where(t => t.CierrePeriodoId == null);
        if (!esAdmin)
        {
            // Especialista: solo sus propios turnos. Sin profesional vinculado -> grid vacio.
            if (tu.ProfesionalId is not Guid profId) { return Array.Empty<MiServicioAsignadoDto>(); }
            turnosQ = turnosQ.Where(t => t.ProfesionalId == profId);
        }

        // Tiebreaker Id: en seeds masivos varios turnos comparten CreatedAt al
        // microsegundo (mismo INSERT). Sin este ThenBy el orden es no-determinista
        // y el nGlobal calculado aqui difiere del que calcula AtencionOrdenService
        // al validar apertura → UI muestra "Sesion #1" y backend cree que es "#2".
        // UUID v7 codifica timestamp en la parte alta: ordenar por Id respeta el
        // orden real de insercion aunque el CreatedAt este pisado al mismo instante.
        var turnos = await turnosQ.OrderBy(t => t.CreatedAt).ThenBy(t => t.Id).ToListAsync(ct);
        if (turnos.Count == 0) { return Array.Empty<MiServicioAsignadoDto>(); }

        var turnoIds = turnos.Select(t => t.Id).ToList();
        var asigIds = turnos.Select(t => t.AsignacionId).Distinct().ToList();

        // Asignaciones madre + pacientes para enriquecer cada fila.
        var asigs = await db.Asignaciones.AsNoTracking()
            .Where(a => asigIds.Contains(a.Id))
            .ToListAsync(ct);
        var asigDict = asigs.ToDictionary(a => a.Id);
        // Consecutivo publico AS-000045 POR SERVICIO (asignacion.Consecutivo), para
        // mostrar/buscar por el codigo legible. Cada servicio tiene el suyo (el lote ya
        // no es la fuente del numero).
        long? ConsecutivoAsignacionDe(Guid asigId)
            => asigDict.TryGetValue(asigId, out var aa) ? (long?)aa.Consecutivo : null;

        // Formato de HC configurado por servicio: el snapshot Asignacion.FormatoHistoria
        // deberia venir copiado de ServicioContrato.Historia al crear la asignacion,
        // pero hay asignaciones cuyo snapshot quedo VACIO (creadas antes de configurar
        // el formato, o por un flujo que no lo copio). En esos casos caemos al valor
        // VIVO del ServicioContrato (misma fuente que el snapshot deberia tener), para
        // que la parrilla muestre —y el modal fuerce— el formato realmente configurado
        // en vez de "(sin formato)". Asignacion.ServicioId (string) guarda el Guid del
        // ServicioContrato.
        var servicioIdsSinFmt = asigs
            .Where(a => string.IsNullOrWhiteSpace(a.FormatoHistoria) && !string.IsNullOrWhiteSpace(a.ServicioId))
            .Select(a => a.ServicioId)
            .Distinct()
            .ToList();
        var historiaPorServicioContrato = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (servicioIdsSinFmt.Count > 0)
        {
            var guids = servicioIdsSinFmt
                .Select(s => Guid.TryParse(s, out var g) ? (Guid?)g : null)
                .Where(g => g.HasValue).Select(g => g!.Value).ToList();
            if (guids.Count > 0)
            {
                var scs = await db.ServiciosContrato.AsNoTracking()
                    .Where(sc => guids.Contains(sc.Id) && sc.Historia != null && sc.Historia != "")
                    .Select(sc => new { sc.Id, sc.Historia })
                    .ToListAsync(ct);
                foreach (var sc in scs) { historiaPorServicioContrato[sc.Id.ToString()] = sc.Historia!; }
            }
        }
        // Formato base de una asignacion: snapshot si lo tiene; si no, el vivo del ServicioContrato.
        string? FormatoBaseDe(Asignacion a) =>
            !string.IsNullOrWhiteSpace(a.FormatoHistoria)
                ? a.FormatoHistoria
                : (a.ServicioId != null && historiaPorServicioContrato.TryGetValue(a.ServicioId, out var hv) ? hv : null);

        // CUPS del servicio asignado (columna "CUPS"): el snapshot Asignacion.CodigoRips ya es
        // el codigo base sin sufijo d/f. Asignaciones legacy sin snapshot -> en vivo del
        // ServicioContrato.CodigoServicio (mismo criterio que RdaConsultaBuilderService).
        var guidsSinCups = asigs
            .Where(a => string.IsNullOrWhiteSpace(a.CodigoRips) && !string.IsNullOrWhiteSpace(a.ServicioId))
            .Select(a => Guid.TryParse(a.ServicioId, out var g) ? (Guid?)g : null)
            .Where(g => g.HasValue).Select(g => g!.Value)
            .Distinct()
            .ToList();
        var codigoPorServicioContrato = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (guidsSinCups.Count > 0)
        {
            var scsCod = await db.ServiciosContrato.AsNoTracking()
                .Where(sc => guidsSinCups.Contains(sc.Id) && sc.CodigoServicio != null && sc.CodigoServicio != "")
                .Select(sc => new { sc.Id, sc.CodigoServicio })
                .ToListAsync(ct);
            foreach (var sc in scsCod) { codigoPorServicioContrato[sc.Id.ToString()] = sc.CodigoServicio!; }
        }
        string? CupsDe(Asignacion a) => ServicioCodigo.Base(
            !string.IsNullOrWhiteSpace(a.CodigoRips)
                ? a.CodigoRips
                : (a.ServicioId != null && codigoPorServicioContrato.TryGetValue(a.ServicioId, out var cv) ? cv : null));

        var pacIds = asigs.Select(a => a.PacienteId).Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking()
            .Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NumeroDocumento, p.NombreCompleto, p.TipoDocumento })
            .ToDictionaryAsync(p => p.Id, p => p, ct);

        // Profesionales asignados a los turnos (Id -> Nombre). Solo los turnos con
        // ProfesionalId asignado (los pendientes en Coordinacion vienen con null).
        var profIds = turnos.Where(t => t.ProfesionalId != Guid.Empty).Select(t => t.ProfesionalId).Distinct().ToList();
        var profs = profIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await db.Profesionales.AsNoTracking()
                .Where(p => profIds.Contains(p.Id))
                .Select(p => new { p.Id, p.PrimerNombre, p.PrimerApellido })
                .ToListAsync(ct))
                .ToDictionary(p => p.Id, p => ((p.PrimerNombre ?? "") + " " + (p.PrimerApellido ?? "")).Trim());

        // Nombre del paquete (por Codigo) para las asignaciones que nacieron de aplicar
        // un paquete. Codigo esta denormalizado en Asignacion.PaqueteCodigo; el Nombre
        // vive solo en la entidad Paquete asi que se resuelve con un JOIN por codigo.
        var paqueteCodigos = asigs.Where(a => a.PaqueteCodigo != null).Select(a => a.PaqueteCodigo!).Distinct().ToList();
        var paqueteNombres = paqueteCodigos.Count == 0
            ? new Dictionary<string, string>()
            : (await db.Paquetes.AsNoTracking()
                .Where(p => paqueteCodigos.Contains(p.Codigo))
                .Select(p => new { p.Codigo, p.Nombre })
                .ToListAsync(ct))
                .GroupBy(p => p.Codigo)
                .ToDictionary(g => g.Key, g => g.First().Nombre);

        // Sesiones ya registradas.
        var sesiones = await db.AsignacionTurnoSesiones.AsNoTracking()
            .Where(s => turnoIds.Contains(s.AsignacionTurnoId))
            .ToListAsync(ct);
        var sesionesDict = sesiones
            .GroupBy(s => s.AsignacionTurnoId)
            // Tolerante a una sesion duplicada (mismo turno + mismo numero): antes del indice unico
            // ux_asignacion_turno_sesiones_turno_no una carrera podia crear dos filas y la pantalla
            // reventaba con "An item with the same key has already been added". Se queda con la
            // completada y, a igualdad, con la mas antigua.
            .ToDictionary(g => g.Key, g => g
                .GroupBy(x => x.SessionNo)
                .ToDictionary(k => k.Key, k => k.OrderByDescending(x => x.Completado).ThenBy(x => x.CreatedAt).First()));

        // Hora de cierre de la HC vinculada a cada sesion (via el pivote
        // AsignacionTurnoSesionHc). Se muestra en la columna "Hora Cierre" de
        // la parrilla como HH:mm. Solo cuando la HC ya esta Cerrada; HCs
        // Abiertas o Inactivas quedan sin hora.
        var sesionIds = sesiones.Select(s => s.Id).ToList();
        var horaCierrePorSesion = sesionIds.Count == 0
            ? new Dictionary<Guid, DateTimeOffset>()
            : (await (
                from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
                join h in db.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
                where sesionIds.Contains(p.SesionId) && h.FechaCierre != null
                select new { p.SesionId, h.FechaCierre })
                .ToListAsync(ct))
                .GroupBy(x => x.SesionId)
                .ToDictionary(g => g.Key, g => g.Max(x => x.FechaCierre!.Value));

        // ── Oportunidad de atencion: limites de tiempo por tipo de servicio ──────────
        // Catalogo de limites configurados en /config/tipos-servicio (dias para la 1a
        // sesion desde la coordinacion; horas para las siguientes desde la ultima
        // atencion). Solo cargamos los tipos que tienen algun limite.
        var limitesPorTipo = (await db.CatalogosTipoServicio.AsNoTracking()
            .Where(c => c.LimiteDiasPrimeraSesion != null || c.LimiteHorasSesionesSiguientes != null)
            .Select(c => new { c.Codigo, c.LimiteDiasPrimeraSesion, c.LimiteHorasSesionesSiguientes })
            .ToListAsync(ct))
            .GroupBy(c => c.Codigo.ToUpperInvariant())
            .ToDictionary(
                g => g.Key,
                g => (Dias: g.First().LimiteDiasPrimeraSesion, Horas: g.First().LimiteHorasSesionesSiguientes));

        // Fechas de atencion ya registradas por asignacion (para medir las HORAS entre
        // sesiones). Preferimos la hora de cierre de la HC (precisa); si no, la fecha de
        // atencion a medianoche local. Listas ordenadas asc por asignacion.
        var localOffset = DateTimeOffset.Now.Offset;
        DateTimeOffset FechaAMomento(DateOnly d) => new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), localOffset);
        var turnoAAsig = turnos.ToDictionary(t => t.Id, t => t.AsignacionId);
        var atencionesPorAsig = new Dictionary<Guid, List<DateTimeOffset>>();
        if (limitesPorTipo.Count > 0)
        {
            foreach (var se in sesiones)
            {
                if (!turnoAAsig.TryGetValue(se.AsignacionTurnoId, out var aid)) { continue; }
                var when = horaCierrePorSesion.TryGetValue(se.Id, out var hcc) ? hcc : FechaAMomento(se.FechaAtencion);
                if (!atencionesPorAsig.TryGetValue(aid, out var lst)) { lst = atencionesPorAsig[aid] = new List<DateTimeOffset>(); }
                lst.Add(when);
            }
            foreach (var lst in atencionesPorAsig.Values) { lst.Sort(); }
        }

        // Ids de las HC vinculadas a cada sesion (via el mismo pivote, pero sin
        // filtrar por FechaCierre: sirve tambien para HCs Abiertas). Solo se usa
        // para permitir BUSCAR por "id de historia medica" en la parrilla de
        // Atencion. Se une por espacio; el filtro del front hace Contains.
        var hcIdsPorSesion = sesionIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await db.AsignacionTurnoSesionHcs.AsNoTracking()
                .Where(p => sesionIds.Contains(p.SesionId))
                .Select(p => new { p.SesionId, p.HistoriaClinicaId })
                .ToListAsync(ct))
                .GroupBy(x => x.SesionId)
                .ToDictionary(
                    g => g.Key,
                    g => string.Join(" ", g.Select(x => x.HistoriaClinicaId.ToString())));

        // Formato EJECUTADO por sesion: el codigo del FormDefinition de la HC que
        // realmente se creo/vinculo a la sesion (via el pivote). A diferencia del
        // formato "efectivo" que se calcula desde la config actual, este refleja lo
        // que quedo guardado — util para detectar cuando la config del servicio cambio
        // despues de ejecutada la atencion. Si hay varias HC por sesion, tomamos la
        // mas reciente por apertura (ignorando Inactivas).
        var formatoEjecutadoPorSesion = sesionIds.Count == 0
            ? new Dictionary<Guid, string>()
            : (await (
                from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
                join h in db.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
                join f in db.FormDefinitions.AsNoTracking() on h.FormDefinitionId equals f.Id
                where sesionIds.Contains(p.SesionId) && h.Estado != HistoriaClinicaEstado.Inactiva
                select new { p.SesionId, f.Codigo, h.FechaApertura })
                .ToListAsync(ct))
                .GroupBy(x => x.SesionId)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderByDescending(x => x.FechaApertura).First().Codigo);

        // Capa 08 Ola 3 — Chip de revision por fila del grid.
        // Para cada paciente traemos la HC MAS RECIENTE (Abierta o Cerrada) y su
        // revision viva (si existe). El chip resume el estado del ciclo — util
        // para que el profesional vea de un vistazo cuales HCs suyas ya fueron
        // aprobadas/rechazadas por el revisor. Terminales (ArchivadaOk/Inactivada)
        // se dejan pasar tambien para que el rojo/verde/negro se refleje incluso
        // despues de archivar.
        // Proyeccion liviana: solo Id/Paciente/fechas. NO traer la entidad completa —
        // HistoriaClinica.ValoresJson es un jsonb grande que aqui nunca se usa (solo se
        // elige la HC mas reciente por paciente y se cruza con su revision). Transferir
        // ValoresJson de todas las HCs era el costo dominante en la carga de Atencion.
        var hcsPacientes = pacIds.Count == 0
            ? new List<HcLite>()
            : await db.HistoriasClinicas.AsNoTracking()
                .Where(h => pacIds.Contains(h.PacienteId)
                            && h.Estado != HistoriaClinicaEstado.Inactiva)
                .Select(h => new HcLite(h.Id, h.PacienteId, h.FechaCierre, h.FechaApertura))
                .ToListAsync(ct);
        // Escogemos la HC mas reciente por paciente (por FechaCierre o FechaApertura como fallback).
        var hcMasRecientePorPaciente = hcsPacientes
            .GroupBy(h => h.PacienteId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(h => h.FechaCierre ?? h.FechaApertura).First());
        var hcIds = hcMasRecientePorPaciente.Values.Select(h => h.Id).ToList();

        var revisionesDic = hcIds.Count == 0
            ? new Dictionary<Guid, RevisionClinica>()
            : (await db.RevisionesClinica.AsNoTracking()
                .Where(r => hcIds.Contains(r.HistoriaClinicaId))
                .ToListAsync(ct))
                .ToDictionary(r => r.HistoriaClinicaId);

        // Ultimo motivo de rechazo por revision — solo poblado si estado es Rechazada.
        var revisionesRechazadas = revisionesDic.Values
            .Where(r => r.EstadoAgregado == RevisionEstadoAgregado.Rechazada)
            .Select(r => r.Id)
            .ToList();
        var motivosDic = revisionesRechazadas.Count == 0
            ? new Dictionary<Guid, string?>()
            : (await db.RevisionClinicaEventos.AsNoTracking()
                .Where(e => revisionesRechazadas.Contains(e.RevisionClinicaId)
                            && e.Tipo == RevisionTipoEvento.Rechazado)
                .GroupBy(e => e.RevisionClinicaId)
                .Select(g => new
                {
                    Rid = g.Key,
                    Motivo = g.OrderByDescending(x => x.OcurridoEn).First().Motivo
                })
                .ToListAsync(ct))
                .ToDictionary(x => x.Rid, x => x.Motivo);

        // Orden corrido para la columna "Orden" del grid, ordenado por created_at de la asignacion madre.
        var ordenMap = asigs
            .OrderByDescending(a => a.CreatedAt)
            .Select((a, idx) => new { a.Id, Orden = idx + 1 })
            .ToDictionary(x => x.Id, x => x.Orden);

        // Total de sesiones por asignacion = suma(Cantidad) de todos sus turnos.
        // Se muestra al lado del NumeroSesionMostrar como "sesion 1 / 3".
        var totalPorAsignacion = turnos
            .GroupBy(t => t.AsignacionId)
            .ToDictionary(g => g.Key, g => g.Sum(t => t.Cantidad));

        // Modo terapia: si el formato de HC del servicio define FormatoEvolucionCodigo,
        // la 2da sesion en adelante (nGlobal >= 2) usa ese formato de evolucion (corto)
        // en vez del HC completo. Sigue siendo una HistoriaClinica por debajo, asi que
        // facturacion / candado de orden / Completado / revision quedan intactos.
        var formatosHc = asigs
            .Select(a => FormatoBaseDe(a))
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var evolucionPorFormato = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Puente entre asignaciones: codigo base -> meses que el puente sigue abierto
        // despues de la ultima atencion. Null/0 = sin puente (cada asignacion reinicia base).
        var mesesPuentePorFormato = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (formatosHc.Count > 0)
        {
            var defs = await db.FormDefinitions.AsNoTracking()
                .Where(f => f.FormatoEvolucionCodigo != null
                            && (formatosHc.Contains(f.Codigo)
                                || (f.CodigoSecundario != null && formatosHc.Contains(f.CodigoSecundario))))
                .Select(f => new { f.Codigo, f.CodigoSecundario, f.FormatoEvolucionCodigo, f.MesesPuente })
                .ToListAsync(ct);
            foreach (var d in defs)
            {
                if (!string.IsNullOrWhiteSpace(d.Codigo)) { evolucionPorFormato[d.Codigo] = d.FormatoEvolucionCodigo!; }
                if (!string.IsNullOrWhiteSpace(d.CodigoSecundario)) { evolucionPorFormato[d.CodigoSecundario!] = d.FormatoEvolucionCodigo!; }
                if (d.MesesPuente is int mp && mp > 0)
                {
                    if (!string.IsNullOrWhiteSpace(d.Codigo)) { mesesPuentePorFormato[d.Codigo] = mp; }
                    if (!string.IsNullOrWhiteSpace(d.CodigoSecundario)) { mesesPuentePorFormato[d.CodigoSecundario!] = mp; }
                }
            }
        }

        // ── Puente por meses (modo terapia que trasciende asignaciones) ──────────
        // Para los formatos base que declaran MesesPuente, resolvemos la ULTIMA fecha
        // de atencion del paciente+profesional en esa terapia (HCs cuyo FormDefinition es
        // el base O su formato de evolucion). Si una asignacion NUEVA arranca (sesion 1)
        // dentro de la ventana deslizante desde esa ultima atencion, su sesion 1 tambien
        // se sirve con el formato de evolucion (sigue el puente) en vez de abrir base.
        // El puente es por PROFESIONAL EXACTO: si atiende otro profesional, no hereda el
        // hilo del colega y arranca en formato base (cada profesional su propia historia).
        // Clave: (PacienteId, codigo base, ProfesionalId). Valor: ultima fecha_atencion.
        // Las HCs con profesional_id NULL (data legacy) no abren puente (lado seguro: base).
        var ultimaAtencionPorPacienteFormato = new Dictionary<(Guid, string, Guid), DateTimeOffset>();
        if (mesesPuentePorFormato.Count > 0 && pacIds.Count > 0)
        {
            // Codigos de la(s) terapia(s) con puente: base + su evolucion.
            var codigosTerapia = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var baseCod in mesesPuentePorFormato.Keys)
            {
                codigosTerapia.Add(baseCod);
                if (evolucionPorFormato.TryGetValue(baseCod, out var evo) && !string.IsNullOrWhiteSpace(evo))
                {
                    codigosTerapia.Add(evo);
                }
            }
            // Resolver esos codigos -> FormDefinitionId, y mapear cada def al codigo BASE
            // de su terapia (un def base mapea a si mismo; un def de evolucion mapea al
            // base cuyo FormatoEvolucionCodigo lo apunta).
            var defsTerapia = await db.FormDefinitions.AsNoTracking()
                .Where(f => codigosTerapia.Contains(f.Codigo)
                            || (f.CodigoSecundario != null && codigosTerapia.Contains(f.CodigoSecundario)))
                .Select(f => new { f.Id, f.Codigo, f.CodigoSecundario })
                .ToListAsync(ct);
            // evoCod -> baseCod (invertir evolucionPorFormato solo para las bases con puente).
            var evoABase = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var baseCod in mesesPuentePorFormato.Keys)
            {
                if (evolucionPorFormato.TryGetValue(baseCod, out var evo) && !string.IsNullOrWhiteSpace(evo))
                {
                    evoABase[evo] = baseCod;
                }
            }
            var defIdABase = new Dictionary<Guid, string>();
            // Defs que SON el formato base de su terapia (no la evolucion). El formato base es
            // exclusivo de la terapia, asi que esas HCs siempre cuentan para el puente.
            var defEsBase = new HashSet<Guid>();
            foreach (var d in defsTerapia)
            {
                string? baseCod = null;
                if (!string.IsNullOrWhiteSpace(d.Codigo) && mesesPuentePorFormato.ContainsKey(d.Codigo)) { baseCod = d.Codigo; defEsBase.Add(d.Id); }
                else if (!string.IsNullOrWhiteSpace(d.CodigoSecundario) && mesesPuentePorFormato.ContainsKey(d.CodigoSecundario!)) { baseCod = d.CodigoSecundario; defEsBase.Add(d.Id); }
                else if (!string.IsNullOrWhiteSpace(d.Codigo) && evoABase.TryGetValue(d.Codigo, out var b1)) { baseCod = b1; }
                else if (!string.IsNullOrWhiteSpace(d.CodigoSecundario) && evoABase.TryGetValue(d.CodigoSecundario!, out var b2)) { baseCod = b2; }
                if (baseCod != null) { defIdABase[d.Id] = baseCod; }
            }
            if (defIdABase.Count > 0)
            {
                var defIds = defIdABase.Keys.ToList();
                var atenciones = await db.HistoriasClinicas.AsNoTracking()
                    .Where(h => pacIds.Contains(h.PacienteId)
                                && defIds.Contains(h.FormDefinitionId)
                                && h.Estado != HistoriaClinicaEstado.Inactiva
                                && h.FechaAtencion != null
                                && h.ProfesionalId != null)
                    .Select(h => new { h.Id, h.PacienteId, h.FormDefinitionId, h.FechaAtencion, h.ProfesionalId })
                    .ToListAsync(ct);

                // Opcion A (puente solo por la MISMA terapia): una HC en formato de EVOLUCION
                // puede haber sido generada por OTRO servicio que usa ese formato directamente
                // (ej. "Limpieza y cuidados de traqueostomia" configurado con PP-FO-85_R, que es
                // la evolucion de la terapia respiratoria HC-FO-14). Esa nota NO es una atencion
                // de la terapia: si contara, la sesion 1 de la terapia saltaria a evolucion sin
                // valoracion inicial. Por eso, para las HCs de evolucion se mira el formato base
                // de la(s) asignacion(es) a la(s) que estan vinculadas (pivote sesion->turno->
                // asignacion). Las HCs sin vinculo (huerfanas/legacy) conservan el
                // comportamiento anterior y si cuentan.
                var hcEvoIds = atenciones.Where(x => !defEsBase.Contains(x.FormDefinitionId)).Select(x => x.Id).Distinct().ToList();
                var basesPorHc = new Dictionary<Guid, HashSet<string>>();
                if (hcEvoIds.Count > 0)
                {
                    var vinculos = await (
                        from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
                        join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
                        join t2 in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t2.Id
                        join a2 in db.Asignaciones.AsNoTracking() on t2.AsignacionId equals a2.Id
                        where hcEvoIds.Contains(p.HistoriaClinicaId)
                        select new { p.HistoriaClinicaId, a2.FormatoHistoria, a2.ServicioId })
                        .ToListAsync(ct);
                    // Base de la asignacion vinculada: snapshot; si esta vacio, el vivo del ServicioContrato.
                    var scIdsSinSnap = vinculos
                        .Where(v => string.IsNullOrWhiteSpace(v.FormatoHistoria))
                        .Select(v => Guid.TryParse(v.ServicioId, out var g) ? (Guid?)g : null)
                        .Where(g => g.HasValue).Select(g => g!.Value).Distinct().ToList();
                    var historiaVivaPorSc = scIdsSinSnap.Count == 0
                        ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                        : (await db.ServiciosContrato.AsNoTracking()
                                .Where(sc => scIdsSinSnap.Contains(sc.Id) && sc.Historia != null && sc.Historia != "")
                                .Select(sc => new { sc.Id, sc.Historia })
                                .ToListAsync(ct))
                            .ToDictionary(x => x.Id.ToString(), x => x.Historia!, StringComparer.OrdinalIgnoreCase);
                    foreach (var v in vinculos)
                    {
                        var baseAsig = !string.IsNullOrWhiteSpace(v.FormatoHistoria)
                            ? v.FormatoHistoria!.Trim()
                            : (v.ServicioId != null && historiaVivaPorSc.TryGetValue(v.ServicioId, out var hv2) ? hv2.Trim() : "");
                        if (!basesPorHc.TryGetValue(v.HistoriaClinicaId, out var set))
                        {
                            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            basesPorHc[v.HistoriaClinicaId] = set;
                        }
                        set.Add(baseAsig);
                    }
                }

                foreach (var at in atenciones)
                {
                    if (!defIdABase.TryGetValue(at.FormDefinitionId, out var baseCod)) { continue; }
                    // Evolucion vinculada SOLO a asignaciones de otro formato base -> no es de
                    // esta terapia; no abre ni mantiene el puente.
                    if (!defEsBase.Contains(at.FormDefinitionId)
                        && basesPorHc.TryGetValue(at.Id, out var basesHc)
                        && !basesHc.Contains(baseCod))
                    {
                        continue;
                    }
                    var key = (at.PacienteId, baseCod, at.ProfesionalId!.Value);
                    var fecha = at.FechaAtencion!.Value;
                    if (!ultimaAtencionPorPacienteFormato.TryGetValue(key, out var prev) || fecha > prev)
                    {
                        ultimaAtencionPorPacienteFormato[key] = fecha;
                    }
                }
            }
        }

        // Nombre legible del formato que el sistema SERVIRIA al abrir el modal de HC.
        // Se resuelve SOLO contra formularios ACTIVOS (mismo criterio que el modal en
        // HistoriasClinicasModulo), por Codigo o CodigoSecundario. Cubre tanto los
        // formatos base (formatosHc) como los de evolucion (valores de evolucionPorFormato):
        // si un codigo configurado no aparece aqui, es que NO resuelve a un formato
        // activo y la UI debe avisarlo ("no cargara ningun formato").
        var codigosParaNombre = new HashSet<string>(formatosHc, StringComparer.OrdinalIgnoreCase);
        foreach (var evo in evolucionPorFormato.Values) { codigosParaNombre.Add(evo); }
        var nombrePorFormato = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (codigosParaNombre.Count > 0)
        {
            var defsN = await db.FormDefinitions.AsNoTracking()
                .Where(f => f.Activo
                            && (codigosParaNombre.Contains(f.Codigo)
                                || (f.CodigoSecundario != null && codigosParaNombre.Contains(f.CodigoSecundario))))
                .Select(f => new { f.Codigo, f.CodigoSecundario, f.Nombre })
                .ToListAsync(ct);
            foreach (var d in defsN)
            {
                if (!string.IsNullOrWhiteSpace(d.Codigo)) { nombrePorFormato[d.Codigo] = d.Nombre; }
                if (!string.IsNullOrWhiteSpace(d.CodigoSecundario)) { nombrePorFormato[d.CodigoSecundario!] = d.Nombre; }
            }
        }

        // Contador GLOBAL de sesion por asignacion — incrementa a medida que
        // recorremos los turnos ordenados por CreatedAt asc. Cada fila expandida
        // (n=1..Cantidad) toma el siguiente numero. Esto corrige el bug de que 2
        // turnos con Cantidad=1 mostraban ambos SessionNo=1 (cada uno era la
        // sesion #1 de SU turno pero no de la asignacion completa).
        var contadorPorAsignacion = new Dictionary<Guid, int>();

        // Indice de sesion POR HILO (asignacion + profesional) para decidir base vs
        // evolucion. A diferencia de NumeroSesion —global por asignacion, rigido, que
        // se usa para el DISPLAY "Sesion N"— este indice REINICIA por profesional: en
        // asignaciones multi-profesional cada profesional tiene su propia "sesion 1" =
        // base, y las siguientes del mismo profesional son evolucion. Robustez ante
        // numero_sesion NULL: se ordena por (NumeroSesion ?? +inf, CreatedAt, Id) y se
        // numeran consecutivos los slots (turno, n). Esto corrige el bug de que una
        // sesion que debia ser >=2 se evaluaba como "sesion 1" (abria 2da base en el hilo).
        var indiceHiloPorSlot = new Dictionary<(Guid, int), int>();
        foreach (var grupo in turnos.GroupBy(t => (t.AsignacionId, t.ProfesionalId)))
        {
            var ordenados = grupo
                .OrderBy(t => t.NumeroSesion ?? int.MaxValue)
                .ThenBy(t => t.CreatedAt)
                .ThenBy(t => t.Id)
                .ToList();
            int idxHilo = 0;
            foreach (var t in ordenados)
            {
                for (int n = 1; n <= t.Cantidad; n++)
                {
                    idxHilo++;
                    indiceHiloPorSlot[(t.Id, n)] = idxHilo;
                }
            }
        }

        var result = new List<MiServicioAsignadoDto>();
        foreach (var t in turnos)
        {
            if (!asigDict.TryGetValue(t.AsignacionId, out var a)) { continue; }
            pacs.TryGetValue(a.PacienteId, out var p);
            var sesionesT = sesionesDict.TryGetValue(t.Id, out var dict) ? dict : new Dictionary<int, AsignacionTurnoSesion>();
            var totalAsig = totalPorAsignacion.TryGetValue(t.AsignacionId, out var tot) ? tot : t.Cantidad;

            for (int n = 1; n <= t.Cantidad; n++)
            {
                var sesion = sesionesT.TryGetValue(n, out var s) ? s : null;
                // Nueva semantica (Ola 1): Completado se lee del flag denormalizado
                // que HistoriaClinicaService mantiene sincronizado con el pivote
                // AsignacionTurnoSesionHc (true sii al menos una HC vinculada esta
                // en estado Cerrada). Si aun no existe la fila AsignacionTurnoSesion
                // (sesion nunca atendida), el flag es false por definicion.
                var completado = sesion?.Completado ?? false;

                // Numero de sesion GLOBAL por asignacion. Ahora PERSISTIDO en el turno
                // (NumeroSesion): estable y sin recomputarse. Si un turno viejo quedara
                // sin el, se cae al contador por CreatedAt como fallback.
                var nGlobal = t.NumeroSesion
                    ?? (contadorPorAsignacion.TryGetValue(t.AsignacionId, out var c) ? c + 1 : 1);
                contadorPorAsignacion[t.AsignacionId] = nGlobal;

                if (!incluirCompletados && completado) { continue; }

                // Capa 08 Ola 3 — resolver chip de revision para esta fila del grid.
                RevisionEstadoAgregado? revEstado = null;
                DateTimeOffset? revUltima = null;
                string? revMotivo = null;
                if (hcMasRecientePorPaciente.TryGetValue(a.PacienteId, out var hcRel)
                    && revisionesDic.TryGetValue(hcRel.Id, out var rev))
                {
                    revEstado = rev.EstadoAgregado;
                    revUltima = rev.UltimaAccionEn;
                    if (rev.EstadoAgregado == RevisionEstadoAgregado.Rechazada)
                    {
                        motivosDic.TryGetValue(rev.Id, out revMotivo);
                    }
                }

                DateTimeOffset? horaCierre = null;
                if (sesion is not null && horaCierrePorSesion.TryGetValue(sesion.Id, out var hcCierre))
                {
                    horaCierre = hcCierre;
                }

                // Ids de HC vinculadas a esta sesion — solo para el buscador por
                // id de historia medica en la parrilla. Null si no hay HC aun.
                string? historiaClinicaIds = null;
                if (sesion is not null && hcIdsPorSesion.TryGetValue(sesion.Id, out var hcIdsSesion))
                {
                    historiaClinicaIds = hcIdsSesion;
                }

                // Formato EJECUTADO (el de la HC realmente creada para esta sesion).
                string? formatoEjecutado = null;
                if (sesion is not null && formatoEjecutadoPorSesion.TryGetValue(sesion.Id, out var feCod))
                {
                    formatoEjecutado = feCod;
                }

                // Sesion 1 (cronologica) usa el formato HC completo; de la 2da en adelante
                // usa el formato de evolucion si el formato de HC lo tiene configurado.
                // Indice del hilo (profesional+asignacion) para esta sesion: >=2 = ya
                // hubo una sesion anterior del MISMO profesional -> evolucion. Se usa
                // este, no nGlobal (global por asignacion), para numerar bien el hilo en
                // asignaciones multi-profesional. Fallback a nGlobal si faltara el slot.
                var indiceHilo = indiceHiloPorSlot.TryGetValue((t.Id, n), out var ih) ? ih : nGlobal;

                var formatoBase = FormatoBaseDe(a);
                var formatoEfectivo = formatoBase;
                if (!string.IsNullOrWhiteSpace(formatoBase)
                    && evolucionPorFormato.TryGetValue(formatoBase.Trim(), out var evoCod))
                {
                    if (indiceHilo >= 2)
                    {
                        // 2da sesion en adelante del hilo (profesional) -> evolucion.
                        formatoEfectivo = evoCod;
                    }
                    else if (mesesPuentePorFormato.TryGetValue(formatoBase.Trim(), out var mesesPuente)
                             && ultimaAtencionPorPacienteFormato.TryGetValue((a.PacienteId, formatoBase.Trim(), t.ProfesionalId), out var ultimaAtencion))
                    {
                        // Sesion 1 de una asignacion NUEVA: si el MISMO profesional tuvo una
                        // atencion previa de este paciente en esta misma terapia dentro de la
                        // ventana deslizante de MesesPuente meses (medida desde la ultima fecha
                        // de atencion), el puente sigue abierto y esta sesion 1 tambien usa
                        // evolucion. Si atiende otro profesional, no hay match -> formato base.
                        // Referencia del "momento de la nueva sesion": la fecha programada
                        // del turno (t.FechaInicio); fallback a hoy.
                        var fechaNuevaSesion = t.FechaInicio is DateOnly fIni
                            ? new DateTimeOffset(fIni.ToDateTime(TimeOnly.MinValue), DateTimeOffset.Now.Offset)
                            : DateTimeOffset.Now;
                        if (ultimaAtencion >= fechaNuevaSesion.AddMonths(-mesesPuente))
                        {
                            formatoEfectivo = evoCod;
                        }
                    }
                }
                // Nombre del formato que se serviria hoy (null si el codigo no resuelve
                // a un formulario activo — la UI lo marca como "no cargara").
                string? nombreFormatoEfectivo = !string.IsNullOrWhiteSpace(formatoEfectivo)
                    && nombrePorFormato.TryGetValue(formatoEfectivo.Trim(), out var nfe) ? nfe : null;

                // ── Oportunidad de atencion (dato informativo por fila) ──────────────
                string? opUnidad = null; int? opTotal = null; int? opTrans = null;
                bool opVenc = false; DateTimeOffset? opLimite = null; DateTimeOffset? opDesde = null;
                if (limitesPorTipo.Count > 0)
                {
                    (int? Dias, int? Horas)? lim = null;
                    foreach (var code in new[] { a.TipoServicio, a.Modulo })
                    {
                        if (!string.IsNullOrWhiteSpace(code)
                            && limitesPorTipo.TryGetValue(code.Trim().ToUpperInvariant(), out var lv))
                        { lim = lv; break; }
                    }
                    if (lim is { } limVal)
                    {
                        // Momento final del conteo: si ya se atendio, cuando se atendio; si no, ahora.
                        DateTimeOffset? ownWhen = null;
                        if (completado)
                        {
                            ownWhen = horaCierre ?? (sesion is not null ? FechaAMomento(sesion.FechaAtencion) : (DateTimeOffset?)null);
                        }
                        var endRef = ownWhen ?? DateTimeOffset.Now;

                        if (nGlobal <= 1)
                        {
                            // Primera sesion: DIAS desde la coordinacion del turno (CreatedAt).
                            if (limVal.Dias is int dd)
                            {
                                opUnidad = "dias"; opTotal = dd;
                                opDesde = t.CreatedAt; opLimite = t.CreatedAt.AddDays(dd);
                                opTrans = (int)Math.Floor(Math.Max(0, (endRef - t.CreatedAt).TotalDays));
                                opVenc = endRef > opLimite;
                            }
                        }
                        else if (limVal.Horas is int hh)
                        {
                            // Siguientes sesiones: HORAS desde la ultima atencion de la asignacion.
                            DateTimeOffset? start = null;
                            if (atencionesPorAsig.TryGetValue(a.Id, out var lst) && lst.Count > 0)
                            {
                                if (completado && ownWhen is DateTimeOffset ow)
                                {
                                    // La atencion inmediatamente anterior a esta sesion (lista ordenada asc).
                                    for (int k = lst.Count - 1; k >= 0; k--)
                                    {
                                        if (lst[k] < ow) { start = lst[k]; break; }
                                    }
                                }
                                else { start = lst[lst.Count - 1]; } // pendiente: desde la ultima atencion
                            }
                            if (start is DateTimeOffset st)
                            {
                                opUnidad = "horas"; opTotal = hh;
                                opDesde = st; opLimite = st.AddHours(hh);
                                opTrans = (int)Math.Floor(Math.Max(0, (endRef - st).TotalHours));
                                opVenc = endRef > opLimite;
                            }
                        }
                    }
                }

                result.Add(new MiServicioAsignadoDto(
                    t.Id, a.Id,
                    n, t.Cantidad,
                    a.TipoServicio,
                    a.NombreServicio,
                    // Id COMPLETO de la asignacion (no el prefijo de 8 hex del UUID v7, que
                    // colisiona entre servicios de un mismo lote creados en el mismo ms). La UI
                    // muestra AS-000NNN (AsignacionConsecutivo) + el nombre del servicio; este id
                    // solo se usa para busqueda/identidad, nunca como codigo visible recortado.
                    a.Id.ToString(),
                    a.CodigoAutorizacion ?? "",
                    DateOnly.FromDateTime(a.CreatedAt.LocalDateTime),
                    ordenMap[a.Id],
                    p?.TipoDocumento ?? "",
                    p?.NumeroDocumento ?? "",
                    p?.NombreCompleto ?? "(sin paciente)",
                    a.PacienteId,
                    completado,
                    sesion?.FechaAtencion,
                    formatoEfectivo,
                    nGlobal,
                    totalAsig,
                    profs.TryGetValue(t.ProfesionalId, out var np) ? np : "",
                    a.PaqueteCodigo,
                    a.PaqueteCodigo != null && paqueteNombres.TryGetValue(a.PaqueteCodigo, out var pn) ? pn : null,
                    revEstado,
                    revUltima,
                    revMotivo,
                    horaCierre,
                    historiaClinicaIds,
                    t.ProfesionalId,
                    formatoEjecutado,
                    a.Sucursal,
                    t.FechaInicio,
                    t.HoraInicio,
                    t.LlegoEn != null,
                    nombreFormatoEfectivo,
                    ConsecutivoAsignacionDe(a.Id),
                    a.AnioServicio,
                    a.MesVigencia,
                    a.MesFinal,
                    opUnidad,
                    opTotal,
                    opTrans,
                    opVenc,
                    opLimite,
                    opDesde,
                    t.CreatedAt,
                    CupsDe(a),
                    a.FechaInicio == default ? null : a.FechaInicio));
            }
        }
        return result;
    }

    public async Task<RegistrarSesionResult> RegistrarSesionAsync(Guid asignacionTurnoId, int sessionNo, string? nota, Guid actor, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid)
        {
            return new RegistrarSesionResult(false, "Sin tenant activo.", false, false);
        }
        using var db = dbFactory.Create();
        var turno = await db.AsignacionTurnos.FirstOrDefaultAsync(t => t.Id == asignacionTurnoId, ct);
        if (turno is null) { return new RegistrarSesionResult(false, "Turno no encontrado.", false, false); }
        if (sessionNo < 1 || sessionNo > turno.Cantidad)
        {
            return new RegistrarSesionResult(false, $"Numero de sesion fuera de rango (1..{turno.Cantidad}).", false, false);
        }

        // No permitir saltarse: la sesion N-1 debe existir.
        if (sessionNo > 1)
        {
            var prevExiste = await db.AsignacionTurnoSesiones
                .AnyAsync(s => s.AsignacionTurnoId == asignacionTurnoId && s.SessionNo == sessionNo - 1, ct);
            if (!prevExiste)
            {
                return new RegistrarSesionResult(false,
                    $"Debes atender primero la sesion {sessionNo - 1}.",
                    false, true);
            }
        }

        // Validar HC vigente: que el paciente haya tenido alguna sesion atendida
        // dentro de los N meses configurados. Si nunca ha sido atendido, se considera
        // que su HC necesita ser creada (no bloquea para la primera atencion ya que
        // esta es justamente la HC inicial). Asi que solo bloquea si tiene HC pero
        // ya vencida.
        var asig = await db.Asignaciones.AsNoTracking().FirstOrDefaultAsync(a => a.Id == turno.AsignacionId, ct);
        if (asig is not null)
        {
            var mesesValidez = await clinica.GetMesesValidezHistoriaClinicaAsync(ct);
            var corte = DateOnly.FromDateTime(DateTime.Today.AddMonths(-mesesValidez));

            var pacienteId = asig.PacienteId;
            var ultimaAtencion = await db.AsignacionTurnoSesiones.AsNoTracking()
                .Join(db.AsignacionTurnos.AsNoTracking(), s => s.AsignacionTurnoId, t => t.Id, (s, t) => new { s, t })
                .Join(db.Asignaciones.AsNoTracking(), st => st.t.AsignacionId, a => a.Id, (st, a) => new { st.s, a })
                .Where(x => x.a.PacienteId == pacienteId)
                .OrderByDescending(x => x.s.FechaAtencion)
                .Select(x => (DateOnly?)x.s.FechaAtencion)
                .FirstOrDefaultAsync(ct);

            // Si tiene atenciones previas pero la ultima es anterior a la fecha de corte,
            // se exige una nueva HC.
            if (ultimaAtencion is DateOnly fechaUltima && fechaUltima < corte)
            {
                return new RegistrarSesionResult(false,
                    $"El paciente no tiene historia clinica vigente. Ultima atencion: {fechaUltima:dd/MM/yyyy}. " +
                    $"Validez configurada: {mesesValidez} mes(es). Crea una nueva historia clinica antes de continuar.",
                    true, false);
            }
        }

        // Idempotencia: si ya existe, no duplicar.
        var yaExiste = await db.AsignacionTurnoSesiones
            .AnyAsync(s => s.AsignacionTurnoId == asignacionTurnoId && s.SessionNo == sessionNo, ct);
        if (yaExiste) { return new RegistrarSesionResult(false, "Esta sesion ya fue registrada.", false, false); }

        db.AsignacionTurnoSesiones.Add(new AsignacionTurnoSesion
        {
            TenantId = tid,
            AsignacionTurnoId = asignacionTurnoId,
            SessionNo = sessionNo,
            FechaAtencion = DateOnly.FromDateTime(DateTime.Today),
            NotaTexto = nota?.Trim()
        });

        // Si esta es la ultima sesion del turno y ya todas las anteriores estan, dejar el turno listo.
        // (El estado de la Asignacion madre se mantiene Asignado; el cierre total cuando todas las
        // sesiones de todos los turnos completen se gestiona en un evento futuro.)
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Carrera con otro registro de la misma sesion: el indice unico la rechazo y la
            // otra ya quedo guardada. Mismo resultado que el chequeo de idempotencia de arriba.
            var ganoOtra = await db.AsignacionTurnoSesiones.AsNoTracking()
                .AnyAsync(s => s.AsignacionTurnoId == asignacionTurnoId && s.SessionNo == sessionNo, ct);
            if (!ganoOtra) { throw; }
            return new RegistrarSesionResult(false, "Esta sesion ya fue registrada.", false, false);
        }
        return new RegistrarSesionResult(true, "Sesion registrada.", false, false);
    }
}
