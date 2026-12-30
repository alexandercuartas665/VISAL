using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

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

    /// <summary>R-fix O-R-4: clave interna del hito legible ("toma_lactato" -> "Toma lactato"); la clave no cambia.</summary>
    public static string HitoLegible(string? hito)
    {
        var t = (hito ?? "").Replace('_', ' ').Trim();
        return t.Length == 0 ? "-" : char.ToUpperInvariant(t[0]) + t[1..];
    }

    /// <summary>R-fix H-R-5: " por [nombre]" o vacio si no se conoce.</summary>
    public static string Por(string? nombre) => string.IsNullOrWhiteSpace(nombre) ? "" : " por " + nombre;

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

    /// <summary>8G (V3): con triaje abreviado vigente manda el color fijo del abreviado; si no, el color del nivel.</summary>
    public static string EstiloChip(string? nivelColor, ColorAbreviado? abreviado) =>
        EstiloNivel(abreviado is ColorAbreviado c ? HexAbreviado(c) : nivelColor);

    /// <summary>8G (O-8G-1, cierre C2): color de pantalla fijo del abreviado (no el del nivel del protocolo); vive en la
    /// UI, Domain solo guarda el codigo del color.</summary>
    public static string HexAbreviado(ColorAbreviado c) => c switch
    {
        ColorAbreviado.Rojo => "#dc2626",
        ColorAbreviado.Amarillo => "#ca8a04",
        ColorAbreviado.Verde => "#16a34a",
        ColorAbreviado.Negro => "#111827",
        _ => "#6b7280",
    };

    /// <summary>8G (V3): "AMARILLO - abreviado" con triaje abreviado vigente; si no, el nivel ("N3 Urgencia").</summary>
    public static string TextoChip(int? nivel, string? nombre, ColorAbreviado? abreviado) =>
        abreviado is ColorAbreviado c ? $"{TriajeAbreviado.Etiqueta(c)} - abreviado" : Nivel(nivel, nombre);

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

    /// <summary>H-C2-2: chip del paciente NN; reconciliado conserva la marca historica con otro texto.</summary>
    public static string? ChipNn(bool esNn, DateTimeOffset? nnReconciliadoEn) =>
        !esNn ? null : nnReconciliadoEn is null ? "NN" : "NN reconciliado";

    /// <summary>H-C2-2: borde morado de la tarjeta solo mientras el NN sigue sin identificar.</summary>
    public static bool NnSinIdentificar(bool esNn, DateTimeOffset? nnReconciliadoEn) => esNn && nnReconciliadoEn is null;

    /// <summary>R-fix O-R-6: estado legible; la prealerta desviada dice "Desviada a [hospital]" en vez de "Cancelado".</summary>
    public static string EstadoDe(Visal.Application.Urgencias.UrgenciasEpisodioDto d) =>
        d.DesviadaA is { } h ? Visal.Application.Urgencias.UrgenciasEpisodioService.MotivoDesvio(h) : Estado(d.Episodio.Estado);

    /// <summary>R-fix O-R-9 (C-RF-4): largo de la descripcion del NN (se guarda en el nombre provisional del paciente).</summary>
    public const int NnDescripcionMax = 76;
    public const string NnDescripcionAyuda = "Maximo 76 caracteres (se guarda en el nombre provisional del NN)";

    public static string TipoTriaje(TriajeTipo t) => t switch
    {
        TriajeTipo.Inicial => "Inicial",
        TriajeTipo.Reevaluacion => "Reevaluacion",
        TriajeTipo.Override => "Cambio de nivel",
        TriajeTipo.Abreviado => "Abreviado (Desastre)",
        _ => t.ToString(),
    };

    /// <summary>
    /// S1-fix (menor): motivo de consulta a precargar en el formulario de triaje. Reevaluacion: el de las respuestas del triaje
    /// vigente si lo trae; si no (o en el triaje inicial, respuestasVigente null), el de la llegada. null = nada que precargar.
    /// </summary>
    public static string? MotivoParaTriaje(string? respuestasVigente, string? motivoIngreso, string campo)
    {
        if (!string.IsNullOrWhiteSpace(respuestasVigente))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(respuestasVigente);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && doc.RootElement.TryGetProperty(campo, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(v.GetString()))
                    return v.GetString();
            }
            catch (System.Text.Json.JsonException) { }
        }
        return string.IsNullOrWhiteSpace(motivoIngreso) ? null : motivoIngreso;
    }

    /// <summary>S1-fix (menor): contador de la descripcion del NN; al tope cambia de color y lo dice (el corte sigue siendo el maxlength).</summary>
    public static string ContadorNn(string? descripcion)
    {
        var n = (descripcion ?? "").Length;
        return n >= NnDescripcionMax
            ? $"{n} / {NnDescripcionMax} - Se alcanzo el maximo. {NnDescripcionAyuda}"
            : $"{n} / {NnDescripcionMax} - {NnDescripcionAyuda}";
    }

    public static string ClaseContadorNn(string? descripcion) =>
        (descripcion ?? "").Length >= NnDescripcionMax ? "text-warning fw-semibold" : "text-muted";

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

    /// <summary>R-fix H-R-9 (Q-RF-2 a): responsable de la alerta: el rol si lo hay; si no, la unidad (sin cambiar el ruteo).</summary>
    public static string Para(Visal.Application.AlertasClinicas.AlertaClinicaDto a) =>
        RolDestino(a) ?? (a.Modulo == AlertaModulo.Hospitalizacion ? "la unidad de hospitalizacion" : "la unidad de urgencias");

    /// <summary>
    /// Ola 8D (U9, P3): rol destino de la alerta para el chip "Para: rol". DestinatarioRol si la alerta nacio con el; si no,
    /// payload.rol (alertas de ingreso ya abiertas, donde Capa 20 no permite cambiar el destinatario).
    /// </summary>
    public static string? RolDestino(Visal.Application.AlertasClinicas.AlertaClinicaDto a)
    {
        if (!string.IsNullOrWhiteSpace(a.DestinatarioRol)) return a.DestinatarioRol;
        if (string.IsNullOrWhiteSpace(a.PayloadJson)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(a.PayloadJson);
            return doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("rol", out var r)
                && r.ValueKind == System.Text.Json.JsonValueKind.String && !string.IsNullOrWhiteSpace(r.GetString()) ? r.GetString() : null;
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
        // Ola 6B: acciones de la Ola 6A auditadas sobre el episodio (sin datos sensibles en la auditoria, G16).
        ["urgencias.cerrar"] = "Egreso de urgencias",
        ["urgencias.cerrar_fallecimiento"] = "Fallecimiento registrado",
        ["urgencias.egreso_menor_autorizar"] = "Egreso de menor sin acompanante autorizado",
        ["urgencias.cerrar_hijo_rechazado"] = "Intento de traspaso con episodio hijo (no disponible)",
        ["urgencias.aviso_autoridad"] = "Aviso a la autoridad registrado",
        ["urgencias.evaluacion_psiquiatrica"] = "Evaluacion psiquiatrica registrada",
        ["urgencias.reconsulta_detectada"] = "Reconsulta en menos de 72 h",
        ["urgencias.reconsulta_misma_causa"] = "Reconsulta marcada por el medico",
        ["urgencias.observacion_pasar"] = "Pasa a observacion",
        ["urgencias.reabrir_ingreso_anulado"] = "Vuelve a urgencias: se anulo el ingreso a hospitalizacion",
        // IMP-141: acciones auditadas sobre el episodio que salian con la clave cruda en el historial.
        ["urgencias.cerrar_ingreso_cama"] = "Ingreso a cama de hospitalizacion (cierra urgencias)",
        ["urgencias.comunicacion_familia"] = "Comunicacion a la familia registrada",
        ["urgencias.entrega_cuerpo"] = "Entrega del cuerpo registrada",
        ["urgencias.prealerta.desviar"] = "Prealerta desviada a otro hospital",
        // IMP-141 (punto 17): acciones de la solicitud de cama pedida desde este episodio.
        ["hospitalizacion.solicitar"] = "Decision de hospitalizar: cama pedida",
        ["hospitalizacion.asignar_cama"] = "Cama reservada",
        ["hospitalizacion.contingencia_forzada"] = "Cama de contingencia asignada",
        ["hospitalizacion.liberar_reserva"] = "Reserva de cama liberada",
        ["hospitalizacion.renovar_reserva"] = "Reserva de cama renovada",
        ["hospitalizacion.solicitud_prioridad"] = "Prioridad de la solicitud de cama cambiada",
        ["hospitalizacion.solicitud_requisitos"] = "Requisitos de la solicitud de cama cambiados",
        ["hospitalizacion.solicitud_cancelar"] = "Solicitud de cama cancelada",
        ["hospitalizacion.solicitud_rechazar"] = "Solicitud de cama rechazada",
        ["hospitalizacion.ingresar"] = "Ingreso a la cama de hospitalizacion",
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

    // ---------- Ola 6B ----------

    public static string TipoEgreso(EpisodioTipoEgreso? t) => t switch
    {
        EpisodioTipoEgreso.AltaMedica => "Alta medica",
        EpisodioTipoEgreso.AltaVoluntaria => "Alta voluntaria",
        EpisodioTipoEgreso.Traslado => "Traslado a otra institucion",
        EpisodioTipoEgreso.Remision => "Remision",
        EpisodioTipoEgreso.Fallecimiento => "Fallecimiento",
        EpisodioTipoEgreso.Abandono => "Abandono (se fue sin alta)",
        EpisodioTipoEgreso.Fuga => "Fuga",
        EpisodioTipoEgreso.CierreContractual => "Cierre contractual",
        EpisodioTipoEgreso.Hospitalizacion => "Hospitalizacion (ingreso a cama)",
        null => "-",
        _ => t.ToString()!,
    };

    /// <summary>Egresos que ofrece urgencias (Q1 b: sin episodio hijo). Las reglas por estado las decide el servicio (G4).
    /// Hospitalizacion no se ofrece: la registra solo el ingreso a cama (cierre de la Ola 8, C1, D21).</summary>
    public static readonly EpisodioTipoEgreso[] TiposEgreso =
    [
        EpisodioTipoEgreso.AltaMedica, EpisodioTipoEgreso.AltaVoluntaria, EpisodioTipoEgreso.Traslado, EpisodioTipoEgreso.Remision,
        EpisodioTipoEgreso.Fallecimiento, EpisodioTipoEgreso.Abandono, EpisodioTipoEgreso.Fuga,
    ];

    public static bool PideDestino(EpisodioTipoEgreso t) => t is EpisodioTipoEgreso.Traslado or EpisodioTipoEgreso.Remision;

    /// <summary>
    /// Texto de una clave de Egreso.Pendientes (la calcula el servicio; la UI no la recalcula). Las de casos sensibles
    /// (D33/C9) se muestran neutras sin urgencias.ver_casos_sensibles.
    /// </summary>
    public static string Pendiente(string clave, bool sensibles, bool cerrado) => clave switch
    {
        "avisoAutoridadMenor" => cerrado ? "Menor sin acompanante: falta registrar el aviso a la autoridad."
            : "Menor sin acompanante: el alta, el alta voluntaria y la remision exigen el aviso a la autoridad, el documento firmado y el permiso de autorizar.",
        "reporteViolencia" => sensibles ? "Sospecha de violencia: falta registrar el reporte a la autoridad." : "Notificacion obligatoria pendiente.",
        "evaluacionPsiquiatrica" => sensibles
            ? (cerrado ? "Conducta suicida: el traslado quedo sin evaluacion psiquiatrica registrada." : "Conducta suicida: el alta medica exige la evaluacion psiquiatrica registrada.")
            : "Valoracion pendiente (caso sensible).",
        "hcAbierta" => cerrado ? "Quedo una historia clinica abierta del episodio." : "Hay una historia clinica abierta del episodio: el alta medica exige cerrarla.",
        "documentoResponsabilidad" => "Alta voluntaria sin documento de responsabilidad firmado.",
        _ => clave,
    };

    public static string MotivoAviso(Visal.Application.Urgencias.AvisoAutoridadMotivo m) => m switch
    {
        Visal.Application.Urgencias.AvisoAutoridadMotivo.MenorSinAcompanante => "Menor sin acompanante",
        Visal.Application.Urgencias.AvisoAutoridadMotivo.Violencia => "Sospecha de violencia",
        _ => m.ToString(),
    };

    /// <summary>R-fix D50: calidad de quien recibe el cuerpo.</summary>
    public static string CalidadEntrega(Visal.Application.Urgencias.EntregaCuerpoCalidad c) => c switch
    {
        Visal.Application.Urgencias.EntregaCuerpoCalidad.Familiar => "Familiar",
        Visal.Application.Urgencias.EntregaCuerpoCalidad.MedicinaLegal => "Medicina Legal",
        Visal.Application.Urgencias.EntregaCuerpoCalidad.Funeraria => "Funeraria",
        _ => "Otro",
    };

    public static readonly Visal.Application.Urgencias.EntregaCuerpoCalidad[] CalidadesEntrega =
    [
        Visal.Application.Urgencias.EntregaCuerpoCalidad.Familiar, Visal.Application.Urgencias.EntregaCuerpoCalidad.MedicinaLegal,
        Visal.Application.Urgencias.EntregaCuerpoCalidad.Funeraria, Visal.Application.Urgencias.EntregaCuerpoCalidad.Otro,
    ];

    /// <summary>
    /// S1-fix O-S1F-2: aviso tras registrar la entrega del cuerpo. Solo dice que el box paso a Limpieza cuando el episodio
    /// tenia box retenido (mismo criterio que el servicio: ubicacion vigente que no es reserva); sin box no se libera nada.
    /// </summary>
    public static string MensajeEntregaCuerpo(string? boxCodigo) =>
        string.IsNullOrWhiteSpace(boxCodigo)
            ? "Entrega del cuerpo registrada."
            : $"Entrega del cuerpo registrada: el box {boxCodigo} paso a limpieza.";

    /// <summary>
    /// S1-fix O-S1F-1: que recarga el panel de Saturacion. El historial del dia cambia con la unidad o el nivel vigente; la
    /// seccion "Alertas de la unidad" ademas se recarga cuando la pagina avisa un acuse desde la banda (contador de acuses).
    /// </summary>
    public static (bool Historial, bool Alertas) RecargaSaturacion((Guid Unidad, Guid? Vigente) cargado, (Guid Unidad, Guid? Vigente) actual,
        int acusesCargados, int acuses)
    {
        var historial = cargado != actual;
        return (historial, historial || acusesCargados != acuses);
    }

    /// <summary>IMP-159: motivo, observaciones o resumen de prealerta; "Reservado" si es de un caso sensible y quien consulta no puede verlo.</summary>
    public static string TextoReservable(string? motivo, bool reservado) => reservado ? "Reservado" : Vacio(motivo) ?? "-";

    /// <summary>R-fix H-R-12: nombre del tipo de violencia (solo se pinta con urgencias.ver_casos_sensibles).</summary>
    public static string TipoViolencia(ViolenciaTipo t) => t switch
    {
        ViolenciaTipo.Sexual => "Sexual",
        ViolenciaTipo.Intrafamiliar => "Intrafamiliar",
        ViolenciaTipo.ContraMujer => "Contra la mujer",
        ViolenciaTipo.ContraMenor => "Contra menor de edad",
        ViolenciaTipo.Interpersonal => "Interpersonal",
        ViolenciaTipo.Otra => "Otra",
        _ => t.ToString(),
    };

    public static readonly ViolenciaTipo[] TiposViolencia =
        [ViolenciaTipo.Sexual, ViolenciaTipo.Intrafamiliar, ViolenciaTipo.ContraMujer, ViolenciaTipo.ContraMenor, ViolenciaTipo.Interpersonal, ViolenciaTipo.Otra];

    /// <summary>Valor del select ("" = sin especificar).</summary>
    public static ViolenciaTipo? TipoViolenciaDe(string? valor) => Enum.TryParse<ViolenciaTipo>(valor, out var t) && Enum.IsDefined(t) ? t : null;
}
