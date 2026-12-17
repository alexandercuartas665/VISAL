namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Valores por defecto de los cuatro plazos de la decision 5 (aprobada por el usuario el 2026-12-16). El valor que rige es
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

    /// <summary>true si el fallecimiento se registra con mas retraso del permitido y por eso exige motivo.</summary>
    public static bool FallecimientoEsTardio(DateTimeOffset horaReal, DateTimeOffset registro, int horas = FallecimientoTardioHoras) =>
        registro - horaReal > TimeSpan.FromHours(horas);
}
