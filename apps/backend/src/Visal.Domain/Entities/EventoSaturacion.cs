using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 8: nivel de saturacion de una unidad de urgencias. Un solo nivel vigente por unidad
/// (Fin = null). Historial completo; la declaracion manual cierra la vigente.
/// </summary>
public class EventoSaturacion : TenantEntity
{
    public Guid UnidadLocationId { get; set; }
    public SaturacionNivel Nivel { get; set; }
    public DateTimeOffset Inicio { get; set; }
    public DateTimeOffset? Fin { get; set; }
    /// <summary>Boxes ocupados / boxes activos al momento.</summary>
    public decimal OcupacionPctInicio { get; set; }
    public int PacientesEnEsperaInicio { get; set; }
    /// <summary>true si lo propuso el calculo; false si lo declaro el coordinador.</summary>
    public bool Automatico { get; set; }
    public Guid? DeclaradoPorUsuarioId { get; set; }
    public string? Motivo { get; set; }
    /// <summary>Acciones tomadas segun el protocolo institucional.</summary>
    public string? AccionesJson { get; set; }
}

public enum SaturacionNivel { Verde = 0, Amarilla = 1, Roja = 2, Negra = 3 }
