using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 3A (doc 4 seccion 3, alcance aprobado por nivel4 2026-12-05 con P1-P10 y B1-B9): prealerta, llegada,
/// datos de ingreso, box y reconciliacion NN en dos pasos. Compone la Fase 8.1 (IEpisodioService,
/// IEpisodioUbicacionService, IEpisodioNumeroService) en UNA transaccion propia por accion, con las sobrecargas db.
/// Los permisos de pantalla (urgencias.admitir / urgencias.ubicar) los aplica la UI con <see cref="UrgenciasPermisos"/>;
/// los de reconciliacion llegan como bool (patron 8.1). Cierre, triaje e inicio de atencion son de las Olas 4-6.
/// </summary>
public interface IUrgenciasEpisodioService
{
    /// <summary>Episodio Urgencias Planned + UrgenciasIngreso con prealerta. Sin paciente: crea el NN provisional (P1).</summary>
    Task<UrgenciasEpisodioDto> PrealertarAsync(PrealertaCmd cmd, CancellationToken ct = default);

    /// <summary>
    /// Llegada directa (Arrived) o confirmacion de una prealerta (Planned -> Arrived). Si la prealerta era NN y llega
    /// identificado, cambia el paciente del episodio (P1). EsNn sin paciente crea el NN provisional (P8).
    /// </summary>
    Task<UrgenciasEpisodioDto> RegistrarLlegadaAsync(LlegadaCmd cmd, CancellationToken ct = default);

    /// <summary>Datos administrativos del ingreso (P7, D18). Nota obligatoria; LlegadaEn no se edita.</summary>
    Task<UrgenciasEpisodioDto> ActualizarDatosIngresoAsync(DatosIngresoCmd cmd, CancellationToken ct = default);

    /// <summary>Ubica en un box de una unidad de urgencias de la misma sede. No cambia el estado (P5).</summary>
    Task<UrgenciasEpisodioDto> UbicarAsync(UbicarCmd cmd, CancellationToken ct = default);
    Task<UrgenciasEpisodioDto> MoverAsync(MoverBoxCmd cmd, CancellationToken ct = default);
    /// <summary>Saca al paciente del box a la sala de espera (D5: la sala no es Location). El box queda en Limpieza.</summary>
    Task<UrgenciasEpisodioDto> LiberarASalaAsync(Guid episodioId, string? nota, CancellationToken ct = default);

    /// <summary>Prealerta cancelada (Planned) o se fue antes del triaje (Arrived). Motivo obligatorio (B3).</summary>
    Task<UrgenciasEpisodioDto> CancelarAsync(Guid episodioId, string motivo, CancellationToken ct = default);

    /// <summary>
    /// Ola 5A (F1, D46): Triaged o Arrived (critico sin triaje) -> InProgress, con o sin box (Q2); medico tratante =
    /// profesionalId. Sin SeguirReevaluandoEnAtencion cancela las reevaluaciones pendientes. Permiso urgencias.atender.
    /// </summary>
    Task<UrgenciasEpisodioDto> IniciarAtencionAsync(Guid episodioId, Guid profesionalId, bool tienePermiso, CancellationToken ct = default);

    // Reconciliacion NN en dos pasos (P4, D17). Reemplaza ReconciliarIdentidadAsync del doc 4: el segundo usuario
    // confirma en lugar del "codigo generado en Autorizaciones" que preveia la 8.1.
    Task<UrgenciasEpisodioDto> SolicitarReconciliacionAsync(Guid episodioId, Guid pacienteRealId, string motivo, bool tienePermisoReconciliar, CancellationToken ct = default);
    Task<UrgenciasEpisodioDto> ConfirmarReconciliacionAsync(Guid episodioId, bool tienePermisoAutorizar, CancellationToken ct = default);
    Task<UrgenciasEpisodioDto> CancelarSolicitudReconciliacionAsync(Guid episodioId, string motivo, bool tienePermiso, CancellationToken ct = default);

