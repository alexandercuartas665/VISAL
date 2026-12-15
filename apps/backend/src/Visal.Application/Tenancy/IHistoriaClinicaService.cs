namespace Visal.Application.Tenancy;

/// <summary>Resultado de evaluar el control de fecha de atencion de una HC.</summary>
/// <param name="RequiereToken">True si la fecha excede el limite y la HC no esta autorizada para esa fecha.</param>
/// <param name="Unidad">"dias" (1a sesion) u "horas" (siguientes); null si no aplica.</param>
/// <param name="Detalle">Texto legible del motivo (para el modal de token).</param>
/// <param name="SolicitudEstado">Estado de la ultima solicitud de autorizacion del profesional
/// para ESTA fecha: null (ninguna), "Pendiente" o "Rechazada" (las aprobadas ya autorizan la HC).</param>
/// <param name="SolicitudRespuesta">Observacion del autorizador cuando la rechazo.</param>
/// <param name="SolicitudEn">Momento en que se envio la solicitud.</param>
/// <param name="SolicitudRespuestaHtml">IMP-71: version enriquecida (HTML saneado) de la observacion.</param>
public sealed record ControlFechaAtencionDto(
    bool RequiereToken, string? Unidad, string? Detalle, Guid? AsignacionId, DateTimeOffset? FechaAtencion,
    string? SolicitudEstado = null, string? SolicitudRespuesta = null, DateTimeOffset? SolicitudEn = null,
    string? SolicitudRespuestaHtml = null);

/// <summary>Resultado de intentar autorizar una fecha con un token.</summary>
public sealed record AutorizarFechaResult(bool Ok, string? Mensaje);

/// <summary>Resumen de una historia clinica para la lista lateral del modulo.</summary>
public sealed record HistoriaClinicaResumenDto(
    Guid Id,
    Guid FormDefinitionId,
    string FormatoCodigo,
    string FormatoNombre,
    string Estado,
    DateTimeOffset FechaApertura,
    DateTimeOffset? FechaCierre,
    string? EspecialistaNombre,
    string? MotivoInactivacion,
    Guid? ProfesionalId,
    // Numero de sesion (SessionNo) del AsignacionTurnoSesion vinculado via el
    // pivote AsignacionTurnoSesionHc. Null cuando la HC no nacio desde una
    // sesion de /atencion (por ejemplo, HC creada libremente desde admision).
    int? SesionNumero = null,
    // True si el formato de esta HC es un formato de EVOLUCION (su Codigo esta
    // apuntado por el FormatoEvolucionCodigo de algun formato de HC del tenant).
    // Se usa para etiquetar/distinguir las sesiones 2..N de terapias en la lista.
    bool EsEvolucion = false,
    // Id de la asignacion (atencion) a la que pertenece esta HC, resuelto via el
    // pivote sesion-HC -> turno -> asignacion. La UI muestra su codigo corto
    // (CODINT = primeros 8 chars) en la tarjeta para rastrear a que asignacion
    // pertenece cada historia. Null cuando la HC no nacio desde una sesion de /atencion.
    Guid? AsignacionId = null,
    /// <summary>Consecutivo publico de la HC (secuencia global). Se muestra "HC-000123".</summary>
    long Consecutivo = 0,
    /// <summary>Consecutivo publico del lote/asignacion. Se muestra "AS-000045".</summary>
    long? AsignacionConsecutivo = null,
    /// <summary>Fecha de atencion (clinica/impresa/facturada) de la HC. Se usa para
    /// mostrar "Fecha de atencion" en la tarjeta y ordenar en orden clinico, en vez
    /// de la fecha de digitacion (FechaApertura). Null si la HC no tiene fecha_atencion
    /// resuelta: en ese caso la UI cae a FechaApertura.</summary>
    DateTimeOffset? FechaAtencion = null);

