using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 4: ciclo y tiempos de una interconsulta. La respuesta clinica es una historia clinica o un
/// documento de la HC de ingreso; aqui no se duplica.
/// </summary>
public class Interconsulta : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }

    // Snapshot de CatalogoServicioReferencia (Tipo = ServicioGeneral).
    public string? EspecialidadCodigo { get; set; }
    public string EspecialidadNombre { get; set; } = null!;
    public InterconsultaPrioridad Prioridad { get; set; } = InterconsultaPrioridad.Normal;
    /// <summary>Pregunta clinica.</summary>
    public string Motivo { get; set; } = null!;
    public string? ResumenClinico { get; set; }

    public Guid SolicitadaPorProfesionalId { get; set; }
    public DateTimeOffset SolicitadaEn { get; set; }
    /// <summary>SolicitadaEn mas el objetivo por prioridad (policy.InterconsultaObjetivoHorasJson).</summary>
    public DateTimeOffset VenceEn { get; set; }

    public InterconsultaEstado Estado { get; set; } = InterconsultaEstado.Solicitada;
    /// <summary>Al aceptar se agrega como participante MedicoInterconsultor.</summary>
    public Guid? InterconsultorProfesionalId { get; set; }
    public DateTimeOffset? AceptadaEn { get; set; }
    public DateTimeOffset? RespondidaEn { get; set; }
    public Guid? RespuestaHistoriaClinicaId { get; set; }
    /// <summary>Alternativa: HistoriaClinicaDocumento EVOLUCION en la HC de ingreso.</summary>
    public Guid? RespuestaDocumentoId { get; set; }
    public string? RespuestaResumen { get; set; }
    /// <summary>El tratante la marca leida.</summary>
    public DateTimeOffset? CerradaEn { get; set; }
    /// <summary>Obligatorio en Rechazada y Cancelada.</summary>
    public string? CierreMotivo { get; set; }
    public Guid? AlertaId { get; set; }
}

public enum InterconsultaPrioridad { Normal = 0, Prioritaria = 1, Urgente = 2 }
public enum InterconsultaEstado { Solicitada = 0, Aceptada = 1, Respondida = 2, Cerrada = 3, Rechazada = 4, Cancelada = 5 }
