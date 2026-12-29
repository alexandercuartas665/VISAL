using Visal.Domain.Enums;

namespace Visal.Application.Tenancy;

/// <summary>Adjunto binario inline para un turno multimodal (p.ej. un PDF o imagen que
/// el proveedor lee con vision). Hoy solo lo consume la rama Gemini (inline_data). Los
/// proveedores solo-texto lo ignoran.</summary>
public sealed record AiInlineData(string MimeType, byte[] Data);

/// <summary>Un turno de la conversacion de prueba. Role: "user" (cliente) o "model" (agente).
/// <paramref name="Inlines"/> lleva adjuntos binarios (PDF/imagen) para turnos multimodales.</summary>
public sealed record AiChatTurn(string Role, string Text, IReadOnlyList<AiInlineData>? Inlines = null);

/// <summary>Recurso que el agente decidio entregar en el chat (imagen, video, pdf, ubicacion o texto).</summary>
public sealed record AiChatAttachment(string Name, AgentResourceType ResourceType, string? FileUrl, string? FileName, string? Detail);

/// <summary>Resultado de una llamada de inferencia, con el consumo de tokens y los recursos a adjuntar.</summary>
public sealed record AiChatResult(bool Ok, string? Text, string? Error, int InputTokens = 0, int OutputTokens = 0,
    IReadOnlyList<AiChatAttachment>? Attachments = null)
{
    /// <summary>IMP-150 (Ola 3B): herramientas que el modelo llamo para llegar a esta respuesta (null = sin tool-calling).</summary>
    public IReadOnlyList<AiToolCallTrace>? ToolCalls { get; init; }
}

/// <summary>
/// IMP-150 (Ola 3B): herramienta (function) que el modelo puede pedir durante la inferencia.
/// <paramref name="ParametersJsonSchema"/> = JSON Schema (type object) de los argumentos.
/// </summary>
public sealed record AiToolDef(string Name, string Description, string ParametersJsonSchema);

/// <summary>
/// Una llamada a herramienta hecha por el modelo, para la traza: nombre, argumentos (tal como los envio el modelo),
/// si funciono, el TAMANO del resultado (nunca el resultado) y el error. <paramref name="Round"/> empieza en 1.
/// </summary>
public sealed record AiToolCallTrace(string Name, string ArgsJson, bool Ok, int ResultLength, string? Error, int Round);

/// <summary>Resultado de una inferencia con herramientas: la respuesta final (tokens SUMADOS de todas las llamadas
/// al proveedor), las herramientas ejecutadas y cuantas llamadas al proveedor se hicieron.</summary>
public sealed record AiToolChatResult(AiChatResult Chat, IReadOnlyList<AiToolCallTrace> ToolCalls, int ProviderCalls);

/// <summary>Error "de negocio" de una herramienta: su mensaje se devuelve al modelo como error de la herramienta.
/// Cualquier otra excepcion se devuelve con un mensaje generico (sin detalles internos).</summary>
public sealed class AiToolException(string message) : Exception(message);

/// <summary>Soporte de tool-calling nativo por proveedor.</summary>
public static class AiToolCalling
{
    /// <summary>Rondas de herramientas por defecto antes de forzar la respuesta final.</summary>
    public const int DefaultMaxRounds = 4;

    /// <summary>Rondas de un agente que conversa: una pregunta compleja cruza varias notas antes de poder responder.</summary>
    public const int RondasAgente = 10;

    /// <summary>Tope duro de rondas (aunque el llamador pida mas).</summary>
    public const int MaxRoundsCap = 12;

    /// <summary>Se agrega a la ultima llamada (sin herramientas): sin este aviso el modelo puede seguir pidiendolas y no responder.</summary>
    public const string AvisoCierre = "Ya no hay mas consultas disponibles. Responde ahora con lo que ya leiste, sin pedir herramientas; "
        + "si algo quedo sin revisar, dilo.";

    /// <summary>Tope de llamadas a herramientas atendidas en un mismo turno del modelo (las demas reciben error).</summary>
    public const int MaxCallsPerRound = 8;

