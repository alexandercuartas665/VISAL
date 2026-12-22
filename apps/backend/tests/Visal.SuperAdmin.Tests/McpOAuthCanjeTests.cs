using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Mcp;
using Visal.SuperAdmin.Mcp;
using Xunit;

namespace Visal.SuperAdmin.Tests;

/// <summary>IMP-149: canje del codigo OAuth (un solo uso, direccion de retorno, cliente y PKCE).</summary>
public sealed class McpOAuthCanjeTests
{
    private const string Retorno = "https://chatgpt.com/connector_platform_oauth_redirect";
    private const string Verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";

    private static string Challenge(string verifier) => McpOAuth.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    private static (MemoryCache Cache, string Code, McpOAuthCodigo Datos) Emitir()
    {
        var cache = new MemoryCache(new MemoryCacheOptions());
        var datos = new McpOAuthCodigo("vmcpc_x", Retorno, Challenge(Verifier), Guid.NewGuid(), Guid.NewGuid(), null, "ChatGPT");
        return (cache, McpOAuthEndpoints.GuardarCodigo(cache, datos), datos);
    }

    [Fact]
    public void Canje_valido_devuelve_los_datos_y_el_codigo_no_sirve_dos_veces()
    {
        var (cache, code, datos) = Emitir();

        var (ok, falla) = McpOAuthEndpoints.CanjearCodigo(cache, code, Retorno, "vmcpc_x", Verifier);
        Assert.Null(falla);
        Assert.Equal(datos, ok);

        var (otra, falla2) = McpOAuthEndpoints.CanjearCodigo(cache, code, Retorno, "vmcpc_x", Verifier);
        Assert.Null(otra);
        Assert.NotNull(falla2);
    }

    [Theory]
    [InlineData(Retorno, "vmcpc_x", "otro-verifier-de-al-menos-cuarenta-y-tres-caracteres-xx")]
    [InlineData("https://chatgpt.com/otra", "vmcpc_x", Verifier)]
    [InlineData(Retorno, "vmcpc_otro", Verifier)]
    public void Canje_con_verifier_retorno_o_cliente_distinto_se_rechaza_y_consume_el_codigo(string retorno, string cliente, string verifier)
    {
        var (cache, code, _) = Emitir();

        var (ko, falla) = McpOAuthEndpoints.CanjearCodigo(cache, code, retorno, cliente, verifier);
        Assert.Null(ko);
        Assert.NotNull(falla);

        // Tras un intento fallido el codigo ya no sirve ni con los datos correctos.
        Assert.Null(McpOAuthEndpoints.CanjearCodigo(cache, code, Retorno, "vmcpc_x", Verifier).Datos);
    }

    [Fact]
    public void Codigo_inventado_se_rechaza()
    {
        var (cache, _, _) = Emitir();
        Assert.Null(McpOAuthEndpoints.CanjearCodigo(cache, "inventado", Retorno, "vmcpc_x", Verifier).Datos);
        Assert.Null(McpOAuthEndpoints.CanjearCodigo(cache, null, Retorno, "vmcpc_x", Verifier).Datos);
    }
}
