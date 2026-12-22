using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Facturacion.Selectors;

/// <summary>
/// Implementacion actual (v3) del selector.
///
/// Motivo del cambio v2 -> v3: la operativa real de prod NO registra sesiones
/// de atencion (la tabla <c>asignacion_turno_sesiones</c> quedo vacia porque
/// el metodo RegistrarSesionAsync nunca se cablea a la UI). Prod si produce
/// HistoriasClinicas con estado Cerrada, y esa es la evidencia real de que
/// una atencion sucedio.
///
/// Contrato v3:
/// - Unidad base: <see cref="HistoriaClinica"/> con Estado = Cerrada.
/// - Filtro fecha: <c>fecha_cierre</c> en [FechaInicio, FechaFin].
/// - Filtro EPS (IMP-69): MANDA LA ASIGNACION de la HC (cadena de sesiones). Solo se
///   factura a la EPS con la que se presto el servicio: si la asignacion es de otra EPS
///   la HC se descarta aunque el paciente tambien tenga contrato con la filtrada, y el
///   contrato es el de la asignacion. Sin asignacion (o sin EPS determinable) se usa la
///   regla historica: alguno de los contratos del paciente en <c>paciente_contratos</c>.
/// - Filtro sucursal: <c>Paciente.SedeAtencionId</c> debe estar en la lista;
///   lista vacia = todas.
/// - Gate HC-revisada-por-sede: si la sede exige revision (Sucursal.
///   ExigirHcRevisadaParaFacturar), la HC especifica debe tener
///   RevisionClinica en estado Aprobada/ArchivadaOk. Aqui es mas preciso
///   que en v2: se valida la MISMA HC (no cualquier HC del paciente).
///
/// Todo con lookups en memoria por PK — no hay joins EF Core en cadena tras
/// query filters (patron heredado).
/// </summary>
// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class RelacionFacturasSelector(IApplicationDbContextFactory dbFactory) : IRelacionFacturasSelector
{
    // Prioridad de la heuristica: solo cuota/copago reales (SIN_CARGO = registrado sin cobro, no
    // aporta valores al snapshot y no debe desplazar a la asignacion mas cercana en fecha).
    private static bool TienePagoConValor(string? tipoPago)
        => string.Equals(tipoPago, "CUOTA", StringComparison.OrdinalIgnoreCase)
        || string.Equals(tipoPago, "COPAGO", StringComparison.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<RelacionFacturasHecho>> SelectAsync(
        RelacionFacturasFiltros filtros,
        CancellationToken ct = default)
    {
        // Contexto corto por operacion: el selector materializa todo (ToListAsync) antes de
        // devolver, asi que nada queda como IQueryable diferido fuera de este using.
        using var db = dbFactory.Create();

        // 1) Aseguradora + sus contratos.
        //    IMP-101 ModoAtenciones: TODAS las aseguradoras y contratos del tenant (la EPS de cada
        //    HC se resuelve en el paso 5); se ignoran AseguradoraId y ContratoIds.
        Aseguradora? aseguradora = null;
        Dictionary<Guid, Aseguradora> aseguradoraPorId;
        List<ContratoAseguradora> contratos;
        if (filtros.ModoAtenciones)
        {
            aseguradoraPorId = await db.Aseguradoras.AsNoTracking().ToDictionaryAsync(a => a.Id, ct);
            contratos = await db.ContratosAseguradora.AsNoTracking().ToListAsync(ct);
        }
        else
        {
            aseguradora = await db.Aseguradoras.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == filtros.AseguradoraId, ct);
            if (aseguradora is null) { return Array.Empty<RelacionFacturasHecho>(); }
            aseguradoraPorId = new Dictionary<Guid, Aseguradora> { [aseguradora.Id] = aseguradora };

            contratos = await db.ContratosAseguradora.AsNoTracking()
                .Where(c => c.AseguradoraId == filtros.AseguradoraId)
                .ToListAsync(ct);
            if (contratos.Count == 0) { return Array.Empty<RelacionFacturasHecho>(); }
        }
        var contratoPorId = contratos.ToDictionary(c => c.Id);
        var contratoIdsSet = contratos.Select(c => c.Id).ToHashSet();

        // Filtro opcional por CONTRATO: si el caller paso contratos (y alguno es de ESTA
        // aseguradora), restringimos el set a esa interseccion. Si no paso ninguno, o
        // ninguno de los pasados es de esta EPS, no acotamos (= todos los contratos de la
        // aseguradora). ResolverContratoDelPaciente usa contratoIdsSet como whitelist, asi
        // que esto descarta las HC cuyo contrato resuelto quede fuera del set.
        if (!filtros.ModoAtenciones && filtros.ContratoIds is { Count: > 0 })
        {
            var interseccion = contratoIdsSet.Where(id => filtros.ContratoIds.Contains(id)).ToHashSet();
            if (interseccion.Count > 0) { contratoIdsSet = interseccion; }
        }

        // 2) HCs cerradas, agrupadas por MES DE ATENCION (no de cierre).
        //    El periodo del snapshot se arma por fecha_atencion (cuando se presto
        //    el servicio), con fallback a fecha_cierre cuando la HC no tiene
        //    fecha_atencion (HCs viejas). Antes se filtraba solo por fecha_cierre,
        //    lo que dejaba fuera atenciones de un mes digitadas/cerradas el mes
        //    siguiente (p.ej. atencion 15/09 cerrada 02/10 no caia en septiembre).
        //    La HC sigue teniendo que estar Cerrada (tiene fecha_cierre not null).
        //    Comparacion por instante UTC contra los limites del rango (simple y
        //    estable), igual criterio que antes.
        // Limites del periodo en hora LOCAL de Colombia (UTC-5), no en UTC: la fecha de
        // atencion se guarda/muestra en hora local, asi que una atencion de 19:00-23:59
        // local cae en el dia UTC siguiente. Con limites UTC, una atencion de fin de mes
        // (p.ej. 30-sep 22:00 local = 01-oct 03:00 UTC) se contaria en el mes siguiente.
        var bogota = TimeSpan.FromHours(-5);
        var inicio = new DateTimeOffset(filtros.FechaInicio.ToDateTime(TimeOnly.MinValue), bogota).ToUniversalTime();
        var fin = new DateTimeOffset(filtros.FechaFin.AddDays(1).ToDateTime(TimeOnly.MinValue), bogota).ToUniversalTime();
        // IMP-146: con HC puntuales (agregar fila desde el MCP) se traen solo esas HC cerradas, sin periodo.
        var hcsQuery = db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Estado == HistoriaClinicaEstado.Cerrada && h.FechaCierre != null);
        if (filtros.HistoriaClinicaIds is { Count: > 0 } hcPuntuales)
        {
            hcsQuery = hcsQuery.Where(h => hcPuntuales.Contains(h.Id));
        }
        else
        {
            hcsQuery = hcsQuery.Where(h => (h.FechaAtencion ?? h.FechaCierre) >= inicio
                                        && (h.FechaAtencion ?? h.FechaCierre) < fin);
        }
        var hcs = await hcsQuery
            .OrderBy(h => h.FechaAtencion ?? h.FechaCierre)
            .ToListAsync(ct);
        if (hcs.Count == 0) { return Array.Empty<RelacionFacturasHecho>(); }

        // 3) Pacientes referenciados.
        var pacienteIds = hcs.Select(h => h.PacienteId).Distinct().ToList();
        var pacientes = await db.Pacientes.AsNoTracking()
            .Where(p => pacienteIds.Contains(p.Id))
            .ToListAsync(ct);

        // 3.1) Filtro PacienteQueries (opcional, pensado para pruebas): un paciente
        //      entra si su nombre completo o identificacion CONTIENE ALGUNO de los
        //      textos (case+tilde-insensitive). Se aplica sobre la coleccion ya
        //      cargada en memoria para no reescribir la query EF.
        var needles = (filtros.PacienteQueries ?? Array.Empty<string>())
            .Select(NormalizarParaBusqueda)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (needles.Count > 0)
        {
            pacientes = pacientes
                .Where(p =>
                {
                    var nombre = NormalizarParaBusqueda(string.Join(' ', new[]
                    {
                        p.PrimerNombre,
                        p.SegundoNombre,
                        p.PrimerApellido,
                        p.SegundoApellido
                    }.Where(x => !string.IsNullOrWhiteSpace(x))));
                    var docu = NormalizarParaBusqueda(p.NumeroDocumento);
                    return needles.Any(n =>
                        nombre.Contains(n, StringComparison.Ordinal)
                        || docu.Contains(n, StringComparison.Ordinal));
                })
                .ToList();
            if (pacientes.Count == 0) { return Array.Empty<RelacionFacturasHecho>(); }
        }
        var pacientePorId = pacientes.ToDictionary(p => p.Id);

        // 3.2) Contratos de los pacientes (tabla N post-PC4). Precargamos
        //      lookup pacienteId -> lista ordenada de contrato_ids para
        //      resolver luego cual apunta a la EPS filtrada.
        var pacIds = pacientes.Select(p => p.Id).ToList();
        var pacContratosOrdenados = pacIds.Count == 0
            ? new Dictionary<Guid, List<Guid>>()
            : (await db.PacienteContratos.AsNoTracking()
                .Where(pc => pacIds.Contains(pc.PacienteId))
                .OrderBy(pc => pc.PacienteId).ThenBy(pc => pc.Orden)
                .Select(pc => new { pc.PacienteId, pc.ContratoAseguradoraId })
                .ToListAsync(ct))
                .GroupBy(x => x.PacienteId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.ContratoAseguradoraId).ToList());

        // 4) Sucursales + prep del gate de revision.
        var sucursales = await db.Sucursales.AsNoTracking().ToListAsync(ct);
        var sucursalPorId = sucursales.ToDictionary(s => s.Id);
        var sedesExigenRevision = sucursales
            .Where(s => s.ExigirHcRevisadaParaFacturar)
            .Select(s => s.Id)
            .ToHashSet();
        HashSet<Guid> hcsRevisadasSet = new();
        if (!filtros.ModoAtenciones && sedesExigenRevision.Count > 0)
        {
            var hcIds = hcs.Select(h => h.Id).ToList();
            var revisadas = await db.RevisionesClinica.AsNoTracking()
                .Where(r => hcIds.Contains(r.HistoriaClinicaId)
                         && (r.EstadoAgregado == RevisionEstadoAgregado.Aprobada
                          || r.EstadoAgregado == RevisionEstadoAgregado.ArchivadaOk))
                .Select(r => r.HistoriaClinicaId)
                .ToListAsync(ct);
            hcsRevisadasSet = revisadas.ToHashSet();
        }

        // 4.b) Asignacion REAL por HC via la cadena de sesiones (mapeo EXACTO, igual que el
        //      modulo Ordenes): HC -> pivote -> sesion -> turno -> asignacion. Es la FUENTE DE
        //      VERDAD de la EPS/contrato con que se presto el servicio (IMP-69) y de
        //      lote/servicio/autorizacion/valor; la heuristica por fecha (paso 7) queda solo
        //      como fallback para las HCs sin cadena.
        var hcIdsPeriodo = hcs.Where(h => pacientePorId.ContainsKey(h.PacienteId)).Select(h => h.Id).Distinct().ToList();
        var asignacionPorHc = hcIdsPeriodo.Count == 0
            ? new Dictionary<Guid, Asignacion>()
            : (await (
                from pv in db.AsignacionTurnoSesionHcs.AsNoTracking()
                where hcIdsPeriodo.Contains(pv.HistoriaClinicaId)
                join se in db.AsignacionTurnoSesiones.AsNoTracking() on pv.SesionId equals se.Id
                join t in db.AsignacionTurnos.AsNoTracking() on se.AsignacionTurnoId equals t.Id
                join a in db.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
                select new { pv.HistoriaClinicaId, Asig = a })
                .ToListAsync(ct))
                .GroupBy(x => x.HistoriaClinicaId)
                .ToDictionary(g => g.Key, g => g.First().Asig);

        // Contratos de ESTA aseguradora por codigo (para ubicar el contrato de la asignacion).
        var contratoPorCodigo = new Dictionary<string, ContratoAseguradora>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in contratos.OrderBy(c => c.CreatedAt))
        {
            var cod = (c.CodigoContrato ?? "").Trim();
            if (cod.Length > 0) { contratoPorCodigo.TryAdd(cod, c); }
        }
        var nombreAseguradoraNorm = NormalizarParaBusqueda(aseguradora?.Nombre);

        // IMP-101 ModoAtenciones: indices de TODAS las EPS para resolver la EPS/contrato de cada HC.
        var asegIdPorNombreNorm = new Dictionary<string, Guid>(StringComparer.Ordinal);
        var contratoPorAsegCodigo = new Dictionary<(Guid, string), ContratoAseguradora>();
        if (filtros.ModoAtenciones)
        {
            foreach (var a in aseguradoraPorId.Values.OrderBy(a => a.CreatedAt))
            {
                var n = NormalizarParaBusqueda(a.Nombre);
                if (n.Length > 0) { asegIdPorNombreNorm.TryAdd(n, a.Id); }
            }
            foreach (var c in contratos.OrderBy(c => c.CreatedAt))
            {
                var cod = (c.CodigoContrato ?? "").Trim().ToUpperInvariant();
                if (cod.Length > 0) { contratoPorAsegCodigo.TryAdd((c.AseguradoraId, cod), c); }
            }
        }

        // 5) Prefiltro: HC valida (paciente conocido) + EPS/contrato de la asignacion (o del
        //    paciente si no hay asignacion) coincide + sucursal filtrada + gate revision.
        var hechosPrefiltrados = new List<(HistoriaClinica Hc, Paciente Paciente, ContratoAseguradora? Contrato, Sucursal? Sucursal)>();
        foreach (var hc in hcs)
        {
            if (!pacientePorId.TryGetValue(hc.PacienteId, out var paciente)) { continue; }

            // EPS y contrato: manda la ASIGNACION con que se presto el servicio (IMP-69). No se
            // le factura a una EPS un servicio que no se presto con su contrato.
            // IMP-101 ModoAtenciones: la HC entra aunque no tenga contrato (columnas de EPS vacias).
            var contratoId = filtros.ModoAtenciones
                ? ResolverContratoAtencion(
                    asignacionPorHc.GetValueOrDefault(hc.Id), asegIdPorNombreNorm, contratoPorAsegCodigo,
                    contratoPorId, paciente.Id, pacContratosOrdenados)
                : ResolverContratoDeLaHc(
                    asignacionPorHc.GetValueOrDefault(hc.Id), nombreAseguradoraNorm, contratoPorCodigo,
                    paciente.Id, pacContratosOrdenados, contratoIdsSet);
            ContratoAseguradora? contrato = contratoId is Guid cid && contratoPorId.TryGetValue(cid, out var c0) ? c0 : null;
            if (contrato is null && !filtros.ModoAtenciones) { continue; }

            // Sucursal del paciente.
            Sucursal? sucursal = null;
            if (paciente.SedeAtencionId is Guid sedeId && sucursalPorId.TryGetValue(sedeId, out var s))
            {
                sucursal = s;
            }
            if (filtros.SucursalIds is { Count: > 0 })
            {
                if (sucursal is null || !filtros.SucursalIds.Contains(sucursal.Id)) { continue; }
            }

            // Gate HC-revisada-por-sede (exclusion silenciosa). No aplica en ModoAtenciones.
            if (!filtros.ModoAtenciones
                && sedesExigenRevision.Count > 0
                && sucursal is not null
                && sedesExigenRevision.Contains(sucursal.Id)
                && !hcsRevisadasSet.Contains(hc.Id))
            {
                continue;
            }

            hechosPrefiltrados.Add((hc, paciente, contrato, sucursal));
        }
        if (hechosPrefiltrados.Count == 0) { return Array.Empty<RelacionFacturasHecho>(); }

        // 6) Cargas complementarias (solo sobre lo que sobrevivio).
        var profesionalIds = hechosPrefiltrados
            .Where(x => x.Hc.ProfesionalId is Guid pid && pid != Guid.Empty)
            .Select(x => x.Hc.ProfesionalId!.Value).Distinct().ToList();
        var profesionales = profesionalIds.Count == 0
            ? new Dictionary<Guid, Profesional>()
            : await db.Profesionales.AsNoTracking()
                .Where(p => profesionalIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct);

        // 6.a) Codigo de habilitacion por sede — lo maneja Config Interoperabilidad
        //      (una fila por sede x ambiente). Sin config activo, fallback al
        //      campo directo Sucursal.CodigoHabilitacion.
        var interopConfig = await db.InteroperabilidadConfigs.AsNoTracking().FirstOrDefaultAsync(ct);
        var ambienteActivo = interopConfig?.AmbienteActivo ?? AmbienteIhce.Sandbox;
        var sucursalIds = hechosPrefiltrados
            .Where(x => x.Sucursal is not null)
            .Select(x => x.Sucursal!.Id).Distinct().ToList();
        var credencialesSede = sucursalIds.Count == 0
            ? new Dictionary<Guid, string?>()
            : await db.InteroperabilidadCredencialesSede.AsNoTracking()
                .Where(c => c.Ambiente == ambienteActivo && sucursalIds.Contains(c.SucursalId))
                .ToDictionaryAsync(c => c.SucursalId, c => c.CodigoHabilitacion, ct);

        // 6.b) Asignacion mas relevante por HC — buscamos por (paciente, contrato)
        //      y elegimos la mas cercana (por fecha) al cierre de la HC. Sirve
        //      para resolver Autorizacion y modulo/TipoArchivoRips que hoy vienen
        //      del flujo de asignacion.
        var pacienteIdsPrefil = hechosPrefiltrados.Select(x => x.Paciente.Id).Distinct().ToList();
        var asignacionesPorPac = pacienteIdsPrefil.Count == 0
            ? new Dictionary<Guid, List<Asignacion>>()
            : (await db.Asignaciones.AsNoTracking()
                .Where(a => pacienteIdsPrefil.Contains(a.PacienteId))
                .ToListAsync(ct))
                .GroupBy(a => a.PacienteId)
                .ToDictionary(g => g.Key, g => g.ToList());

        // 6.b.2) Asignacion REAL por HC via la cadena de sesiones (mapeo EXACTO, igual
        //        que el modulo Ordenes): HC -> pivote -> sesion -> turno -> asignacion.
        //        Es la FUENTE DE VERDAD para lote/servicio/autorizacion/valor; la
        //        heuristica por fecha de abajo queda solo como fallback para las pocas
        //        HCs sin cadena. Antes se usaba solo la heuristica, que elegia mal
        //        cuando el paciente tenia varias asignaciones (bug: tomaba el lote mas
        //        cercano en fecha, no el que realmente ejecuto la HC).
        //        (Se cargo en el paso 4.b: tambien decide la EPS/contrato de la HC.)
        var hcIdsPrefil = hechosPrefiltrados.Select(x => x.Hc.Id).Distinct().ToList();

        // 6.b.3) Cantidad de archivos "Lista de firmas" por HC (conteo POR HISTORIA, no por
        //        autorizacion). Son los adjuntos en nota_medica_documentos cuya categoria
        //        (tipologia) es "Lista de firmas", colgados de esa HC. Alimenta la columna
        //        "Historia con listado firmas".
        var listadoFirmasPorHc = hcIdsPrefil.Count == 0
            ? new Dictionary<Guid, int>()
            : (await db.NotaMedicaDocumentos.AsNoTracking()
                .Where(d => d.HistoriaClinicaId != null
                         && hcIdsPrefil.Contains(d.HistoriaClinicaId.Value)
                         && d.Categoria != null
                         && d.Categoria.ToLower() == "lista de firmas")
                .GroupBy(d => d.HistoriaClinicaId!.Value)
                .Select(g => new { HcId = g.Key, N = g.Count() })
                .ToListAsync(ct))
                .ToDictionary(x => x.HcId, x => x.N);

        // 6.b.4) Usuario(s) que cargaron los "Lista de firmas" de cada HC. El usuario es
        //        CreatedBy del documento (ya se guarda). Se resuelven los nombres distintos
        //        (ordenados por fecha de carga) y se juntan por coma. Alimenta la columna
        //        "Listado firmas cargado por".
        var listadoFirmasUsuariosPorHc = new Dictionary<Guid, string>();
        if (hcIdsPrefil.Count > 0)
        {
            var docsFirmas = await db.NotaMedicaDocumentos.AsNoTracking()
                .Where(d => d.HistoriaClinicaId != null
                         && hcIdsPrefil.Contains(d.HistoriaClinicaId.Value)
                         && d.Categoria != null
                         && d.Categoria.ToLower() == "lista de firmas"
                         && d.CreatedBy != null)
                .Select(d => new { HcId = d.HistoriaClinicaId!.Value, UserId = d.CreatedBy!.Value, d.CreatedAt })
                .ToListAsync(ct);
            if (docsFirmas.Count > 0)
            {
                var firmaUserIds = docsFirmas.Select(d => d.UserId).Distinct().ToList();
                var firmaNombres = (await db.PlatformUsers.AsNoTracking()
                    .Where(u => firmaUserIds.Contains(u.Id))
                    .Select(u => new { u.Id, u.DisplayName, u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido, u.Username, u.Email })
                    .ToListAsync(ct))
                    .ToDictionary(u => u.Id, u => NombreUsuarioFirma(u.DisplayName, u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido, u.Username, u.Email));
                listadoFirmasUsuariosPorHc = docsFirmas
                    .GroupBy(d => d.HcId)
                    .ToDictionary(
                        g => g.Key,
                        g => string.Join(", ", g
                            .OrderBy(d => d.CreatedAt)
                            .Select(d => firmaNombres.GetValueOrDefault(d.UserId))
                            .Where(n => !string.IsNullOrWhiteSpace(n))
                            .Distinct()));
            }
        }

        // 6.b.5) Ultima validacion del agente revisor IA por HC (revision_agente_logs con Ok y
        //        veredicto, la mas reciente: auditoria al cerrar, intentos de cierre o revision de
        //        Ordenes Clinicas). Dos consultas: ids del ultimo log por HC y luego solo sus datos
        //        (evita traer prompts/contexto de todos los logs). Alimenta las columnas
        //        "Validacion IA", "Confianza IA (%)", "Hallazgos IA" y "Observacion IA".
        var validacionIaPorHc = new Dictionary<Guid, ValidacionIaHc>();
        if (hcIdsPrefil.Count > 0)
        {
            var ultimosLogIds = (await db.RevisionAgenteLogs.AsNoTracking()
                    .Where(l => hcIdsPrefil.Contains(l.HistoriaClinicaId) && l.Ok && l.Resultado != null)
                    .Select(l => new { l.Id, l.HistoriaClinicaId, l.CreatedAt })
                    .ToListAsync(ct))
                .GroupBy(l => l.HistoriaClinicaId)
                .Select(g => g.OrderByDescending(l => l.CreatedAt).First().Id)
                .ToList();
            if (ultimosLogIds.Count > 0)
            {
                var datosIa = await db.RevisionAgenteLogs.AsNoTracking()
                    .Where(l => ultimosLogIds.Contains(l.Id))
                    .Select(l => new { l.HistoriaClinicaId, l.Resultado, l.Confianza, l.Nota, l.HallazgosJson })
                    .ToListAsync(ct);
                foreach (var d in datosIa)
                {
                    validacionIaPorHc[d.HistoriaClinicaId] =
                        new ValidacionIaHc(d.Resultado, d.Confianza, ContarHallazgosIa(d.HallazgosJson), d.Nota);
                }
            }
        }

        // 6.c) TipoArchivoRips desde el catalogo de tipos de servicio — mapeamos
        //      por codigo del modulo de la asignacion (CONSULTA/TERAPIA/...).
        var catalogoTipos = await db.CatalogosTipoServicio.AsNoTracking()
            .Where(c => c.Activo)
            .ToDictionaryAsync(c => c.Codigo, c => c.TipoArchivoRips, StringComparer.OrdinalIgnoreCase, ct);

        // 6.d) Tarifa unitaria del ServicioContrato (mapeamos por Guid ya que
        //      Asignacion.ServicioId guarda el Guid del servicio contratado
        //      como string — ver AsignacionService linea 557 patron heredado).
        var servicioContratoIds = asignacionesPorPac.Values
            .SelectMany(l => l)
            .Where(a => Guid.TryParse(a.ServicioId, out _))
            .Select(a => Guid.Parse(a.ServicioId))
            .Distinct().ToList();
        var serviciosContrato = servicioContratoIds.Count == 0
            ? new Dictionary<Guid, ServicioContrato>()
            : await db.ServiciosContrato.AsNoTracking()
                .Where(s => servicioContratoIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, ct);

        // Descripciones CUPS via catalogo — usamos el diagnostico principal del
        // paciente como proxy cuando no hay servicio contrato claro. Es lo mas
        // que podemos derivar sin cablear turno/asignacion.
        var codigosCups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var x in hechosPrefiltrados)
        {
            if (!string.IsNullOrEmpty(x.Paciente.Cie10Codigo)) { codigosCups.Add(x.Paciente.Cie10Codigo); }
        }
        var codigosList = codigosCups.ToList();
        var catalogo = codigosList.Count == 0
            ? new Dictionary<string, string>()
            : await db.CatalogosServicioReferencia.AsNoTracking()
                .Where(c => codigosList.Contains(c.Codigo))
                .ToDictionaryAsync(c => c.Codigo, c => c.Nombre, StringComparer.OrdinalIgnoreCase, ct);

        // Geografia del paciente.
        var depIds = hechosPrefiltrados.Where(x => x.Paciente.DepartamentoId is not null)
            .Select(x => x.Paciente.DepartamentoId!.Value).Distinct().ToList();
        var munIds = hechosPrefiltrados.Where(x => x.Paciente.MunicipioId is not null)
            .Select(x => x.Paciente.MunicipioId!.Value).Distinct().ToList();
        var paisIds = hechosPrefiltrados.Where(x => x.Paciente.PaisResidenciaId is not null)
            .Select(x => x.Paciente.PaisResidenciaId!.Value).Distinct().ToList();
        var depts = depIds.Count == 0 ? new Dictionary<Guid, string>() : await db.Departamentos.AsNoTracking()
            .Where(d => depIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Nombre, ct);
        var muns = munIds.Count == 0 ? new Dictionary<Guid, string>() : await db.Municipios.AsNoTracking()
            .Where(m => munIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Nombre, ct);
        var paisesNombre = paisIds.Count == 0 ? new Dictionary<Guid, string>() : await db.Paises.AsNoTracking()
            .Where(p => paisIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.Nombre, ct);
        // "Tipo Usuario" del paciente (catalogo de Admision) -> columna "Regimen" del snapshot.
        var tipoUsuarioIds = hechosPrefiltrados.Where(x => x.Paciente.TipoUsuarioId is not null)
            .Select(x => x.Paciente.TipoUsuarioId!.Value).Distinct().ToList();
        var tiposUsuario = tipoUsuarioIds.Count == 0 ? new Dictionary<Guid, string>() : await db.CatalogosPaciente.AsNoTracking()
            .Where(c => tipoUsuarioIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Nombre, ct);

        // 7) Construccion de hechos finales.
        var hechos = new List<RelacionFacturasHecho>(hechosPrefiltrados.Count);
        foreach (var (hc, paciente, contrato, sucursal) in hechosPrefiltrados)
        {
            Profesional? profesional = null;
            if (hc.ProfesionalId is Guid pid) { profesionales.TryGetValue(pid, out profesional); }

            // CUPS del servicio contratado (ServicioContrato.CodigoServicio) — no
            // del CIE-10 del paciente. La EPS factura por procedimiento CUPS
            // (890101 = Atencion domiciliaria por medicina general), NO por el
            // diagnostico. Se resuelve mas abajo cuando encontramos la
            // asignacion relevante + su servicio contratado.
            string? cupsCodigo = null;
            string? cupsDescripcion = null;

            string? deptoNombre = paciente.DepartamentoId is Guid dId && depts.TryGetValue(dId, out var dn) ? dn : null;
            string? munNombre = paciente.MunicipioId is Guid mId && muns.TryGetValue(mId, out var mn) ? mn : null;
            string? nacNombre = paciente.PaisResidenciaId is Guid pId && paisesNombre.TryGetValue(pId, out var pn) ? pn : null;

            // Codigo habilitacion REPS de sede: para facturacion es de 12 digitos
            // (prestador 10 + numero de sede 2). Hay dos fuentes: el campo directo de la
            // sede (Sucursal.CodigoHabilitacion) y la credencial de interop por sede
            // (ambiente activo), que a veces trae SOLO el prestador (10 digitos) -> si esa
            // ganara siempre, se perderian los 2 digitos de sede. Elegimos el valor mas
            // COMPLETO (mas largo); empate de longitud -> interop (preserva la precedencia
            // historica); si uno esta vacio, usamos el otro.
            string? codHabResuelto = null;
            if (sucursal is not null)
            {
                var ihce = credencialesSede.TryGetValue(sucursal.Id, out var chIhce) ? chIhce : null;
                codHabResuelto = ElegirCodigoHabilitacion(sucursal.CodigoHabilitacion, ihce);
            }

            // Asignacion mas relevante: preferimos misma sede + mismo contrato
            // codigo, y de esas priorizamos las que tengan TipoPago poblado
            // (para no perder cuota/copago), luego la mas cercana en fecha al
            // cierre de la HC.
            // Fuente de verdad: la asignacion REAL de la HC por la cadena de sesiones
            // (igual que Ordenes). Solo si la HC no tiene cadena caemos a la heuristica.
            Asignacion? asigRelevante = asignacionPorHc.GetValueOrDefault(hc.Id);
            if (asigRelevante is null && asignacionesPorPac.TryGetValue(paciente.Id, out var listaAsig))
            {
                var fechaCierre = hc.FechaCierre?.LocalDateTime ?? hc.UpdatedAt?.LocalDateTime ?? hc.CreatedAt.LocalDateTime;
                asigRelevante = listaAsig
                    .Where(a => contrato is not null && a.ContratoCodigo == contrato.CodigoContrato)
                    .OrderByDescending(a => TienePagoConValor(a.TipoPago))
                    .ThenBy(a => Math.Abs((a.FechaInicio.ToDateTime(TimeOnly.MinValue) - fechaCierre).TotalDays))
                    .FirstOrDefault()
                    ?? listaAsig
                        .OrderByDescending(a => TienePagoConValor(a.TipoPago))
                        .ThenBy(a => Math.Abs((a.FechaInicio.ToDateTime(TimeOnly.MinValue) - fechaCierre).TotalDays))
                        .FirstOrDefault();
            }

            // Folio: si la asignacion de la HC esta marcada como folio, el servicio NO
            // se factura por este snapshot -> se excluye de RelacionFacturas (Snapshots).
            // IMP-101: en ModoAtenciones el folio SI entra (es una atencion realizada).
            if (!filtros.ModoAtenciones && asigRelevante?.EsFolio == true) { continue; }

            // TipoArchivoRips desde el modulo de la asignacion via catalogo.
            string? tipoArchivoRips = null;
            if (!string.IsNullOrEmpty(asigRelevante?.Modulo)
                && catalogoTipos.TryGetValue(asigRelevante.Modulo, out var tar))
            {
                tipoArchivoRips = tar;
            }
            else if (!string.IsNullOrEmpty(asigRelevante?.TipoServicio)
                && catalogoTipos.TryGetValue(asigRelevante.TipoServicio, out var tar2))
            {
                tipoArchivoRips = tar2;
            }

            string? codigoAutorizacion = asigRelevante?.CodigoAutorizacion;

            // Nombre del servicio y tarifa unitaria — vienen del par
            // (Asignacion, ServicioContrato). NombreServicio esta denormalizado
            // en la asignacion; la tarifa vive en el contrato de servicio.
            // Modalidad/Grupo/Servicio de facturacion tambien viven en el
            // ServicioContrato (config una vez por servicio del contrato).
            string? nombreServicio = asigRelevante?.NombreServicio;
            decimal? valorUnitario = null;
            decimal? valorTotal = null;
            string? modalidadFacturacion = null;
            string? grupoServicioFacturacion = null;
            string? servicioFacturacion = null;

            // CUPS: el snapshot CodigoRips vive en la ASIGNACION (se estampa al crearla),
            // asi que SOBREVIVE aunque el servicio del contrato se borre despues. Lo
            // tomamos primero — fuera del bloque del servicio — para que el CUPS no se
            // pierda cuando el servicio ya no existe. Solo si la asignacion no lo trae
            // (legacy), lo derivamos del servicio vivo mas abajo.
            if (!string.IsNullOrWhiteSpace(asigRelevante?.CodigoRips))
            {
                cupsCodigo = asigRelevante!.CodigoRips;
            }

            if (asigRelevante is not null
                && Guid.TryParse(asigRelevante.ServicioId, out var sid)
                && serviciosContrato.TryGetValue(sid, out var sc))
            {
                valorUnitario = sc.Tarifa;
                // Valor Total (col 26): preferimos el ValorTotal explicito del
                // servicio del contrato (Tarifa x cantidad tope si esta
                // capturado). Si no esta configurado, cae a la Tarifa unitaria
                // — comportamiento historico "Cantidad(1) x Tarifa".
                valorTotal = sc.ValorTotal ?? sc.Tarifa;
                modalidadFacturacion = sc.ModalidadFacturacion;
                grupoServicioFacturacion = sc.GrupoServicioFacturacion;
                servicioFacturacion = sc.ServicioFacturacion;
                // Si la asignacion no traia CodigoRips, lo derivamos del servicio vivo
                // (sin el sufijo de modalidad d/f, que RIPS no maneja).
                cupsCodigo ??= ServicioCodigo.Base(sc.CodigoServicio);
                cupsDescripcion = sc.Descripcion;
                // Tipo Archivo RIPS (col 7 "Archivo json"): override por
                // servicio del contrato. Si no esta configurado, mantenemos el
                // valor derivado del catalogo por el modulo/tipoServicio de la
                // asignacion (cadena calculada arriba en `tipoArchivoRips`).
                if (!string.IsNullOrWhiteSpace(sc.TipoArchivoRips))
                {
                    tipoArchivoRips = sc.TipoArchivoRips;
                }
            }

            // Cuota moderadora / copago — mutuamente excluyentes segun TipoPago
            // de la asignacion. Preferimos el valor real que pago el paciente;
            // si no se registro, caemos al sugerido por el catalogo de cuotas.
            decimal? cuotaModeradora = null;
            decimal? copago = null;
            if (asigRelevante is not null)
            {
                var valorPago = asigRelevante.ValorPagoReal ?? asigRelevante.ValorPagoSugerido;
                if (string.Equals(asigRelevante.TipoPago, "CUOTA", StringComparison.OrdinalIgnoreCase))
                {
                    cuotaModeradora = valorPago;
                }
                else if (string.Equals(asigRelevante.TipoPago, "COPAGO", StringComparison.OrdinalIgnoreCase))
                {
                    copago = valorPago;
                }
            }

            // Paquete: si la asignacion de la HC nacio de un paquete, esta HC es una LINEA
            // DE DETALLE del paquete. Sus valores van en 0 (el monto del paquete se factura
            // una sola vez, en la linea primaria que se arma abajo por paciente+codigo); asi el
            // total del snapshot no cuenta el paquete dos veces. Los servicios sueltos no cambian.
            Guid? paqueteInstancia = asigRelevante?.PaqueteInstanciaId;
            if (paqueteInstancia is Guid)
            {
                valorUnitario = 0m;
                valorTotal = 0m;
                cuotaModeradora = null; // detalle de paquete => sin valores (decision: detalle = 0)
                copago = null;
            }

            hechos.Add(new RelacionFacturasHecho(
                hc, paciente, contrato,
                contrato is null ? null : aseguradoraPorId.GetValueOrDefault(contrato.AseguradoraId),
                sucursal, profesional,
                cupsCodigo, cupsDescripcion,
                deptoNombre, munNombre, nacNombre,
                codHabResuelto, tipoArchivoRips, codigoAutorizacion,
                nombreServicio, valorUnitario, valorTotal, cuotaModeradora, copago,
                modalidadFacturacion, grupoServicioFacturacion, servicioFacturacion,
                asigRelevante?.LoteId,
                // AS-000045 POR SERVICIO (asignacion.Consecutivo); el lote se conserva solo
                // como agrupador interno (AsignacionLoteId) para filtros de facturacion.
                AsignacionConsecutivo: asigRelevante?.Consecutivo,
                // Codigo del paquete SIN sufijo de modalidad d/f (listo para mostrar/CUPS).
                PaqueteCodigo: ServicioCodigo.Base(asigRelevante?.PaqueteCodigo),
                PaqueteInstanciaId: paqueteInstancia,
                // SI/NO si el numero de autorizacion tiene PDF guardado en la asignacion
                // (misma condicion que usa el ZIP de AUTOTIZACIONES para incluir el archivo).
                AutorizacionTieneArchivo: !string.IsNullOrWhiteSpace(asigRelevante?.PdfAutorizacionUrl),
                // Cantidad de archivos "Lista de firmas" colgados de ESTA HC (conteo por historia).
                HistoriaListadoFirmasCount: listadoFirmasPorHc.GetValueOrDefault(hc.Id),
                // Trazabilidad de autorizacion: usuario que la cargo y modulo de origen
                // (denormalizados en la asignacion al cargarla). Vacio en historicas.
                AutorizacionCargadaPorNombre: asigRelevante?.AutorizacionCargadaPorNombre,
                AutorizacionOrigenModulo: asigRelevante?.AutorizacionOrigenModulo,
                // Usuario(s) distintos que cargaron los "Lista de firmas" de ESTA HC (por historia).
                ListadoFirmasCargadoPor: listadoFirmasUsuariosPorHc.GetValueOrDefault(hc.Id),
                TipoUsuarioNombre: paciente.TipoUsuarioId is Guid tuId && tiposUsuario.TryGetValue(tuId, out var tuNom) ? tuNom : null,
                // Ultima validacion del agente revisor IA de ESTA HC (vacio si nunca se valido).
                ValidacionIaResultado: validacionIaPorHc.GetValueOrDefault(hc.Id)?.Resultado,
                ValidacionIaConfianza: validacionIaPorHc.GetValueOrDefault(hc.Id)?.Confianza,
                ValidacionIaHallazgos: validacionIaPorHc.GetValueOrDefault(hc.Id)?.Hallazgos,
                ValidacionIaNota: validacionIaPorHc.GetValueOrDefault(hc.Id)?.Nota));
        }

        // ── Lineas primarias de paquete ────────────────────────────────────────────────
        // El paquete se cobra UNA vez por AUTORIZACION (no por lote). El coordinador puede ir
        // asignando el paquete "uno por uno" en varios lotes a lo largo del periodo, todos bajo la
        // MISMA autorizacion; para facturar se emite UNA cabecera por (autorizacion + codigo de
        // paquete) con el valor pactado una sola vez, y debajo van las lineas de detalle (valor 0)
        // de TODOS los lotes de esa autorizacion. Los servicios de paquete SIN autorizacion caen al
        // comportamiento anterior: una cabecera por LOTE.
        // CUPS/codigo externo = codigo de paquete (sin sufijo), descripcion = nombre del paquete,
        // Cantidad = 1, Valor = pactado (una vez por grupo). El resto de campos se clona de la
        // PRIMERA HC del grupo; las HC de detalle conservan su propio Cod. Asignacion (AS por
        // servicio).
        // IMP-101 ModoAtenciones: una fila por HC, sin cabecera de paquete.
        if (filtros.ModoAtenciones) { return hechos; }

        var paquetesHechos = hechos
            .Where(h => h.PaqueteInstanciaId is Guid && h.AsignacionLoteId is Guid)
            .ToList();
        if (paquetesHechos.Count == 0) { return hechos; }

        // Clave de agrupacion de la cabecera: por autorizacion+codigo si hay autorizacion; si no,
        // por lote (fallback). Se aplica identica a hechos y a asignaciones para que el pactado case.
        static string? NormAut(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) { return null; }
            var t = raw.Trim();
            return (t == "." || t == "-" || t == "0") ? null : t;
        }
        static string GrpKeyHecho(RelacionFacturasHecho h) =>
            NormAut(h.CodigoAutorizacion) is string aut
                ? $"A|{aut}|{h.PaqueteCodigo}"
                : $"L|{h.AsignacionLoteId}";
        static string GrpKeyAsig(Asignacion a) =>
            NormAut(a.CodigoAutorizacion) is string aut
                ? $"A|{aut}|{ServicioCodigo.Base(a.PaqueteCodigo)}"
                : $"L|{a.LoteId}";

        // Nombre del paquete: via el codigo CRUDO (con sufijo d/f, como lo guarda paquetes.codigo)
        // indexado por el codigo SIN sufijo (el que se muestra).
        var crudoPorStripped = asignacionesPorPac.Values
            .SelectMany(l => l)
            .Where(a => a.PaqueteInstanciaId is Guid && !string.IsNullOrWhiteSpace(a.PaqueteCodigo))
            .GroupBy(a => ServicioCodigo.Base(a.PaqueteCodigo) ?? "")
            .ToDictionary(g => g.Key, g => g.First().PaqueteCodigo!);
        var codigosCrudos = crudoPorStripped.Values.Distinct().ToList();
        var nombrePorCodigoCrudo = codigosCrudos.Count == 0
            ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            : await db.Paquetes.AsNoTracking()
                .Where(p => codigosCrudos.Contains(p.Codigo))
                .ToDictionaryAsync(p => p.Codigo, p => p.Nombre, StringComparer.OrdinalIgnoreCase, ct);

        // Pactado por GRUPO (una vez por autorizacion+codigo; o por lote si no hay autorizacion).
        var pactadoPorGrupo = asignacionesPorPac.Values
            .SelectMany(l => l)
            .Where(a => a.PaqueteInstanciaId is Guid && a.PaqueteValorPactado is decimal)
            .GroupBy(GrpKeyAsig)
            .ToDictionary(g => g.Key, g => g.Max(a => a.PaqueteValorPactado));

        // Consecutivo publico del LOTE (para la cabecera cuando el grupo es UN solo lote).
        var loteIds = paquetesHechos.Select(h => h.AsignacionLoteId!.Value).Distinct().ToList();
        var consecutivoPorLote = loteIds.Count == 0
            ? new Dictionary<Guid, long>()
            : await db.AsignacionLotes.AsNoTracking()
                .Where(l => loteIds.Contains(l.Id))
                .ToDictionaryAsync(l => l.Id, l => l.Consecutivo, ct);

        // Detalle agrupado por GRUPO, preservando el orden por fecha de `hechos`.
        var detallePorGrupo = paquetesHechos
            .GroupBy(GrpKeyHecho)
            .ToDictionary(g => g.Key, g => g.ToList());

        var ordenado = new List<RelacionFacturasHecho>(hechos.Count + detallePorGrupo.Count);
        var gruposEmitidos = new HashSet<string>();
        foreach (var h in hechos)
        {
            if (h.PaqueteInstanciaId is Guid && h.AsignacionLoteId is Guid)
            {
                var key = GrpKeyHecho(h);
                if (!gruposEmitidos.Add(key)) { continue; } // ya emitido con su grupo
                var detalles = detallePorGrupo[key];
                var primera = detalles[0];
                decimal? valor = pactadoPorGrupo.GetValueOrDefault(key);
                string? nombrePaquete = primera.PaqueteCodigo is string cod
                    && crudoPorStripped.TryGetValue(cod, out var crudo)
                        ? nombrePorCodigoCrudo.GetValueOrDefault(crudo)
                        : null;
                // Lotes distintos que agrupa la cabecera: si es UNO solo, conserva su consecutivo
                // (AS-NNNNNN) para el fallback de Cod. Asignacion; si son VARIOS, no hay consecutivo
                // unico. El Cod. Asignacion de la cabecera lo resuelve el builder: si hay
                // autorizacion muestra "Aut. <num>"; si no, ese consecutivo del unico lote.
                var lotesDelGrupo = detalles.Select(d => d.AsignacionLoteId!.Value).Distinct().ToList();
                Guid? loteCabecera = lotesDelGrupo.Count == 1 ? lotesDelGrupo[0] : (Guid?)null;
                long? consCabecera = loteCabecera is Guid lcid && consecutivoPorLote.TryGetValue(lcid, out var lc)
                    ? lc : (long?)null;

                var primaria = primera with
                {
                    EsLineaPaquetePrimaria = true,
                    // CUPS + Codigo Externo (ambos mapean de CupsCodigo) = codigo de paquete sin sufijo.
                    CupsCodigo = primera.PaqueteCodigo,
                    // Descripcion del procedimiento (mapea de NombreServicio ?? CupsDescripcion).
                    NombreServicio = nombrePaquete,
                    CupsDescripcion = nombrePaquete,
                    // Valor = pactado del grupo (una vez por autorizacion); cuota/copago no aplican.
                    ValorUnitario = valor,
                    ValorTotal = valor,
                    ValorCuotaModeradora = 0m,
                    ValorCopago = 0m,
                    // Un solo lote -> conserva su id/consecutivo (para el fallback AS-NNNNNN de
                    // Cod. Asignacion cuando no hay autorizacion); varios -> null.
                    AsignacionLoteId = loteCabecera,
                    AsignacionConsecutivo = consCabecera,
                };
                ordenado.Add(primaria);
                ordenado.AddRange(detalles);
            }
            else
            {
                // Servicio suelto, o HC de paquete sin lote resoluble (se deja tal cual, ya en 0).
                ordenado.Add(h);
            }
        }

        return ordenado;
    }

    /// <summary>
    /// IMP-69: contrato con que se factura la HC a la aseguradora filtrada, o null si la HC no
    /// es facturable a esa EPS. Manda la ASIGNACION de la HC:
    /// - EPS de la asignacion por su nombre (dato denormalizado, 100% resoluble en prod); si no
    ///   trae nombre, por su codigo de contrato. Si es OTRA EPS -> null.
    /// - Contrato: el de la asignacion si su codigo existe en esta EPS (y debe pasar el filtro de
    ///   contratos del snapshot); si el codigo no resuelve (p.ej. "subsidiado"), el contrato del
    ///   paciente con esta EPS.
    /// - Sin asignacion o sin EPS determinable: regla historica (contrato del paciente).
    /// </summary>
    internal static Guid? ResolverContratoDeLaHc(
        Asignacion? asig,
        string nombreAseguradoraNorm,
        IReadOnlyDictionary<string, ContratoAseguradora> contratoPorCodigo,
        Guid pacienteId,
        IReadOnlyDictionary<Guid, List<Guid>> pacContratosOrdenados,
        HashSet<Guid> contratoIdsPermitidos)
    {
        if (asig is null)
        {
            return ResolverContratoDelPaciente(pacienteId, pacContratosOrdenados, contratoIdsPermitidos);
        }
        var codigo = (asig.ContratoCodigo ?? "").Trim();
        var contratoAsig = codigo.Length > 0 && contratoPorCodigo.TryGetValue(codigo, out var c) ? c : null;
        var nombreAsig = NormalizarParaBusqueda(asig.AseguradoraNombre);
        if (nombreAsig.Length > 0)
        {
            if (!string.Equals(nombreAsig, nombreAseguradoraNorm, StringComparison.Ordinal)) { return null; }
        }
        else if (contratoAsig is null)
        {
            // Asignacion sin EPS determinable: regla historica.
            return ResolverContratoDelPaciente(pacienteId, pacContratosOrdenados, contratoIdsPermitidos);
        }
        if (contratoAsig is not null)
        {
            // El servicio se presto con ESTE contrato: si el snapshot filtra otros, no entra.
            return contratoIdsPermitidos.Contains(contratoAsig.Id) ? contratoAsig.Id : null;
        }
        return ResolverContratoDelPaciente(pacienteId, pacContratosOrdenados, contratoIdsPermitidos);
    }

    /// <summary>
    /// IMP-101 (ModoAtenciones): contrato con que se presto la HC, buscando entre TODAS las EPS.
    /// Mismo criterio de IMP-69 (manda la asignacion) pero sin EPS fija:
    /// - Asignacion con EPS por nombre conocida: el contrato de su codigo en esa EPS; si el codigo
    ///   no resuelve, el primer contrato del paciente con esa EPS (si no tiene, null: no se atribuye a otra).
    /// - Asignacion sin EPS determinable: su codigo de contrato en cualquier EPS.
    /// - Sin asignacion (o nada de lo anterior): el primer contrato del paciente (cualquier EPS).
    /// Null si no se puede resolver: la HC igual entra al informe, con columnas de EPS vacias.
    /// </summary>
    internal static Guid? ResolverContratoAtencion(
        Asignacion? asig,
        IReadOnlyDictionary<string, Guid> asegIdPorNombreNorm,
        IReadOnlyDictionary<(Guid, string), ContratoAseguradora> contratoPorAsegCodigo,
        IReadOnlyDictionary<Guid, ContratoAseguradora> contratoPorId,
        Guid pacienteId,
        IReadOnlyDictionary<Guid, List<Guid>> pacContratosOrdenados)
    {
        pacContratosOrdenados.TryGetValue(pacienteId, out var delPaciente);
        if (asig is not null)
        {
            var codigo = (asig.ContratoCodigo ?? "").Trim().ToUpperInvariant();
            var nombreAsig = NormalizarParaBusqueda(asig.AseguradoraNombre);
            if (nombreAsig.Length > 0 && asegIdPorNombreNorm.TryGetValue(nombreAsig, out var asegId))
            {
                if (codigo.Length > 0 && contratoPorAsegCodigo.TryGetValue((asegId, codigo), out var c)) { return c.Id; }
                var dePac = delPaciente?.FirstOrDefault(cid => contratoPorId.TryGetValue(cid, out var pc) && pc.AseguradoraId == asegId);
                // La EPS de la asignacion es conocida pero no hay contrato suyo: no se atribuye a otra EPS.
                return dePac is Guid g && g != Guid.Empty ? g : null;
            }
            else if (codigo.Length > 0)
            {
                var porCodigo = contratoPorAsegCodigo
                    .Where(kv => kv.Key.Item2 == codigo)
                    .Select(kv => kv.Value)
                    .OrderBy(x => x.CreatedAt)
                    .FirstOrDefault();
                if (porCodigo is not null) { return porCodigo.Id; }
            }
        }
        return delPaciente?.FirstOrDefault(cid => contratoPorId.ContainsKey(cid)) is Guid p && p != Guid.Empty ? p : null;
    }

    /// <summary>
    /// Devuelve el ContratoAseguradora.Id del paciente que apunta a la aseguradora
    /// filtrada (representada por <paramref name="contratoIdsPermitidos"/>).
    /// Recorre la lista N de contratos del paciente ordenada por Orden y
    /// devuelve el primero que matchee. Null si ninguno coincide.
    /// </summary>
    private static Guid? ResolverContratoDelPaciente(
        Guid pacienteId,
        IReadOnlyDictionary<Guid, List<Guid>> pacContratosOrdenados,
        HashSet<Guid> contratoIdsPermitidos)
    {
        if (!pacContratosOrdenados.TryGetValue(pacienteId, out var lista)) { return null; }
        foreach (var cid in lista)
        {
            if (contratoIdsPermitidos.Contains(cid)) { return cid; }
        }
        return null;
    }

    /// <summary>
    /// Elige el codigo de habilitacion REPS de sede entre el campo directo de la sede y la
    /// credencial de interop. Devuelve el mas COMPLETO (mas largo, ya trimmeado) para no
    /// perder el sufijo de sede de 2 digitos; empate de longitud -> el de interop
    /// (precedencia historica); si uno esta vacio, devuelve el otro; ambos vacios -> null.
    /// </summary>
    private static string? ElegirCodigoHabilitacion(string? directo, string? interop)
    {
        var d = string.IsNullOrWhiteSpace(directo) ? null : directo.Trim();
        var i = string.IsNullOrWhiteSpace(interop) ? null : interop.Trim();
        if (d is null) { return i; }
        if (i is null) { return d; }
        return d.Length > i.Length ? d : i;
    }

    // Nombre visible de un usuario (platform_user), mismo criterio que AsignacionService/
    // FacturacionSnapshotService: DisplayName -> nombres+apellidos -> Username -> Email.
    // Se usa para la columna "Listado firmas cargado por".
    private static string NombreUsuarioFirma(
        string? displayName, string? primerNombre, string? segundoNombre,
        string? primerApellido, string? segundoApellido, string? username, string email)
    {
        if (!string.IsNullOrWhiteSpace(displayName)) { return displayName.Trim(); }
        var full = string.Join(" ", new[] { primerNombre, segundoNombre, primerApellido, segundoApellido }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
        if (!string.IsNullOrWhiteSpace(full)) { return full; }
        if (!string.IsNullOrWhiteSpace(username)) { return username.Trim(); }
        return email;
    }

    // Normaliza para busqueda: trim + upper invariant + strip de diacriticos
    // (tildes/dieresis) para que "Perez" matchee "PÉREZ" y viceversa.
    private static string NormalizarParaBusqueda(string? s)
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

    /// <summary>Ultima validacion del agente revisor IA de una HC (columnas IA del snapshot).</summary>
    private sealed record ValidacionIaHc(string? Resultado, decimal? Confianza, int Hallazgos, string? Nota);

    /// <summary>Cantidad de hallazgos del log del agente (arreglo JSON). 0 si no hay o no se puede leer.</summary>
    internal static int ContarHallazgosIa(string? hallazgosJson)
    {
        // IMP-73: las observaciones (prefijo [Observacion]) no cuentan como hallazgos.
        return Visal.Application.Revision.Ia.HallazgosIa.Separar(hallazgosJson).Hallazgos.Count;
    }
}
