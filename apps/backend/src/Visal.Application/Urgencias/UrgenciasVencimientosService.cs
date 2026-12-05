using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 4A (doc 4 seccion 4, pasos 1-6; C1, C3, C10, C16). Lo que hace el worker en UNA unidad del tenant
/// ambiente, con la politica de la sede de esa unidad: ninguna constante clinica vive aqui. Cada paso corre en su
/// propio contexto y transaccion, con try/catch: un paso con error no detiene a los demas. Idempotente: un segundo
/// tick (o un reinicio) no duplica alertas (CrearSiNoExisteAsync + ReevaluacionProgramada.AlertaId).
/// Los pasos 7 (saturacion) y 8 (hitos de codigos) llegan con la Ola 5.
/// </summary>
public interface IUrgenciasVencimientosService
{
    /// <summary>Unidades activas nivel Unidad, servicio Urgencias, del tenant ambiente.</summary>
    Task<IReadOnlyList<Guid>> ListarUnidadesAsync(CancellationToken ct = default);
    Task<VencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default);
}

/// <param name="IntervaloSeg">WorkerIntervaloSeg de la politica de la sede de la unidad (cuando volver a correrla).</param>
public sealed record VencimientosResultado(int ReevaluacionesVencidas, int TiempoObjetivo, int CriticosSinUbicacion, int NnProlongados,
    int PrealertasSinLlegada, int Escaladas, int PasosConError, int IntervaloSeg)
{
    public int AlertasCreadas => ReevaluacionesVencidas + TiempoObjetivo + CriticosSinUbicacion + NnProlongados + PrealertasSinLlegada;
}

