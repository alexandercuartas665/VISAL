using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;

namespace Visal.Infrastructure.Urgencias;

/// <summary>
/// Capa 8 Ola 4A (doc 4 seccion 4; C1, C2, C16). Ciclo tecnico cada <c>Urgencias:Worker:CicloSeg</c> (default 15 s;
/// no es una constante clinica). En cada ciclo lista los tenants con unidades de urgencias activas (unica consulta con
/// IgnoreQueryFilters), y por tenant, con <see cref="TenantAmbient"/> fijado y scope propio, corre cada unidad cuyo
/// intervalo de la politica de su sede (WorkerIntervaloSeg) ya paso. Tras un reinicio todas corren de inmediato; la
/// idempotencia del servicio evita duplicados. Un SemaphoreSlim impide ticks solapados. Apagado por defecto (opt-in):
/// <c>Urgencias:Worker:Habilitado = true</c> solo en el host que lo debe correr (C2). Log sin PHI: ids y conteos.
/// </summary>
public sealed class UrgenciasVencimientosWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    TimeProvider clock,
    ILogger<UrgenciasVencimientosWorker> log,
    IUrgenciasFeature feature) : BackgroundService
{
    public const string ClaveHabilitado = "Urgencias:Worker:Habilitado";
    public const string ClaveCicloSeg = "Urgencias:Worker:CicloSeg";

    private readonly SemaphoreSlim _tick = new(1, 1);
    private readonly Dictionary<Guid, DateTimeOffset> _proxima = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // IMP-106: con Urgencias apagado en este entorno el worker no corre aunque Urgencias:Worker:Habilitado este en true.
        if (!feature.Habilitado)
        {
            log.LogInformation("UrgenciasVencimientosWorker apagado: Urgencias no esta habilitado en este entorno ({Variable}).", UrgenciasFeature.Variable);
            return;
        }
        if (!config.GetValue(ClaveHabilitado, false))
        {
            log.LogInformation("UrgenciasVencimientosWorker apagado por configuracion ({Clave}).", ClaveHabilitado);
            return;
        }
        var ciclo = TimeSpan.FromSeconds(Math.Clamp(config.GetValue(ClaveCicloSeg, 15), 5, 300));
        log.LogInformation("UrgenciasVencimientosWorker arrancado (ciclo {Ciclo} s).", (int)ciclo.TotalSeconds);
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await EjecutarCicloAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { log.LogWarning(ex, "UrgenciasVencimientosWorker: ciclo fallo (ignorado)."); }
            try { await Task.Delay(ciclo, stoppingToken); } catch { break; }
        }
        log.LogInformation("UrgenciasVencimientosWorker detenido.");
    }

    /// <summary>Un ciclo completo (publico para los tests). Si ya hay uno en curso, no hace nada.</summary>
    public async Task<int> EjecutarCicloAsync(CancellationToken ct)
    {
        if (!await _tick.WaitAsync(0, ct)) return 0;
        try
        {
            List<Guid> tenantIds;
            using (var scope = scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VisalDbContext>();
                tenantIds = await db.Locations.IgnoreQueryFilters()
                    .Where(l => l.Activo && l.Nivel == LocationNivel.Unidad && l.Servicio == LocationServicio.Urgencias)
                    .Select(l => l.TenantId).Distinct().ToListAsync(ct);
            }
            var procesadas = 0;
            foreach (var tenantId in tenantIds)
            {
                ct.ThrowIfCancellationRequested();
                try { procesadas += await TenantAsync(tenantId, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { log.LogWarning(ex, "UrgenciasVencimientosWorker fallo tenant={TenantId} (ignorado).", tenantId); }
            }
            return procesadas;
        }
        finally { _tick.Release(); }
    }

    private async Task<int> TenantAsync(Guid tenantId, CancellationToken ct)
    {
        // Sin usuario: las acciones quedan auditadas como Sistema.
        using var _ = TenantAmbient.Scope(tenantId, null, null);
        IReadOnlyList<Guid> unidades;
        using (var scope = scopeFactory.CreateScope())
            unidades = await scope.ServiceProvider.GetRequiredService<IUrgenciasVencimientosService>().ListarUnidadesAsync(ct);
        var ahora = clock.GetUtcNow();
        var n = 0;
        foreach (var unidad in unidades)
        {
            if (_proxima.TryGetValue(unidad, out var cuando) && cuando > ahora) continue;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var r = await scope.ServiceProvider.GetRequiredService<IUrgenciasVencimientosService>().ProcesarUnidadAsync(unidad, ct);
                _proxima[unidad] = ahora.AddSeconds(Math.Max(5, r.IntervaloSeg));
                n++;
                if (r.AlertasCreadas > 0 || r.Escaladas > 0 || r.PasosConError > 0)
                    log.LogInformation("Urgencias vencimientos tenant {Tenant} unidad {Unidad}: {Creadas} alertas, {Escaladas} escaladas, {Errores} pasos con error.",
                        tenantId, unidad, r.AlertasCreadas, r.Escaladas, r.PasosConError);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _proxima[unidad] = ahora.AddSeconds(60);
                log.LogWarning(ex, "UrgenciasVencimientosWorker fallo tenant={TenantId} unidad={Unidad} (ignorado).", tenantId, unidad);
            }
        }
        return n;
    }

    public override void Dispose()
    {
        _tick.Dispose();
        base.Dispose();
    }
}
