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

    // ---------- Ola 4B ----------

    /// <summary>Estilo del chip de nivel con el color de DefinicionJson.niveles (solo #hex; otro valor = gris).</summary>
    public static string EstiloNivel(string? color)
    {
        var c = color is { Length: 4 or 7 } && color[0] == '#' && color[1..].All(Uri.IsHexDigit) ? color : "#64748b";
        return $"background:{c};border-color:{c};color:#fff";
    }

    public static string Nivel(int? nivel, string? nombre) => nivel is int n ? $"N{n}{(string.IsNullOrWhiteSpace(nombre) ? "" : " " + nombre)}" : "-";

    public static string Poblacion(PoblacionTriaje p) => p switch
    {
        PoblacionTriaje.General => "General",
        PoblacionTriaje.Adulto => "Adulto",
        PoblacionTriaje.Pediatria => "Pediatria",
        PoblacionTriaje.Obstetricia => "Obstetricia",
        PoblacionTriaje.Trauma => "Trauma",
        _ => p.ToString(),
    };

    public static string TipoTriaje(TriajeTipo t) => t switch
    {
        TriajeTipo.Inicial => "Inicial",
        TriajeTipo.Reevaluacion => "Reevaluacion",
        TriajeTipo.Override => "Cambio de nivel",
        _ => t.ToString(),
    };

    public static string Severidad(AlertaSeveridad s) => s switch
    {
        AlertaSeveridad.Critica => "Critica",
        AlertaSeveridad.Advertencia => "Advertencia",
        _ => "Info",
    };

    public static string EstadoAlerta(AlertaEstado e) => e switch
    {
        AlertaEstado.Abierta => "Abierta",
        AlertaEstado.Acusada => "Acusada",
        AlertaEstado.Escalada => "Escalada",
        AlertaEstado.Cerrada => "Cerrada",
        _ => e.ToString(),
    };

    /// <summary>D33/C9: causa de la notificacion obligatoria (PayloadJson.causa). Solo se llama con urgencias.ver_casos_sensibles.</summary>
    public static string? CausaNotificacion(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(payloadJson);
            if (!doc.RootElement.TryGetProperty("causa", out var c) || c.ValueKind != System.Text.Json.JsonValueKind.String) return null;
            return string.Join(" y ", (c.GetString() ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim() switch
            {
                "violencia" => "sospecha de violencia",
                "conducta_suicida" => "conducta suicida",
                var otro => otro,
            }));
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>C13 (cierra D-3B-6): texto de las acciones de urgencias en EpisodioTimeline (8.1).</summary>
    public static readonly IReadOnlyDictionary<string, string> EtiquetasTimeline = new Dictionary<string, string>
    {
        ["urgencias.prealerta.crear"] = "Prealerta registrada",
        ["urgencias.prealerta.identificar"] = "Prealerta identificada",
        ["urgencias.llegada"] = "Llegada a urgencias",
        ["urgencias.ubicar"] = "Ubicado en box",
        ["urgencias.mover"] = "Cambio de box",
        ["urgencias.liberar"] = "Sale a sala de espera",
        ["urgencias.nn.solicitar_reconciliacion"] = "Solicitud de reconciliacion NN",
        ["urgencias.nn.confirmar_reconciliacion"] = "Reconciliacion NN confirmada",
        ["urgencias.nn.cancelar_reconciliacion"] = "Solicitud de reconciliacion NN cancelada",
        ["urgencias.atencion_iniciar"] = "Inicio de la atencion medica",
        ["urgencias.reserva_liberada"] = "Reserva de box liberada",
        ["urgencias.reserva_trauma_vencida"] = "Reserva de box vencida (la prealerta no llego)",
    };

    /// <summary>Ola 5B (D-5A-11): las claves de codigo del tablero y del DTO se muestran con el nombre del catalogo.</summary>
    public static string NombreCodigo(string clave, IReadOnlyDictionary<string, string>? nombres) =>
        nombres is not null && nombres.TryGetValue(clave, out var n) ? n : clave;

    /// <summary>F10/O6: sin fila vigente la unidad esta en Verde implicito.</summary>
    public static string Saturacion(SaturacionNivel? nivel) => nivel switch
    {
        null => "Verde (sin declaracion)",
        SaturacionNivel.Verde => "Verde",
        SaturacionNivel.Amarilla => "Amarilla",
        SaturacionNivel.Roja => "Roja",
        SaturacionNivel.Negra => "Negra",
        _ => nivel.ToString()!,
    };

    public static string EstiloSaturacion(SaturacionNivel? nivel) => nivel switch
    {
        SaturacionNivel.Amarilla => "background:#fef9c3;border-color:#facc15;color:#713f12",
        SaturacionNivel.Roja => "background:#fee2e2;border-color:#ef4444;color:#7f1d1d",
        SaturacionNivel.Negra => "background:#111827;border-color:#111827;color:#fff",
        _ => "background:#dcfce7;border-color:#22c55e;color:#14532d",
    };

    public static readonly SaturacionNivel[] NivelesSaturacion = [SaturacionNivel.Verde, SaturacionNivel.Amarilla, SaturacionNivel.Roja, SaturacionNivel.Negra];
}
