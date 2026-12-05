using Visal.Domain.Entities;

namespace Visal.SuperAdmin.Components.Urgencias;

/// <summary>Capa 8 Ola 3B: textos y formato de hora de la operacion de urgencias (hora de Colombia, UTC-5 fijo).</summary>
internal static class UrgenciasUi
{
    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    public static DateTimeOffset ABogota(DateTimeOffset t) => t.ToOffset(Bogota);
    public static string Hora(DateTimeOffset? t) => t is { } v ? ABogota(v).ToString("HH:mm") : "-";
    public static string FechaHora(DateTimeOffset? t) => t is { } v ? ABogota(v).ToString("yyyy-MM-dd HH:mm") : "-";

    /// <summary>Valor de un input datetime-local en hora de Colombia.</summary>
    public static string ParaInput(DateTimeOffset t) => ABogota(t).ToString("yyyy-MM-ddTHH:mm");

    /// <summary>Lee un datetime-local como hora de Colombia. Null si viene vacio o no es fecha.</summary>
    public static DateTimeOffset? DeInput(string? valor) =>
        DateTime.TryParse(valor, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)
            ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Unspecified), Bogota)
            : null;

    /// <summary>Cronometro hh:mm (o "Nd hh:mm") desde un evento.</summary>
    public static string Transcurrido(DateTimeOffset? desde, DateTimeOffset ahora)
    {
        if (desde is not { } d) return "-";
        var t = ahora - d;
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours:00}:{t.Minutes:00}" : $"{(int)t.TotalHours:00}:{t.Minutes:00}";
    }

    public static string Duracion(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours:00}:{t.Minutes:00}" : $"{(int)t.TotalHours:00}:{t.Minutes:00}";

    public static string Mecanismo(MecanismoLlegada? m) => m switch
    {
        MecanismoLlegada.Espontaneo => "Espontaneo",
        MecanismoLlegada.AmbulanciaBasica => "Ambulancia basica",
        MecanismoLlegada.AmbulanciaMedicalizada => "Ambulancia medicalizada",
        MecanismoLlegada.Remitido => "Remitido",
        MecanismoLlegada.TrasladoInterno => "Traslado interno",
        MecanismoLlegada.Policia => "Policia",
        MecanismoLlegada.NacidoEnLaUnidad => "Nacido en la unidad",
        MecanismoLlegada.Otro => "Otro",
        _ => "-",
    };

    /// <summary>Mecanismos que se ofrecen en los formularios (NacidoEnLaUnidad es D42, Ola 8).</summary>
    public static readonly MecanismoLlegada[] Mecanismos =
    [
        MecanismoLlegada.Espontaneo, MecanismoLlegada.AmbulanciaBasica, MecanismoLlegada.AmbulanciaMedicalizada,
        MecanismoLlegada.Remitido, MecanismoLlegada.TrasladoInterno, MecanismoLlegada.Policia, MecanismoLlegada.Otro,
    ];

    public static bool EsAmbulancia(MecanismoLlegada m) => m is MecanismoLlegada.AmbulanciaBasica or MecanismoLlegada.AmbulanciaMedicalizada;

    public static string Estado(EpisodioEstado e) => e switch
    {
        EpisodioEstado.Planned => "Prealerta",
        EpisodioEstado.Arrived => "En urgencias",
        EpisodioEstado.Triaged => "Triado",
        EpisodioEstado.InProgress => "En atencion",
        EpisodioEstado.Finished => "Egresado",
        EpisodioEstado.Cancelled => "Cancelado",
        EpisodioEstado.EnteredInError => "Anulado",
        _ => e.ToString(),
    };

    public static string EstadoBox(LocationEstado e) => e switch
    {
        LocationEstado.Disponible => "Libre",
        LocationEstado.Ocupada => "Ocupado",
        LocationEstado.Reservada => "Reservado",
        LocationEstado.Limpieza => "En limpieza",
        LocationEstado.Bloqueada => "Bloqueado",
        LocationEstado.Mantenimiento => "Mantenimiento",
        LocationEstado.Aislamiento => "Aislamiento",
        _ => e.ToString(),
    };

    public static string Motivo(UbicacionMotivo m) => m switch
    {
        UbicacionMotivo.Traslado => "Traslado",
        UbicacionMotivo.CambioCama => "Cambio de box",
        UbicacionMotivo.Aislamiento => "Aislamiento",
        UbicacionMotivo.Procedimiento => "Procedimiento",
        UbicacionMotivo.Correccion => "Correccion de registro",
        _ => m.ToString(),
    };

    /// <summary>Motivos que se ofrecen al mover de box.</summary>
    public static readonly UbicacionMotivo[] MotivosMover =
        [UbicacionMotivo.Traslado, UbicacionMotivo.CambioCama, UbicacionMotivo.Aislamiento, UbicacionMotivo.Procedimiento, UbicacionMotivo.Correccion];

    public static string? Vacio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
