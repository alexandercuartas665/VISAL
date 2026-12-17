using Visal.Domain.Entities;

namespace Visal.Domain.Hospitalizacion;

/// <summary>Maquina de estados del traslado por recibir (Capa 9 doc 3 seccion 17.2, D27 y D37). Puro.</summary>
public static class TrasladoPendienteTransicionValidator
{
    public static bool EsAbierto(TrasladoPendienteEstado estado) =>
        estado is TrasladoPendienteEstado.EnCola or TrasladoPendienteEstado.EnTraslado;

    /// <summary>null si es valida; mensaje en espanol si no.</summary>
    /// <param name="pasoAnteriorAbierto">En una cadena, el movimiento anterior sigue sin terminar.</param>
    public static string? Validar(TrasladoPendienteEstado desde, TrasladoPendienteEstado hacia, string? motivo = null, bool pasoAnteriorAbierto = false)
    {
        if (!EsAbierto(desde)) return $"El traslado ya esta {Nombre(desde)}.";
        switch (desde, hacia)
        {
            case (TrasladoPendienteEstado.EnCola, TrasladoPendienteEstado.EnTraslado):
                return pasoAnteriorAbierto ? "Termina primero el movimiento anterior de la cadena." : null;
            case (TrasladoPendienteEstado.EnTraslado, TrasladoPendienteEstado.Recibido):
            // Un paciente que ya va en camino no vence: se avisa a la unidad destino.
            case (TrasladoPendienteEstado.EnCola, TrasladoPendienteEstado.Vencido):
                return null;
            case (_, TrasladoPendienteEstado.Cancelado):
                return string.IsNullOrWhiteSpace(motivo) ? "Indica el motivo para cancelar el traslado." : null;
            default:
                return $"Un traslado {Nombre(desde)} no puede pasar a {Nombre(hacia)}.";
        }
    }

    public static string Nombre(TrasladoPendienteEstado estado) => estado switch
    {
        TrasladoPendienteEstado.EnCola => "en cola",
        TrasladoPendienteEstado.EnTraslado => "en traslado",
        TrasladoPendienteEstado.Recibido => "recibido",
        TrasladoPendienteEstado.Cancelado => "cancelado",
        TrasladoPendienteEstado.Vencido => "vencido",
        _ => estado.ToString(),
    };
}
