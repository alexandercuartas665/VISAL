using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;

namespace Visal.Infrastructure.Episodios;

/// <summary>
/// D15 (Fase 8.1 Ola 3): worker diario que, a partir de las 02:00 de Bogota, corre
/// <see cref="IEpisodiosDomiciliariosCierreService"/> en cada tenant con episodios domiciliarios abiertos.
/// Revisa cada hora si cambio el dia (patron <c>AlertasWorker</c>); la idempotencia la da el servicio.
/// Se apaga con <c>Episodios:CierreDomiciliario:Enabled = false</c> (IMP-17).
/// </summary>
public sealed class EpisodiosDomiciliariosCierreWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration config,
    TimeProvider clock,
    ILogger<EpisodiosDomiciliariosCierreWorker> log) : BackgroundService
{
    private static readonly TimeSpan LoopDelay = TimeSpan.FromHours(1);
    private static readonly TimeSpan BogotaOffset = TimeSpan.FromHours(-5);
    private const int HoraCorrida = 2;
    private DateOnly? _ultimoDiaCorrido;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Episodios:CierreDomiciliario:Enabled", true))
        {
            log.LogInformation("EpisodiosDomiciliariosCierreWorker apagado por configuracion.");
            return;
        }
        log.LogInformation("EpisodiosDomiciliariosCierreWorker arrancado.");
        try { await Task.Delay(TimeSpan.FromSeconds(45), stoppingToken); } catch { return; }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var ahora = clock.GetUtcNow().ToOffset(BogotaOffset);
                var hoy = DateOnly.FromDateTime(ahora.DateTime);
                if (ahora.Hour >= HoraCorrida && _ultimoDiaCorrido != hoy)
                {
                    await CorrerTodosAsync(stoppingToken);
                    _ultimoDiaCorrido = hoy;
                }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { log.LogWarning(ex, "EpisodiosDomiciliariosCierreWorker: ciclo fallo (ignorado)."); }

            try { await Task.Delay(LoopDelay, stoppingToken); } catch { break; }
        }
        log.LogInformation("EpisodiosDomiciliariosCierreWorker detenido.");
    }

    private async Task CorrerTodosAsync(CancellationToken ct)
    {
        // Tenants con episodios domiciliarios abiertos (sin filtro tenant; solo el id).
        List<Guid> tenantIds;
        using (var scope = scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VisalDbContext>();
            tenantIds = await db.Episodios.IgnoreQueryFilters()
                .Where(e => e.Tipo == EpisodioTipo.Domiciliario && e.Activo
                    && (e.Estado == EpisodioEstado.InProgress || e.Estado == EpisodioEstado.Planned))
                .Select(e => e.TenantId)
                .Distinct()
                .ToListAsync(ct);
        }

        foreach (var tenantId in tenantIds)
        {
            ct.ThrowIfCancellationRequested();
            // Sin usuario: las acciones quedan auditadas como Sistema.
            using var _ = TenantAmbient.Scope(tenantId, null, null);
            using var scope = scopeFactory.CreateScope();
            try
            {
                var svc = scope.ServiceProvider.GetRequiredService<IEpisodiosDomiciliariosCierreService>();
                var r = await svc.CorrerAsync(ct);
                if (r.Cerrados > 0 || r.Iniciados > 0 || r.Errores > 0)
                    log.LogInformation("Cierre domiciliario tenant {Tenant}: {Cerrados} cerrados, {Iniciados} iniciados, {Errores} errores.",
                        tenantId, r.Cerrados, r.Iniciados, r.Errores);
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "EpisodiosDomiciliariosCierreWorker fallo tenant={TenantId} (ignorado).", tenantId);
            }
        }
    }
}
