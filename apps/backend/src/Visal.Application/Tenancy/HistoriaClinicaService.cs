using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Revision;
using Visal.Application.Revision.Ia;
using Visal.Application.Tenancy.Forms;
using Visal.Domain.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

public sealed class HistoriaClinicaService(
    ITenantContext tenant,
    IAuditWriter audit,
    IRevisionPolicyService revPolicy,
    IRevisionKanbanService kanban,
    IPreRevisionIaQueue preRevisionQueue,
    IPreRevisionIaPendingStore preRevisionStore,
    IAtencionOrdenService atencionOrden,
    IAutorizacionTokenService tokenSvc,
    IApplicationDbContextFactory dbFactory,
    TimeProvider clock,
    IDocumentosRequeridosService? docsRequeridos = null) : IHistoriaClinicaService
{
    // Estabilizacion P0 (Ola 2 lecturas + Ola 4 escrituras): este servicio YA NO recibe un
    // IApplicationDbContext scoped del circuito. Cada metodo publico abre su propio contexto CORTO
    // por operacion (using var db = dbFactory.Create();) y los helpers privados reciben ese mismo
    // `db` por parametro, de modo que una operacion = un solo contexto que nadie mas comparte. Asi se
    // elimina el choque "A second operation was started on this context instance" en lecturas Y
    // escrituras. La auditoria y el token se escriben en ese contexto corto via los overloads
    // Write(db, ...) / ValidarYMarcarUsoAsync(db, ...) para que el SaveChanges de la operacion los
    // persista de forma atomica con la HC. CrearAsync/CopiarAsync persisten HC + pivote en un unico
    // SaveChanges (Ola 4 atomicidad, no mas HC huerfanas).
    public async Task<IReadOnlyList<HistoriaClinicaResumenDto>> ListarPorPacienteAsync(
        Guid pacienteId,
        DateOnly? desde = null, DateOnly? hasta = null,
        Guid? formDefinitionId = null,
        Guid? asignacionId = null,
        CancellationToken ct = default)
    {
        using var rdb = dbFactory.Create();
        var q = rdb.HistoriasClinicas.AsNoTracking()
            .Where(h => h.PacienteId == pacienteId);

        // Filtro por asignacion (atencion): solo HC ligadas a alguna sesion de esa
        // asignacion, via el pivote sesion-HC -> turno -> asignacion. Se aplica como
        // subconsulta para no traer todo y filtrar en memoria.
        if (asignacionId is Guid aid)
        {
            var hcIdsDeAsig =
                from p in rdb.AsignacionTurnoSesionHcs.AsNoTracking()
                join s in rdb.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
                join t in rdb.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
                where t.AsignacionId == aid
                select p.HistoriaClinicaId;
            q = q.Where(h => hcIdsDeAsig.Contains(h.Id));
        }

        // Limites del rango en hora LOCAL de Colombia (UTC-5), no en UTC: las fechas se
        // muestran en local, asi que una del rango 19:00-23:59 local cae en el dia UTC
        // siguiente y se filtraria un dia corrido si los limites fueran UTC.
        var bogota = TimeSpan.FromHours(-5);
        if (desde is DateOnly d)
        {
            var dStart = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), bogota).ToUniversalTime();
            q = q.Where(h => h.FechaApertura >= dStart);
        }
        if (hasta is DateOnly h2)
        {
            var dEnd = new DateTimeOffset(h2.ToDateTime(TimeOnly.MaxValue), bogota).ToUniversalTime();
            q = q.Where(h => h.FechaApertura <= dEnd);
        }
        if (formDefinitionId is Guid fid)
        {
            q = q.Where(h => h.FormDefinitionId == fid);
        }

        // Formatos que son "evolucion": su Codigo esta apuntado por el
        // FormatoEvolucionCodigo de algun formato de HC (modo terapia). Sirve para
        // etiquetar las sesiones 2..N en la lista de historias.
        var evolucionCodes = await rdb.FormDefinitions.AsNoTracking()
            .Where(f => f.FormatoEvolucionCodigo != null)
            .Select(f => f.FormatoEvolucionCodigo!)
            .Distinct()
            .ToListAsync(ct);

        var rows = await q
            .Join(rdb.FormDefinitions.AsNoTracking(), h => h.FormDefinitionId, f => f.Id, (h, f) => new { h, f })
            .OrderByDescending(x => x.h.FechaApertura)
            .Take(200)
            // EF Core traduce esto a SQL — el ctor debe llamarse con TODOS los
            // args (los expression trees no permiten opcionales), asi que
            // pasamos SesionNumero=null aqui y lo enriquecemos abajo con un
            // JOIN al pivote AsignacionTurnoSesionHc.
            .Select(x => new HistoriaClinicaResumenDto(
                x.h.Id, x.f.Id, x.f.Codigo, x.f.Nombre,
                x.h.Estado.ToString(), x.h.FechaApertura, x.h.FechaCierre,
                x.h.EspecialistaNombre, x.h.MotivoInactivacion, x.h.ProfesionalId,
                (int?)null, evolucionCodes.Contains(x.f.Codigo), (Guid?)null,
                x.h.Consecutivo, (long?)null, x.h.FechaAtencion))
            .ToListAsync(ct);

        // Enriquecer con SesionNumero (nGlobal cronologico) via el pivote
        // AsignacionTurnoSesionHc -> AsignacionTurnoSesion -> AsignacionTurno.
        // Regla 1 sesion <-> 1 HC (ver CrearAsync) hace que a lo sumo haya un
        // resultado por HC. NOTA: no leemos s.SessionNo (siempre 1 desde
        // Cantidad=1 por turno, task #147); calculamos la posicion del turno
        // dentro de su asignacion ordenando por CreatedAt asc (base 1) para
        // que el badge coincida con la parrilla /atencion y con /ordenes.
        if (rows.Count > 0)
        {
            var hcIds = rows.Select(r => r.Id).ToList();
            var pivotes = await rdb.AsignacionTurnoSesionHcs.AsNoTracking()
                .Where(p => hcIds.Contains(p.HistoriaClinicaId))
                .Join(rdb.AsignacionTurnoSesiones.AsNoTracking(),
                      p => p.SesionId, s => s.Id,
                      (p, s) => new { p.HistoriaClinicaId, s.AsignacionTurnoId })
                .ToListAsync(ct);
            var hcToTurno = pivotes
                .GroupBy(x => x.HistoriaClinicaId)
                .ToDictionary(g => g.Key, g => g.First().AsignacionTurnoId);
            var turnoIds = hcToTurno.Values.Distinct().ToList();
            var turnoToAsig = turnoIds.Count == 0
                ? new Dictionary<Guid, Guid>()
                : await rdb.AsignacionTurnos.AsNoTracking()
                    .Where(t => turnoIds.Contains(t.Id))
                    .Select(t => new { t.Id, t.AsignacionId })
                    .ToDictionaryAsync(x => x.Id, x => x.AsignacionId, ct);
            var asigIds = turnoToAsig.Values.Distinct().ToList();
            // Consecutivo publico AS-000045 POR SERVICIO: asignacion.Consecutivo.
            var asigToCons = asigIds.Count == 0
                ? new Dictionary<Guid, long>()
                : await rdb.Asignaciones.AsNoTracking()
                        .Where(a => asigIds.Contains(a.Id))
                        .Select(a => new { a.Id, a.Consecutivo })
                        .ToDictionaryAsync(x => x.Id, x => x.Consecutivo, ct);
            var turnoOrden = new Dictionary<Guid, int>();
            if (asigIds.Count > 0)
            {
                var todosTurnos = await rdb.AsignacionTurnos.AsNoTracking()
                    .Where(t => asigIds.Contains(t.AsignacionId))
                    .Select(t => new { t.Id, t.AsignacionId, t.CreatedAt, t.NumeroSesion })
                    .ToListAsync(ct);
                foreach (var grp in todosTurnos.GroupBy(x => x.AsignacionId))
                {
                    // El NumeroSesion PERSISTIDO manda (nace en Coordinacion y no se
                    // recomputa). Solo si un turno viejo quedara sin backfillear se
                    // cae al calculo por CreatedAt/Id como fallback — mismo criterio
                    // que la grilla /atencion y Ordenes, para que el badge coincida.
                    var lista = grp.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();
                    for (int i = 0; i < lista.Count; i++)
                    {
                        turnoOrden[lista[i].Id] = lista[i].NumeroSesion ?? (i + 1);
                    }
                }
            }
            rows = rows
                .Select(r =>
                {
                    if (!hcToTurno.TryGetValue(r.Id, out var turnoIdHc)) { return r; }
                    var nuevo = r;
                    if (turnoOrden.TryGetValue(turnoIdHc, out var nGlobal)) { nuevo = nuevo with { SesionNumero = nGlobal }; }
                    if (turnoToAsig.TryGetValue(turnoIdHc, out var asigId))
                    {
                        nuevo = nuevo with { AsignacionId = asigId };
                        if (asigToCons.TryGetValue(asigId, out var lc)) { nuevo = nuevo with { AsignacionConsecutivo = lc }; }
                    }
                    return nuevo;
                })
                .ToList();
        }

        return rows;
    }

    public async Task<HistoriaClinicaDetailDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        using var rdb = dbFactory.Create();
        var row = await rdb.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Id == id)
            .Join(rdb.FormDefinitions.AsNoTracking(), h => h.FormDefinitionId, f => f.Id, (h, f) => new { h, f })
            .Select(x => new HistoriaClinicaDetailDto(
                x.h.Id, x.h.PacienteId, x.f.Id, x.f.Codigo, x.f.Nombre, x.f.Version,
                x.f.SchemaJson, x.f.PrefillRoutesJson, x.h.ValoresJson,
                x.h.Estado.ToString(), x.h.FechaApertura, x.h.FechaCierre,
                x.h.EspecialistaNombre, x.h.MotivoInactivacion, x.h.ProfesionalId,
                x.h.RipsViaIngresoCodigo, x.h.RipsViaIngresoNombre,
                x.h.RipsFinalidadCodigo, x.h.RipsFinalidadNombre,
                x.h.RipsCausaExternaCodigo, x.h.RipsCausaExternaNombre,
                x.h.FechaAtencion, x.h.Consecutivo, (long?)null))
            .FirstOrDefaultAsync(ct);
        if (row is null) { return null; }

        // Consecutivo publico AS-000045 del SERVICIO al que pertenece la HC, via el
        // pivote sesion -> turno -> asignacion. Null si la HC no nacio de una asignacion
        // (p.ej. HC suelta). Se usa para imprimir "AS-000045" en el encabezado.
        var asigCons = await (
            from p in rdb.AsignacionTurnoSesionHcs.AsNoTracking()
            where p.HistoriaClinicaId == id
            join s in rdb.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in rdb.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join a in rdb.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
            select (long?)a.Consecutivo).FirstOrDefaultAsync(ct);
        if (asigCons is not null) { row = row with { AsignacionConsecutivo = asigCons }; }
        return row;
    }

    public async Task<IReadOnlyList<HistoriaEvolucionLigadaDto>> GetEvolucionesLigadasAsync(
        Guid primeraSesionHcId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var vacio = (IReadOnlyList<HistoriaEvolucionLigadaDto>)Array.Empty<HistoriaEvolucionLigadaDto>();

        // 1) La HC impresa debe ser de un formato de terapia: su FormDefinition
        //    declara FormatoEvolucionCodigo. Ese codigo (ej. PP-FO-85_R) es el
        //    formato de las HC cortas de las sesiones consecuentes; solo el formato
        //    completo (1ra sesion) lo trae, las evoluciones no. Asi, imprimir una
        //    evolucion no anexa nada (evoCod nulo) — correcto.
        var evoCod = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Id == primeraSesionHcId)
            .Join(db.FormDefinitions.AsNoTracking(),
                  h => h.FormDefinitionId, f => f.Id, (h, f) => f.FormatoEvolucionCodigo)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(evoCod)) { return vacio; }

        // 2) Asignacion de la HC via el pivote sesion -> turno -> asignacion.
        var asigId = await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(p => p.HistoriaClinicaId == primeraSesionHcId)
            .Join(db.AsignacionTurnoSesiones.AsNoTracking(),
                  p => p.SesionId, s => s.Id, (p, s) => s.AsignacionTurnoId)
            .Join(db.AsignacionTurnos.AsNoTracking(),
                  turnoId => turnoId, t => t.Id, (turnoId, t) => t.AsignacionId)
            .FirstOrDefaultAsync(ct);
        if (asigId == Guid.Empty) { return vacio; }

        // 3) HC de EVOLUCION (formato == evoCod) ligadas a CUALQUIER sesion de la
        //    misma asignacion, en estado Cerrada. Identificar por FORMATO (no por
        //    posicion de turno) es robusto a como se estructuren turnos/sesiones:
        //    una terapia real puede tener 1 turno con N sesiones (todas SessionNo=1)
        //    o N turnos. El scope por asignacion evita mezclar evoluciones de otra
        //    terapia del mismo paciente.
        var evoluciones = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join h in db.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
            join f in db.FormDefinitions.AsNoTracking() on h.FormDefinitionId equals f.Id
            where t.AsignacionId == asigId
                  && f.Codigo == evoCod
                  && h.Estado == HistoriaClinicaEstado.Cerrada
                  // Defensa: una HC nunca es su propia evolucion. Sin esto, un
                  // formato mal configurado que se declare a si mismo como
                  // FormatoEvolucionCodigo se auto-anexa y la logica anti-duplicados
                  // del listado impreso lo elimina (imprime "nada").
                  && h.Id != primeraSesionHcId
            select new
            {
                Detail = new HistoriaClinicaDetailDto(
                    h.Id, h.PacienteId, f.Id, f.Codigo, f.Nombre, f.Version,
                    f.SchemaJson, f.PrefillRoutesJson, h.ValoresJson,
                    h.Estado.ToString(), h.FechaApertura, h.FechaCierre,
                    h.EspecialistaNombre, h.MotivoInactivacion, h.ProfesionalId,
                    h.RipsViaIngresoCodigo, h.RipsViaIngresoNombre,
                    h.RipsFinalidadCodigo, h.RipsFinalidadNombre,
                    h.RipsCausaExternaCodigo, h.RipsCausaExternaNombre,
                    h.FechaAtencion, h.Consecutivo, (long?)null),
                // Numero de sesion RIGIDO del turno (nace en Coordinacion). Es la
                // fuente de verdad del "Sesion N", no el orden de digitacion.
                Sesion = t.NumeroSesion
            })
            .ToListAsync(ct);

        // Distinct por Id (una HC podria estar ligada a mas de una sesion). El numero
        // de sesion y el orden salen del campo RIGIDO numero_sesion (no de la fecha de
        // digitacion/apertura, que puede estar desordenada si se teclearon las notas
        // fuera de orden). Desempate por fecha de atencion. Si una evolucion no tiene
        // sesion rigida (legacy), cae al final y se numera de corrido como respaldo.
        var ordenadas = evoluciones
            .GroupBy(d => d.Detail.Id).Select(g => g.First())
            .OrderBy(d => d.Sesion ?? int.MaxValue)
            .ThenBy(d => d.Detail.FechaAtencion ?? d.Detail.FechaApertura)
            .ToList();
        var result = new List<HistoriaEvolucionLigadaDto>(ordenadas.Count);
        for (int i = 0; i < ordenadas.Count; i++)
        {
            result.Add(new HistoriaEvolucionLigadaDto(ordenadas[i].Sesion ?? (i + 2), ordenadas[i].Detail));
        }
        return result;
    }

    public async Task<EvolucionBaseDto?> GetBaseDeEvolucionAsync(Guid hcId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // 1) Formato de la HC impresa. Si es una evolucion, su Codigo es el
        //    FormatoEvolucionCodigo que declara el formato completo (1ra sesion).
        var formatoCod = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Id == hcId)
            .Join(db.FormDefinitions.AsNoTracking(),
                  h => h.FormDefinitionId, f => f.Id, (h, f) => f.Codigo)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(formatoCod)) { return null; }

        // 2) Asignacion de la HC (via pivote sesion -> turno -> asignacion).
        var asigId = await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(p => p.HistoriaClinicaId == hcId)
            .Join(db.AsignacionTurnoSesiones.AsNoTracking(),
                  p => p.SesionId, s => s.Id, (p, s) => s.AsignacionTurnoId)
            .Join(db.AsignacionTurnos.AsNoTracking(),
                  turnoId => turnoId, t => t.Id, (turnoId, t) => t.AsignacionId)
            .FirstOrDefaultAsync(ct);
        if (asigId == Guid.Empty) { return null; }

        // 3) HC BASE = la de la misma asignacion cuyo formato declara
        //    FormatoEvolucionCodigo == formatoCod (es la "completa" que apunta a este
        //    formato de evolucion). Si no existe, la HC no es una evolucion.
        var baseHcId = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join h in db.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
            join f in db.FormDefinitions.AsNoTracking() on h.FormDefinitionId equals f.Id
            where t.AsignacionId == asigId
                  && f.FormatoEvolucionCodigo == formatoCod
                  && h.Id != hcId
            select h.Id).FirstOrDefaultAsync(ct);
        if (baseHcId == Guid.Empty) { return null; }

        // 4) Numero de sesion: se reusa el mismo criterio/orden que el modo agrupado
        //    para que coincida exactamente con lo que imprime bajo la base.
        var evos = await GetEvolucionesLigadasAsync(baseHcId, ct);
        var sesion = evos.FirstOrDefault(e => e.Historia.Id == hcId)?.SesionNumero ?? 2;
        // Consecutivo publico de la HC base (para imprimir "HC: HC-000123").
        var baseCons = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Id == baseHcId).Select(h => h.Consecutivo).FirstOrDefaultAsync(ct);
        return new EvolucionBaseDto(baseHcId, sesion, baseCons);
    }

    public async Task<IReadOnlyDictionary<DateOnly, int>> GetSesionesPorFechaAtencionAsync(
        Guid anyHcId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var vacio = (IReadOnlyDictionary<DateOnly, int>)new Dictionary<DateOnly, int>();

        // Asignacion a la que pertenece la HC (via pivote sesion -> turno -> asignacion).
        var asigId = await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(p => p.HistoriaClinicaId == anyHcId)
            .Join(db.AsignacionTurnoSesiones.AsNoTracking(),
                  p => p.SesionId, s => s.Id, (p, s) => s.AsignacionTurnoId)
            .Join(db.AsignacionTurnos.AsNoTracking(),
                  turnoId => turnoId, t => t.Id, (turnoId, t) => t.AsignacionId)
            .FirstOrDefaultAsync(ct);
        if (asigId == Guid.Empty) { return vacio; }

        // Todas las HC de la asignacion con su fecha de atencion y el numero_sesion RIGIDO
        // de su turno. (Incluye la base: su fecha de atencion mapea a su sesion.)
        var filas = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join h in db.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
            where t.AsignacionId == asigId && t.NumeroSesion != null && h.FechaAtencion != null
            select new { Fecha = h.FechaAtencion!.Value, Sesion = t.NumeroSesion!.Value })
            .ToListAsync(ct);

        // Dia en hora de pared de Bogota (UTC-5); si dos sesiones caen el mismo dia, gana
        // la menor (la atencion mas temprana de ese dia).
        var bogota = TimeSpan.FromHours(-5);
        var map = new Dictionary<DateOnly, int>();
        foreach (var f in filas)
        {
            var dia = DateOnly.FromDateTime(f.Fecha.ToOffset(bogota).DateTime);
            if (!map.TryGetValue(dia, out var actual) || f.Sesion < actual) { map[dia] = f.Sesion; }
        }
        return map;
    }

    public async Task<long?> ResolverAsignacionConsecutivoPorTurnoAsync(Guid turnoId, CancellationToken ct = default)
    {
        using var rdb = dbFactory.Create();
        return await (
            from t in rdb.AsignacionTurnos.AsNoTracking()
            where t.Id == turnoId
            join a in rdb.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
            select (long?)a.Consecutivo).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<AsignacionHistoriaOpcionDto>> ListarAsignacionesConHistoriaAsync(
        Guid pacienteId, CancellationToken ct = default)
    {
        using var rdb = dbFactory.Create();
        // Asignaciones (atenciones) que tienen al menos una HC del paciente,
        // via el pivote sesion-HC -> turno -> asignacion.
        var asigIds = await (
            from p in rdb.AsignacionTurnoSesionHcs.AsNoTracking()
            join s in rdb.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in rdb.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join h in rdb.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
            where h.PacienteId == pacienteId
            select t.AsignacionId)
            .Distinct()
            .ToListAsync(ct);
        if (asigIds.Count == 0)
        {
            return Array.Empty<AsignacionHistoriaOpcionDto>();
        }

        var asigs = await rdb.Asignaciones.AsNoTracking()
            .Where(a => asigIds.Contains(a.Id))
            .Select(a => new { a.Id, a.NombreServicio, a.FechaInicio, a.Consecutivo })
            .ToListAsync(ct);

        // Codigo publico AS-000045 POR SERVICIO (a.Consecutivo) para la etiqueta del dropdown.
        return asigs
            .OrderByDescending(a => a.FechaInicio)
            .Select(a => new AsignacionHistoriaOpcionDto(
                a.Id,
                $"{a.NombreServicio} - {a.FechaInicio:dd/MM/yyyy} ({CodigoPublico.Asignacion(a.Consecutivo)})",
                a.FechaInicio))
            .ToList();
    }

    // IMP-77: candado por sesion de /atencion. La regla "1 HC activa por sesion" es
    // chequear-y-crear; dos aperturas simultaneas de la misma sesion la pasaban ambas
    // (incidente 2026-11-30: 3 HC en 10 ms). Se serializan dentro del proceso (prod corre
    // un solo contenedor); la segunda ve la HC de la primera y recibe el aviso de siempre.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _candadosSesion = new();

    public static string? ClaveCandadoSesion(Guid? sesionId, Guid? asignacionTurnoId, int? sessionNo) =>
        sesionId is Guid s ? "s:" + s.ToString("N")
        : asignacionTurnoId is Guid t && sessionNo is int n ? "t:" + t.ToString("N") + ":" + n
        : null;

    public static async Task<T> ConCandadoSesionAsync<T>(string? clave, Func<Task<T>> accion, CancellationToken ct)
    {
        if (clave is null) { return await accion(); }
        var sem = _candadosSesion.GetOrAdd(clave, _ => new SemaphoreSlim(1, 1));
        await sem.WaitAsync(ct);
        try { return await accion(); }
        finally { sem.Release(); }
    }

    public Task<HistoriaClinicaDetailDto> CrearAsync(CrearHistoriaRequest req, Guid actor, CancellationToken ct = default) =>
        ConCandadoSesionAsync(ClaveCandadoSesion(req.SesionId, req.AsignacionTurnoId, req.SessionNo),
            () => CrearCoreAsync(req, actor, ct), ct);

    private async Task<HistoriaClinicaDetailDto> CrearCoreAsync(CrearHistoriaRequest req, Guid actor, CancellationToken ct)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        using var db = dbFactory.Create();

        var formato = await db.FormDefinitions.AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == req.FormDefinitionId, ct)
            ?? throw new InvalidOperationException("Formato de historia no encontrado.");

        var paciente = await db.Pacientes.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == req.PacienteId, ct)
            ?? throw new InvalidOperationException("Paciente no encontrado.");

        // IMP-05 (Capa 8 Ola 5A, F2): vinculo opcional con el episodio. Sin EpisodioId no cambia nada.
        if (req.EpisodioId is Guid episodioId)
        {
            await ValidarEpisodioDeLaHistoriaAsync(db, episodioId, req.PacienteId, ct);
        }

        // RIPS Via de ingreso: se movio al modulo /asignacion (se captura una sola
        // vez por servicio contratado). Si la HC nace desde un turno, la Via viene
        // de la Asignacion como snapshot inmutable — la que envie el request se
        // ignora. Cuando no hay turno (HC libre desde admision), seguimos aceptando
        // la Via del request para no romper ese flujo.
        string? viaCodigoResuelto = req.RipsViaIngresoCodigo;
        string? viaNombreResuelto = req.RipsViaIngresoNombre;
        // Profesional de la HC: si el request no lo trae (algunos flujos de /atencion
        // no lo enviaban -> HCs con profesional NULL, incobrables/sin firma), lo
        // derivamos del turno como fuente de verdad. El turno SIEMPRE tiene profesional.
        Guid? profesionalResuelto = req.ProfesionalId;
        if (req.AsignacionTurnoId is Guid turnoId0)
        {
            var infoTurno = await (
                from t in db.AsignacionTurnos.AsNoTracking()
                join a in db.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
                where t.Id == turnoId0
                select new { a.RipsViaIngresoCodigo, a.RipsViaIngresoNombre, t.ProfesionalId })
                .FirstOrDefaultAsync(ct);
            if (infoTurno is not null)
            {
                if (!string.IsNullOrWhiteSpace(infoTurno.RipsViaIngresoCodigo))
                {
                    viaCodigoResuelto = infoTurno.RipsViaIngresoCodigo;
                    viaNombreResuelto = infoTurno.RipsViaIngresoNombre;
                }
                if ((profesionalResuelto is null || profesionalResuelto == Guid.Empty)
                    && infoTurno.ProfesionalId != Guid.Empty)
                {
                    profesionalResuelto = infoTurno.ProfesionalId;
                }
            }
        }

        // Validacion RIPS: Finalidad + Causa siempre; Via debe venir de la Asignacion
        // (o del request en flujos legacy).
        if (string.IsNullOrWhiteSpace(viaCodigoResuelto)
            || string.IsNullOrWhiteSpace(req.RipsFinalidadCodigo)
            || string.IsNullOrWhiteSpace(req.RipsCausaExternaCodigo))
        {
            throw new InvalidOperationException(
                "Debes indicar Via de ingreso (en la Asignacion), Finalidad de la consulta y Causa externa (datos RIPS obligatorios).");
        }

        // Resolvemos el Id de la sesion (AsignacionTurnoSesion). La UI /atencion
        // envia (AsignacionTurnoId, SessionNo) — la fila puede no existir aun
        // porque solo se crea al cerrar la sesion. La creamos aqui como parte
        // del flujo de apertura de HC para tener un ancla estable en el pivote.
        Guid? sesionResuelta = await ResolverOCrearSesionAsync(db, req.SesionId, req.AsignacionTurnoId, req.SessionNo, tid, ct);

        // Gate de orden secuencial /atencion: cuando la HC viene desde una sesion
        // programada, la UI ya bloqueo el boton pero validamos de nuevo aqui como
        // defensa contra clientes que evadan la UI (Blazor Server + eventos JS
        // manipulados, o llamadas via consola). Si el usuario tiene permiso
        // "atencion.saltar-orden" o es Owner/Admin, el servicio devuelve null y
        // pasamos libre.
        if (sesionResuelta is Guid sesionValidar)
        {
            var bloqueo = await atencionOrden.ValidarAperturaAsync(sesionValidar, actor, ct);
            if (bloqueo is not null)
            {
                throw new InvalidOperationException(bloqueo.Motivo);
            }

            // Regla 1 sesion <-> 1 HC ACTIVA: bloqueamos solo si ya existe una
            // HC no descartada. Si la HC previa fue Inactiva (descartada), el
            // profesional debe poder crear otra HC para la misma sesion — es
            // el flujo normal de "descartar y rehacer".
            var yaTieneHcActiva = await db.AsignacionTurnoSesionHcs
                .Join(db.HistoriasClinicas, p => p.HistoriaClinicaId, h => h.Id, (p, h) => new { p, h })
                .AnyAsync(x => x.p.SesionId == sesionValidar
                            && x.h.Estado != HistoriaClinicaEstado.Inactiva, ct);
            if (yaTieneHcActiva)
            {
                throw new InvalidOperationException(
                    "Ya existe una historia clinica activa para esta sesion. Consulta el historial del paciente para verla.");
            }
        }

        // ── Guardia "1 historia base por hilo" (modo terapia) ────────────────────
        // Si el formato pedido es un formato BASE que declara evolucion y el hilo
        // (paciente, formato base, profesional) ya tiene una historia base activa
        // —en la misma asignacion, o dentro de la ventana de puente por meses— NO se
        // puede abrir una segunda historia completa: se fuerza el formato de evolucion.
        // Es autoritativo: protege aunque el cliente mande el formato base (conteo de
        // sesion mal por numero_sesion NULL o asignacion multi-profesional, UI vieja,
        // o llamadas fuera de la UI).
        var formDefIdFinal = await ResolverFormatoPorHiloAsync(
            db, formato, req.PacienteId, profesionalResuelto, req.AsignacionTurnoId, ct);

        var entity = new HistoriaClinica
        {
            TenantId = tid,
            PacienteId = req.PacienteId,
            FormDefinitionId = formDefIdFinal,
            ValoresJson = string.IsNullOrWhiteSpace(req.ValoresJson) ? "{}" : req.ValoresJson,
            Estado = HistoriaClinicaEstado.Abierta,
            FechaApertura = DateTimeOffset.UtcNow,
            EspecialistaNombre = req.EspecialistaNombre,
            ProfesionalId = profesionalResuelto,
            RipsViaIngresoCodigo = viaCodigoResuelto,
            RipsViaIngresoNombre = viaNombreResuelto,
            RipsFinalidadCodigo = req.RipsFinalidadCodigo,
            RipsFinalidadNombre = req.RipsFinalidadNombre,
            RipsCausaExternaCodigo = req.RipsCausaExternaCodigo,
            RipsCausaExternaNombre = req.RipsCausaExternaNombre,
            EpisodioId = req.EpisodioId
        };
        db.HistoriasClinicas.Add(entity);

        // Ola 4 (P1) ATOMICIDAD: la HC y su pivote HC<->Sesion se persisten en UN SOLO
        // SaveChanges = una sola transaccion implicita de EF (todo-o-nada). Antes la HC se
        // guardaba aqui y el pivote en un SaveChanges posterior; si algo fallaba entre medias
        // (incluido el choque de concurrencia del P0) la HC quedaba SIN fila en
        // asignacion_turno_sesion_hcs = HC huerfana (no entra a facturacion/snapshots ni marca
        // la sesion). El Id de la HC ya esta asignado (Guid.CreateVersion7) antes de guardar.
        // Sin este pivote el modulo /atencion no puede marcar Completado ni bloquear el orden.
        if (sesionResuelta is Guid sesionId)
        {
            await AgregarPivoteSesionSiFaltaAsync(db, entity.Id, sesionId, tid, ct);
        }
        await db.SaveChangesAsync(ct);

        // Recalculo del flag Completado de la sesion DESPUES de persistir (lee datos ya guardados).
        // La HC nace Abierta -> la sesion queda Pendiente (Completado=false); se marcara Completada
        // cuando se llame CerrarAsync. Se mantiene por consistencia con las demas transiciones.
        if (sesionResuelta is Guid sesionIdRecalc)
        {
            await RecalcularCompletadoDeSesionAsync(db, sesionIdRecalc, ct);
        }

        return (await GetAsync(entity.Id, ct))!;
    }

    /// <summary>
    /// IMP-05 (Capa 8 Ola 5A, F2): el episodio existe en el tenant (query filter), es del mismo paciente, esta abierto
    /// (llego y no esta cerrado) y no es un NN sin reconciliar. Si no, rechazo con mensaje.
    /// </summary>
    private static async Task ValidarEpisodioDeLaHistoriaAsync(IApplicationDbContext db, Guid episodioId, Guid pacienteId, CancellationToken ct)
    {
        var ep = await db.Episodios.AsNoTracking().Where(e => e.Id == episodioId)
            .Select(e => new { e.PacienteId, e.Estado, e.Activo, e.EsNn }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El episodio de la historia no existe.");
        if (ep.PacienteId != pacienteId)
        {
            throw new InvalidOperationException("El episodio es de otro paciente: no se puede vincular la historia.");
        }
        if (!ep.Activo || ep.Estado == EpisodioEstado.Planned || Visal.Domain.Episodios.EpisodioTransicionValidator.EsTerminal(ep.Estado))
        {
            throw new InvalidOperationException("El episodio no esta abierto: no se puede vincular la historia.");
        }
        if (ep.EsNn)
        {
            throw new InvalidOperationException("El paciente del episodio es NN sin identificar: reconcilia su identidad antes de abrir la historia.");
        }
    }

    /// <summary>
    /// Decide el formato definitivo de una HC que nace en modo terapia. Si
    /// <paramref name="formatoBase"/> declara <c>FormatoEvolucionCodigo</c> y el hilo
    /// (paciente, formato base, profesional) ya tiene una historia base NO inactiva
    /// —en la misma asignacion, o con una atencion previa dentro de la ventana de
    /// <c>MesesPuente</c>— devuelve el Id del formato de EVOLUCION (fuerza evolucion).
    /// En cualquier otro caso devuelve el Id del formato base recibido. No lanza: ante
    /// la duda (sin profesional, sin formato de evolucion activo) deja el formato base.
    /// Replica la semantica del puente de AtencionProfesionalService (profesional exacto).
    /// </summary>
    private async Task<Guid> ResolverFormatoPorHiloAsync(
        IApplicationDbContext db, FormDefinition formatoBase, Guid pacienteId, Guid? profesionalId,
        Guid? asignacionTurnoId, CancellationToken ct)
    {
        // Solo aplica a formatos base que declaran evolucion (modo terapia).
        if (string.IsNullOrWhiteSpace(formatoBase.FormatoEvolucionCodigo)) { return formatoBase.Id; }
        // Sin profesional no se puede identificar el hilo -> lado seguro: base
        // (mismo criterio que el puente, que ignora HCs con profesional NULL).
        if (profesionalId is not Guid prof || prof == Guid.Empty) { return formatoBase.Id; }

        // Resolver el FormDefinition de evolucion activo (por codigo o codigo secundario).
        var evoCode = formatoBase.FormatoEvolucionCodigo!.Trim();
        var evoDefId = await db.FormDefinitions.AsNoTracking()
            .Where(f => f.Activo && (f.Codigo == evoCode || f.CodigoSecundario == evoCode))
            .Select(f => (Guid?)f.Id)
            .FirstOrDefaultAsync(ct);
        if (evoDefId is not Guid evoId) { return formatoBase.Id; }  // sin evolucion activa -> base

        // (A) Misma asignacion: ¿ya existe una base NO inactiva de este MISMO profesional
        //     y MISMO formato base? Entonces una sesion anterior ya abrio la base del hilo.
        if (asignacionTurnoId is Guid turnoId)
        {
            var asigId = await db.AsignacionTurnos.AsNoTracking()
                .Where(t => t.Id == turnoId)
                .Select(t => (Guid?)t.AsignacionId)
                .FirstOrDefaultAsync(ct);
            if (asigId is Guid aid)
            {
                var yaHayBaseEnAsignacion = await (
                    from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
                    join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
                    join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
                    join h in db.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
                    where t.AsignacionId == aid
                          && h.FormDefinitionId == formatoBase.Id
                          && h.ProfesionalId == prof
                          && h.Estado != HistoriaClinicaEstado.Inactiva
                    select h.Id).AnyAsync(ct);
                if (yaHayBaseEnAsignacion) { return evoId; }
            }
        }

        // (B) Puente por meses: hay una atencion previa del hilo (base o evolucion), NO
        //     inactiva, cuya ultima fecha de atencion cae dentro de la ventana deslizante
        //     medida desde la fecha de la nueva sesion (programada del turno; fallback hoy).
        if (formatoBase.MesesPuente is int mp && mp > 0)
        {
            var fechas = await db.HistoriasClinicas.AsNoTracking()
                .Where(h => h.PacienteId == pacienteId
                            && h.ProfesionalId == prof
                            && (h.FormDefinitionId == formatoBase.Id || h.FormDefinitionId == evoId)
                            && h.Estado != HistoriaClinicaEstado.Inactiva
                            && h.FechaAtencion != null)
                .Select(h => h.FechaAtencion!.Value)
                .ToListAsync(ct);
            if (fechas.Count > 0)
            {
                var ultima = fechas.Max();
                var fechaNuevaSesion = DateTimeOffset.UtcNow;
                if (asignacionTurnoId is Guid tId)
                {
                    var fIni = await db.AsignacionTurnos.AsNoTracking()
                        .Where(t => t.Id == tId)
                        .Select(t => t.FechaInicio)
                        .FirstOrDefaultAsync(ct);
                    if (fIni is DateOnly d)
                    {
                        fechaNuevaSesion = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
                    }
                }
                if (ultima >= fechaNuevaSesion.AddMonths(-mp)) { return evoId; }
            }
        }

        return formatoBase.Id;
    }

    public async Task<bool> GuardarValoresAsync(Guid id, string valoresJson, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.FirstOrDefaultAsync(h => h.Id == id, ct);
        if (e is null) { return false; }
        if (e.Estado != HistoriaClinicaEstado.Abierta)
        {
            throw new InvalidOperationException("Solo se pueden actualizar valores de historias abiertas.");
        }
        // Safety net: rellenar defaults ausentes segun el schema. Blinda contra
        // clientes viejos o flows que no pasen por el FormViewer nuevo con
        // hidratacion al abrir. Idempotente y sin sobrescribir vaciados
        // deliberados del doctor. Ver DefaultValuesHelper.HidratarDefaultsAusentes.
        e.ValoresJson = await EnriquecerConDefaultsAsync(db, e.FormDefinitionId, valoresJson, ct);
        // Prioridad de la fecha de atencion: (1) campo del cuerpo marcado
        // IsFechaAtencion -> (2) header "Ciudad y Fecha" (ambos los resuelve el
        // helper) -> (3) valor previo ya seteado -> (4) fecha de REGISTRO
        // (FechaApertura). Asi nunca queda null: si no hay cuerpo ni header, cae a
        // la fecha en que se abrio/registro la HC.
        e.FechaAtencion = await CalcularFechaAtencionAsync(db, e.FormDefinitionId, e.ValoresJson, ct)
                          ?? e.FechaAtencion ?? e.FechaApertura;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Guard reutilizable para los servicios de items (medicamentos,
    /// insumos, remisiones, RX, lab, etc.). AsNoTracking porque solo lee el
    /// estado; no debe interferir con entidades trackeadas del mismo DbContext
    /// scoped del circuito Blazor.</summary>
    public async Task<bool> EsAbiertaAsync(Guid historiaClinicaId, CancellationToken ct = default)
    {
        using var rdb = dbFactory.Create();
        return await rdb.HistoriasClinicas
            .AsNoTracking()
            .Where(h => h.Id == historiaClinicaId && h.Estado == HistoriaClinicaEstado.Abierta)
            .AnyAsync(ct);
    }

    public Task<bool> CerrarAsync(Guid id, string valoresJson, Guid actor, CancellationToken ct = default)
        => CerrarAsync(id, valoresJson, actor, PreRevisionAlCerrar.SegunPolitica, ct);

    public Task<bool> CerrarAsync(Guid id, string valoresJson, Guid actor, PreRevisionAlCerrar preRevision, CancellationToken ct = default)
        => CerrarAsync(id, valoresJson, actor, preRevision, motivoSinDocumentos: null, ct);

    public async Task<bool> CerrarAsync(Guid id, string valoresJson, Guid actor, PreRevisionAlCerrar preRevision, string? motivoSinDocumentos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.FirstOrDefaultAsync(h => h.Id == id, ct);
        if (e is null) { return false; }
        if (e.Estado == HistoriaClinicaEstado.Inactiva)
        {
            throw new InvalidOperationException("No se puede cerrar una historia inactiva.");
        }
        // IMP-116: cerrar una HC ya Cerrada no hace nada. Un segundo "Guardar definitivamente"
        // (doble clic, otra pestana) llega con el formulario ya vacio y borraba la nota.
        if (e.Estado == HistoriaClinicaEstado.Cerrada) { return true; }
        // IMP-66: orden secuencial tambien al CERRAR (no solo al abrir). Tras una reapertura
        // en bloque no se puede cerrar la sesion N con anteriores del mismo profesional abiertas.
        if (e.Estado == HistoriaClinicaEstado.Abierta && atencionOrden is not null)
        {
            var bloqueoOrden = await atencionOrden.ValidarCierreAsync(e.Id, actor, ct);
            if (bloqueoOrden is not null) { throw new CierreFueraDeOrdenException(bloqueoOrden.Motivo); }
        }
        // IMP-122: documentos que exige el formulario en esta sesion (ej. la lista de firmas). Sin ellos
        // solo se cierra con el permiso de excepcion y un motivo.
        var docsFaltan = docsRequeridos is null
            ? Array.Empty<DocumentoFaltanteCierreDto>()
            : await docsRequeridos.FaltantesAlCerrarAsync(e.Id, ct);
        if (docsFaltan.Count > 0
            && (string.IsNullOrWhiteSpace(motivoSinDocumentos) || !await docsRequeridos!.PuedeCerrarSinDocumentosAsync(actor, ct)))
        {
            throw new CierreSinDocumentosException(
                $"No se puede cerrar la historia sin este documento: {string.Join(", ", docsFaltan.Select(d => d.Categoria).Distinct())}.");
        }
        var estadoPrev = e.Estado;
        // Safety net al Cerrar: si el cliente mando JSON nuevo lo enriquecemos
        // con defaults; si no mando nada (Cerrar sin cambios), tambien
        // enriquecemos el JSON ya persistido — asi HCs viejas se blindan al
        // menos en el momento del cierre.
        var jsonBase = string.IsNullOrWhiteSpace(valoresJson) ? e.ValoresJson : valoresJson;
        e.ValoresJson = await EnriquecerConDefaultsAsync(db, e.FormDefinitionId, jsonBase, ct);
        // Refuerzo del FechaAtencion al Cerrar: recalcula desde el JSON final.
        // Preserva el valor previo si el nuevo calculo es null (para no perder
        // una fecha ya seteada si el doctor limpio los campos marcados al final).
        // Prioridad de la fecha de atencion: (1) campo del cuerpo marcado
        // IsFechaAtencion -> (2) header "Ciudad y Fecha" (ambos los resuelve el
        // helper) -> (3) valor previo ya seteado -> (4) fecha de REGISTRO
        // (FechaApertura). Asi nunca queda null: si no hay cuerpo ni header, cae a
        // la fecha en que se abrio/registro la HC.
        e.FechaAtencion = await CalcularFechaAtencionAsync(db, e.FormDefinitionId, e.ValoresJson, ct)
                          ?? e.FechaAtencion ?? e.FechaApertura;
        // Respaldo DURO del control de fecha de atencion: si la fecha quedo fuera del
        // limite del tipo de servicio y la HC no tiene una autorizacion (token) que la
        // cubra, abortamos el cierre ANTES de mutar estado/persistir. La UI lo captura y
        // abre el modal de token. (El enganche principal esta en el autoguardado.)
        var controlCierre = await EvaluarControlFechaAsync(db, e, actor, ct);
        if (controlCierre.RequiereToken)
        {
            throw new CierreRequiereAutorizacionException(controlCierre.Detalle
                ?? "La fecha de atencion excede el limite permitido. Requiere token de autorizacion.");
        }
        e.Estado = HistoriaClinicaEstado.Cerrada;
        e.FechaCierre = DateTimeOffset.UtcNow;
        // Auditoria antes de SaveChanges: audit.Write solo agrega la entrada al
        // DbContext; los cambios se persisten en el mismo SaveChangesAsync que
        // guarda la HC, garantizando atomicidad (mismo patron que el resto del
        // codebase — ver FormDefinitionService, WhatsAppLineService, etc.).
        audit.Write(db, actor, "historia-clinica.cerrar", nameof(HistoriaClinica), e.Id,
            previousValue: new { estado = estadoPrev.ToString() },
            newValue: new { estado = e.Estado.ToString(), fechaCierre = e.FechaCierre, pacienteId = e.PacienteId, formDefinitionId = e.FormDefinitionId, especialista = e.EspecialistaNombre },
            tenantId: e.TenantId);
        if (docsFaltan.Count > 0)
        {
            audit.Write(db, actor, "historia-clinica.cerrar-sin-documentos", nameof(HistoriaClinica), e.Id,
                previousValue: null,
                newValue: new { documentos = docsFaltan.Select(d => d.Categoria).ToArray() },
                tenantId: e.TenantId, reason: motivoSinDocumentos!.Trim());
        }
        // Persistir el nuevo estado ANTES del recalculo — el recalculo consulta
        // db.HistoriasClinicas para decidir si la sesion pasa a Completada; si
        // guardamos despues, la query lee el estado viejo (Abierta) y no marca
        // la sesion. Mismo patron en Reabrir/Descartar/Activar mas abajo.
        await db.SaveChangesAsync(ct);
        await RecalcularCompletadoDeSesionesVinculadasAsync(db, e.Id, ct);

        // Capa 08 Ola 4 — trigger automatico del ciclo de revision al cerrar la HC.
        // Solo si el tenant tiene `AutoTriggerCierre = true` en `RevisionPolicy`.
        // El default es false, asi que ningun tenant existente ve cambios sin haberlo
        // activado explicitamente. El boton "Enviar a revision" en el modal HC sigue
        // como fallback manual — SolicitarSiFaltaAsync es idempotente.
        //
        // Si el trigger falla (BD, tenant sin policy, servicio caido), NO revertimos
        // el cierre — la HC ya quedo cerrada y el motivo clinico es prioritario.
        // Se registra en auditoria como evento aparte para que el operador pueda
        // reintentarlo manualmente desde el modal HC.
        try
        {
            var policy = await revPolicy.GetAsync(ct);
            // Auditoria al cerrar (Atencion): Omitir = ya se audito y se registra aparte (sin doble
            // costo); Forzar = la auditoria no alcanzo a terminar -> sigue en segundo plano.
            var abrirCiclo = preRevision == PreRevisionAlCerrar.Forzar
                             || (preRevision == PreRevisionAlCerrar.SegunPolitica && policy.AutoTriggerCierre);
            var encolarIa = preRevision == PreRevisionAlCerrar.Forzar
                            || (preRevision == PreRevisionAlCerrar.SegunPolitica && policy.PreRevisionIAAutoTrigger);
            if (abrirCiclo)
            {
                var rev = await kanban.SolicitarSiFaltaAsync(e.Id, actor, ct);

                // Capa 08 Ola 5 — trigger automatico IA. Se ejecuta solo si el operador
                // encendio `PreRevisionIAAutoTrigger` en la policy.
                //
                // Ola 8 RC8e — encolamos en vez de ejecutar sincrono. El worker
                // consume del channel y ejecuta el orquestador en su scope propio;
                // asi el usuario recupera el control apenas la HC persistio, sin
                // esperar al proveedor de IA (que puede tardar segundos por retry).
                // El worker maneja sus propios errores; si el channel falla al
                // encolar (imposible en unbounded, pero por robustez) el cierre
                // sigue OK y solo pierde la pre-revision automatica.
                // IMP-114: en una sede sin auditoria IA activa no se gasta el agente en segundo plano.
                if (encolarIa && await Revision.Ia.PreRevisionIaService.SedeActivaAsync(db, policy, e.Id, ct))
                {
                    try
                    {
                        // Ola 9 RC9c — persistimos primero en la staging table.
                        // Si el proceso muere entre INSERT y el WriteAsync del
                        // channel, el startup del worker relee la tabla y
                        // reencola. Si el proceso muere despues del Write pero
                        // antes de que el worker consuma, tambien: la fila
                        // sigue viva hasta que el worker haga Delete al terminar.
                        var job = new PreRevisionIaJob(e.TenantId, rev.Id, actor);
                        var pendingId = await preRevisionStore.InsertAsync(job, ct);
                        await preRevisionQueue.EnqueueAsync(job with { PendingId = pendingId }, ct);
                    }
                    catch (Exception qEx)
                    {
                        audit.Write(db, actor, "historia-clinica.prerevision-ia-queue-fail", nameof(HistoriaClinica), e.Id,
                            previousValue: null,
                            newValue: new { revisionId = rev.Id, error = qEx.Message, exceptionType = qEx.GetType().Name },
                            tenantId: e.TenantId);
                        await db.SaveChangesAsync(ct);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            audit.Write(db, actor, "historia-clinica.trigger-revision-fail", nameof(HistoriaClinica), e.Id,
                previousValue: null,
                newValue: new { error = ex.Message, exceptionType = ex.GetType().Name },
                tenantId: e.TenantId);
            await db.SaveChangesAsync(ct);
        }

        return true;
    }

    public async Task<bool> ReabrirAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.FirstOrDefaultAsync(h => h.Id == id, ct);
        if (e is null) { return false; }
        if (e.Estado != HistoriaClinicaEstado.Cerrada)
        {
            throw new InvalidOperationException("Solo se puede reabrir una historia que este Cerrada.");
        }
        var fechaCierrePrev = e.FechaCierre;
        e.Estado = HistoriaClinicaEstado.Abierta;
        e.FechaCierre = null;
        // Auditoria critica: reabrir una HC cerrada es una accion administrativa
        // que debe quedar trazada — que usuario reabrio, cuando, sobre que HC
        // y de que paciente. En caso de disputas clinicas o auditoria externa
        // (SOAT, Supersalud) este es el rastro para reconstruir el flujo.
        audit.Write(db, actor, "historia-clinica.reabrir", nameof(HistoriaClinica), e.Id,
            previousValue: new { estado = HistoriaClinicaEstado.Cerrada.ToString(), fechaCierre = fechaCierrePrev },
            newValue: new { estado = e.Estado.ToString(), pacienteId = e.PacienteId, formDefinitionId = e.FormDefinitionId, especialista = e.EspecialistaNombre },
            tenantId: e.TenantId);
        // La HC volvio a Abierta: si era la unica Cerrada en las sesiones vinculadas,
        // esas sesiones vuelven a Pendiente. Save antes del recalc (ver CerrarAsync).
        await db.SaveChangesAsync(ct);
        await RecalcularCompletadoDeSesionesVinculadasAsync(db, e.Id, ct);
        return true;
    }

    public async Task<bool> SetFolioPorHcAsync(Guid hcId, bool esFolio, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Resuelve la(s) asignacion(es) de la HC via el pivote sesion->turno->asignacion
        // y marca/desmarca EsFolio. Afecta la asignacion completa (todas sus HCs), que es
        // lo esperado: "esta asignacion es un folio". Las folio no caen en RelacionFacturas.
        var asigIds = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            where p.HistoriaClinicaId == hcId
            join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            select t.AsignacionId).Distinct().ToListAsync(ct);
        if (asigIds.Count == 0) { return false; }
        var asigs = await db.Asignaciones.Where(a => asigIds.Contains(a.Id)).ToListAsync(ct);
        foreach (var a in asigs) { a.EsFolio = esFolio; a.UpdatedBy = actor; }
        await db.SaveChangesAsync(ct);
        return asigs.Count > 0;
    }

    public async Task<string?> MotivoBloqueoDescartarAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await MotivoBloqueoDescartarAsync(db, id, actor, ct);
    }

    /// <summary>IMP-110: regla de bloqueo del descarte por tipo de servicio (ver la interfaz).</summary>
    private async Task<string?> MotivoBloqueoDescartarAsync(IApplicationDbContext db, Guid hcId, Guid actor, CancellationToken ct)
    {
        var info = await ResolverTurnoAsigDeHcAsync(db, hcId, ct);
        if (info is null) { return null; } // HC suelta: sin tipo, sin bloqueo.
        var cod = (info.Value.Tipo ?? info.Value.Modulo ?? "").Trim().ToUpperInvariant();
        if (cod.Length == 0) { return null; }
        // Tolerante al plural del tipo en la asignacion (mismo criterio que el control de cierre).
        var candidatos = CandidatosCodigoTipo(cod);
        var tipos = await db.CatalogosTipoServicio.AsNoTracking()
            .Where(c => candidatos.Contains(c.Codigo.ToUpper()))
            .Select(c => new { Codigo = c.Codigo.ToUpper(), c.Nombre, c.PermiteDescartarHc })
            .ToListAsync(ct);
        var tipo = tipos.OrderBy(c => c.Codigo == cod ? 0 : 1).FirstOrDefault();
        if (tipo is null || tipo.PermiteDescartarHc) { return null; }
        // Excepciones: Owner/Admin/plataforma y el permiso del rol (TieneAsync), y el rol "Administrador".
        if (await PermisosUsuario.TieneAsync(db, actor, PermisosUsuario.DescartarBloqueado, ct)) { return null; }
        var rolNombre = await (
            from u in db.TenantUsers.AsNoTracking()
            join r in db.Roles.AsNoTracking() on u.RolId equals r.Id
            where u.PlatformUserId == actor
            select r.Nombre).FirstOrDefaultAsync(ct);
        if (string.Equals(rolNombre, "Administrador", StringComparison.OrdinalIgnoreCase)) { return null; }
        return $"El tipo de servicio {tipo.Nombre} no permite descartar historias clinicas. Solicitalo a un administrador.";
    }

    public async Task<bool> DescartarAsync(Guid id, string? motivo, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.FirstOrDefaultAsync(h => h.Id == id, ct);
        if (e is null) { return false; }
        // IMP-110: el bloqueo por tipo de servicio se valida en el servidor (no solo en el boton). Aplica
        // al Descartar de Atencion (HC Abierta); la inactivacion de HC Cerradas desde Ordenes Clinicas
        // (correccion de facturacion, con permiso de reabrir) no cambia.
        if (e.Estado == HistoriaClinicaEstado.Abierta
            && await MotivoBloqueoDescartarAsync(db, id, actor, ct) is string bloqueo)
        {
            throw new InvalidOperationException(bloqueo);
        }
        var estadoPrev = e.Estado;
        e.Estado = HistoriaClinicaEstado.Inactiva;
        e.MotivoInactivacion = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        e.FechaCierre = DateTimeOffset.UtcNow;
        audit.Write(db, actor, "historia-clinica.descartar", nameof(HistoriaClinica), e.Id,
            previousValue: new { estado = estadoPrev.ToString() },
            newValue: new { estado = e.Estado.ToString(), motivo = e.MotivoInactivacion, fechaCierre = e.FechaCierre, pacienteId = e.PacienteId },
            tenantId: e.TenantId);
        // HC descartada: si era la unica Cerrada de sus sesiones vinculadas,
        // las sesiones vuelven a Pendiente. Save antes del recalc (ver CerrarAsync).
        await db.SaveChangesAsync(ct);
        await RecalcularCompletadoDeSesionesVinculadasAsync(db, e.Id, ct);
        return true;
    }

    public async Task<bool> ActivarAsync(Guid id, string? motivo, Guid actor, CancellationToken ct = default)
    {
        // IMP-84: mismo candado por sesion que Crear/Copiar (IMP-77), para que una reactivacion y
        // una creacion simultaneas en la misma sesion no dejen dos historias vivas.
        Guid? sesionId;
        using (var rdb = dbFactory.Create())
        {
            sesionId = await rdb.AsignacionTurnoSesionHcs.AsNoTracking()
                .Where(p => p.HistoriaClinicaId == id)
                .Select(p => (Guid?)p.SesionId)
                .FirstOrDefaultAsync(ct);
        }
        return await ConCandadoSesionAsync(ClaveCandadoSesion(sesionId, null, null),
            () => ActivarCoreAsync(id, motivo, actor, ct), ct);
    }

    /// <summary>
    /// IMP-84: consecutivo de OTRA historia no inactiva ligada a alguna de las sesiones de esta
    /// historia (null si no hay). Reactivar una historia descartada cuando el profesional ya
    /// rehizo la sesion dejaba dos (o tres) historias vivas en el mismo cupo: Ordenes Clinicas
    /// las mostraba como sesiones repetidas.
    /// </summary>
    public static async Task<long?> OtraHistoriaVivaEnSesionAsync(IApplicationDbContext db, Guid historiaId, CancellationToken ct)
    {
        var sesiones = db.AsignacionTurnoSesionHcs
            .Where(p => p.HistoriaClinicaId == historiaId)
            .Select(p => p.SesionId);
        return await db.AsignacionTurnoSesionHcs
            .Where(p => sesiones.Contains(p.SesionId) && p.HistoriaClinicaId != historiaId)
            .Join(db.HistoriasClinicas, p => p.HistoriaClinicaId, h => h.Id, (p, h) => h)
            .Where(h => h.Estado != HistoriaClinicaEstado.Inactiva)
            .OrderBy(h => h.Consecutivo)
            .Select(h => (long?)h.Consecutivo)
            .FirstOrDefaultAsync(ct);
    }

    private async Task<bool> ActivarCoreAsync(Guid id, string? motivo, Guid actor, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.FirstOrDefaultAsync(h => h.Id == id, ct);
        if (e is null) { return false; }
        if (e.Estado != HistoriaClinicaEstado.Inactiva)
        {
            throw new InvalidOperationException("Solo se puede activar una historia que este Inactiva.");
        }
        if (await OtraHistoriaVivaEnSesionAsync(db, e.Id, ct) is long otra)
        {
            throw new InvalidOperationException(
                $"No se puede reactivar: esta sesion ya tiene la historia HC-{otra:D6} activa. " +
                "Si la correcta es esta, primero inactiva la HC-" + otra.ToString("D6") + ".");
        }
        var motivoPrev = e.MotivoInactivacion;
        var fechaCierrePrev = e.FechaCierre;
        e.Estado = HistoriaClinicaEstado.Abierta;
        e.FechaCierre = null;
        e.MotivoInactivacion = null;
        // Auditoria administrativa: reactivar una HC descartada es tan sensible
        // como reabrir una Cerrada — deja rastro de quien lo hizo, motivo del
        // reingreso al flujo y el motivo original del descarte.
        audit.Write(db, actor, "historia-clinica.activar", nameof(HistoriaClinica), e.Id,
            previousValue: new { estado = HistoriaClinicaEstado.Inactiva.ToString(), motivoInactivacion = motivoPrev, fechaCierre = fechaCierrePrev },
            newValue: new { estado = e.Estado.ToString(), motivoActivacion = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim(), pacienteId = e.PacienteId },
            tenantId: e.TenantId);
        // La HC volvio al flujo (Abierta) desde Inactiva: si estaba sirviendo como
        // "Completado=true" por alguna razon en el pivote, ahora ya no cuenta.
        // Save antes del recalc (ver CerrarAsync).
        await db.SaveChangesAsync(ct);
        await RecalcularCompletadoDeSesionesVinculadasAsync(db, e.Id, ct);
        return true;
    }

    public async Task<Guid?> BuscarUltimaAbiertaPorPacienteAsync(Guid pacienteId, CancellationToken ct = default)
    {
        // Si hay varias abiertas (raro pero posible si el profesional cerro sesion
        // sin cerrar la HC), tomamos la mas reciente.
        using var rdb = dbFactory.Create();
        return await rdb.HistoriasClinicas.AsNoTracking()
            .Where(h => h.PacienteId == pacienteId && h.Estado == HistoriaClinicaEstado.Abierta)
            .OrderByDescending(h => h.FechaApertura)
            .Select(h => (Guid?)h.Id)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<Guid?> BuscarAbiertaDelProfesionalAsync(Guid pacienteId, Guid profesionalId, Guid formDefinitionId, CancellationToken ct = default)
    {
        // Reanudar HC en curso: solo cuenta una abierta del mismo profesional
        // sobre el mismo formato. Si hay varias (raro), la mas reciente.
        // OJO: este lookup NO distingue la sesion. Solo debe usarse cuando el
        // modal se abre SIN contexto de sesion. Cuando viene desde /atencion
        // (con AsignacionTurnoId + SessionNo) hay que usar
        // BuscarAbiertaDeSesionAsync — de lo contrario, un paciente con varias
        // sesiones del mismo formato (p.ej. notas de enfermeria) hace que el
        // modal reanude/ cierre una sesion distinta a la que el usuario abrio.
        // Ola 2 (P0): contexto corto propio (lectura en apertura de modal).
        using var rdb = dbFactory.Create();
        return await rdb.HistoriasClinicas.AsNoTracking()
            .Where(h => h.PacienteId == pacienteId
                     && h.ProfesionalId == profesionalId
                     && h.FormDefinitionId == formDefinitionId
                     && h.Estado == HistoriaClinicaEstado.Abierta)
            .OrderByDescending(h => h.FechaApertura)
            .Select(h => (Guid?)h.Id)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<Guid?> BuscarAbiertaDeSesionAsync(Guid asignacionTurnoId, int sessionNo, CancellationToken ct = default)
    {
        if (asignacionTurnoId == Guid.Empty || sessionNo < 1) { return null; }
        // Ola 2 (P0): contexto corto propio (lectura en apertura de modal).
        using var rdb = dbFactory.Create();
        // 1) Resolver la sesion concreta (AsignacionTurnoSesion) del turno+numero.
        var sesionId = await rdb.AsignacionTurnoSesiones.AsNoTracking()
            .Where(s => s.AsignacionTurnoId == asignacionTurnoId && s.SessionNo == sessionNo)
            .Select(s => (Guid?)s.Id)
            .FirstOrDefaultAsync(ct);
        if (sesionId is not Guid sid) { return null; }
        // 2) HC ABIERTA vinculada EXACTAMENTE a esa sesion via el pivote. Asi el
        //    modal reanuda solo la HC de la sesion que el usuario abrio, no
        //    cualquier otra abierta del mismo (paciente+profesional+formato).
        //    Si hubiera varias abiertas para la misma sesion (raro), la mas reciente.
        return await rdb.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(p => p.SesionId == sid)
            .Join(rdb.HistoriasClinicas.AsNoTracking(),
                  p => p.HistoriaClinicaId, h => h.Id, (p, h) => h)
            .Where(h => h.Estado == HistoriaClinicaEstado.Abierta)
            .OrderByDescending(h => h.FechaApertura)
            .Select(h => (Guid?)h.Id)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<string?> MotivoBloqueoCierreAsync(Guid historiaClinicaId, Guid actor, CancellationToken ct = default)
        => (await atencionOrden.ValidarCierreAsync(historiaClinicaId, actor, ct))?.Motivo;

    public async Task<IReadOnlyList<Guid>> ListarHcIdsDeSesionAsync(Guid asignacionTurnoId, int sessionNo, CancellationToken ct = default)
    {
        if (asignacionTurnoId == Guid.Empty || sessionNo < 1) { return Array.Empty<Guid>(); }
        using var rdb = dbFactory.Create();
        var sesionIds = rdb.AsignacionTurnoSesiones.AsNoTracking()
            .Where(s => s.AsignacionTurnoId == asignacionTurnoId && s.SessionNo == sessionNo)
            .Select(s => s.Id);
        return await rdb.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(p => sesionIds.Contains(p.SesionId))
            .Select(p => p.HistoriaClinicaId)
            .Distinct()
            .ToListAsync(ct);
    }

    public async Task<string?> GetNitIpsAsync(Guid historiaClinicaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var sedeAsignacion = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            where p.HistoriaClinicaId == historiaClinicaId
            join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join a in db.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
            select a.Sucursal).FirstOrDefaultAsync(ct);
        if (!string.IsNullOrWhiteSpace(sedeAsignacion))
        {
            var nombre = sedeAsignacion.Trim().ToUpper();
            var nit = await db.Sucursales.AsNoTracking()
                .Where(x => x.Nombre.Trim().ToUpper() == nombre)
                .Select(x => x.Nit).FirstOrDefaultAsync(ct);
            if (!string.IsNullOrWhiteSpace(nit)) { return nit.Trim(); }
            return null;
        }
        // Sin asignacion (HC libre): sede de atencion del paciente.
        var nitPaciente = await (
            from h in db.HistoriasClinicas.AsNoTracking()
            where h.Id == historiaClinicaId
            join pa in db.Pacientes.AsNoTracking() on h.PacienteId equals pa.Id
            join su in db.Sucursales.AsNoTracking() on pa.SedeAtencionId equals su.Id
            select su.Nit).FirstOrDefaultAsync(ct);
        return string.IsNullOrWhiteSpace(nitPaciente) ? null : nitPaciente.Trim();
    }

    public Task<HistoriaClinicaDetailDto?> CopiarAsync(CopiarHistoriaRequest req, Guid actor, CancellationToken ct = default) =>
        ConCandadoSesionAsync(ClaveCandadoSesion(req.SesionId, req.AsignacionTurnoId, req.SessionNo),
            () => CopiarCoreAsync(req, actor, ct), ct);

    private async Task<HistoriaClinicaDetailDto?> CopiarCoreAsync(CopiarHistoriaRequest req, Guid actor, CancellationToken ct)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        using var db = dbFactory.Create();

        // Cargar la HC origen — sirve tanto para copiar sus campos base como para
        // validar que existe y pertenece al tenant (via Query Filter).
        var source = await db.HistoriasClinicas.AsNoTracking()
            .FirstOrDefaultAsync(h => h.Id == req.SourceHistoriaId, ct);
        if (source is null) { return null; }
        if (source.Estado == HistoriaClinicaEstado.Inactiva)
        {
            throw new InvalidOperationException("No se puede copiar una historia inactiva.");
        }

        // Sesion DESTINO: la que se esta atendiendo AHORA (contexto de /atencion),
        // NUNCA la de la HC origen. Si viene contexto, se valida y se liga igual que
        // una HC creada normal (gate de orden secuencial + regla "1 HC activa por
        // sesion") para que la copia no deje la sesion huerfana ni duplique HC. Si no
        // viene contexto, la copia no se liga (el llamador en /atencion lo bloquea).
        var sesionDestino = await ResolverOCrearSesionAsync(db, req.SesionId, req.AsignacionTurnoId, req.SessionNo, tid, ct);
        if (sesionDestino is Guid sesionValidar)
        {
            var bloqueo = await atencionOrden.ValidarAperturaAsync(sesionValidar, actor, ct);
            if (bloqueo is not null) { throw new InvalidOperationException(bloqueo.Motivo); }

            var yaTieneHcActiva = await db.AsignacionTurnoSesionHcs
                .Join(db.HistoriasClinicas, p => p.HistoriaClinicaId, h => h.Id, (p, h) => new { p, h })
                .AnyAsync(x => x.p.SesionId == sesionValidar
                            && x.h.Estado != HistoriaClinicaEstado.Inactiva, ct);
            if (yaTieneHcActiva)
            {
                throw new InvalidOperationException(
                    "Ya existe una historia clinica activa para esta sesion. Consulta el historial del paciente para verla.");
            }
        }

        // Crear la copia. Estrategia:
        //   - Estado siempre Abierta y FechaApertura = ahora (es una HC nueva).
        //   - Profesional/Especialista: usar los del actor si vienen; si no, heredar los del origen.
        //   - RIPS: se heredan del origen — el doctor no tiene que re-elegirlos.
        //   - ValoresJson: se copia tal cual del origen. El frontend correra el prefill de
        //     paciente/sistema/firmas DESPUES para que refresque fecha/hora/medico logueado y
        //     "gane" sobre los valores copiados en esas keys (los campos clinicos libres se
        //     preservan porque el prefill no los toca).
        var ahora = DateTimeOffset.UtcNow;
        var nueva = new HistoriaClinica
        {
            TenantId = tid,
            PacienteId = source.PacienteId,
            FormDefinitionId = source.FormDefinitionId,
            ValoresJson = string.IsNullOrWhiteSpace(source.ValoresJson) ? "{}" : source.ValoresJson,
            Estado = HistoriaClinicaEstado.Abierta,
            FechaApertura = ahora,
            EspecialistaNombre = req.EspecialistaNombre ?? source.EspecialistaNombre,
            ProfesionalId = req.ProfesionalId ?? source.ProfesionalId,
            RipsViaIngresoCodigo = source.RipsViaIngresoCodigo,
            RipsViaIngresoNombre = source.RipsViaIngresoNombre,
            RipsFinalidadCodigo = source.RipsFinalidadCodigo,
            RipsFinalidadNombre = source.RipsFinalidadNombre,
            RipsCausaExternaCodigo = source.RipsCausaExternaCodigo,
            RipsCausaExternaNombre = source.RipsCausaExternaNombre
        };
        db.HistoriasClinicas.Add(nueva);

        // Ola 4 (P1) ATOMICIDAD: pivote HC<->sesion en el MISMO SaveChanges que la HC copia (ver
        // CrearAsync). Antes se guardaba la HC y LUEGO el pivote en un SaveChanges aparte -> ventana
        // en la que la copia quedaba huerfana (no entraba a facturacion/snapshots ni marcaba la
        // sesion). La sesion ya fue validada arriba. El SaveChanges se hace mas abajo, junto con las
        // colecciones clonadas y la auditoria, para que toda la copia sea una sola transaccion.
        if (sesionDestino is Guid sesionLink)
        {
            await AgregarPivoteSesionSiFaltaAsync(db, nueva.Id, sesionLink, tid, ct);
        }

        // Clonar las 7 colecciones clinicas. Cada item nuevo lleva Id fresco + HistoriaClinicaId
        // apuntando a la HC copia. Escalas / Documentos NO se copian: son adjuntos con fecha propia.
        var meds = await db.HistoriaClinicaMedicamentos.AsNoTracking()
            .Where(x => x.HistoriaClinicaId == source.Id).ToListAsync(ct);
        foreach (var m in meds)
        {
            db.HistoriaClinicaMedicamentos.Add(new HistoriaClinicaMedicamento
            {
                TenantId = tid, HistoriaClinicaId = nueva.Id,
                MedicamentoId = m.MedicamentoId,
                NombreMedicamento = m.NombreMedicamento,
                CodigoMedicamento = m.CodigoMedicamento,
                Cantidad = m.Cantidad, Frecuencia = m.Frecuencia,
                Dias = m.Dias, Posologia = m.Posologia,
                Observacion = m.Observacion, MipresUrl = m.MipresUrl,
                Orden = m.Orden
            });
        }
        var insumos = await db.HistoriaClinicaInsumos.AsNoTracking()
            .Where(x => x.HistoriaClinicaId == source.Id).ToListAsync(ct);
        foreach (var i in insumos)
        {
            db.HistoriaClinicaInsumos.Add(new HistoriaClinicaInsumo
            {
                TenantId = tid, HistoriaClinicaId = nueva.Id,
                Codigo = i.Codigo, Descripcion = i.Descripcion,
                Cantidad = i.Cantidad, Observaciones = i.Observaciones,
                MipresUrl = i.MipresUrl, Orden = i.Orden
            });
        }
        var rems = await db.HistoriaClinicaRemisiones.AsNoTracking()
            .Where(x => x.HistoriaClinicaId == source.Id).ToListAsync(ct);
        foreach (var r in rems)
        {
            db.HistoriaClinicaRemisiones.Add(new HistoriaClinicaRemision
            {
                TenantId = tid, HistoriaClinicaId = nueva.Id,
                Capitulo = r.Capitulo,
                EspecialidadCodigo = r.EspecialidadCodigo,
                EspecialidadNombre = r.EspecialidadNombre,
                Cantidad = r.Cantidad, Motivo = r.Motivo, Orden = r.Orden
            });
        }
        var incs = await db.HistoriaClinicaIncapacidades.AsNoTracking()
            .Where(x => x.HistoriaClinicaId == source.Id).ToListAsync(ct);
        foreach (var x in incs)
        {
            db.HistoriaClinicaIncapacidades.Add(new HistoriaClinicaIncapacidad
            {
                TenantId = tid, HistoriaClinicaId = nueva.Id,
                Motivo = x.Motivo,
                FechaDesde = x.FechaDesde, FechaHasta = x.FechaHasta,
                Dias = x.Dias, Tipo = x.Tipo, Orden = x.Orden
            });
        }
        var certs = await db.HistoriaClinicaCertificaciones.AsNoTracking()
            .Where(x => x.HistoriaClinicaId == source.Id).ToListAsync(ct);
        foreach (var c in certs)
        {
            db.HistoriaClinicaCertificaciones.Add(new HistoriaClinicaCertificacion
            {
                TenantId = tid, HistoriaClinicaId = nueva.Id,
                Titulo = c.Titulo, Contenido = c.Contenido, Orden = c.Orden
            });
        }
        var ords = await db.HistoriaClinicaOrdenesServicio.AsNoTracking()
            .Where(x => x.HistoriaClinicaId == source.Id).ToListAsync(ct);
        foreach (var o in ords)
        {
            db.HistoriaClinicaOrdenesServicio.Add(new HistoriaClinicaOrdenServicio
            {
                TenantId = tid, HistoriaClinicaId = nueva.Id,
                ServicioContratoId = o.ServicioContratoId,
                CodigoServicio = o.CodigoServicio,
                Descripcion = o.Descripcion,
                Cantidad = o.Cantidad, Observaciones = o.Observaciones,
                Orden = o.Orden
            });
        }
        var exts = await db.HistoriaClinicaOrdenesExternas.AsNoTracking()
            .Where(x => x.HistoriaClinicaId == source.Id).ToListAsync(ct);
        foreach (var e in exts)
        {
            db.HistoriaClinicaOrdenesExternas.Add(new HistoriaClinicaOrdenExterna
            {
                TenantId = tid, HistoriaClinicaId = nueva.Id,
                Tipo = e.Tipo, Codigo = e.Codigo,
                Descripcion = e.Descripcion,
                Cantidad = e.Cantidad, Observaciones = e.Observaciones,
                Orden = e.Orden
            });
        }

        // Enriquecer los valores copiados con defaults ausentes por si el schema
        // evoluciono despues de que se guardo la HC origen. Idempotente.
        nueva.ValoresJson = await EnriquecerConDefaultsAsync(db, nueva.FormDefinitionId, nueva.ValoresJson, ct);
        // FechaAtencion se recalcula sobre el JSON copiado — hereda la del origen
        // si el schema no cambio. Si no hay cuerpo ni header, cae a la fecha de
        // registro (FechaApertura) en vez de quedar null (misma prioridad que Cerrar/Guardar).
        nueva.FechaAtencion = await CalcularFechaAtencionAsync(db, nueva.FormDefinitionId, nueva.ValoresJson, ct)
                              ?? nueva.FechaApertura;

        audit.Write(db, actor, "historia-clinica.copiar", nameof(HistoriaClinica), nueva.Id,
            previousValue: null,
            newValue: new
            {
                origenId = source.Id,
                formDefinitionId = nueva.FormDefinitionId,
                pacienteId = nueva.PacienteId,
                items = new
                {
                    medicamentos = meds.Count,
                    insumos = insumos.Count,
                    remisiones = rems.Count,
                    incapacidades = incs.Count,
                    certificaciones = certs.Count,
                    ordenesServicio = ords.Count,
                    ordenesExternas = exts.Count
                }
            },
            tenantId: tid);
        // Ola 4 (P1): un unico SaveChanges persiste HC + pivote + colecciones clonadas + auditoria
        // de forma atomica (todo-o-nada). El recalculo del Completado de la sesion va DESPUES de
        // guardar porque lee datos ya commiteados.
        await db.SaveChangesAsync(ct);
        if (sesionDestino is Guid sesionRecalc)
        {
            await RecalcularCompletadoDeSesionAsync(db, sesionRecalc, ct);
        }

        return await GetAsync(nueva.Id, ct);
    }

    /// <summary>
    /// Resuelve la sesion destino de una HC que nace desde /atencion: si viene
    /// <paramref name="sesionId"/> lo devuelve tal cual; si no, la ubica por
    /// (<paramref name="asignacionTurnoId"/>, <paramref name="sessionNo"/>) y la
    /// CREA si aun no existe (la fila de sesion solo se materializa al cerrar, asi
    /// que la anclamos aqui para tener pivote estable). Devuelve null cuando no hay
    /// contexto suficiente para resolverla (la HC quedaria sin ligar). Compartido
    /// por <c>CrearAsync</c> y <c>CopiarAsync</c> para no duplicar la regla.
    /// </summary>
    private async Task<Guid?> ResolverOCrearSesionAsync(IApplicationDbContext db, Guid? sesionId, Guid? asignacionTurnoId, int? sessionNo, Guid tid, CancellationToken ct)
    {
        if (sesionId is Guid sid) { return sid; }
        if (asignacionTurnoId is Guid atId && sessionNo is int sno && sno >= 1)
        {
            var existente = await db.AsignacionTurnoSesiones
                .FirstOrDefaultAsync(s => s.AsignacionTurnoId == atId && s.SessionNo == sno, ct);
            if (existente is not null) { return existente.Id; }
            var nueva = new AsignacionTurnoSesion
            {
                TenantId = tid,
                AsignacionTurnoId = atId,
                SessionNo = sno,
                Completado = false
            };
            db.AsignacionTurnoSesiones.Add(nueva);
            try
            {
                await db.SaveChangesAsync(ct);
                return nueva.Id;
            }
            catch (DbUpdateException)
            {
                // Carrera: otra apertura casi simultanea creo la misma sesion primero y el indice
                // unico ux_asignacion_turno_sesiones_turno_no rechazo esta. Se descarta la fila
                // pendiente y se reusa la que gano (ancla unica para todas las HC de la sesion).
                db.ChangeTracker.Entries<AsignacionTurnoSesion>()
                    .Where(e => e.Entity.Id == nueva.Id).ToList()
                    .ForEach(e => e.State = EntityState.Detached);
                var ganadora = await db.AsignacionTurnoSesiones.AsNoTracking()
                    .Where(s => s.AsignacionTurnoId == atId && s.SessionNo == sno)
                    .Select(s => (Guid?)s.Id)
                    .FirstOrDefaultAsync(ct);
                if (ganadora is Guid g) { return g; }
                throw;
            }
        }
        return null;
    }

    /// <summary>
    /// Agrega (si falta) el pivote AsignacionTurnoSesionHc que liga la HC con su sesion de
    /// /atencion. NO hace SaveChanges ni recalcula: el llamador persiste el pivote en el MISMO
    /// SaveChanges que la HC para que sean atomicos, y recalcula el Completado DESPUES de guardar.
    /// Ola 4 (P1): antes esta rutina guardaba el pivote en un SaveChanges propio, separado del de
    /// la HC; una falla entre ambos (incluido el choque de concurrencia del P0) dejaba la HC
    /// huerfana (fila en historias_clinicas sin fila en asignacion_turno_sesion_hcs). El Id de la
    /// HC ya viene asignado (Guid.CreateVersion7 en el ctor de la entidad), asi que no hace falta
    /// guardar la HC antes para conocerlo. El chequeo de existencia protege ante reintentos/carreras
    /// (indice unico sesion_id + hc_id).
    /// </summary>
    private async Task AgregarPivoteSesionSiFaltaAsync(IApplicationDbContext db, Guid historiaClinicaId, Guid sesionId, Guid tenantId, CancellationToken ct)
    {
        var yaExiste = await db.AsignacionTurnoSesionHcs
            .AnyAsync(p => p.SesionId == sesionId && p.HistoriaClinicaId == historiaClinicaId, ct);
        if (!yaExiste)
        {
            db.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc
            {
                TenantId = tenantId,
                SesionId = sesionId,
                HistoriaClinicaId = historiaClinicaId
            });
        }
    }

    /// <summary>
    /// Recalcula el flag Completado de todas las sesiones vinculadas a
    /// <paramref name="historiaClinicaId"/> via el pivote. Se llama despues de
    /// cambiar el estado de la HC (Cerrar/Reabrir/Descartar/Activar) para que
    /// la parrilla /atencion refleje si la sesion sigue Pendiente o pasa a
    /// Completada.
    ///
    /// Definicion: sesion.Completado = true si al menos UNA HC vinculada esta
    /// en estado Cerrada. HC Abierta o Inactiva NO cuentan como completada.
    /// </summary>
    private async Task RecalcularCompletadoDeSesionesVinculadasAsync(IApplicationDbContext db, Guid historiaClinicaId, CancellationToken ct)
    {
        var sesionIds = await db.AsignacionTurnoSesionHcs
            .Where(p => p.HistoriaClinicaId == historiaClinicaId)
            .Select(p => p.SesionId)
            .ToListAsync(ct);
        foreach (var sesionId in sesionIds)
        {
            await RecalcularCompletadoDeSesionAsync(db, sesionId, ct);
        }
    }

    private async Task RecalcularCompletadoDeSesionAsync(IApplicationDbContext db, Guid sesionId, CancellationToken ct)
    {
        var sesion = await db.AsignacionTurnoSesiones.FirstOrDefaultAsync(s => s.Id == sesionId, ct);
        if (sesion is null) { return; }
        var deberiaEstarCompletada = await db.AsignacionTurnoSesionHcs
            .Where(p => p.SesionId == sesionId)
            .Join(db.HistoriasClinicas, p => p.HistoriaClinicaId, h => h.Id, (_, h) => h.Estado)
            .AnyAsync(estado => estado == HistoriaClinicaEstado.Cerrada, ct);
        if (sesion.Completado != deberiaEstarCompletada)
        {
            sesion.Completado = deberiaEstarCompletada;
            // Al pasar de Pendiente a Completada, si la sesion nunca fue
            // registrada via RegistrarSesionAsync (viene default(DateOnly)),
            // fijamos la fecha con el momento del cierre — asi la parrilla
            // /atencion muestra la fecha real del cierre en vez de 0001-01-01.
            // No sobreescribimos cuando ya venia con fecha (registro manual
            // previo del profesional o import).
            if (deberiaEstarCompletada && sesion.FechaAtencion == default)
            {
                sesion.FechaAtencion = DateOnly.FromDateTime(DateTime.Today);
            }
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Deserializa <paramref name="valoresJson"/>, aplica defaults ausentes
    /// segun el schema del FormDefinition, y devuelve el JSON re-serializado.
    /// Si el schema no se puede cargar o no aplica nada nuevo, devuelve el
    /// JSON original saneado ({} para blanco). Los tenants sin schema (imposible
    /// en la practica pero defensivo) obtienen el JSON tal cual.
    /// </summary>
    private async Task<string> EnriquecerConDefaultsAsync(IApplicationDbContext db, Guid formDefinitionId, string? valoresJson, CancellationToken ct)
    {
        var jsonSaneado = string.IsNullOrWhiteSpace(valoresJson) ? "{}" : valoresJson;

        var schemaJson = await db.FormDefinitions.AsNoTracking()
            .Where(f => f.Id == formDefinitionId)
            .Select(f => f.SchemaJson)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(schemaJson)) { return jsonSaneado; }

        Dictionary<string, string?>? valores;
        try
        {
            valores = JsonSerializer.Deserialize<Dictionary<string, string?>>(jsonSaneado)
                      ?? new Dictionary<string, string?>();
        }
        catch
        {
            // JSON malformado: no arriesgamos data, lo dejamos como llego.
            return jsonSaneado;
        }

        var schema = FormSchema.FromJson(schemaJson);
        var cambio = DefaultValuesHelper.HidratarDefaultsAusentes(valores, schema);
        if (!cambio) { return jsonSaneado; }

        return JsonSerializer.Serialize(valores);
    }

    /// <summary>
    /// Carga el schema del FormDefinition, parsea el JSON de valores y devuelve
    /// la fecha calculada por <see cref="FechaAtencionHelper"/>. null si no hay
    /// campos marcados con IsFechaAtencion o ninguno tiene valor.
    /// </summary>
    private async Task<DateTimeOffset?> CalcularFechaAtencionAsync(IApplicationDbContext db, Guid formDefinitionId, string? valoresJson, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(valoresJson)) { return null; }
        var schemaJson = await db.FormDefinitions.AsNoTracking()
            .Where(f => f.Id == formDefinitionId)
            .Select(f => f.SchemaJson)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(schemaJson)) { return null; }
        Dictionary<string, string?>? valores;
        try
        {
            valores = JsonSerializer.Deserialize<Dictionary<string, string?>>(valoresJson);
        }
        catch { return null; }
        if (valores is null) { return null; }
        var schema = FormSchema.FromJson(schemaJson);
        return FechaAtencionHelper.Calcular(schema, valores);
    }

    // ─────────────────────────────────────────────────────────────────────────────
    //  Control de cierre de HC por PATRON del tipo de servicio (configurable por agencia en
    //  /config/tipos-servicio, ver PatronCierreHc):
    //   - LIBRE: sin control.
    //   - MISMO_DIA: la HC se registra/cierra el mismo dia (Colombia) de la fecha de atencion.
    //   - HORAS_ATENCION: a mas tardar N horas despues de la fecha de atencion.
    //   - OPORTUNIDAD (historico): 1a sesion max N DIAS desde la coordinacion (turno.CreatedAt);
    //     siguientes, la fecha no puede estar mas de N HORAS antes de ahora (backdating).
    //  Si se viola y la HC no esta autorizada para esa fecha (token o solicitud aprobada) ->
    //  RequiereToken. Usuarios con historias.sin-control-cierre (coordinadores) u Owner/Admin
    //  quedan exentos, igual que los profesionales y servicios excluidos (IMP-113).
    // ─────────────────────────────────────────────────────────────────────────────

    private static readonly TimeSpan ControlBogotaOffset = TimeSpan.FromHours(-5);

    /// <summary>Resuelve (NumeroSesion, coordinacion=turno.CreatedAt, AsignacionId, Tipo, Modulo)
    /// de la asignacion ligada a la HC via pivote sesion-HC -> sesion -> turno -> asignacion.
    /// Toma el turno de menor NumeroSesion. null si la HC no esta ligada a ninguna sesion.</summary>
    private async Task<(int NumeroSesion, DateTimeOffset Coordinacion, Guid AsignacionId, string? Tipo, string? Modulo)?>
        ResolverTurnoAsigDeHcAsync(IApplicationDbContext db, Guid hcId, CancellationToken ct)
    {
        var fila = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join a in db.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
            where p.HistoriaClinicaId == hcId
            orderby (t.NumeroSesion ?? int.MaxValue), t.CreatedAt, t.Id
            select new { Num = t.NumeroSesion, t.CreatedAt, AsigId = a.Id, a.TipoServicio, a.Modulo })
            .FirstOrDefaultAsync(ct);
        if (fila is null) { return null; }
        return (fila.Num ?? 1, fila.CreatedAt, fila.AsigId, fila.TipoServicio, fila.Modulo);
    }

    private async Task<ControlFechaAtencionDto> EvaluarControlFechaAsync(IApplicationDbContext db, HistoriaClinica e, Guid? actor, CancellationToken ct)
    {
        if (e.FechaAtencion is not DateTimeOffset fecha)
        {
            return new ControlFechaAtencionDto(false, null, null, null, null);
        }
        // Exentos (coordinadores, Owner/Admin): el control no aplica.
        if (actor is Guid act && act != Guid.Empty
            && await PermisosUsuario.TieneAsync(db, act, PermisosUsuario.SinControlCierre, ct))
        {
            return new ControlFechaAtencionDto(false, null, null, null, fecha);
        }
        var info = await ResolverTurnoAsigDeHcAsync(db, e.Id, ct);
        if (info is null)
        {
            // HC suelta (sin sesion): no hay tipo/coordinacion -> sin control.
            return new ControlFechaAtencionDto(false, null, null, null, fecha);
        }
        var (numeroSesion, coordinacion, asignacionId, tipo, modulo) = info.Value;

        var cod = (tipo ?? modulo ?? "").Trim().ToUpperInvariant();
        if (cod.Length == 0) { return new ControlFechaAtencionDto(false, null, null, asignacionId, fecha); }
        // Tolerante al plural del tipo en la asignacion (TERAPIAS -> TERAPIA, CONSULTAS ->
        // CONSULTA): el exacto gana; si no existe, se usa el singular.
        var candidatos = CandidatosCodigoTipo(cod);
        var lims = await db.CatalogosTipoServicio.AsNoTracking()
            .Where(c => candidatos.Contains(c.Codigo.ToUpper()))
            .Select(c => new { c.Id, Codigo = c.Codigo.ToUpper(), c.LimiteDiasPrimeraSesion, c.LimiteHorasSesionesSiguientes, c.PatronCierre, c.HorasLimiteCierre })
            .ToListAsync(ct);
        var lim = lims.OrderBy(c => c.Codigo == cod ? 0 : 1).FirstOrDefault();
        if (lim is null) { return new ControlFechaAtencionDto(false, null, null, asignacionId, fecha); }
        var patron = PatronCierreHc.Efectivo(lim.PatronCierre, lim.LimiteDiasPrimeraSesion, lim.LimiteHorasSesionesSiguientes);

        bool viola = false; string? unidad = null; string? detalle = null;
        if (patron == PatronCierreHc.Libre)
        {
            return new ControlFechaAtencionDto(false, null, null, asignacionId, fecha);
        }
        if (patron == PatronCierreHc.MismoDia)
        {
            var fBog = fecha.ToOffset(ControlBogotaOffset).Date;
            var hoyBog = clock.GetUtcNow().ToOffset(ControlBogotaOffset).Date;
            if (hoyBog > fBog)
            {
                viola = true; unidad = "dias";
                detalle = $"Para este tipo de servicio la historia se debe cerrar el mismo dia de la atencion ({fBog:dd/MM/yyyy}); hoy es {hoyBog:dd/MM/yyyy}.";
            }
        }
        else if (patron == PatronCierreHc.HorasAtencion)
        {
            if (lim.HorasLimiteCierre is int hl)
            {
                var horas = (clock.GetUtcNow() - fecha).TotalHours;
                if (horas > hl)
                {
                    viola = true; unidad = "horas";
                    detalle = $"Para este tipo de servicio la historia se debe cerrar a mas tardar {hl} hora(s) despues de la atencion; han pasado {Math.Floor(horas)} hora(s).";
                }
            }
        }
        else if (numeroSesion <= 1)
        {
            if (lim.LimiteDiasPrimeraSesion is int dd)
            {
                var fBog = fecha.ToOffset(ControlBogotaOffset).Date;
                var cBog = coordinacion.ToOffset(ControlBogotaOffset).Date;
                var dias = (fBog - cBog).Days;
                if (dias > dd)
                {
                    viola = true; unidad = "dias";
                    detalle = $"La fecha de atencion ({fBog:dd/MM/yyyy}) supera el limite de {dd} dia(s) desde la coordinacion ({cBog:dd/MM/yyyy}): lleva {dias} dia(s).";
                }
            }
        }
        else if (lim.LimiteHorasSesionesSiguientes is int hh)
        {
            var horas = (clock.GetUtcNow() - fecha).TotalHours;
            if (horas > hh)
            {
                viola = true; unidad = "horas";
                detalle = $"La fecha de atencion esta {Math.Floor(horas)} hora(s) antes de ahora y supera el limite de {hh} hora(s) para sesiones de seguimiento.";
            }
        }

        if (!viola) { return new ControlFechaAtencionDto(false, unidad, null, asignacionId, fecha); }

        // IMP-113: profesionales y servicios excluidos del control en /config/tipos-servicio.
        if (await ExcepcionCierreService.AplicaAsync(db, actor, e.ProfesionalId, lim.Id, asignacionId, ct))
        {
            return new ControlFechaAtencionDto(false, unidad, null, asignacionId, fecha);
        }

        // Autorizada para esta MISMA fecha (token o solicitud aprobada)?
        var autorizada = e.AutorizacionFechaTokenId != null && e.AutorizacionFechaAutorizada == fecha;
        if (autorizada) { return new ControlFechaAtencionDto(false, unidad, detalle, asignacionId, fecha); }

        // Ultima solicitud del profesional para ESTA fecha (pendiente / rechazada).
        var sol = await db.AutorizacionSolicitudes.AsNoTracking()
            .Where(s => s.HistoriaClinicaId == e.Id && s.FechaAtencion == fecha && s.Tipo == AutorizacionSolicitudTipo.FechaAtencion)
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new { s.Estado, s.Respuesta, s.RespuestaHtml, s.CreatedAt })
            .FirstOrDefaultAsync(ct);
        string? solEstado = sol?.Estado switch
        {
            AutorizacionSolicitudEstado.Pendiente => "Pendiente",
            AutorizacionSolicitudEstado.Rechazada => "Rechazada",
            _ => null,
        };
        return new ControlFechaAtencionDto(true, unidad, detalle, asignacionId, fecha,
            solEstado, solEstado == "Rechazada" ? sol!.Respuesta : null, solEstado is null ? null : sol!.CreatedAt,
            solEstado == "Rechazada" ? sol!.RespuestaHtml : null);
    }

    /// <summary>Codigos de catalogo candidatos para el tipo de una asignacion: el exacto y, si
    /// termina en S, su singular (TERAPIAS -> TERAPIA).</summary>
    internal static List<string> CandidatosCodigoTipo(string cod)
    {
        var l = new List<string> { cod };
        if (cod.Length > 1 && cod.EndsWith('S')) { l.Add(cod[..^1]); }
        return l;
    }

    public async Task<ControlFechaAtencionDto> EvaluarControlFechaAsync(Guid hcId, Guid? actor = null, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.AsNoTracking().FirstOrDefaultAsync(h => h.Id == hcId, ct);
        if (e is null) { return new ControlFechaAtencionDto(false, null, null, null, null); }
        return await EvaluarControlFechaAsync(db, e, actor, ct);
    }

    public async Task<AutorizarFechaResult> SolicitarAutorizacionFechaAsync(
        Guid hcId, string motivo, string? conceptoNombre, string? actorNombre, Guid actor, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { return new AutorizarFechaResult(false, "Sin tenant activo."); }
        var mot = (motivo ?? "").Trim();
        if (mot.Length == 0) { return new AutorizarFechaResult(false, "Escribe el motivo de la solicitud."); }
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.AsNoTracking().FirstOrDefaultAsync(h => h.Id == hcId, ct);
        if (e is null) { return new AutorizarFechaResult(false, "Historia clinica no encontrada."); }
        var ctrl = await EvaluarControlFechaAsync(db, e, actor, ct);
        if (!ctrl.RequiereToken || ctrl.FechaAtencion is not DateTimeOffset fecha)
        {
            return new AutorizarFechaResult(true, "La historia ya no requiere autorizacion.");
        }
        if (ctrl.SolicitudEstado == "Pendiente")
        {
            return new AutorizarFechaResult(true, "Ya hay una solicitud pendiente para esta historia.");
        }
        var sol = new AutorizacionSolicitud
        {
            TenantId = tid,
            HistoriaClinicaId = e.Id,
            AsignacionId = ctrl.AsignacionId,
            FechaAtencion = fecha,
            Detalle = ctrl.Detalle,
            ConceptoNombre = string.IsNullOrWhiteSpace(conceptoNombre) ? null : conceptoNombre.Trim(),
            Motivo = mot,
            SolicitadoPorUserId = actor,
            SolicitadoPorNombre = string.IsNullOrWhiteSpace(actorNombre) ? null : actorNombre.Trim(),
            Estado = AutorizacionSolicitudEstado.Pendiente,
        };
        db.AutorizacionSolicitudes.Add(sol);
        audit.Write(db, actor, "autorizacion-solicitud.crear", nameof(AutorizacionSolicitud), sol.Id,
            previousValue: null,
            newValue: new { hcId = e.Id, fecha, sol.ConceptoNombre, motivo = mot },
            tenantId: tid);
        await db.SaveChangesAsync(ct);
        return new AutorizarFechaResult(true, null);
    }

    public async Task<AutorizarFechaResult> AutorizarFechaConTokenAsync(
        Guid hcId, string codigo, string motivo, string? actorNombre, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.HistoriasClinicas.FirstOrDefaultAsync(h => h.Id == hcId, ct);
        if (e is null) { return new AutorizarFechaResult(false, "Historia clinica no encontrada."); }
        if (e.FechaAtencion is not DateTimeOffset fecha)
        {
            return new AutorizarFechaResult(false, "La historia aun no tiene fecha de atencion.");
        }
        var info = await ResolverTurnoAsigDeHcAsync(db, e.Id, ct);
        // Token marcado en ESTE contexto corto (overload con db) para que el unico SaveChanges de abajo
        // persista token + HC de forma atomica (Ola 4). Ver IAutorizacionTokenService.
        var res = await tokenSvc.ValidarYMarcarUsoAsync(db, codigo, e.Id, info?.AsignacionId, actorNombre, actor, motivo, ct);
        if (!res.Ok) { return new AutorizarFechaResult(false, res.Mensaje); }
        // Marca la HC como autorizada para ESTA fecha (no re-pregunta mientras no cambie).
        e.AutorizacionFechaTokenId = res.TokenId;
        e.AutorizacionFechaAutorizada = fecha;
        await db.SaveChangesAsync(ct); // persiste el token marcado + la HC en una sola transaccion
        return new AutorizarFechaResult(true, null);
    }
}
