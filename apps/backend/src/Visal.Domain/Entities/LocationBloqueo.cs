using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 17.1 (D25, D37): una fila por cada causa que bloquea un recurso. Las causas se acumulan: el
/// recurso solo se libera al levantar la ultima (<c>Visal.Domain.Episodios.LocationBloqueoRegla</c>). Un recurso
/// bloqueado antes de esta tabla no tiene filas y se libera como siempre.
/// </summary>
public class LocationBloqueo : TenantEntity
{
    public Guid LocationId { get; set; }
    public Location? Location { get; set; }
    public LocationBloqueoTipo Tipo { get; set; }
    public string Motivo { get; set; } = null!;
    /// <summary>Nodo padre en Cascada; cama aislada en AislamientoVecino.</summary>
    public Guid? OrigenLocationId { get; set; }
    /// <summary>Paciente aislado o de la cohorte. NO se expone en las pantallas de limpieza.</summary>
    public Guid? EpisodioOrigenId { get; set; }
    /// <summary>Al levantar la ultima causa el recurso pasa a Limpieza y no a Disponible.</summary>
    public bool RequiereLimpieza { get; set; }

    public DateTimeOffset Desde { get; set; }
    public Guid? BloqueadoPorUsuarioId { get; set; }
    /// <summary>Solo Cohorte: fin de la reserva.</summary>
    public DateTimeOffset? VenceEn { get; set; }
    /// <summary>null = vigente.</summary>
    public DateTimeOffset? Hasta { get; set; }
    public Guid? LevantadoPorUsuarioId { get; set; }
    public string? LevantadoMotivo { get; set; }
}

/// <summary>Manual, Mantenimiento y Cascada los quita un usuario; AislamientoVecino y Cohorte, solo el sistema.</summary>
public enum LocationBloqueoTipo { Manual = 0, Mantenimiento = 1, Cascada = 2, AislamientoVecino = 3, Cohorte = 4 }
