using Microsoft.Extensions.Logging;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 6A (doc 4 seccion 3; alcance aprobado por nivel4 2026-12-05 con G1-G18). Forma del doc 4; lo nuevo va al
/// final como opcional (D-4A-8). AbrirEpisodioHijo / TipoHijo / UnidadDestinoId se aceptan pero en la Ola 6
/// AbrirEpisodioHijo = true se RECHAZA (G1, H1: la 8.1 no permite el hijo al cerrar; decision del USUARIO).
/// SaltarLimpieza: el usuario pide dejar el box Disponible; exige ubicaciones.saltar_limpieza (lo valida tambien la 8.1).
/// </summary>
public sealed record CerrarUrgenciasCmd(Guid EpisodioId, EpisodioTipoEgreso TipoEgreso, string? DestinoEgreso, DateTimeOffset? FechaFin,
    string? Nota, bool AbrirEpisodioHijo, EpisodioTipo? TipoHijo, Guid? UnidadDestinoId,
    string? CausaMuerteCodigo = null, string? CausaMuerteNombre = null, Guid? MedicoCertificanteProfesionalId = null,   // Fallecimiento
    Guid? AutorizacionMenorDocumentoId = null,                                                                           // 2. seccion 12.2
    Guid? DocumentoResponsabilidadId = null, bool CausaSospechosa = false, string? CertificadoDane = null, bool SaltarLimpieza = false,
    string? CodigoAutorizacionMenor = null);   // IMP-152 (D29): codigo de otra persona si la politica de la sede lo exige

/// <summary>
/// Gancho de egreso (D13, firma fija del doc 4). Capa 9 (Hospitalizacion), 16 (Referencia) y 17 (cargo AU) lo
/// implementan; se registran como IEnumerable. Se invocan DESPUES del commit, en orden de registro; uno que lanza se
/// loguea y no revierte el cierre ni detiene a los demas (G2). episodioHijoId: siempre null en la Ola 6 (H1).
/// </summary>
public interface IUrgenciasEgresoListener
{
    Task OnEgresoAsync(UrgenciasEpisodioDto episodio, CerrarUrgenciasCmd cmd, Guid? episodioHijoId, CancellationToken ct);
}

/// <summary>Implementacion minima (D13): deja el egreso en el log, sin PHI (solo ids y el tipo de egreso).</summary>
public sealed class UrgenciasEgresoLoggerListener(ILogger<UrgenciasEgresoLoggerListener> log) : IUrgenciasEgresoListener
{
    public Task OnEgresoAsync(UrgenciasEpisodioDto episodio, CerrarUrgenciasCmd cmd, Guid? episodioHijoId, CancellationToken ct)
    {
        log.LogInformation("Egreso de urgencias {EpisodioId} tipo {TipoEgreso} hijo {EpisodioHijoId}", episodio.Episodio.Id, cmd.TipoEgreso, episodioHijoId);
        return Task.CompletedTask;
    }
}

/// <summary>D37 (menor sin acompanante) y D25 (violencia): motivo del aviso a la autoridad.</summary>
public enum AvisoAutoridadMotivo { MenorSinAcompanante = 0, Violencia = 1 }

/// <summary>Q8: canal (llamada, oficio, plataforma...), radicado y hora del aviso; nota opcional. Nada de esto va a la auditoria.</summary>
public sealed record RegistrarAvisoAutoridadCmd(Guid EpisodioId, AvisoAutoridadMotivo Motivo, string Canal, string Radicado, DateTimeOffset Hora, string? Nota);

