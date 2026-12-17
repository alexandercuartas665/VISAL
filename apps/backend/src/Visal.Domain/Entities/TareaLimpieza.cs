using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 5 (D10, HOS-RN-07): tarea de limpieza de una cama. Es lo unico que ve servicios generales:
/// codigo de cama, tipo y tiempos. Nunca lleva paciente ni diagnostico. Una tarea abierta por cama.
/// </summary>
public class TareaLimpieza : TenantEntity
{
    public Guid LocationId { get; set; }
    public Location? Location { get; set; }
    /// <summary>Cache para filtrar la cola por unidad.</summary>
    public Guid UnidadLocationId { get; set; }
    /// <summary>Episodio que libero la cama. NO se expone en la pantalla de limpieza.</summary>
    public Guid? EpisodioOrigenId { get; set; }
    public TareaLimpiezaTipo Tipo { get; set; }
    /// <summary>Define el protocolo de limpieza terminal.</summary>
    public LocationAislamiento? AislamientoPrevio { get; set; }

    /// <summary>Igual a Location.EstadoDesde al entrar a Limpieza.</summary>
    public DateTimeOffset SolicitadaEn { get; set; }
    public TareaLimpiezaEstado Estado { get; set; } = TareaLimpiezaEstado.Pendiente;
    public Guid? AsignadaAUsuarioId { get; set; }
    public DateTimeOffset? AsignadaEn { get; set; }
    public DateTimeOffset? IniciadaEn { get; set; }
    /// <summary>Hora real de la terminacion (D39).</summary>
    public DateTimeOffset? TerminadaEn { get; set; }
    /// <summary>Solo si se registro tarde; exige motivo.</summary>
    public DateTimeOffset? TerminadaRegistradaEn { get; set; }
    public string? RegistroTardioMotivo { get; set; }
    public Guid? TerminadaPorUsuarioId { get; set; }
    /// <summary>Verificacion de enfermeria, opcional por policy.</summary>
    public Guid? VerificadaPorUsuarioId { get; set; }
    public DateTimeOffset? VerificadaEn { get; set; }
    public string? ChecklistJson { get; set; }
    public string? Observacion { get; set; }
    public string? CanceladaMotivo { get; set; }
    public Guid? AlertaDemoraId { get; set; }
}

public enum TareaLimpiezaTipo { Rutinaria = 0, Terminal = 1, TerminalAislamiento = 2, Mantenimiento = 3 }
public enum TareaLimpiezaEstado { Pendiente = 0, EnCurso = 1, Terminada = 2, Verificada = 3, Cancelada = 4 }