    Task<UrgenciasEpisodioDto?> GetAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>
    /// R-fix (fail-closed en el DTO): el tipo de violencia solo viaja con urgencias.ver_casos_sensibles (H-R-12, C-RF-5) y
    /// los nombres y documentos de quien recibe la comunicacion o el cuerpo solo con urgencias.atender (R07.5, D50, C-RF-3).
    /// </summary>
    Task<UrgenciasEpisodioDto?> GetAsync(Guid episodioId, UrgenciasPermisos? permisos, CancellationToken ct = default);
    Task<PaginaDto<UrgenciasEpisodioDto>> ListarAsync(UrgenciasFiltro filtro, CancellationToken ct = default);
    /// <summary>IMP-159: con permisos, el motivo de un caso sensible viaja a quien puede verlo; sin permisos no viaja.</summary>
    Task<PaginaDto<UrgenciasEpisodioDto>> ListarAsync(UrgenciasFiltro filtro, UrgenciasPermisos? permisos, CancellationToken ct = default);

    // ---------- Ola 6A (alcance aprobado por nivel4 con G1-G18) ----------

    /// <summary>
    /// Cierre con destino en UNA transaccion (H5, G2): reglas por tipo de egreso (G4-G9), codigos activos (Q3), HC
    /// abierta (Q4), cancela reevaluaciones, cierra alertas salvo las que sobreviven (G12), libera el box (8.1) y
    /// guarda lo que no tiene columna en DatosExtraJson. Despues del commit invoca los IUrgenciasEgresoListener (D13).
    /// AbrirEpisodioHijo = true se rechaza y se audita (G1, H1). Los tres permisos se validan antes de la transaccion.
    /// </summary>
    Task<UrgenciasEpisodioDto> CerrarAsync(CerrarUrgenciasCmd cmd, bool tienePermisoCerrar, bool tienePermisoSaltarLimpieza, bool tienePermisoEgresoMenor,
        CancellationToken ct = default);
    /// <summary>
    /// D21 / IMP-98 (cierre de la Ola 8, C1): cierre por ingreso a cama, en la transaccion de quien llama (Capa 9 al ingresar
    /// al paciente). Egreso Hospitalizacion con su hijo de hospitalizacion abierto; mismas reglas del egreso comun (codigos
    /// activos rechazan, alertas, reevaluaciones, box a Limpieza); sin listeners D13. Sin UI en la Ola 8.
    /// </summary>
    Task CerrarPorIngresoAsync(Visal.Application.Common.IApplicationDbContext db, Guid episodioId, Guid episodioHijoId, DateTimeOffset? fin,
        CancellationToken ct = default);
    /// <summary>
    /// IMP-135 (usuario, 2026-12-17): deshace <see cref="CerrarPorIngresoAsync"/> al anular el ingreso antes de recibir. El
    /// episodio vuelve a atencion sin box, con su tratante, y una alerta pide ubicarlo. En la transaccion de quien llama.
    /// </summary>
    Task ReabrirPorIngresoAnuladoAsync(Visal.Application.Common.IApplicationDbContext db, Guid episodioId, Guid episodioHijoId, string motivo,
        CancellationToken ct = default);
    /// <summary>Ola 8A (item 12, O1 6B): profesionales que pueden certificar el fallecimiento del episodio: los vinculados a
    /// su sede (Profesionales > Sedes, por nombre de la sede). El cierre valida lo mismo.</summary>
    Task<IReadOnlyList<Visal.Application.Tenancy.ProfesionalDto>> ListarCertificantesAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>Q8: aviso a la autoridad (D37 menor, D25 violencia); tambien con el episodio cerrado. Permiso urgencias.ver_casos_sensibles.</summary>
    Task<UrgenciasEpisodioDto> RegistrarAvisoAutoridadAsync(RegistrarAvisoAutoridadCmd cmd, bool tienePermiso, CancellationToken ct = default);
    /// <summary>Q7 (D26): urgencias.atender + urgencias.ver_casos_sensibles; HC opcional del mismo paciente.</summary>
    Task<UrgenciasEpisodioDto> RegistrarEvaluacionPsiquiatricaAsync(Guid episodioId, Guid? historiaClinicaId, string? nota, bool tienePermisoAtender,
        bool tienePermisoCasosSensibles, CancellationToken ct = default);
    /// <summary>
    /// R-fix R07.5: comunicacion formal a la familia de un episodio cerrado por fallecimiento (urgencias.atender). Se puede
    /// corregir: el nuevo registro reemplaza al anterior y la auditoria urgencias.comunicacion_familia guarda el anterior
    /// sin el nombre del receptor. No bloquea nada ni crea alertas (Q-RF-6).
    /// </summary>
    Task<UrgenciasEpisodioDto> RegistrarComunicacionFamiliaAsync(RegistrarComunicacionFamiliaCmd cmd, bool tienePermisoAtender, CancellationToken ct = default);
    /// <summary>
    /// R-fix D50: entrega del cuerpo de un episodio cerrado por fallecimiento (urgencias.atender), una sola vez. En la misma
    /// transaccion libera el box retenido (8.1 LiberarAsync, a Limpieza) y cierra la alerta de causa sospechosa con el
    /// motivo "Cuerpo entregado con autorizacion judicial" (Q-RF-5). Auditoria urgencias.entrega_cuerpo sin nombre ni documento.
    /// </summary>
    Task<UrgenciasEpisodioDto> RegistrarEntregaCuerpoAsync(RegistrarEntregaCuerpoCmd cmd, bool tienePermisoAtender, CancellationToken ct = default);
    /// <summary>R-fix H-R-9: nombre visible de quien acuso cada alerta del episodio (ids tomados de las alertas del tenant).</summary>
    Task<IReadOnlyDictionary<Guid, string>> NombresAcuseAlertasAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>R-fix R07.5: profesionales de la sede del episodio que pueden figurar como quien comunico (Profesionales > Sedes).</summary>
    Task<IReadOnlyList<Visal.Application.Tenancy.ProfesionalDto>> ListarProfesionalesSedeAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>Q10 (D41): el medico marca si la reconsulta es por la misma causa (urgencias.atender, nota obligatoria).</summary>
    Task<UrgenciasEpisodioDto> MarcarReconsultaMismaCausaAsync(Guid episodioId, bool mismaCausa, string nota, bool tienePermisoAtender,
        CancellationToken ct = default);
    /// <summary>
    /// Q1 c / G10: observacion SIN episodio hijo. El episodio InProgress pasa a un box Disponible de una unidad
    /// Servicio = Observacion de su misma sede (8.1 MoverAsync u OcuparAsync). Volver = MoverAsync normal. urgencias.ubicar.
    /// </summary>
    /// <summary>Ola 6B: consentimientos cerrados de las HC del paciente (criterio de Q6), para el egreso. Solo lectura.</summary>
    Task<IReadOnlyList<UrgenciasDocumentoFirmadoDto>> ListarDocumentosFirmadosAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>Ola 6B (G10): boxes de las unidades de observacion activas de la sede del episodio (vacio = la sede no tiene). Solo lectura.</summary>
    Task<IReadOnlyList<UrgenciasBoxObservacionDto>> ListarBoxesObservacionAsync(Guid episodioId, CancellationToken ct = default);
    Task<UrgenciasEpisodioDto> PasarAObservacionAsync(Guid episodioId, Guid boxLocationId, string? nota, bool tienePermisoUbicar, CancellationToken ct = default);

