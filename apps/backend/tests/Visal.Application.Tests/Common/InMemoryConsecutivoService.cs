using System.Collections.Concurrent;
using Visal.Application.Common;

namespace Visal.Application.Tests.Common;

/// <summary>
/// Doble en memoria de <see cref="IConsecutivoService"/> (Fase 8.1 doc 3 seccion 11) para los tests
/// con EF InMemory, que no soporta el SQL nativo ON CONFLICT. Contador por (tenant, clave).
/// La sobrecarga con db ignora la transaccion (InMemory no tiene transacciones reales).
/// </summary>
public sealed class InMemoryConsecutivoService(Func<Guid?> tenantId) : IConsecutivoService
{
    private readonly ConcurrentDictionary<(Guid, string), long> _valores = new();

    public InMemoryConsecutivoService(ITenantContext tenant) : this(() => tenant.TenantId) { }

    public Task<long> SiguienteAsync(string clave, CancellationToken ct = default)
    {
        var t = tenantId() ?? throw new InvalidOperationException("No hay una entidad activa para generar el consecutivo.");
        return Task.FromResult(_valores.AddOrUpdate((t, clave.Trim()), 1, (_, v) => v + 1));
    }

    public Task<long> SiguienteAsync(IApplicationDbContext db, string clave, CancellationToken ct = default) =>
        SiguienteAsync(clave, ct);
}
