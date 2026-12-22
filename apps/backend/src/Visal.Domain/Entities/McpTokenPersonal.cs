using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// IMP-146: token PERSONAL con el que una IA externa (Claude, etc.) se conecta al servidor MCP de VISAL
/// (POST /api/mcp). Lo emite cada usuario para si mismo en la pantalla "Conectar IA" (permiso conectar-ia).
/// Solo se guarda el hash SHA-256; el valor se muestra una sola vez. La IA actua COMO el dueno del token:
/// mismos permisos de menu, auditoria a su nombre. Tope de 10 activos por usuario.
/// </summary>
public class McpTokenPersonal : TenantEntity
{
    /// <summary>Usuario de la agencia dueno del token (tenant_users.id).</summary>
    public Guid TenantUserId { get; set; }

    /// <summary>Etiqueta para reconocerlo, ej. "Claude de mi PC".</summary>
    public string Nombre { get; set; } = string.Empty;

    /// <summary>SHA-256 en hexadecimal del token completo. Nunca se guarda el token.</summary>
    public string TokenHash { get; set; } = string.Empty;

    /// <summary>Primeros 8 caracteres del token, para reconocerlo en la lista.</summary>
    public string Prefijo { get; set; } = string.Empty;

    /// <summary>Null = sin vencimiento.</summary>
    public DateTimeOffset? ExpiraEn { get; set; }

    public DateTimeOffset? UltimoUsoEn { get; set; }

    public DateTimeOffset? RevocadoEn { get; set; }

    public Guid? RevocadoPor { get; set; }
}