    /// <summary>
    /// Ola 8B-2 (U10, D36, N7): prealerta (Planned) de una unidad con saturacion Negra vigente desviada a un hospital de la
    /// lista de la politica de su sede. Permiso urgencias.admitir (bool, fail-closed); sin codigo (Q5). Cancela con la 8.1
    /// (motivo "Desviada a hospital") y guarda la clave desvio en DatosExtraJson; auditoria urgencias.prealerta.desviar.
    /// </summary>
    Task<UrgenciasEpisodioDto> DesviarPrealertaAsync(Guid episodioId, string hospital, bool tienePermiso, CancellationToken ct = default);
}

public sealed record PrealertaCmd(Guid SucursalId, Guid UnidadLocationId, Guid? PacienteId, bool EsNn, string? PrealertaResumen, int? EtaMinutos,
    MecanismoLlegada Mecanismo, string? AmbulanciaEmpresa, string? AmbulanciaPlaca, string? InstitucionRemitente, string? NnDescripcion = null);

public sealed record LlegadaCmd(Guid? EpisodioPrealertaId, Guid SucursalId, Guid UnidadLocationId, Guid? PacienteId, bool EsNn, string? NnDescripcion,
    string MotivoConsulta, MecanismoLlegada Mecanismo, DateTimeOffset? LlegadaEn, string? AcompananteNombre, string? AcompananteParentesco,
    string? AcompananteTelefono, bool MenorSinAcompanante, bool PacientePrivadoLibertad, Guid? AdmisorProfesionalId,
    string? CustodiaEntidad = null, string? AmbulanciaEmpresa = null, string? AmbulanciaPlaca = null, string? InstitucionRemitente = null,
    string? NumeroRemision = null, bool? SospechaViolencia = null, bool? ConductaSuicida = null, bool PermisoCasosSensibles = false,
    ViolenciaTipo? ViolenciaTipo = null);

