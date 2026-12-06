using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Episodio de atencion canonico (Fase 8.1, equivalente a FHIR Encounter). Agrupa todo lo
/// que le pasa a un paciente en una estancia: urgencias, hospitalizacion, UCI, cirugia,
/// observacion, consulta externa o servicio domiciliario. La maquina de estados por tipo
/// la aplica <c>Visal.Domain.Episodios.EpisodioTransicionValidator</c>. Nunca se borra
/// fisicamente: un error se marca <see cref="EpisodioEstado.EnteredInError"/>.
/// </summary>
public class Episodio : TenantEntity
{
    public Guid PacienteId { get; set; }
    public Paciente? Paciente { get; set; }

    public EpisodioTipo Tipo { get; set; }
    public EpisodioEstado Estado { get; set; } = EpisodioEstado.Planned;
    public EpisodioPrioridad Prioridad { get; set; } = EpisodioPrioridad.Electivo;

    /// <summary>Sede donde ocurre. Siempre poblado.</summary>
    public Guid SucursalId { get; set; }
    public Sucursal? Sucursal { get; set; }

    /// <summary>Unidad asistencial actual (Location nivel Unidad). Cache; la verdad es EpisodioUbicacion.</summary>
    public Guid? UnidadActualId { get; set; }

    /// <summary>Ubicacion fina actual (cama/box/quirofano). Cache; null si no esta ubicado.</summary>
    public Guid? UbicacionActualId { get; set; }

    public DateTimeOffset FechaInicio { get; set; }
    public DateTimeOffset? FechaFin { get; set; }

    public string? MotivoConsulta { get; set; }
    public EpisodioTipoIngreso? TipoIngreso { get; set; }
    public EpisodioTipoEgreso? TipoEgreso { get; set; }

    /// <summary>Institucion receptora, domicilio, etc. Obligatorio si TipoEgreso es Traslado o Remision.</summary>
    public string? DestinoEgreso { get; set; }

    /// <summary>Episodio contenedor (Encounter.partOf).</summary>
    public Guid? EpisodioPadreId { get; set; }
    public Episodio? EpisodioPadre { get; set; }

    /// <summary>Puente homecare: una Asignacion = un episodio Domiciliario.</summary>
    public Guid? AsignacionId { get; set; }
    public Asignacion? Asignacion { get; set; }

    /// <summary>Consecutivo visible "{PREFIJO}-{SEDE}-{yyyy}-{00000}". UNIQUE por tenant.</summary>
    public string Numero { get; set; } = null!;

    /// <summary>Identificador provisional del paciente sin identificar. Ej. "NN-2026-014".</summary>
    public string? NnTemporalId { get; set; }
    public bool EsNn { get; set; }
    public Guid? NnReconciliadoDesdePacienteId { get; set; }
    public DateTimeOffset? NnReconciliadoEn { get; set; }
    public Guid? NnReconciliadoPorUsuarioId { get; set; }

    /// <summary>Extensiones por tipo (jsonb). Capa 8: mecanismo de llegada; Capa 9: servicio tratante.</summary>
    public string DatosExtraJson { get; set; } = "{}";

    /// <summary>Obligatorio en Cancelled y EnteredInError.</summary>
    public string? MotivoCancelacion { get; set; }
    public bool Activo { get; set; } = true;

    public List<EpisodioParticipante> Participantes { get; set; } = new();
    public List<EpisodioUbicacion> Ubicaciones { get; set; } = new();
}

public enum EpisodioTipo { Domiciliario = 0, ConsultaExterna = 1, Urgencias = 2, Hospitalizacion = 3, Uci = 4, Quirofano = 5, Observacion = 6 }

/// <summary>Codigos FHIR Encounter.status (el builder RDA no traduce).</summary>
public enum EpisodioEstado { Planned = 0, Arrived = 1, Triaged = 2, InProgress = 3, OnLeave = 4, Finished = 5, Cancelled = 6, EnteredInError = 7 }

public enum EpisodioPrioridad { Electivo = 0, Urgente = 1, Emergencia = 2 }

public enum EpisodioTipoIngreso { Planeado = 0, Urgencias = 1, Referido = 2, Traslado = 3, RecienNacido = 4, Domiciliario = 5 }

/// <summary>
/// Tipo de egreso del episodio (columna entera, sin check). Hospitalizacion (Capa 8 cierre de la Ola 8, C1, D21): solo la
/// registra el cierre por ingreso a cama de un episodio de urgencias con su hijo de hospitalizacion abierto
/// (IEpisodioService.CerrarPorIngresoCamaAsync, IMP-98); ningun egreso comun la ofrece.
/// </summary>
public enum EpisodioTipoEgreso { AltaMedica = 0, AltaVoluntaria = 1, Traslado = 2, Fallecimiento = 3, Abandono = 4, Fuga = 5, Remision = 6, CierreContractual = 7, Hospitalizacion = 8 }
