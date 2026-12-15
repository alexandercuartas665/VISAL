using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Enums;

namespace Visal.Application.Tenancy;

/// <summary>
/// Que turnos ve un usuario en el modulo de Atencion. Admin = TenantRole.Owner o rol
/// "Administrador" / "Profesional Administrativo": ven todos los turnos de la agencia. Los demas
/// solo los coordinados a su propio profesional vinculado ("Profesional Administrativo" es un rol
/// operativo: tiene profesional vinculado para firmar, pero necesita ver todo).
/// </summary>
public sealed record AtencionAlcance(bool EsAdmin, Guid? ProfesionalId)
{
    /// <summary>Null si el usuario no pertenece a la agencia.</summary>
    public static async Task<AtencionAlcance?> ResolverAsync(IApplicationDbContext db, Guid platformUserId, CancellationToken ct = default)
    {
        var tu = await db.TenantUsers.AsNoTracking()
            .Where(u => u.PlatformUserId == platformUserId)
            .Select(u => new { u.TenantRole, u.RolId, u.ProfesionalId })
            .FirstOrDefaultAsync(ct);
        if (tu is null) { return null; }
        var rolNombre = tu.RolId is Guid rolId
            ? await db.Roles.AsNoTracking().Where(r => r.Id == rolId).Select(r => r.Nombre).FirstOrDefaultAsync(ct)
            : null;
        var esAdmin = tu.TenantRole == TenantRole.Owner
                      || string.Equals(rolNombre, "Administrador", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(rolNombre, "Profesional Administrativo", StringComparison.OrdinalIgnoreCase);
        return new AtencionAlcance(esAdmin, tu.ProfesionalId);
    }
}