/// <summary>
/// Ola 6A: tipos de alerta de urgencias que nacen en esta ola. Viven en Application (G15: Visal.Domain no se toca).
/// Las tres de egreso son "posteriores al cierre": no se cierran con el episodio ni las barre el paso 9 del worker.
/// </summary>
public static class UrgenciasEgresoAlertaTipos
{
    /// <summary>G5: causa violenta o sospechosa: no liberar el cuerpo sin autorizacion judicial (para Calidad).</summary>
    public const string CausaSospechosa = "urg.egreso_causa_sospechosa";
    /// <summary>G7 (D38): salida no prevista con conducta suicida, para Psiquiatria.</summary>
    public const string SaludMental = "urg.egreso_salud_mental";
    /// <summary>G7 (D38): salida no prevista con conducta suicida, para Trabajo Social.</summary>
    public const string TrabajoSocial = "urg.egreso_trabajo_social";
    /// <summary>G11 (D41): reconsulta en menos de 72 h; informativa al medico que dio el alta.</summary>
    public const string Reconsulta = "urg.reconsulta_72h";

    /// <summary>Alertas que sobreviven al cierre del episodio siempre (G12).</summary>
    public static readonly IReadOnlyList<string> PosterioresAlCierre = [CausaSospechosa, SaludMental, TrabajoSocial];
}

/// <summary>Q9: destino legible de una alerta de unidad (PayloadJson.para). No es un rol del tenant (rol configurable = USUARIO).</summary>
public static class UrgenciasAlertaPara
{
    public const string TrabajoSocial = "TrabajoSocial";
    public const string Psiquiatria = "Psiquiatria";
    public const string Calidad = "Calidad";
}

// ---------- DTOs (G14: opcionales al final del UrgenciasEpisodioDto) ----------

public sealed record UrgenciasFallecimientoDto(string CausaCodigo, string CausaNombre, Guid CertificanteProfesionalId, string? CertificanteNombre,
    string? CertificadoDane, bool CausaSospechosa, bool FallecidoAlLlegar,
    // R-fix R07.5 y D50 (opcionales al final): comunicacion a la familia y entrega del cuerpo (DatosExtraJson.fallecimiento).
    UrgenciasComunicacionFamiliaDto? ComunicacionFamilia = null, UrgenciasEntregaCuerpoDto? EntregaCuerpo = null);

/// <summary>
/// R-fix R07.5 (doc 2 12.4): comunicacion formal a la familia. ReceptorNombre solo viaja con urgencias.atender (null sin el
/// permiso, C-RF-3/C-RF-6); la auditoria no lo lleva.
/// </summary>
public sealed record UrgenciasComunicacionFamiliaDto(DateTimeOffset Hora, string? ReceptorNombre, string ReceptorParentesco,
    Guid ComunicadoPorProfesionalId, string? ComunicadoPorNombre, string? Nota, Guid? RegistradoPor, DateTimeOffset RegistradoEn);

/// <summary>R-fix D50: calidad de quien recibe el cuerpo.</summary>
public enum EntregaCuerpoCalidad { Familiar = 0, MedicinaLegal = 1, Funeraria = 2, Otro = 99 }

/// <summary>
/// R-fix D50: entrega del cuerpo. RecibeNombre y RecibeDocumento solo viajan con urgencias.atender (null sin el permiso,
/// C-RF-3); la auditoria no los lleva (C-RF-6).
/// </summary>
public sealed record UrgenciasEntregaCuerpoDto(DateTimeOffset Hora, string? RecibeNombre, string? RecibeDocumento, EntregaCuerpoCalidad RecibeCalidad,
    string? AutorizacionJudicial, string? Nota, Guid? RegistradoPor, DateTimeOffset RegistradoEn);

/// <summary>R-fix R07.5: hora (entre el fallecimiento y ahora), receptor y parentesco obligatorios, profesional de la sede.</summary>
public sealed record RegistrarComunicacionFamiliaCmd(Guid EpisodioId, DateTimeOffset Hora, string ReceptorNombre, string ReceptorParentesco,
    Guid ComunicadoPorProfesionalId, string? Nota);

/// <summary>R-fix D50: hora (entre el fallecimiento y ahora), quien recibe y su calidad; autorizacion judicial si la causa es sospechosa.</summary>
public sealed record RegistrarEntregaCuerpoCmd(Guid EpisodioId, DateTimeOffset Hora, string RecibeNombre, string? RecibeDocumento,
    EntregaCuerpoCalidad RecibeCalidad, string? AutorizacionJudicial, string? Nota);

