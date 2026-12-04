using Visal.Application.Plataforma.Acceso;

namespace Visal.SuperAdmin.Auth;

/// <summary>
/// Capa 20 Ola 1: origen tecnico de una lectura clinica para la auditoria (IP, correlation id, sesion). Usa el mismo
/// IHttpContextAccessor que CookieUserContext (en circuitos Blazor es el contexto de la conexion). El correlation id
/// es el TraceId de la actividad actual o el TraceIdentifier de la peticion hasta que llegue el CorrelationIdMiddleware
/// (doc 4 seccion 7); la sesion (claim sid) llega con la ola de sesiones.
/// </summary>
public sealed class HttpClinicalAccessOrigen(IHttpContextAccessor accessor) : IClinicalAccessOrigen
{
    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    public string? CorrelationId =>
        System.Diagnostics.Activity.Current?.TraceId.ToString() ?? accessor.HttpContext?.TraceIdentifier;

    public string? SesionId => accessor.HttpContext?.User.FindFirst("sid")?.Value;
}
