using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Episodios;

/// <summary>Resultado de una corrida diaria de cierre de episodios domiciliarios (por tenant).</summary>
public sealed record CierreDomiciliarioResultado(DateOnly Hoy, int Cerrados, int Iniciados, int Errores);

/// <summary>
/// D15 (Fase 8.1 Ola 3): mantiene al dia los episodios Domiciliario del puente homecare. Cierra (CierreContractual)
/// los InProgress cuya asignacion ya vencio (<c>fecha_final</c> anterior a hoy en Bogota) y pasa a InProgress los
/// Planned cuya asignacion ya arranco. Usa <see cref="IEpisodioService"/> (validador + auditoria), una
/// transaccion por episodio: un fallo no detiene el resto. Idempotente. Corre en el tenant del scope.
/// </summary>
public interface IEpisodiosDomiciliariosCierreService
{
    Task<CierreDomiciliarioResultado> CorrerAsync(CancellationToken ct = default);
}

public sealed class EpisodiosDomiciliariosCierreService(
    IApplicationDbContextFactory dbFactory,
    IEpisodioService episodios,
    TimeProvider clock) : IEpisodiosDomiciliariosCierreService
{
    private static readonly TimeZoneInfo Bogota = ResolverBogota();

    public async Task<CierreDomiciliarioResultado> CorrerAsync(CancellationToken ct = default)
    {
        var hoy = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Bogota).DateTime);

        List<(Guid Id, DateOnly Inicio, DateOnly Final, DateTimeOffset InicioEpisodio)> vencidos;
        List<Guid> porIniciar;
        using (var db = dbFactory.Create())
        {
            var vRaw = await db.Episodios.AsNoTracking()
                .Where(e => e.Tipo == EpisodioTipo.Domiciliario && e.Estado == EpisodioEstado.InProgress && e.Activo && e.AsignacionId != null)
                .Join(db.Asignaciones.AsNoTracking(), e => e.AsignacionId, a => a.Id, (e, a) => new { e.Id, a.FechaInicio, a.FechaFinal, InicioEpisodio = e.FechaInicio })
                .Where(x => x.FechaFinal != null && x.FechaFinal < hoy)
                .ToListAsync(ct);
            vencidos = vRaw.Select(x => (x.Id, x.FechaInicio, x.FechaFinal!.Value, x.InicioEpisodio)).ToList();
            porIniciar = await db.Episodios.AsNoTracking()
                .Where(e => e.Tipo == EpisodioTipo.Domiciliario && e.Estado == EpisodioEstado.Planned && e.Activo && e.AsignacionId != null)
                .Join(db.Asignaciones.AsNoTracking(), e => e.AsignacionId, a => a.Id, (e, a) => new { e.Id, a.FechaInicio })
                .Where(x => x.FechaInicio <= hoy)
                .Select(x => x.Id)
                .ToListAsync(ct);
        }

        int cerrados = 0, iniciados = 0, errores = 0;
        foreach (var id in porIniciar)
        {
            try
            {
                await episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(id, EpisodioEstado.InProgress, "Inicio de la asignacion (automatico)"), ct);
                iniciados++;
            }
            catch (InvalidOperationException) { errores++; }
        }
        foreach (var (id, inicio, final, inicioEpisodio) in vencidos)
        {
            try
            {
                // Misma regla que el ETL (D9): FechaFin = fecha final contractual; si viene antes del inicio, el inicio.
                // Un episodio abierto por la app despues de la fecha final contractual cierra en su propio inicio
                // (si no, CerrarAsync lo rechazaria todos los dias por FechaFin anterior al inicio).
                var fin = final < inicio ? inicio : final;
                var fechaFin = new DateTimeOffset(fin.ToDateTime(TimeOnly.MinValue), Bogota.GetUtcOffset(fin.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
                if (fechaFin < inicioEpisodio) fechaFin = inicioEpisodio.ToUniversalTime();
                await episodios.CerrarAsync(new CerrarEpisodioCmd(id, EpisodioTipoEgreso.CierreContractual, null, fechaFin,
                    "Cierre contractual automatico (fecha final de la asignacion vencida)", false), false, ct);
                cerrados++;
            }
            catch (InvalidOperationException) { errores++; }
        }
        return new CierreDomiciliarioResultado(hoy, cerrados, iniciados, errores);
    }

    private static TimeZoneInfo ResolverBogota()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Bogota"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time"); }
    }
}
