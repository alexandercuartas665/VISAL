using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// IMP-81: ingreso del paciente al programa PAD. Historico: un paciente puede tener varios.
/// El vigente (fecha efectiva mas reciente = Fecha Ingreso o, si no tiene, la de registro) se copia
/// a los campos del paciente (Ingreso, MotivoNoIngreso, FechaIngresoPad, FechaEgresoPad, DiasEstancia,
/// OpIngresoDias, MotivoIngresoId, UsuarioIngreso*, Condicion).
/// </summary>
public class PacienteIngresoPad : TenantEntity
{
    public Guid PacienteId { get; set; }
    public Paciente? Paciente { get; set; }

    /// <summary>
    /// Referencia de la que sale este ingreso (una fila del Censo = referencia + su ingreso). Null en
    /// ingresos sin referencia conocida. Al borrar la referencia el ingreso se conserva (SetNull).
    /// </summary>
    public Guid? ReferenciaId { get; set; }
    public PacienteReferencia? Referencia { get; set; }

    /// <summary>Decision de ingreso: SI ingresa / NO ingresa / sin definir.</summary>
    public bool? Ingreso { get; set; }

    /// <summary>Motivo (descripcion) de no ingreso; solo cuando Ingreso = false.</summary>
    public string? MotivoNoIngreso { get; set; }

    public DateOnly? FechaIngreso { get; set; }
    public DateOnly? FechaEgreso { get; set; }

    /// <summary>Egreso - ingreso + 1 (sin egreso, hasta hoy). Se recalcula al guardar.</summary>
    public int? DiasEstancia { get; set; }

    public int? OpIngresoDias { get; set; }

    /// <summary>Motivo de ingreso (FK a catalogos_paciente tipo MotivoIngreso).</summary>
    public Guid? MotivoIngresoId { get; set; }

    public Guid? UsuarioIngresoId { get; set; }

    /// <summary>Nombre del usuario del ingreso, desnormalizado al guardar.</summary>
    public string? UsuarioIngresoNombre { get; set; }

    public string? Condicion { get; set; }
}