/// <summary>Detalle completo de una historia (incluye valores diligenciados).</summary>
public sealed record HistoriaClinicaDetailDto(
    Guid Id,
    Guid PacienteId,
    Guid FormDefinitionId,
    string FormatoCodigo,
    string FormatoNombre,
    string? FormatoVersion,
    string SchemaJson,
    string? PrefillRoutesJson,
    string ValoresJson,
    string Estado,
    DateTimeOffset FechaApertura,
    DateTimeOffset? FechaCierre,
    string? EspecialistaNombre,
    string? MotivoInactivacion,
    Guid? ProfesionalId,
    string? RipsViaIngresoCodigo = null,
    string? RipsViaIngresoNombre = null,
    string? RipsFinalidadCodigo = null,
    string? RipsFinalidadNombre = null,
    string? RipsCausaExternaCodigo = null,
    string? RipsCausaExternaNombre = null,
    DateTimeOffset? FechaAtencion = null,
    /// <summary>Consecutivo publico de la HC (secuencia global). Se muestra "HC-000123".</summary>
    long Consecutivo = 0,
    /// <summary>Consecutivo publico del lote/asignacion (AS-000045) al que pertenece la HC,
    /// via pivote sesion -> turno -> asignacion -> lote. Null si la HC no nace de una
    /// asignacion. Se usa para imprimir "AS-000045" en el encabezado.</summary>
    long? AsignacionConsecutivo = null);

/// <summary>
/// Opcion del filtro "Asignacion" en el modulo de Historias: una atencion del
/// paciente que tiene HC ligadas. La etiqueta combina servicio + fecha + id corto
/// para que el usuario distinga cada atencion.
/// </summary>
public sealed record AsignacionHistoriaOpcionDto(Guid AsignacionId, string Etiqueta, DateOnly Fecha);

/// <summary>
/// Una HC de EVOLUCION (sesion 2..N de una terapia) vinculada a la HC de la
/// primera sesion, junto con su numero de sesion global. Se usa para imprimir,
/// tras el documento de la primera sesion, todas las evoluciones consecuentes.
/// </summary>
public sealed record HistoriaEvolucionLigadaDto(int SesionNumero, HistoriaClinicaDetailDto Historia);

/// <summary>
/// Cuando una HC es en si misma una EVOLUCION (sesion 2..N), identifica su HC BASE
/// (la de la primera sesion) y su numero de sesion global. Es el inverso de
/// <see cref="IHistoriaClinicaService.GetEvolucionesLigadasAsync"/> y sirve para
/// imprimir una evolucion SUELTA con el encabezado correcto (EVO N° propio,
/// HC N° = base, subtitulo "Evolucion - Sesion N").
/// </summary>
public sealed record EvolucionBaseDto(Guid BaseHcId, int SesionNumero, long BaseConsecutivo = 0);

public sealed record CrearHistoriaRequest(
    Guid PacienteId,
    Guid FormDefinitionId,
    string ValoresJson,
    string? EspecialistaNombre,
    Guid? ProfesionalId = null,
    // Datos RIPS obligatorios (Res. 202/2021 MinSalud):
    string? RipsViaIngresoCodigo = null,
    string? RipsViaIngresoNombre = null,
    string? RipsFinalidadCodigo = null,
    string? RipsFinalidadNombre = null,
    string? RipsCausaExternaCodigo = null,
    string? RipsCausaExternaNombre = null,
    // Sesion de AsignacionTurno que dispara esta HC. Cuando llega, el
    // service crea el pivote AsignacionTurnoSesionHc para que el modulo
    // Atencion pueda calcular el flag Completado y el orden secuencial.
    // Null cuando la HC se crea fuera del flow de Atencion (Admision u otros).
    Guid? SesionId = null,
    // Alternativa a SesionId: la UI /atencion conoce el turno y el numero
    // interno de sesion (1..Cantidad) pero no siempre el Id de la fila
    // AsignacionTurnoSesion (puede no existir aun). Cuando llegan estos
    // dos, el service la resuelve o la crea, y usa su Id para el pivote
    // y la validacion 1 sesion <-> 1 HC.
    Guid? AsignacionTurnoId = null,
    int? SessionNo = null,
    // IMP-05 (Capa 8 Ola 5A): episodio canonico desde el que se abre la HC (urgencias). Solo se persiste si el
    // episodio es del mismo paciente y del tenant, esta abierto y no es un NN sin reconciliar. Null = flujo de siempre.
    Guid? EpisodioId = null);

