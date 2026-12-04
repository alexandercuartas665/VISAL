using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Urgencias;

namespace Visal.Infrastructure.Persistence.Etl;

/// <summary>
/// IMP-90: corre <see cref="SeedCodigoActivacionTipos"/> y <see cref="SeedProtocolosTriaje"/> acotados a un tenant, en
/// una transaccion propia (todo o nada para ese tenant). Una sola fuente del seed: el mismo SQL de las migraciones.
/// </summary>
public sealed class UrgenciasTenantSeeder(IApplicationDbContextFactory dbFactory, ILogger<UrgenciasTenantSeeder> logger) : IUrgenciasTenantSeeder
{
    public async Task<bool> SembrarAsync(Guid tenantId, CancellationToken ct = default)
    {
        try
        {
            using var db = dbFactory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var filas = await db.Database.ExecuteSqlRawAsync(SeedCodigoActivacionTipos.ScriptPara(tenantId), ct);
            filas += await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedProtocolosTriaje.ScriptPara(tenantId)), ct);
            await tx.CommitAsync(ct);
            logger.LogInformation("Siembra de urgencias del tenant {TenantId}: {Filas} filas.", tenantId, filas);
            return true;
        }
        catch (Exception ex)
        {
            // Sin datos del tenant (nombre, correo): solo ids para re-ejecutar.
            logger.LogError(ex, "Fallo la siembra de urgencias del tenant {TenantId} (correlation {CorrelationId}); se puede volver a correr.",
                tenantId, Activity.Current?.TraceId.ToString());
            return false;
        }
    }
}
