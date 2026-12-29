using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Visal.Application.Tenancy;

namespace Visal.Application.Cerebros;

/// <summary>
/// IMP-150 (Ola 3B): herramientas de CEREBROS para el tool-calling nativo de los agentes de IA. El modelo pide notas
/// cuando las necesita (en vez de recibirlas todas en el prompt):
/// - <see cref="ToolBuscar"/>(consulta): titulos, cerebro y fragmento de las notas que coinciden.
/// - <see cref="ToolVer"/>(cerebro, titulo): el cuerpo de una nota, recortado a <see cref="MaxCaracteresNota"/>.
/// El alcance es el del agente: solo sus cerebros vinculados en modo "herramientas" o "ambos" (ICerebroConsultaService
/// con agentId), tenant-scoped por el filtro global. Los errores de uso (nota inexistente, argumentos faltantes) se
/// lanzan como <see cref="AiToolException"/> para que el modelo los reciba como error de la herramienta. Nada de esto
/// se loggea; la traza (<see cref="ResumenArgs"/>) solo guarda argumentos recortados, nunca el cuerpo de las notas.
/// </summary>
public static class CerebroHerramientasIa
{
    public const string ToolBuscar = "buscar_notas_cerebro";
    public const string ToolVer = "ver_nota_cerebro";

    /// <summary>Maximo de notas que devuelve una busqueda.</summary>
    public const int MaxResultados = 8;

    /// <summary>Tope del cuerpo de una nota leida (caracteres; ~3.000 tokens).</summary>
    public const int MaxCaracteresNota = 12_000;

    /// <summary>Tope del texto que devuelve una busqueda dentro de una nota (caracteres; ~2.000 tokens).</summary>
    public const int MaxCaracteresPasajes = 8_000;

    /// <summary>Tope de enlaces y etiquetas que acompanan a una nota leida.</summary>
    public const int MaxEnlaces = 40;

    /// <summary>Tope de los argumentos guardados en la traza.</summary>
    public const int MaxCaracteresArgsTraza = 200;

    private const string MarcaRecorte = "\n[... nota recortada: supera el limite de lectura]";

    private static readonly JsonSerializerOptions Json = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Definiciones para el proveedor. La descripcion de la busqueda lista los cerebros del alcance.</summary>
    public static IReadOnlyList<AiToolDef> Definiciones(IReadOnlyList<CerebroAlcanceHerramienta> alcance)
    {
        var cerebros = alcance.Count == 0 ? "(ninguno)" : string.Join("; ", alcance.Select(c => c.Slug + " (" + c.Nombre + ")"));
        return new[]
        {
            new AiToolDef(ToolBuscar,
                "Busca notas en las bases de conocimiento (cerebros) de la entidad vinculadas a este agente, por palabras clave "
                + "(sin tildes ni mayusculas; pesa mas el titulo y las #etiquetas). Devuelve titulo, cerebro y un fragmento de cada nota. "
                + "Usala cuando necesites un criterio, una politica o una definicion de la entidad. Cerebros disponibles: " + cerebros + ".",
                """{"type":"object","properties":{"consulta":{"type":"string","description":"Palabras clave a buscar"}},"required":["consulta"]}"""),
            new AiToolDef(ToolVer,
                "Lee una nota de un cerebro por su titulo (acepta un titulo parcial si es unico). "
                + "Usa el slug del cerebro y el titulo que devolvio " + ToolBuscar + ". "
                + "Para una norma larga usa 'buscar' con las palabras o el numeral que necesitas (ej: \"plataformas telemedicina\", \"24.5\"): "
                + "devuelve solo los pasajes que lo tratan, tambien dentro de todas las partes de una norma dividida. "
                + "Sin 'buscar' lee desde el comienzo; si la nota llega recortada, vuelve a pedirla con 'desde' = el valor de 'sigue' para leer lo que falta.",
                """{"type":"object","properties":{"cerebro":{"type":"string","description":"Slug del cerebro"},"titulo":{"type":"string","description":"Titulo de la nota"},"buscar":{"type":"string","description":"Palabras clave o numeral a ubicar dentro de la nota y sus partes (opcional, recomendado en normas largas)"},"desde":{"type":"integer","description":"Posicion desde la que seguir leyendo (opcional)"}},"required":["cerebro","titulo"]}"""),
        };
    }

    /// <summary>Ejecutor para <see cref="IAiProviderClient.CompleteWithToolsAsync"/> con el alcance del agente.</summary>
    public static Func<string, string, CancellationToken, Task<string>> Ejecutor(ICerebroConsultaService consulta, Guid agentId)
        => (tool, args, ct) => EjecutarAsync(consulta, agentId, tool, args, ct);

