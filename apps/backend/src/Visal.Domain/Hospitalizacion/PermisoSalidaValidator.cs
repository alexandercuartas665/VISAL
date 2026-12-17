namespace Visal.Domain.Hospitalizacion;

/// <summary>Hechos del permiso de salida que arma el servicio.</summary>
/// <param name="ConductaSuicida">El paciente tiene la marca de conducta suicida.</param>
/// <param name="EvaluacionPsiquiatricaPendiente">La evaluacion heredada de Urgencias sigue sin registrar.</param>
public sealed record PermisoSalidaContexto(
    bool ConductaSuicida = false,
    bool EvaluacionPsiquiatricaPendiente = false,
    bool TieneAcompanante = false,
    bool TieneAvalPsiquiatria = false);

/// <summary>Permiso de salida en salud mental (Capa 9 D32). Sin la marca no agrega exigencias. Puro.</summary>
public static class PermisoSalidaValidator
{
    public static IReadOnlyList<string> Validar(PermisoSalidaContexto ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (!ctx.ConductaSuicida) return [];
        if (ctx.EvaluacionPsiquiatricaPendiente)
            return ["Falta la evaluacion de Psiquiatria; mientras este pendiente no se autoriza el permiso de salida."];
        var errores = new List<string>();
        if (!ctx.TieneAcompanante) errores.Add("Identifica al acompanante: nombre, documento y parentesco.");
        if (!ctx.TieneAvalPsiquiatria) errores.Add("Falta el aval de Psiquiatria para el permiso de salida.");
        return errores;
    }
}
