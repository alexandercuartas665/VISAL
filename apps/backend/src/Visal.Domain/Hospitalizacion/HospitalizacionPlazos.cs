namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Valores por defecto de los plazos que aprobo el usuario (decision 5 y los dos de la reserva). El valor que rige es
/// el de <c>HospitalizacionPolicy</c>, editable por sede.
/// </summary>
public static class HospitalizacionPlazos
{
    /// <summary>Horas que se muestra la marca de caida reciente (D33).</summary>
    public const int CaidaRecienteHoras = 24;
    /// <summary>Horas que dura la reserva de una cohorte antes de vencer (D37).</summary>
    public const int ReservaCohorteHoras = 4;
    /// <summary>Retraso desde el que un fallecimiento exige motivo de registro tardio (D40).</summary>
    public const int FallecimientoTardioHoras = 6;
    /// <summary>Minutos sin confirmar la recepcion de un traslado antes de alertar a la unidad destino (D27).</summary>
    public const int TrasladoSinRecibirMin = 60;
    /// <summary>Minutos con la cama reservada sin que llegue el paciente antes de avisar (usuario, 2026-12-17).</summary>
    public const int ReservaAvisoMin = 120;
    /// <summary>Minutos para liberar la reserva sola y devolver la solicitud a la cola.</summary>
    public const int ReservaLiberaMin = 240;

    /// <summary>true si el fallecimiento se registra con mas retraso del permitido y por eso exige motivo.</summary>
    public static bool FallecimientoEsTardio(DateTimeOffset horaReal, DateTimeOffset registro, int horas = FallecimientoTardioHoras) =>
        registro - horaReal > TimeSpan.FromHours(horas);
}
