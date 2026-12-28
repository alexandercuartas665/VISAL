using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 6A (G15): datos del egreso SIN columna en doc 3, guardados en Episodio.DatosExtraJson (la bolsa de
/// extensiones por tipo de la 8.1) con ActualizarDatosExtraAsync(db). Claves de primer nivel (la 8.1 mezcla por clave):
/// - "egreso":                 { cerradoPor, nota, autorizacionMenorDocumentoId, autorizacionMenorTokenId, documentoResponsabilidadId }
/// - "fallecimiento":          { causaCodigo, causaNombre, certificanteProfesionalId, certificadoDane, causaSospechosa, fallecidoAlLlegar,
///                               comunicacionFamilia: { hora, receptorNombre, receptorParentesco, comunicadoPorProfesionalId, nota,
///                                                      registradoPor, registradoEn }   (R-fix R07.5)
///                               entregaCuerpo: { hora, recibeNombre, recibeDocumento, recibeCalidad, autorizacionJudicial, nota,
///                                                registradoPor, registradoEn } }   (R-fix D50)
/// - "pendientes":             { avisoAutoridadMenor, reporteViolencia }   (solo con el episodio cerrado; G6/G8)
/// - "avisosAutoridad":        [ { motivo, canal, radicado, hora, nota, porUsuarioId, registradoEn } ]   (append; D37/D25)
/// - "evaluacionPsiquiatrica": { en, porUsuarioId, historiaClinicaId, nota }   (D26)
/// - "reconsultaDe":           { episodioId, numero, cerradoEn, sucursalId, mismaCausa, mismaCausaNota, mismaCausaPor, mismaCausaEn }   (D41)
/// - "desvio":                 { hospital, en, porUsuarioId }   (Ola 8B-2, U10/D36: prealerta desviada con saturacion Negra)
/// - "desastre":               { codigoActivacionId, vinculadoEn }   (Ola 8B-2, D39 parcial: llegada con codigo Desastre activo)
/// La migracion futura a columnas (USUARIO) parte de esta lista. Los ids de usuario son PlatformUserId (ITenantContext.UserId).
/// </summary>
internal static class UrgenciasDatosExtra
{
    public const string Egreso = "egreso";
    public const string Fallecimiento = "fallecimiento";
    public const string Pendientes = "pendientes";
    public const string AvisosAutoridad = "avisosAutoridad";
    public const string EvaluacionPsiquiatrica = "evaluacionPsiquiatrica";
    public const string ReconsultaDe = "reconsultaDe";
    public const string Desvio = "desvio";
    public const string Desastre = "desastre";

    public const string PendAvisoMenor = "avisoAutoridadMenor";
    public const string PendReporteViolencia = "reporteViolencia";
    public const string PendEvaluacion = "evaluacionPsiquiatrica";
    public const string PendHcAbierta = "hcAbierta";
    public const string PendDocumentoResponsabilidad = "documentoResponsabilidad";

    public static JsonObject Leer(string? json)
    {
        try { return JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? []; }
        catch (JsonException) { return []; }
    }

    public static string Merge(params (string Clave, JsonNode? Valor)[] claves)
    {
        var o = new JsonObject();
        foreach (var (k, v) in claves) o[k] = v;
        return o.ToJsonString();
    }

    public static Guid? G(JsonNode? n) => Guid.TryParse(n?.ToString(), out var g) ? g : null;
    public static string? S(JsonNode? n) => n is null ? null : n.ToString() is { Length: > 0 } s ? s : null;
    public static bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public static bool? BN(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;
    public static DateTimeOffset? D(JsonNode? n) => DateTimeOffset.TryParse(n?.ToString(), null, System.Globalization.DateTimeStyles.RoundtripKind, out var d) ? d : null;
    public static string Iso(DateTimeOffset d) => d.ToUniversalTime().ToString("O");

    public static IReadOnlyList<UrgenciasAvisoAutoridadDto> Avisos(JsonObject o)
    {
        if (o[AvisosAutoridad] is not JsonArray arr) return [];
        var lista = new List<UrgenciasAvisoAutoridadDto>();
        foreach (var n in arr.OfType<JsonObject>())
        {
            if (!Enum.TryParse<AvisoAutoridadMotivo>(S(n["motivo"]), out var motivo) || D(n["hora"]) is not DateTimeOffset hora) continue;
            lista.Add(new UrgenciasAvisoAutoridadDto(motivo, S(n["canal"]) ?? "", S(n["radicado"]) ?? "", hora, S(n["nota"]),
                G(n["porUsuarioId"]), D(n["registradoEn"]) ?? hora));
        }
        return lista.OrderBy(a => a.Hora).ToList();
    }

    public static bool TieneAviso(JsonObject o, AvisoAutoridadMotivo motivo) => Avisos(o).Any(a => a.Motivo == motivo);

    public static UrgenciasEvaluacionPsiquiatricaDto? Evaluacion(JsonObject o) =>
        o[EvaluacionPsiquiatrica] is JsonObject e && D(e["en"]) is DateTimeOffset en
            ? new UrgenciasEvaluacionPsiquiatricaDto(en, G(e["porUsuarioId"]), G(e["historiaClinicaId"]), S(e["nota"]))
            : null;

    /// <summary>R-fix O-R-8: con la nota, quien y cuando de la marca; el nombre y el resumen los completa el servicio.</summary>
    public static UrgenciasReconsultaDto? Reconsulta(JsonObject o, IReadOnlyDictionary<Guid, string>? usuarios = null) =>
        o[ReconsultaDe] is JsonObject r && G(r["episodioId"]) is Guid id && D(r["cerradoEn"]) is DateTimeOffset en
            ? new UrgenciasReconsultaDto(id, S(r["numero"]) ?? "", en, G(r["sucursalId"]) ?? Guid.Empty, BN(r["mismaCausa"]),
                S(r["mismaCausaNota"]), G(r["mismaCausaPor"]), D(r["mismaCausaEn"]),
                G(r["mismaCausaPor"]) is Guid por && usuarios is not null ? usuarios.GetValueOrDefault(por) : null)
            : null;

    public const string ComunicacionFamilia = "comunicacionFamilia";
    public const string EntregaCuerpo = "entregaCuerpo";

    /// <summary>R-fix R07.5: comunicacion a la familia; sin verReceptores el nombre del receptor no viaja (C-RF-3).</summary>
    public static UrgenciasComunicacionFamiliaDto? Comunicacion(JsonObject? fo, IReadOnlyDictionary<Guid, string> profesionales, bool verReceptores) =>
        fo?[ComunicacionFamilia] is JsonObject c && D(c["hora"]) is DateTimeOffset hora && G(c["comunicadoPorProfesionalId"]) is Guid prof
            ? new UrgenciasComunicacionFamiliaDto(hora, verReceptores ? S(c["receptorNombre"]) : null, S(c["receptorParentesco"]) ?? "", prof,
                profesionales.GetValueOrDefault(prof), S(c["nota"]), G(c["registradoPor"]), D(c["registradoEn"]) ?? hora)
            : null;

    /// <summary>R-fix D50: entrega del cuerpo; sin verReceptores ni el nombre ni el documento viajan (C-RF-3).</summary>
    public static UrgenciasEntregaCuerpoDto? Entrega(JsonObject? fo, bool verReceptores) =>
        fo?[EntregaCuerpo] is JsonObject x && D(x["hora"]) is DateTimeOffset hora
            ? new UrgenciasEntregaCuerpoDto(hora, verReceptores ? S(x["recibeNombre"]) : null, verReceptores ? S(x["recibeDocumento"]) : null,
                Enum.TryParse<EntregaCuerpoCalidad>(S(x["recibeCalidad"]), out var cal) ? cal : EntregaCuerpoCalidad.Otro,
                S(x["autorizacionJudicial"]), S(x["nota"]), G(x["registradoPor"]), D(x["registradoEn"]) ?? hora)
            : null;

    /// <summary>R-fix D50: el episodio tiene registrada la entrega del cuerpo.</summary>
    public static bool TieneEntrega(JsonObject o) => o[Fallecimiento] is JsonObject fo && fo[EntregaCuerpo] is JsonObject;

    /// <summary>R-fix: ids de usuario y de profesional que el DTO del episodio necesita nombrar (una consulta por lote cada uno).</summary>
    public static (IEnumerable<Guid?> Usuarios, IEnumerable<Guid?> Profesionales) IdsANombrar(JsonObject o)
    {
        var usuarios = new List<Guid?>();
        var profesionales = new List<Guid?>();
        usuarios.AddRange(Avisos(o).Select(a => a.PorUsuarioId));
        usuarios.Add(Evaluacion(o)?.PorUsuarioId);
        if (o[ReconsultaDe] is JsonObject r) usuarios.Add(G(r["mismaCausaPor"]));
        if (o[Fallecimiento] is JsonObject fo)
        {
            profesionales.Add(G(fo["certificanteProfesionalId"]));
            if (fo[ComunicacionFamilia] is JsonObject c) { usuarios.Add(G(c["registradoPor"])); profesionales.Add(G(c["comunicadoPorProfesionalId"])); }
            if (fo[EntregaCuerpo] is JsonObject x) usuarios.Add(G(x["registradoPor"]));
        }
        return (usuarios, profesionales);
    }

    /// <summary>Ola 8B-2 (N7): hospital al que se desvio la prealerta; null si no se desvio.</summary>
    public static string? DesviadaA(JsonObject o) => o[Desvio] is JsonObject d ? S(d["hospital"]) : null;

    /// <summary>Ola 8B-2 (N8): codigo Desastre al que quedo vinculada la llegada; null si no.</summary>
    public static Guid? DesastreCodigoId(JsonObject o) => o[Desastre] is JsonObject d ? G(d["codigoActivacionId"]) : null;

    /// <summary>Usuario (PlatformUserId) que ejecuto el cierre de urgencias (Q10), o null si el episodio no se cerro por la Ola 6.</summary>
    public static Guid? CerradoPor(string? json) => Leer(json)[Egreso] is JsonObject e ? G(e["cerradoPor"]) : null;

    /// <summary>Banderas de pendientes persistidas al cerrar (G6, G8).</summary>
    public static (bool AvisoMenor, bool ReporteViolencia) PendientesCierre(JsonObject o) =>
        o[Pendientes] is JsonObject p ? (B(p[PendAvisoMenor]), B(p[PendReporteViolencia])) : (false, false);

    /// <summary>
    /// G12: tipos de alerta del episodio que siguen abiertos aunque el episodio este cerrado: las posteriores al cierre
    /// siempre; MenorSinAcompanante y NotificacionObligatoria solo con su pendiente marcado.
    /// </summary>
    public static IReadOnlyCollection<string> TiposQueSobreviven(string? json)
    {
        var (menor, violencia) = PendientesCierre(Leer(json));
        var tipos = new List<string>(UrgenciasEgresoAlertaTipos.PosterioresAlCierre);
        if (menor) tipos.Add(Visal.Domain.Urgencias.UrgenciasAlertaTipos.MenorSinAcompanante);
        if (violencia) tipos.Add(Visal.Domain.Urgencias.UrgenciasAlertaTipos.NotificacionObligatoria);
        return tipos;
    }

    /// <summary>Egreso y pendientes para el DTO (G14), calculados desde el episodio, su ingreso y la HC abierta.</summary>
    public static UrgenciasEgresoDto EgresoDto(Episodio e, UrgenciasIngreso? i, Guid? hcAbiertaId, IReadOnlyDictionary<Guid, string> profesionales,
        IReadOnlyDictionary<Guid, string>? usuarios = null, bool verReceptores = false)
    {
        var o = Leer(e.DatosExtraJson);
        var terminal = e.Estado is EpisodioEstado.Finished or EpisodioEstado.Cancelled or EpisodioEstado.EnteredInError;
        UrgenciasFallecimientoDto? f = null;
        if (o[Fallecimiento] is JsonObject fo && G(fo["certificanteProfesionalId"]) is Guid cert)
            f = new UrgenciasFallecimientoDto(S(fo["causaCodigo"]) ?? "", S(fo["causaNombre"]) ?? "", cert, profesionales.GetValueOrDefault(cert),
                S(fo["certificadoDane"]), B(fo["causaSospechosa"]), B(fo["fallecidoAlLlegar"]),
                Comunicacion(fo, profesionales, verReceptores), Entrega(fo, verReceptores));
        var avisos = Avisos(o);
        var evaluacion = Evaluacion(o);
        var eg = o[Egreso] as JsonObject;
        var pendientes = new List<string>();
        if (terminal)
        {
            var (menor, violencia) = PendientesCierre(o);
            if (menor && !avisos.Any(a => a.Motivo == AvisoAutoridadMotivo.MenorSinAcompanante)) pendientes.Add(PendAvisoMenor);
            if (violencia && !avisos.Any(a => a.Motivo == AvisoAutoridadMotivo.Violencia)) pendientes.Add(PendReporteViolencia);
            if (e.Estado == EpisodioEstado.Finished && i?.ConductaSuicida == true && evaluacion is null
                && e.TipoEgreso is EpisodioTipoEgreso.Traslado or EpisodioTipoEgreso.Remision)
                pendientes.Add(PendEvaluacion);   // Q7: la heredan como pendiente (solo aqui, no en otro episodio)
            if (e.Estado == EpisodioEstado.Finished && hcAbiertaId is not null) pendientes.Add(PendHcAbierta);
            if (e.TipoEgreso == EpisodioTipoEgreso.AltaVoluntaria && eg is not null && G(eg["documentoResponsabilidadId"]) is null)
                pendientes.Add(PendDocumentoResponsabilidad);
        }
        else if (i is not null)
        {
            if (i.MenorSinAcompanante && !avisos.Any(a => a.Motivo == AvisoAutoridadMotivo.MenorSinAcompanante)) pendientes.Add(PendAvisoMenor);
            if (i.SospechaViolencia && !avisos.Any(a => a.Motivo == AvisoAutoridadMotivo.Violencia)) pendientes.Add(PendReporteViolencia);
            if (i.ConductaSuicida && evaluacion is null) pendientes.Add(PendEvaluacion);
            if (hcAbiertaId is not null) pendientes.Add(PendHcAbierta);
        }
        return new UrgenciasEgresoDto(e.TipoEgreso, e.DestinoEgreso, e.FechaFin, eg is null ? null : S(eg["nota"]), f, avisos, evaluacion, pendientes,
            eg is null ? null : G(eg["autorizacionMenorDocumentoId"]), eg is null ? null : G(eg["documentoResponsabilidadId"]), usuarios);
    }
}
