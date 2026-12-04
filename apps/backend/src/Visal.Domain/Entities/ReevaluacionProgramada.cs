using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 5: reevaluacion de triaje programada (VenceEn = OcurridoEn + reevaluacionCadaMin). La
/// cumple un nuevo Triaje del episodio; la vence el worker; se cancela al pasar a atencion o a estado terminal.
/// </summary>
public class ReevaluacionProgramada : TenantEntity
{
    public Guid EpisodioId { get; set; }
    /// <summary>Triaje que la programo.</summary>
    public Guid TriajeOrigenId { get; set; }
    public DateTimeOffset VenceEn { get; set; }
    public ReevaluacionEstado Estado { get; set; } = ReevaluacionEstado.Pendiente;
    public Guid? CumplidaConTriajeId { get; set; }
    public DateTimeOffset? CumplidaEn { get; set; }
    /// <summary>La pone el worker.</summary>
    public DateTimeOffset? VencidaDetectadaEn { get; set; }
    /// <summary>Alerta generada al vencer.</summary>
    public Guid? AlertaId { get; set; }
    /// <summary>P. ej. paciente paso a atencion medica / egreso.</summary>
    public string? CanceladaMotivo { get; set; }
}

public enum ReevaluacionEstado { Pendiente = 0, Cumplida = 1, Vencida = 2, Cancelada = 3 }
