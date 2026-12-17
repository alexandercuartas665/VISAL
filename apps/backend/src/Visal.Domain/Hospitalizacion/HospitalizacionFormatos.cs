using System.Text.Json;
using Visal.Domain.Entities;

namespace Visal.Domain.Hospitalizacion;

/// <summary>Aprobacion clinica de un formato para una politica (decision 6 del plan).</summary>
/// <param name="Huella">Del contenido aprobado: un formato se puede editar sin cambiarle la version.</param>
public sealed record FormatoAprobado(Guid FormDefinitionId, string Codigo, string? Version, string Huella,
    Guid AprobadoPorUsuarioId, DateTimeOffset AprobadoEn, string? EvidenciaUrl);

/// <summary>Contenido de <c>HospitalizacionPolicy.FormatosAprobadosJson</c>: {"PLAN_CUIDADO":{...},"EPICRISIS":{...}}. Puro.</summary>
public static class HospitalizacionFormatos
{
    public const string PlanCuidado = "PLAN_CUIDADO";
    public const string Epicrisis = "EPICRISIS";

    /// <summary>Formatos que solo se abren desde Hospitalizacion: no se ofrecen como historia general.</summary>
    public static bool EsDeHospitalizacion(string? tipo) => Tipos.Contains(tipo?.Trim() ?? "", StringComparer.OrdinalIgnoreCase);
    /// <summary>Los dos se exigen para habilitar la sede.</summary>
    public static readonly IReadOnlyList<string> Tipos = [PlanCuidado, Epicrisis];

    private static readonly JsonSerializerOptions Opciones = new(JsonSerializerDefaults.Web);

    public static Dictionary<string, FormatoAprobado> Leer(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<Dictionary<string, FormatoAprobado>>(json, Opciones) ?? []; }
        catch (JsonException) { return []; }   // ilegible = nada aprobado
    }

    public static string Escribir(IReadOnlyDictionary<string, FormatoAprobado> aprobados) => JsonSerializer.Serialize(aprobados, Opciones);

    /// <summary>El formato sigue siendo el que se aprobo.</summary>
    /// <param name="huella">Del contenido actual del formato.</param>
    public static bool Vigente(FormatoAprobado? aprobado, string tipo, FormDefinition? form, string huella) =>
        aprobado is not null && form is not null && aprobado.FormDefinitionId == form.Id
        && string.Equals(form.Tipo?.Trim(), tipo, StringComparison.OrdinalIgnoreCase)
        && aprobado.Version == form.Version && aprobado.Huella == huella;
}
