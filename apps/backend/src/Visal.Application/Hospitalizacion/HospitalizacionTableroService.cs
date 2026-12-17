using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <inheritdoc cref="IHospitalizacionTableroService"/>
public sealed class HospitalizacionTableroService(
    IApplicationDbContextFactory dbFactory,
    TimeProvider clock,
    IHospitalizacionPolicyService politicas) : IHospitalizacionTableroService
{
    public async Task<MapaCamasDto> GetMapaAsync(Guid unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Ver, "Ver el mapa de camas", HospitalizacionPermisos.PermVer);
        var ahora = clock.GetUtcNow();
        using var db = dbFactory.Create();
        var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId && l.Nivel == LocationNivel.Unidad
            && l.Servicio == LocationServicio.Hospitalizacion && l.Activo, ct) ?? throw new InvalidOperationException("La unidad de hospitalizacion no existe o esta inactiva.");
        var sedeId = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct) ?? throw new InvalidOperationException("La unidad no pertenece a ninguna sede.");
        var politica = await politicas.GetAsync(sedeId, ct);

        var camas = await HospitalizacionCamas.CamasAsync(db, [unidad], ct);
        var camaIds = camas.Select(c => c.Cama.Id).ToList();
        var enCama = await (from u in db.EpisodioUbicaciones.AsNoTracking()
                            join e in db.Episodios.AsNoTracking() on u.EpisodioId equals e.Id
                            where u.Hasta == null && camaIds.Contains(u.LocationId)
                            select new { u.LocationId, Episodio = e }).ToListAsync(ct);
        var porLlegar = await (from t in db.TrasladosPendientes.AsNoTracking()
                               join e in db.Episodios.AsNoTracking() on t.EpisodioId equals e.Id
                               where (t.Estado == TrasladoPendienteEstado.EnCola || t.Estado == TrasladoPendienteEstado.EnTraslado) && camaIds.Contains(t.LocationDestinoId)
                               select new { t.LocationDestinoId, Episodio = e }).ToListAsync(ct);
        // Un traslado dentro de la unidad trae el mismo episodio dos veces.
        var dtos = (await HospitalizacionLectura.DtosAsync(db, enCama.Select(x => x.Episodio).Concat(porLlegar.Select(x => x.Episodio)).DistinctBy(e => e.Id).ToList(), permisos,
            new Dictionary<Guid, HospitalizacionPolicyDto> { [sedeId] = politica }, ahora, ct)).ToDictionary(d => d.Episodio.Id);
        var porCama = enCama.ToDictionary(x => x.LocationId, x => dtos[x.Episodio.Id]);
        var llegan = porLlegar.ToDictionary(x => x.LocationDestinoId, x => dtos[x.Episodio.Id]);

        var cola = await SolicitudesLectura.DtosAsync(db, await SolicitudIngresoService.Cola(db, sedeId, unidad.Id, null).ToListAsync(ct), permisos,
            politica.SolicitudSinCamaAlertaMin, ahora, ct);
        var reservas = cola.Where(s => s.Estado == SolicitudEstado.CamaAsignada && s.CamaAsignadaId != null).ToDictionary(s => s.CamaAsignadaId!.Value);

        // Ola 5: tarea de limpieza de cada cama en limpieza y codigos activos de los ocupantes.
        var inicioDia = HospitalizacionCamas.InicioDelDia(ahora);
        // O5 (ola 5): las terminadas, acotadas a la semana como la cola (en sedes sin verificacion crecian sin tope).
        var semana = ahora.AddDays(-7);
        var tareas = await db.TareasLimpieza.AsNoTracking().Where(t => camaIds.Contains(t.LocationId)
            && (t.Estado == TareaLimpiezaEstado.Pendiente || t.Estado == TareaLimpiezaEstado.EnCurso
                || (t.Estado == TareaLimpiezaEstado.Terminada && t.TerminadaEn >= semana)
                || (t.Estado == TareaLimpiezaEstado.Verificada && t.TerminadaEn >= inicioDia))).ToListAsync(ct);
        var operarios = await UrgenciasNombres.UsuariosAsync(db, tareas.Select(t => t.AsignadaAUsuarioId), ct);
        var ocupantes = enCama.Select(x => x.Episodio.Id).ToList();
        var conCodigo = (await db.CodigosActivacion.AsNoTracking().Where(k => k.EpisodioId != null && k.CanceladoEn == null && k.CerradoEn == null
            && ocupantes.Contains(k.EpisodioId!.Value)).Select(k => k.EpisodioId!.Value).ToListAsync(ct)).ToHashSet();
        var mapa = new List<(Location? Habitacion, CamaMapaDto Cama)>();
        foreach (var c in camas)
        {
            var ocupante = porCama.GetValueOrDefault(c.Cama.Id);
            CamaLimpiezaDto? limpieza = null;
            if (c.Cama.Estado == LocationEstado.Limpieza)
            {
                var t = tareas.FirstOrDefault(x => x.LocationId == c.Cama.Id && TareaLimpiezaReglas.EstaAbierta(x.Estado) && !TareaLimpiezaService.DeOtroCiclo(x, c.Cama))
                    ?? TareaLimpiezaService.EsperandoVerificacion(tareas, c.Cama);
                limpieza = t is null
                    ? new CamaLimpiezaDto(await TareaLimpiezaService.TipoDeAsync(db, c.Cama, ahora, ct), null, null, false)
                    : new CamaLimpiezaDto(t.Tipo, t.Estado, t.AsignadaAUsuarioId is Guid a ? operarios.GetValueOrDefault(a) : null, t.Estado == TareaLimpiezaEstado.Terminada);
            }
            mapa.Add((c.Habitacion, new CamaMapaDto(EpisodiosDb.ToDto(c.Cama), ocupante, reservas.GetValueOrDefault(c.Cama.Id),
                CamaCompatibilidad.TieneMonitor(c.Cama.AtributosJson), Realce(c.Cama, ocupante), llegan.GetValueOrDefault(c.Cama.Id), limpieza,
                ocupante is not null && conCodigo.Contains(ocupante.Episodio.Id))));
        }
        var p75 = TareaLimpiezaReglas.P75(tareas.Where(t => t.TerminadaEn >= inicioDia).Select(t => (t.TerminadaEn!.Value - t.SolicitadaEn).TotalMinutes));
        var habitaciones = mapa.GroupBy(x => x.Habitacion?.Id)
            .Select(g => new HabitacionMapaDto(g.First().Habitacion is { } h ? EpisodiosDb.ToDto(h) : null, g.Select(x => x.Cama).ToList())).ToList();

        var pendientes = cola.Where(s => s.Estado == SolicitudEstado.Pendiente).ToList();
        return new MapaCamasDto(unidad.Id, unidad.Nombre, unidad.Codigo, sedeId, ahora, habitaciones,
            Contar(mapa.Select(x => x.Cama).ToList(), politica.PermitirContingencia ? politica.MaxContingenciaPorUnidad : 0, pendientes.Count) with { LimpiezaP75MinHoy = p75 }, pendientes,
            politica.HabilitadoProduccion, politica.TableroRefrescoSeg, permisos.VerNombre);
    }

    private static int Realce(Location cama, HospitalizacionEpisodioDto? ocupante) =>
        cama.Estado == LocationEstado.Aislamiento ? 1
        : ocupante is null || ocupante.CamaEsReserva ? 0
        : ocupante.EstanciaProlongada || ocupante.Ingreso is { RiesgoFuga: true } or { RiesgoCaidas: true } ? 2
        : cama.EsContingencia ? 4
        : 0;

    /// <summary>
    /// La capacidad son las camas habilitadas: sin bloqueadas, en mantenimiento ni espacios de contingencia. Con pacientes en
    /// contingencia la ocupacion pasa de 100. La contingencia en uso cuenta tambien las reservas, igual que el tope al reservar.
    /// </summary>
    private static MapaCamasContadoresDto Contar(List<CamaMapaDto> camas, int maxContingencia, int solicitudes)
    {
        int N(LocationEstado estado) => camas.Count(c => c.Cama.Estado == estado);
        var ocupadas = camas.Count(ConPaciente);
        var capacidad = camas.Count(c => EsCapacidad(c.Cama.Estado, c.Cama.EsContingencia));
        return new MapaCamasContadoresDto(camas.Count(c => EsLibre(c.Cama.Estado, c.Cama.EsContingencia)), ocupadas, N(LocationEstado.Reservada), N(LocationEstado.Limpieza), N(LocationEstado.Aislamiento),
            N(LocationEstado.Bloqueada), N(LocationEstado.Mantenimiento), camas.Count(c => c.Cama.EsContingencia && (c.Ocupante is not null || c.Llega is not null)), maxContingencia, solicitudes, capacidad,
            capacidad == 0 ? 0 : Math.Round(ocupadas * 100m / capacidad, 1));
    }

    private static bool ConPaciente(CamaMapaDto c) => c.Ocupante is { CamaEsReserva: false };

    // Una cama de contingencia libre no es una cama disponible: se cuenta aparte.
    private static bool EsLibre(LocationEstado estado, bool contingencia) => !contingencia && estado == LocationEstado.Disponible;

    private static bool EsCapacidad(LocationEstado estado, bool contingencia) =>
        !contingencia && estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento);

    public async Task<IReadOnlyList<UnidadResumenDto>> GetResumenSedeAsync(Guid sucursalId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var unidades = await HospitalizacionCamas.UnidadesAsync(db, sucursalId, ct);
        var camas = await HospitalizacionCamas.CamasAsync(db, unidades, ct);
        var usos = await HospitalizacionCamas.UsosAsync(db, camas.Select(c => c.Cama.Id).ToList(), ct);
        var pedidas = await db.SolicitudesIngreso.AsNoTracking().Where(s => s.SucursalId == sucursalId && s.Estado == SolicitudEstado.Pendiente)
            .GroupBy(s => s.UnidadSolicitadaId).Select(g => new { g.Key, N = g.Count() }).ToListAsync(ct);
        var porUnidad = camas.ToLookup(c => c.Unidad.Id);
        return unidades.Select(u => new UnidadResumenDto(u.Id, u.Nombre, u.Codigo,
            porUnidad[u.Id].Count(c => usos.GetValueOrDefault(c.Cama.Id) is { EsReserva: false }),
            porUnidad[u.Id].Count(c => EsCapacidad(c.Cama.Estado, c.Cama.EsContingencia)),
            porUnidad[u.Id].Count(c => EsLibre(c.Cama.Estado, c.Cama.EsContingencia)),
            pedidas.Where(p => p.Key == null || p.Key == u.Id).Sum(p => p.N))).ToList();
    }
}