/// <summary>
/// P7: solo campos de UrgenciasIngreso + el motivo de consulta del episodio. La aseguradora se corrige en la ficha.
/// Ola 4B (O3, Q1): SospechaViolencia / ConductaSuicida null = no cambia (quien no ve casos sensibles no los pisa);
/// con valor exigen PermisoCasosSensibles (urgencias.ver_casos_sensibles, D33), fail-closed. Igual en LlegadaCmd.
/// R-fix H-R-12: ViolenciaTipo solo con SospechaViolencia = true en el mismo comando y con el permiso; desmarcar la
/// sospecha limpia el tipo.
/// </summary>
public sealed record DatosIngresoCmd(Guid EpisodioId, string? MotivoConsulta, MecanismoLlegada MecanismoLlegada, string? AmbulanciaEmpresa,
    string? AmbulanciaPlaca, string? InstitucionRemitente, string? NumeroRemision, string? AcompananteNombre, string? AcompananteParentesco,
    string? AcompananteTelefono, bool MenorSinAcompanante, bool PacientePrivadoLibertad, string? CustodiaEntidad, string? Observaciones,
    string Nota, bool? SospechaViolencia = null, bool? ConductaSuicida = null, bool PermisoCasosSensibles = false,
    ViolenciaTipo? ViolenciaTipo = null,
    // IMP-159: quien corrige no ve las observaciones reservadas; se conservan las guardadas y se ignora el campo.
    bool ConservarObservaciones = false);

public sealed record UbicarCmd(Guid EpisodioId, Guid BoxLocationId, string? Nota);
public sealed record MoverBoxCmd(Guid EpisodioId, Guid BoxDestinoId, UbicacionMotivo Motivo, string? Nota);

/// <summary>
/// NivelMin/NivelMax filtran por el NivelFinal del triaje vigente (Ola 4A); sin triaje no pasan el filtro. Ola 8B-2 (N8):
/// SoloDesastre = llegadas vinculadas a un codigo Desastre (clave desastre del jsonb, consultada con EF).
/// </summary>
public sealed record UrgenciasFiltro(Guid? SucursalId, Guid? UnidadLocationId, EpisodioEstado[]? Estados, int? NivelMin, int? NivelMax,
    DateTimeOffset? Desde, DateTimeOffset? Hasta, string? Texto, bool SoloAbiertos = true,
    int Pagina = 1, int Tamano = 50, bool SoloDesastre = false);

public interface IUrgenciasTableroService
{
    /// <summary>
    /// Columnas de la unidad (P2a: por Episodio.UnidadActualId): Prealertas (Planned), Pendientes de triaje (Arrived sin box),
    /// En espera (Triaged sin box, por nivel: Ola 4), Boxes (ocupables de la unidad con su ocupante) y Observacion (Ola 6).
    /// Numero fijo de consultas (sin N+1). Alertas, saturacion y KPIs llegan en las Olas 4, 5 y 7.
    /// </summary>
    Task<UrgenciasTableroDto> GetTableroAsync(Guid unidadLocationId, CancellationToken ct = default);
    /// <summary>IMP-159: con permisos, el resumen de la prealerta de un caso sensible viaja a quien puede verlo; sin permisos no viaja.</summary>
    Task<UrgenciasTableroDto> GetTableroAsync(Guid unidadLocationId, UrgenciasPermisos? permisos, CancellationToken ct = default);
}