    public static async Task<string> EjecutarAsync(ICerebroConsultaService consulta, Guid agentId, string tool, string? argsJson,
        CancellationToken ct = default)
    {
        var args = LeerArgs(argsJson);
        switch (tool)
        {
            case ToolBuscar:
            {
                var q = Texto(args, "consulta") ?? throw new AiToolException("Falta el argumento 'consulta'.");
                var hits = await consulta.BuscarNotasAsync(agentId, q, MaxResultados, null, ct);
                return JsonSerializer.Serialize(new
                {
                    total = hits.Count,
                    notas = hits.Select(h => new { cerebro = h.CerebroSlug, cerebro_nombre = h.CerebroNombre, titulo = h.Titulo, carpeta = h.Carpeta, estado = h.Derogada ? CerebroConsultaService.MarcaDerogada : null, fragmento = h.Fragmento }),
                    aviso = hits.Count == 0 ? "Sin coincidencias. Prueba otras palabras clave (sin articulos ni conectores)."
                        : hits.Any(h => h.Derogada) ? CerebroConsultaService.AvisoDerogadas : null,
                }, Json);
            }
            case ToolVer:
            {
                var cerebro = Texto(args, "cerebro") ?? throw new AiToolException("Falta el argumento 'cerebro' (slug del cerebro).");
                var titulo = Texto(args, "titulo") ?? throw new AiToolException("Falta el argumento 'titulo'.");
                var nota = await consulta.VerNotaAsync(agentId, cerebro, titulo, ct)
                    ?? throw new AiToolException($"No hay una nota '{titulo}' en el cerebro '{cerebro}' al alcance de este agente "
                        + $"(o el titulo parcial coincide con varias). Usa {ToolBuscar}.");
                var cuerpo = nota.Cuerpo.Replace("\r\n", "\n");
                if (Texto(args, "buscar") is string dentro)
                {
                    var partes = await consulta.PartesAsync(agentId, nota.CerebroSlug, nota.Titulo, ct);
                    var pasajes = CerebroPasajes.Buscar(partes.Select(p => (p.Titulo, p.Cuerpo.Replace("\r\n", "\n"))).Prepend((nota.Titulo, cuerpo)),
                        dentro, MaxCaracteresPasajes);
                    return JsonSerializer.Serialize(new
                    {
                        cerebro = nota.CerebroSlug, titulo = nota.Titulo, carpeta = nota.Carpeta,
                        estado = nota.Derogada ? CerebroConsultaService.MarcaDerogada : null,
                        partes = partes.Count == 0 ? (int?)null : partes.Count,
                        pasajes = pasajes.Select(p => new { titulo = p.Titulo, desde = p.Desde, texto = p.Texto.Trim() }),
                        aviso = pasajes.Count == 0
                            ? "Ningun pasaje de esta nota contiene esas palabras. Prueba sinonimos antes de concluir que la norma no lo trata."
                            : (nota.Derogada ? CerebroConsultaService.AvisoDerogadas + " " : string.Empty)
                                + "Son pasajes sueltos: para leer lo que sigue, pide la nota con su 'titulo' y 'desde'.",
                    }, Json);
                }
                var desde = Math.Max(0, Entero(args, "desde") ?? 0);
                if (desde > 0 && desde >= cuerpo.Length) { throw new AiToolException($"La nota termina en la posicion {cuerpo.Length}: no hay mas texto."); }
                if (desde > 0) { cuerpo = cuerpo[desde..]; }
                var recortada = cuerpo.Length > MaxCaracteresNota;
                int? sigue = null;
                if (recortada)
                {
                    cuerpo = CerebroRelevancia.Recortar(cuerpo, MaxCaracteresNota - MarcaRecorte.Length);
                    sigue = desde + cuerpo.Length;
                    cuerpo += MarcaRecorte;
                }
                return JsonSerializer.Serialize(new
                {
                    cerebro = nota.CerebroSlug, cerebro_nombre = nota.CerebroNombre, titulo = nota.Titulo, carpeta = nota.Carpeta,
                    estado = nota.Derogada ? CerebroConsultaService.MarcaDerogada : null,
                    aviso = nota.Derogada ? CerebroConsultaService.AvisoDerogadas : null, cuerpo,
                    recortada = recortada ? true : (bool?)null, sigue, enlaces = nota.Enlaces.Take(MaxEnlaces), etiquetas = nota.Etiquetas.Take(MaxEnlaces),
                }, Json);
            }
            default:
                throw new AiToolException($"Herramienta desconocida: '{tool}'. Usa {ToolBuscar} o {ToolVer}.");
        }
    }

    /// <summary>Argumentos para la traza: JSON compacto recortado a <see cref="MaxCaracteresArgsTraza"/>.</summary>
    public static string ResumenArgs(string? argsJson)
    {
        var t = (argsJson ?? string.Empty).Trim();
        try
        {
            using var doc = JsonDocument.Parse(t.Length == 0 ? "{}" : t);
            t = JsonSerializer.Serialize(doc.RootElement, Json);
        }
        catch (JsonException) { }
        return t.Length <= MaxCaracteresArgsTraza ? t : t[..MaxCaracteresArgsTraza] + "...";
    }

    private static Dictionary<string, JsonElement> LeerArgs(string? argsJson)
    {
        var t = string.IsNullOrWhiteSpace(argsJson) ? "{}" : argsJson;
        try
        {
            using var doc = JsonDocument.Parse(t);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { throw new AiToolException("Argumentos invalidos: se esperaba un objeto JSON."); }
            var d = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in doc.RootElement.EnumerateObject()) { d.TryAdd(p.Name, p.Value.Clone()); }
            return d;
        }
        catch (JsonException)
        {
            throw new AiToolException("Argumentos invalidos: se esperaba un objeto JSON.");
        }
    }

    private static int? Entero(Dictionary<string, JsonElement> args, string nombre)
        => !args.TryGetValue(nombre, out var v) ? null
            : v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && d is >= 0 and < int.MaxValue ? (int)d
            : v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var n) ? n : null;

    private static string? Texto(Dictionary<string, JsonElement> args, string nombre)
        => args.TryGetValue(nombre, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()!.Trim()
            : null;
}
