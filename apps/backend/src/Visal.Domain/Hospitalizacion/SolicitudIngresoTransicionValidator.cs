using Visal.Domain.Entities;

namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Maquina de estados de <see cref="SolicitudIngreso"/> (Capa 9 doc 3 seccion 2). Pura. El motivo obligatorio de
/// cancelar, rechazar y liberar la reserva lo exige el servicio.
/// </summary>
public static class SolicitudIngresoTransicionValidator
{
    /// <summary>null si la transicion es valida; mensaje en espanol si no.</summary>
    public static string? Validar(SolicitudEstado desde, SolicitudEstado hacia)
    {
        if (desde == hacia) return $"La solicitud ya esta en estado {Nombre(hacia)}.";
        if (EsTerminal(desde)) return $"La solicitud esta {Nombre(desde)} y no admite cambios.";

        return (desde, hacia) switch
        {
            (SolicitudEstado.Pendiente, SolicitudEstado.CamaAsignada) => null,
            (SolicitudEstado.Pendiente, SolicitudEstado.Ingresada) => null,       // ingreso directo a cama disponible
            (SolicitudEstado.Pendiente, SolicitudEstado.Cancelada) => null,
            (SolicitudEstado.Pendiente, SolicitudEstado.Rechazada) => null,
            (SolicitudEstado.CamaAsignada, SolicitudEstado.Pendiente) => null,    // liberar la reserva
            (SolicitudEstado.CamaAsignada, SolicitudEstado.Ingresada) => null,
            (SolicitudEstado.CamaAsignada, SolicitudEstado.Cancelada) => null,
            (SolicitudEstado.CamaAsignada, SolicitudEstado.Rechazada) =>
                "Una solicitud con cama asignada no se rechaza; libera primero la reserva.",
            _ => $"Una solicitud no puede pasar de {Nombre(desde)} a {Nombre(hacia)}.",
        };
    }

    public static bool EsTerminal(SolicitudEstado estado) =>
        estado is SolicitudEstado.Ingresada or SolicitudEstado.Cancelada or SolicitudEstado.Rechazada;

    /// <summary>
    /// Unica salida de una solicitud ya ingresada: anular el ingreso hecho por error antes de que enfermeria reciba al
    /// paciente (usuario, 2026-12-17). No pasa por <see cref="Validar"/> para que nadie cancele un ingreso por otra via.
    /// </summary>
    public static string? ValidarAnulacion(SolicitudEstado estado) =>
        estado == SolicitudEstado.Ingresada ? null : $"La solicitud esta {Nombre(estado)}: no hay un ingreso que anular.";

    /// <summary>La prioridad Inmediata solo sale de Urgencias, Quirofano o UCI (doc 3 seccion 2).</summary>
    public static string? ValidarPrioridad(SolicitudOrigen origen, SolicitudPrioridad prioridad) =>
        prioridad == SolicitudPrioridad.Inmediata
        && origen is not (SolicitudOrigen.Urgencias or SolicitudOrigen.Quirofano or SolicitudOrigen.Uci)
            ? "La prioridad inmediata solo aplica a pacientes que vienen de urgencias, cirugia o UCI."
            : null;

    public static string Nombre(SolicitudEstado estado) => estado switch
    {
        SolicitudEstado.Pendiente => "Pendiente",
        SolicitudEstado.CamaAsignada => "Cama asignada",
        SolicitudEstado.Ingresada => "Ingresada",
        SolicitudEstado.Cancelada => "Cancelada",
        SolicitudEstado.Rechazada => "Rechazada",
        _ => estado.ToString(),
    };
}
