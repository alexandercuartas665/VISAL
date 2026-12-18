using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>Cama con su habitacion (null si cuelga directo de la unidad) y su unidad.</summary>
internal sealed record CamaUbicada(Location Cama, Location? Habitacion, Location Unidad);

/// <summary>Quien esta o llega a una cama, con lo que importa para ubicar a otro al lado.</summary>
internal sealed record CamaUso(Guid LocationId, Guid EpisodioId, bool EsReserva, DateTimeOffset Desde, string? Sexo, LocationAislamiento? Aislamiento);

/// <summary>Lo que un paciente necesita de su cama, venga de una solicitud, de un traslado o de un permiso de salida.</summary>
internal sealed record NecesidadCama(Guid TenantId, Guid SucursalId, Guid EpisodioId, Guid PacienteId, LocationAislamiento? Aislamiento, bool RequiereMonitoreo,
    Guid? UnidadPreferidaId)
{
    internal static NecesidadCama De(SolicitudIngreso s, LocationAislamiento? aislamiento) =>
        new(s.TenantId, s.SucursalId, s.EpisodioId, s.PacienteId, aislamiento, s.RequiereMonitoreo, s.UnidadSolicitadaId);

    internal static NecesidadCama De(Episodio e, HospitalizacionIngreso i) =>
        new(e.TenantId, e.SucursalId, e.Id, e.PacienteId, i.AislamientoRequerido, i.RequiereMonitoreo, e.UnidadActualId);
}

/// <summary>Lecturas de camas que comparten las solicitudes y el mapa, con un numero fijo de consultas.</summary>
internal static class HospitalizacionCamas
{
    internal const string OrigenAsignar = "hospitalizacion.asignar_cama";
    internal const string OrigenLiberar = "hospitalizacion.liberar_cama";
    internal const string OrigenIngresar = "hospitalizacion.ingresar";
    internal const string OrigenTraslado = "hospitalizacion.trasladar";
    internal const string OrigenAislamiento = "hospitalizacion.aislamiento";
    internal const string OrigenPermiso = "hospitalizacion.permiso_salida";
    internal const string OrigenEgreso = "hospitalizacion.salida_fisica";

    internal static async Task<List<(CamaUbicada Cama, CompatibilidadResultado Resultado)>> EvaluarParaAsync(IApplicationDbContext db, IReadOnlyCollection<Location> unidades,
        NecesidadCama n, HospitalizacionPolicyDto politica, bool permitirContingencia, CancellationToken ct)
    {
        var camas = await CamasAsync(db, unidades, ct);
        var usos = await UsosAsync(db, camas.Select(c => c.Cama.Id).ToList(), ct);
        // El sexo actual del paciente, que es el que vuelve a validar la 8.1; el de la solicitud es una copia.
        var sexo = await db.Pacientes.AsNoTracking().Where(p => p.Id == n.PacienteId).Select(p => p.Sexo).FirstOrDefaultAsync(ct);
        return Evaluar(camas, usos, new RequisitosCama(n.Aislamiento, sexo, n.RequiereMonitoreo, permitirContingencia),
            n.UnidadPreferidaId, n.EpisodioId, politica.MaxContingenciaPorUnidad);
    }

    internal static IReadOnlyList<CamaPropuestaDto> Propuestas(IEnumerable<(CamaUbicada Cama, CompatibilidadResultado Resultado)> evaluadas) =>
        evaluadas.OrderByDescending(x => x.Resultado.Compatible).ThenByDescending(x => x.Resultado.Puntaje)
            .Select(x => new CamaPropuestaDto(EpisodiosDb.ToDto(x.Cama.Cama), x.Cama.Habitacion?.Nombre, x.Cama.Unidad.Nombre, x.Resultado.Compatible,
                x.Resultado.Motivos, x.Resultado.Puntaje)).ToList();

