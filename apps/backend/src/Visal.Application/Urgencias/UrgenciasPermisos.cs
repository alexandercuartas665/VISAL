using System.Security.Claims;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 2B: gate de /config/urgencias y /config/aprobadores-clinicos, leido del ClaimsPrincipal del servidor
/// (AE-7). FAIL-CLOSED, igual que <c>PlataformaPermisos</c>: sin claim "perms" y sin rol administrativo no hay acceso.
/// Separacion de funciones (ADR-001 seccion 3): <c>cfg-urgencias</c> edita y NO aprueba. Para aprobar hace falta el
/// permiso EXPLICITO <c>urgencias.protocolo_aprobar</c> (ni Owner/Admin ni SuperAdmin lo tienen implicito) y ademas
/// una fila activa en aprobadores_clinicos para el ambito y la sede, que el servicio vuelve a validar.
/// </summary>
public sealed record UrgenciasPermisos(bool EsAdmin, bool CfgUrgencias, bool CfgAprobadoresClinicos, bool ProtocoloAprobar)
{
    public const string PermCfgUrgencias = "cfg-urgencias";
    public const string PermCfgAprobadoresClinicos = "cfg-aprobadores-clinicos";
    public const string PermProtocoloAprobar = "urgencias.protocolo_aprobar";

    public static UrgenciasPermisos Desde(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        static bool Igual(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var esAdmin = Igual(user.FindFirst("platform_role")?.Value, "SuperAdmin")
            || Igual(user.FindFirst("tenant_role")?.Value, "Owner")
            || Igual(user.FindFirst("tenant_role")?.Value, "Admin")
            || Igual(user.FindFirst("rol_nombre")?.Value, "Administrador");
        var perms = new HashSet<string>(
            (user.FindFirst("perms")?.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        return new UrgenciasPermisos(
            EsAdmin: esAdmin,
            CfgUrgencias: esAdmin || perms.Contains(PermCfgUrgencias),
            CfgAprobadoresClinicos: esAdmin || perms.Contains(PermCfgAprobadoresClinicos),
            ProtocoloAprobar: perms.Contains(PermProtocoloAprobar));
    }
}
