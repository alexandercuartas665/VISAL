using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;

namespace Visal.Application.Urgencias;

/// <summary>
/// R-fix H-R-5 / H-R-8 / H-R-9 / O-R-7 / O-R-8: nombre visible de los usuarios de plataforma que hicieron cada accion,
/// resuelto por lote (una consulta, sin N+1). Solo el nombre; los ids salen de datos del propio tenant.
/// </summary>
internal static class UrgenciasNombres
{
    public static async Task<IReadOnlyDictionary<Guid, string>> UsuariosAsync(IApplicationDbContext db, IEnumerable<Guid?> ids, CancellationToken ct)
    {
        var lista = ids.OfType<Guid>().Where(g => g != Guid.Empty).Distinct().ToList();
        if (lista.Count == 0) return new Dictionary<Guid, string>();
        return await db.PlatformUsers.AsNoTracking().Where(p => lista.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.DisplayName ?? "", ct);
    }
}