public sealed class UrgenciasVencimientosService(
    IApplicationDbContextFactory dbFactory,
    TimeProvider clock,
    IUrgenciasPolicyService politicas,
    IAlertaClinicaService alertas,
    ILogger<UrgenciasVencimientosService> log) : IUrgenciasVencimientosService
{
    public async Task<IReadOnlyList<Guid>> ListarUnidadesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.Locations.AsNoTracking()
            .Where(l => l.Activo && l.Nivel == LocationNivel.Unidad && l.Servicio == LocationServicio.Urgencias)
            .OrderBy(l => l.Id).Select(l => l.Id).ToListAsync(ct);
    }

    public async Task<VencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        UrgenciasPolicyDto politica;
        using (var db = dbFactory.Create())
        {
            var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId, ct)
                ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
            var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct)
                ?? throw new InvalidOperationException("La unidad de urgencias no tiene sede.");
            politica = await politicas.GetAsync(sede, ct);
        }
        var errores = 0;
        async Task<int> Paso(string nombre, Func<IApplicationDbContext, Task<int>> paso)
        {
            try
            {
                using var db = dbFactory.Create();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var n = await paso(db);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return n;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errores++;
                // Sin PHI (C16): solo el paso y la unidad.
                log.LogWarning(ex, "UrgenciasVencimientos paso {Paso} fallo en unidad {Unidad} (ignorado).", nombre, unidadLocationId);
                return 0;
            }
        }

        var r1 = await Paso("reevaluaciones", db => ReevaluacionesVencidasAsync(db, unidadLocationId, politica, ct));
        var r2 = await Paso("tiempo_objetivo", db => TiempoObjetivoAsync(db, unidadLocationId, ct));
        var r3 = await Paso("critico_sin_ubicacion", db => CriticoSinUbicacionAsync(db, unidadLocationId, politica, ct));
        var r4 = await Paso("nn_prolongado", db => NnProlongadoAsync(db, unidadLocationId, politica, ct));
        var r5 = await Paso("prealerta_sin_llegada", db => PrealertaSinLlegadaAsync(db, unidadLocationId, politica, ct));
        var r6 = await Paso("escalamiento", db => EscalarAsync(db, unidadLocationId, politica, ct));
        return new VencimientosResultado(r1, r2, r3, r4, r5, r6, errores, politica.WorkerIntervaloSeg);
    }

    // ---------- pasos ----------

    /// <summary>Paso 1: pendiente vencida -> Vencida + alerta (Critica si el nivel vigente es critico segun la politica).</summary>
    private async Task<int> ReevaluacionesVencidasAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var abiertos = AbiertosDeUnidad(db, unidad);
        var vencidas = await db.ReevaluacionesProgramadas
            .Where(r => r.Estado == ReevaluacionEstado.Pendiente && r.VenceEn < ahora && abiertos.Any(e => e.Id == r.EpisodioId))
            .ToListAsync(ct);
        if (vencidas.Count == 0) return 0;
        var epIds = vencidas.Select(r => r.EpisodioId).Distinct().ToList();
        var eps = await db.Episodios.Where(e => epIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        var niveles = await NivelesVigentesAsync(db, epIds, ct);
        var creadas = 0;
        foreach (var r in vencidas)
        {
            var e = eps[r.EpisodioId];
            r.Estado = ReevaluacionEstado.Vencida;
            r.VencidaDetectadaEn = ahora;
            if (r.AlertaId is not null) continue;   // ancla C3
            var nivel = niveles.GetValueOrDefault(e.Id);
            var critico = nivel is int n && EsCritico(n, politica);
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.ReevaluacionVencida,
                critico ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia,
                $"Reevaluacion vencida - {e.Numero}" + (nivel is int nv ? $" N{nv}" : ""), null, e, r.Id, nameof(ReevaluacionProgramada),
                new { venceEn = r.VenceEn, nivel, minutosExcedidos = (int)Math.Floor((ahora - r.VenceEn).TotalMinutes) }), ct);
            r.AlertaId = a.AlertaId;
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 2: Triaged sin box con el tiempo objetivo del triaje vigente excedido.</summary>
    private async Task<int> TiempoObjetivoAsync(IApplicationDbContext db, Guid unidad, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var creadas = 0;
        foreach (var (e, t) in await EnEsperaConTriajeAsync(db, unidad, ct))
        {
            var minutos = (ahora - t.OcurridoEn).TotalMinutes;
            if (minutos <= t.TiempoObjetivoMin) continue;
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.TiempoObjetivoExcedido, AlertaSeveridad.Advertencia,
                $"Tiempo objetivo excedido - {e.Numero} N{t.NivelFinal}", null, e,
                payload: new { nivel = t.NivelFinal, t.TiempoObjetivoMin, minutosEspera = (int)Math.Floor(minutos) }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 3: Triaged con nivel critico (politica) sin box por mas de CriticoSinUbicacionMin.</summary>
    private async Task<int> CriticoSinUbicacionAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var creadas = 0;
        foreach (var (e, t) in await EnEsperaConTriajeAsync(db, unidad, ct))
        {
            if (!EsCritico(t.NivelFinal, politica) || (ahora - t.OcurridoEn).TotalMinutes <= politica.CriticoSinUbicacionMin) continue;
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.CriticoSinUbicacion, AlertaSeveridad.Critica,
                $"Critico sin box - {e.Numero} N{t.NivelFinal}", null, e,
                payload: new { nivel = t.NivelFinal, politica.CriticoSinUbicacionMin }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 4: NN abierto (llegado) por mas de NnProlongadoHoras desde el inicio del episodio.</summary>
    private async Task<int> NnProlongadoAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var limite = clock.GetUtcNow().AddHours(-politica.NnProlongadoHoras);
        var nn = await AbiertosDeUnidad(db, unidad).Where(e => e.EsNn && e.Estado != EpisodioEstado.Planned && e.FechaInicio < limite).ToListAsync(ct);
        var creadas = 0;
        foreach (var e in nn)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.NnProlongado, AlertaSeveridad.Info,
                $"NN sin identificar > {politica.NnProlongadoHoras} h - {e.Numero}", null, e, payload: new { politica.NnProlongadoHoras }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 5: prealerta Planned con PrealertaEn + ETA + PrealertaSinLlegadaMin vencido.</summary>
    private async Task<int> PrealertaSinLlegadaAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var pre = await (from e in AbiertosDeUnidad(db, unidad).Where(e => e.Estado == EpisodioEstado.Planned)
                         join i in db.UrgenciasIngresos on e.Id equals i.EpisodioId
                         where i.PrealertaEn != null
                         select new { e, i.PrealertaEn, i.EtaMinutos }).ToListAsync(ct);
        var creadas = 0;
        foreach (var p in pre)
        {
            var limite = p.PrealertaEn!.Value.AddMinutes((p.EtaMinutos ?? 0) + politica.PrealertaSinLlegadaMin);
            if (limite >= ahora) continue;
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.PrealertaSinLlegada, AlertaSeveridad.Advertencia,
                $"Prealerta sin llegada - {p.e.Numero}", null, p.e, payload: new { p.PrealertaEn, p.EtaMinutos, politica.PrealertaSinLlegadaMin }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 6 (C10): alertas de urgencias de la unidad sin acuse en EscalarAlertaSinAcuseMin -> rol de la politica.</summary>
    private async Task<int> EscalarAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        if (politica.EscalarAlertaARolId is not Guid rolId) return 0;
        var limite = clock.GetUtcNow().AddMinutes(-politica.EscalarAlertaSinAcuseMin);
        var ids = await db.AlertasClinicas.Where(a => a.Modulo == AlertaModulo.Urgencias && a.Estado == AlertaEstado.Abierta
                && a.UnidadLocationId == unidad && a.CreadaEn < limite).Select(a => a.Id).ToListAsync(ct);
        if (ids.Count == 0) return 0;
        var rol = await db.Roles.AsNoTracking().Where(r => r.Id == rolId && r.Activo).Select(r => r.Nombre).FirstOrDefaultAsync(ct);
        if (rol is null)
        {
            log.LogWarning("UrgenciasVencimientos: el rol de escalamiento {Rol} no existe o esta inactivo; {N} alertas sin escalar en unidad {Unidad}.",
                rolId, ids.Count, unidad);
            return 0;
        }
        var n = 0;
        foreach (var id in ids)
            if (await alertas.EscalarAsync(db, id, rol, rolId, ct)) n++;
        return n;
    }

    // ---------- helpers ----------

    public static bool EsCritico(int nivel, UrgenciasPolicyDto politica) =>
        politica.OrdenNivelesAscendente ? nivel <= politica.NivelCriticoMax : nivel >= politica.NivelCriticoMax;

    private static IQueryable<Episodio> AbiertosDeUnidad(IApplicationDbContext db, Guid unidad) =>
        db.Episodios.Where(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.UnidadActualId == unidad
            && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError);

    private sealed record TriajeVigente(Guid EpisodioId, int NivelFinal, DateTimeOffset OcurridoEn, int TiempoObjetivoMin);

    /// <summary>Triaged sin box de la unidad con su triaje vigente (dos consultas).</summary>
    private static async Task<IReadOnlyList<(Episodio E, TriajeVigente T)>> EnEsperaConTriajeAsync(IApplicationDbContext db, Guid unidad, CancellationToken ct)
    {
        var eps = await AbiertosDeUnidad(db, unidad).Where(e => e.Estado == EpisodioEstado.Triaged && e.UbicacionActualId == null).ToListAsync(ct);
        if (eps.Count == 0) return [];
        var vig = await VigentesAsync(db, eps.Select(e => e.Id).ToList(), ct);
        return eps.Where(e => vig.ContainsKey(e.Id)).Select(e => (e, vig[e.Id])).ToList();
    }

    private static async Task<Dictionary<Guid, TriajeVigente>> VigentesAsync(IApplicationDbContext db, List<Guid> epIds, CancellationToken ct)
    {
        var filas = await db.Triajes.AsNoTracking().Where(t => epIds.Contains(t.EpisodioId))
            .Select(t => new { t.EpisodioId, t.Secuencia, t.NivelFinal, t.OcurridoEn, t.TiempoObjetivoMin }).ToListAsync(ct);
        return filas.GroupBy(t => t.EpisodioId).ToDictionary(g => g.Key, g =>
        {
            var v = g.OrderByDescending(t => t.Secuencia).First();
            return new TriajeVigente(v.EpisodioId, v.NivelFinal, v.OcurridoEn, v.TiempoObjetivoMin);
        });
    }

    private static async Task<Dictionary<Guid, int>> NivelesVigentesAsync(IApplicationDbContext db, List<Guid> epIds, CancellationToken ct) =>
        (await VigentesAsync(db, epIds, ct)).ToDictionary(k => k.Key, v => v.Value.NivelFinal);
}
