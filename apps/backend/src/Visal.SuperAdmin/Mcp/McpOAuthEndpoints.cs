using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Application.Mcp;
using Visal.SuperAdmin.Components.Shared;

namespace Visal.SuperAdmin.Mcp;

/// <summary>
/// IMP-149: OAuth 2.1 (codigo + PKCE S256) para conectar el servidor MCP desde ChatGPT y Claude web/movil.
/// - Metadatos: /.well-known/oauth-protected-resource y /.well-known/oauth-authorization-server.
/// - Registro dinamico (/oauth/registrar): no guarda nada; solo acepta direcciones de retorno de la lista cerrada.
/// - Autorizacion: pagina /oauth/autorizar (consentimiento) + POST aqui que emite el codigo (5 min, un uso, en memoria).
/// - Token (/oauth/token): canjea el codigo por un token personal de 90 dias ("ChatGPT (OAuth)" / "Claude (OAuth)"),
///   que se ve y se revoca en Conectar IA. Cada nueva autorizacion reemplaza el token anterior del mismo cliente.
/// - Si el usuario llega sin sesion, se guarda la peticion en una cookie corta y se retoma despues del login.
/// </summary>
public static class McpOAuthEndpoints
{
    public const string RutaAutorizar = "/oauth/autorizar";
    public const string CookiePendiente = "visal_oauth_pendiente";
    private const string CachePrefijo = "visal-oauth-code:";
    private const int MaxPorMinutoIp = 30;

    public static string BaseUrl(HttpRequest req) => $"{req.Scheme}://{req.Host}{req.PathBase}";

    public static WebApplication MapMcpOAuthEndpoints(this WebApplication app)
    {
        app.MapGet("/.well-known/oauth-protected-resource", RecursoProtegido).AllowAnonymous();
        app.MapGet("/.well-known/oauth-protected-resource/api/mcp", RecursoProtegido).AllowAnonymous();
        app.MapGet("/.well-known/oauth-authorization-server", ServidorAutorizacion).AllowAnonymous();
        app.MapGet("/.well-known/oauth-authorization-server/api/mcp", ServidorAutorizacion).AllowAnonymous();
        app.MapGet("/.well-known/openid-configuration", ServidorAutorizacion).AllowAnonymous();
        app.MapPost("/oauth/registrar", RegistrarAsync).AllowAnonymous().DisableAntiforgery();
        app.MapPost("/oauth/token", TokenAsync).AllowAnonymous().DisableAntiforgery();
        app.MapPost(RutaAutorizar, AutorizarAsync).RequireAuthorization();
        return app;
    }

    /// <summary>
    /// Sin sesion en /oauth/autorizar: guarda la peticion y manda al login. Con sesion de agencia y una peticion guardada:
    /// la retoma en la primera pagina normal despues del login (el login tiene varios pasos: empresa, sede).
    /// </summary>
    public static IApplicationBuilder UseMcpOAuthRetomar(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var req = ctx.Request;
        if (HttpMethods.IsGet(req.Method))
        {
            var autenticado = ctx.User.Identity?.IsAuthenticated == true;
            if (!autenticado && req.Path.Equals(RutaAutorizar, StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.Cookies.Append(CookiePendiente, RutaAutorizar + req.QueryString.Value, new CookieOptions
                {
                    HttpOnly = true, Secure = req.IsHttps, SameSite = SameSiteMode.Lax, IsEssential = true,
                    MaxAge = TimeSpan.FromMinutes(15), Path = "/"
                });
                ctx.Response.Redirect("/login");
                return;
            }

            if (autenticado && req.Cookies.TryGetValue(CookiePendiente, out var pendiente) && ctx.User.FindFirst("tenant_id") is not null)
            {
                var p = req.Path.Value ?? "/";
                var esPagina = !p.StartsWith("/oauth", StringComparison.OrdinalIgnoreCase)
                    && !p.StartsWith("/_", StringComparison.Ordinal)
                    && !p.StartsWith("/auth", StringComparison.OrdinalIgnoreCase)
                    && !p.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
                    && !p.StartsWith("/seleccionar", StringComparison.OrdinalIgnoreCase)
                    && !p.StartsWith("/login", StringComparison.OrdinalIgnoreCase)
                    && !Path.HasExtension(p);
                if (esPagina)
                {
                    ctx.Response.Cookies.Delete(CookiePendiente, new CookieOptions { Path = "/" });
                    if (pendiente.StartsWith(RutaAutorizar + "?", StringComparison.Ordinal) && !pendiente.Contains("//", StringComparison.Ordinal))
                    {
                        ctx.Response.Redirect(pendiente);
                        return;
                    }
                }
            }
        }
        await next();
    });

