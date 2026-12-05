using Visal.Domain.Entities;

namespace Visal.Application.Revision;

/// <summary>DTO plano de la politica singleton por tenant.</summary>
public sealed record RevisionPolicyDto(
    bool AutoTriggerCierre,
    bool PreRevisionIAAutoTrigger,
    bool AdopcionAutomaticaAgente,
    decimal UmbralConfianza,
    int VentanaAsignacionesRelacionadasDias,
    bool ConfirmarAprobado,
    int MotivoInactivacionMinChars,
    bool NotificarRechazoWhatsApp = false,
    bool EnviarHistorialPaciente = true,
    int HistorialMeses = 8,
    int HistorialMaxCompletas = 30,
    int HistorialMaxTokens = 60000,
    bool AuditoriaIaAlCerrar = false,
    IReadOnlyList<string>? AuditoriaIaFormatos = null,
    int AuditoriaIaTimeoutSeg = 180,
    IReadOnlyList<string>? AuditoriaIaTiposServicio = null,
    IReadOnlyDictionary<string, int>? AuditoriaIaBloqueo = null,
    IReadOnlyList<string>? AuditoriaIaFormatosExcluidos = null)
{
    /// <summary>IMP-92: true si el formato (FormDefinition.Codigo) esta excluido del agente revisor IA.
    /// Regla unica: la usan el servicio del agente y la UI de Ordenes (conteo de la revision masiva).</summary>
    public bool FormatoExcluidoDeIa(string? codigoFormato) =>
        !string.IsNullOrWhiteSpace(codigoFormato)
        && AuditoriaIaFormatosExcluidos is { Count: > 0 } ex
        && ex.Any(f => string.Equals(f?.Trim(), codigoFormato.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Acceso a la <see cref="RevisionPolicy"/> singleton por tenant. Cuando no hay
/// fila, <see cref="GetAsync"/> devuelve un DTO con los defaults del enum; asi
/// los callers nunca tratan con null.
/// </summary>
public interface IRevisionPolicyService
{
    /// <summary>Devuelve la politica del tenant activo. Nunca null: usa defaults cuando la fila no existe.</summary>
    Task<RevisionPolicyDto> GetAsync(CancellationToken ct = default);

    /// <summary>Persiste (upsert) la politica del tenant activo.</summary>
    Task SaveAsync(RevisionPolicyDto policy, Guid actor, CancellationToken ct = default);
}