    /// <summary>True si <see cref="IAiProviderClient.CompleteWithToolsAsync"/> habla el formato de herramientas del proveedor.</summary>
    public static bool Soporta(AiProvider provider)
        => provider is AiProvider.Claude or AiProvider.Gemini or AiProvider.ChatGpt or AiProvider.DeepSeek;
}

/// <summary>Modelos disponibles reportados por el proveedor (consulta a su endpoint /models).</summary>
public sealed record AiModelsResult(bool Ok, IReadOnlyList<string> Models, string? Error);

/// <summary>
/// Cliente HTTP que habla con cada proveedor de IA (Gemini, OpenAI/ChatGPT, DeepSeek, Claude).
/// Recibe la API key ya descifrada; no persiste ni loggea secretos.
/// </summary>
public interface IAiProviderClient
{
    Task<AiChatResult> CompleteAsync(
        AiProvider provider,
        string apiKey,
        string? baseUrl,
        string model,
        string systemPrompt,
        IReadOnlyList<AiChatTurn> turns,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// IMP-150 (Ola 3B): inferencia con TOOL-CALLING nativo. El modelo puede pedir herramientas de
    /// <paramref name="tools"/>; cada pedido se resuelve con <paramref name="executor"/> (nombre, argumentos JSON) y su
    /// resultado vuelve al modelo, hasta que responda sin pedir herramientas o se agoten <paramref name="maxRounds"/>
    /// rondas: entonces se hace una ultima llamada con las herramientas deshabilitadas para obligar la respuesta final.
    /// Si el ejecutor lanza, el modelo recibe un error de herramienta (el mensaje de <see cref="AiToolException"/>, o
    /// uno generico). Los tokens del resultado son la SUMA de todas las llamadas al proveedor. No loggea la API key ni
    /// los resultados de las herramientas.
    /// Implementacion por defecto (clientes sin soporte, p.ej. dobles de prueba): <see cref="CompleteAsync"/> sin herramientas.
    /// </summary>
    async Task<AiToolChatResult> CompleteWithToolsAsync(
        AiProvider provider,
        string apiKey,
        string? baseUrl,
        string model,
        string systemPrompt,
        IReadOnlyList<AiChatTurn> turns,
        IReadOnlyList<AiToolDef> tools,
        Func<string, string, CancellationToken, Task<string>> executor,
        int maxRounds = AiToolCalling.DefaultMaxRounds,
        CancellationToken cancellationToken = default)
        => new(await CompleteAsync(provider, apiKey, baseUrl, model, systemPrompt, turns, cancellationToken), Array.Empty<AiToolCallTrace>(), 1);

    /// <summary>
    /// Consulta al proveedor los modelos disponibles para esta cuenta (endpoint /models). La key
    /// llega descifrada; no se persiste ni se loggea. Devuelve la lista ordenada o el error del proveedor.
    /// </summary>
    Task<AiModelsResult> ListModelsAsync(
        AiProvider provider,
        string apiKey,
        string? baseUrl,
        CancellationToken cancellationToken = default);
}

/// <summary>Inferencia de agentes del tenant: arma el prompt con la config del agente y llama al proveedor.</summary>
public interface IAiInferenceService
{
    /// <summary>
    /// Ejecuta una conversacion de prueba contra el agente indicado. Usa la API key/proveedor/modelo
    /// configurados por la plataforma. systemPromptOverride permite probar un prompt aun sin guardar.
    /// </summary>
    Task<AiChatResult> TestChatAsync(Guid agentId, IReadOnlyList<AiChatTurn> turns, string? systemPromptOverride = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ejecuta el agente indicado igual que <see cref="TestChatAsync"/> pero permite etiquetar el
    /// origen del consumo de tokens (ej. "email-pqr" para la ingesta de correos). Todo consumo se
    /// registra en el modulo de tokens con ese <paramref name="source"/>.
    /// </summary>
    Task<AiChatResult> RunAgentAsync(Guid agentId, IReadOnlyList<AiChatTurn> turns, string? systemPromptOverride, string source, CancellationToken cancellationToken = default);
}
