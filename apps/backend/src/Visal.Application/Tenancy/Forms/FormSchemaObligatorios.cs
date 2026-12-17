using System.Text.Json;

namespace Visal.Application.Tenancy.Forms;

/// <summary>
/// Campos obligatorios sin diligenciar de un formato, con la misma regla de visibilidad y de vacio que el visor. Los
/// valores llegan como el visor los guarda: un objeto de textos. Puro.
/// </summary>
public static class FormSchemaObligatorios
{
    /// <summary>Etiquetas de lo que falta, en el orden del formato.</summary>
    /// <exception cref="JsonException">Los valores no son un objeto JSON.</exception>
    public static IReadOnlyList<string> Faltantes(string? schemaJson, string valoresJson)
    {
        var faltan = new List<string>();
        Recorrer(FormSchema.FromJson(schemaJson).Children, Valores(valoresJson), faltan);
        return faltan;
    }

    private static void Recorrer(IEnumerable<FormNode> nodos, Dictionary<string, string?> valores, List<string> faltan)
    {
        foreach (var n in nodos)
        {
            if (!VisibleWhenEvaluator.ShouldShow(n.VisibleWhen, valores)) continue;
            if (n.Required && VisibleWhenEvaluator.IsFieldEmpty(n, valores) && !TieneCeldas(n, valores)) faltan.Add(string.IsNullOrWhiteSpace(n.Label) ? n.Name ?? "campo sin nombre" : n.Label);
            Recorrer(n.Children ?? [], valores, faltan);
        }
    }

    /// <summary>El visor muestra una primera fila que no escribe el marcador ":_rows": sus celdas tambien cuentan.</summary>
    private static bool TieneCeldas(FormNode n, Dictionary<string, string?> valores) => n.IsTable
        && valores.Any(kv => kv.Key.StartsWith($"tbl:{n.Id}:", StringComparison.Ordinal) && !kv.Key.EndsWith(":_rows", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(kv.Value));

    private static Dictionary<string, string?> Valores(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Se esperaba un objeto.");
        var r = new Dictionary<string, string?>();
        foreach (var p in doc.RootElement.EnumerateObject()) r[p.Name] = p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString();
        return r;
    }
}
