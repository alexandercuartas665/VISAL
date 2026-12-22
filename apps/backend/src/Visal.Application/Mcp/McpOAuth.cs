using System.Security.Cryptography;
using System.Text;

namespace Visal.Application.Mcp;

/// <summary>Codigo de autorizacion OAuth pendiente de canje (vive 5 minutos en memoria, un solo uso).</summary>
public sealed record McpOAuthCodigo(
    string ClientId,
    string RedirectUri,
    string CodeChallenge,
    Guid PlatformUserId,
    Guid TenantId,
    Guid? SucursalId,
    string Cliente);

/// <summary>
/// IMP-149: reglas del inicio de sesion OAuth del servidor MCP (ChatGPT y Claude web/movil).
/// Sin tablas nuevas: el registro de clientes no guarda nada (la seguridad esta en la lista cerrada de direcciones
/// de retorno), los codigos viven en memoria y el token final es un token personal normal (mcp_tokens_personales).
/// </summary>
public static class McpOAuth
{
    public const int VigenciaDias = 90;
    public const int CodigoMinutos = 5;
    public const string Scope = "visal";

    /// <summary>Hosts de retorno permitidos y el nombre del cliente que se muestra al usuario.</summary>
    private static readonly (string Host, string Cliente)[] Permitidos =
    {
        ("chatgpt.com", "ChatGPT"),
        ("chat.openai.com", "ChatGPT"),
        ("claude.ai", "Claude"),
        ("claude.com", "Claude")
    };

    /// <summary>Nombre del cliente si la direccion de retorno es https y su host esta en la lista; si no, null.</summary>
    public static string? ClientePorRedirect(string? redirectUri)
    {
        if (string.IsNullOrWhiteSpace(redirectUri) || redirectUri.Length > 500) { return null; }
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var u)) { return null; }
        if (u.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(u.UserInfo) || !u.IsDefaultPort || !string.IsNullOrEmpty(u.Fragment)) { return null; }
        var host = u.Host.ToLowerInvariant();
        foreach (var (h, cliente) in Permitidos)
        {
            if (host == h) { return cliente; }
        }
        return null;
    }

    /// <summary>Nombre del token personal que se emite para el cliente (se reemplaza en cada nueva autorizacion).</summary>
    public static string NombreToken(string cliente) => $"{cliente} (OAuth)";

    /// <summary>PKCE S256: BASE64URL(SHA256(verifier)) == challenge. El verifier debe medir 43-128 caracteres.</summary>
    public static bool VerificarPkce(string? verifier, string? challenge)
    {
        if (string.IsNullOrEmpty(verifier) || string.IsNullOrEmpty(challenge)) { return false; }
        if (verifier.Length is < 43 or > 128) { return false; }
        var calc = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(calc), Encoding.ASCII.GetBytes(challenge));
    }

    /// <summary>Valor aleatorio url-safe (codigos de autorizacion e identificadores de cliente).</summary>
    public static string Aleatorio(int bytes = 32) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    public static string Base64Url(byte[] data)
        => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
