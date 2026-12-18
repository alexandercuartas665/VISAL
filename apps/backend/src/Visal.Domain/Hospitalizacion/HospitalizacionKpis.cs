using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Visal.Domain.Hospitalizacion;

public sealed record HospitalizacionKpi(string Clave, string Nombre, string Unidad);

/// <summary>
/// Indicadores de Hospitalizacion (Capa 9 doc 4 seccion 3) y su umbral en <c>HospitalizacionPolicy.KpiUmbralesJson</c>.
/// En pantalla un umbral es un numero ("60") o un rango ("75 - 90"); en el JSON, "objetivo" u "objetivoMin"/"objetivoMax"
/// (igual con "alerta"). Puro.
/// </summary>
public static class HospitalizacionKpis
{
    public static readonly IReadOnlyList<HospitalizacionKpi> Todos =
    [
        new("ocupacionP75Pct", "Ocupacion (p75)", "%"),
        new("giroCamaMes", "Giro cama", "egresos por cama al mes"),
        new("estanciaSobreHistoricoPct", "Estancia sobre el historico del servicio", "%"),
        new("limpiezaP75Min", "Limpieza (p75)", "min"),
        new("solicitudesSinCama", "Solicitudes sin cama mas de 2 h", "solicitudes"),
        new("reingreso30dPct", "Reingreso antes de 30 dias", "%"),
        new("solicitudCamaP75Min", "Solicitud a cama (p75)", "min"),
        new("interconsultasATiempoPct", "Interconsultas a tiempo", "%"),
        new("altasAntes12Pct", "Altas antes de las 12:00", "%"),
        new("discrepanciasTurno", "Discrepancias del conteo por turno", "camas"),
    ];

    /// <summary>Umbral como lo muestra la pantalla; vacio si no esta configurado.</summary>
    /// <param name="que">"objetivo" o "alerta".</param>
    public static string Texto(string? json, string clave, string que)
    {
        if (Objeto(json)?[clave] is not JsonObject kpi) return "";
        if (Numero(kpi[que]) is { } unico) return unico;
        var (min, max) = (Numero(kpi[que + "Min"]), Numero(kpi[que + "Max"]));
        return min is null ? max ?? "" : max is null ? min : $"{min} - {max}";
    }

    /// <summary>
    /// Reemplaza en <paramref name="json"/> los umbrales de <paramref name="filas"/>; conserva las claves que no conoce. Una
    /// fila sin objetivo ni alerta se quita. Devuelve el error en espanol si un texto no se entiende.
    /// </summary>
    public static (string Json, string? Error) Aplicar(string? json, IEnumerable<(string Clave, string? Objetivo, string? Alerta)> filas)
    {
        var raiz = Objeto(json) ?? [];
        foreach (var (clave, objetivo, alerta) in filas)
        {
            var nombre = Todos.FirstOrDefault(k => k.Clave == clave)?.Nombre ?? clave;
            if (string.IsNullOrWhiteSpace(objetivo) && string.IsNullOrWhiteSpace(alerta)) { raiz.Remove(clave); continue; }
            // Un umbral que no se toco se deja tal cual: el texto no distingue un minimo suelto de un valor unico.
            if (objetivo == Texto(json, clave, "objetivo") && alerta == Texto(json, clave, "alerta")) continue;
            var kpi = new JsonObject();
            if (!Poner(kpi, "objetivo", objetivo) || !Poner(kpi, "alerta", alerta))
                return (json ?? "{}", $"El indicador \"{nombre}\" necesita objetivo y alerta: un numero (60) o un rango (75 - 90).");
            raiz[clave] = kpi;
        }
        return (raiz.ToJsonString(), null);
    }

    private static bool Poner(JsonObject kpi, string que, string? texto)
    {
        var partes = (texto ?? "").Split('-', StringSplitOptions.TrimEntries);
        var numeros = partes.Select(Leer).ToList();
        if (numeros.Contains(null) || numeros.Count > 2 || (numeros.Count == 2 && numeros[0] > numeros[1])) return false;
        if (numeros.Count == 1) kpi[que] = numeros[0];
        else (kpi[que + "Min"], kpi[que + "Max"]) = (numeros[0], numeros[1]);
        return true;
    }

    private static decimal? Leer(string texto) =>
        decimal.TryParse(texto.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static string? Numero(JsonNode? nodo) =>
        nodo is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? decimal.Parse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture).ToString("0.##", CultureInfo.InvariantCulture) : null;

    private static JsonObject? Objeto(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
