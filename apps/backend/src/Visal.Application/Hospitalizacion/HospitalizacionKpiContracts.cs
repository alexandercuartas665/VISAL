using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Application.Urgencias;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 7 (doc 4 seccion 3, `2.` seccion 15): indicadores de camas de una sede o unidad y export CSV de la Lista y de
/// la Limpieza. Solo lectura sobre sellos ya guardados (SolicitadaEn, CamaAsignadaEn, FechaInicio, SalidaFisicaEn,
/// TerminadaEn, VenceEn, RespondidaEn, CerradoEn, ubicaciones); nunca UpdatedAt. Umbrales desde
/// <c>HospitalizacionPolicy.KpiUmbralesJson</c> de la sede (clave ausente = sin umbral, nunca un default en C#).
/// </summary>
public interface IHospitalizacionKpiService
{
    /// <summary>
    /// Indicadores de la sede (o de una unidad) entre <paramref name="desde"/> y <paramref name="hasta"/>, dias de Colombia
    /// inclusive (maximo 93). Requiere hospitalizacion.kpis. Cache 60 s por tenant + sede + unidad + rango.
    /// </summary>
    Task<HospitalizacionKpiResumenDto> GetResumenAsync(Guid sucursalId, Guid? unidadLocationId, DateOnly desde, DateOnly hasta,
        HospitalizacionPermisos permisos, bool refrescar = false, CancellationToken ct = default);

    /// <summary>
    /// CSV de la Lista con sus filtros (primera linea = encabezado; el BOM lo escribe quien entrega el archivo). Requiere
    /// hospitalizacion; nombre y documento solo con permiso para verlos. Deja la fila de Exportacion de la Capa 20.
    /// </summary>
    IAsyncEnumerable<string> ExportarEpisodiosCsvAsync(HospitalizacionFiltro filtro, HospitalizacionPermisos permisos, CancellationToken ct = default);

    /// <summary>CSV de las tareas de limpieza pedidas en el rango (sin paciente). Requiere hospitalizacion.limpieza o verificar.</summary>
    IAsyncEnumerable<string> ExportarLimpiezaCsvAsync(Guid sucursalId, Guid? unidadLocationId, DateOnly desde, DateOnly hasta,
        HospitalizacionPermisos permisos, CancellationToken ct = default);
}

/// <summary>
/// Fila de la tabla de indicadores. <paramref name="Valor"/> es el texto de pantalla; <paramref name="ValorNumerico"/> el
/// que se compara con el umbral. <paramref name="DenominadorN"/> = n del calculo (0 = sin datos).
/// </summary>
public sealed record KpiFilaDto(string Clave, string Indicador, string Valor, decimal? ValorNumerico, string Unidad, string? UmbralObjetivo,
    string? UmbralAlerta, string Denominador, int DenominadorN, KpiSemaforo Semaforo, string? Nota = null);

public sealed record HospitalizacionKpiResumenDto(Guid SucursalId, Guid? UnidadLocationId, string Alcance, DateOnly Desde, DateOnly Hasta,
    DateTimeOffset CalculadoEn, IReadOnlyList<KpiFilaDto> Operativos, IReadOnlyList<KpiFilaDto> Nuevos, IReadOnlyList<KpiFilaDto> Clinicos,
    string AvisoUsoEtico);

/// <summary>
/// Color de un indicador contra su umbral. Puro. El umbral es un numero ("objetivo"/"alerta") o un rango
/// ("objetivoMin"/"objetivoMax", "alertaMin"/"alertaMax"); el sentido (menor o mayor es mejor) es semantica del indicador.
/// Rango: cumple dentro de [objetivoMin, objetivoMax]; alerta por debajo de alertaMin o por encima de alertaMax. Una alerta
/// suelta se lee contra el objetivo (alerta 120 con objetivo 60 = "por encima de 120"; alerta 7 con objetivo 3 - 5 = "por
/// encima de 7"); el sentido del indicador solo decide cuando el umbral no lo dice.
/// </summary>
public static class HospitalizacionKpiSemaforo
{
    public static KpiSemaforo De(decimal? valor, int n, string? umbralesJson, string clave, KpiSentido sentido)
    {
        if (valor is not decimal v || n == 0) return KpiSemaforo.SinDatos;
        if (Objeto(umbralesJson)?[clave] is not JsonObject u) return KpiSemaforo.SinUmbral;
        var (obj, objMin, objMax) = (Num(u["objetivo"]), Num(u["objetivoMin"]), Num(u["objetivoMax"]));
        var (ale, aleMin, aleMax) = (Num(u["alerta"]), Num(u["alertaMin"]), Num(u["alertaMax"]));
        if (obj is null && objMin is null && objMax is null && ale is null && aleMin is null && aleMax is null) return KpiSemaforo.SinUmbral;

        var menor = sentido == KpiSentido.MenorEsMejor;
        if (ale is decimal suelta)
        {
            if (obj is decimal o1 && suelta != o1) menor = suelta > o1;
            else if (objMax is decimal omax1 && suelta >= omax1) menor = true;
            else if (objMin is decimal omin1 && suelta <= omin1) menor = false;
        }
        var alerta = ale is decimal a
            ? (menor ? v > a : v < a)
            : (aleMin is decimal amin && v < amin) || (aleMax is decimal amax && v > amax);
        if (alerta) return KpiSemaforo.Alerta;
        var cumple = obj is decimal o
            ? (menor ? v <= o : v >= o)
            : (objMin is not decimal omin || v >= omin) && (objMax is not decimal omax || v <= omax);
        return cumple ? KpiSemaforo.Cumple : KpiSemaforo.Atencion;
    }

    private static decimal? Num(JsonNode? n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? decimal.Parse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture) : null;

    private static JsonObject? Objeto(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonNode.Parse(json) as JsonObject; }
        catch (JsonException) { return null; }
    }
}
