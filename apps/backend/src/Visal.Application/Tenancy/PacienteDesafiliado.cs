using System.Text.Json;

namespace Visal.Application.Tenancy;

/// <summary>
/// IMP-127: regla unica de "paciente desafiliado". El dato vive en los campos propios de la ficha
/// (Paciente.CamposDinamicosJson), no en una columna. Es solo un aviso: no bloquea ninguna operacion.
/// </summary>
public static class PacienteDesafiliado
{
    public const string CampoMarca = "paciente_desafiliado";
    public const string CampoFecha = "fecha_desafiliacion";

    /// <summary>true si la casilla esta marcada. Un JSON vacio o invalido cuenta como no marcada.</summary>
    public static bool Es(string? camposDinamicosJson)
    {
        // Atajo: casi ningun paciente trae la marca, y la lista recorre miles de filas.
        if (camposDinamicosJson is null || !camposDinamicosJson.Contains(CampoMarca, StringComparison.Ordinal)) { return false; }
        try
        {
            using var doc = JsonDocument.Parse(camposDinamicosJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty(CampoMarca, out var v)
                && v.ValueKind == JsonValueKind.String
                && EsMarca(v.GetString());
        }
        catch (JsonException) { return false; }
    }

    /// <summary>Igual que <see cref="Es(string?)"/> sobre los valores que se estan editando en la ficha.</summary>
    public static bool Es(IReadOnlyDictionary<string, string> valores) =>
        valores.TryGetValue(CampoMarca, out var v) && EsMarca(v);

    private static bool EsMarca(string? v) => string.Equals(v, "true", StringComparison.OrdinalIgnoreCase);
}
