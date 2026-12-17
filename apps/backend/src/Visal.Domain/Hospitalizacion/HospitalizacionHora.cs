using System.Globalization;
using System.Text.Json;

namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Hora de Bogota para lo que la sede ve como "hoy" o "el turno": reporte diario, conteo fisico y turnos. La BD guarda UTC,
/// asi que nadie calcula estas fechas por su cuenta.
/// </summary>
public static class HospitalizacionHora
{
    /// <summary>Tambien la usan los episodios y el cierre domiciliario: un solo sitio resuelve la zona.</summary>
    public static TimeZoneInfo Bogota { get; } = Zona();

    public static DateTimeOffset Local(DateTimeOffset instante) => TimeZoneInfo.ConvertTime(instante, Bogota);

    /// <summary>
    /// Turno en curso y la fecha en que empezo: a las 02:00 sigue corriendo el turno de noche del dia anterior. null si
    /// <paramref name="turnosJson"/> no es valido.
    /// </summary>
    public static (DateOnly Fecha, string Turno)? TurnoEn(DateTimeOffset instante, string? turnosJson)
    {
        if (HospitalizacionPolicyValidator.ValidarTurnos(turnosJson).Count > 0) return null;
        using var doc = JsonDocument.Parse(turnosJson!);
        var turnos = doc.RootElement.EnumerateArray()
            .Select(t => (Nombre: t.GetProperty("nombre").GetString()!.Trim(),
                Inicio: TimeOnly.ParseExact(t.GetProperty("inicio").GetString()!, "HH:mm", CultureInfo.InvariantCulture)))
            .OrderBy(t => t.Inicio).ToList();
        var local = Local(instante).DateTime;
        var (fecha, hora) = (DateOnly.FromDateTime(local), TimeOnly.FromDateTime(local));
        return turnos.FindLastIndex(t => t.Inicio <= hora) is var i and >= 0
            ? (fecha, turnos[i].Nombre)
            : (fecha.AddDays(-1), turnos[^1].Nombre);
    }

    /// <summary>Turnos de la politica en orden de hora; vacio si el JSON no es valido.</summary>
    public static IReadOnlyList<(string Nombre, TimeOnly Inicio)> Turnos(string? turnosJson)
    {
        if (HospitalizacionPolicyValidator.ValidarTurnos(turnosJson).Count > 0) return [];
        using var doc = JsonDocument.Parse(turnosJson!);
        return doc.RootElement.EnumerateArray()
            .Select(t => (Nombre: t.GetProperty("nombre").GetString()!.Trim(),
                Inicio: TimeOnly.ParseExact(t.GetProperty("inicio").GetString()!, "HH:mm", CultureInfo.InvariantCulture)))
            .OrderBy(t => t.Inicio).ToList();
    }

    /// <summary>Instante (UTC) en que empieza el turno de esa fecha local.</summary>
    public static DateTimeOffset InicioTurno(DateOnly fecha, TimeOnly inicio)
    {
        var local = fecha.ToDateTime(inicio);
        return new DateTimeOffset(local, Bogota.GetUtcOffset(local)).ToUniversalTime();
    }

    private static TimeZoneInfo Zona()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Bogota"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time"); }
    }
}
