using System.Security.Claims;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Permisos de Hospitalizacion leidos del ClaimsPrincipal del servidor, con el criterio de <c>UrgenciasPermisos</c>: sin
/// claim "perms" y sin rol administrativo no hay acceso. <c>cfg-hospitalizacion</c> edita y NO aprueba: aprobar y habilitar
/// la sede piden <c>hospitalizacion.policy_aprobar</c> explicito (ni el administrador lo tiene implicito).
/// </summary>
public sealed record HospitalizacionPermisos(bool EsAdmin, bool Configurar, bool PolicyAprobar)
{
    public const string PermConfigurar = "cfg-hospitalizacion";
    public const string PermPolicyAprobar = "hospitalizacion.policy_aprobar";

    public static HospitalizacionPermisos Desde(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        // Misma regla de administrador que Urgencias (una sola definicion).
        var esAdmin = Urgencias.UrgenciasPermisos.Desde(user).EsAdmin;
        var perms = new HashSet<string>(
            (user.FindFirst("perms")?.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        return new HospitalizacionPermisos(esAdmin, esAdmin || perms.Contains(PermConfigurar), perms.Contains(PermPolicyAprobar));
    }
}
