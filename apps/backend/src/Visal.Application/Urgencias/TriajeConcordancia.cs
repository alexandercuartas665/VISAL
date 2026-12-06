using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Application.Tenancy.Forms;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 8E (U12, R3, R5): funciones puras de la concordancia. Kappa ponderado lineal sobre 5 niveles y el recorte por
/// lista blanca de lo que ve el evaluador ciego.
/// </summary>
public static class TriajeConcordancia
{
    public const int Niveles = 5;
    public const string NotaSinDatos = "sin datos";
    public const string NotaIndeterminado = "indeterminado (todas las valoraciones en el mismo nivel)";

    /// <summary>
    /// Kappa ponderado lineal (pesos w = 1 - |i - j| / 4). Filas = nivel original, columnas = nivel ciego. Pares con algun
    /// nivel fuera de 1..5 no entran y se cuentan en FueraDeEscala. Kappa con 2 decimales.
    /// </summary>
    public static KappaResultado KappaPonderadoLineal(IEnumerable<(int Original, int Ciego)> pares)
    {
        ArgumentNullException.ThrowIfNull(pares);
        var m = new int[Niveles, Niveles];
        int n = 0, fuera = 0;
        foreach (var (o, c) in pares)
        {
            if (o is < 1 or > Niveles || c is < 1 or > Niveles) { fuera++; continue; }
            m[o - 1, c - 1]++;
            n++;
        }
        var matriz = Enumerable.Range(0, Niveles)
            .Select(i => (IReadOnlyList<int>)Enumerable.Range(0, Niveles).Select(j => m[i, j]).ToArray()).ToArray();
        if (n == 0) return new KappaResultado(null, 0, fuera, matriz, NotaSinDatos);

        var filas = new double[Niveles];
        var columnas = new double[Niveles];
        double po = 0;
        for (var i = 0; i < Niveles; i++)
        for (var j = 0; j < Niveles; j++)
        {
            filas[i] += m[i, j];
            columnas[j] += m[i, j];
            po += Peso(i, j) * m[i, j];
        }
        po /= n;
        double pe = 0;
        for (var i = 0; i < Niveles; i++)
        for (var j = 0; j < Niveles; j++)
            pe += Peso(i, j) * filas[i] * columnas[j];
        pe /= (double)n * n;
        if (1 - pe < 1e-12) return new KappaResultado(null, n, fuera, matriz, NotaIndeterminado);
        var kappa = Math.Round((decimal)((po - pe) / (1 - pe)), 2, MidpointRounding.AwayFromZero);
        return new KappaResultado(kappa, n, fuera, matriz, null);
    }

    private static double Peso(int i, int j) => 1 - Math.Abs(i - j) / (double)(Niveles - 1);

    /// <summary>
    /// R3 (D-8E): partes de nombre o etiqueta que un campo NO puede tener para viajar al evaluador ciego (identificacion o
    /// nivel). Los formatos sembrados SET/ESI (TRIAJE-ADULTO y TRIAJE-PEDIATRIA) no tienen ninguno; la lista protege los
    /// formatos que el tenant edite.
    /// </summary>
    public static readonly string[] PartesExcluidas =
        ["nivel", "documento", "identificacion", "cedula", "nombre", "paciente", "telefono", "direccion", "correo", "email", "historia"];

    /// <summary>
    /// R3 lista blanca: deja solo los campos del formato (clave = name o "fld:id", como el FormViewer) que no tengan partes
    /// excluidas; quita encabezado, bloques de texto y campos QR. Las respuestas que no esten en la lista no viajan.
    /// </summary>
    public static (string SchemaJson, string RespuestasJson) RecortarCiego(string? schemaJson, string? respuestasJson)
    {
        var schema = FormSchema.FromJson(schemaJson);
        schema.Header = null;
        var claves = new HashSet<string>(StringComparer.Ordinal);
        schema.Children = Podar(schema.Children, claves);

        var salida = new JsonObject();
        if (!string.IsNullOrWhiteSpace(respuestasJson))
        {
            try
            {
                if (JsonNode.Parse(respuestasJson) is JsonObject o)
                {
                    foreach (var kv in o)
                    {
                        if (claves.Contains(kv.Key) && kv.Value is not null) salida[kv.Key] = kv.Value.DeepClone();
                    }
                }
            }
            catch (JsonException) { /* respuestas ilegibles: no viaja nada */ }
        }
        return (schema.ToJson(), salida.ToJsonString());
    }

    private static List<FormNode> Podar(List<FormNode>? nodos, HashSet<string> claves)
    {
        var r = new List<FormNode>();
        foreach (var n in nodos ?? [])
        {
            if (string.Equals(n.Type, "section", StringComparison.OrdinalIgnoreCase))
            {
                if (Excluido(n.Label)) continue;
                n.Children = Podar(n.Children, claves);
                if (n.Children.Count > 0) r.Add(n);
            }
            else if (string.Equals(n.Type, "field", StringComparison.OrdinalIgnoreCase))
            {
                if (Excluido(n.Name) || Excluido(n.Label) || string.Equals(n.FieldType, "qr", StringComparison.OrdinalIgnoreCase)) continue;
                n.DefaultValue = null;
                claves.Add(n.Name ?? $"fld:{n.Id}");
                r.Add(n);
            }
            // "text" y cualquier otro tipo: no viajan.
        }
        return r;
    }

    private static bool Excluido(string? s) =>
        !string.IsNullOrEmpty(s) && PartesExcluidas.Any(p => s.Contains(p, StringComparison.OrdinalIgnoreCase));
}
