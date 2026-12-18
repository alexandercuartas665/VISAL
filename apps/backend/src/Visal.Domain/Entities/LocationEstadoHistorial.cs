using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 ola 9 (doc 3 seccion 17.6): una fila por cada cambio de <see cref="Location.Estado"/>. Solo se agregan filas;
/// el fin de un estado es el <see cref="Desde"/> de la fila siguiente de la misma ubicacion. La escribe el contexto de
/// datos al guardar (cambio de estado o ubicacion nueva), asi que ningun camino que cambie el estado queda fuera.
/// </summary>
public class LocationEstadoHistorial : TenantEntity
{
    public const string MotivoInicial = "Estado al crear el historial";

    public Guid? SucursalId { get; set; }
    public Guid LocationId { get; set; }
    /// <summary>null en la fila inicial de la ubicacion.</summary>
    public LocationEstado? EstadoAnterior { get; set; }
    public LocationEstado EstadoNuevo { get; set; }
    /// <summary>= Location.EstadoDesde del cambio (puede ser una hora real anterior al registro).</summary>
    public DateTimeOffset Desde { get; set; }
    public string? Motivo { get; set; }
    /// <summary>= Location.EstadoPorUsuarioId; null si fue el sistema.</summary>
    public Guid? UsuarioId { get; set; }
}
