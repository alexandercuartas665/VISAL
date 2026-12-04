using System.Security.Claims;

namespace Visal.SuperAdmin.Components.Plataforma;

/// <summary>
/// Capa 20 Ola 1: gate de las paginas de la plataforma clinica (doc 3 seccion 22). FAIL-CLOSED, a diferencia del
/// menu (que trata "sin claim perms" como acceso completo por compatibilidad): entra el Owner/Admin del tenant
/// (tenant_role, o rol "Administrador" del sistema de roles nuevo), el SuperAdmin de plataforma o quien tenga el
/// permiso explicito. Sin claim perms y sin rol administrativo no hay acceso.
/// </summary>
public sealed record PlataformaPermisos(bool EsAdmin, bool Plataforma, bool AuditoriaLectura, bool CfgAccesoClinico)
{
    public const string PermPlataforma = "plataforma";
    public const string PermAuditoriaLectura = "plataforma.auditoria_lectura";
    public const string PermCfgAccesoClinico = "cfg-acceso-clinico";

    public static PlataformaPermisos Desde(ClaimsPrincipal user)
    {
        static bool Igual(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var esAdmin = Igual(user.FindFirst("platform_role")?.Value, "SuperAdmin")
            || Igual(user.FindFirst("tenant_role")?.Value, "Owner")
            || Igual(user.FindFirst("tenant_role")?.Value, "Admin")
            || Igual(user.FindFirst("rol_nombre")?.Value, "Administrador");
        var perms = new HashSet<string>(
            (user.FindFirst("perms")?.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        var auditoria = esAdmin || perms.Contains(PermAuditoriaLectura);
        return new PlataformaPermisos(
            EsAdmin: esAdmin,
            // El centro de operaciones se abre con "plataforma" o con el permiso de alguno de sus tabs.
            Plataforma: esAdmin || perms.Contains(PermPlataforma) || auditoria,
            AuditoriaLectura: auditoria,
            CfgAccesoClinico: esAdmin || perms.Contains(PermCfgAccesoClinico));
    }
}
