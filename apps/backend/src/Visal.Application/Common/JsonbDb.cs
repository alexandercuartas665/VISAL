using System.Text.Json;
using System.Text.Json.Nodes;

namespace Visal.Application.Common;

/// <summary>
/// Capa 8 Ola 8B-2 (N8): consultas sobre columnas jsonb desde LINQ, sin texto libre (nunca LIKE). VisalDbContext mapea
/// <see cref="Texto"/> a la funcion de Postgres <c>jsonb_extract_path_text(jsonb, text)</c>: devuelve el valor de la clave
/// de primer nivel como texto, o null si la clave no existe o vale null. El cuerpo C# es la misma regla para el proveedor
/// InMemory de las pruebas.
/// </summary>
public static class JsonbDb
{
    public static string? Texto(string? json, string clave)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o || o[clave] is not JsonNode n) return null;
            return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : n.ToJsonString();
        }
        catch (JsonException) { return null; }
    }
}