    /// <summary>
    /// Bloquea lo que decide la cama y la vuelve a evaluar con los datos ya confirmados por los demas. Sin esto, dos pacientes
    /// podrian quedar juntos en una habitacion que solo era compatible para cada uno por separado.
    /// </summary>
    internal static async Task<CamaUbicada> ValidarDestinoAsync(IApplicationDbContext db, NecesidadCama n, Guid camaId, HospitalizacionPolicyDto politica,
        bool permitirContingencia, Guid? camaAnteriorId, CancellationToken ct)
    {
        var unidades = await UnidadesAsync(db, n.SucursalId, ct);
        var cama = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == camaId && l.Nivel == LocationNivel.Cama && l.Activo, ct)
            ?? throw new InvalidOperationException("La cama no existe o esta inactiva.");
        var unidadId = (await EpisodiosDb.UnidadDeAsync(db, cama, ct))?.Id;
        var unidad = unidades.FirstOrDefault(u => u.Id == unidadId) ?? throw new InvalidOperationException("La cama no es de una unidad de hospitalizacion de esta sede.");
        if (cama.EsContingencia) await SolicitudesDb.BloquearNodoAsync(db, unidad.Id, n.TenantId, ct);
        var anterior = camaAnteriorId is Guid a ? await db.Locations.AsNoTracking().Where(l => l.Id == a).Select(l => l.ParentId).FirstOrDefaultAsync(ct) : null;
        foreach (var padre in new[] { cama.ParentId, anterior }.OfType<Guid>().Distinct().Order())
            await SolicitudesDb.BloquearNodoAsync(db, padre, n.TenantId, ct);

