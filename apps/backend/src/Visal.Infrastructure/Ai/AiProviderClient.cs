using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Visal.Application.Tenancy;
using Visal.Domain.Enums;

namespace Visal.Infrastructure.Ai;

/// <summary>
/// Cliente HTTP de inferencia para los proveedores de IA. La API key llega descifrada; no se persiste
/// ni se loggea. Soporta Gemini (REST), OpenAI/ChatGPT y DeepSeek (chat/completions) y Claude (messages).
/// El tool-calling nativo (IMP-150 Ola 3B) vive en AiProviderClient.Tools.cs.
/// </summary>
public sealed partial class AiProviderClient : IAiProviderClient
{
    private readonly HttpClient _http;

    public AiProviderClient(HttpClient http) => _http = http;

    public async Task<AiChatResult> CompleteAsync(AiProvider provider, string apiKey, string? baseUrl, string model,
        string systemPrompt, IReadOnlyList<AiChatTurn> turns, CancellationToken cancellationToken = default)
    {
        try
        {
            return provider switch
            {
                AiProvider.Gemini => await Gemini(apiKey, baseUrl, model, systemPrompt, turns, cancellationToken),
                AiProvider.Claude => await Claude(apiKey, baseUrl, model, systemPrompt, turns, cancellationToken),
                _ => await OpenAiCompatible(provider, apiKey, baseUrl, model, systemPrompt, turns, cancellationToken)
            };
        }
        catch (Exception ex)
        {
            return new AiChatResult(false, null, $"No se pudo contactar al proveedor: {ex.Message}");
        }
    }

