namespace Visal.SuperAdmin.Mcp;

/// <summary>IMP-146/149: configuracion lista para copiar de cada cliente MCP (una sola fuente para la pagina y el modal).</summary>
public static class McpClientesConfig
{
    public static string UrlServidor(string baseUri) => baseUri.TrimEnd('/') + McpVisalEndpoints.Route;

    public static string ComandoClaudeCode(string url, string token)
        => $"claude mcp add --transport http visal {url} --header \"Authorization: Bearer {token}\"";

    public static string ConfigClaudeDesktop(string url, string token)
        => "{\n  \"mcpServers\": {\n    \"visal\": {\n      \"command\": \"npx\",\n      \"args\": [\"-y\", \"mcp-remote\", \"" + url
           + "\", \"--header\", \"Authorization:Bearer " + token + "\"]\n    }\n  }\n}";

    public static string ConfigAntigravity(string url, string token)
        => "{\n  \"mcpServers\": {\n    \"visal\": {\n      \"serverUrl\": \"" + url
           + "\",\n      \"headers\": { \"Authorization\": \"Bearer " + token + "\" }\n    }\n  }\n}";
}
