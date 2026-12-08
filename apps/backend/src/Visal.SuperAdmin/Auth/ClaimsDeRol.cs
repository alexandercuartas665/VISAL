using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;

namespace Visal.SuperAdmin.Auth;

/// <summary>
/// IMP-99 (H-HB-1): claims del rol del usuario de agencia, iguales en todos los flujos de login que fijan un tenant
/// (sede, GLOBAL, compatibilidad de una sola membresia, selector de empresa, Google). Emite "rol_id" y "rol_nombre" si
/// hay rol y SIEMPRE el claim "perms" (CSV de modulos con Ver=true; vacio si no hay rol o el rol no tiene permisos).
/// La regla de lectura es fail-closed (<see cref="Components.Shared.PermisoMenu"/>): sin claim o vacio = sin permisos;
/// Owner/Admin/"Administrador"/plataforma entran por bypass.
/// </summary>
public static class ClaimsDeRol
{
    public static async Task AgregarAsync(IApplicationDbContext db, ICollection<Claim> claims, Guid? rolId)
    {
        var permisos = new List<string>();
        if (rolId is Guid id)
        {
            claims.Add(new Claim("rol_id", id.ToString()));
            // rol_nombre permite tratar como admin de agencia al rol "Administrador" aunque el tenant_role legacy
            // siga siendo "Advisor".
            var rolNombre = await db.Roles.IgnoreQueryFilters()
                .Where(r => r.Id == id).Select(r => r.Nombre).FirstOrDefaultAsync();
            if (!string.IsNullOrWhiteSpace(rolNombre))
            {
                claims.Add(new Claim("rol_nombre", rolNombre));
            }
            permisos = await db.RolPermisos.IgnoreQueryFilters()
                .Where(p => p.RolId == id && p.Ver)
                .Select(p => p.Modulo)
                .ToListAsync();
        }
        claims.Add(new Claim("perms", string.Join(',', permisos)));
    }
}
