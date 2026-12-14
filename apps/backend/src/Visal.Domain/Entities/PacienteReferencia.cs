using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// IMP-81: referencia (remision) de un paciente al programa. Historico: un paciente puede tener
/// varias. La mas reciente (por Fecha Comentan) se copia a los campos del paciente
/// (IpsComentaId, CodigoAceptacion, FechaComentan, FechaAtencion = Fecha de Respuesta,
/// SlaIngresoMinutos) para que Censo, reportes y Asignacion sigan igual.
/// </summary>
public class PacienteReferencia : TenantEntity
{
    public Guid PacienteId { get; set; }
    public Paciente? Paciente { get; set; }

    /// <summary>EPS/IPS que comenta (FK a aseguradoras).</summary>
    public Guid? IpsComentaId { get; set; }

    public string? CodigoAceptacion { get; set; }

    /// <summary>Fecha-hora en que la EPS/IPS comenta al paciente.</summary>
    public DateTimeOffset? FechaComentan { get; set; }

    /// <summary>Fecha-hora de la respuesta de la IPS.</summary>
    public DateTimeOffset? FechaRespuesta { get; set; }

    /// <summary>Minutos entre comentan y respuesta (derivado; null si falta alguna).</summary>
    public int? SlaMinutos { get; set; }

    /// <summary>
    /// Contrato del evento: aseguradora con la que llega ESTA referencia (FK a aseguradoras). Es el
    /// contrato en el momento de la referencia, no el contrato principal actual del paciente.
    /// </summary>
    public Guid? ContratoAseguradoraId { get; set; }
}
