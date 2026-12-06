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
        errores.AddRange(ValidarHospitalesDesvio(policy.HospitalesDesvioJson));
        return errores;
    }

    public const int HospitalesDesvioMax = 10;
    public const int HospitalDesvioMaxLength = 150;

    /// <summary>
    /// Ola 8B-2 (U10, N7): lista JSON de nombres de hospital: maximo 10, sin vacios ni repetidos (sin distinguir mayusculas),
    /// maximo 150 caracteres cada uno y sin numeros de telefono (7 o mas digitos). null o vacio = valido (sin lista).
    /// </summary>
    public static IReadOnlyList<string> ValidarHospitalesDesvio(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        List<string?>? lista;
        try { lista = JsonSerializer.Deserialize<List<string?>>(json); }
        catch (JsonException) { return ["La lista de hospitales de desvio debe ser una lista de nombres."]; }
        if (lista is null) { return []; }
        var errores = new List<string>();
        if (lista.Count > HospitalesDesvioMax) { errores.Add($"Registra maximo {HospitalesDesvioMax} hospitales de desvio."); }
        if (lista.Any(h => string.IsNullOrWhiteSpace(h))) { errores.Add("Los hospitales de desvio no pueden tener nombres vacios."); }
        var nombres = lista.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h!.Trim()).ToList();
        if (nombres.Count != nombres.Distinct(StringComparer.OrdinalIgnoreCase).Count()) { errores.Add("Hay hospitales de desvio repetidos."); }
        if (nombres.Any(h => h.Length > HospitalDesvioMaxLength))
        {
            errores.Add($"Cada hospital de desvio admite maximo {HospitalDesvioMaxLength} caracteres.");
        }
        if (nombres.Any(h => h.Count(char.IsDigit) >= 7))
        {
            errores.Add("Los hospitales de desvio llevan solo el nombre, sin telefonos.");
        }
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