public interface IHistoriaClinicaService
{
    /// <summary>Historias del paciente filtradas opcionalmente por rango de fechas,
    /// formato y/o asignacion (atencion). Cuando <paramref name="asignacionId"/> llega,
    /// solo devuelve las HC ligadas (via el pivote sesion-HC) a esa asignacion.</summary>
    Task<IReadOnlyList<HistoriaClinicaResumenDto>> ListarPorPacienteAsync(
        Guid pacienteId,
        DateOnly? desde = null, DateOnly? hasta = null,
        Guid? formDefinitionId = null,
        Guid? asignacionId = null,
        CancellationToken ct = default);

    /// <summary>Asignaciones (atenciones) del paciente que tienen al menos una HC
    /// ligada, para poblar el filtro "Asignacion" del modulo de Historias. Cada
    /// opcion trae una etiqueta legible (servicio + fecha + id corto).</summary>
    Task<IReadOnlyList<AsignacionHistoriaOpcionDto>> ListarAsignacionesConHistoriaAsync(
        Guid pacienteId, CancellationToken ct = default);

    /// <summary>Consecutivo publico del lote/asignacion (AS-000045) al que pertenece un
    /// turno. Resuelve AsignacionTurno -> Asignacion.LoteId -> AsignacionLote.Consecutivo.
    /// Null si el turno no existe o no tiene lote.</summary>
    Task<long?> ResolverAsignacionConsecutivoPorTurnoAsync(Guid turnoId, CancellationToken ct = default);

    /// <summary>Trae la historia completa con su schema y valores.</summary>
    Task<HistoriaClinicaDetailDto?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// IMP-78: NIT de la IPS que se imprime debajo del logo de la historia y sus documentos.
    /// Sale de la SEDE (Configuracion de Empresa > Sucursales > NIT): la sede de la asignacion
    /// de la HC (pivote sesion -> turno -> asignacion.Sucursal) y, si la HC no tiene asignacion,
    /// la sede de atencion del paciente. Null si la sede no tiene NIT (no se imprime la linea).
    /// </summary>
    Task<string?> GetNitIpsAsync(Guid historiaClinicaId, CancellationToken ct = default);

    /// <summary>
    /// Dada la HC de la PRIMERA sesion de una terapia (modo terapia: su formato de
    /// HC tiene FormatoEvolucionCodigo), devuelve las HC de EVOLUCION de las sesiones
    /// consecuentes (2..N) de la misma Asignacion, en estado Cerrada, ordenadas por
    /// numero de sesion. Se usa para imprimir, junto con el documento de la primera
    /// sesion, todas las evoluciones ligadas. Devuelve vacio si la HC no es de una
    /// terapia, no es la primera sesion, o no tiene evoluciones cerradas.
    /// </summary>
    Task<IReadOnlyList<HistoriaEvolucionLigadaDto>> GetEvolucionesLigadasAsync(
        Guid primeraSesionHcId, CancellationToken ct = default);

    /// <summary>
    /// Inverso de <see cref="GetEvolucionesLigadasAsync"/>: si <paramref name="hcId"/>
    /// es en si misma una HC de EVOLUCION (su formato es el FormatoEvolucionCodigo de
    /// la terapia), devuelve su HC BASE (primera sesion) y su numero de sesion global.
    /// Devuelve null si la HC no es una evolucion (HC normal o la propia base).
    /// </summary>
    Task<EvolucionBaseDto?> GetBaseDeEvolucionAsync(Guid hcId, CancellationToken ct = default);

