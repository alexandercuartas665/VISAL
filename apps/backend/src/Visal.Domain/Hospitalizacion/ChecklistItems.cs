using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Visal.Domain.Entities;

namespace Visal.Domain.Hospitalizacion;

/// <param name="Automatico">Campo del egreso que marca el item solo; null = lo marca una persona.</param>
public sealed record ChecklistItem(string Clave, string Etiqueta, bool Obligatorio, string? Automatico = null);

/// <summary>
/// Lista de egreso (Capa 9 doc 3 seccion 10.2) y lista por tipo de limpieza. Mismo esquema de item:
/// {"clave","etiqueta","obligatorio","automatico"}. Puro.
/// </summary>
public static partial class ChecklistItems
{
    public const int EtiquetaMax = 200;

    /// <summary>Campos que marcan un item solos. Clave = valor guardado, valor = nombre para la pantalla.</summary>
    public static readonly IReadOnlyDictionary<string, string> Automaticos = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["EpicrisisDocumentoId"] = "Epicrisis del episodio",
        ["HistoriaClinica.Estado"] = "Historia de ingreso cerrada",
        ["ConciliacionMedicamentosConfirmada"] = "Conciliacion de medicamentos",
        ["CitasControlJson"] = "Citas de control",
        ["EducacionPacienteRegistrada"] = "Educacion al paciente",
        ["DispositivosRetirados"] = "Dispositivos retirados",
        ["DocumentosEntregadosJson"] = "Documentos entregados",
    };

    private static readonly JsonSerializerOptions Opciones = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>null si el JSON no es una lista de items.</summary>
    public static List<ChecklistItem>? Leer(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<List<ChecklistItem>>(json, Opciones) is { } l && !l.Contains(null!) ? l : null; }
        catch (JsonException) { return null; }
    }

    public static string Escribir(IEnumerable<ChecklistItem> items) => JsonSerializer.Serialize(items, Opciones);

    public static IReadOnlyList<string> ValidarEgreso(string? json)
    {
        if (Leer(json) is not { } items) return ["La lista de egreso no tiene un formato valido."];
        return items.Count == 0 ? ["La lista de egreso debe tener al menos un item."] : Validar(items, permiteAutomatico: true);
    }

    /// <summary>{"Rutinaria":[items],...}; las claves son los tipos de limpieza. null o vacio = sin listas.</summary>
    public static IReadOnlyList<string> ValidarLimpieza(string? json)
    {
        if (LeerLimpieza(json) is not { } mapa) return ["Las listas de limpieza no tienen un formato valido."];
        return mapa.SelectMany(x => Validar(x.Value, permiteAutomatico: false)).Distinct().ToList();
    }

    /// <summary>null si el JSON no es valido; vacio si no hay listas.</summary>
    public static Dictionary<TareaLimpiezaTipo, List<ChecklistItem>>? LeerLimpieza(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            var mapa = new Dictionary<TareaLimpiezaTipo, List<ChecklistItem>>();
            foreach (var (clave, items) in JsonSerializer.Deserialize<Dictionary<string, List<ChecklistItem>>>(json, Opciones) ?? [])
            {
                if (!Enum.GetNames<TareaLimpiezaTipo>().Contains(clave) || items is null || items.Contains(null!)) return null;
                mapa[Enum.Parse<TareaLimpiezaTipo>(clave)] = items;
            }
            return mapa;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Los tipos sin items no se guardan; sin ninguno devuelve null.</summary>
    public static string? EscribirLimpieza(IReadOnlyDictionary<TareaLimpiezaTipo, List<ChecklistItem>> mapa)
    {
        var con = mapa.Where(x => x.Value.Count > 0).ToDictionary(x => x.Key.ToString(), x => x.Value);
        return con.Count == 0 ? null : JsonSerializer.Serialize(con, Opciones);
    }

    private static List<string> Validar(List<ChecklistItem> items, bool permiteAutomatico)
    {
        var errores = new List<string>();
        foreach (var i in items)
        {
            if (string.IsNullOrWhiteSpace(i.Clave) || !ClaveValida().IsMatch(i.Clave))
                errores.Add($"La clave \"{i.Clave}\" no es valida: usa minusculas, numeros y guion bajo (maximo 40).");
            if (string.IsNullOrWhiteSpace(i.Etiqueta) || i.Etiqueta.Length > EtiquetaMax)
                errores.Add($"El item \"{i.Clave}\" necesita un texto de maximo {EtiquetaMax} caracteres.");
            if (i.Automatico is not null && (!permiteAutomatico || !Automaticos.ContainsKey(i.Automatico)))
                errores.Add($"El item \"{i.Clave}\" apunta a un campo automatico que no existe.");
        }
        errores.AddRange(items.GroupBy(i => i.Clave, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"La clave \"{g.Key}\" esta repetida."));
        return errores;
    }

    [GeneratedRegex("^[a-z0-9_]{1,40}$")]
    private static partial Regex ClaveValida();
}
