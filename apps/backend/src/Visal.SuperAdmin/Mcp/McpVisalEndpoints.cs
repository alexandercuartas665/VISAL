using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Application.Mcp;

namespace Visal.SuperAdmin.Mcp;

/// <summary>
/// IMP-146: servidor MCP de VISAL (modelado sobre el de ECOREX, ADR-0159).
/// - Transporte "Streamable HTTP" (MCP 2025-06-18; negocia 2025-03-26 y 2024-11-05): POST con UN mensaje JSON-RPC,
///   respuesta application/json directa, sin SSE ni sesiones. GET/DELETE -> 405. Notificaciones -> 202.
/// - AUTH: Authorization: Bearer &lt;token personal&gt; (pantalla "Conectar IA"). Sin token / revocado / vencido /
///   usuario inactivo / sin permiso conectar-ia -> 401 con WWW-Authenticate.
/// - AISLAMIENTO: la resolucion por hash es la unica lectura cross-tenant; despues TenantAmbient + scope DI propio,
///   y el filtro global de EF aisla todo lo demas.
/// - AUDITORIA: cada herramienta de escritura exitosa queda en super_admin_audit_logs con el usuario como actor.
/// - LIMITE: 240 llamadas por minuto por token.
/// </summary>
public static class McpVisalEndpoints
{
    public const string Route = "/api/mcp";
    private const string Realm = "visal-mcp";
    private const string LatestProtocol = "2025-06-18";
    private static readonly string[] SupportedProtocols = { "2025-06-18", "2025-03-26", "2024-11-05" };
    private const int MaxBodyBytes = 4 * 1024 * 1024;
    private const int MaxLlamadasPorMinuto = 240;

