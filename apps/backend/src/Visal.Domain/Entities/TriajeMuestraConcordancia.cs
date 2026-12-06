using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 Ola 8E (U12, L10, R1): muestra de concordancia entre observadores. Calidad toma al azar el triaje Inicial de un
/// episodio terminado y un evaluador asigna su nivel sin ver el original (evaluacion ciega). <see cref="NivelOriginal"/> se
/// copia del triaje AL REGISTRAR <see cref="NivelCiego"/>, nunca al muestrear. Pendiente = <see cref="NivelCiego"/> null;
/// evaluada = inmutable. Una muestra pendiente se puede descartar (se borra con auditoria).
/// </summary>
public class TriajeMuestraConcordancia : TenantEntity
{
    public Guid EpisodioId { get; set; }
    /// <summary>Triaje original muestreado (Tipo Inicial).</summary>
    public Guid TriajeId { get; set; }
    /// <summary>Unidad de urgencias del muestreo.</summary>
    public Guid UnidadLocationId { get; set; }
    public DateTimeOffset MuestreadaEn { get; set; }
    public Guid MuestreadaPorUsuarioId { get; set; }
    /// <summary>Nivel del evaluador (1..5); null = pendiente.</summary>
    public int? NivelCiego { get; set; }
    /// <summary>NivelFinal del triaje original, copiado al registrar el nivel ciego.</summary>
    public int? NivelOriginal { get; set; }
    public Guid? EvaluadorUsuarioId { get; set; }
    public DateTimeOffset? EvaluadaEn { get; set; }
}
