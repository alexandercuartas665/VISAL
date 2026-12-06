using System.Text.Json;
using Visal.Domain.Entities;

namespace Visal.Domain.Urgencias;

/// <summary>Color del triaje abreviado del Desastre (cierre de la Ola 8, 8G, D39 parcial).</summary>
public enum ColorAbreviado { Rojo = 0, Amarillo = 1, Verde = 2, Negro = 3 }

/// <summary>
/// Capa 8 cierre de la Ola 8, 8G (D39 parcial, Q-C-5 a / Q-C-6): triaje abreviado por colores durante el Desastre. El
/// color manda en la UI; el nivel mapeado (rojo 1, amarillo 3, verde 4, negro 5) solo ordena la cola. El color vive en
/// <c>Triaje.RespuestasJson</c> ({"abreviado":{"color","codigoDesastreId","nota"}}), sin esquema. V1: toda exclusion
/// del negro se decide por el color leido aqui, nunca por TiempoObjetivoMin = 0 (el nivel 1 tambien vale 0).
/// </summary>
public static class TriajeAbreviado
{
    public const string Clave = "abreviado";
    public const int NotaMax = 500;

    /// <summary>Niveles del protocolo que el mapeo necesita (Q-8G-1 a); el negro (5) puede faltar.</summary>
    public static readonly int[] NivelesRequeridos = [1, 3, 4];

    public static readonly ColorAbreviado[] Colores = [ColorAbreviado.Rojo, ColorAbreviado.Amarillo, ColorAbreviado.Verde, ColorAbreviado.Negro];

    public static int Nivel(ColorAbreviado c) => c switch
    {
        ColorAbreviado.Rojo => 1,
        ColorAbreviado.Amarillo => 3,
        ColorAbreviado.Verde => 4,
        ColorAbreviado.Negro => 5,
        _ => throw new ArgumentOutOfRangeException(nameof(c)),
    };

    /// <summary>Etiqueta en mayusculas (tablero, Lista, alerta).</summary>
    public static string Etiqueta(ColorAbreviado c) => c switch
    {
        ColorAbreviado.Rojo => "ROJO",
        ColorAbreviado.Amarillo => "AMARILLO",
        ColorAbreviado.Verde => "VERDE",
        ColorAbreviado.Negro => "NEGRO",
        _ => c.ToString().ToUpperInvariant(),
    };

    /// <summary>Color de pantalla fijo (no el del nivel del protocolo).</summary>
    public static string Hex(ColorAbreviado c) => c switch
    {
        ColorAbreviado.Rojo => "#dc2626",
        ColorAbreviado.Amarillo => "#ca8a04",
        ColorAbreviado.Verde => "#16a34a",
        ColorAbreviado.Negro => "#111827",
        _ => "#6b7280",
    };

    /// <summary>Texto guardado en RespuestasJson ("rojo", "amarillo", ...).</summary>
    public static string Codigo(ColorAbreviado c) => c.ToString().ToLowerInvariant();

    /// <summary>Color si el triaje es abreviado y su RespuestasJson lo trae; null si no (o json invalido).</summary>
    public static ColorAbreviado? Leer(TriajeTipo tipo, string? respuestasJson)
    {
        if (tipo != TriajeTipo.Abreviado || string.IsNullOrWhiteSpace(respuestasJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(respuestasJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty(Clave, out var a) || a.ValueKind != JsonValueKind.Object
                || !a.TryGetProperty("color", out var c) || c.ValueKind != JsonValueKind.String) return null;
            var texto = c.GetString()?.Trim().ToLowerInvariant();
            foreach (var color in Colores) if (Codigo(color) == texto) return color;   // solo el nombre, nunca un numero
            return null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>true si el triaje es un abreviado NEGRO (sin tiempo objetivo: V1).</summary>
    public static bool EsNegro(TriajeTipo tipo, string? respuestasJson) => Leer(tipo, respuestasJson) == ColorAbreviado.Negro;

    /// <summary>RespuestasJson del abreviado (V6: solo color, codigoDesastreId y nota).</summary>
    public static string Respuestas(ColorAbreviado c, Guid codigoDesastreId, string? nota) =>
        JsonSerializer.Serialize(new Dictionary<string, object>
        {
            [Clave] = nota is null
                ? new Dictionary<string, string> { ["color"] = Codigo(c), ["codigoDesastreId"] = codigoDesastreId.ToString() }
                : new Dictionary<string, string> { ["color"] = Codigo(c), ["codigoDesastreId"] = codigoDesastreId.ToString(), ["nota"] = nota },
        });
}
