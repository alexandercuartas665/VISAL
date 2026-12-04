using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 1: datos administrativos de la llegada a urgencias, 1:1 con el <see cref="Episodio"/> tipo
/// Urgencias (UNIQUE por episodio). No duplica nada del modelo canonico de la Fase 8.1.
/// </summary>
public class UrgenciasIngreso : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }

    public MecanismoLlegada MecanismoLlegada { get; set; }
    public string? AmbulanciaEmpresa { get; set; }
    public string? AmbulanciaPlaca { get; set; }
    /// <summary>Si viene remitido o trasladado.</summary>
    public string? InstitucionRemitente { get; set; }
    public string? NumeroRemision { get; set; }

    // Prealerta (Episodio.Estado = Planned)
    public DateTimeOffset? PrealertaEn { get; set; }
    public int? EtaMinutos { get; set; }
    /// <summary>Condicion reportada por la ambulancia.</summary>
    public string? PrealertaResumen { get; set; }
    /// <summary>Momento en que el episodio paso a Arrived.</summary>
    public DateTimeOffset? LlegadaEn { get; set; }

    // Acompanante
    public string? AcompananteNombre { get; set; }
    public string? AcompananteParentesco { get; set; }
    public string? AcompananteTelefono { get; set; }
    public bool MenorSinAcompanante { get; set; }
    public bool PacientePrivadoLibertad { get; set; }
    public string? CustodiaEntidad { get; set; }

    // Flags de notificacion obligatoria (doc 2 seccion 12.3). Solo marcan; el protocolo lo gestiona Calidad.
    public bool SospechaViolencia { get; set; }
    public ViolenciaTipo? ViolenciaTipo { get; set; }
    public bool ConductaSuicida { get; set; }

    /// <summary>Circuito asignado tras el triaje (texto del protocolo: "Reanimacion", "Rapido", "Observacion", "Consulta").</summary>
    public string? Circuito { get; set; }

    public string? Observaciones { get; set; }
}

/// <summary>NacidoEnLaUnidad: decision D42 del doc 4 (recien nacido en urgencias), valor agregado al final.</summary>
public enum MecanismoLlegada { Espontaneo = 0, AmbulanciaBasica = 1, AmbulanciaMedicalizada = 2, Remitido = 3, TrasladoInterno = 4, Policia = 5, NacidoEnLaUnidad = 6, Otro = 99 }

public enum ViolenciaTipo { Sexual = 0, Intrafamiliar = 1, ContraMujer = 2, ContraMenor = 3, Interpersonal = 4, Otra = 99 }
