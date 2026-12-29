using System.Net;
using System.Text;
using System.Text.Json;
using Visal.Application.Tenancy;
using Visal.Domain.Enums;
using Visal.Infrastructure.Ai;
using Xunit;

namespace Visal.Application.Tests.Ai;

/// <summary>
/// IMP-150 Ola 3B: tool-calling nativo de <see cref="AiProviderClient"/> por formato de API (OpenAI/DeepSeek, Claude,
/// Gemini) con un HttpMessageHandler FALSO (nunca sale a la red): una ronda de herramientas + respuesta final, varias
/// herramientas en un turno, corte por maxRounds (ultima llamada con herramientas deshabilitadas), suma de tokens, error
/// del ejecutor devuelto al modelo como error de herramienta, error HTTP a mitad del bucle y CompleteAsync sin cambios.
/// </summary>
public sealed class AiProviderClientToolsTests
{
    private static readonly IReadOnlyList<AiToolDef> Tools = new[]
    {
        new AiToolDef("buscar", "Busca notas", """{"type":"object","properties":{"consulta":{"type":"string"}},"required":["consulta"]}"""),
        new AiToolDef("ver", "Lee una nota", """{"type":"object","properties":{"titulo":{"type":"string"}}}"""),
    };

    private static readonly IReadOnlyList<AiChatTurn> Turnos = new[] { new AiChatTurn("user", "Hola") };

    // ------------------------------------------------------------------ respuestas falsas por proveedor