    private const string Instructions =
        "Servidor MCP de VISAL (IPS). Actuas como el usuario dueno del token: solo ves las herramientas de los modulos que " +
        "su rol permite y cada cambio queda auditado a su nombre. Formularios: puedes crear y editar todo (propiedades, campos, " +
        "prellenado, secciones, versiones) pero NUNCA borrar; cada guardado sube la version y guarda la anterior. Empieza con " +
        "describir_componentes y ver_campos. Snapshots de facturacion: solo los Vigentes se editan (celdas, columnas, agregar " +
        "filas desde HC o asignaciones, quitar filas); Archivado y Facturado son solo lectura; nunca cambias la HC, la asignacion " +
        "ni la tarifa del contrato. Cerebros (bases de conocimiento): busca y lee notas (buscar_notas, ver_nota); solo se " +
        "crean o editan notas en cerebros que no sean de solo lectura. Para la guia de uso llama guia_visal. " +
        "Toda escritura pide un motivo. Ante una accion masiva o destructiva, confirma con el usuario.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static WebApplication MapMcpVisalEndpoints(this WebApplication app)
    {
        app.MapPost(Route, HandleAsync).AllowAnonymous().DisableAntiforgery();
        app.MapGet(Route, () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed)).AllowAnonymous();
        app.MapDelete(Route, () => Results.StatusCode(StatusCodes.Status405MethodNotAllowed)).AllowAnonymous();
        return app;
    }

    private static async Task<IResult> HandleAsync(HttpContext http, IServiceScopeFactory scopes, CancellationToken ct)
    {
        // 1) Auth por token personal (antes de leer el cuerpo).
        var bearer = ExtraerBearer(http.Request);
        if (bearer is null) { return NoAutorizado(http, "falta Authorization: Bearer <token>"); }

        var cache = http.RequestServices.GetRequiredService<IMemoryCache>();
        var rlKey = $"visal-mcp-rl:{McpTokenService.Hash(bearer)[..16]}:{DateTimeOffset.UtcNow:yyyyMMddHHmm}";
        var count = cache.TryGetValue(rlKey, out var existing) && existing is int c ? c : 0;
        if (count >= MaxLlamadasPorMinuto)
        {
            return Results.Json(new { error = "Demasiadas llamadas; espera un minuto." }, Json, statusCode: StatusCodes.Status429TooManyRequests);
        }
        using (var entry = cache.CreateEntry(rlKey))
        {
            entry.Value = count + 1;
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
        }

        McpActor? actor;
        await using (var authScope = scopes.CreateAsyncScope())
        {
            actor = await authScope.ServiceProvider.GetRequiredService<IMcpTokenService>().ResolverAsync(bearer, ct);
        }
        if (actor is null) { return NoAutorizado(http, "token invalido, revocado o vencido, usuario inactivo o sin permiso 'Conectar IA'"); }

        // 2) Cuerpo JSON-RPC (un solo mensaje).
        if (http.Request.ContentLength is > MaxBodyBytes) { return Rpc(Error(null, -32600, "Mensaje demasiado grande.")); }
        string body;
        using (var reader = new StreamReader(http.Request.Body, Encoding.UTF8)) { body = await reader.ReadToEndAsync(ct); }
        if (body.Length > MaxBodyBytes) { return Rpc(Error(null, -32600, "Mensaje demasiado grande.")); }

        JsonNode? root;
        try { root = JsonNode.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body); }
        catch (JsonException) { return Rpc(Error(null, -32700, "JSON invalido (parse error).")); }
        if (root is not JsonObject msg) { return Rpc(Error(null, -32600, "Se espera UN mensaje JSON-RPC (objeto); no se admiten lotes.")); }

        var method = msg["method"]?.GetValue<string>();
        var id = msg["id"];
        if (id is null || method is null || method.StartsWith("notifications/", StringComparison.Ordinal))
        {
            return Results.StatusCode(StatusCodes.Status202Accepted);
        }

        // 3) Ejecucion en el tenant y como el usuario del token.
        using var ambient = TenantAmbient.Scope(actor.TenantId, actor.PlatformUserId, actor.SucursalId);
        await using var reqScope = scopes.CreateAsyncScope();
        var sp = reqScope.ServiceProvider;
        var toolset = sp.GetRequiredService<IVisalMcpToolset>();

        switch (method)
        {
            case "initialize":
                {
                    var requested = msg["params"]?["protocolVersion"]?.GetValue<string>();
                    var version = requested is not null && SupportedProtocols.Contains(requested) ? requested : LatestProtocol;
                    return Rpc(Ok(id, new JsonObject
                    {
                        ["protocolVersion"] = version,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "visal", ["title"] = "VISAL (formularios y snapshots)", ["version"] = AppVersion.Current },
                        ["instructions"] = Instructions
                    }));
                }

            case "ping":
                return Rpc(Ok(id, new JsonObject()));

            case "tools/list":
                {
                    var tools = new JsonArray();
                    foreach (var s in toolset.GetSpecs(actor))
                    {
                        tools.Add(new JsonObject
                        {
                            ["name"] = s.Name,
                            ["description"] = s.Description,
                            ["inputSchema"] = JsonNode.Parse(s.InputSchemaJson),
                            ["annotations"] = new JsonObject
                            {
                                ["readOnlyHint"] = s.ReadOnly,
                                ["destructiveHint"] = s.Destructive,
                                ["openWorldHint"] = false
                            }
                        });
                    }
                    return Rpc(Ok(id, new JsonObject { ["tools"] = tools }));
                }

            case "tools/call":
                {
                    var name = msg["params"]?["name"]?.GetValue<string>();
                    if (string.IsNullOrWhiteSpace(name)) { return Rpc(Error(id, -32602, "params.name es obligatorio.")); }
                    var spec = toolset.GetSpecs(actor).FirstOrDefault(s => s.Name == name);
                    if (spec is null) { return Rpc(Error(id, -32602, $"Herramienta desconocida o sin permiso: {name}")); }
                    var argsJson = msg["params"]?["arguments"] is JsonObject args ? args.ToJsonString() : "{}";

                    var tr = await toolset.ExecuteAsync(name, argsJson, actor, ct);

                    if (!tr.IsError && !spec.ReadOnly)
                    {
                        var audit = sp.GetRequiredService<IAuditWriter>();
                        var dbFactory = sp.GetRequiredService<IApplicationDbContextFactory>();
                        using var db = dbFactory.Create();
                        audit.Write(db, actor.PlatformUserId, $"mcp.visal.{name}", "McpTool", null,
                            previousValue: tr.AuditBefore,
                            newValue: new { tool = name, token = actor.TokenId, args = Recortar(argsJson, 2000), despues = tr.AuditAfter },
                            tenantId: actor.TenantId, reason: "mcp-ia");
                        await db.SaveChangesAsync(ct);
                    }

                    var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = tr.Json });
                    return Rpc(Ok(id, new JsonObject { ["content"] = content, ["isError"] = tr.IsError }));
                }

            default:
                return Rpc(Error(id, -32601, $"Metodo no soportado: {method}"));
        }
    }

    private static IResult NoAutorizado(HttpContext http, string mensaje)
    {
        // IMP-149: resource_metadata lleva a los clientes OAuth (ChatGPT, Claude web) al descubrimiento.
        var meta = McpOAuthEndpoints.BaseUrl(http.Request) + "/.well-known/oauth-protected-resource";
        http.Response.Headers.WWWAuthenticate = $"Bearer realm=\"{Realm}\", resource_metadata=\"{meta}\"";
        return Results.Json(new { error = mensaje }, Json, statusCode: StatusCodes.Status401Unauthorized);
    }

    private static string? ExtraerBearer(HttpRequest req)
    {
        var header = req.Headers.Authorization.ToString();
        const string p = "Bearer ";
        if (string.IsNullOrWhiteSpace(header) || !header.StartsWith(p, StringComparison.OrdinalIgnoreCase)) { return null; }
        var t = header[p.Length..].Trim();
        return t.Length == 0 ? null : t;
    }

    private static JsonObject Ok(JsonNode id, JsonNode result)
        => new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message)
        => new() { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone(), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };

    private static IResult Rpc(JsonObject payload)
        => Results.Content(payload.ToJsonString(Json), "application/json; charset=utf-8");

    private static string Recortar(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
