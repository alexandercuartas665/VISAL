namespace Visal.Application.Tenancy;

/// <summary>
/// IMP-105: orden por defecto de la lista de Atencion (pedido del usuario 2026-12-07): primero
/// el paciente y luego el numero de sesion 1, 2, 3... (NumeroSesionMostrar, el mismo numero que
/// ve el profesional y que usa el candado de orden). Servicio y fecha solo desempatan.
/// </summary>
public static class AtencionListaOrden
{
    public const string PorSesion = "sesion";

    public static IEnumerable<MiServicioAsignadoDto> OrdenarPorSesion(IEnumerable<MiServicioAsignadoDto> items) =>
        items
            .OrderBy(s => s.NombrePaciente, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.PacienteId)
            .ThenBy(s => s.NumeroSesionMostrar)
            .ThenBy(s => s.NombreServicio, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.FechaAsignacion);
}
