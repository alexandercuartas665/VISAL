using System.Globalization;
using System.Text.Json;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 4A: lectura de DefinicionJson (doc 3 seccion 2.1) para lo que el motor no devuelve: nombre, color,
/// tiempo objetivo y cadencia de CUALQUIER nivel (override, tablero C17) y el mapa de signos (doc 5 Ola 4). Tolerante:
/// una definicion rota devuelve listas vacias (el motor y el validador ya la rechazan al guardar el protocolo).
/// </summary>
internal static class ProtocoloDefinicion
{
    internal sealed record Nivel(int Numero, string? Nombre, string? Color, int TiempoObjetivoMin, int ReevaluacionCadaMin, string? Circuito);

    /// <summary>Nombres estandar del doc 3 seccion 4 cuando el protocolo no trae mapaSignos.</summary>
    internal static readonly IReadOnlyDictionary<string, SignoVitalTipo> MapaEstandar = new Dictionary<string, SignoVitalTipo>(StringComparer.OrdinalIgnoreCase)
    {
        ["fc"] = SignoVitalTipo.FrecuenciaCardiaca,
        ["fr"] = SignoVitalTipo.FrecuenciaRespiratoria,
        ["pas"] = SignoVitalTipo.PresionSistolica,
        ["pad"] = SignoVitalTipo.PresionDiastolica,
        ["pam"] = SignoVitalTipo.PresionArterialMedia,
        ["spo2"] = SignoVitalTipo.SpO2,
        ["temp"] = SignoVitalTipo.Temperatura,
        ["dolor_eva"] = SignoVitalTipo.DolorEva,
        ["glasgow"] = SignoVitalTipo.Glasgow,
        ["glucometria"] = SignoVitalTipo.Glucometria,
        ["peso"] = SignoVitalTipo.Peso,
        ["talla"] = SignoVitalTipo.Talla,
    };

    /// <summary>Unidad por tipo (C11). Otro no tiene unidad: no se registra suelto ni se extrae.</summary>
    internal static string? Unidad(SignoVitalTipo t) => t switch
    {
        SignoVitalTipo.FrecuenciaCardiaca => "lpm",
        SignoVitalTipo.FrecuenciaRespiratoria => "rpm",
        SignoVitalTipo.PresionSistolica or SignoVitalTipo.PresionDiastolica or SignoVitalTipo.PresionArterialMedia => "mmHg",
        SignoVitalTipo.SpO2 => "%",
        SignoVitalTipo.Temperatura => "C",
        SignoVitalTipo.DolorEva => "EVA",
        SignoVitalTipo.Glasgow => "pts",
        SignoVitalTipo.Glucometria => "mg/dL",
        SignoVitalTipo.Peso => "kg",
        SignoVitalTipo.Talla => "cm",
        _ => null,
    };

    internal static IReadOnlyList<Nivel> Niveles(string? definicionJson)
    {
        var r = new List<Nivel>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(definicionJson) ? "{}" : definicionJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("niveles", out var niveles)
                || niveles.ValueKind != JsonValueKind.Array) return r;
            foreach (var n in niveles.EnumerateArray())
            {
                if (n.ValueKind != JsonValueKind.Object || Entero(n, "nivel") is not int num) continue;
                r.Add(new Nivel(num, Texto(n, "nombre"), Texto(n, "color"), Entero(n, "tiempoObjetivoMin") ?? 0,
                    Entero(n, "reevaluacionCadaMin") ?? 0, Texto(n, "circuito")));
            }
        }
        catch (JsonException) { }
        return r;
    }

    internal static Nivel? NivelDe(string? definicionJson, int numero) => Niveles(definicionJson).FirstOrDefault(n => n.Numero == numero);

    /// <summary>mapaSignos del protocolo (name -> SignoVitalTipo por nombre o numero) o el estandar.</summary>
    internal static IReadOnlyDictionary<string, SignoVitalTipo> MapaSignos(string? definicionJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(definicionJson) ? "{}" : definicionJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("mapaSignos", out var mapa)
                && mapa.ValueKind == JsonValueKind.Object)
            {
                var r = new Dictionary<string, SignoVitalTipo>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in mapa.EnumerateObject())
                {
                    var v = p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString(),
                        JsonValueKind.Number => p.Value.GetRawText(),
                        _ => null,
                    };
                    if (v is not null && Enum.TryParse<SignoVitalTipo>(v, true, out var t) && Enum.IsDefined(t) && t != SignoVitalTipo.Otro)
                        r[p.Name] = t;
                }
                if (r.Count > 0) return r;
            }
        }
        catch (JsonException) { }
        return MapaEstandar;
    }

    /// <summary>Signos presentes y numericos (&gt;= 0) en las respuestas, segun el mapa. Un valor no numerico se omite.</summary>
    internal static IReadOnlyList<(SignoVitalTipo Tipo, decimal Valor)> ExtraerSignos(string? definicionJson, string respuestasJson)
    {
        var mapa = MapaSignos(definicionJson);
        var r = new List<(SignoVitalTipo, decimal)>();
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(respuestasJson) ? "{}" : respuestasJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return r;
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (!mapa.TryGetValue(p.Name, out var tipo) || r.Any(x => x.Item1 == tipo)) continue;
                if (Numero(p.Value) is decimal v && v >= 0) r.Add((tipo, decimal.Round(v, 2)));
            }
        }
        catch (JsonException) { }
        return r;
    }

    internal static decimal? Numero(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
        if (v.ValueKind != JsonValueKind.String) return null;
        var s = (v.GetString() ?? "").Trim().Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var x) ? x : null;
    }

    private static int? Entero(JsonElement o, string prop)
    {
        if (!o.TryGetProperty(prop, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
        return v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var j) ? j : null;
    }

    private static string? Texto(JsonElement o, string prop) =>
        o.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
