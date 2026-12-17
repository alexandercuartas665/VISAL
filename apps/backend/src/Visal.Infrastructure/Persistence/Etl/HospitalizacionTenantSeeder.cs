using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Hospitalizacion;

namespace Visal.Infrastructure.Persistence.Etl;

/// <summary>Corre <see cref="SeedHospitalizacion"/> acotado a un tenant, en una transaccion propia (todo o nada).</summary>
public sealed class HospitalizacionTenantSeeder(IApplicationDbContextFactory dbFactory, ILogger<HospitalizacionTenantSeeder> logger) : IHospitalizacionTenantSeeder
{
    public async Task<bool> SembrarAsync(Guid tenantId, CancellationToken ct = default)
    {
        try
        {
            using var db = dbFactory.Create();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var filas = await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedHospitalizacion.ScriptPara(tenantId)), ct);
            await tx.CommitAsync(ct);
            logger.LogInformation("Siembra de hospitalizacion del tenant {TenantId}: {Filas} filas.", tenantId, filas);
            return true;
        }
        catch (Exception ex)
        {
            // Sin datos del tenant (nombre, correo): solo ids para re-ejecutar.
            logger.LogError(ex, "Fallo la siembra de hospitalizacion del tenant {TenantId} (correlation {CorrelationId}); se puede volver a correr.",
                tenantId, Activity.Current?.TraceId.ToString());
            return false;
        }
    }
}
