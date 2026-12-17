using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 1: datos administrativos y de seguridad del ingreso hospitalario, 1:1 con el
/// <see cref="Episodio"/> de tipo Hospitalizacion (equivalente a <see cref="UrgenciasIngreso"/>). Nace con el ingreso
/// fisico a la cama, en la misma transaccion que la ocupacion; nunca al abrir la solicitud (D3). Cambiar el servicio
/// tratante es un UPDATE auditado, no una fila nueva.
/// </summary>
public class HospitalizacionIngreso : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }

    /// <summary>Solicitud que origino el ingreso; null solo en ingresos directos legados.</summary>
    public Guid? SolicitudIngresoId { get; set; }
    public SolicitudIngreso? SolicitudIngreso { get; set; }

    public string ServicioTratante { get; set; } = null!;
    /// <summary>Location nivel Unidad solicitada; puede diferir de Episodio.UnidadActualId si hubo traslado.</summary>
    public Guid? UnidadDestinoId { get; set; }

    // Diagnostico de ingreso (CIE-11): snapshot de codigo y nombre.
    public string? DiagnosticoIngresoCodigo { get; set; }
    public string? DiagnosticoIngresoNombre { get; set; }

    // Requisitos de cama (se validan contra Location al reservar y ocupar).
    public LocationAislamiento? AislamientoRequerido { get; set; }
    /// <summary>Germen o sospecha, texto libre.</summary>
    public string? AislamientoMotivo { get; set; }
    /// <summary>Se valida contra Location.AtributosJson.tieneMonitor.</summary>
    public bool RequiereMonitoreo { get; set; }
    /// <summary>Menor, discapacidad o salud mental.</summary>
    public bool RequiereAcompanantePermanente { get; set; }

    // Seguridad del paciente al recibir.
    public bool BrazaleteVerificado { get; set; }
    public DateTimeOffset? BrazaleteVerificadoEn { get; set; }
    public Guid? BrazaleteVerificadoPorUsuarioId { get; set; }
    /// <summary>Resultado de la escala; la escala vive en HistoriaClinicaEscala.</summary>
    public bool RiesgoCaidas { get; set; }
    public bool RiesgoUlceras { get; set; }
    public bool RiesgoFuga { get; set; }
    /// <summary>Solo marca ("cama fantasma UCI", D16): no cambia la Location.</summary>
    public bool MonitoreoIntensivoEnPiso { get; set; }

    public string? AcompananteNombre { get; set; }
    public string? AcompananteParentesco { get; set; }
    public string? AcompananteTelefono { get; set; }

    // Cobertura: texto hasta la Capa 17.
    public string? AutorizacionNumero { get; set; }
    public int? DiasAutorizados { get; set; }
    public DateTimeOffset? AutorizacionVenceEn { get; set; }

    public DateTimeOffset? AltaPrevistaEn { get; set; }
    public string? AltaPrevistaNota { get; set; }

    /// <summary>[{"item","entregadoA","en"}].</summary>
    public string? PertenenciasJson { get; set; }
    public string? Observaciones { get; set; }
}
