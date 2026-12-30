using Visal.Application.AlertasClinicas;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

// Capa 8 doc 7 "Huecos" 1 y 3, en el alcance de la Ola 3 (desvios anotados en el doc 6): los campos de triaje,
// alertas, codigos, saturacion y KPIs se agregan en las olas que los llenan (4, 5 y 7); aqui solo va lo que la
// Ola 3 sabe calcular. Records posicionales: crecer en una ola posterior no rompe datos (no se persisten).

/// <summary>Espejo de UrgenciasIngreso + el motivo de consulta del episodio.</summary>
public sealed record UrgenciasIngresoDto(MecanismoLlegada MecanismoLlegada, string? AmbulanciaEmpresa, string? AmbulanciaPlaca,
    string? InstitucionRemitente, string? NumeroRemision, DateTimeOffset? PrealertaEn, int? EtaMinutos, string? PrealertaResumen,
    DateTimeOffset? LlegadaEn, string? MotivoConsulta, string? AcompananteNombre, string? AcompananteParentesco, string? AcompananteTelefono,
    bool MenorSinAcompanante, bool PacientePrivadoLibertad, string? CustodiaEntidad, bool SospechaViolencia, ViolenciaTipo? ViolenciaTipo,
    bool ConductaSuicida, string? Circuito, string? Observaciones,
    // IMP-159 (opcional al final): hay motivo pero no viaja (caso sensible y sin permiso); MotivoConsulta llega null.
    bool MotivoReservado = false, bool ObservacionesReservadas = false, bool PrealertaReservada = false);

/// <summary>P4: solicitud de reconciliacion pendiente de confirmacion por un segundo usuario (Episodio.DatosExtraJson).</summary>
public sealed record UrgenciasReconciliacionPendienteDto(Guid PacienteRealId, string PacienteRealNombre, string? PacienteRealDocumento,
    string Motivo, Guid SolicitadoPorUsuarioId, DateTimeOffset SolicitadoEn);

/// <summary>
/// Pantallas 2, 3, M3. Ola 3: sin triaje, codigos, alertas ni episodio hijo (Olas 4-6). Ola 4A: Nivel (triaje vigente,
/// doc 7 TriajeVigente/NivelColor/NivelNombre resumidos) y AlertasAbiertas (pendientes de acuse); el triaje completo
/// sale de ITriajeService.
/// </summary>
public sealed record UrgenciasEpisodioDto(
    EpisodioDto Episodio,
    Guid PacienteId, string PacienteNombre, string? TipoDocumento, string? NumeroDocumento, int? Edad, string? Sexo, string? AseguradoraNombre,
    UrgenciasIngresoDto Ingreso,
    string? BoxCodigo, Guid? BoxLocationId, DateTimeOffset? EnBoxDesde,
    UrgenciasReconciliacionPendienteDto? ReconciliacionPendiente,
    TimeSpan Duracion,
    UrgenciasNivelDto? Nivel = null,
    int AlertasAbiertas = 0,
    // Ola 5A (item 11, D-4A-8: opcionales al final): medico tratante vigente, HC abierta vinculada y codigos activos (claves del catalogo).
    string? MedicoTratanteNombre = null,
    Guid? HistoriaAbiertaId = null,
    IReadOnlyList<string>? CodigosActivos = null,
    // Ola 6A (G14, D-4A-8: opcionales al final): egreso y pendientes, reconsulta D41 y si esta en una unidad de observacion (Q1 c).
    UrgenciasEgresoDto? Egreso = null,
    UrgenciasReconsultaDto? ReconsultaDe = null,
    bool EnObservacion = false,
    // Ola 8B-2 (N7, N8; opcionales al final): hospital de desvio de una prealerta desviada y codigo Desastre de la llegada.
    string? DesviadaA = null,
    Guid? DesastreCodigoId = null,
    // H-C2-2 (cierre Ola 8, opcional al final): cuando se reconcilio el NN; EsNn se conserva como marca historica.
    DateTimeOffset? NnReconciliadoEn = null,
    UrgenciasEsperaCamaDto? EsperaCama = null);

public sealed record UrgenciasTableroContadoresDto(int Prealertas, int PendientesTriaje, int EnEspera, int EnBox, int BoxesTotal,
    int EnObservacion, int ObservacionCapacidad, int AlertasAbiertas, int CodigosActivos);

/// <summary>IMP-133 (Capa 9, D28): el paciente tiene una solicitud de cama abierta en hospitalizacion.</summary>
/// <param name="CamaCodigo">Cama reservada; null mientras no le asignan una.</param>
public sealed record UrgenciasEsperaCamaDto(DateTimeOffset Desde, string? CamaCodigo);