    /// <summary>
    /// Mapa fecha de atencion (dia, hora Bogota) -&gt; numero de sesion RIGIDO del turno,
    /// para TODAS las HC de la asignacion a la que pertenece <paramref name="anyHcId"/>
    /// (incluida la base). Sirve para asignar el numero de sesion a las evoluciones que
    /// NO cuelgan de un turno (documentos de evolucion), emparejando por su fecha de
    /// atencion. Si dos sesiones caen el mismo dia, gana la menor.
    /// </summary>
    Task<IReadOnlyDictionary<DateOnly, int>> GetSesionesPorFechaAtencionAsync(Guid anyHcId, CancellationToken ct = default);

    /// <summary>Crea una historia con estado Abierta y los valores iniciales (prefill).</summary>
    Task<HistoriaClinicaDetailDto> CrearAsync(CrearHistoriaRequest req, Guid actor, CancellationToken ct = default);

    /// <summary>Sobrescribe los valores diligenciados de una historia abierta.</summary>
    Task<bool> GuardarValoresAsync(Guid id, string valoresJson, Guid actor, CancellationToken ct = default);

    /// <summary>Devuelve true si la HC existe Y esta en estado "Abierta". Cualquier
    /// otro estado (Cerrada, Inactiva) devuelve false. Los servicios de items
    /// (medicamentos, insumos, remisiones, etc.) llaman este helper antes de
    /// mutar para bloquear cambios post-cierre. Devuelve false tambien si la HC
    /// no existe.</summary>
    Task<bool> EsAbiertaAsync(Guid historiaClinicaId, CancellationToken ct = default);

    /// <summary>Cambia el estado a Cerrada y registra FechaCierre. Persiste los valores que llegan.
    /// Lanza <see cref="CierreRequiereAutorizacionException"/> si la fecha de atencion excede el
    /// limite del tipo de servicio y la HC no tiene autorizacion (token) para esa fecha.</summary>
    Task<bool> CerrarAsync(Guid id, string valoresJson, Guid actor, CancellationToken ct = default);

    /// <summary>Igual que <see cref="CerrarAsync(Guid,string,Guid,CancellationToken)"/> pero decide
    /// la pre-revision IA en segundo plano: <see cref="PreRevisionAlCerrar.Omitir"/> cuando el cierre
    /// ya trae la auditoria hecha (auditoria al cerrar), <see cref="PreRevisionAlCerrar.Forzar"/>
    /// cuando la auditoria al cerrar no alcanzo a terminar y debe seguir en segundo plano.</summary>
    Task<bool> CerrarAsync(Guid id, string valoresJson, Guid actor, PreRevisionAlCerrar preRevision, CancellationToken ct = default);

    /// <summary>IMP-122: igual que el anterior; <paramref name="motivoSinDocumentos"/> permite cerrar sin los
    /// documentos que exige el formulario si el usuario tiene el permiso de excepcion. Sin motivo o sin
    /// permiso lanza <see cref="CierreSinDocumentosException"/>.</summary>
    Task<bool> CerrarAsync(Guid id, string valoresJson, Guid actor, PreRevisionAlCerrar preRevision, string? motivoSinDocumentos, CancellationToken ct = default);

    /// <summary>Evalua el control de fecha de atencion de la HC (lee su FechaAtencion persistida).
    /// Lo llama la UI tras cada autoguardado para pedir el token cuando la fecha se sale del limite.
    /// <paramref name="actor"/> (opcional): si tiene el permiso historias.sin-control-cierre (o es
    /// Owner/Admin) el control no aplica.</summary>
    Task<ControlFechaAtencionDto> EvaluarControlFechaAsync(Guid hcId, Guid? actor = null, CancellationToken ct = default);