    private static string OpenAiTool(int tin, int tout, params (string Id, string Name, string Args)[] calls)
        => JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    message = new
                    {
                        role = "assistant",
                        content = (string?)null,
                        tool_calls = calls.Select(c => new { id = c.Id, type = "function", function = new { name = c.Name, arguments = c.Args } }).ToArray()
                    }
                }
            },
            usage = new { prompt_tokens = tin, completion_tokens = tout }
        });

    private static string OpenAiTexto(string texto, int tin, int tout)
        => JsonSerializer.Serialize(new
        {
            choices = new[] { new { message = new { role = "assistant", content = texto } } },
            usage = new { prompt_tokens = tin, completion_tokens = tout }
        });

    private static string ClaudeTool(int tin, int tout, params (string Id, string Name, string Args)[] calls)
    {
        var content = new List<object> { new { type = "text", text = "Voy a consultar." } };
        content.AddRange(calls.Select(c => (object)new { type = "tool_use", id = c.Id, name = c.Name, input = JsonDocument.Parse(c.Args).RootElement }));
        return JsonSerializer.Serialize(new { content, stop_reason = "tool_use", usage = new { input_tokens = tin, output_tokens = tout } });
    }

    private static string ClaudeTexto(string texto, int tin, int tout)
        => JsonSerializer.Serialize(new
        {
            content = new[] { new { type = "text", text = texto } }, stop_reason = "end_turn",
            usage = new { input_tokens = tin, output_tokens = tout }
        });

    private static string GeminiTool(int tin, int tout, params (string Id, string Name, string Args)[] calls)
        => JsonSerializer.Serialize(new
        {
            candidates = new[]
            {
                new
                {
                    content = new
                    {
                        role = "model",
                        parts = calls.Select(c => new { functionCall = new { id = c.Id, name = c.Name, args = JsonDocument.Parse(c.Args).RootElement } }).ToArray()
                    }
                }
            },
            usageMetadata = new { promptTokenCount = tin, candidatesTokenCount = tout }
        });

    private static string GeminiTexto(string texto, int tin, int tout)
        => JsonSerializer.Serialize(new
        {
            candidates = new[] { new { content = new { role = "model", parts = new[] { new { text = texto } } } } },
            usageMetadata = new { promptTokenCount = tin, candidatesTokenCount = tout }
        });

    private static string Tool(AiProvider p, int tin, int tout, params (string Id, string Name, string Args)[] calls) => p switch
    {
        AiProvider.Claude => ClaudeTool(tin, tout, calls),
        AiProvider.Gemini => GeminiTool(tin, tout, calls),
        _ => OpenAiTool(tin, tout, calls)
    };

    private static string Texto(AiProvider p, string texto, int tin, int tout) => p switch
    {
        AiProvider.Claude => ClaudeTexto(texto, tin, tout),
        AiProvider.Gemini => GeminiTexto(texto, tin, tout),
        _ => OpenAiTexto(texto, tin, tout)
    };

    public static IEnumerable<object[]> Proveedores() =>
        new[] { AiProvider.ChatGpt, AiProvider.DeepSeek, AiProvider.Claude, AiProvider.Gemini }.Select(p => new object[] { p });

    // ------------------------------------------------------------------ pruebas

    [Theory]
    [MemberData(nameof(Proveedores))]
    public async Task Una_ronda_de_herramienta_y_respuesta_final_suma_tokens(AiProvider p)
    {
        var http = new FakeHandler(Tool(p, 100, 10, ("c1", "buscar", """{"consulta":"dolor"}""")), Texto(p, "Respuesta final", 150, 20));
        var ejecutadas = new List<(string, string)>();
        var r = await new AiProviderClient(new HttpClient(http)).CompleteWithToolsAsync(p, "KEY-SECRETA", null, "modelo-x", "Sistema", Turnos, Tools,
            (n, a, _) => { ejecutadas.Add((n, a)); return Task.FromResult("""{"total":1,"notas":["Nota A"]}"""); });

        Assert.True(r.Chat.Ok, r.Chat.Error);
        Assert.Equal("Respuesta final", r.Chat.Text);
        Assert.Equal((250, 30), (r.Chat.InputTokens, r.Chat.OutputTokens));
        Assert.Equal(2, r.ProviderCalls);
        var (nombre, args) = Assert.Single(ejecutadas);
        Assert.Equal("buscar", nombre);
        Assert.Equal("dolor", JsonDocument.Parse(args).RootElement.GetProperty("consulta").GetString());
        var call = Assert.Single(r.ToolCalls);
        Assert.Equal(("buscar", true, 1), (call.Name, call.Ok, call.Round));
        Assert.Equal("""{"total":1,"notas":["Nota A"]}""".Length, call.ResultLength);
        Assert.Same(r.ToolCalls, r.Chat.ToolCalls);

        Assert.Equal(2, http.Bodies.Count);
        var primero = JsonDocument.Parse(http.Bodies[0]).RootElement;
        var segundo = JsonDocument.Parse(http.Bodies[1]).RootElement;
        switch (p)
        {
            case AiProvider.Claude:
                Assert.Equal("buscar", primero.GetProperty("tools")[0].GetProperty("name").GetString());
                Assert.True(primero.GetProperty("tools")[0].TryGetProperty("input_schema", out _));
                Assert.False(primero.TryGetProperty("tool_choice", out _));
                var msgs = segundo.GetProperty("messages");
                Assert.Equal(3, msgs.GetArrayLength());
                Assert.Equal("assistant", msgs[1].GetProperty("role").GetString());
                Assert.Equal("tool_use", msgs[1].GetProperty("content")[1].GetProperty("type").GetString());
                var tr = msgs[2].GetProperty("content")[0];
                Assert.Equal(("user", "tool_result", "c1"), (msgs[2].GetProperty("role").GetString(), tr.GetProperty("type").GetString(), tr.GetProperty("tool_use_id").GetString()));
                Assert.Contains("Nota A", tr.GetProperty("content").GetString());
                Assert.False(tr.TryGetProperty("is_error", out _));
                Assert.Equal("KEY-SECRETA", http.Headers[0]);
                break;
            case AiProvider.Gemini:
                Assert.Equal("buscar", primero.GetProperty("tools")[0].GetProperty("functionDeclarations")[0].GetProperty("name").GetString());
                Assert.False(primero.TryGetProperty("toolConfig", out _));
                var contents = segundo.GetProperty("contents");
                Assert.Equal(3, contents.GetArrayLength());
                Assert.Equal("model", contents[1].GetProperty("role").GetString());
                Assert.True(contents[1].GetProperty("parts")[0].TryGetProperty("functionCall", out _));
                var fr = contents[2].GetProperty("parts")[0].GetProperty("functionResponse");
                Assert.Equal(("buscar", "c1"), (fr.GetProperty("name").GetString(), fr.GetProperty("id").GetString()));
                Assert.Equal(1, fr.GetProperty("response").GetProperty("result").GetProperty("total").GetInt32());
                Assert.Contains("key=KEY-SECRETA", http.Urls[0]);
                break;
            default:
                Assert.Equal("function", primero.GetProperty("tools")[0].GetProperty("type").GetString());
                Assert.Equal("buscar", primero.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString());
                Assert.False(primero.TryGetProperty("tool_choice", out _));
                var m = segundo.GetProperty("messages");
                Assert.Equal(4, m.GetArrayLength()); // system, user, assistant(tool_calls), tool
                Assert.Equal("c1", m[2].GetProperty("tool_calls")[0].GetProperty("id").GetString());
                Assert.Equal(("tool", "c1"), (m[3].GetProperty("role").GetString(), m[3].GetProperty("tool_call_id").GetString()));
                Assert.Contains("Nota A", m[3].GetProperty("content").GetString());
                Assert.Equal("Bearer KEY-SECRETA", http.Headers[0]);
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Proveedores))]
    public async Task Varias_herramientas_en_un_turno_se_ejecutan_todas_y_vuelven_juntas(AiProvider p)
    {
        var http = new FakeHandler(
            Tool(p, 10, 1, ("a1", "buscar", """{"consulta":"x"}"""), ("a2", "ver", """{"titulo":"Nota A"}""")),
            Texto(p, "ok", 10, 1));
        var r = await new AiProviderClient(new HttpClient(http)).CompleteWithToolsAsync(p, "k", null, "m", "S", Turnos, Tools,
            (n, _, _) => Task.FromResult("resultado de " + n));

        Assert.True(r.Chat.Ok, r.Chat.Error);
        Assert.Equal(new[] { "buscar", "ver" }, r.ToolCalls.Select(c => c.Name));
        Assert.All(r.ToolCalls, c => Assert.Equal(1, c.Round));
        var segundo = http.Bodies[1];
        Assert.Contains("resultado de buscar", segundo);
        Assert.Contains("resultado de ver", segundo);
        var root = JsonDocument.Parse(segundo).RootElement;
        switch (p)
        {
            case AiProvider.Claude:
                Assert.Equal(2, root.GetProperty("messages")[2].GetProperty("content").GetArrayLength());
                break;
            case AiProvider.Gemini:
                Assert.Equal(2, root.GetProperty("contents")[2].GetProperty("parts").GetArrayLength());
                break;
            default:
                var m = root.GetProperty("messages");
                Assert.Equal(new[] { "a1", "a2" }, new[] { m[3].GetProperty("tool_call_id").GetString(), m[4].GetProperty("tool_call_id").GetString() });
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Proveedores))]
    public async Task Agotadas_las_rondas_la_ultima_llamada_deshabilita_herramientas_y_obliga_la_respuesta(AiProvider p)
    {
        var http = new FakeHandler(
            Tool(p, 10, 1, ("r1", "buscar", """{"consulta":"a"}""")),
            Tool(p, 20, 2, ("r2", "buscar", """{"consulta":"b"}""")),
            Texto(p, "Final forzado", 30, 3));
        var r = await new AiProviderClient(new HttpClient(http)).CompleteWithToolsAsync(p, "k", null, "m", "S", Turnos, Tools,
            (_, _, _) => Task.FromResult("{}"), maxRounds: 2);

        Assert.True(r.Chat.Ok, r.Chat.Error);
        Assert.Equal("Final forzado", r.Chat.Text);
        Assert.Equal((60, 6), (r.Chat.InputTokens, r.Chat.OutputTokens));
        Assert.Equal(3, r.ProviderCalls);
        Assert.Equal(new[] { 1, 2 }, r.ToolCalls.Select(c => c.Round));
        var ultimo = JsonDocument.Parse(http.Bodies[2]).RootElement;
        var segundo = JsonDocument.Parse(http.Bodies[1]).RootElement;
        // Solo la ultima llamada avisa que hay que cerrar, y va al final de la conversacion.
        Assert.DoesNotContain("Ya no hay mas consultas", http.Bodies[1]);
        var turnos = ultimo.GetProperty(p == AiProvider.Gemini ? "contents" : "messages").EnumerateArray().ToList();
        Assert.Contains("Ya no hay mas consultas", turnos[^1].GetRawText());
        Assert.Equal("user", turnos[^1].GetProperty("role").GetString());
        if (p == AiProvider.Claude) { Assert.Equal("tool_result", turnos[^1].GetProperty("content")[0].GetProperty("type").GetString()); }
        switch (p)
        {
            case AiProvider.Claude:
                Assert.False(segundo.TryGetProperty("tool_choice", out _));
                Assert.Equal("none", ultimo.GetProperty("tool_choice").GetProperty("type").GetString());
                break;
            case AiProvider.Gemini:
                Assert.False(segundo.TryGetProperty("toolConfig", out _));
                Assert.Equal("NONE", ultimo.GetProperty("toolConfig").GetProperty("functionCallingConfig").GetProperty("mode").GetString());
                break;
            default:
                Assert.False(segundo.TryGetProperty("tool_choice", out _));
                Assert.Equal("none", ultimo.GetProperty("tool_choice").GetString());
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Proveedores))]
    public async Task Si_el_modelo_insiste_sin_texto_tras_el_corte_falla_con_los_tokens_sumados(AiProvider p)
    {
        var http = new FakeHandler(
            Tool(p, 10, 1, ("r1", "buscar", """{"consulta":"a"}""")),
            Tool(p, 10, 1, ("r2", "buscar", """{"consulta":"b"}""")));
        var r = await new AiProviderClient(new HttpClient(http)).CompleteWithToolsAsync(p, "k", null, "m", "S", Turnos, Tools,
            (_, _, _) => Task.FromResult("{}"), maxRounds: 1);

        // Claude trae un bloque de texto junto al tool_use: ese texto vale como respuesta.
        if (p == AiProvider.Claude)
        {
            Assert.True(r.Chat.Ok);
            Assert.Equal("Voy a consultar.", r.Chat.Text);
        }
        else
        {
            Assert.False(r.Chat.Ok);
            Assert.Contains("no entrego una respuesta final", r.Chat.Error);
        }
        Assert.Equal((20, 2), (r.Chat.InputTokens, r.Chat.OutputTokens));
        Assert.Single(r.ToolCalls);
    }

    [Theory]
    [MemberData(nameof(Proveedores))]
    public async Task Error_del_ejecutor_vuelve_al_modelo_como_error_de_herramienta(AiProvider p)
    {
        var http = new FakeHandler(
            Tool(p, 5, 1, ("e1", "ver", """{"titulo":"No existe"}"""), ("e2", "buscar", """{"consulta":"x"}""")),
            Texto(p, "Sin esa nota", 5, 1));
        static Task<string> Falla(string n, string a, CancellationToken ct)
        {
            if (n == "ver") { throw new AiToolException("No hay una nota 'No existe'."); }
            throw new InvalidOperationException("detalle interno con /ruta/secreta");
        }
        var r = await new AiProviderClient(new HttpClient(http)).CompleteWithToolsAsync(p, "k", null, "m", "S", Turnos, Tools, Falla);

        Assert.True(r.Chat.Ok, r.Chat.Error);
        Assert.Equal(2, r.ToolCalls.Count);
        Assert.All(r.ToolCalls, c => Assert.False(c.Ok));
        Assert.Equal("No hay una nota 'No existe'.", r.ToolCalls[0].Error);
        Assert.Contains("fallo (InvalidOperationException)", r.ToolCalls[1].Error);
        var segundo = http.Bodies[1];
        Assert.DoesNotContain("/ruta/secreta", segundo);
        const string esperado = "No hay una nota 'No existe'.";
        var root = JsonDocument.Parse(segundo).RootElement;
        switch (p)
        {
            case AiProvider.Claude:
                var bloque = root.GetProperty("messages")[2].GetProperty("content")[0];
                Assert.True(bloque.GetProperty("is_error").GetBoolean());
                Assert.Equal(esperado, bloque.GetProperty("content").GetString());
                break;
            case AiProvider.Gemini:
                Assert.Equal(esperado, root.GetProperty("contents")[2].GetProperty("parts")[0].GetProperty("functionResponse")
                    .GetProperty("response").GetProperty("error").GetString());
                break;
            default:
                var contenido = root.GetProperty("messages")[3].GetProperty("content").GetString()!;
                Assert.Equal(esperado, JsonDocument.Parse(contenido).RootElement.GetProperty("error").GetString());
                break;
        }
    }

    [Theory]
    [MemberData(nameof(Proveedores))]
    public async Task Error_http_a_mitad_del_bucle_conserva_los_tokens_consumidos(AiProvider p)
    {
        var http = new FakeHandler(Tool(p, 40, 4, ("h1", "buscar", """{"consulta":"x"}""")));
        http.Enqueue(HttpStatusCode.TooManyRequests, "{\"error\":\"rate limit\"}");
        var r = await new AiProviderClient(new HttpClient(http)).CompleteWithToolsAsync(p, "k", null, "m", "S", Turnos, Tools,
            (_, _, _) => Task.FromResult("{}"));

        Assert.False(r.Chat.Ok);
        Assert.Contains("HTTP 429", r.Chat.Error);
        Assert.Equal((40, 4), (r.Chat.InputTokens, r.Chat.OutputTokens));
        Assert.Single(r.ToolCalls);
    }

    [Theory]
    [MemberData(nameof(Proveedores))]
    public async Task CompleteAsync_no_envia_herramientas_y_responde_como_siempre(AiProvider p)
    {
        var http = new FakeHandler(Texto(p, "Hola!", 7, 3));
        var r = await new AiProviderClient(new HttpClient(http)).CompleteAsync(p, "k", null, "m", "S", Turnos);

        Assert.True(r.Ok, r.Error);
        Assert.Equal(("Hola!", 7, 3), (r.Text, r.InputTokens, r.OutputTokens));
        Assert.Null(r.ToolCalls);
        Assert.DoesNotContain("\"tools\"", http.Bodies[0]);
        Assert.DoesNotContain("tool_choice", http.Bodies[0]);
    }

    [Fact]
    public async Task Cliente_sin_tool_calling_usa_CompleteAsync_por_defecto()
    {
        IAiProviderClient sinTools = new SoloTexto();
        var r = await sinTools.CompleteWithToolsAsync(AiProvider.Claude, "k", null, "m", "S", Turnos, Tools,
            (_, _, _) => throw new InvalidOperationException("no debe llamarse"));
        Assert.True(r.Chat.Ok);
        Assert.Equal("texto", r.Chat.Text);
        Assert.Empty(r.ToolCalls);
        Assert.Equal(1, r.ProviderCalls);
    }

    // ------------------------------------------------------------------ fakes

    private sealed class SoloTexto : IAiProviderClient
    {
        public Task<AiChatResult> CompleteAsync(AiProvider provider, string apiKey, string? baseUrl, string model, string systemPrompt,
            IReadOnlyList<AiChatTurn> turns, CancellationToken cancellationToken = default)
            => Task.FromResult(new AiChatResult(true, "texto", null, 1, 1));

        public Task<AiModelsResult> ListModelsAsync(AiProvider provider, string apiKey, string? baseUrl, CancellationToken cancellationToken = default)
            => Task.FromResult(new AiModelsResult(true, Array.Empty<string>(), null));
    }

    /// <summary>Responde en orden las respuestas encoladas y guarda cuerpo, URL y credencial de cada pedido.</summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Queue<(HttpStatusCode Status, string Body)> _respuestas = new();
        public List<string> Bodies { get; } = new();
        public List<string> Urls { get; } = new();
        public List<string?> Headers { get; } = new();

        public FakeHandler(params string[] respuestas)
        {
            foreach (var r in respuestas) { _respuestas.Enqueue((HttpStatusCode.OK, r)); }
        }

        public void Enqueue(HttpStatusCode status, string body) => _respuestas.Enqueue((status, body));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            Urls.Add(request.RequestUri!.ToString());
            Headers.Add(request.Headers.Authorization?.ToString()
                ?? (request.Headers.TryGetValues("x-api-key", out var v) ? v.FirstOrDefault() : null));
            if (_respuestas.Count == 0) { throw new InvalidOperationException("No hay mas respuestas encoladas."); }
            var (status, body) = _respuestas.Dequeue();
            return new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }
}
