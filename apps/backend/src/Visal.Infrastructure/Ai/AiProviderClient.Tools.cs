using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Application.Tenancy;
using Visal.Domain.Enums;

namespace Visal.Infrastructure.Ai;

/// <summary>
/// IMP-150 (Ola 3B): TOOL-CALLING nativo por proveedor. Un bucle comun (<see cref="ToolLoopAsync"/>) y un "dialecto"
/// por formato de API:
/// - OpenAI/ChatGPT y DeepSeek (chat/completions): tools:[{type:function,function:{name,description,parameters}}];
///   la respuesta trae message.tool_calls; los resultados vuelven como mensajes role:tool con tool_call_id.
/// - Claude (messages): tools:[{name,description,input_schema}]; la respuesta trae bloques tool_use; los resultados
///   vuelven en un mensaje user con bloques tool_result (is_error si fallo).
/// - Gemini (generateContent): tools:[{functionDeclarations:[...]}]; la respuesta trae parts functionCall; los
///   resultados vuelven en un content user con parts functionResponse.
/// Agotadas las rondas, la ultima llamada se hace con las herramientas DESHABILITADAS (tool_choice none / toolConfig
/// NONE) para obligar la respuesta final. Los tokens se suman en todas las llamadas. Nunca se loggea la API key ni los
/// resultados de las herramientas (esta clase no tiene logger); la traza solo guarda el tamano del resultado.
/// </summary>
public sealed partial class AiProviderClient
{
    public async Task<AiToolChatResult> CompleteWithToolsAsync(AiProvider provider, string apiKey, string? baseUrl, string model,
        string systemPrompt, IReadOnlyList<AiChatTurn> turns, IReadOnlyList<AiToolDef> tools,
        Func<string, string, CancellationToken, Task<string>> executor, int maxRounds = AiToolCalling.DefaultMaxRounds,
        CancellationToken cancellationToken = default)
    {
        var estado = new ToolLoopState();
        try
        {
            ToolDialect dialecto = provider switch
            {
                AiProvider.Gemini => new GeminiDialect(apiKey, baseUrl, model, systemPrompt, turns, tools),
                AiProvider.Claude => new ClaudeDialect(apiKey, baseUrl, model, systemPrompt, turns, tools),
                _ => new OpenAiDialect(provider, apiKey, baseUrl, model, systemPrompt, turns, tools)
            };
            var chat = await ToolLoopAsync(dialecto, executor, maxRounds, estado, cancellationToken);
            return new AiToolChatResult(chat with { ToolCalls = estado.Calls }, estado.Calls, estado.ProviderCalls);
        }
        catch (Exception ex)
        {
            var chat = new AiChatResult(false, null, $"No se pudo contactar al proveedor: {ex.Message}", estado.InputTokens, estado.OutputTokens)
            {
                ToolCalls = estado.Calls
            };
            return new AiToolChatResult(chat, estado.Calls, estado.ProviderCalls);
        }
    }