/// <summary>
/// Tarjeta del tablero (doc 7). Agregados de la Ola 3: Estado, PrealertaEn/EtaMinutos/PrealertaResumen/AmbulanciaPlaca
/// (tab Prealertas) y PacientePrivadoLibertad (chip, P6). Nivel, reevaluacion, medico, HC, ordenes y codigos quedan
/// vacios hasta su ola.
/// </summary>
public sealed record UrgenciasTableroCardDto(Guid EpisodioId, string Numero, EpisodioEstado Estado, Guid PacienteId, string PacienteNombre,
    bool EsNn, string? NnTemporalId, int? Edad, string? Sexo, DateTimeOffset? LlegadaEn, MecanismoLlegada? Mecanismo,
    DateTimeOffset? PrealertaEn, int? EtaMinutos, string? PrealertaResumen, string? AmbulanciaPlaca,
    int? NivelFinal, string? NivelNombre, string? NivelColor, DateTimeOffset? TriajeOcurridoEn, int? TiempoObjetivoMin, string? Circuito,
    bool ExcedeTiempoObjetivo, bool ReevaluacionVencida, DateTimeOffset? ProximaReevaluacionEn, string? BoxCodigo,
    string? MedicoTratanteNombre, bool HcAbierta, int OrdenesCount, IReadOnlyList<string> CodigosActivos,
    bool MenorSinAcompanante, bool PacientePrivadoLibertad, bool NotificacionObligatoria,
    // Ola 8B-2 (N8, opcional al final): la llegada quedo vinculada a un codigo Desastre (insignia).
    bool EventoDesastre = false,
    // 8G (V3, opcional al final): color del triaje abreviado vigente; manda en la tarjeta (el nivel solo ordena la cola).
    ColorAbreviado? Abreviado = null,
    // H-C2-2 (cierre Ola 8, opcional al final): cuando se reconcilio el NN (chip "NN reconciliado").
    DateTimeOffset? NnReconciliadoEn = null,
    // R-fix H-R-4 (opcional al final): hora de activacion de cada codigo activo, en el orden de CodigosActivos (cronometro).
    IReadOnlyList<DateTimeOffset>? CodigosActivosDesde = null,
    UrgenciasEsperaCamaDto? EsperaCama = null,
    // IMP-159 (opcional al final): hay resumen de prealerta pero no viaja (caso sensible y sin permiso).
    bool PrealertaReservada = false);

public sealed record UrgenciasTableroNivelDto(int Nivel, string Nombre, string Color, int TiempoObjetivoMin, IReadOnlyList<UrgenciasTableroCardDto> Episodios);

public sealed record UrgenciasTableroBoxDto(Guid LocationId, string Codigo, LocationEstado Estado, DateTimeOffset? EstadoDesde, string? EstadoMotivo,
    UrgenciasTableroCardDto? Ocupante,
    // R-fix D50 (opcional al final): box retenido por un fallecido pendiente de entrega del cuerpo (sin datos de quien recibe).
    UrgenciasCuerpoPendienteDto? CuerpoPendiente = null);

/// <summary>
/// R-fix D50: box Ocupada cuya ubicacion abierta es de un episodio cerrado por fallecimiento sin entrega del cuerpo.
/// Solo numero, hora del fallecimiento y la marca de causa sospechosa; sin acciones clinicas ni datos de quien recibe (C-RF-3).
/// </summary>
public sealed record UrgenciasCuerpoPendienteDto(Guid EpisodioId, string Numero, Guid LocationId, string BoxCodigo, DateTimeOffset? FallecidoEn,
    bool CausaSospechosa);

/// <summary>Doc 7 hueco 1, Ola 3: sin Saturacion, AlertasAbiertas ni KpisHoy (Olas 4, 5 y 7); con Prealertas (doc 4 seccion 3).</summary>
/// <remarks>
/// Ola 4A: AlertasAbiertas (Abierta o Escalada de la unidad, criticas primero; doc 7), OrdenNivelesAscendente,
/// TableroRefrescoSeg (C12) y LlegadaTriajeObjetivoMin (O1: KpiUmbralesJson.llegadaTriajeP75Min.objetivo; null = sin
/// umbral configurado, la pantalla no marca "tarde").
/// </remarks>
public sealed record UrgenciasTableroDto(Guid UnidadLocationId, string UnidadNombre, string? UnidadCodigo, int BoxesActivos, DateTimeOffset GeneradoEn,
    UrgenciasTableroContadoresDto Contadores,
    IReadOnlyList<UrgenciasTableroCardDto> Prealertas,
    IReadOnlyList<UrgenciasTableroCardDto> PendientesTriaje,
    IReadOnlyList<UrgenciasTableroNivelDto> EnEspera,
    IReadOnlyList<UrgenciasTableroBoxDto> Boxes,
    IReadOnlyList<UrgenciasTableroCardDto> Observacion,
    bool HabilitadoProduccion,
    IReadOnlyList<AlertaClinicaDto>? AlertasAbiertas = null,
    int TableroRefrescoSeg = 10,
    int? LlegadaTriajeObjetivoMin = null,
    // Ola 5A (F10): nivel vigente (null = Verde sin declaracion) y calculo actual de la unidad.
    EventoSaturacionDto? SaturacionVigente = null,
    SaturacionCalculoDto? SaturacionCalculo = null,
    // Ola 5B (D-4A-8: opcional al final): episodios en atencion (InProgress) sin box de la unidad.
    IReadOnlyList<UrgenciasTableroCardDto>? EnAtencionSinBox = null,
    // R-fix D50 (opcional al final): boxes de observacion de la sede retenidos por un fallecido pendiente de entrega.
    IReadOnlyList<UrgenciasCuerpoPendienteDto>? CuerposPendientesObservacion = null);
