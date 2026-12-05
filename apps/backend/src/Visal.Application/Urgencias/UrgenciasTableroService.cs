using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 3A (doc 4 seccion 3, doc 7 hueco 1, B2): tablero de una unidad de urgencias. Los episodios de la
/// unidad salen de UNA consulta por Episodio.UnidadActualId (P2a) y se reparten en columnas en memoria; pacientes,
/// ingresos y recursos van por lote. Numero fijo de consultas por tick, sin N+1. El query filter del contexto acota
/// al tenant (B1).
/// </summary>
public sealed class UrgenciasTableroService(
    IApplicationDbContextFactory dbFactory,
    TimeProvider clock,
    IUrgenciasPolicyService politicas) : IUrgenciasTableroService
{
    public async Task<UrgenciasTableroDto> GetTableroAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId, ct)
            ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
        if (unidad.Nivel != LocationNivel.Unidad || unidad.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("La ubicacion elegida no es una unidad de urgencias.");

        // Recursos ocupables de la unidad: hijos directos (boxes) y nietos bajo habitaciones (mismo criterio que la 8.1).
        var hijos = await db.Locations.AsNoTracking().Where(l => l.ParentId == unidadLocationId && l.Activo).ToListAsync(ct);
        var habIds = hijos.Where(h => h.Nivel == LocationNivel.Habitacion).Select(h => h.Id).ToList();
        var nietos = habIds.Count == 0 ? new List<Location>()
            : await db.Locations.AsNoTracking().Where(l => l.ParentId != null && habIds.Contains(l.ParentId.Value) && l.Activo).ToListAsync(ct);
        var ocupables = hijos.Concat(nietos).Where(l => LocationTransicionValidator.EsOcupable(l.Nivel))
            .OrderBy(l => l.Orden).ThenBy(l => l.Codigo ?? l.Nombre).ToList();

        var episodios = await db.Episodios.AsNoTracking()
            .Where(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.UnidadActualId == unidadLocationId
                && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError)
            .ToListAsync(ct);
        var epIds = episodios.Select(e => e.Id).ToList();
        var pacIds = episodios.Select(e => e.PacienteId).Distinct().ToList();
        var pacs = pacIds.Count == 0 ? new Dictionary<Guid, PacienteFila>()
            : await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
                .Select(p => new PacienteFila(p.Id, p.NombreCompleto, p.FechaNacimiento, p.Sexo)).ToDictionaryAsync(p => p.Id, ct);
        var ingresos = epIds.Count == 0 ? new Dictionary<Guid, UrgenciasIngreso>()
            : await db.UrgenciasIngresos.AsNoTracking().Where(i => epIds.Contains(i.EpisodioId)).ToDictionaryAsync(i => i.EpisodioId, ct);
        var codigos = ocupables.ToDictionary(l => l.Id, l => l.Codigo ?? l.Nombre);

        var ahora = clock.GetUtcNow();
        UrgenciasTableroCardDto Card(Episodio e)
        {
            var p = pacs.GetValueOrDefault(e.PacienteId);
            var i = ingresos.GetValueOrDefault(e.Id);
            return new UrgenciasTableroCardDto(e.Id, e.Numero, e.Estado, e.PacienteId, p?.NombreCompleto ?? "", e.EsNn, e.NnTemporalId,
                UrgenciasEpisodioService.Edad(p?.FechaNacimiento, ahora), p?.Sexo, i?.LlegadaEn, i?.MecanismoLlegada,
                i?.PrealertaEn, i?.EtaMinutos, i?.PrealertaResumen, i?.AmbulanciaPlaca,
                null, null, null, null, null, i?.Circuito, false, false, null,
                e.UbicacionActualId is Guid b ? codigos.GetValueOrDefault(b) : null,
                null, false, 0, Array.Empty<string>(),
                i?.MenorSinAcompanante ?? false, i?.PacientePrivadoLibertad ?? false, false);
        }

        var prealertas = episodios.Where(e => e.Estado == EpisodioEstado.Planned)
            .OrderBy(e => ingresos.GetValueOrDefault(e.Id)?.PrealertaEn ?? e.FechaInicio).Select(Card).ToList();
        var pendientes = episodios.Where(e => e.Estado == EpisodioEstado.Arrived && e.UbicacionActualId == null)
            .OrderBy(e => ingresos.GetValueOrDefault(e.Id)?.LlegadaEn ?? e.FechaInicio).Select(Card).ToList();
        var porBox = episodios.Where(e => e.UbicacionActualId != null).GroupBy(e => e.UbicacionActualId!.Value)
            .ToDictionary(g => g.Key, g => g.First());
        var boxes = ocupables.Select(l => new UrgenciasTableroBoxDto(l.Id, l.Codigo ?? l.Nombre, l.Estado, l.EstadoDesde, l.EstadoMotivo,
            porBox.TryGetValue(l.Id, out var ocupante) ? Card(ocupante) : null)).ToList();

        var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct);
        var produccion = sede is Guid s && (await politicas.GetAsync(s, ct)).HabilitadoProduccion;
        var enBox = boxes.Count(b => b.Ocupante is not null);
        var contadores = new UrgenciasTableroContadoresDto(prealertas.Count, pendientes.Count, 0, enBox, ocupables.Count, 0, 0, 0, 0);
        var activos = ocupables.Count(l => l.Estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento));
        return new UrgenciasTableroDto(unidad.Id, unidad.Nombre, unidad.Codigo, activos, ahora, contadores,
            prealertas, pendientes, Array.Empty<UrgenciasTableroNivelDto>(), boxes, Array.Empty<UrgenciasTableroCardDto>(), produccion);
    }

    private sealed record PacienteFila(Guid Id, string NombreCompleto, DateOnly? FechaNacimiento, string? Sexo);
}
