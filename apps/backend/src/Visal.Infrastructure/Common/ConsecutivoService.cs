using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Visal.Application.Common;

namespace Visal.Infrastructure.Common;

/// <summary>
/// Implementacion SQL nativa de <see cref="IConsecutivoService"/> (Fase 8.1 doc 3 seccion 11).
/// El bloqueo de fila del UPDATE del ON CONFLICT serializa a los llamadores concurrentes de la
/// misma clave: nunca entrega dos veces el mismo valor.
/// </summary>
public sealed class ConsecutivoService(IApplicationDbContextFactory dbFactory, ITenantContext tenant) : IConsecutivoService
{
    private const string Sql =
        "INSERT INTO consecutivos (tenant_id, clave, valor) VALUES (@t, @c, 1) " +
        "ON CONFLICT (tenant_id, clave) DO UPDATE SET valor = consecutivos.valor + 1 " +
        "RETURNING valor";

    public async Task<long> SiguienteAsync(string clave, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var valor = await SiguienteAsync(db, clave, ct);
        await tx.CommitAsync(ct);
        return valor;
    }

    public async Task<long> SiguienteAsync(IApplicationDbContext db, string clave, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (string.IsNullOrWhiteSpace(clave))
            throw new ArgumentException("La clave del consecutivo es obligatoria.", nameof(clave));
        var tx = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("El consecutivo debe pedirse dentro de una transaccion activa del llamador.");
        var tenantId = tenant.TenantId
            ?? throw new InvalidOperationException("No hay una entidad activa para generar el consecutivo.");

        var conn = db.Database.GetDbConnection();
        await using DbCommand cmd = conn.CreateCommand();
        cmd.Transaction = tx.GetDbTransaction();
        cmd.CommandText = Sql;
        AddParam(cmd, "t", tenantId);
        AddParam(cmd, "c", clave.Trim());
        var result = await cmd.ExecuteScalarAsync(ct);
        return Convert.ToInt64(result);
    }

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.Value = value;
        cmd.Parameters.Add(p);
    }
}