    /// <summary>El profesional pide autorizacion (sin token) para cerrar su HC fuera del patron de
    /// cierre. Crea una solicitud Pendiente que aparece en /autorizaciones para que un autorizador la
    /// apruebe o rechace. Si ya hay una pendiente para esta HC y fecha, no duplica.</summary>
    Task<AutorizarFechaResult> SolicitarAutorizacionFechaAsync(
        Guid hcId, string motivo, string? conceptoNombre, string? actorNombre, Guid actor, CancellationToken ct = default);

    /// <summary>Valida/consume un token de autorizacion y marca la HC como autorizada para su
    /// fecha de atencion actual (habilita el cierre). Atomico (token + HC en una transaccion).</summary>
    Task<AutorizarFechaResult> AutorizarFechaConTokenAsync(
        Guid hcId, string codigo, string motivo, string? actorNombre, Guid actor, CancellationToken ct = default);

    /// <summary>Reabre una HC previamente Cerrada volviendo su estado a Abierta y
    /// limpiando FechaCierre. Solo se permite si estaba Cerrada (no aplica a
    /// Inactiva). El caller debe validar el permiso administrativo del actor
    /// antes de invocar este metodo.</summary>
    Task<bool> ReabrirAsync(Guid id, Guid actor, CancellationToken ct = default);

    /// <summary>Marca como Inactiva (descarte) con motivo opcional. IMP-110: si la HC esta Abierta
    /// (Descartar de Atencion), lanza InvalidOperationException cuando su tipo de servicio bloquea el
    /// descarte y el actor no tiene excepcion (ver <see cref="MotivoBloqueoDescartarAsync"/>). La
    /// inactivacion de HC Cerradas (Ordenes Clinicas) no se bloquea.</summary>
    Task<bool> DescartarAsync(Guid id, string? motivo, Guid actor, CancellationToken ct = default);

    /// <summary>IMP-110: null si el actor puede descartar la HC; si no, el motivo para mostrar. Bloquea
    /// cuando el tipo de servicio de la asignacion de la HC tiene "Permitir descartar" en No y el actor
    /// no es Owner/Admin/rol Administrador/plataforma ni tiene "historias.descartar-bloqueado". Las HC
    /// sin sesion/asignacion no se bloquean.</summary>
    Task<string?> MotivoBloqueoDescartarAsync(Guid id, Guid actor, CancellationToken ct = default);

    /// <summary>Marca/desmarca como "folio" la(s) asignacion(es) de la HC (via pivote).
    /// Las folio NO caen en el snapshot RelacionFacturas. Devuelve false si la HC no
    /// tiene asignacion en cadena.</summary>
    Task<bool> SetFolioPorHcAsync(Guid hcId, bool esFolio, Guid actor, CancellationToken ct = default);

    /// <summary>Reactiva una HC previamente Inactiva (descartada), moviendola a
    /// Abierta y limpiando FechaCierre + MotivoInactivacion. Solo aplica si el
    /// estado actual es Inactiva. El caller debe validar el permiso administrativo
    /// del actor antes de invocar este metodo (mismo criterio que ReabrirAsync).</summary>
    Task<bool> ActivarAsync(Guid id, string? motivo, Guid actor, CancellationToken ct = default);

    /// <summary>Id de la HC abierta mas reciente del paciente, o null si no hay.</summary>
    Task<Guid?> BuscarUltimaAbiertaPorPacienteAsync(Guid pacienteId, CancellationToken ct = default);

    /// <summary>Busca la HC abierta del MISMO profesional para el paciente y el
    /// formato dado. Sirve para reanudar la HC en curso cuando el doctor vuelve
    /// al paciente (en vez de crear una nueva). Null si no hay.</summary>
    Task<Guid?> BuscarAbiertaDelProfesionalAsync(Guid pacienteId, Guid profesionalId, Guid formDefinitionId, CancellationToken ct = default);

