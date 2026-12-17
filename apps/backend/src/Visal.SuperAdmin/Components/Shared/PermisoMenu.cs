using System.Security.Claims;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Menu;

namespace Visal.SuperAdmin.Components.Shared;

/// <summary>
/// IMP-99: regla UNICA de "puede ver el modulo" que usan el menu lateral (NavMenu) y el gate de pagina del router. Invariante:
/// la pagina se gatea con la MISMA clave del catalogo del menu y con esta MISMA funcion, asi que lo que el menu oculta la
/// URL tampoco lo abre. Bypass: operador de plataforma y admin de agencia (tenant_role Owner/Admin o rol "Administrador").
/// H-HB-1: sin claim perms o vacio = sin permisos (fail-closed); el login emite siempre el claim.
/// </summary>
public static class PermisoMenu
{
    /// <summary>Usuario vinculado a un profesional (claim "profesional_id" con valor), como en el login y en /atencion.</summary>
    public static bool EsProfesional(ClaimsPrincipal user) =>
        !string.IsNullOrEmpty(user.FindFirst("profesional_id")?.Value);

    /// <summary>Operador de plataforma o admin de agencia: ven todo sin filtrar por permisos.</summary>
    public static bool EsAdminAgencia(ClaimsPrincipal user)
    {
        if (user.FindFirst("platform_role") is not null) { return true; }
        var rol = user.FindFirst("tenant_role")?.Value ?? "";
        var rolNombre = user.FindFirst("rol_nombre")?.Value ?? "";
        return rol.Equals("Owner", StringComparison.OrdinalIgnoreCase)
            || rol.Equals("Admin", StringComparison.OrdinalIgnoreCase)
            || rolNombre.Equals("Administrador", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Modulos del claim perms. IMP-99 H-HB-1, fail-closed: sin claim (sesion vieja) o vacio = conjunto
    /// vacio, sin permisos. El bypass de admin va aparte (<see cref="EsAdminAgencia"/>).</summary>
    public static HashSet<string> Perms(ClaimsPrincipal user) =>
        new((user.FindFirst("perms")?.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>Nucleo compartido: el menu lo llama con su estado ya calculado, el router con los claims.</summary>
    public static bool Puede(bool esAdmin, IReadOnlySet<string>? perms, string clave)
    {
        if (esAdmin) { return true; }
        return perms is not null && perms.Contains(clave); // fail-closed: null o vacio = sin permiso
    }

    public static bool Puede(ClaimsPrincipal user, string clave) => Puede(EsAdminAgencia(user), Perms(user), clave);

    /// <summary>IMP-134: opciones que, ademas de Atencion, puede ver en su menu reducido quien esta vinculado a un profesional.
    /// El permiso del rol se revisa aparte, con la misma regla del menu completo.</summary>
    public static bool EnMenuProfesional(NavMenuItemDto item) => !item.External && (item.Key is "urgencias" or "hospitalizacion" or "hospitalizacion-limpieza");

    /// <summary>Clave del catalogo del menu para una ruta (sin "/" inicial ni query); null si la ruta no esta en el menu
    /// o su opcion no se gatea por permiso.</summary>
    public static string? ClaveDelCatalogo(string ruta)
    {
        var href = ruta.Split('?', '#')[0].Trim('/');
        return NavMenuCatalog.Items
            .FirstOrDefault(i => i.Gate == NavGate.Permission && string.Equals(i.Href, href, StringComparison.OrdinalIgnoreCase))
            ?.Permission;
    }

    /// <summary>Texto del gate: mismo formato que los gates de pagina existentes (Urgencias, Ubicaciones, Plataforma).</summary>
    public static string MensajeSinPermiso(string clave)
    {
        var etiqueta = ModuloCatalogo.Todos.FirstOrDefault(m => string.Equals(m.Key, clave, StringComparison.OrdinalIgnoreCase))?.Label ?? clave;
        return $"No tienes el permiso \"{etiqueta}\" ({clave}). Pidelo al administrador de la entidad.";
    }
}

/// <summary>
/// IMP-99: marca una pagina con la clave del menu que la gatea. El router (Routes.razor) evalua
/// <see cref="PermisoMenu.Puede(ClaimsPrincipal, string)"/> ANTES de instanciar la pagina: sin permiso pinta el aviso (o
/// redirige a <see cref="SinPermisoIrA"/>) y la pagina no consulta nada. Con <see cref="PorRuta"/> la clave sale del
/// catalogo del menu para la ruta pedida (paginas con parametro, ej. /catalogo/{TipoSlug}); ruta sin clave = sin acceso.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false)]
public sealed class PermisoMenuAttribute : Attribute
{
    public PermisoMenuAttribute(string clave) => Clave = clave;

    public PermisoMenuAttribute() { }

    public string? Clave { get; }

    /// <summary>La clave sale de NavMenuCatalog para la ruta pedida.</summary>
    public bool PorRuta { get; init; }

    /// <summary>Si se indica, el usuario sin permiso se redirige aqui (replace) en vez de ver el aviso.</summary>
    public string? SinPermisoIrA { get; init; }

    /// <summary>IMP-99 (commit C): el usuario sin permiso que tiene claim "profesional_id" se redirige aqui (gana sobre
    /// <see cref="SinPermisoIrA"/>). Ej. /admision -> /atencion, como el login del profesional.</summary>
    public string? ProfesionalIrA { get; init; }

    public static PermisoMenuAttribute? De(Type? pagina) =>
        pagina is null ? null : (PermisoMenuAttribute?)Attribute.GetCustomAttribute(pagina, typeof(PermisoMenuAttribute), inherit: false);
}
