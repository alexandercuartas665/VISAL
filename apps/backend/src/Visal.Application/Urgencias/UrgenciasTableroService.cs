using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 3A (doc 4 seccion 3, doc 7 hueco 1, B2): tablero de una unidad de urgencias. Los episodios de la
/// unidad salen de UNA consulta por Episodio.UnidadActualId (P2a) y se reparten en columnas en memoria; pacientes,
/// ingresos y recursos van por lote. Numero fijo de consultas por tick, sin N+1. El query filter del contexto acota
/// al tenant (B1). Ola 4A (C17): nivel del triaje vigente en las tarjetas, "En espera" (Triaged sin box) agrupada por
/// NivelFinal en el orden de la politica y luego por OcurridoEn ascendente, reevaluaciones y alertas abiertas.
/// </summary>
public sealed class UrgenciasTableroService(
    IApplicationDbContextFactory dbFactory,
    TimeProvider clock,
    IUrgenciasPolicyService politicas) : IUrgenciasTableroService
{
    public Task<UrgenciasTableroDto> GetTableroAsync(Guid unidadLocationId, CancellationToken ct = default) => GetTableroAsync(unidadLocationId, null, ct);

    public async Task<UrgenciasTableroDto> GetTableroAsync(Guid unidadLocationId, UrgenciasPermisos? permisos, CancellationToken ct = default)
    {
        var verTextos = permisos?.VerMotivoReservado == true;   // IMP-159
        using var db = dbFactory.Create();
        var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId, ct)
            ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
        if (unidad.Nivel != LocationNivel.Unidad || unidad.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("La ubicacion elegida no es una unidad de urgencias.");

        var ocupables = await OcupablesDeUnidadAsync(db, unidadLocationId, ct);
        var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct);

        var episodios = await db.Episodios.AsNoTracking()
            .Where(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.UnidadActualId == unidadLocationId
                && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError)
            .ToListAsync(ct);
        // Ola 6A (Q1 c, G10): columna Observacion = episodios de urgencias abiertos de la sede cuya unidad actual es de
        // Servicio = Observacion (con o sin box); capacidad = ocupables activos de esas unidades.
        var unidadesObs = await UnidadesObservacionAsync(db, sede, ct);
        var obsIds = unidadesObs.Select(u => u.Id).ToList();
        var enObservacion = obsIds.Count == 0 ? new List<Episodio>()
            : await db.Episodios.AsNoTracking()
                .Where(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.UnidadActualId != null && obsIds.Contains(e.UnidadActualId.Value)
                    && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError)
                .ToListAsync(ct);
        var ocupablesObs = new List<Location>();
        foreach (var u in unidadesObs) ocupablesObs.AddRange(await OcupablesDeUnidadAsync(db, u.Id, ct));
        var todos = episodios.Concat(enObservacion).ToList();
        var epIds = todos.Select(e => e.Id).ToList();
        var pacIds = todos.Select(e => e.PacienteId).Distinct().ToList();
        var pacs = pacIds.Count == 0 ? new Dictionary<Guid, PacienteFila>()
            : await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
                .Select(p => new PacienteFila(p.Id, p.NombreCompleto, p.FechaNacimiento, p.Sexo)).ToDictionaryAsync(p => p.Id, ct);
        var ingresos = epIds.Count == 0 ? new Dictionary<Guid, UrgenciasIngreso>()
            : await db.UrgenciasIngresos.AsNoTracking().Where(i => epIds.Contains(i.EpisodioId)).ToDictionaryAsync(i => i.EpisodioId, ct);
        var niveles = await UrgenciasEpisodioService.NivelesVigentesAsync(db, epIds, ct);
        var reevaluaciones = epIds.Count == 0 ? new List<ReevaluacionFila>()
            : await db.ReevaluacionesProgramadas.AsNoTracking()
                .Where(r => epIds.Contains(r.EpisodioId)
                    && (r.Estado == ReevaluacionEstado.Pendiente || (r.Estado == ReevaluacionEstado.Vencida && r.CumplidaConTriajeId == null)))
                .Select(r => new ReevaluacionFila(r.EpisodioId, r.Estado, r.VenceEn)).ToListAsync(ct);
        // Ola 6A (G12, Q9): tambien las que sobreviven al cierre de un episodio de la unidad (o de su observacion).
        var unidadesBanda = obsIds.Append(unidadLocationId).ToList();
        var sobreviven = UrgenciasEgresoAlertaTipos.PosterioresAlCierre
            .Concat([UrgenciasAlertaTipos.MenorSinAcompanante, UrgenciasAlertaTipos.NotificacionObligatoria]).ToList();
        var alertas = Alertas(await AlertaClinicaService.DtosAsync(db, db.AlertasClinicas.AsNoTracking()
            .Where(a => a.Modulo == AlertaModulo.Urgencias && (a.Estado == AlertaEstado.Abierta || a.Estado == AlertaEstado.Escalada)
                // O4 (Ola 4B): solo alertas de episodios ABIERTOS de la unidad, o de la unidad sin episodio.
                && ((a.EpisodioId == null && a.UnidadLocationId == unidadLocationId) || (a.EpisodioId != null && epIds.Contains(a.EpisodioId.Value))
                    || (a.EpisodioId != null && a.UnidadLocationId != null && unidadesBanda.Contains(a.UnidadLocationId.Value) && sobreviven.Contains(a.Tipo)
                        && db.Episodios.Any(x => x.Id == a.EpisodioId && (x.Estado == EpisodioEstado.Finished || x.Estado == EpisodioEstado.Cancelled
                            || x.Estado == EpisodioEstado.EnteredInError))))), ct));
        var codigos = ocupables.Concat(ocupablesObs).ToDictionary(l => l.Id, l => l.Codigo ?? l.Nombre);
        // Ola 5A (item 11): medico tratante, HC abierta y codigos activos de cada episodio; codigos activos de la unidad.
        var atencion = await UrgenciasEpisodioService.AtencionDeEpisodiosAsync(db, epIds, ct);
        var esperaCama = await UrgenciasEpisodioService.EsperaCamaAsync(db, epIds, ct);
        var codigosUnidad = await db.CodigosActivacion.AsNoTracking()
            .CountAsync(c => c.UnidadLocationId == unidadLocationId && c.CanceladoEn == null && c.CerradoEn == null, ct);
        var saturacionVigente = await db.EventosSaturacion.AsNoTracking().Where(x => x.UnidadLocationId == unidadLocationId && x.Fin == null)
            .OrderByDescending(x => x.Inicio).FirstOrDefaultAsync(ct);

        var politica = sede is Guid s ? await politicas.GetAsync(s, ct) : UrgenciasPolicyDto.Defaults();

        var ahora = clock.GetUtcNow();
        UrgenciasTableroCardDto Card(Episodio e)
        {
            var p = pacs.GetValueOrDefault(e.PacienteId);
            var i = ingresos.GetValueOrDefault(e.Id);
            var n = niveles.GetValueOrDefault(e.Id);
            var reev = reevaluaciones.Where(r => r.EpisodioId == e.Id).ToList();
            var vencida = reev.Any(r => r.Estado == ReevaluacionEstado.Vencida || r.VenceEn < ahora);
            DateTimeOffset? proxima = reev.Where(r => r.Estado == ReevaluacionEstado.Pendiente).Select(r => (DateTimeOffset?)r.VenceEn).Min();
            // 8G V1: el abreviado NEGRO no tiene tiempo objetivo (decidido por el color, no por TiempoObjetivoMin = 0).
            var excede = n is not null && n.Abreviado != ColorAbreviado.Negro && e.Estado == EpisodioEstado.Triaged && e.UbicacionActualId == null
                && (ahora - n.OcurridoEn).TotalMinutes > n.TiempoObjetivoMin;
            return new UrgenciasTableroCardDto(e.Id, e.Numero, e.Estado, e.PacienteId, p?.NombreCompleto ?? "", e.EsNn, e.NnTemporalId,
                UrgenciasEpisodioService.Edad(p?.FechaNacimiento, ahora), p?.Sexo, i?.LlegadaEn, i?.MecanismoLlegada,
                i?.PrealertaEn, i?.EtaMinutos, UrgenciasEpisodioService.Visible(i, i?.PrealertaResumen, verTextos), i?.AmbulanciaPlaca,
                n?.NivelFinal, n?.Nombre, n?.Color, n?.OcurridoEn, n?.TiempoObjetivoMin, i?.Circuito, excede, vencida, proxima,
                e.UbicacionActualId is Guid b ? codigos.GetValueOrDefault(b) : null,
                atencion.GetValueOrDefault(e.Id)?.MedicoTratanteNombre, atencion.GetValueOrDefault(e.Id)?.HistoriaAbiertaId is not null, 0,
                atencion.GetValueOrDefault(e.Id)?.CodigosActivos ?? Array.Empty<string>(),
                i?.MenorSinAcompanante ?? false, i?.PacientePrivadoLibertad ?? false, (i?.SospechaViolencia ?? false) || (i?.ConductaSuicida ?? false),
                UrgenciasDatosExtra.DesastreCodigoId(UrgenciasDatosExtra.Leer(e.DatosExtraJson)) is not null, n?.Abreviado,
                e.NnReconciliadoEn, atencion.GetValueOrDefault(e.Id)?.CodigosActivosDesde, esperaCama.GetValueOrDefault(e.Id),
                UrgenciasEpisodioService.Reservado(i, i?.PrealertaResumen, verTextos));
        }

        var prealertas = episodios.Where(e => e.Estado == EpisodioEstado.Planned)
            .OrderBy(e => ingresos.GetValueOrDefault(e.Id)?.PrealertaEn ?? e.FechaInicio).Select(Card).ToList();
        var pendientes = episodios.Where(e => e.Estado == EpisodioEstado.Arrived && e.UbicacionActualId == null)
            .OrderBy(e => ingresos.GetValueOrDefault(e.Id)?.LlegadaEn ?? e.FechaInicio).Select(Card).ToList();
        var enEspera = EnEspera(episodios.Where(e => e.Estado == EpisodioEstado.Triaged && e.UbicacionActualId == null && niveles.ContainsKey(e.Id))
            .Select(Card).ToList(), politica.OrdenNivelesAscendente);
        // Ola 5B: en atencion sin box (D46: critico atendido sin box) no cae en ninguna columna; va aparte en la de boxes.
        var enAtencionSinBox = episodios.Where(e => e.Estado == EpisodioEstado.InProgress && e.UbicacionActualId == null)
            .OrderBy(e => ingresos.GetValueOrDefault(e.Id)?.LlegadaEn ?? e.FechaInicio).Select(Card).ToList();
        var porBox = episodios.Where(e => e.UbicacionActualId != null).GroupBy(e => e.UbicacionActualId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        // R-fix D50: boxes retenidos por un fallecido pendiente de entrega (episodio cerrado, ubicacion abierta), de esta sede.
        // R-fix-perf (H-RF-1): la consulta solo corre si hay algun box Ocupada (o en Aislamiento) sin un episodio abierto que lo
        // ocupe; el box retenido sigue Ocupada (la 8.1 no lo libera), asi que ningun cuerpo pendiente queda fuera.
        var conOcupanteVivo = todos.Where(e => e.UbicacionActualId != null).Select(e => e.UbicacionActualId!.Value).ToHashSet();
        var sinOcupante = ocupables.Concat(ocupablesObs)
            .Where(l => l.Estado is LocationEstado.Ocupada or LocationEstado.Aislamiento && !conOcupanteVivo.Contains(l.Id)).ToList();
        var cuerpos = await CuerposPendientesAsync(db, sinOcupante, sede, ct);
        var boxes = ocupables.Select(l => new UrgenciasTableroBoxDto(l.Id, l.Codigo ?? l.Nombre, l.Estado, l.EstadoDesde, l.EstadoMotivo,
            porBox.TryGetValue(l.Id, out var ocupante) ? Card(ocupante) : null, cuerpos.GetValueOrDefault(l.Id))).ToList();
        var cuerposObs = ocupablesObs.Where(l => cuerpos.ContainsKey(l.Id)).Select(l => cuerpos[l.Id]).ToList();

        var observacion = enObservacion.OrderBy(e => e.UbicacionActualId is Guid b ? codigos.GetValueOrDefault(b) : null)
            .ThenBy(e => ingresos.GetValueOrDefault(e.Id)?.LlegadaEn ?? e.FechaInicio).Select(Card).ToList();
        var capacidadObs = ocupablesObs.Count(l => l.Estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento));

        var enBox = boxes.Count(b => b.Ocupante is not null || b.CuerpoPendiente is not null);   // R-fix D50: el box retenido cuenta
        var contadores = new UrgenciasTableroContadoresDto(prealertas.Count, pendientes.Count, enEspera.Sum(g => g.Episodios.Count), enBox, ocupables.Count,
            observacion.Count, capacidadObs, alertas.Count, codigosUnidad);
        var activos = ocupables.Count(l => l.Estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento));
        return new UrgenciasTableroDto(unidad.Id, unidad.Nombre, unidad.Codigo, activos, ahora, contadores,
            prealertas, pendientes, enEspera, boxes, observacion, politica.HabilitadoProduccion,
            alertas, politica.TableroRefrescoSeg, ObjetivoKpi(politica.KpiUmbralesJson, "llegadaTriajeP75Min"),
            saturacionVigente is null ? null : SaturacionService.Dto(saturacionVigente),
            await SaturacionService.CalcularAsync(db, unidadLocationId, politica, ct, ahora), enAtencionSinBox, cuerposObs);
    }

    /// <summary>
    /// R-fix D50 (C-RF-3): por box, el fallecido pendiente de entrega que lo retiene: ubicacion abierta (no reserva) de un
    /// episodio de urgencias cerrado por fallecimiento de la sede. El query filter acota al tenant; los boxes ya son de la
    /// unidad y la sede se exige tambien en el episodio. Sin datos de quien recibe.
    /// </summary>
    internal static async Task<Dictionary<Guid, UrgenciasCuerpoPendienteDto>> CuerposPendientesAsync(IApplicationDbContext db,
        IReadOnlyList<Location> boxes, Guid? sede, CancellationToken ct)
    {
        if (boxes.Count == 0 || sede is not Guid sedeId) return [];
        var ids = boxes.Select(b => b.Id).ToList();
        var filas = await (from u in db.EpisodioUbicaciones.AsNoTracking()
                           join e in db.Episodios.AsNoTracking() on u.EpisodioId equals e.Id
                           where ids.Contains(u.LocationId) && u.Hasta == null && !u.EsReserva
                               && e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.SucursalId == sedeId
                               && e.Estado == EpisodioEstado.Finished && e.TipoEgreso == EpisodioTipoEgreso.Fallecimiento
                           select new { u.LocationId, e.Id, e.Numero, e.FechaFin, e.DatosExtraJson }).ToListAsync(ct);
        var codigos = boxes.ToDictionary(b => b.Id, b => b.Codigo ?? b.Nombre);
        return filas.GroupBy(f => f.LocationId).ToDictionary(g => g.Key, g =>
        {
            var f = g.First();
            var fo = UrgenciasDatosExtra.Leer(f.DatosExtraJson)[UrgenciasDatosExtra.Fallecimiento] as System.Text.Json.Nodes.JsonObject;
            return new UrgenciasCuerpoPendienteDto(f.Id, f.Numero, f.LocationId, codigos.GetValueOrDefault(f.LocationId) ?? "", f.FechaFin,
                fo is not null && UrgenciasDatosExtra.B(fo["causaSospechosa"]));
        });
    }

    /// <summary>Recursos ocupables activos de la unidad: hijos directos (boxes) y nietos bajo habitaciones (mismo criterio que la 8.1).</summary>
    internal static async Task<List<Location>> OcupablesDeUnidadAsync(IApplicationDbContext db, Guid unidadLocationId, CancellationToken ct)
    {
        var hijos = await db.Locations.AsNoTracking().Where(l => l.ParentId == unidadLocationId && l.Activo).ToListAsync(ct);
        var habIds = hijos.Where(h => h.Nivel == LocationNivel.Habitacion).Select(h => h.Id).ToList();
        var nietos = habIds.Count == 0 ? new List<Location>()
            : await db.Locations.AsNoTracking().Where(l => l.ParentId != null && habIds.Contains(l.ParentId.Value) && l.Activo).ToListAsync(ct);
        return hijos.Concat(nietos).Where(l => LocationTransicionValidator.EsOcupable(l.Nivel))
            .OrderBy(l => l.Orden).ThenBy(l => l.Codigo ?? l.Nombre).ToList();
    }

    /// <summary>Ola 6A (G10): unidades activas de Servicio = Observacion de la sede (pocas; la sede se resuelve por ancestro).</summary>
    internal static async Task<List<Location>> UnidadesObservacionAsync(IApplicationDbContext db, Guid? sede, CancellationToken ct)
    {
        if (sede is null) return [];
        var candidatas = await db.Locations.AsNoTracking()
            .Where(l => l.Activo && l.Nivel == LocationNivel.Unidad && l.Servicio == LocationServicio.Observacion).ToListAsync(ct);
        var deLaSede = new List<Location>();
        foreach (var u in candidatas)
            if (await UrgenciasEpisodioService.SedeDeAsync(db, u, ct) == sede) deLaSede.Add(u);
        return deLaSede;
    }

    /// <summary>C17: grupos por NivelFinal en el orden de la politica; dentro, por OcurridoEn del triaje vigente ascendente.</summary>
    internal static IReadOnlyList<UrgenciasTableroNivelDto> EnEspera(IReadOnlyList<UrgenciasTableroCardDto> cards, bool ordenAscendente)
    {
        var grupos = cards.GroupBy(c => c.NivelFinal!.Value);
        grupos = ordenAscendente ? grupos.OrderBy(g => g.Key) : grupos.OrderByDescending(g => g.Key);
        return grupos.Select(g =>
        {
            var primero = g.First();
            return new UrgenciasTableroNivelDto(g.Key, primero.NivelNombre ?? $"Nivel {g.Key}", primero.NivelColor ?? "", primero.TiempoObjetivoMin ?? 0,
                g.OrderBy(c => c.TriajeOcurridoEn).ToList());
        }).ToList();
    }

    private static IReadOnlyList<AlertaClinicaDto> Alertas(IReadOnlyList<AlertaClinicaDto> a) => AlertaClinicaService.Ordenar(a);

    /// <summary>O1: KpiUmbralesJson[clave].objetivo de la politica de la sede; null si no esta configurado (nada cableado).</summary>
    public static int? ObjetivoKpi(string? kpiUmbralesJson, string clave)
    {
        if (string.IsNullOrWhiteSpace(kpiUmbralesJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(kpiUmbralesJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(clave, out var k)
                && k.ValueKind == JsonValueKind.Object && k.TryGetProperty("objetivo", out var o) && o.ValueKind == JsonValueKind.Number
                && o.TryGetDecimal(out var d) ? (int)Math.Ceiling(d) : null;
        }
        catch (JsonException) { return null; }
    }

    private sealed record PacienteFila(Guid Id, string NombreCompleto, DateOnly? FechaNacimiento, string? Sexo);
    private sealed record ReevaluacionFila(Guid EpisodioId, ReevaluacionEstado Estado, DateTimeOffset VenceEn);
}
