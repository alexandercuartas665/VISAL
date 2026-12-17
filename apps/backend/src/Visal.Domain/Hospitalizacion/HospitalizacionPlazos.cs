namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Plazos que el doc 3 todavia no tiene como columna de <c>HospitalizacionPolicy</c> (decision 5 del plan de trabajo,
/// propuesta aplicada y confirmable). Son los valores por defecto; editarlos por sede necesita una columna por plazo,
/// que entra en la migracion aparte cuando el usuario la confirme.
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

    /// <summary>true si el fallecimiento se registra con mas retraso del permitido y por eso exige motivo.</summary>
    public static bool FallecimientoEsTardio(DateTimeOffset horaReal, DateTimeOffset registro, int horas = FallecimientoTardioHoras) =>
        registro - horaReal > TimeSpan.FromHours(horas);
}
