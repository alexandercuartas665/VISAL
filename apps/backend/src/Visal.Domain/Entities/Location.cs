using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Arbol fisico de la institucion (Fase 8.1): un nodo por sede, unidad, habitacion, cama,
/// box, quirofano, consultorio o salon de procedimiento. Lo consumen las Capas 8-16 para
/// ubicar episodios (via <see cref="EpisodioUbicacion"/>). La jerarquia y la maquina de
/// estados las valida <c>Visal.Domain.Episodios.LocationTransicionValidator</c>, no la BD.
/// Nunca se borra fisicamente: se desactiva (<see cref="Activo"/> = false).
/// </summary>
public class Location : TenantEntity
{
    public Guid? ParentId { get; set; }
    public Location? Parent { get; set; }
    public List<Location> Hijos { get; set; } = new();

    public LocationNivel Nivel { get; set; }

    /// <summary>Nombre visible: "Sede Cali", "Urgencias", "Hab 201", "C-201A", "BOX-03".</summary>
    public string Nombre { get; set; } = null!;

    /// <summary>Codigo operativo corto; UNIQUE por tenant cuando no es null.</summary>
    public string? Codigo { get; set; }

    /// <summary>Solo nivel Sede: puente a la sede administrativa. Un Location Sede por Sucursal.</summary>
    public Guid? SucursalId { get; set; }
    public Sucursal? Sucursal { get; set; }

    /// <summary>Solo nivel Unidad: tipo de servicio que presta.</summary>
    public LocationServicio? Servicio { get; set; }

    public LocationEstado Estado { get; set; } = LocationEstado.Disponible;
    public LocationAislamiento? AislamientoTipo { get; set; }
    public LocationSexoCohorte? SexoCohorte { get; set; }

    /// <summary>Nivel Unidad o superior: capacidad declarada. Nivel fino: null (capacidad = 1).</summary>
    public int? Capacidad { get; set; }

    /// <summary>Recurso de contingencia (camilla de pasillo, box de expansion).</summary>
    public bool EsContingencia { get; set; }

    /// <summary>
    /// Atributos fisicos del recurso (jsonb, nullable). Claves acordadas: "tieneMonitor",
    /// "tieneOxigeno", "aislamientoCapaz", ... Es el unico campo variable de Location.
    /// </summary>
    public string? AtributosJson { get; set; }

    /// <summary>Orden visual entre hermanos.</summary>
    public int Orden { get; set; }
    public bool Activo { get; set; } = true;

    /// <summary>Ultimo cambio de estado operativo (KPIs de limpieza, bloqueo).</summary>
    public DateTimeOffset? EstadoDesde { get; set; }

    /// <summary>Motivo del ultimo cambio de estado; obligatorio en Bloqueada y Mantenimiento.</summary>
    public string? EstadoMotivo { get; set; }
    public Guid? EstadoPorUsuarioId { get; set; }
}

public enum LocationNivel { Sede = 0, Unidad = 1, Habitacion = 2, Cama = 3, Box = 4, Quirofano = 5, Consultorio = 6, SalonProcedimiento = 7 }

/// <summary>
/// Servicio de una Unidad. Recuperacion = PACU (Capa 11). Almacen = bodega (Capa 15).
/// Valores aditivos: agregar siempre al final, nunca renumerar.
/// </summary>
public enum LocationServicio { Urgencias = 0, Hospitalizacion = 1, Uci = 2, Quirofanos = 3, ConsultaExterna = 4, Procedimientos = 5, Observacion = 6, Imagenologia = 7, Laboratorio = 8, Esterilizacion = 9, Farmacia = 10, Recuperacion = 11, Almacen = 12, Otro = 99 }

public enum LocationEstado { Disponible = 0, Reservada = 1, Ocupada = 2, Limpieza = 3, Aislamiento = 4, Mantenimiento = 5, Bloqueada = 6 }

public enum LocationAislamiento { Contacto = 0, Gotas = 1, Aereo = 2, Protector = 3 }

public enum LocationSexoCohorte { M = 0, F = 1, Mixto = 2 }