    /// <summary>
    /// Busca la HC ABIERTA vinculada EXACTAMENTE a la sesion (AsignacionTurnoId +
    /// SessionNo) desde la que se abrio el modal en /atencion. Es la forma correcta
    /// de reanudar la HC en curso cuando el paciente tiene varias sesiones del mismo
    /// formato (p.ej. notas de enfermeria): a diferencia de
    /// <see cref="BuscarAbiertaDelProfesionalAsync"/>, NO reanuda una HC de otra
    /// sesion. Null si esa sesion no tiene HC abierta (el usuario debe iniciarla).
    /// </summary>
    Task<Guid?> BuscarAbiertaDeSesionAsync(Guid asignacionTurnoId, int sessionNo, CancellationToken ct = default);

    /// <summary>
    /// Ids de TODAS las HC (cualquier estado) vinculadas a la sesion (AsignacionTurnoId +
    /// SessionNo) desde la que se abrio el modal en /atencion. Sirve para fijar de primeras
    /// en "Historias del paciente" la(s) tarjeta(s) de esa sesion (IMP-65). Vacio si la
    /// sesion no existe o no tiene HC.
    /// </summary>
    Task<IReadOnlyList<Guid>> ListarHcIdsDeSesionAsync(Guid asignacionTurnoId, int sessionNo, CancellationToken ct = default);

    /// <summary>IMP-66: motivo por el que la HC NO se puede cerrar por orden secuencial de
    /// sesiones (null = puede cerrar). La UI lo consulta antes de la auditoria IA.</summary>
    Task<string?> MotivoBloqueoCierreAsync(Guid historiaClinicaId, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Duplica una HC existente: crea una nueva HC en estado Abierta, con el mismo
    /// FormDefinitionId y PacienteId, copiando el ValoresJson origen y todos los items
    /// clinicos (medicamentos, insumos, remisiones, incapacidades, certificaciones,
    /// ordenes de servicio, ordenes externas). El caller (frontend) es responsable de
    /// re-aplicar el prefill (paciente + sistema + firmas) sobre la HC nueva para que
    /// los campos volatiles (fecha, hora, medico logueado) se refresquen — el prefill
    /// sobrescribe sobre los valores copiados.
    /// </summary>
    Task<HistoriaClinicaDetailDto?> CopiarAsync(CopiarHistoriaRequest req, Guid actor, CancellationToken ct = default);
}

/// <summary>Peticion de duplicacion de HC. EspecialistaNombre y ProfesionalId
/// permiten reemplazar los datos del profesional origen por los del usuario que
/// esta creando la copia; si son null, se conservan los del origen.
/// <para>
/// El destino de la copia es SIEMPRE la sesion que se esta atendiendo EN ESE
/// MOMENTO (contexto de /atencion), NUNCA la sesion/asignacion de la HC origen.
/// Se identifica igual que en <see cref="CrearHistoriaRequest"/>: por
/// <see cref="SesionId"/> directo, o por <see cref="AsignacionTurnoId"/> +
/// <see cref="SessionNo"/> (el backend resuelve/crea la fila de sesion). Cuando
/// vienen en null la copia NO se liga a ningun servicio (el llamador en /atencion
/// debe bloquear ese caso para no generar HC huerfanas).
/// </para></summary>
public sealed record CopiarHistoriaRequest(
    Guid SourceHistoriaId,
    string? EspecialistaNombre,
    Guid? ProfesionalId,
    Guid? SesionId = null,
    Guid? AsignacionTurnoId = null,
    int? SessionNo = null);

/// <summary>Que hacer con la pre-revision IA en segundo plano al cerrar una HC.</summary>
public enum PreRevisionAlCerrar
{
    /// <summary>Lo que diga la politica (AutoTriggerCierre / PreRevisionIAAutoTrigger).</summary>
    SegunPolitica = 0,
    /// <summary>No abrir ciclo ni encolar: la auditoria al cerrar ya se hizo y se registra aparte.</summary>
    Omitir = 1,
    /// <summary>Abrir ciclo y encolar la pre-revision IA aunque la politica no lo pida.</summary>
    Forzar = 2,
}