public sealed record UrgenciasAvisoAutoridadDto(AvisoAutoridadMotivo Motivo, string Canal, string Radicado, DateTimeOffset Hora, string? Nota,
    Guid? PorUsuarioId, DateTimeOffset RegistradoEn);

public sealed record UrgenciasEvaluacionPsiquiatricaDto(DateTimeOffset En, Guid? PorUsuarioId, Guid? HistoriaClinicaId, string? Nota);

/// <summary>
/// Egreso y pendientes del episodio. Pendientes (claves estables para la UI): "avisoAutoridadMenor", "reporteViolencia",
/// "evaluacionPsiquiatrica", "hcAbierta", "documentoResponsabilidad". Con el episodio abierto dicen lo que falta para
/// un alta; cerrado, lo que quedo pendiente.
/// </summary>
public sealed record UrgenciasEgresoDto(EpisodioTipoEgreso? TipoEgreso, string? DestinoEgreso, DateTimeOffset? FechaFin, string? Nota,
    UrgenciasFallecimientoDto? Fallecimiento, IReadOnlyList<UrgenciasAvisoAutoridadDto> AvisosAutoridad,
    UrgenciasEvaluacionPsiquiatricaDto? EvaluacionPsiquiatrica, IReadOnlyList<string> Pendientes,
    Guid? AutorizacionMenorDocumentoId, Guid? DocumentoResponsabilidadId,
    // R-fix O-R-7 (opcional al final): nombre visible de quien registro avisos, evaluacion, comunicacion y entrega.
    IReadOnlyDictionary<Guid, string>? NombresUsuarios = null)
{
    public string? Nombre(Guid? usuarioId) => usuarioId is Guid u && NombresUsuarios is not null && NombresUsuarios.TryGetValue(u, out var n)
        && !string.IsNullOrWhiteSpace(n) ? n : null;
}

/// <summary>Ola 6B: consentimiento cerrado de una HC del paciente, para elegir el documento del egreso (Q6). DelEpisodio = la HC es de este episodio.</summary>
public sealed record UrgenciasDocumentoFirmadoDto(Guid Id, long Consecutivo, string Formato, DateTimeOffset? FechaCierre, bool DelEpisodio);

/// <summary>Ola 6B (G10): box de una unidad de observacion activa de la sede del episodio, con su estado (solo Disponible se ofrece).</summary>
public sealed record UrgenciasBoxObservacionDto(Guid BoxId, string Codigo, string UnidadNombre, LocationEstado Estado);

/// <summary>D41: episodio anterior cerrado en las ultimas 72 h; MismaCausa la marca el medico (null = sin marcar).</summary>
public sealed record UrgenciasReconsultaDto(Guid EpisodioId, string Numero, DateTimeOffset CerradoEn, Guid SucursalId, bool? MismaCausa,
    // R-fix O-R-8 (opcionales al final): nota, quien y cuando de la marca "misma causa".
    string? MismaCausaNota = null, Guid? MismaCausaPor = null, DateTimeOffset? MismaCausaEn = null, string? MismaCausaPorNombre = null,
    // R-fix H-R-13: resumen de solo lectura del episodio anterior (datos que ya existen; ni HC ni diagnosticos).
    UrgenciasResumenAnteriorDto? Resumen = null);

/// <summary>R-fix H-R-13 (USUARIO 2026-12-07): resumen del episodio anterior para la reconsulta. Solo lectura.</summary>
public sealed record UrgenciasResumenAnteriorDto(DateTimeOffset? LlegadaEn, DateTimeOffset? EgresoEn, int? NivelFinal, string? NivelNombre,
    string? NivelColor, string? MotivoConsulta, EpisodioTipoEgreso? TipoEgreso, string? DestinoEgreso, string? MedicoTratanteAlEgreso,
    IReadOnlyList<string> CodigosActivados, string? SedeNombre,
    // IMP-159 (opcional al final): el motivo del episodio anterior es de un caso sensible y no viaja.
    bool MotivoReservado = false);
