using System.Text.Json;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Domain.Urgencias;

/// <summary>
/// Capa 8 doc 3 seccion 9: validador puro de <see cref="UrgenciasPolicy"/>. Rechaza PermitirProtocoloNoAprobado junto
/// con HabilitadoProduccion; HabilitadoProduccion con Estado menor que Aprobado; umbrales de saturacion fuera de orden
/// (ajuste 2C); y un KpiUmbralesJson que no sea un objeto cuyas claves tengan "objetivo" y "alerta" numericos. La regla
/// "produccion exige protocolo Activo aprobado en la sede" necesita BD y vive en UrgenciasPolicyService.
/// Mensajes en espanol para la UI.
/// </summary>
public static class UrgenciasPolicyValidator
{
    public static IReadOnlyList<string> Validar(UrgenciasPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var errores = new List<string>();
        if (policy.PermitirProtocoloNoAprobado && policy.HabilitadoProduccion)
        {
            errores.Add("No se puede habilitar produccion y a la vez permitir protocolos no aprobados.");
        }
        if (policy.HabilitadoProduccion && policy.Estado < ProtocoloEstado.Aprobado)
        {
            errores.Add("Para habilitar produccion la politica debe estar aprobada.");
        }
        var umbrales = ValidarUmbralesSaturacion(policy.SaturacionAmarillaPct, policy.SaturacionRojaPct, policy.SaturacionNegraPct);
        if (umbrales is not null) { errores.Add(umbrales); }
        errores.AddRange(ValidarKpiUmbrales(policy.KpiUmbralesJson));
        return errores;
    }

    /// <summary>
    /// Ajuste 2C (doc 3 seccion 9, H-2B-1; wireframe C3): 0 &lt; amarilla &lt; roja &lt; negra &lt;= 100. Null = valido.
    /// </summary>
    public static string? ValidarUmbralesSaturacion(decimal amarillaPct, decimal rojaPct, decimal negraPct) =>
        0 < amarillaPct && amarillaPct < rojaPct && rojaPct < negraPct && negraPct <= 100
            ? null
            : "Los umbrales de saturacion deben cumplir 0 < Amarilla < Roja < Negra <= 100 (en porcentaje).";

    /// <summary>Errores de KpiUmbralesJson: {"indicador":{"objetivo":n,"alerta":n}, ...}. Vacio = valido.</summary>
    public static IReadOnlyList<string> ValidarKpiUmbrales(string? json)
    {
        var errores = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) { return errores; }
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return ["Los umbrales de indicadores no son un JSON valido."]; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ["Los umbrales de indicadores deben ser un objeto {\"indicador\": {\"objetivo\": n, \"alerta\": n}}."];
            }
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object
                    || !Numero(p.Value, "objetivo") || !Numero(p.Value, "alerta"))
                {
                    errores.Add($"El indicador \"{p.Name}\" debe tener \"objetivo\" y \"alerta\" numericos.");
                }
            }
        }
        return errores;
    }

    private static bool Numero(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number;
}
