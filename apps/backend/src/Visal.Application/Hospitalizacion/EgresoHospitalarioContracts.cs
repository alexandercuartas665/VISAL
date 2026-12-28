using Microsoft.Extensions.Logging;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Egreso hospitalario en tres hitos (Capa 9 doc 3 seccion 7, doc 4 seccion 3, D9): alta medica, salida fisica y cierre
/// administrativo, con la lista de egreso congelada al registrar el alta. Cada operacion vuelve a exigir su permiso.
/// </summary>
public interface IEgresoHospitalarioService
{
    /// <summary>Lo que pinta el tab Egreso: el egreso vigente (o null), los faltantes para salir y lo que se puede elegir.</summary>
    Task<EgresoVistaDto> GetAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Crea el egreso o corrige el alta mientras no haya salida; congela la lista de egreso la primera vez.</summary>
    Task<EgresoHospitalarioDto> RegistrarAltaMedicaAsync(AltaMedicaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Solo antes de la salida fisica.</summary>
    Task<EgresoHospitalarioDto> AnularAltaMedicaAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<EgresoHospitalarioDto> ActualizarChecklistAsync(Guid episodioId, string clave, bool cumplido, string? nota, HospitalizacionPermisos permisos,
        CancellationToken ct = default);
    /// <summary>Historia (o documento) EPICRISIS cerrada del episodio. Tambien despues de la salida, si quedo pendiente.</summary>
    Task<EgresoHospitalarioDto> VincularEpicrisisAsync(Guid episodioId, Guid documentoId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Check manual con nota hasta que la Capa 14 exponga la conciliacion (D17).</summary>
    Task<EgresoHospitalarioDto> ConfirmarConciliacionAsync(Guid episodioId, bool confirmada, string? nota, HospitalizacionPermisos permisos,
        CancellationToken ct = default);
    Task<EgresoHospitalarioDto> RegistrarCitasControlAsync(Guid episodioId, IReadOnlyList<CitaControlDto> citas, HospitalizacionPermisos permisos,
        CancellationToken ct = default);
    /// <summary>Registro de lo entregado (decision del usuario 2026-12-17: sin firma remota en la ola 6).</summary>
    Task<EgresoHospitalarioDto> RegistrarEntregaDocumentosAsync(Guid episodioId, IReadOnlyList<DocumentoEntregaCmd> documentos, HospitalizacionPermisos permisos,
        CancellationToken ct = default);
    /// <summary>Lo que falta para la salida fisica, sin guardar nada.</summary>
    Task<IReadOnlyList<string>> ValidarSalidaAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>
    /// Cierra el episodio, deja la cama en limpieza, cierra las alertas del episodio y avisa a los ganchos de salida.
    /// Fuga o abandono sin alta medica: <see cref="SalidaFisicaCmd.TipoEgresoNoRetorno"/> con hospitalizacion.egreso_no_retorno y motivo.
    /// </summary>
    Task<EgresoHospitalarioDto> RegistrarSalidaFisicaAsync(SalidaFisicaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Puerta a facturacion (HOS-RN-04, D22): desde aqui la estancia es visible para la Capa 17.</summary>
    Task<EgresoHospitalarioDto> CierreAdministrativoAsync(Guid episodioId, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<IReadOnlyList<AltaPrevistaDto>> ListarAltasPrevistasAsync(Guid sucursalId, Guid? unidadLocationId, DateOnly dia, HospitalizacionPermisos permisos,
        CancellationToken ct = default);
}

/// <param name="AltaMedicaEn">null = ahora. Otra hora exige <paramref name="Motivo"/>.</param>
/// <param name="FallecidoEn">Hora real de la muerte (D40); registrada despues de la politica de la sede exige <paramref name="Motivo"/>.</param>
/// <param name="Motivo">Por que el alta o el fallecimiento se registran con otra hora.</param>
public sealed record AltaMedicaCmd(Guid EpisodioId, Guid MedicoAltaProfesionalId, DateTimeOffset? AltaMedicaEn, EpisodioTipoEgreso TipoEgreso,
    string? DestinoEgreso, string? DiagnosticoEgresoCodigo, string? DiagnosticoEgresoNombre, string? CondicionEgreso,
    string? CausaMuerteCodigo = null, string? CausaMuerteNombre = null, Guid? MedicoCertificanteProfesionalId = null, string? CertificadoDefuncionNumero = null,
    bool RequiereMedicinaLegal = false, DateTimeOffset? FallecidoEn = null,
    Guid? AltaVoluntariaDocumentoId = null, AltaVoluntariaFirmante? Firmante = null, CapacidadDecidir? Capacidad = null,
    Guid? CapacidadValoradaPorProfesionalId = null, Guid? IncapacidadDocumentoId = null, bool RepresentantesEnDesacuerdo = false,
    string? Motivo = null, string? Pendientes = null);

/// <param name="SalidaEn">null = ahora. Otra hora (registro tardio, D39) exige <paramref name="MotivoTardio"/>.</param>
/// <param name="Nota">En fuga o abandono es el motivo obligatorio.</param>
/// <param name="TipoEgresoNoRetorno">Fuga o Abandono: salida sin alta medica.</param>
/// <param name="ProfesionalNoRetornoId">Medico que declara el no retorno.</param>
/// <param name="CodigoAutorizacionMenor">Codigo de segunda persona (IMP-34) cuando el menor sale sin acudiente (D29).</param>
/// <param name="AutorizacionMenorDocumentoId">IMP-152: documento firmado que autoriza esa salida; obligatorio si la politica de la sede lo exige.</param>
public sealed record SalidaFisicaCmd(Guid EpisodioId, DateTimeOffset? SalidaEn = null, string? MedioSalida = null, string? Nota = null,
    bool SaltarLimpieza = false, string? SaltoLimpiezaMotivo = null, string? MotivoTardio = null,
    EpisodioTipoEgreso? TipoEgresoNoRetorno = null, Guid? ProfesionalNoRetornoId = null,
    string? AcudienteNombre = null, string? AcudienteDocumento = null, string? AcudienteParentesco = null, string? CodigoAutorizacionMenor = null,
    Guid? AutorizacionMenorDocumentoId = null);

/// <param name="PlazoDias">En cuantos dias debe ser la cita.</param>
public sealed record CitaControlDto(string Especialidad, int? PlazoDias, bool Agendada, string? Nota);

public sealed record DocumentoEntregaCmd(string Documento, string EntregadoA, string? Parentesco);

/// <param name="Por">Nombre de quien registro la entrega.</param>
public sealed record DocumentoEntregadoDto(string Documento, string EntregadoA, string? Parentesco, DateTimeOffset En, string? Por);

public sealed record EgresoHospitalarioDto(Guid Id, Guid EpisodioId,
    DateTimeOffset? AltaMedicaEn, Guid? MedicoAltaProfesionalId, string? MedicoAltaNombre, EpisodioTipoEgreso TipoEgreso, string? DestinoEgreso,
    string? DiagnosticoEgresoCodigo, string? DiagnosticoEgresoNombre, string? CondicionEgreso,
    string? CausaMuerteCodigo, string? CausaMuerteNombre, string? MedicoCertificanteNombre, string? CertificadoDefuncionNumero, bool RequiereMedicinaLegal,
    DateTimeOffset? FallecidoEn, bool TieneAltaVoluntariaFirmada, CapacidadDecidir? Capacidad, AltaVoluntariaFirmante? Firmante, bool RepresentantesEnDesacuerdo,
    Guid? EpicrisisDocumentoId, bool ConciliacionConfirmada, string? ConciliacionNota,
    IReadOnlyList<CitaControlDto> Citas, IReadOnlyList<DocumentoEntregadoDto> Documentos,
    Guid? ChecklistVersionId, string? ChecklistVersionNombre, IReadOnlyList<ChecklistEgresoItem> Checklist, bool ChecklistCompleto,
    DateTimeOffset? SalidaFisicaEn, DateTimeOffset? SalidaRegistradaEn, string? RegistroTardioMotivo, string? MedioSalida, string? SalidaNota,
    bool SaltoLimpieza, string? AcudienteNombre, bool AutorizacionMenor,
    DateTimeOffset? CierreAdministrativoEn, string? CierreAdministrativoNota, string? Pendientes,
    bool AutorizacionMenorDocumento = false)
{
    public bool EsNoRetorno => AltaMedicaEn is null && TipoEgreso is EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono;
    public bool EpicrisisPendiente => SalidaFisicaEn is not null && EpicrisisDocumentoId is null;
}

/// <param name="Numero">Consecutivo de la historia o del documento.</param>
public sealed record EpicrisisCandidataDto(Guid DocumentoId, long Numero, DateTimeOffset? CerradaEn, string? Profesional);

/// <param name="ListaActiva">Nombre y version de la lista de egreso que se congelaria hoy; null = la sede no tiene (decision del usuario 2026-12-17).</param>
/// <param name="EpicrisisFormato">Codigo del formato EPICRISIS para abrir la historia.</param>
public sealed record EgresoVistaDto(Guid EpisodioId, EgresoHospitalarioDto? Egreso, IReadOnlyList<string> FaltantesSalida, string? ListaActiva,
    IReadOnlyList<string> Condiciones, IReadOnlyList<EpicrisisCandidataDto> Epicrisis, string? EpicrisisFormato,
    IReadOnlyList<UrgenciasDocumentoFirmadoDto> DocumentosFirmados, bool EsMenor, bool EsSaludMental, bool TienePermisoVigente, string? HijoAbierto,
    bool ExigeEpicrisis, bool ExigeConciliacion, bool ExigeCierreHc, bool ExigeDocumentoMenor = false);

public sealed record AltaPrevistaDto(HospitalizacionEpisodioDto Episodio, DateTimeOffset? AltaPrevistaEn, DateTimeOffset? AltaMedicaEn,
    int ChecklistHechos, int ChecklistTotal, IReadOnlyList<string> Faltantes);

/// <summary>Gancho de salida (D13 de la Capa 8 replicado) para las Capas 14, 16 y 17. Se llama despues del commit; uno que falla se loguea.</summary>
public interface IHospitalizacionEgresoListener
{
    Task OnSalidaFisicaAsync(EgresoHospitalarioDto egreso, Guid episodioId, Guid sucursalId, CancellationToken ct);
}

/// <summary>Implementacion minima: solo ids y tipo de egreso en el log (sin PHI).</summary>
public sealed class HospitalizacionEgresoLoggerListener(ILogger<HospitalizacionEgresoLoggerListener> log) : IHospitalizacionEgresoListener
{
    public Task OnSalidaFisicaAsync(EgresoHospitalarioDto egreso, Guid episodioId, Guid sucursalId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(egreso);
        log.LogInformation("Salida fisica de hospitalizacion {EpisodioId} sede {SucursalId} tipo {TipoEgreso}", episodioId, sucursalId, egreso.TipoEgreso);
        return Task.CompletedTask;
    }
}
