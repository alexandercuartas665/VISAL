using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Application.Cerebros;
using Visal.Application.Common;
using Visal.Application.Facturacion;
using Visal.Application.Tenancy;

namespace Visal.Application.Mcp;

/// <summary>
/// IMP-146: herramientas del servidor MCP de VISAL. Capa DELGADA sobre los servicios existentes
/// (IFormDefinitionService, IFormDefinitionVersionService, IFacturacionSnapshotService): las reglas siguen
/// viviendo ahi. Cada herramienta exige el permiso de menu de su modulo (formularios / facturacion.snapshots);
/// el actor (usuario del token) es quien queda en la auditoria y en las trazas.
/// Formularios: nunca se borran; cada guardado sube la version y marca la copia anterior como cambio por IA.
/// Snapshots: solo Vigentes para escribir; no se toca la HC, la asignacion ni la tarifa del contrato.
/// </summary>
public sealed partial class VisalMcpToolset(
    IApplicationDbContextFactory dbFactory,
    IFormDefinitionService forms,
    IFormDefinitionVersionService versiones,
    IFacturacionSnapshotService snapshots,
    ICerebroService cerebros,
    ICerebroNotasService cerebroNotas,
    ICerebroConsultaService cerebroConsulta) : IVisalMcpToolset
{
    public const string PermisoFormularios = "formularios";
    public const string PermisoSnapshots = "facturacion.snapshots";
    // IMP-150: cerebros (lectura = "cerebros"; escritura = admin o "cerebros.editar").
    public const string PermisoCerebros = "cerebros";
    public const string PermisoCerebrosEditar = CerebroActor.PermisoEditar;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    private sealed record Herramienta(McpToolSpec Spec, string? Permiso, Func<Args, McpActor, CancellationToken, Task<McpToolResult>> Run);

    private IReadOnlyList<Herramienta>? _catalogo;

    private IReadOnlyList<Herramienta> Catalogo => _catalogo ??= new List<Herramienta>()
        .Concat(HerramientasGenerales())
        .Concat(HerramientasFormularios())
        .Concat(HerramientasSnapshots())
        .Concat(HerramientasCerebros())
        .ToList();

    public IReadOnlyList<McpToolSpec> GetSpecs(McpActor actor)
        => Catalogo.Where(h => h.Permiso is null || actor.Puede(h.Permiso)).Select(h => h.Spec).ToList();

    public async Task<McpToolResult> ExecuteAsync(string name, string argumentsJson, McpActor actor, CancellationToken ct)
    {
        var h = Catalogo.FirstOrDefault(x => x.Spec.Name == name);
        if (h is null) { return Error($"Herramienta desconocida: {name}"); }
        if (h.Permiso is not null && !actor.Puede(h.Permiso))
        {
            return Error($"Tu rol no tiene el permiso '{h.Permiso}'. Pidelo al administrador de la entidad.");
        }
        Args args;
        try { args = Args.Parse(argumentsJson); }
        catch (JsonException) { return Error("Los argumentos no son un JSON valido."); }
        try
        {
            return await h.Run(args, actor, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or JsonException or FormatException)
        {
            return Error(ex.Message);
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Generales
    // ---------------------------------------------------------------------------------------------

    private IEnumerable<Herramienta> HerramientasGenerales()
    {
        yield return new Herramienta(new McpToolSpec("quien_soy",
            "Dice con que usuario y entidad estas conectado y que modulos de VISAL puedes usar por este servidor.",
            """{"type":"object","properties":{}}""", ReadOnly: true), null, (a, actor, ct) =>
        {
            return Task.FromResult(Ok(new
            {
                usuario = actor.Nombre,
                es_administrador = actor.EsAdmin,
                modulos = new
                {
                    formularios = actor.Puede(PermisoFormularios),
                    snapshots_facturacion = actor.Puede(PermisoSnapshots),
                    cerebros = actor.Puede(PermisoCerebros),
                    cerebros_editar = actor.Puede(PermisoCerebrosEditar)
                },
                reglas = new[]
                {
                    "Actuas como este usuario: todo cambio queda en la auditoria a su nombre.",
                    "Formularios: no se borran (solo se inactivan). Cada guardado sube la version y guarda la anterior.",
                    "Snapshots: solo se escriben los Vigentes; Archivado y Facturado son solo lectura. No se cambia la HC, la asignacion ni la tarifa del contrato.",
                    "Toda escritura pide un motivo corto.",
                    "Cerebros: los sembrados por la plataforma (solo_lectura) no se editan. Usa guia_visal para la guia de uso."
                }
            }));
        });
    }

    // ---------------------------------------------------------------------------------------------
    // Utilidades comunes
    // ---------------------------------------------------------------------------------------------

    private static McpToolResult Ok(object payload, object? antes = null, object? despues = null)
        => new(JsonSerializer.Serialize(payload, Json), false, antes, despues);

    private static McpToolResult Error(string mensaje)
        => new(JsonSerializer.Serialize(new { ok = false, error = mensaje }, Json), true);

    private static string Recortar(string? s, int max) => string.IsNullOrEmpty(s) || s.Length <= max ? s ?? "" : s[..max];

    /// <summary>Argumentos de una herramienta (objeto JSON) con lectores tipados y mensajes en espanol.</summary>
    private sealed class Args
    {
        private readonly JsonObject _o;
        private Args(JsonObject o) { _o = o; }

        public static Args Parse(string json)
            => new(JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? new JsonObject());

        public bool Tiene(string k) => _o.ContainsKey(k);

        public JsonNode? Nodo(string k) => _o[k];

        public string? Texto(string k)
        {
            var n = _o[k];
            if (n is null) { return null; }
            if (n is JsonValue v)
            {
                if (v.TryGetValue<string>(out var s)) { return string.IsNullOrWhiteSpace(s) ? null : s.Trim(); }
                return v.ToJsonString();
            }
            return n.ToJsonString();
        }

        public string TextoObligatorio(string k) => Texto(k) ?? throw new ArgumentException($"Falta el argumento '{k}'.");

        public bool? Bool(string k)
        {
            var n = _o[k];
            if (n is JsonValue v)
            {
                if (v.TryGetValue<bool>(out var b)) { return b; }
                if (v.TryGetValue<string>(out var s) && bool.TryParse(s, out var bs)) { return bs; }
            }
            return null;
        }

        public int? Entero(string k)
        {
            var n = _o[k];
            if (n is JsonValue v)
            {
                if (v.TryGetValue<int>(out var i)) { return i; }
                if (v.TryGetValue<string>(out var s) && int.TryParse(s, out var si)) { return si; }
            }
            return null;
        }

        public Guid GuidObligatorio(string k)
            => Guid.TryParse(TextoObligatorio(k), out var g) ? g : throw new ArgumentException($"'{k}' no es un id valido.");

        public List<string> Lista(string k)
        {
            var n = _o[k];
            if (n is JsonArray arr)
            {
                return arr.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : x?.ToJsonString() ?? "")
                    .Where(s => s.Length > 0).ToList();
            }
            var t = Texto(k);
            return t is null ? new List<string>() : t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        }

        public string Motivo()
        {
            var m = Texto("motivo");
            if (m is null || m.Length < 5) { throw new ArgumentException("Falta 'motivo' (minimo 5 caracteres): explica por que haces el cambio."); }
            return m;
        }
    }
}
