using Visal.Domain.Enums;

namespace Visal.Domain.GobiernoClinico;

/// <summary>Datos que decide una transicion de <see cref="ProtocoloEstado"/> (los pone el servicio, no la UI).</summary>
/// <param name="ViaAprobacionClinica">true solo cuando la transicion la ejecuta IAprobacionClinicaService.</param>
/// <param name="PermitirNoAprobado">UrgenciasPolicy.PermitirProtocoloNoAprobado (o el equivalente de la capa).</param>
/// <param name="HabilitadoProduccion">UrgenciasPolicy.HabilitadoProduccion (o el equivalente de la capa).</param>
/// <param name="TieneUsos">true si la version ya tiene registros asociados (p. ej. triajes): queda inmutable.</param>
public sealed record ContextoTransicionProtocolo(
    bool ViaAprobacionClinica = false,
    bool PermitirNoAprobado = false,
    bool HabilitadoProduccion = false,
    bool TieneUsos = false);

/// <summary>
/// Capa 8 doc 3 seccion 2 (reglas de transicion), compartido con Capa 9. Puro: sin BD ni DI. Transiciones validas:
/// Borrador -> Aprobado solo via aprobacion clinica; Aprobado -> Activo; Borrador -> Activo solo con
/// PermitirNoAprobado y sin produccion; Activo -> Retirado; Aprobado -> Borrador (una edicion pide nueva aprobacion)
/// solo si la version no tiene usos. Retirado es terminal. Cualquier otra transicion se rechaza.
/// </summary>
public static class ProtocoloEstadoValidator
{
    /// <summary>Devuelve null si la transicion es valida, o el motivo del rechazo (en espanol).</summary>
    public static string? Validar(ProtocoloEstado desde, ProtocoloEstado hacia, ContextoTransicionProtocolo ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        if (desde == hacia) { return $"La version ya esta en estado {desde}."; }
        if (desde == ProtocoloEstado.Retirado) { return "Una version retirada no cambia de estado."; }

        return (desde, hacia) switch
        {
            (ProtocoloEstado.Borrador, ProtocoloEstado.Aprobado) => ctx.ViaAprobacionClinica
                ? null
                : "Solo un aprobador clinico puede aprobar la version (servicio de aprobacion clinica).",
            (ProtocoloEstado.Aprobado, ProtocoloEstado.Activo) => null,
            (ProtocoloEstado.Borrador, ProtocoloEstado.Activo) => ValidarActivarBorrador(ctx),
            (ProtocoloEstado.Activo, ProtocoloEstado.Retirado) => null,
            (ProtocoloEstado.Aprobado, ProtocoloEstado.Borrador) => ctx.TieneUsos
                ? "La version ya tiene registros asociados y no vuelve a borrador; cree una version nueva."
                : null,
            _ => $"Transicion no permitida: {desde} -> {hacia}.",
        };
    }

    private static string? ValidarActivarBorrador(ContextoTransicionProtocolo ctx)
    {
        if (!ctx.PermitirNoAprobado)
        {
            return "La version no esta aprobada. Solo se activa un borrador si la politica permite protocolos no aprobados.";
        }
        return ctx.HabilitadoProduccion
            ? "Con la politica en produccion no se puede activar una version no aprobada."
            : null;
    }
}