    private async Task<AiChatResult> ToolLoopAsync(ToolDialect d, Func<string, string, CancellationToken, Task<string>> executor,
        int maxRounds, ToolLoopState st, CancellationToken ct)
    {
        var rondas = Math.Clamp(maxRounds, 0, AiToolCalling.MaxRoundsCap);
        for (var ronda = 0; ; ronda++)
        {
            var conHerramientas = ronda < rondas;
            if (!conHerramientas && ronda > 0) { d.AppendNotice(AiToolCalling.AvisoCierre); }
            using var req = d.Request(conHerramientas);
            using var resp = await _http.SendAsync(req, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            st.ProviderCalls++;
            if (!resp.IsSuccessStatusCode)
            {
                return Fail((int)resp.StatusCode, raw) with { InputTokens = st.InputTokens, OutputTokens = st.OutputTokens };
            }

            ToolStep paso;
            using (var doc = JsonDocument.Parse(raw))
            {
                paso = d.Read(doc.RootElement);
            }
            st.InputTokens += paso.InputTokens;
            st.OutputTokens += paso.OutputTokens;

            if (paso.Calls.Count == 0)
            {
                return new AiChatResult(true, paso.Text, null, st.InputTokens, st.OutputTokens);
            }
            if (!conHerramientas)
            {
                // Con las herramientas deshabilitadas el modelo insistio en pedirlas: vale el texto que haya traido.
                return string.IsNullOrWhiteSpace(paso.Text)
                    ? new AiChatResult(false, null, "El modelo siguio pidiendo herramientas y no entrego una respuesta final.",
                        st.InputTokens, st.OutputTokens)
                    : new AiChatResult(true, paso.Text, null, st.InputTokens, st.OutputTokens);
            }

            d.AppendAssistant(paso);
            var resultados = new List<ToolOutcome>(paso.Calls.Count);
            for (var i = 0; i < paso.Calls.Count; i++)
            {
                var call = paso.Calls[i];
                if (i >= AiToolCalling.MaxCallsPerRound)
                {
                    var tope = $"Demasiadas herramientas en un mismo turno (maximo {AiToolCalling.MaxCallsPerRound}).";
                    st.Calls.Add(new AiToolCallTrace(call.Name, call.ArgsJson, false, 0, tope, ronda + 1));
                    resultados.Add(new ToolOutcome(call, false, tope));
                    continue;
                }
                resultados.Add(await EjecutarHerramientaAsync(call, executor, st, ronda + 1, ct));
            }
            d.AppendResults(resultados);
        }
    }

    private static async Task<ToolOutcome> EjecutarHerramientaAsync(ToolCallReq call, Func<string, string, CancellationToken, Task<string>> executor,
        ToolLoopState st, int ronda, CancellationToken ct)
    {
        string error;
        try
        {
            var r = await executor(call.Name, call.ArgsJson, ct) ?? string.Empty;
            st.Calls.Add(new AiToolCallTrace(call.Name, call.ArgsJson, true, r.Length, null, ronda));
            return new ToolOutcome(call, true, r);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (AiToolException ex) { error = ex.Message; }
        catch (Exception ex) { error = $"La herramienta '{call.Name}' fallo ({ex.GetType().Name})."; }
        st.Calls.Add(new AiToolCallTrace(call.Name, call.ArgsJson, false, 0, error, ronda));
        return new ToolOutcome(call, false, error);
    }

    // ---------------------------------------------------------------------------------------------- tipos comunes

    private sealed class ToolLoopState
    {
        public int InputTokens;
        public int OutputTokens;
        public int ProviderCalls;
        public List<AiToolCallTrace> Calls { get; } = new();
    }

    /// <summary>Pedido de herramienta del modelo. <paramref name="Id"/> null = el proveedor no envio id (Gemini viejo).</summary>
    private sealed record ToolCallReq(string? Id, string Name, string ArgsJson);

    /// <summary>Lo que devolvio una llamada al proveedor: texto, pedidos de herramienta, tokens y el turno del modelo
    /// listo para reenviarlo (null si no hubo pedidos).</summary>
    private sealed record ToolStep(string? Text, IReadOnlyList<ToolCallReq> Calls, int InputTokens, int OutputTokens, JsonNode? Assistant);

    private sealed record ToolOutcome(ToolCallReq Call, bool Ok, string Content);

    private abstract class ToolDialect
    {
        public abstract HttpRequestMessage Request(bool conHerramientas);

        public abstract ToolStep Read(JsonElement root);

        public abstract void AppendAssistant(ToolStep paso);

        public abstract void AppendResults(IReadOnlyList<ToolOutcome> resultados);

        /// <summary>Texto del sistema despues de los resultados (cierre de la ultima llamada).</summary>
        public abstract void AppendNotice(string texto);
    }

    private static JsonNode Schema(AiToolDef t)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(t.ParametersJsonSchema) && JsonNode.Parse(t.ParametersJsonSchema) is JsonObject o) { return o; }
        }
        catch (JsonException) { }
        return new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() };
    }

    private static int Int(JsonElement parent, string prop)
        => parent.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    private static string ArgsTexto(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() is { Length: > 0 } s ? s : "{}",
        JsonValueKind.Object => el.GetRawText(),
        _ => "{}"
    };

    private static string ErrorJson(string mensaje) => new JsonObject { ["error"] = mensaje }.ToJsonString();

    private static HttpRequestMessage Post(string url, JsonObject body) => new(HttpMethod.Post, url) { Content = JsonContent(body) };

    // ---------------------------------------------------------------------------------------------- OpenAI / DeepSeek

    private sealed class OpenAiDialect : ToolDialect
    {
        private readonly bool _deepSeek;
        private readonly string _apiKey;
        private readonly string _model;
        private readonly string _url;
        private readonly JsonArray _messages = new();
        private readonly JsonArray _tools = new();

        public OpenAiDialect(AiProvider provider, string apiKey, string? baseUrl, string model, string systemPrompt,
            IReadOnlyList<AiChatTurn> turns, IReadOnlyList<AiToolDef> tools)
        {
            _deepSeek = provider == AiProvider.DeepSeek;
            _apiKey = apiKey;
            _model = model;
            var fallback = _deepSeek ? "https://api.deepseek.com" : "https://api.openai.com/v1";
            _url = $"{Base(baseUrl, fallback)}/chat/completions";
            if (!string.IsNullOrWhiteSpace(systemPrompt)) { _messages.Add(new JsonObject { ["role"] = "system", ["content"] = systemPrompt }); }
            foreach (var t in turns) { _messages.Add(new JsonObject { ["role"] = t.Role == "model" ? "assistant" : "user", ["content"] = t.Text }); }
            foreach (var t in tools)
            {
                _tools.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = Schema(t) }
                });
            }
        }

        public override HttpRequestMessage Request(bool conHerramientas)
        {
            var body = new JsonObject { ["model"] = _model, ["messages"] = _messages.DeepClone() };
            if (_tools.Count > 0)
            {
                body["tools"] = _tools.DeepClone();
                if (!conHerramientas) { body["tool_choice"] = "none"; }
            }
            var req = Post(_url, body);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            return req;
        }

        public override ToolStep Read(JsonElement root)
        {
            var msg = root.GetProperty("choices")[0].GetProperty("message");
            var text = msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            var calls = new List<ToolCallReq>();
            var tc = new JsonArray();
            if (msg.TryGetProperty("tool_calls", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var el in arr.EnumerateArray())
                {
                    if (!el.TryGetProperty("function", out var fn)) { continue; }
                    var id = el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString()! : $"call_{i}";
                    var name = fn.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                    var args = fn.TryGetProperty("arguments", out var a) ? ArgsTexto(a) : "{}";
                    calls.Add(new ToolCallReq(id, name, args));
                    tc.Add(new JsonObject
                    {
                        ["id"] = id,
                        ["type"] = "function",
                        ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args }
                    });
                    i++;
                }
            }
            var (inTok, outTok) = (0, 0);
            if (root.TryGetProperty("usage", out var u)) { (inTok, outTok) = (Int(u, "prompt_tokens"), Int(u, "completion_tokens")); }

            JsonObject? assistant = null;
            if (calls.Count > 0)
            {
                assistant = new JsonObject { ["role"] = "assistant", ["content"] = text, ["tool_calls"] = tc };
                // DeepSeek (modo razonamiento) pide reenviar reasoning_content dentro del mismo turno con herramientas.
                if (_deepSeek && msg.TryGetProperty("reasoning_content", out var rc) && rc.ValueKind == JsonValueKind.String)
                {
                    assistant["reasoning_content"] = rc.GetString();
                }
            }
            return new ToolStep(text, calls, inTok, outTok, assistant);
        }

        public override void AppendAssistant(ToolStep paso) => _messages.Add(paso.Assistant);

        public override void AppendResults(IReadOnlyList<ToolOutcome> resultados)
        {
            foreach (var r in resultados)
            {
                _messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = r.Call.Id,
                    ["content"] = r.Ok ? r.Content : ErrorJson(r.Content)
                });
            }
        }

        public override void AppendNotice(string texto) => _messages.Add(new JsonObject { ["role"] = "user", ["content"] = texto });
    }

    // ---------------------------------------------------------------------------------------------- Claude

    private sealed class ClaudeDialect : ToolDialect
    {
        private readonly string _apiKey;
        private readonly string _model;
        private readonly string _url;
        private readonly string? _system;
        private readonly JsonArray _messages = new();
        private readonly JsonArray _tools = new();

        public ClaudeDialect(string apiKey, string? baseUrl, string model, string systemPrompt, IReadOnlyList<AiChatTurn> turns,
            IReadOnlyList<AiToolDef> tools)
        {
            _apiKey = apiKey;
            _model = model;
            _url = $"{Base(baseUrl, "https://api.anthropic.com")}/v1/messages";
            _system = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt;
            foreach (var t in turns) { _messages.Add(new JsonObject { ["role"] = t.Role == "model" ? "assistant" : "user", ["content"] = t.Text }); }
            foreach (var t in tools)
            {
                _tools.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["input_schema"] = Schema(t) });
            }
        }

        public override HttpRequestMessage Request(bool conHerramientas)
        {
            var body = new JsonObject { ["model"] = _model, ["max_tokens"] = 1024 };
            if (_system is not null) { body["system"] = _system; }
            body["messages"] = _messages.DeepClone();
            if (_tools.Count > 0)
            {
                // Las herramientas se declaran siempre (el historial ya puede traer tool_use); al final se deshabilitan.
                body["tools"] = _tools.DeepClone();
                if (!conHerramientas) { body["tool_choice"] = new JsonObject { ["type"] = "none" }; }
            }
            var req = Post(_url, body);
            req.Headers.Add("x-api-key", _apiKey);
            req.Headers.Add("anthropic-version", "2023-06-01");
            return req;
        }

        public override ToolStep Read(JsonElement root)
        {
            var sb = new StringBuilder();
            var calls = new List<ToolCallReq>();
            JsonNode? contenido = null;
            if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var block in content.EnumerateArray())
                {
                    var tipo = block.TryGetProperty("type", out var ty) ? ty.GetString() : null;
                    if (tipo == "text" && block.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                    {
                        sb.Append(tx.GetString());
                    }
                    else if (tipo == "tool_use")
                    {
                        var id = block.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString()! : $"toolu_{i}";
                        var name = block.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                        var args = block.TryGetProperty("input", out var input) ? ArgsTexto(input) : "{}";
                        calls.Add(new ToolCallReq(id, name, args));
                    }
                    i++;
                }
                if (calls.Count > 0) { contenido = JsonNode.Parse(content.GetRawText()); }
            }
            var (inTok, outTok) = (0, 0);
            if (root.TryGetProperty("usage", out var u)) { (inTok, outTok) = (Int(u, "input_tokens"), Int(u, "output_tokens")); }
            // El turno del modelo se reenvia con sus bloques tal cual (texto + tool_use).
            var assistant = contenido is null ? null : new JsonObject { ["role"] = "assistant", ["content"] = contenido };
            return new ToolStep(sb.ToString(), calls, inTok, outTok, assistant);
        }

        public override void AppendAssistant(ToolStep paso) => _messages.Add(paso.Assistant);

        public override void AppendResults(IReadOnlyList<ToolOutcome> resultados)
        {
            var bloques = new JsonArray();
            foreach (var r in resultados)
            {
                var b = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = r.Call.Id, ["content"] = r.Content };
                if (!r.Ok) { b["is_error"] = true; }
                bloques.Add(b);
            }
            _messages.Add(new JsonObject { ["role"] = "user", ["content"] = bloques });
        }

        // En el mismo turno user de los resultados: el texto va despues de los tool_result.
        public override void AppendNotice(string texto)
            => _messages[^1]!["content"]!.AsArray().Add(new JsonObject { ["type"] = "text", ["text"] = texto });
    }

    // ---------------------------------------------------------------------------------------------- Gemini

    private sealed class GeminiDialect : ToolDialect
    {
        private readonly string _url;
        private readonly string? _system;
        private readonly JsonArray _contents = new();
        private readonly JsonArray _tools = new();

        public GeminiDialect(string apiKey, string? baseUrl, string model, string systemPrompt, IReadOnlyList<AiChatTurn> turns,
            IReadOnlyList<AiToolDef> tools)
        {
            _url = $"{Base(baseUrl, "https://generativelanguage.googleapis.com")}/v1beta/models/{model}:generateContent?key={apiKey}";
            _system = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt;
            foreach (var t in turns)
            {
                _contents.Add(new JsonObject
                {
                    ["role"] = t.Role == "model" ? "model" : "user",
                    ["parts"] = JsonSerializer.SerializeToNode(GeminiParts(t))
                });
            }
            if (tools.Count > 0)
            {
                var decl = new JsonArray();
                foreach (var t in tools)
                {
                    decl.Add(new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parameters"] = Schema(t) });
                }
                _tools.Add(new JsonObject { ["functionDeclarations"] = decl });
            }
        }

        public override HttpRequestMessage Request(bool conHerramientas)
        {
            var body = new JsonObject();
            if (_system is not null)
            {
                body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = _system }) };
            }
            body["contents"] = _contents.DeepClone();
            if (_tools.Count > 0)
            {
                body["tools"] = _tools.DeepClone();
                if (!conHerramientas)
                {
                    body["toolConfig"] = new JsonObject { ["functionCallingConfig"] = new JsonObject { ["mode"] = "NONE" } };
                }
            }
            return Post(_url, body);
        }

        public override ToolStep Read(JsonElement root)
        {
            var calls = new List<ToolCallReq>();
            JsonNode? contenido = null;
            if (root.TryGetProperty("candidates", out var cands) && cands.ValueKind == JsonValueKind.Array && cands.GetArrayLength() > 0
                && cands[0].TryGetProperty("content", out var content)
                && content.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
            {
                foreach (var part in parts.EnumerateArray())
                {
                    if (!part.TryGetProperty("functionCall", out var fc)) { continue; }
                    var name = fc.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                    var id = fc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
                    var args = fc.TryGetProperty("args", out var a) ? ArgsTexto(a) : "{}";
                    calls.Add(new ToolCallReq(id, name, args));
                }
                // El content del modelo se reenvia completo (incluye thoughtSignature en los modelos con razonamiento).
                if (calls.Count > 0) { contenido = JsonNode.Parse(content.GetRawText()); }
            }
            if (contenido is JsonObject co && co["role"] is null) { co["role"] = "model"; }
            var (inTok, outTok) = (0, 0);
            if (root.TryGetProperty("usageMetadata", out var um)) { (inTok, outTok) = (Int(um, "promptTokenCount"), Int(um, "candidatesTokenCount")); }
            return new ToolStep(GeminiText(root), calls, inTok, outTok, contenido);
        }

        public override void AppendAssistant(ToolStep paso) => _contents.Add(paso.Assistant);

        public override void AppendResults(IReadOnlyList<ToolOutcome> resultados)
        {
            var parts = new JsonArray();
            foreach (var r in resultados)
            {
                var fr = new JsonObject { ["name"] = r.Call.Name };
                if (r.Call.Id is not null) { fr["id"] = r.Call.Id; }
                fr["response"] = r.Ok ? new JsonObject { ["result"] = ComoNodo(r.Content) } : new JsonObject { ["error"] = r.Content };
                parts.Add(new JsonObject { ["functionResponse"] = fr });
            }
            _contents.Add(new JsonObject { ["role"] = "user", ["parts"] = parts });
        }

        public override void AppendNotice(string texto)
            => _contents.Add(new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(new JsonObject { ["text"] = texto }) });

        /// <summary>Si el resultado es JSON se envia como objeto (Gemini lo lee mejor); si no, como texto.</summary>
        private static JsonNode? ComoNodo(string contenido)
        {
            var t = contenido.TrimStart();
            if (t.StartsWith('{') || t.StartsWith('['))
            {
                try { return JsonNode.Parse(contenido); }
                catch (JsonException) { }
            }
            return JsonValue.Create(contenido);
        }
    }
}