    private static IResult RecursoProtegido(HttpRequest req)
    {
        var b = BaseUrl(req);
        return Results.Json(new
        {
            resource = b + McpVisalEndpoints.Route,
            authorization_servers = new[] { b },
            bearer_methods_supported = new[] { "header" },
            scopes_supported = new[] { McpOAuth.Scope },
            resource_name = "VISAL"
        });
    }

    private static IResult ServidorAutorizacion(HttpRequest req)
    {
        var b = BaseUrl(req);
        return Results.Json(new
        {
            issuer = b,
            authorization_endpoint = b + RutaAutorizar,
            token_endpoint = b + "/oauth/token",
            registration_endpoint = b + "/oauth/registrar",
            response_types_supported = new[] { "code" },
            grant_types_supported = new[] { "authorization_code" },
            code_challenge_methods_supported = new[] { "S256" },
            token_endpoint_auth_methods_supported = new[] { "none" },
            scopes_supported = new[] { McpOAuth.Scope }
        });
    }

    // OJO: el CancellationToken evita que el metodo se tome como RequestDelegate (descartaria el IResult).
    private static async Task<IResult> RegistrarAsync(HttpContext http, CancellationToken ct)
    {
        if (Limitado(http)) { return Error("slow_down", "Demasiadas solicitudes.", 429); }
        JsonElement body;
        try { body = await JsonSerializer.DeserializeAsync<JsonElement>(http.Request.Body, cancellationToken: ct); }
        catch (JsonException) { return Error("invalid_client_metadata", "JSON invalido."); }

        var uris = new List<string>();
        if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("redirect_uris", out var ru) && ru.ValueKind == JsonValueKind.Array)
        {
            foreach (var x in ru.EnumerateArray())
            {
                if (x.ValueKind == JsonValueKind.String) { uris.Add(x.GetString()!); }
            }
        }
        if (uris.Count is 0 or > 10 || uris.Any(u => McpOAuth.ClientePorRedirect(u) is null))
        {
            return Error("invalid_redirect_uri", "Solo se aceptan direcciones de retorno de ChatGPT o Claude.");
        }
        var nombre = body.TryGetProperty("client_name", out var cn) && cn.ValueKind == JsonValueKind.String ? cn.GetString() : null;
        return Results.Json(new
        {
            client_id = "vmcpc_" + McpOAuth.Aleatorio(18),
            client_id_issued_at = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            client_name = string.IsNullOrWhiteSpace(nombre) ? McpOAuth.ClientePorRedirect(uris[0]) : nombre[..Math.Min(nombre.Length, 80)],
            redirect_uris = uris,
            grant_types = new[] { "authorization_code" },
            response_types = new[] { "code" },
            token_endpoint_auth_method = "none"
        }, statusCode: StatusCodes.Status201Created);
    }

    /// <summary>POST del consentimiento (formulario de la pagina /oauth/autorizar, con antiforgery).</summary>
    private static IResult AutorizarAsync(
        HttpContext http,
        [FromForm] string? decision,
        [FromForm(Name = "client_id")] string? clientId,
        [FromForm(Name = "redirect_uri")] string? redirectUri,
        [FromForm(Name = "code_challenge")] string? codeChallenge,
        [FromForm(Name = "state")] string? state)
    {
        var cliente = McpOAuth.ClientePorRedirect(redirectUri);
        if (cliente is null || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(codeChallenge) || codeChallenge.Length > 200)
        {
            return Results.Redirect(RutaAutorizar + "?error=1");
        }
        var destino = new Uri(redirectUri!);
        string Con(string q) => destino.GetLeftPart(UriPartial.Path) + (string.IsNullOrEmpty(destino.Query) ? "?" : destino.Query + "&") + q;
        var stateQ = string.IsNullOrEmpty(state) ? "" : "&state=" + Uri.EscapeDataString(state);

        var user = http.User;
        var tenantOk = Guid.TryParse(user.FindFirst("tenant_id")?.Value, out var tenantId);
        var userOk = Guid.TryParse(user.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var platformUserId);
        var puede = PermisoMenu.Puede(user, McpTokenService.PermisoConectarIa);
        if (decision != "autorizar" || !tenantOk || !userOk || !puede)
        {
            return Results.Redirect(Con("error=access_denied" + stateQ));
        }

        Guid? sucursal = Guid.TryParse(user.FindFirst("sucursal_id")?.Value, out var s) ? s : null;
        var code = GuardarCodigo(http.RequestServices.GetRequiredService<IMemoryCache>(),
            new McpOAuthCodigo(clientId!, redirectUri!, codeChallenge!, platformUserId, tenantId, sucursal, cliente));
        var iss = "&iss=" + Uri.EscapeDataString(BaseUrl(http.Request));
        return Results.Redirect(Con("code=" + Uri.EscapeDataString(code) + stateQ + iss));
    }

    private static async Task<IResult> TokenAsync(HttpContext http, IServiceScopeFactory scopes, CancellationToken ct)
    {
        if (Limitado(http)) { return Error("slow_down", "Demasiadas solicitudes.", 429); }
        if (!http.Request.HasFormContentType) { return Error("invalid_request", "Se espera application/x-www-form-urlencoded."); }
        var f = await http.Request.ReadFormAsync(ct);
        if (f["grant_type"] != "authorization_code") { return Error("unsupported_grant_type", "Solo authorization_code."); }

        var (c, falla) = CanjearCodigo(http.RequestServices.GetRequiredService<IMemoryCache>(),
            f["code"].ToString(), f["redirect_uri"].ToString(), f["client_id"].ToString(), f["code_verifier"].ToString());
        if (c is null) { return Error("invalid_grant", falla!); }

        McpTokenEmitido emitido;
        try
        {
            using var ambient = TenantAmbient.Scope(c.TenantId, c.PlatformUserId, c.SucursalId);
            await using var scope = scopes.CreateAsyncScope();
            var svc = scope.ServiceProvider.GetRequiredService<IMcpTokenService>();
            emitido = await svc.EmitirOAuthAsync(c.PlatformUserId, McpOAuth.NombreToken(c.Cliente), ct);
        }
        catch (InvalidOperationException ex) { return Error("invalid_grant", ex.Message); }

        http.Response.Headers.CacheControl = "no-store";
        return Results.Json(new
        {
            access_token = emitido.Token,
            token_type = "Bearer",
            expires_in = McpOAuth.VigenciaDias * 86400,
            scope = McpOAuth.Scope
        });
    }

    /// <summary>Guarda un codigo de autorizacion nuevo (5 minutos, un uso) y lo devuelve.</summary>
    public static string GuardarCodigo(IMemoryCache cache, McpOAuthCodigo datos)
    {
        var code = McpOAuth.Aleatorio(32);
        cache.Set(CachePrefijo + code, datos, TimeSpan.FromMinutes(McpOAuth.CodigoMinutos));
        return code;
    }

    /// <summary>
    /// Canje del codigo: lo consume SIEMPRE (un solo uso, aun si falla) y valida direccion de retorno, cliente y PKCE.
    /// Devuelve los datos del codigo o el motivo del rechazo.
    /// </summary>
    public static (McpOAuthCodigo? Datos, string? Falla) CanjearCodigo(
        IMemoryCache cache, string? code, string? redirectUri, string? clientId, string? codeVerifier)
    {
        if (string.IsNullOrEmpty(code) || !cache.TryGetValue(CachePrefijo + code, out McpOAuthCodigo? c) || c is null)
        {
            return (null, "Codigo invalido o vencido.");
        }
        cache.Remove(CachePrefijo + code);
        if (redirectUri != c.RedirectUri
            || (!string.IsNullOrEmpty(clientId) && clientId != c.ClientId)
            || !McpOAuth.VerificarPkce(codeVerifier, c.CodeChallenge))
        {
            return (null, "El codigo no corresponde a esta solicitud.");
        }
        return (c, null);
    }

    private static bool Limitado(HttpContext http)
    {
        var cache = http.RequestServices.GetRequiredService<IMemoryCache>();
        var ip = http.Connection.RemoteIpAddress?.ToString() ?? "?";
        var key = $"visal-oauth-rl:{ip}:{DateTimeOffset.UtcNow:yyyyMMddHHmm}";
        var n = cache.TryGetValue(key, out var v) && v is int i ? i : 0;
        cache.Set(key, n + 1, TimeSpan.FromMinutes(2));
        return n >= MaxPorMinutoIp;
    }

    private static IResult Error(string error, string descripcion, int status = 400)
        => Results.Json(new { error, error_description = descripcion }, statusCode: status);
}
