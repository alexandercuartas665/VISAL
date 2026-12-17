using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 2: solicitud de cama. Nace junto con un Episodio de Hospitalizacion en Planned (D3), porque la
/// reserva de cama exige EpisodioId. La maquina de estados la decide
/// <c>Visal.Domain.Hospitalizacion.SolicitudIngresoTransicionValidator</c>.
/// </summary>
public class SolicitudIngreso : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }
    /// <summary>Cache de Episodio.PacienteId para pintar la cola sin join (la reconciliacion NN debe actualizarlo).</summary>
    public Guid PacienteId { get; set; }
    public Guid SucursalId { get; set; }

    public SolicitudOrigen Origen { get; set; }
    /// <summary>Episodio de Urgencias, Quirofano o UCI que la genero.</summary>
    public Guid? EpisodioOrigenId { get; set; }
    /// <summary>Numero de remision o institucion remitente (Capa 16).</summary>
    public string? ReferenciaExterna { get; set; }
    public SolicitudPrioridad Prioridad { get; set; } = SolicitudPrioridad.Normal;

    public string ServicioSolicitado { get; set; } = null!;
    /// <summary>Location nivel Unidad preferida; null = cualquiera del servicio.</summary>
    public Guid? UnidadSolicitadaId { get; set; }
    public LocationAislamiento? AislamientoRequerido { get; set; }
    /// <summary>Copia de Paciente.Sexo al solicitar (cohorte R5); se compara solo con SexoNormalizer.</summary>
    public string? SexoPaciente { get; set; }
    public bool RequiereMonitoreo { get; set; }
    public string? MotivoIngreso { get; set; }
    public string? DiagnosticoCodigo { get; set; }
    public string? DiagnosticoNombre { get; set; }

    public Guid SolicitadaPorProfesionalId { get; set; }
    /// <summary>Hora clinica de la orden de ingreso (KPI solicitud a cama).</summary>
    public DateTimeOffset SolicitadaEn { get; set; }
    /// <summary>Solo con Origen = Programado.</summary>
    public DateTimeOffset? ProgramadaPara { get; set; }

    public SolicitudEstado Estado { get; set; } = SolicitudEstado.Pendiente;
    /// <summary>Location nivel Cama reservada.</summary>
    public Guid? CamaAsignadaId { get; set; }
    public DateTimeOffset? CamaAsignadaEn { get; set; }
    public Guid? CamaAsignadaPorUsuarioId { get; set; }
    /// <summary>El paciente llego a la cama (Episodio Planned a Arrived).</summary>
    public DateTimeOffset? IngresadaEn { get; set; }
    /// <summary>Ingresada, Cancelada o Rechazada.</summary>
    public DateTimeOffset? CerradaEn { get; set; }
    /// <summary>Obligatorio en Cancelada y Rechazada.</summary>
    public string? CierreMotivo { get; set; }
    /// <summary>Alerta hos.solicitud_sin_cama creada por el worker.</summary>
    public Guid? AlertaSinCamaId { get; set; }
    public string? Nota { get; set; }
}

public enum SolicitudOrigen { Urgencias = 0, Programado = 1, Referencia = 2, Quirofano = 3, Uci = 4, ConsultaExterna = 5, Otro = 99 }
public enum SolicitudPrioridad { Normal = 0, Prioritaria = 1, Inmediata = 2 }
public enum SolicitudEstado { Pendiente = 0, CamaAsignada = 1, Ingresada = 2, Cancelada = 3, Rechazada = 4 }
