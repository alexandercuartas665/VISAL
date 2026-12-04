using Visal.Domain.Entities;

namespace Visal.Domain.Episodios;

/// <summary>
/// Normaliza el texto libre de <c>Paciente.Sexo</c> (trae FEMENINO/MASCULINO pero tambien
/// basura: nombres de municipios, EPS, "0", null) para la regla R5 de cohorte por sexo
/// (Fase 8.1 doc 3 seccion 4). Nunca se compara el texto crudo.
/// </summary>
public static class SexoNormalizer
{
    /// <summary>"F", "M" o null (desconocido).</summary>
    public static string? Normalizar(string? sexo)
    {
        if (string.IsNullOrWhiteSpace(sexo)) return null;
        return sexo.Trim().ToUpperInvariant() switch
        {
            "F" or "FEMENINO" or "MUJER" => "F",
            "M" or "MASCULINO" or "HOMBRE" => "M",
            _ => null,
        };
    }

    /// <summary>
    /// true si el paciente puede ocupar una habitacion con esa cohorte. Mixto o null no restringe;
    /// sexo desconocido tampoco restringe (la UI avisa "sexo del paciente no registrado").
    /// </summary>
    public static bool CumpleCohorte(LocationSexoCohorte? cohorte, string? sexoPaciente)
    {
        if (cohorte is null or LocationSexoCohorte.Mixto) return true;
        var s = Normalizar(sexoPaciente);
        if (s is null) return true;
        return cohorte == LocationSexoCohorte.F ? s == "F" : s == "M";
    }
}
