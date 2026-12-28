using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Application.Tenancy.Forms;

namespace Visal.Application.Revision.Ia;

/// <summary>
/// IMP-153: limpia los valores de una historia antes de enviarlos al auditor IA. Quita solo las claves que
/// escribio el PRELLENADO del formato en un campo que el formato ya no tiene (caso PP-FO-85_F: "fecha_atencin"
/// con la fecha de apertura). El profesional no las ve ni las puede corregir, y el agente las tomaba por la fecha
/// del encabezado. Lo demas sigue llegando igual: campos del formato, encabezado ("hdr:"), tablas ("tbl:"),
/// espejos internos ("__") y lo escrito con una version anterior del formato. No cambia lo guardado.
/// </summary>
public static class ValoresParaAgente
{
    private static readonly JsonSerializerOptions Opts = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Sin nada que quitar (o sin formato legible) devuelve el mismo texto recibido.</summary>
    public static string? Limpiar(string? valoresJson, string? schemaJson, string? prefillRoutesJson)
    {
        if (string.IsNullOrWhiteSpace(valoresJson)) { return valoresJson; }

        var campos = new HashSet<string>(StringComparer.Ordinal);
        Nombres(FormSchema.FromJson(schemaJson).Children, campos);
        if (campos.Count == 0) { return valoresJson; }

        var sobrantes = PrefillRouteSet.FromJson(prefillRoutesJson).Routes
            .SelectMany(r => r.Mappings)
            .Select(m => m.Target)
            .Where(t => !string.IsNullOrWhiteSpace(t) && !t.Contains(':') && !campos.Contains(t))
            .ToHashSet(StringComparer.Ordinal);
        if (sobrantes.Count == 0) { return valoresJson; }

        try
        {
            if (JsonNode.Parse(valoresJson) is not JsonObject valores) { return valoresJson; }
            var quitadas = sobrantes.Count(valores.Remove);
            return quitadas == 0 ? valoresJson : valores.ToJsonString(Opts);
        }
        catch (JsonException) { return valoresJson; }
    }

    private static void Nombres(IEnumerable<FormNode>? nodos, HashSet<string> campos)
    {
        foreach (var n in nodos ?? [])
        {
            if (!string.IsNullOrWhiteSpace(n.Name)) { campos.Add(n.Name); }
            Nombres(n.Children, campos);
        }
    }
}
