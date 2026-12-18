using System.Text.Json;
using System.Text.Json.Serialization;

namespace Visal.Domain.Hospitalizacion;

/// <summary>Item de la lista de egreso congelado en el egreso: el de la version mas su estado.</summary>
/// <param name="Por">Nombre de quien lo marco (los automaticos no lo llevan).</param>
public sealed record ChecklistEgresoItem(string Clave, string Etiqueta, bool Obligatorio, string? Automatico = null,
    bool Cumplido = false, DateTimeOffset? En = null, string? Por = null, string? Nota = null);

/// <summary>Lo que marca solos los items automaticos (Capa 9 doc 3 seccion 10.2).</summary>
public sealed record EgresoHechos(bool Epicrisis = false, bool HcCerrada = false, bool Conciliacion = false, bool Citas = false,
    bool Educacion = false, bool Dispositivos = false, bool Documentos = false);

/// <summary>
/// Lista de egreso de un episodio (Capa 9 doc 3 secciones 7 y 10.2): se congela de la version activa al registrar el alta
/// medica; los items automaticos se evaluan contra el egreso, los demas los marca una persona. Puro.
/// </summary>
public static class EgresoChecklist
{
    private static readonly JsonSerializerOptions Opciones = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static List<ChecklistEgresoItem> Congelar(IEnumerable<ChecklistItem> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(i => new ChecklistEgresoItem(i.Clave, i.Etiqueta, i.Obligatorio, i.Automatico)).ToList();
    }

    /// <summary>Vacia si no hay lista o el JSON no se puede leer.</summary>
    public static List<ChecklistEgresoItem> Leer(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<ChecklistEgresoItem>>(json, Opciones)?.Where(i => i is not null).ToList() ?? []; }
        catch (JsonException) { return []; }
    }

    public static string Escribir(IEnumerable<ChecklistEgresoItem> items) => JsonSerializer.Serialize(items, Opciones);

    public static bool CumplidoAutomatico(string automatico, EgresoHechos h)
    {
        ArgumentNullException.ThrowIfNull(h);
        return automatico switch
        {
            "EpicrisisDocumentoId" => h.Epicrisis,
            "HistoriaClinica.Estado" => h.HcCerrada,
            "ConciliacionMedicamentosConfirmada" => h.Conciliacion,
            "CitasControlJson" => h.Citas,
            "EducacionPacienteRegistrada" => h.Educacion,
            "DispositivosRetirados" => h.Dispositivos,
            "DocumentosEntregadosJson" => h.Documentos,
            _ => false,
        };
    }

    /// <summary>Los automaticos que se marcan con una casilla del egreso (no con un documento ni una tabla).</summary>
    public static bool SeMarcaAMano(ChecklistEgresoItem item) =>
        item.Automatico is null or "EducacionPacienteRegistrada" or "DispositivosRetirados";

    public static List<ChecklistEgresoItem> Evaluar(IEnumerable<ChecklistEgresoItem> items, EgresoHechos h)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Select(i => i.Automatico is { } a ? i with { Cumplido = CumplidoAutomatico(a, h) } : i).ToList();
    }

    /// <summary>Etiquetas de los obligatorios sin cumplir, en el orden de la lista.</summary>
    public static IReadOnlyList<string> Faltantes(IEnumerable<ChecklistEgresoItem> evaluados) =>
        evaluados.Where(i => i.Obligatorio && !i.Cumplido).Select(i => i.Etiqueta).ToList();
}
