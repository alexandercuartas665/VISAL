using Visal.Domain.Entities;

namespace Visal.Domain.Episodios;

/// <summary>Como queda un recurso segun las causas de bloqueo que siguen vigentes (Capa 9 doc 3 seccion 17.1, D37). Puro.</summary>
public static class LocationBloqueoRegla
{
    /// <summary>Causas que solo pone y quita el sistema: liberar el recurso a mano no las levanta.</summary>
    public static bool EsDeSistema(LocationBloqueoTipo tipo) =>
        tipo is LocationBloqueoTipo.AislamientoVecino or LocationBloqueoTipo.Cohorte;

    /// <summary>Por que no se puede liberar: cada causa que queda y quien la levanta.</summary>
    public static string MensajeSigueBloqueado(IReadOnlyCollection<LocationBloqueo> vigentes)
    {
        ArgumentNullException.ThrowIfNull(vigentes);
        return "El recurso sigue bloqueado. " + string.Join(" ", vigentes.OrderByDescending(b => b.Desde).Select(b => $"{b.Motivo.TrimEnd('.')}: {QuienLevanta(b.Tipo)}."));
    }

    private static string QuienLevanta(LocationBloqueoTipo tipo) => tipo switch
    {
        LocationBloqueoTipo.AislamientoVecino => "se levanta solo cuando el comite de infecciones, o quien delegue, termina el aislamiento",
        LocationBloqueoTipo.Cohorte => "se levanta cuando coordinacion de camas cierra la cohorte o vence la reserva",
        LocationBloqueoTipo.Cascada => "se levanta al liberar la unidad o habitacion que la contiene",
        _ => "lo levanta un usuario con permiso para bloquear ubicaciones",
    };

    /// <param name="vigentes">Causas que quedan abiertas despues de levantar una.</param>
    /// <param name="limpiezaPendiente">Alguna causa levantada exigia limpieza antes de volver a usar el recurso.</param>
    /// <returns>Estado del recurso y motivo que se muestra (null si ya no esta bloqueado).</returns>
    public static (LocationEstado Estado, string? Motivo) AlLevantar(IReadOnlyCollection<LocationBloqueo> vigentes, bool limpiezaPendiente)
    {
        ArgumentNullException.ThrowIfNull(vigentes);
        if (vigentes.Count == 0)
            return (limpiezaPendiente ? LocationEstado.Limpieza : LocationEstado.Disponible, null);
        var mantenimiento = vigentes.Where(b => b.Tipo == LocationBloqueoTipo.Mantenimiento).MaxBy(b => b.Desde);
        return mantenimiento is not null
            ? (LocationEstado.Mantenimiento, mantenimiento.Motivo)
            : (LocationEstado.Bloqueada, vigentes.MaxBy(b => b.Desde)!.Motivo);
    }
}
