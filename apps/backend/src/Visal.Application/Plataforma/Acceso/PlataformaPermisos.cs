using System.Security.Claims;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20: gate de las paginas y endpoints de la plataforma clinica (vive en Application para poder probarlo) (doc 3 seccion 22). FAIL-CLOSED, a diferencia del menu (que
/// trata "sin claim perms" como acceso completo por compatibilidad): entra el Owner/Admin del tenant (tenant_role, o
/// rol "Administrador" del sistema de roles nuevo), el SuperAdmin de plataforma o quien tenga el permiso explicito.
/// Sin claim perms y sin rol administrativo no hay acceso.
/// Excepcion (Ola 2 recortada): <c>historias.acceso_emergencia</c> es EXPLICITO para todos; ni Owner/Admin ni
/// SuperAdmin lo tienen implicito (el gate es el permiso, no el rol).
/// </summary>
public sealed record PlataformaPermisos(bool EsAdmin, bool Plataforma, bool AuditoriaLectura, bool CfgAccesoClinico,
    bool AccesosEmergenciaRevisar, bool AccesoEmergenciaSolicitar)
{
    public const string PermPlataforma = "plataforma";
    public const string PermAuditoriaLectura = "plataforma.auditoria_lectura";
    public const string PermCfgAccesoClinico = "cfg-acceso-clinico";
    public const string PermAccesosEmergenciaRevisar = "plataforma.accesos_emergencia.revisar";
    public const string PermAccesoEmergenciaSolicitar = "historias.acceso_emergencia";

    /// <summary>El tab "Accesos de emergencia" abre con revisar O solicitar; cada seccion se gatea por su permiso.</summary>
    public bool AccesosEmergencia => AccesosEmergenciaRevisar || AccesoEmergenciaSolicitar;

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
        var revisar = esAdmin || perms.Contains(PermAccesosEmergenciaRevisar);
        var solicitar = perms.Contains(PermAccesoEmergenciaSolicitar);   // explicito, sin implicito por rol
        return new PlataformaPermisos(
            EsAdmin: esAdmin,
            // El centro de operaciones se abre con "plataforma" o con el permiso de alguno de sus tabs.
            Plataforma: esAdmin || perms.Contains(PermPlataforma) || auditoria || revisar || solicitar,
            AuditoriaLectura: auditoria,
            CfgAccesoClinico: esAdmin || perms.Contains(PermCfgAccesoClinico),
            AccesosEmergenciaRevisar: revisar,
            AccesoEmergenciaSolicitar: solicitar);
    }
}
