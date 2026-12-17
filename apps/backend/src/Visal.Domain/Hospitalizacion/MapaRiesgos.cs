using System.Text.Json;

namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// De que campos del plan de cuidados salen las marcas de riesgo del mapa. <c>HospitalizacionPolicy.MapaSignosRiesgoJson</c>
/// es {"riesgoCaidas":"campo","riesgoUlceras":"campo"}; sin mapa se usan los campos del formato precargado. Puro.
/// </summary>
public static class MapaRiesgos
{
    public const string CampoCaidas = "riesgo_caidas";
    public const string CampoUlceras = "riesgo_ulceras";
    private const string ClaveCaidas = "riesgoCaidas";
    private const string ClaveUlceras = "riesgoUlceras";

    private static readonly string[] Afirmativos = ["si", "true", "1", "alto", "medio", "x"];

    /// <summary>Riesgos marcados en los valores del plan. Un campo que el formato no trae cuenta como sin riesgo.</summary>
    public static (bool Caidas, bool Ulceras) Leer(string valoresJson, string? mapaJson)
    {
        var valores = Textos(valoresJson);
        var mapa = string.IsNullOrWhiteSpace(mapaJson) ? [] : Textos(mapaJson);
        bool Marcado(string clave, string campo) =>
            valores.TryGetValue(mapa.GetValueOrDefault(clave) ?? campo, out var v) && Afirmativos.Contains(v.Trim(), StringComparer.OrdinalIgnoreCase);
        return (Marcado(ClaveCaidas, CampoCaidas), Marcado(ClaveUlceras, CampoUlceras));
    }

    /// <summary>null si el mapa es valido o no hay; mensaje en espanol si no.</summary>
    public static string? Error(string? mapaJson)
    {
        if (string.IsNullOrWhiteSpace(mapaJson)) return null;
        const string formato = "El mapa de signos de riesgo solo admite riesgoCaidas y riesgoUlceras, cada uno con el campo del plan de cuidados.";
        try
        {
            using var doc = JsonDocument.Parse(mapaJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.EnumerateObject().All(p =>
                p.Name is ClaveCaidas or ClaveUlceras && p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString())) ? null : formato;
        }
        catch (JsonException) { return formato; }
    }

    private static Dictionary<string, string> Textos(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) return [];
        var r = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Value.ValueKind is JsonValueKind.String or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number) r[p.Name] = p.Value.ToString();
        return r;
    }
}
