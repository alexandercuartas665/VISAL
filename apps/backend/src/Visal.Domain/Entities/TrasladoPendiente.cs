using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 17.2 (D27, D37): traslado que la unidad destino todavia no recibe. El paciente sigue en su cama
/// de origen (una sola ubicacion abierta) y la cama destino se ve Reservada. Uno abierto por episodio y por cama destino.
/// Estados en <c>Visal.Domain.Hospitalizacion.TrasladoPendienteTransicionValidator</c>.
/// </summary>
public class TrasladoPendiente : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }
    public Guid LocationOrigenId { get; set; }
    public Guid LocationDestinoId { get; set; }
    public Location? LocationDestino { get; set; }
    /// <summary>Unidad que debe recibir; se guarda para su mapa y su alerta.</summary>
    public Guid UnidadDestinoId { get; set; }
    public UbicacionMotivo Motivo { get; set; } = UbicacionMotivo.Traslado;
    public string Justificacion { get; set; } = null!;
    public TrasladoPendienteEstado Estado { get; set; } = TrasladoPendienteEstado.EnTraslado;

    // Plan de movimientos en cadena: se ejecuta un traslado a la vez, en orden.
    public Guid? CadenaId { get; set; }
    public int? OrdenEnCadena { get; set; }

    public DateTimeOffset SolicitadoEn { get; set; }
    public Guid SolicitadoPorUsuarioId { get; set; }
    /// <summary>Paso de EnCola a EnTraslado.</summary>
    public DateTimeOffset? IniciadoEn { get; set; }
    /// <summary>EnTraslado: cuando avisar que nadie recibio. EnCola: fin de la reserva de cohorte.</summary>
    public DateTimeOffset? VenceEn { get; set; }

    /// <summary>Hora real de la recepcion.</summary>
    public DateTimeOffset? RecibidoEn { get; set; }
    public Guid? RecibidoPorUsuarioId { get; set; }
    /// <summary>Solo si se registro tarde (D39); exige motivo.</summary>
    public DateTimeOffset? RecibidoRegistradoEn { get; set; }
    public string? RecibidoTardeMotivo { get; set; }

    /// <summary>Obligatorio en Cancelado.</summary>
    public string? CerradoMotivo { get; set; }
    public Guid? AlertaId { get; set; }
}

public enum TrasladoPendienteEstado { EnCola = 0, EnTraslado = 1, Recibido = 2, Cancelado = 3, Vencido = 4 }
