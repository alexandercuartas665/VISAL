using System.Globalization;
using Visal.Application.Urgencias;

namespace Visal.SuperAdmin.Components.Urgencias;

/// <summary>
/// Capa 8 Ola 7B (K3, K4): textos del tab Indicadores. Solo formatea lo que trae el DTO (valor, n, umbral, semaforo);
/// ninguna regla de calculo ni de color vive aqui. "sin datos" (n = 0) y "sin umbral configurado" son textos distintos.
/// </summary>
public static class UrgenciasKpiUi
{
    public static string Semaforo(KpiSemaforo s) => s switch
    {
        KpiSemaforo.SinDatos => "sin datos",
        KpiSemaforo.SinUmbral => "sin umbral configurado",
        KpiSemaforo.Cumple => "en objetivo",
        KpiSemaforo.Atencion => "atencion",
        KpiSemaforo.Alerta => "alerta",
        _ => s.ToString(),
    };

    public static string Clase(KpiSemaforo s) => s switch
    {
        KpiSemaforo.Cumple => "urg-kpi-ok",
        KpiSemaforo.Atencion => "urg-kpi-at",
        KpiSemaforo.Alerta => "urg-kpi-al",
        _ => "urg-kpi-neutro",
    };

    public static string Num(decimal? v, string unidad = "") =>
        v is decimal d ? d.ToString("0.#", CultureInfo.InvariantCulture) + unidad : "sin datos";

    public static string Umbral(KpiUmbralDto? u, string unidad = "") =>
        u is null ? "sin umbral configurado" : $"objetivo {Num(u.Objetivo, unidad)} / alerta {Num(u.Alerta, unidad)}";

    public static string N(int n, bool muestraPequena) => $"n = {n}" + (muestraPequena ? " (muestra pequena)" : "");

    public static string Sentido(KpiSentido s) => s == KpiSentido.MenorEsMejor ? "menor es mejor" : "mayor es mejor";

    public static string Desde(string desde) =>
        string.Equals(desde, UrgenciasKpiService.DesdeLlegada, StringComparison.Ordinal) ? "llegada (puerta)" : "activacion del codigo";

    /// <summary>Minutos como "N min" o "H h MM min" desde 60.</summary>
    public static string Minutos(decimal? v)
    {
        if (v is not decimal m) { return "sin datos"; }
        if (m < 60) { return Num(m, " min"); }
        var t = (int)Math.Round(m, MidpointRounding.AwayFromZero);
        return $"{t / 60} h {t % 60:00} min";
    }
}
