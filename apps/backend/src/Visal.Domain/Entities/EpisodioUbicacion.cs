using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Movimiento de un episodio por un recurso fisico ocupable (Fase 8.1). La fila abierta
/// (Hasta = null) es la ubicacion actual. Reglas criticas en SQL: R1 un recurso con una
/// sola fila abierta (UNIQUE parcial por location), R2 un episodio en un solo lugar a la
/// vez (UNIQUE parcial por episodio). Una reserva tambien ocupa el recurso.
/// </summary>
public class EpisodioUbicacion : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }

    /// <summary>Siempre un Location de nivel ocupable (Cama, Box, Quirofano, Consultorio, SalonProcedimiento).</summary>
    public Guid LocationId { get; set; }
    public Location? Location { get; set; }

    public DateTimeOffset Desde { get; set; }

    /// <summary>null = ocupando ahora.</summary>
    public DateTimeOffset? Hasta { get; set; }

    public UbicacionMotivo Motivo { get; set; }
    public string? Nota { get; set; }

    /// <summary>Usuario de plataforma que registro el movimiento.</summary>
    public Guid? ResponsableUsuarioId { get; set; }

    /// <summary>Reserva previa a la ocupacion fisica: true mientras el paciente no ha llegado.</summary>
    public bool EsReserva { get; set; }
}

public enum UbicacionMotivo { Ingreso = 0, Traslado = 1, Reserva = 2, CambioCama = 3, Aislamiento = 4, Procedimiento = 5, Retorno = 6, Egreso = 7, Correccion = 8 }
