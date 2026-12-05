using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

/// <summary>
/// Consulta read-only del modulo "Ordenes Clinicas". No expone metodos de
/// edicion porque el modulo es de consulta + reimpresion.
/// </summary>
// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class OrdenesClinicasService(IApplicationDbContextFactory dbFactory) : IOrdenesClinicasService
{
    public async Task<IReadOnlyList<OrdenClinicaItemDto>> BuscarAsync(
        OrdenesClinicasFiltro filtro, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.HistoriasClinicas.AsNoTracking().AsQueryable();

        if (filtro.SoloCerradas)
        {
            q = q.Where(h => h.Estado == HistoriaClinicaEstado.Cerrada);
        }

        // El rango Desde/Hasta aplica sobre la FECHA DE ATENCION (lo que el profesional
        // capturo en el schema), con fallback a cierre/apertura solo cuando la HC no tiene
        // fecha de atencion. Misma semantica que el orden "Fecha de atencion" del toolbar.
        // Los limites del rango se construyen en hora LOCAL de Colombia (UTC-5), no en UTC:
        // la fecha de atencion se guarda/muestra en hora local, asi que una atencion de
        // 19:00-23:59 local cae en el dia UTC siguiente. Si los limites fueran UTC, esa
        // atencion se filtraria un dia corrido respecto a lo que ve el usuario.
        // Se convierte a UTC (.ToUniversalTime()) porque Npgsql solo acepta DateTimeOffset
        // con offset 0 al escribir a 'timestamp with time zone'; el instante no cambia.
        var bogota = TimeSpan.FromHours(-5);
        if (filtro.Desde is DateOnly d)
        {
            var dStart = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), bogota).ToUniversalTime();
            q = q.Where(h => (h.FechaAtencion ?? h.FechaCierre ?? h.FechaApertura) >= dStart);
        }
        if (filtro.Hasta is DateOnly h2)
        {
            var dEnd = new DateTimeOffset(h2.ToDateTime(TimeOnly.MaxValue), bogota).ToUniversalTime();
            q = q.Where(h => (h.FechaAtencion ?? h.FechaCierre ?? h.FechaApertura) <= dEnd);
        }
        if (!string.IsNullOrWhiteSpace(filtro.Especialista))
        {
            var esp = filtro.Especialista.Trim().ToLower();
            q = q.Where(h => h.EspecialistaNombre != null && h.EspecialistaNombre.ToLower().Contains(esp));
        }
        if (!string.IsNullOrWhiteSpace(filtro.CodigoHc))
        {
            // Preferimos el consecutivo publico (ej. "HC-000123" / "123"). Si el texto
            // no es un consecutivo (prefijo hex legacy como "019F973B"), caemos al
            // filtro por RANGO de GUID sobre los primeros 8 hex del id (index-friendly).
            if (CodigoPublico.ParseNumero(filtro.CodigoHc) is long hcNum)
            {
                q = q.Where(h => h.Consecutivo == hcNum);
            }
            else if (TryBuildCodigoHcRango(filtro.CodigoHc, out var hcLo, out var hcHi))
            {
                q = q.Where(h => h.Id >= hcLo && h.Id <= hcHi);
            }
        }

        if (!string.IsNullOrWhiteSpace(filtro.CodigoAsignacion))
        {
            // El "codigo de asignacion" (AS-000045) identifica un SERVICIO concreto
            // (asignacion.Consecutivo), no el lote. Resolvemos la(s) HC que cuelgan de
            // esa asignacion recorriendo Asignacion -> Turno -> Sesion -> pivote -> HC
            // (data-set chico; evita un JOIN de 5 tablas que EF no digiere tras los
            // query filters de tenant) y acotamos la query principal con ese set.
            List<Guid> asigIdsDeLote;
            if (CodigoPublico.ParseNumero(filtro.CodigoAsignacion) is long consNum)
            {
                asigIdsDeLote = await db.Asignaciones.AsNoTracking()
                    .Where(a => a.Consecutivo == consNum).Select(a => a.Id).ToListAsync(ct);
            }
            else { asigIdsDeLote = new List<Guid>(); }
            var turnoIdsDeLote = await db.AsignacionTurnos.AsNoTracking()
                .Where(t => asigIdsDeLote.Contains(t.AsignacionId))
                .Select(t => t.Id)
                .ToListAsync(ct);
            var sesionIdsDeLote = await db.AsignacionTurnoSesiones.AsNoTracking()
                .Where(s => turnoIdsDeLote.Contains(s.AsignacionTurnoId))
                .Select(s => s.Id)
                .ToListAsync(ct);
            var hcIdsDeLote = await db.AsignacionTurnoSesionHcs.AsNoTracking()
                .Where(p => sesionIdsDeLote.Contains(p.SesionId))
                .Select(p => p.HistoriaClinicaId)
                .Distinct()
                .ToListAsync(ct);
            // Set vacio => sin coincidencias (Contains sobre lista vacia no trae filas).
            q = q.Where(h => hcIdsDeLote.Contains(h.Id));
        }

        // Filtro por NUMERO DE AUTORIZACION (Asignacion.CodigoAutorizacion, CONTIENE). Se
        // resuelve igual que el codigo de asignacion: asignaciones que matchean -> sus HCs
        // via turno -> sesion -> pivote. Acota la query principal con ese set.
        if (!string.IsNullOrWhiteSpace(filtro.CodigoAutorizacion))
        {
            var ca = filtro.CodigoAutorizacion.Trim().ToLower();
            var asigIdsAut = await db.Asignaciones.AsNoTracking()
                .Where(a => a.CodigoAutorizacion != null && a.CodigoAutorizacion.ToLower().Contains(ca))
                .Select(a => a.Id).ToListAsync(ct);
            var turnoIdsAut = await db.AsignacionTurnos.AsNoTracking()
                .Where(t => asigIdsAut.Contains(t.AsignacionId)).Select(t => t.Id).ToListAsync(ct);
            var sesionIdsAut = await db.AsignacionTurnoSesiones.AsNoTracking()
                .Where(s => turnoIdsAut.Contains(s.AsignacionTurnoId)).Select(s => s.Id).ToListAsync(ct);
            var hcIdsAut = await db.AsignacionTurnoSesionHcs.AsNoTracking()
                .Where(p => sesionIdsAut.Contains(p.SesionId)).Select(p => p.HistoriaClinicaId).Distinct().ToListAsync(ct);
            q = q.Where(h => hcIdsAut.Contains(h.Id));
        }

        // Rango por FECHA DE ASIGNACION (Asignacion.FechaInicio = fecha inicial que se captura
        // al asignar; DateOnly, sin zona horaria). Mismo recorrido que los filtros de codigo:
        // asignaciones en rango -> turnos -> sesiones -> pivote -> HC, y acota la query principal.
        if (filtro.AsigDesde is not null || filtro.AsigHasta is not null)
        {
            var asigQ = db.Asignaciones.AsNoTracking().AsQueryable();
            if (filtro.AsigDesde is DateOnly ad) { asigQ = asigQ.Where(a => a.FechaInicio >= ad); }
            if (filtro.AsigHasta is DateOnly ah) { asigQ = asigQ.Where(a => a.FechaInicio <= ah); }
            var asigIdsRango = await asigQ.Select(a => a.Id).ToListAsync(ct);
            var turnoIdsRango = await db.AsignacionTurnos.AsNoTracking()
                .Where(t => asigIdsRango.Contains(t.AsignacionId)).Select(t => t.Id).ToListAsync(ct);
            var sesionIdsRango = await db.AsignacionTurnoSesiones.AsNoTracking()
                .Where(s => turnoIdsRango.Contains(s.AsignacionTurnoId)).Select(s => s.Id).ToListAsync(ct);
            var hcIdsRango = await db.AsignacionTurnoSesionHcs.AsNoTracking()
                .Where(p => sesionIdsRango.Contains(p.SesionId)).Select(p => p.HistoriaClinicaId).Distinct().ToListAsync(ct);
            q = q.Where(h => hcIdsRango.Contains(h.Id));
        }

        // Filtro "solo sin firma": restringe a HCs con formulas emitidas activas cuyo
        // snapshot quedo sin firma y cuyo profesional hoy SI tiene firma (reparables).
        if (filtro.SoloSinFirma)
        {
            // Filtro "sin firma" = union de:
            //  (a) HCs cuyo profesional no tiene firma registrada (imprimen sin firma),
            //  (b) formulas MEDICAS reparables (snapshot MED sin firma + profesional con
            //      firma hoy -> inyectables con "Reparar firma").
            var profSet = await SetProfSinFirmaAsync(db, null, ct);
            var medSet = await SetSinFirmaAsync(db, null, soloReparables: true, ct);
            var union = new HashSet<Guid>(profSet);
            union.UnionWith(medSet);
            q = union.Count == 0
                ? q.Where(h => false)
                : q.Where(h => union.Contains(h.Id));
        }

        // LEFT JOIN a `revisiones_clinica` para traer el estado agregado + veredicto
        // agente sin romper filas de HCs que aun no entraron al ciclo (Capa 08 Ola 2).
        // La EPS del paciente se resuelve DESPUES via lookup en memoria (los
        // GroupJoin en cascada tras query filters rompen el traductor EF Core).
        var joined = q
            .Join(db.Pacientes.AsNoTracking(), h => h.PacienteId, p => p.Id, (h, p) => new { h, p })
            .Join(db.FormDefinitions.AsNoTracking(), x => x.h.FormDefinitionId, f => f.Id, (x, f) => new { x.h, x.p, f })
            .GroupJoin(db.RevisionesClinica.AsNoTracking(),
                x => x.h.Id, r => r.HistoriaClinicaId,
                (x, rs) => new { x.h, x.p, x.f, rs })
            .SelectMany(x => x.rs.DefaultIfEmpty(), (x, r) => new { x.h, x.p, x.f, r });

        if (!string.IsNullOrWhiteSpace(filtro.PacienteTexto))
        {
            var t = filtro.PacienteTexto.Trim().ToLower();
            joined = joined.Where(x =>
                x.p.NombreCompleto.ToLower().Contains(t) ||
                x.p.NumeroDocumento.ToLower().Contains(t));
        }

        // Filtro EPS: paciente tiene que tener AL MENOS un contrato en la EPS
        // filtrada (via paciente_contratos, no via los slots viejos). Se
        // resuelve subquery: contratos_de_esa_ase -> pacientes con al menos
        // uno de esos contratos en paciente_contratos.
        if (filtro.AseguradoraId is Guid aseFiltro)
        {
            var pacientesConEsaAse = db.PacienteContratos.AsNoTracking()
                .Where(pc => db.ContratosAseguradora.AsNoTracking()
                    .Any(c => c.Id == pc.ContratoAseguradoraId && c.AseguradoraId == aseFiltro))
                .Select(pc => pc.PacienteId);
            joined = joined.Where(x => pacientesConEsaAse.Contains(x.p.Id));
        }

        // Filtro Sede: la sucursal esta directamente en el paciente
        // (SedeAtencionId), traducible sin trucos.
        if (filtro.SucursalId is Guid sedeFiltro)
        {
            joined = joined.Where(x => x.p.SedeAtencionId == sedeFiltro);
        }

        // Filtro Formato HC: por Codigo o CodigoSecundario del FormDefinition
        // (mismo criterio que ListarNotasCompletasPorPacienteAsync para consistencia).
        if (!string.IsNullOrWhiteSpace(filtro.FormatoCodigo))
        {
            var code = filtro.FormatoCodigo.Trim();
            joined = joined.Where(x => x.f.Codigo == code || x.f.CodigoSecundario == code);
        }

        // Orden: paciente alfabetico ascendente, secundario por fecha de cierre desc
        // (las mas recientes arriba dentro del mismo paciente). El usuario pidio "orden
        // alfabetico por la fecha de cierre" — interpretamos: alfabetico por paciente,
        // y fecha de cierre como criterio secundario.
        var rows = await joined
            .OrderBy(x => x.p.NombreCompleto)
            .ThenByDescending(x => x.h.FechaCierre ?? x.h.FechaApertura)
            // REV-18 — Subido de 500 a 5000. El usuario necesita listar y
            // procesar (imprimir/revisar-masivamente) universos amplios de un
            // filtro (mes completo por sede/formato). El aviso "mostrando
            // primeros N. Refina filtros" ya prepara al usuario si topa.
            .Take(5000)
            .Select(x => new
            {
                Hc = x.h,
                Pa = x.p,
                Fo = x.f,
                Rv = x.r
            })
            .ToListAsync(ct);

        if (rows.Count == 0) { return Array.Empty<OrdenClinicaItemDto>(); }

        // Conteos por HC en una sola pasada por tabla.
        var hcIds = rows.Select(r => r.Hc.Id).ToList();
        var medCounts = await db.HistoriaClinicaMedicamentos.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => x.HistoriaClinicaId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync(ct);
        var srvCounts = await db.HistoriaClinicaOrdenesServicio.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => x.HistoriaClinicaId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync(ct);
        var remCounts = await db.HistoriaClinicaRemisiones.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => x.HistoriaClinicaId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync(ct);
        var incCounts = await db.HistoriaClinicaIncapacidades.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => x.HistoriaClinicaId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync(ct);
        var certCounts = await db.HistoriaClinicaCertificaciones.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => x.HistoriaClinicaId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync(ct);
        var insCounts = await db.HistoriaClinicaInsumos.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => x.HistoriaClinicaId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync(ct);
        // Ordenes externas: agrupamos por HC y por tipo para no traer las 3 en
        // 3 queries separadas. Filtro por hcIds en una sola pasada.
        var extCounts = await db.HistoriaClinicaOrdenesExternas.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => new { x.HistoriaClinicaId, x.Tipo })
            .Select(g => new { g.Key.HistoriaClinicaId, g.Key.Tipo, N = g.Count() })
            .ToListAsync(ct);
        var escCounts = await db.HistoriaClinicaEscalas.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => x.HistoriaClinicaId)
            .Select(g => new { Id = g.Key, N = g.Count() })
            .ToListAsync(ct);
        var docCounts = await db.HistoriaClinicaDocumentos.AsNoTracking()
            .Where(x => hcIds.Contains(x.HistoriaClinicaId))
            .GroupBy(x => new { x.HistoriaClinicaId, x.Tipo })
            .Select(g => new { g.Key.HistoriaClinicaId, g.Key.Tipo, N = g.Count() })
            .ToListAsync(ct);

        var med = medCounts.ToDictionary(x => x.Id, x => x.N);
        var srv = srvCounts.ToDictionary(x => x.Id, x => x.N);
        var rem = remCounts.ToDictionary(x => x.Id, x => x.N);
        var inc = incCounts.ToDictionary(x => x.Id, x => x.N);
        var cert = certCounts.ToDictionary(x => x.Id, x => x.N);
        var ins = insCounts.ToDictionary(x => x.Id, x => x.N);
        var esc = escCounts.ToDictionary(x => x.Id, x => x.N);
        var rxImag = extCounts
            .Where(x => x.Tipo == Visal.Domain.Enums.TipoCatalogoServicio.RxImagenologia)
            .ToDictionary(x => x.HistoriaClinicaId, x => x.N);
        var labExt = extCounts
            .Where(x => x.Tipo == Visal.Domain.Enums.TipoCatalogoServicio.Laboratorio)
            .ToDictionary(x => x.HistoriaClinicaId, x => x.N);
        var insExt = extCounts
            .Where(x => x.Tipo == Visal.Domain.Enums.TipoCatalogoServicio.Insumo)
            .ToDictionary(x => x.HistoriaClinicaId, x => x.N);
        var srvExt = extCounts
            .Where(x => x.Tipo == Visal.Domain.Enums.TipoCatalogoServicio.ServicioGeneral)
            .ToDictionary(x => x.HistoriaClinicaId, x => x.N);
        var evo = docCounts
            .Where(x => x.Tipo == "EVOLUCION")
            .ToDictionary(x => x.HistoriaClinicaId, x => x.N);
        var con = docCounts
            .Where(x => x.Tipo == "CONSENTIMIENTO")
            .ToDictionary(x => x.HistoriaClinicaId, x => x.N);

        // Capa 08 Ola 2 — resumen del ultimo veredicto del agente por revision.
        // Solo se trae el ultimo evento tipo `PreRevisionAgente` de cada revision:
        // sirve para popular el tooltip del chip "Pre-revision agente" en el grid.
        var revisionIds = rows.Where(r => r.Rv != null).Select(r => r.Rv!.Id).ToList();
        var agenteResumenes = new Dictionary<Guid, string?>();
        if (revisionIds.Count > 0)
        {
            var eventosAgente = await db.RevisionClinicaEventos.AsNoTracking()
                .Where(e => revisionIds.Contains(e.RevisionClinicaId)
                            && e.Tipo == RevisionTipoEvento.PreRevisionAgente)
                .GroupBy(e => e.RevisionClinicaId)
                .Select(g => new
                {
                    RevisionClinicaId = g.Key,
                    Ultimo = g.OrderByDescending(x => x.OcurridoEn).First()
                })
                .ToListAsync(ct);
            agenteResumenes = eventosAgente.ToDictionary(
                x => x.RevisionClinicaId,
                x => x.Ultimo.Nota ?? x.Ultimo.Motivo);
        }

        // Documento (identificacion) del profesional tratante por HC.ProfesionalId.
        var profIds = rows.Where(r => r.Hc.ProfesionalId.HasValue)
            .Select(r => r.Hc.ProfesionalId!.Value).Distinct().ToList();
        var profToDoc = profIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Profesionales.AsNoTracking()
                .Where(p => profIds.Contains(p.Id))
                .Select(p => new { p.Id, p.NumeroDocumento })
                .ToDictionaryAsync(x => x.Id, x => x.NumeroDocumento, ct);

        // Lookup EPS por paciente: primer contrato del paciente por Orden en
        // paciente_contratos -> Contrato -> Aseguradora. Post-PC4 no existen
        // slots fijos; el contrato "principal" es el orden=1.
        var pacienteIds = rows.Select(r => r.Pa.Id).Distinct().ToList();
        var pacienteToContratoPrincipal = pacienteIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : (await db.PacienteContratos.AsNoTracking()
                .Where(pc => pacienteIds.Contains(pc.PacienteId))
                .OrderBy(pc => pc.PacienteId).ThenBy(pc => pc.Orden)
                .Select(pc => new { pc.PacienteId, pc.ContratoAseguradoraId })
                .ToListAsync(ct))
                .GroupBy(x => x.PacienteId)
                .ToDictionary(g => g.Key, g => g.First().ContratoAseguradoraId);
        var contrato1Ids = pacienteToContratoPrincipal.Values.Distinct().ToList();
        var contratoToAse = contrato1Ids.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.ContratosAseguradora.AsNoTracking()
                .Where(c => contrato1Ids.Contains(c.Id))
                .Select(c => new { c.Id, c.AseguradoraId })
                .ToDictionaryAsync(x => x.Id, x => x.AseguradoraId, ct);
        var aseIds = contratoToAse.Values.Distinct().ToList();
        var aseIdToNombre = aseIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Aseguradoras.AsNoTracking()
                .Where(a => aseIds.Contains(a.Id))
                .Select(a => new { a.Id, a.Nombre })
                .ToDictionaryAsync(x => x.Id, x => x.Nombre, ct);

        // Numero global de sesion por HC: pivote HC->Sesion->Turno + posicion
        // del turno en la asignacion (ordenada por CreatedAt asc, base 1). Se
        // hace en 3 pasos porque encadenar Group+OrderBy con query filters
        // rompe la traduccion EF Core. Costo bajo: max ~500 HCs por busqueda.
        var pivotes = await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(p => hcIds.Contains(p.HistoriaClinicaId))
            .Join(db.AsignacionTurnoSesiones.AsNoTracking(),
                  p => p.SesionId, s => s.Id,
                  (p, s) => new { p.HistoriaClinicaId, s.AsignacionTurnoId })
            .ToListAsync(ct);
        var hcToTurno = pivotes
            .GroupBy(x => x.HistoriaClinicaId)
            .ToDictionary(g => g.Key, g => g.First().AsignacionTurnoId);
        var turnoIds = hcToTurno.Values.Distinct().ToList();
        var turnoToAsig = turnoIds.Count == 0
            ? new Dictionary<Guid, Guid>()
            : await db.AsignacionTurnos.AsNoTracking()
                .Where(t => turnoIds.Contains(t.Id))
                .Select(t => new { t.Id, t.AsignacionId })
                .ToDictionaryAsync(x => x.Id, x => x.AsignacionId, ct);
        var asigIds = turnoToAsig.Values.Distinct().ToList();
        // Codigo de asignacion (lote) + ServicioId por HC: Asignacion.Id -> LoteId / ServicioId.
        // Todas las HCs cuyos servicios cuelgan del mismo lote comparten codigo.
        var asigInfo = asigIds.Count == 0
            ? new List<AsigServInfo>()
            : (await db.Asignaciones.AsNoTracking()
                .Where(a => asigIds.Contains(a.Id))
                .Select(a => new { a.Id, a.LoteId, a.ServicioId })
                .ToListAsync(ct))
                .Select(x => new AsigServInfo(x.Id, x.LoteId, x.ServicioId))
                .ToList();
        var asigToLote = asigInfo.ToDictionary(x => x.Id, x => x.LoteId);
        // EsFolio por asignacion (para mostrar/toggle "folio" en el kebab de Ordenes).
        var asigToEsFolio = asigIds.Count == 0
            ? new Dictionary<Guid, bool>()
            : await db.Asignaciones.AsNoTracking()
                .Where(a => asigIds.Contains(a.Id))
                .Select(a => new { a.Id, a.EsFolio })
                .ToDictionaryAsync(x => x.Id, x => x.EsFolio, ct);
        // Numero de autorizacion por asignacion (columna "Autorizacion" con copiar).
        var asigToAutorizacion = asigIds.Count == 0
            ? new Dictionary<Guid, string?>()
            : await db.Asignaciones.AsNoTracking()
                .Where(a => asigIds.Contains(a.Id))
                .Select(a => new { a.Id, a.CodigoAutorizacion })
                .ToDictionaryAsync(x => x.Id, x => x.CodigoAutorizacion, ct);
        // Consecutivo publico AS-000045 POR SERVICIO (asignacion.Consecutivo).
        var asigToConsecutivo = asigIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.Asignaciones.AsNoTracking()
                .Where(a => asigIds.Contains(a.Id))
                .Select(a => new { a.Id, a.Consecutivo })
                .ToDictionaryAsync(x => x.Id, x => x.Consecutivo, ct);
        // ServicioContrato (Guid) por asignacion, para resolver el codigo del servicio
        // del contrato con el que se cargo el servicio en /asignacion.
        var asigToServicioId = asigInfo
            .Where(x => Guid.TryParse(x.ServicioId, out _))
            .ToDictionary(x => x.Id, x => Guid.Parse(x.ServicioId!));
        var servIds = asigToServicioId.Values.Distinct().ToList();
        var servContratoInfo = servIds.Count == 0
            ? new List<(Guid Id, string? CodigoServicio, string? Descripcion)>()
            : (await db.ServiciosContrato.AsNoTracking()
                .Where(s => servIds.Contains(s.Id))
                .Select(s => new { s.Id, s.CodigoServicio, s.Descripcion })
                .ToListAsync(ct))
                .Select(x => (x.Id, x.CodigoServicio, x.Descripcion)).ToList();
        var servToCodigo = servContratoInfo.ToDictionary(x => x.Id, x => x.CodigoServicio);
        var servToDescripcion = servContratoInfo.ToDictionary(x => x.Id, x => x.Descripcion);
        var turnoOrden = new Dictionary<Guid, int>();
        if (asigIds.Count > 0)
        {
            var todosTurnos = await db.AsignacionTurnos.AsNoTracking()
                .Where(t => asigIds.Contains(t.AsignacionId))
                .Select(t => new { t.Id, t.AsignacionId, t.CreatedAt, t.NumeroSesion })
                .ToListAsync(ct);
            foreach (var grp in todosTurnos.GroupBy(x => x.AsignacionId))
            {
                // El NumeroSesion PERSISTIDO manda. Si algun turno viejo quedara sin el
                // (no backfilleado), se calcula al vuelo por CreatedAt/Id como fallback
                // (mismo criterio que /atencion; UUID v7 preserva orden cuando CreatedAt colisiona).
                var lista = grp.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();
                for (int i = 0; i < lista.Count; i++)
                {
                    turnoOrden[lista[i].Id] = lista[i].NumeroSesion ?? (i + 1);
                }
            }
        }

        // Lookup Sede por paciente: Paciente.SedeAtencionId -> Sucursal.Nombre.
        var sedeIds = rows
            .Where(r => r.Pa.SedeAtencionId.HasValue)
            .Select(r => r.Pa.SedeAtencionId!.Value)
            .Distinct()
            .ToList();
        var sedeIdToNombre = sedeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Sucursales.AsNoTracking()
                .Where(s => sedeIds.Contains(s.Id))
                .Select(s => new { s.Id, s.Nombre })
                .ToDictionaryAsync(x => x.Id, x => x.Nombre, ct);

        // Anotaciones de firma para las HCs de esta pagina:
        //  - sinFirmaSet (reparable): MED sin firma + profesional con firma hoy -> habilita
        //    la accion "Reparar firma".
        //  - profSinFirmaSet: la HC imprime sin firma porque el profesional no tiene firma
        //    (o no hay profesional) -> se marca, pero NO se repara por inyeccion.
        var sinFirmaSet = await SetSinFirmaAsync(db, hcIds, soloReparables: true, ct);
        var profSinFirmaSet = await SetProfSinFirmaAsync(db, hcIds, ct);

        var result = rows.Select(r =>
        {
            Guid? aseId = null;
            string? aseNombre = null;
            if (pacienteToContratoPrincipal.TryGetValue(r.Pa.Id, out var c1)
                && contratoToAse.TryGetValue(c1, out var aId))
            {
                aseId = aId;
                aseIdToNombre.TryGetValue(aId, out aseNombre);
            }
            Guid? sedeId = r.Pa.SedeAtencionId;
            string? sedeNombre = null;
            if (sedeId is Guid sid) { sedeIdToNombre.TryGetValue(sid, out sedeNombre); }
            int? sesionNumero = null;
            if (hcToTurno.TryGetValue(r.Hc.Id, out var turnoIdHc)
                && turnoOrden.TryGetValue(turnoIdHc, out var nGlobal))
            {
                sesionNumero = nGlobal;
            }
            Guid? asigLoteId = null;
            Guid? asignacionId = null;
            string? codigoServicio = null;
            string? descripcionServicio = null;
            if (hcToTurno.TryGetValue(r.Hc.Id, out var turnoForLote)
                && turnoToAsig.TryGetValue(turnoForLote, out var asigForLote))
            {
                asignacionId = asigForLote;   // a.id del servicio concreto (nivel del N° de sesion)
                if (asigToLote.TryGetValue(asigForLote, out var loteForHc)) { asigLoteId = loteForHc; }
                // Codigo y descripcion del servicio del contrato (ServicioContrato) con el
                // que se cargo el servicio en /asignacion.
                if (asigToServicioId.TryGetValue(asigForLote, out var servGuid))
                {
                    if (servToCodigo.TryGetValue(servGuid, out var cod)) { codigoServicio = cod; }
                    if (servToDescripcion.TryGetValue(servGuid, out var des)) { descripcionServicio = des; }
                }
            }
            return new OrdenClinicaItemDto(
                r.Hc.Id,
                r.Pa.Id,
                r.Pa.NombreCompleto,
                r.Pa.TipoDocumento,
                r.Pa.NumeroDocumento,
                r.Hc.Estado.ToString(),
                r.Hc.FechaApertura,
                r.Hc.FechaCierre,
                r.Fo.Nombre,
                r.Hc.EspecialistaNombre,
                med.GetValueOrDefault(r.Hc.Id, 0),
                srv.GetValueOrDefault(r.Hc.Id, 0),
                rem.GetValueOrDefault(r.Hc.Id, 0),
                inc.GetValueOrDefault(r.Hc.Id, 0),
                cert.GetValueOrDefault(r.Hc.Id, 0),
                ins.GetValueOrDefault(r.Hc.Id, 0),
                rxImag.GetValueOrDefault(r.Hc.Id, 0),
                labExt.GetValueOrDefault(r.Hc.Id, 0),
                insExt.GetValueOrDefault(r.Hc.Id, 0),
                esc.GetValueOrDefault(r.Hc.Id, 0),
                evo.GetValueOrDefault(r.Hc.Id, 0),
                con.GetValueOrDefault(r.Hc.Id, 0),
                r.Rv?.Id,
                r.Rv?.EstadoAgregado,
                r.Rv?.EstadoAgente,
                r.Rv?.IteracionActual,
                r.Rv is null ? null : agenteResumenes.GetValueOrDefault(r.Rv.Id),
                aseNombre,
                aseId,
                sedeNombre,
                sedeId,
                sesionNumero,
                srvExt.GetValueOrDefault(r.Hc.Id, 0),
                r.Hc.FechaAtencion,
                asigLoteId,
                sinFirmaSet.Contains(r.Hc.Id),
                profSinFirmaSet.Contains(r.Hc.Id),
                codigoServicio,
                asignacionId,
                r.Hc.Consecutivo,
                asignacionId is Guid acid && asigToConsecutivo.TryGetValue(acid, out var lc) ? lc : (long?)null,
                r.Hc.ProfesionalId is Guid pid && profToDoc.TryGetValue(pid, out var pdoc) ? pdoc : null,
                asignacionId is Guid afid && asigToEsFolio.TryGetValue(afid, out var ef) && ef,
                asignacionId is Guid afid2 && asigToAutorizacion.TryGetValue(afid2, out var aut) ? aut : null
            ) with { DescripcionServicio = descripcionServicio, FormatoCodigo = r.Fo.Codigo };
        }).ToList();

        // ── Deteccion de "texto repetido" (copy-paste) ──────────────────────────────
        // Sobre el resultado ya filtrado: agrupa HCs del MISMO formato cuya narrativa
        // clinica (campos de texto largo, sin encabezado ni firmas) es IDENTICA. El
        // ValoresJson ya viene cargado en r.Hc (la query trae la entidad completa), asi
        // que el calculo es en memoria, sin queries extra.
        if (filtro.SoloTextoRepetido)
        {
            // Mapa clave->label del campo por formato (para mostrar de que campo salio el texto).
            var labelPorFormato = new Dictionary<Guid, Dictionary<string, string>>();
            foreach (var r in rows)
            {
                if (!labelPorFormato.ContainsKey(r.Hc.FormDefinitionId))
                {
                    labelPorFormato[r.Hc.FormDefinitionId] = ConstruirKeyToLabel(r.Fo.SchemaJson);
                }
            }
            var firmaPorHc = rows.ToDictionary(
                r => r.Hc.Id,
                r => (Fmt: r.Hc.FormDefinitionId,
                      Firma: FirmaContenido(r.Hc.ValoresJson, labelPorFormato.GetValueOrDefault(r.Hc.FormDefinitionId))));
            var hcToGrupo = new Dictionary<Guid, int>();
            var textoPorGrupo = new Dictionary<int, string>();
            var camposPorGrupo = new Dictionary<int, IReadOnlyList<CampoRepetidoDto>>();
            var gnum = 0;
            var grupos = firmaPorHc
                .Where(x => x.Value.Firma.Hash != null)
                .GroupBy(x => (x.Value.Fmt, x.Value.Firma.Hash))
                .Where(g => g.Count() >= 2)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key.Hash, StringComparer.Ordinal);
            foreach (var g in grupos)
            {
                gnum++;
                // Texto/campos representativos del grupo (los del primer miembro).
                var firmaRep = firmaPorHc[g.First().Key].Firma;
                textoPorGrupo[gnum] = firmaRep.Texto ?? "";
                camposPorGrupo[gnum] = firmaRep.Campos;
                foreach (var m in g) { hcToGrupo[m.Key] = gnum; }
            }
            result = result
                .Where(x => hcToGrupo.ContainsKey(x.HistoriaClinicaId))
                .Select(x =>
                {
                    var grp = hcToGrupo[x.HistoriaClinicaId];
                    return x with
                    {
                        GrupoTextoRepetido = grp,
                        TextoRepetido = textoPorGrupo.GetValueOrDefault(grp),
                        TextoRepetidoCampos = camposPorGrupo.GetValueOrDefault(grp)
                    };
                })
                .OrderBy(x => x.GrupoTextoRepetido).ThenBy(x => x.PacienteNombre)
                .ToList();
        }

        // Filtro por CUPS/servicio (en memoria, sobre el resultado ya resuelto): CONTIENE en el
        // codigo del servicio O en su descripcion, case + tildes insensibles. Igual que el filtro
        // de texto repetido, actua dentro del tope de 5000 filas que trae la query principal.
        if (!string.IsNullOrWhiteSpace(filtro.ServicioTexto))
        {
            var needle = NormalizarBusqueda(filtro.ServicioTexto);
            result = result.Where(x =>
                NormalizarBusqueda(x.CodigoServicio).Contains(needle)
                || NormalizarBusqueda(x.DescripcionServicio).Contains(needle)).ToList();
        }

        return result;
    }

    /// <summary>
    /// Firma (hash) del CONTENIDO narrativo de una HC para detectar copy-paste: concatena
    /// los valores de texto LARGO (&gt;=20 chars normalizados) excluyendo el encabezado
    /// (claves "hdr:*") y las firmas (claves con "firma", que son base64). Normaliza
    /// espacios y mayus/minus. Devuelve null si no hay texto significativo. Comparar por
    /// este hash (y por formato) identifica notas con el MISMO texto aunque cambie el paciente.
    /// </summary>
    private static (string? Hash, string? Texto, IReadOnlyList<CampoRepetidoDto> Campos) FirmaContenido(
        string? valoresJson, IReadOnlyDictionary<string, string>? keyToLabel)
    {
        var sinCampos = (IReadOnlyList<CampoRepetidoDto>)Array.Empty<CampoRepetidoDto>();
        if (string.IsNullOrWhiteSpace(valoresJson)) { return (null, null, sinCampos); }
        Dictionary<string, string?>? v;
        try { v = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string?>>(valoresJson); }
        catch { return (null, null, sinCampos); }
        if (v is null || v.Count == 0) { return (null, null, sinCampos); }

        // sbNorm: version normalizada (minusculas, espacios colapsados) para el HASH de agrupacion.
        // sbLegible/campos: valores ORIGINALES de los campos que entraron, con su label, para MOSTRAR.
        var sbNorm = new System.Text.StringBuilder();
        var sbLegible = new System.Text.StringBuilder();
        var campos = new List<CampoRepetidoDto>();
        foreach (var kv in v.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            var key = kv.Key ?? "";
            if (key.StartsWith("hdr:", StringComparison.OrdinalIgnoreCase)) { continue; }
            if (key.Contains("firma", StringComparison.OrdinalIgnoreCase)) { continue; }
            if (string.IsNullOrWhiteSpace(kv.Value)) { continue; }
            var norm = string.Join(' ', kv.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
            if (norm.Length < 20) { continue; }
            sbNorm.Append(norm).Append('\u001f');
            var valor = kv.Value!.Trim();
            if (sbLegible.Length > 0) { sbLegible.Append("\n\n"); }
            sbLegible.Append(valor);
            var label = keyToLabel != null && keyToLabel.TryGetValue(key, out var lbl) && !string.IsNullOrWhiteSpace(lbl)
                ? lbl : key;
            campos.Add(new CampoRepetidoDto(label, valor));
        }
        var contenido = sbNorm.ToString();
        if (contenido.Length < 20) { return (null, null, sinCampos); }
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(contenido)));
        return (hash, sbLegible.ToString(), campos);
    }

    /// <summary>Normaliza para busqueda: quita tildes y pasa a mayusculas (case + tildes
    /// insensibles). Usado por el filtro CUPS/servicio. Null/vacio -> cadena vacia.</summary>
    private static string NormalizarBusqueda(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) { return string.Empty; }
        var formD = s.Trim().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }
        return sb.ToString().Normalize(System.Text.NormalizationForm.FormC).ToUpperInvariant();
    }

    /// <summary>Mapa clave(Name)->label a partir del SchemaJson del FormDefinition, recorriendo
    /// secciones. Permite mostrar el label del campo en el modal de texto repetido.</summary>
    private static Dictionary<string, string> ConstruirKeyToLabel(string? schemaJson)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(schemaJson)) { return map; }
        Forms.FormSchema? schema;
        try { schema = Forms.FormSchema.FromJson(schemaJson); }
        catch { return map; }
        if (schema?.Children is null) { return map; }
        void Recurse(IEnumerable<Forms.FormNode> nodes)
        {
            foreach (var n in nodes)
            {
                if (n.IsSection && n.Children is not null) { Recurse(n.Children); continue; }
                if (!string.IsNullOrWhiteSpace(n.Name) && !string.IsNullOrWhiteSpace(n.Label))
                {
                    map[n.Name!] = n.Label!;
                }
            }
        }
        Recurse(schema.Children);
        return map;
    }

    // ===== Firmas faltantes en formulas emitidas (deteccion + reparacion) =====

    /// <summary>
    /// HCs con >=1 formula MEDICA (TipoOrden="MED") emitida ACTIVA cuyo snapshot quedo
    /// SIN firma-imagen en Bag.firma_profesional.
    ///
    /// IMPORTANTE — solo MED: la fórmula médica es el UNICO documento emitido que imprime
    /// la firma desde el snapshot congelado (Bag.firma_profesional). Los demas tipos
    /// (SRV/REM/INS/INC/LABEXT/RXEXT) imprimen la firma desde el pie clinico resuelto EN
    /// VIVO (PaqueteHcImprimible._pieFirmaUrl), asi que un firma_profesional nulo en su
    /// snapshot es inofensivo. Incluirlos generaba falsos positivos (HCs firmadas listadas
    /// como "sin firma").
    ///
    /// <paramref name="soloReparables"/>: si true, ademas exige que el profesional tratante
    /// HOY tenga firma registrada (los que la accion "Reparar firma" puede corregir). Si
    /// false, devuelve todas las MED sin firma (para el filtro "sin firma", sin ocultar las
    /// que aun no son reparables porque el profesional no tiene firma).
    /// Si <paramref name="hcIds"/> es null revisa todo el tenant; si no, solo esas HCs.</summary>
    private static async Task<HashSet<Guid>> SetSinFirmaAsync(
        IApplicationDbContext db, IReadOnlyCollection<Guid>? hcIds, bool soloReparables, CancellationToken ct)
    {
        var baseQ = db.OrdenesMedicamentosPublicas.AsNoTracking()
            .Where(o => o.RevocadaAt == null && o.TipoOrden == "MED");
        if (hcIds is not null)
        {
            if (hcIds.Count == 0) { return new(); }
            baseQ = baseQ.Where(o => hcIds.Contains(o.HistoriaClinicaId));
        }

        List<SinFirmaRow> rows;
        if (soloReparables)
        {
            rows = await (from o in baseQ
                          join h in db.HistoriasClinicas.AsNoTracking() on o.HistoriaClinicaId equals h.Id
                          where h.ProfesionalId != null
                          join pr in db.Profesionales.AsNoTracking() on h.ProfesionalId equals (Guid?)pr.Id
                          where pr.FirmaUrl != null && pr.FirmaUrl != ""
                          select new SinFirmaRow(o.HistoriaClinicaId, o.SnapshotJson)).ToListAsync(ct);
        }
        else
        {
            rows = await baseQ
                .Select(o => new SinFirmaRow(o.HistoriaClinicaId, o.SnapshotJson))
                .ToListAsync(ct);
        }

        var set = new HashSet<Guid>();
        foreach (var r in rows)
        {
            if (SnapshotSinFirma(r.SnapshotJson)) { set.Add(r.HistoriaClinicaId); }
        }
        return set;
    }

    private sealed record SinFirmaRow(Guid HistoriaClinicaId, string? SnapshotJson);

    private sealed record AsigServInfo(Guid Id, Guid LoteId, string? ServicioId);

    /// <summary>
    /// HCs (del universo dado) que IMPRIMEN SIN FIRMA porque su profesional tratante no
    /// tiene firma registrada (o la HC no tiene profesional asignado). Al imprimir, tanto
    /// el documento HC como las ordenes re-resuelven la firma EN VIVO desde
    /// profesionales.firma_url; si esa firma no existe, nada imprime firmado. No es
    /// reparable por inyeccion: se corrige registrando la firma del profesional.
    /// Si <paramref name="hcIds"/> es null revisa todo el tenant; si no, solo esas HCs.</summary>
    private static async Task<HashSet<Guid>> SetProfSinFirmaAsync(IApplicationDbContext db, IReadOnlyCollection<Guid>? hcIds, CancellationToken ct)
    {
        var q = db.HistoriasClinicas.AsNoTracking().AsQueryable();
        if (hcIds is not null)
        {
            if (hcIds.Count == 0) { return new(); }
            q = q.Where(h => hcIds.Contains(h.Id));
        }
        // "Sin firma" si NO existe un profesional con ese id que tenga firma_url no vacio
        // (cubre profesional_id null y profesional sin firma).
        var ids = await q
            .Where(h => !db.Profesionales.Any(pr =>
                pr.Id == h.ProfesionalId && pr.FirmaUrl != null && pr.FirmaUrl != ""))
            .Select(h => h.Id)
            .ToListAsync(ct);
        return ids.ToHashSet();
    }

    /// <summary>True si el snapshot de una emision NO trae una firma-imagen valida en
    /// Bag.firma_profesional (ausente, vacia o texto no-imagen).</summary>
    private static bool SnapshotSinFirma(string? snapshotJson)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson)) { return true; }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(snapshotJson);
            if (doc.RootElement.TryGetProperty("Bag", out var bag)
                && bag.ValueKind == System.Text.Json.JsonValueKind.Object
                && bag.TryGetProperty("firma_profesional", out var f)
                && f.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                var v = f.GetString() ?? "";
                return !(v.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase)
                         || v.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                         || v.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                         || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase));
            }
            return true; // sin Bag.firma_profesional => sin firma
        }
        catch { return false; }
    }

    public async Task<int> RepararFirmasPorHistoriaAsync(Guid historiaClinicaId, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var firmaUrl = await (from h in db.HistoriasClinicas.AsNoTracking()
                              where h.Id == historiaClinicaId && h.ProfesionalId != null
                              join pr in db.Profesionales.AsNoTracking() on h.ProfesionalId equals (Guid?)pr.Id
                              select pr.FirmaUrl).FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(firmaUrl)) { return 0; }
        // Solo MED: la firma del pie se congela en el snapshot unicamente para la formula
        // medica; los demas tipos la resuelven en vivo (no se debe inyectar ahi).
        var ems = await db.OrdenesMedicamentosPublicas
            .Where(o => o.HistoriaClinicaId == historiaClinicaId && o.RevocadaAt == null && o.TipoOrden == "MED")
            .ToListAsync(ct);
        int n = 0;
        foreach (var e in ems) { if (InyectarFirma(e, firmaUrl!)) { n++; } }
        if (n > 0) { await db.SaveChangesAsync(ct); }
        return n;
    }

    public async Task<int> RepararFirmasFaltantesAsync(Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var candidatos = await (from o in db.OrdenesMedicamentosPublicas
                                where o.RevocadaAt == null && o.TipoOrden == "MED"
                                join h in db.HistoriasClinicas.AsNoTracking() on o.HistoriaClinicaId equals h.Id
                                where h.ProfesionalId != null
                                join pr in db.Profesionales.AsNoTracking() on h.ProfesionalId equals (Guid?)pr.Id
                                where pr.FirmaUrl != null && pr.FirmaUrl != ""
                                select new { Emision = o, Firma = pr.FirmaUrl }).ToListAsync(ct);
        int n = 0;
        foreach (var x in candidatos) { if (InyectarFirma(x.Emision, x.Firma!)) { n++; } }
        if (n > 0) { await db.SaveChangesAsync(ct); }
        return n;
    }

    /// <summary>Inyecta la firma en Bag.firma_profesional del snapshot si aun no tiene
    /// una firma-imagen valida. Devuelve true si modifico el snapshot. No toca meds/QR.</summary>
    private static bool InyectarFirma(OrdenMedicamentoPublica e, string firmaUrl)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(e.SnapshotJson) is not System.Text.Json.Nodes.JsonObject root) { return false; }
            if (root["Bag"] is not System.Text.Json.Nodes.JsonObject bag) { return false; }
            var actual = bag["firma_profesional"] is System.Text.Json.Nodes.JsonValue jv
                && jv.TryGetValue<string>(out var sv) ? sv : "";
            if (actual.StartsWith("/uploads/", StringComparison.OrdinalIgnoreCase)
                || actual.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)
                || actual.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || actual.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { return false; }
            bag["firma_profesional"] = firmaUrl;
            e.SnapshotJson = root.ToJsonString();
            return true;
        }
        catch { return false; }
    }

    public async Task<IReadOnlyList<string>> ListarEspecialistasAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.EspecialistaNombre != null && h.EspecialistaNombre != "")
            .Select(h => h.EspecialistaNombre!)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<AseguradoraOpcionDto>> ListarAseguradorasAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Solo aseguradoras que realmente aparecen en el listado — HCs ->
        // Paciente -> paciente_contratos -> Contrato -> Aseguradora. Evita
        // ensuciar el filtro con EPSes que el tenant configuro pero que
        // nadie usa clinicamente.
        //
        // Partido en dos queries porque EF Core no traduce Distinct()+Join
        // en cadena tras aplicar query filters de tenant (falla en runtime).
        // Con lista N: un mismo paciente puede tener N contratos y por lo
        // tanto contribuir N EPSes al filtro — todas se incluyen.
        var pacienteIdsConHc = await db.HistoriasClinicas.AsNoTracking()
            .Select(h => h.PacienteId).Distinct().ToListAsync(ct);
        if (pacienteIdsConHc.Count == 0) { return Array.Empty<AseguradoraOpcionDto>(); }

        var contratoIdValues = await db.PacienteContratos.AsNoTracking()
            .Where(pc => pacienteIdsConHc.Contains(pc.PacienteId))
            .Select(pc => pc.ContratoAseguradoraId)
            .Distinct()
            .ToListAsync(ct);
        if (contratoIdValues.Count == 0) { return Array.Empty<AseguradoraOpcionDto>(); }

        var aseguradoraIds = await db.ContratosAseguradora.AsNoTracking()
            .Where(c => contratoIdValues.Contains(c.Id))
            .Select(c => c.AseguradoraId)
            .Distinct()
            .ToListAsync(ct);
        if (aseguradoraIds.Count == 0) { return Array.Empty<AseguradoraOpcionDto>(); }

        return await db.Aseguradoras.AsNoTracking()
            .Where(a => aseguradoraIds.Contains(a.Id))
            .OrderBy(a => a.Nombre)
            .Select(a => new AseguradoraOpcionDto(a.Id, a.Nombre))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<SucursalOpcionDto>> ListarSucursalesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Solo sucursales que aparecen como SedeAtencionId de pacientes con HCs.
        // Partido en dos queries por la misma razon que Aseguradoras: EF Core
        // no traduce Distinct()+Join en cadena tras query filters.
        var sedeIds = await db.HistoriasClinicas.AsNoTracking()
            .Join(db.Pacientes.AsNoTracking(), h => h.PacienteId, p => p.Id,
                (h, p) => p.SedeAtencionId)
            .Where(s => s != null)
            .Distinct()
            .ToListAsync(ct);
        if (sedeIds.Count == 0) { return Array.Empty<SucursalOpcionDto>(); }

        var sedeIdValues = sedeIds.Select(s => s!.Value).ToList();
        return await db.Sucursales.AsNoTracking()
            .Where(s => sedeIdValues.Contains(s.Id))
            .OrderBy(s => s.Nombre)
            .Select(s => new SucursalOpcionDto(s.Id, s.Nombre))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<FormatoHcOpcionDto>> ListarFormatosAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Formatos que efectivamente aparecen en HCs del tenant. Distinct por Id
        // para no listar el mismo formato N veces. Ordenados por codigo para que
        // el dropdown quede predecible (HC-FO-01, HC-FO-02, ...).
        var formatoIds = await db.HistoriasClinicas.AsNoTracking()
            .Select(h => h.FormDefinitionId)
            .Distinct()
            .ToListAsync(ct);
        if (formatoIds.Count == 0) { return Array.Empty<FormatoHcOpcionDto>(); }

        return await db.FormDefinitions.AsNoTracking()
            .Where(f => formatoIds.Contains(f.Id))
            .OrderBy(f => f.Codigo)
            .Select(f => new FormatoHcOpcionDto(f.Codigo, f.Nombre))
            .ToListAsync(ct);
    }

    public async Task<OrdenesArchivoExportado> ExportarExcelAsync(OrdenesClinicasFiltro filtro, CancellationToken ct = default)
    {
        var rows = await BuscarAsync(filtro, ct);

        using var wb = new XLWorkbook();
        var hoja = wb.Worksheets.Add("Ordenes clinicas");

        // Headers (linea 1): mismos titulos que la tabla en pantalla.
        string[] headers = {
            "Paciente", "Documento", "Cod. asignacion", "Formato", "Sesion", "Especialista", "Aseguradora", "Sede",
            "Estado", "Fecha", "Fecha cierre", "Hora cierre", "Total ordenes", "Revision", "Agente IA",
            "Medicamentos", "Servicios", "Insumos", "Remisiones", "Incapacidades",
            "Certificaciones", "RxImag", "Laboratorios", "Insumos externos",
            "Escalas", "Evoluciones", "Consentimientos",
        };
        for (var c = 0; c < headers.Length; c++)
        {
            var cell = hoja.Cell(1, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
        }

        // Filas
        for (var r = 0; r < rows.Count; r++)
        {
            var row = r + 2;
            var it = rows[r];
            var totalOrdenes =
                it.MedicamentosCount + it.ServiciosCount + it.InsumosCount + it.RemisionesCount +
                it.IncapacidadesCount + it.CertificacionesCount + it.RxImagCount + it.LabExtCount +
                it.InsExtCount + it.EscalasCount + it.EvolucionesCount + it.ConsentimientosCount;
            var fecha = (it.FechaCierre ?? it.FechaApertura).ToLocalTime().ToString("yyyy-MM-dd HH:mm");

            // AS-000045 POR SERVICIO; siempre presente (asignacion.Consecutivo NOT NULL).
            var codAsignacion = it.AsignacionConsecutivo is long asc
                ? CodigoPublico.Asignacion(asc)
                : "";
            hoja.Cell(row, 1).Value = it.PacienteNombre;
            hoja.Cell(row, 2).Value = $"{it.PacienteTipoDoc} {it.PacienteDoc}".Trim();
            hoja.Cell(row, 3).Value = codAsignacion;
            hoja.Cell(row, 4).Value = it.FormatoNombre;
            hoja.Cell(row, 5).Value = it.SesionNumero.HasValue ? $"#{it.SesionNumero.Value}" : "";
            hoja.Cell(row, 6).Value = it.EspecialistaNombre ?? "";
            hoja.Cell(row, 7).Value = it.AseguradoraNombre ?? "";
            hoja.Cell(row, 8).Value = it.SedeNombre ?? "";
            hoja.Cell(row, 9).Value = it.Estado;
            hoja.Cell(row, 10).Value = fecha;
            hoja.Cell(row, 11).Value = it.FechaCierre?.ToLocalTime().ToString("yyyy-MM-dd") ?? "";
            hoja.Cell(row, 12).Value = it.FechaCierre?.ToLocalTime().ToString("HH:mm") ?? "";
            hoja.Cell(row, 13).Value = totalOrdenes;
            hoja.Cell(row, 14).Value = it.RevisionEstado?.ToString() ?? "";
            hoja.Cell(row, 15).Value = it.RevisionAgente?.ToString() ?? "";
            hoja.Cell(row, 16).Value = it.MedicamentosCount;
            hoja.Cell(row, 17).Value = it.ServiciosCount;
            hoja.Cell(row, 18).Value = it.InsumosCount;
            hoja.Cell(row, 19).Value = it.RemisionesCount;
            hoja.Cell(row, 20).Value = it.IncapacidadesCount;
            hoja.Cell(row, 21).Value = it.CertificacionesCount;
            hoja.Cell(row, 22).Value = it.RxImagCount;
            hoja.Cell(row, 23).Value = it.LabExtCount;
            hoja.Cell(row, 24).Value = it.InsExtCount;
            hoja.Cell(row, 25).Value = it.EscalasCount;
            hoja.Cell(row, 26).Value = it.EvolucionesCount;
            hoja.Cell(row, 27).Value = it.ConsentimientosCount;
        }

        hoja.Columns().AdjustToContents(1, Math.Max(1, rows.Count + 1));

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        // No usamos Date.Now directo — el nombre lleva la fecha local del server
        // como suffix legible; los caracteres invalidos ya no aparecen porque
        // el prefijo es fijo.
        var nombre = $"ordenes-clinicas-{DateTime.Now:yyyyMMdd-HHmm}.xlsx";
        return new OrdenesArchivoExportado(
            ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            nombre);
    }

    /// <summary>
    /// Traduce el "HC N°" que teclea el usuario (los primeros hasta 8 hex del GUID,
    /// ej. "019F973B" o un prefijo parcial) al rango de GUID [lo, hi] que engloba a
    /// todas las HC cuyo id empieza por ese prefijo. Devuelve false si tras limpiar
    /// a solo hex no queda nada. Se toman como maximo 8 hex (los que forman el codigo
    /// visible); el prefijo se rellena con '0' para el limite inferior y con 'f' para
    /// el superior, y el resto del GUID va de ceros a efes. Como la comparacion de
    /// uuid en Postgres es lexicografica byte a byte, el rango captura justo el prefijo.
    /// </summary>
    internal static bool TryBuildCodigoHcRango(string? codigoHc, out Guid lo, out Guid hi)
    {
        lo = Guid.Empty;
        hi = Guid.Empty;
        if (string.IsNullOrWhiteSpace(codigoHc)) { return false; }

        var hex = new string(codigoHc.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length == 0) { return false; }
        if (hex.Length > 8) { hex = hex[..8]; }

        var loHex = hex.PadRight(8, '0');
        var hiHex = hex.PadRight(8, 'f');
        lo = Guid.Parse($"{loHex}-0000-0000-0000-000000000000");
        hi = Guid.Parse($"{hiHex}-ffff-ffff-ffff-ffffffffffff");
        return true;
    }
}
