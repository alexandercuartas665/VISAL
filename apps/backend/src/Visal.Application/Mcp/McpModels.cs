namespace Visal.Application.Mcp;

/// <summary>
/// IMP-146: identidad con la que corre una llamada del servidor MCP de VISAL. La resuelve el token personal:
/// la IA actua COMO este usuario (mismos permisos de menu, auditoria a su nombre).
/// </summary>
public sealed record McpActor(
    Guid TokenId,
    Guid TenantId,
    Guid TenantUserId,
    Guid PlatformUserId,
    string Nombre,
    bool EsAdmin,
    IReadOnlySet<string> Permisos,
    Guid? SucursalId)
{
    /// <summary>Misma regla que el menu (PermisoMenu.Puede): admin de la agencia ve todo; si no, la clave del rol.</summary>
    public bool Puede(string clave) => EsAdmin || Permisos.Contains(clave);
}

/// <summary>Herramienta publicada en tools/list. El esquema va como texto JSON (JSON Schema).</summary>
public sealed record McpToolSpec(string Name, string Description, string InputSchemaJson, bool ReadOnly, bool Destructive = false);

/// <summary>Resultado de una herramienta: texto JSON para la IA, si es error, y lo que se guarda en auditoria.</summary>
public sealed record McpToolResult(string Json, bool IsError, object? AuditBefore = null, object? AuditAfter = null);

/// <summary>Conjunto de herramientas que expone el servidor MCP de VISAL para un usuario concreto.</summary>
public interface IVisalMcpToolset
{
    /// <summary>Herramientas visibles para el actor (segun sus permisos de menu).</summary>
    IReadOnlyList<McpToolSpec> GetSpecs(McpActor actor);

    Task<McpToolResult> ExecuteAsync(string name, string argumentsJson, McpActor actor, CancellationToken ct);
}
