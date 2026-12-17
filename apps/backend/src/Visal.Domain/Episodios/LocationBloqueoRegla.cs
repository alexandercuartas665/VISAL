using Visal.Domain.Entities;

namespace Visal.Domain.Episodios;

/// <summary>Como queda un recurso segun las causas de bloqueo que siguen vigentes (Capa 9 doc 3 seccion 17.1, D37). Puro.</summary>
public static class LocationBloqueoRegla
{
    /// <summary>Causas que solo pone y quita el sistema: liberar el recurso a mano no las levanta.</summary>
    public static bool EsDeSistema(LocationBloqueoTipo tipo) =>
        tipo is LocationBloqueoTipo.AislamientoVecino or LocationBloqueoTipo.Cohorte;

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