    public async Task<AiModelsResult> ListModelsAsync(AiProvider provider, string apiKey, string? baseUrl,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return provider switch
            {
                AiProvider.Gemini => await GeminiModels(apiKey, baseUrl, cancellationToken),
                AiProvider.Claude => await ClaudeModels(apiKey, baseUrl, cancellationToken),
                _ => await OpenAiCompatibleModels(provider, apiKey, baseUrl, cancellationToken)
            };
        }
        catch (Exception ex)
        {
            return new AiModelsResult(false, Array.Empty<string>(), $"No se pudo consultar los modelos: {ex.Message}");
        }
    }

    // ===== Listado de modelos (GET /models) =====
    private async Task<AiModelsResult> OpenAiCompatibleModels(AiProvider provider, string apiKey, string? baseUrl, CancellationToken ct)
    {
        var fallback = provider == AiProvider.DeepSeek ? "https://api.deepseek.com" : "https://api.openai.com/v1";
        var url = $"{Base(baseUrl, fallback)}/models";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var resp = await _http.SendAsync(req, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) { return ModelsFail((int)resp.StatusCode, raw); }
        return ParseIdArray(raw, "data", "id");
    }

    private async Task<AiModelsResult> ClaudeModels(string apiKey, string? baseUrl, CancellationToken ct)
    {
        var url = $"{Base(baseUrl, "https://api.anthropic.com")}/v1/models?limit=100";
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        using var resp = await _http.SendAsync(req, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) { return ModelsFail((int)resp.StatusCode, raw); }
        return ParseIdArray(raw, "data", "id");
    }

    private async Task<AiModelsResult> GeminiModels(string apiKey, string? baseUrl, CancellationToken ct)
    {
        var url = $"{Base(baseUrl, "https://generativelanguage.googleapis.com")}/v1beta/models?key={apiKey}&pageSize=200";
        using var resp = await _http.GetAsync(url, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) { return ModelsFail((int)resp.StatusCode, raw); }
        using var doc = JsonDocument.Parse(raw);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                // Solo modelos que generan contenido (chat), descartando embeddings/otros.
                var supportsGen = true;
                if (el.TryGetProperty("supportedGenerationMethods", out var methods) && methods.ValueKind == JsonValueKind.Array)
                {
                    supportsGen = methods.EnumerateArray().Any(m => m.GetString() == "generateContent");
                }
                if (!supportsGen) { continue; }
                var name = el.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (string.IsNullOrWhiteSpace(name)) { continue; }
                if (name!.StartsWith("models/", StringComparison.Ordinal)) { name = name["models/".Length..]; }
                list.Add(name);
            }
        }
        return new AiModelsResult(true, Ordered(list), null);
    }

    private static AiModelsResult ParseIdArray(string raw, string arrayProp, string idProp)
    {
        using var doc = JsonDocument.Parse(raw);
        var list = new List<string>();
        if (doc.RootElement.TryGetProperty(arrayProp, out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var el in arr.EnumerateArray())
            {
                if (el.TryGetProperty(idProp, out var id) && id.ValueKind == JsonValueKind.String)
                {
                    var v = id.GetString();
                    if (!string.IsNullOrWhiteSpace(v)) { list.Add(v!); }
                }
            }
        }
        return new AiModelsResult(true, Ordered(list), null);
    }

    private static IReadOnlyList<string> Ordered(IEnumerable<string> items) =>
        items.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();

    private static AiModelsResult ModelsFail(int status, string raw)
    {
        var snippet = raw.Length > 300 ? raw[..300] : raw;
        return new AiModelsResult(false, Array.Empty<string>(), $"El proveedor respondio HTTP {status}. {snippet}");
    }

    private static string Base(string? baseUrl, string fallback) =>
        (string.IsNullOrWhiteSpace(baseUrl) ? fallback : baseUrl).TrimEnd('/');

    // ===== Gemini =====
    private async Task<AiChatResult> Gemini(string apiKey, string? baseUrl, string model, string systemPrompt,
        IReadOnlyList<AiChatTurn> turns, CancellationToken ct)
    {
        var url = $"{Base(baseUrl, "https://generativelanguage.googleapis.com")}/v1beta/models/{model}:generateContent?key={apiKey}";
        var body = new
        {
            systemInstruction = string.IsNullOrWhiteSpace(systemPrompt) ? null : new { parts = new[] { new { text = systemPrompt } } },
            contents = turns.Select(t => new { role = t.Role == "model" ? "model" : "user", parts = GeminiParts(t) }).ToArray()
        };
        using var resp = await _http.PostAsync(url, JsonContent(body), ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) { return Fail(resp.StatusCode is var s ? (int)s : 0, raw); }

        using var doc = JsonDocument.Parse(raw);
        var text = GeminiText(doc.RootElement);
        var (inTok, outTok) = (0, 0);
        if (doc.RootElement.TryGetProperty("usageMetadata", out var um))
        {
            inTok = um.TryGetProperty("promptTokenCount", out var p) ? p.GetInt32() : 0;
            outTok = um.TryGetProperty("candidatesTokenCount", out var c) ? c.GetInt32() : 0;
        }
        return new AiChatResult(true, text, null, inTok, outTok);
    }

    // Parts de un turno Gemini: el texto (si hay) + un inline_data por adjunto (PDF/imagen,
    // base64). Gemini v1beta REST usa camelCase: inlineData { mimeType, data }.
    private static object[] GeminiParts(AiChatTurn t)
    {
        var parts = new List<object>();
        if (!string.IsNullOrWhiteSpace(t.Text)) { parts.Add(new { text = t.Text }); }
        if (t.Inlines is { Count: > 0 })
        {
            foreach (var inl in t.Inlines)
            {
                parts.Add(new { inlineData = new { mimeType = inl.MimeType, data = Convert.ToBase64String(inl.Data) } });
            }
        }
        if (parts.Count == 0) { parts.Add(new { text = string.Empty }); }
        return parts.ToArray();
    }

    // Lee el texto de la respuesta Gemini de forma defensiva: concatena TODOS los parts
    // de texto del primer candidate. Devuelve "" si el candidate no trae texto (p.ej.
    // bloqueado por safety o solo inline), para no reventar con un KeyNotFound.
    private static string GeminiText(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var cands) || cands.ValueKind != JsonValueKind.Array || cands.GetArrayLength() == 0)
        {
            return string.Empty;
        }
        var cand = cands[0];
        if (!cand.TryGetProperty("content", out var content) || !content.TryGetProperty("parts", out var parts)
            || parts.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }
        var sb = new StringBuilder();
        foreach (var part in parts.EnumerateArray())
        {
            if (part.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
            {
                sb.Append(tx.GetString());
            }
        }
        return sb.ToString();
    }

    // ===== OpenAI / ChatGPT / DeepSeek (formato chat/completions) =====
    private async Task<AiChatResult> OpenAiCompatible(AiProvider provider, string apiKey, string? baseUrl, string model,
        string systemPrompt, IReadOnlyList<AiChatTurn> turns, CancellationToken ct)
    {
        var fallback = provider == AiProvider.DeepSeek ? "https://api.deepseek.com" : "https://api.openai.com/v1";
        var url = $"{Base(baseUrl, fallback)}/chat/completions";

        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(systemPrompt)) { messages.Add(new { role = "system", content = systemPrompt }); }
        foreach (var t in turns) { messages.Add(new { role = t.Role == "model" ? "assistant" : "user", content = t.Text }); }

        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent(new { model, messages }) };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        using var resp = await _http.SendAsync(req, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) { return Fail((int)resp.StatusCode, raw); }

        using var doc = JsonDocument.Parse(raw);
        var text = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString();
        var (inTok, outTok) = (0, 0);
        if (doc.RootElement.TryGetProperty("usage", out var u))
        {
            inTok = u.TryGetProperty("prompt_tokens", out var p) ? p.GetInt32() : 0;
            outTok = u.TryGetProperty("completion_tokens", out var c) ? c.GetInt32() : 0;
        }
        return new AiChatResult(true, text, null, inTok, outTok);
    }

    // ===== Claude (messages) =====
    private async Task<AiChatResult> Claude(string apiKey, string? baseUrl, string model, string systemPrompt,
        IReadOnlyList<AiChatTurn> turns, CancellationToken ct)
    {
        var url = $"{Base(baseUrl, "https://api.anthropic.com")}/v1/messages";
        var body = new
        {
            model,
            max_tokens = 1024,
            system = string.IsNullOrWhiteSpace(systemPrompt) ? null : systemPrompt,
            messages = turns.Select(t => new { role = t.Role == "model" ? "assistant" : "user", content = t.Text }).ToArray()
        };
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent(body) };
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        using var resp = await _http.SendAsync(req, ct);
        var raw = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode) { return Fail((int)resp.StatusCode, raw); }

        using var doc = JsonDocument.Parse(raw);
        var text = doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString();
        var (inTok, outTok) = (0, 0);
        if (doc.RootElement.TryGetProperty("usage", out var u))
        {
            inTok = u.TryGetProperty("input_tokens", out var p) ? p.GetInt32() : 0;
            outTok = u.TryGetProperty("output_tokens", out var c) ? c.GetInt32() : 0;
        }
        return new AiChatResult(true, text, null, inTok, outTok);
    }

    private static StringContent JsonContent(object body) =>
        new(JsonSerializer.Serialize(body, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull }),
            Encoding.UTF8, "application/json");

    private static AiChatResult Fail(int status, string raw)
    {
        var snippet = raw.Length > 300 ? raw[..300] : raw;
        return new AiChatResult(false, null, $"El proveedor respondio HTTP {status}. {snippet}");
    }
}
