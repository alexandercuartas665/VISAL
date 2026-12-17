namespace Visal.Domain.Episodios;

/// <summary>
/// Hora real de un movimiento que se registra tarde (Capa 9 doc 4 D39, ajuste opcional a la Fase 8.1). Pura. Sin hora
/// real no hay nada que validar: el movimiento usa el reloj, como siempre.
/// </summary>
public static class HoraRealRegla
{
    public const string MsgFutura = "La hora real no puede ser futura.";
    public const string MsgSinMotivo = "Indica el motivo para registrar una hora distinta a la actual.";
    public const string MsgAnterior = "La hora real no puede ser anterior al movimiento previo.";

    /// <param name="noAntesDe">Inicio del estado o de la ubicacion que se cierra; null = sin limite inferior.</param>
    /// <returns>null si es valida; mensaje en espanol si no.</returns>
    public static string? Validar(DateTimeOffset? horaReal, DateTimeOffset ahora, DateTimeOffset? noAntesDe, string? motivo)
    {
        if (horaReal is not { } hora) return null;
        if (hora > ahora) return MsgFutura;
        if (string.IsNullOrWhiteSpace(motivo)) return MsgSinMotivo;
        return noAntesDe is { } minimo && hora < minimo ? MsgAnterior : null;
    }
}
