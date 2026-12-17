using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;

namespace Visal.Infrastructure.Hospitalizacion;

/// <summary>
/// Capa 9 (doc 4 seccion 4): corre los plazos de hospitalizacion, con el mismo ciclo que el de urgencias. Cada
/// <c>Hospitalizacion:Worker:CicloSeg</c> recorre las unidades activas de cada tenant y procesa las que ya cumplieron el
/// intervalo de la politica de su sede. Apagado por defecto: <c>Hospitalizacion:Worker:Habilitado = true</c> solo en el host
/// que lo debe correr. El log solo lleva ids y conteos.
/// </summary>
public sealed class HospitalizacionVencimientosWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    TimeProvider clock,
    ILogger<HospitalizacionVencimientosWorker> log,
    IHospitalizacionFeature feature) : BackgroundService
{
    public const string ClaveHabilitado = "Hospitalizacion:Worker:Habilitado";
    public const string ClaveCicloSeg = "Hospitalizacion:Worker:CicloSeg";
    /// <summary>Procesa tambien las sedes en piloto (sin HabilitadoProduccion). Solo en desarrollo.</summary>
    public const string ClaveIncluirSedesPiloto = "Hospitalizacion:Worker:IncluirSedesPiloto";

    private readonly SemaphoreSlim _tick = new(1, 1);
    private readonly Dictionary<Guid, DateTimeOffset> _proxima = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Con el modulo apagado en este entorno el worker no corre aunque este habilitado en la configuracion.
        if (!feature.Habilitado)
        {
            log.LogInformation("HospitalizacionVencimientosWorker apagado: Hospitalizacion no esta habilitado en este entorno ({Variable}).", HospitalizacionFeature.Variable);
            return;
        }
        if (!config.GetValue(ClaveHabilitado, false))
        {
            log.LogInformation("HospitalizacionVencimientosWorker apagado por configuracion ({Clave}).", ClaveHabilitado);
            return;
        }
        var ciclo = TimeSpan.FromSeconds(Math.Clamp(config.GetValue(ClaveCicloSeg, 15), 5, 300));
        log.LogInformation("HospitalizacionVencimientosWorker arrancado (ciclo {Ciclo} s).", (int)ciclo.TotalSeconds);
        try { await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken); } catch { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try { await EjecutarCicloAsync(stoppingToken); }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { log.LogWarning(ex, "HospitalizacionVencimientosWorker: ciclo fallo (ignorado)."); }
            try { await Task.Delay(ciclo, stoppingToken); } catch { break; }
        }
        log.LogInformation("HospitalizacionVencimientosWorker detenido.");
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
                    .Where(l => l.Activo && l.Nivel == LocationNivel.Unidad && l.Servicio == LocationServicio.Hospitalizacion)
                    .Select(l => l.TenantId).Distinct().ToListAsync(ct);
            }
            var procesadas = 0;
            foreach (var tenantId in tenantIds)
            {
                ct.ThrowIfCancellationRequested();
                try { procesadas += await TenantAsync(tenantId, ct); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { log.LogWarning(ex, "HospitalizacionVencimientosWorker fallo tenant={TenantId} (ignorado).", tenantId); }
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
            unidades = await scope.ServiceProvider.GetRequiredService<IHospitalizacionVencimientosService>().ListarUnidadesAsync(config.GetValue(ClaveIncluirSedesPiloto, false), ct);
        var ahora = clock.GetUtcNow();
        var n = 0;
        foreach (var unidad in unidades)
        {
            if (_proxima.TryGetValue(unidad, out var cuando) && cuando > ahora) continue;
            try
            {
                using var scope = scopeFactory.CreateScope();
                var r = await scope.ServiceProvider.GetRequiredService<IHospitalizacionVencimientosService>().ProcesarUnidadAsync(unidad, ct);
                _proxima[unidad] = ahora.AddSeconds(Math.Max(5, r.IntervaloSeg));
                n++;
                if (r.AlertasCreadas > 0 || r.ReservasLiberadas > 0 || r.Escaladas > 0 || r.PasosConError > 0)
                    log.LogInformation("Hospitalizacion vencimientos tenant {Tenant} unidad {Unidad}: {Creadas} alertas, {Liberadas} reservas liberadas, {Escaladas} escaladas, {Errores} pasos con error.",
                        tenantId, unidad, r.AlertasCreadas, r.ReservasLiberadas, r.Escaladas, r.PasosConError);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _proxima[unidad] = ahora.AddSeconds(60);
                log.LogWarning(ex, "HospitalizacionVencimientosWorker fallo tenant={TenantId} unidad={Unidad} (ignorado).", tenantId, unidad);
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
