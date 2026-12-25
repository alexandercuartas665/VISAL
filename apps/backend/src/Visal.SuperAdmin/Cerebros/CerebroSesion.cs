using System.Security.Claims;
using Visal.Application.Cerebros;
using Visal.SuperAdmin.Components.Shared;

namespace Visal.SuperAdmin.Cerebros;

/// <summary>
/// Reglas de sesion del modulo Cerebros, compartidas por las paginas (/cerebros, /cerebros/{slug}) y los endpoints de
/// descarga: la clave del menu, quien edita y el <see cref="CerebroActor"/> que exigen los servicios.
/// Ver = permiso "cerebros" (o admin de agencia por bypass, la regla del menu). Editar = admin o "cerebros.editar".
/// </summary>
public static class CerebroSesion
{
    /// <summary>Clave del menu y del permiso de ver el modulo (NavMenuCatalog / ModuloCatalogo).</summary>
    public const string PermisoVer = "cerebros";

    /// <summary>Puede ver el modulo: la MISMA regla del menu y del gate de pagina.</summary>
    public static bool PuedeVer(ClaimsPrincipal user) => PermisoMenu.Puede(user, PermisoVer);

    /// <summary>Puede escribir en los cerebros: admin de agencia o permiso "cerebros.editar".</summary>
    public static bool PuedeEditar(ClaimsPrincipal user)
        => PermisoMenu.EsAdminAgencia(user) || PermisoMenu.Puede(user, CerebroActor.PermisoEditar);

    /// <summary>
    /// Actor del usuario de la sesion. UsuarioId = usuario de PLATAFORMA (claim NameIdentifier, el mismo de
    /// ITenantContext.UserId y de la auditoria). Null sin tenant (operador de plataforma) o sin usuario.
    /// </summary>
    public static CerebroActor? Actor(ClaimsPrincipal user)
    {
        if (!Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tenantId)) { return null; }
        if (!Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId)) { return null; }
        var nombre = user.FindFirst(ClaimTypes.Name)?.Value;
        if (string.IsNullOrWhiteSpace(nombre)) { nombre = user.FindFirst(ClaimTypes.Email)?.Value ?? "Usuario"; }
        var esAdmin = PermisoMenu.EsAdminAgencia(user);
        return new CerebroActor(tenantId, userId, nombre, esAdmin || PermisoMenu.Puede(user, CerebroActor.PermisoEditar), esAdmin);
    }

    /// <summary>Sede del claim (para el TenantAmbient de las llamadas del circuito).</summary>
    public static Guid? Sucursal(ClaimsPrincipal user)
        => Guid.TryParse(user.FindFirst("sucursal_id")?.Value, out var s) ? s : null;
}
