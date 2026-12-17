using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.SuperAdmin.Components.Shared;

/// <summary>
/// Cambios de estado que el usuario puede pedir sobre un recurso: solo los que permite
/// <see cref="LocationTransicionValidator"/> con sus permisos. Un recurso con paciente o reserva no ofrece ninguno (lo
/// gestiona el episodio). Lo usan Ubicaciones fisicas y el mapa de camas de hospitalizacion.
/// </summary>
internal static class UbicacionAcciones
{
    private static readonly LocationEstado[] Destinos = [LocationEstado.Disponible, LocationEstado.Bloqueada, LocationEstado.Mantenimiento];

    public static bool MotivoObligatorio(LocationEstado hacia) => hacia is LocationEstado.Bloqueada or LocationEstado.Mantenimiento;

    public static List<(LocationEstado Hacia, string Etiqueta)> De(LocationDto d, bool puedeOperar, bool puedeBloquear, bool puedeSaltarLimpieza)
    {
        var r = new List<(LocationEstado, string)>();
        if (!d.Activo || LocationTransicionValidator.TienePaciente(d.Estado)) return r;
        foreach (var hacia in Destinos)
        {
            if (hacia == d.Estado) continue;
            if (LocationTransicionValidator.Validar(d.Nivel, d.Estado, hacia, puedeBloquear, puedeSaltarLimpieza) is not null) continue;
            if (d.Estado == LocationEstado.Limpieza && !puedeOperar) continue;
            r.Add((hacia, (d.Estado, hacia) switch
            {
                (LocationEstado.Limpieza, LocationEstado.Disponible) => "Limpieza terminada",
                (_, LocationEstado.Disponible) => "Liberar",
                (_, LocationEstado.Bloqueada) => "Bloquear",
                _ => "Mantenimiento",
            }));
        }
        return r;
    }
}