        var (ubicada, resultado) = (await EvaluarParaAsync(db, [unidad], n, politica, permitirContingencia, ct)).First(x => x.Cama.Cama.Id == camaId);
        if (!resultado.Compatible)
            throw new InvalidOperationException($"La cama {cama.Codigo ?? cama.Nombre} no es compatible. {string.Join(" ", resultado.Motivos)}");
        return ubicada;
    }

    /// <summary>La cama con su habitacion y su unidad, sin evaluarla.</summary>
    internal static async Task<CamaUbicada?> UbicadaAsync(IApplicationDbContext db, Guid camaId, CancellationToken ct)
    {
        var cama = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == camaId, ct);
        if (cama is null || await EpisodiosDb.UnidadDeAsync(db, cama, ct) is not { } unidad) return null;
        var habitacion = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == cama.ParentId && l.Nivel == LocationNivel.Habitacion, ct);
        return new CamaUbicada(cama, habitacion, unidad);
    }

    /// <summary>
    /// Con el paciente en la cama, la cama pasa a Aislamiento y las vecinas quedan bloqueadas debiendo limpieza: al
    /// levantarlas ya no basta con liberarlas.
    /// </summary>
    internal static async Task AislarAsync(IApplicationDbContext db, ILocationService locations, CamaUbicada cama, Guid episodioId, LocationAislamiento aislamiento,
        bool bloquearVecinas, string origen, CancellationToken ct)
    {
        await locations.CambiarEstadoAsync(db, new CambiarEstadoLocationCmd(cama.Cama.Id, LocationEstado.Aislamiento, $"Aislamiento {CamaCompatibilidad.NombreAislamiento(aislamiento)}"),
            new LocationOperacionContexto(false, false, origen), ct);
        if (!bloquearVecinas) return;
        await BloquearVecinasAsync(db, locations, cama, episodioId, origen, ct);
        foreach (var b in await db.LocationBloqueos.Where(b => b.EpisodioOrigenId == episodioId && b.OrigenLocationId == cama.Cama.Id
                     && b.Tipo == LocationBloqueoTipo.AislamientoVecino && b.Hasta == null).ToListAsync(ct))
            b.RequiereLimpieza = true;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Medianoche de Colombia del dia en curso.</summary>
    internal static DateTimeOffset InicioDelDia(DateTimeOffset ahora)
    {
        var local = HospitalizacionHora.Local(ahora);
        return new DateTimeOffset(local.Date, local.Offset).ToUniversalTime();
    }

    internal static async Task<List<Location>> UnidadesAsync(IApplicationDbContext db, Guid sucursalId, CancellationToken ct) =>
        await db.Locations.AsNoTracking()
            .Where(u => u.Activo && u.Nivel == LocationNivel.Unidad && u.Servicio == LocationServicio.Hospitalizacion
                && db.Locations.Any(s => s.Id == u.ParentId && s.SucursalId == sucursalId))
            .OrderBy(u => u.Orden).ThenBy(u => u.Nombre).ToListAsync(ct);

    internal static async Task<List<CamaUbicada>> CamasAsync(IApplicationDbContext db, IReadOnlyCollection<Location> unidades, CancellationToken ct)
    {
        if (unidades.Count == 0) return [];
        var porId = unidades.ToDictionary(u => u.Id);
        var uIds = porId.Keys.ToList();
        var hijos = await db.Locations.AsNoTracking().Where(l => l.ParentId != null && uIds.Contains(l.ParentId.Value) && l.Activo
            && (l.Nivel == LocationNivel.Habitacion || l.Nivel == LocationNivel.Cama)).ToListAsync(ct);
        var habs = hijos.Where(h => h.Nivel == LocationNivel.Habitacion).ToDictionary(h => h.Id);
        var hIds = habs.Keys.ToList();
        var nietos = hIds.Count == 0 ? []
            : await db.Locations.AsNoTracking().Where(l => l.ParentId != null && hIds.Contains(l.ParentId.Value) && l.Activo && l.Nivel == LocationNivel.Cama).ToListAsync(ct);
        return hijos.Where(h => h.Nivel == LocationNivel.Cama).Select(c => new CamaUbicada(c, null, porId[c.ParentId!.Value]))
            .Concat(nietos.Select(c => new CamaUbicada(c, habs[c.ParentId!.Value], porId[habs[c.ParentId!.Value].ParentId!.Value])))
            .OrderBy(x => x.Unidad.Orden).ThenBy(x => x.Unidad.Nombre, StringComparer.Ordinal)
            .ThenBy(x => x.Habitacion is null).ThenBy(x => x.Habitacion?.Orden).ThenBy(x => x.Habitacion?.Nombre, StringComparer.Ordinal)
            .ThenBy(x => x.Cama.Orden).ThenBy(x => x.Cama.Codigo ?? x.Cama.Nombre, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Ubicaciones abiertas de las camas y pacientes que vienen en traslado hacia ellas. El aislamiento sale del ingreso; si
    /// aun no ingresa, de la solicitud que reservo.
    /// </summary>
    internal static async Task<Dictionary<Guid, CamaUso>> UsosAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> camas, CancellationToken ct)
    {
        if (camas.Count == 0) return [];
        var filas = await (from u in db.EpisodioUbicaciones.AsNoTracking()
                           join e in db.Episodios.AsNoTracking() on u.EpisodioId equals e.Id
                           join p in db.Pacientes.AsNoTracking() on e.PacienteId equals p.Id
                           where u.Hasta == null && camas.Contains(u.LocationId)
                           select new { u.LocationId, u.EpisodioId, u.EsReserva, u.Desde, p.Sexo }).ToListAsync(ct);
        filas.AddRange(await (from t in db.TrasladosPendientes.AsNoTracking()
                              join e in db.Episodios.AsNoTracking() on t.EpisodioId equals e.Id
                              join p in db.Pacientes.AsNoTracking() on e.PacienteId equals p.Id
                              where (t.Estado == TrasladoPendienteEstado.EnCola || t.Estado == TrasladoPendienteEstado.EnTraslado) && camas.Contains(t.LocationDestinoId)
                              select new { LocationId = t.LocationDestinoId, t.EpisodioId, EsReserva = true, Desde = t.SolicitadoEn, p.Sexo }).ToListAsync(ct));
        if (filas.Count == 0) return [];
        var eps = filas.Select(f => f.EpisodioId).Distinct().ToList();
        var ingresos = await db.HospitalizacionIngresos.AsNoTracking().Where(i => eps.Contains(i.EpisodioId))
            .ToDictionaryAsync(i => i.EpisodioId, i => i.AislamientoRequerido, ct);
        var solicitudes = await db.SolicitudesIngreso.AsNoTracking().Where(s => eps.Contains(s.EpisodioId))
            .ToDictionaryAsync(s => s.EpisodioId, s => s.AislamientoRequerido, ct);
        return filas.GroupBy(f => f.LocationId).ToDictionary(g => g.Key, g =>
        {
            var f = g.First();
            return new CamaUso(f.LocationId, f.EpisodioId, f.EsReserva, f.Desde, f.Sexo,
                ingresos.TryGetValue(f.EpisodioId, out var a) ? a : solicitudes.GetValueOrDefault(f.EpisodioId));
        });
    }

    /// <summary>
    /// Evalua las camas contra los requisitos de un episodio. La reserva del propio episodio cuenta como libre, y una cama
    /// vecina reservada cuenta como ocupada: quien llega tambien tiene sexo y aislamiento.
    /// </summary>
    internal static List<(CamaUbicada Cama, CompatibilidadResultado Resultado)> Evaluar(IReadOnlyList<CamaUbicada> camas,
        IReadOnlyDictionary<Guid, CamaUso> usos, RequisitosCama requisitos, Guid? unidadSolicitadaId, Guid episodioId, int maxContingencia)
    {
        CamaCandidata Candidata(CamaUbicada c)
        {
            var uso = usos.GetValueOrDefault(c.Cama.Id);
            var propia = uso?.EpisodioId == episodioId;
            return new CamaCandidata(c.Cama.Id, c.Cama.Codigo ?? c.Cama.Nombre, propia ? LocationEstado.Disponible : c.Cama.Estado, c.Cama.AislamientoTipo,
                Cohorte(c, requisitos.SexoPaciente), c.Cama.EsContingencia, CamaCompatibilidad.TieneMonitor(c.Cama.AtributosJson),
                propia ? null : uso?.Sexo, propia ? null : uso?.Aislamiento, unidadSolicitadaId == c.Unidad.Id, c.Habitacion is not null);
        }

        var candidatas = camas.ToDictionary(c => c.Cama.Id, Candidata);
        var porHabitacion = camas.Where(c => c.Habitacion is not null).ToLookup(c => c.Habitacion!.Id);
        var contingencias = camas.Where(c => c.Cama.EsContingencia && usos.TryGetValue(c.Cama.Id, out var u) && u.EpisodioId != episodioId)
            .GroupBy(c => c.Unidad.Id).ToDictionary(g => g.Key, g => g.Count());
        return camas.Select(c =>
        {
            var hermanas = c.Habitacion is null ? []
                : porHabitacion[c.Habitacion.Id].Where(h => h.Cama.Id != c.Cama.Id).Select(h => candidatas[h.Cama.Id])
                    .Select(h => h.Estado == LocationEstado.Reservada ? h with { Estado = LocationEstado.Ocupada } : h).ToList();
            var r = CamaCompatibilidad.Evaluar(candidatas[c.Cama.Id], requisitos, hermanas);
            if (c.Cama.EsContingencia && requisitos.PermitirContingencia && contingencias.GetValueOrDefault(c.Unidad.Id) >= maxContingencia)
                r = r with { Compatible = false, Motivos = [.. r.Motivos, $"La unidad ya usa el maximo de espacios de contingencia ({maxContingencia})."] };
            return (c, r);
        }).ToList();
    }

    /// <summary>La cohorte se puede declarar en la habitacion o en la cama: manda la que excluye al paciente.</summary>
    private static LocationSexoCohorte? Cohorte(CamaUbicada c, string? sexo) =>
        c.Habitacion?.SexoCohorte is { } h && !SexoNormalizer.CumpleCohorte(h, sexo) ? h
        : c.Cama.SexoCohorte is { } propia && propia != LocationSexoCohorte.Mixto ? propia
        : c.Habitacion?.SexoCohorte;

    /// <summary>
    /// D14: las camas libres de la habitacion de un aislado quedan bloqueadas por el sistema (no pide ubicaciones.bloquear).
    /// Las que tienen paciente o reserva no se tocan: la compatibilidad ya exigio que sean del mismo aislamiento.
    /// </summary>
    internal static async Task BloquearVecinasAsync(IApplicationDbContext db, ILocationService locations, CamaUbicada cama, Guid episodioId, string origen,
        CancellationToken ct)
    {
        if (cama.Habitacion is null) return;
        var vecinas = await db.Locations.AsNoTracking()
            .Where(l => l.ParentId == cama.Habitacion.Id && l.Id != cama.Cama.Id && l.Activo && l.Nivel == LocationNivel.Cama
                && !db.EpisodioUbicaciones.Any(u => u.LocationId == l.Id && u.Hasta == null)
                && !db.TrasladosPendientes.Any(t => t.LocationDestinoId == l.Id && (t.Estado == TrasladoPendienteEstado.EnCola || t.Estado == TrasladoPendienteEstado.EnTraslado)))
            .OrderBy(l => l.Id).Select(l => l.Id).ToListAsync(ct);
        foreach (var id in vecinas)
            await locations.AgregarBloqueoAsync(db, new AgregarBloqueoCmd(id, LocationBloqueoTipo.AislamientoVecino, MotivoVecina, cama.Cama.Id, episodioId), origen, ct);
    }

    internal const string MotivoVecina = "Aislamiento en la habitacion";

    /// <param name="camaId">Solo las que bloqueo esa cama: en un traslado el paciente aislado bloquea las dos habitaciones. null = todas.</param>
    internal static async Task LevantarVecinasAsync(IApplicationDbContext db, ILocationService locations, Guid episodioId, string motivo, string origen, CancellationToken ct,
        Guid? camaId = null)
    {
        var bloqueos = await db.LocationBloqueos.AsNoTracking()
            .Where(b => b.EpisodioOrigenId == episodioId && b.Tipo == LocationBloqueoTipo.AislamientoVecino && b.Hasta == null
                && (camaId == null || b.OrigenLocationId == camaId))
            .OrderBy(b => b.LocationId).Select(b => b.Id).ToListAsync(ct);
        foreach (var id in bloqueos) await locations.LevantarBloqueoAsync(db, id, motivo, origen, ct);
    }
}
