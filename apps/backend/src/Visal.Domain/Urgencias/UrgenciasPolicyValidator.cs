using System.Text.Json;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Domain.Urgencias;

/// <summary>
/// Capa 8 doc 3 seccion 9: validador puro de <see cref="UrgenciasPolicy"/>. Rechaza PermitirProtocoloNoAprobado junto
/// con HabilitadoProduccion; HabilitadoProduccion con Estado menor que Aprobado; y un KpiUmbralesJson que no sea un
/// objeto cuyas claves tengan "objetivo" y "alerta" numericos. Mensajes en espanol para la UI.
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
        errores.AddRange(ValidarKpiUmbrales(policy.KpiUmbralesJson));
        return errores;
    }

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
