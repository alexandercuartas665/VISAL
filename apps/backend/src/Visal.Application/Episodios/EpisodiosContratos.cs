using Visal.Domain.Entities;

namespace Visal.Application.Episodios;

// Contratos de la Fase 8.1 (doc 4 secciones 2.1 y 2.2). Records sealed; las transiciones invalidas
// lanzan InvalidOperationException con mensaje en espanol que la UI muestra tal cual.

// ---------- DTOs ----------

public sealed record LocationDto(Guid Id, Guid? ParentId, LocationNivel Nivel, string Nombre, string? Codigo,
    Guid? SucursalId, LocationServicio? Servicio, LocationEstado Estado, LocationAislamiento? AislamientoTipo,
    LocationSexoCohorte? SexoCohorte, int? Capacidad, bool EsContingencia, int Orden, bool Activo,
    DateTimeOffset? EstadoDesde, string? EstadoMotivo, string? AtributosJson);

/// <summary>Nodo del arbol con agregados de capacidad (ocupables activos del subarbol).</summary>
public sealed record LocationArbolDto(LocationDto Nodo, IReadOnlyList<LocationArbolDto> Hijos,
    int OcupablesTotal, int OcupablesDisponibles);

/// <remarks>
/// IMP-96 (Capa 8 Ola 8C, U6): DatosExtraJson llega como "{}" en lecturas y listados (puede llevar marcas sensibles de
/// urgencias); solo ActualizarDatosExtraAsync devuelve el JSON que acaba de escribir. Quien necesita el dato lee la
/// entidad Episodio dentro de Application.
/// </remarks>
public sealed record EpisodioDto(Guid Id, Guid PacienteId, string PacienteNombre, string PacienteDocumento,
    EpisodioTipo Tipo, EpisodioEstado Estado, EpisodioPrioridad Prioridad, Guid SucursalId,
    Guid? UnidadActualId, string? UnidadActualNombre, Guid? UbicacionActualId, string? UbicacionActualCodigo,
    DateTimeOffset FechaInicio, DateTimeOffset? FechaFin, string? MotivoConsulta,
    EpisodioTipoIngreso? TipoIngreso, EpisodioTipoEgreso? TipoEgreso, string? DestinoEgreso,
    Guid? EpisodioPadreId, Guid? AsignacionId, string Numero, bool EsNn, string? NnTemporalId,
    string DatosExtraJson);

public sealed record EpisodioParticipanteDto(Guid Id, Guid ProfesionalId, string ProfesionalNombre,
    ParticipanteRol Rol, DateTimeOffset Desde, DateTimeOffset? Hasta);

public sealed record EpisodioUbicacionDto(Guid Id, Guid LocationId, string LocationCodigo, string LocationNombre,
    string? UnidadNombre, DateTimeOffset Desde, DateTimeOffset? Hasta, UbicacionMotivo Motivo, bool EsReserva,
    string? Nota, Guid? ResponsableUsuarioId);

/// <summary>Linea de tiempo unificada (estados, movimientos y participantes) para EpisodioTimeline.razor.</summary>
public sealed record EpisodioTimelineItemDto(DateTimeOffset En, string Tipo, string Titulo, string? Detalle,
    Guid? ActorUsuarioId);

// ---------- Comandos ----------

/// <param name="EstadoInicial">Planned (prealerta / programado) o Arrived (llegada directa). Domiciliario: Planned o InProgress.</param>
/// <param name="LocationInicialId">Si viene: reserva (Planned) u ocupa (resto) en la misma transaccion.</param>
/// <param name="EsTraspaso">IMP-95: permite el hijo con padre Finished (urgencias -> observacion / hospitalizacion / UCI,
/// mismo paciente, dentro de EpisodioService.TraspasoMargen del cierre); auditado episodio.abrir_traspaso.</param>
public sealed record AbrirEpisodioCmd(Guid PacienteId, EpisodioTipo Tipo, Guid SucursalId,
    EpisodioEstado EstadoInicial,
    EpisodioPrioridad Prioridad, string? MotivoConsulta, EpisodioTipoIngreso? TipoIngreso,
    Guid? EpisodioPadreId, Guid? AsignacionId, bool EsNn, string? DatosExtraJson,
    Guid? LocationInicialId,
    Guid? ProfesionalAdmisorId,
    bool EsTraspaso = false);

public sealed record CambiarEstadoEpisodioCmd(Guid EpisodioId, EpisodioEstado NuevoEstado, string? Motivo);
/// <summary>
/// IMP-100 (R-fix de Urgencias, D50; tercera excepcion declarada de la 8.1): ConservarUbicacion = true cierra el episodio
/// sin liberar el box ocupado (queda Ocupada con la ubicacion abierta hasta la entrega del cuerpo). Solo con egreso
/// Fallecimiento; la guarda vive aqui (CerrarAsync rechaza otro egreso). Default false: el cierre comun no cambia.
/// Capa 9 (D39): UbicacionHastaCierre = true libera la ubicacion con la hora de FechaFin (salida registrada tarde) y
/// exige FechaFin y Nota. Default false: la ubicacion se cierra con el reloj, como siempre.
/// </summary>
public sealed record CerrarEpisodioCmd(Guid EpisodioId, EpisodioTipoEgreso TipoEgreso, string? DestinoEgreso,
    DateTimeOffset? FechaFin, string? Nota, bool SaltarLimpieza, bool ConservarUbicacion = false,
    bool UbicacionHastaCierre = false);
public sealed record CancelarEpisodioCmd(Guid EpisodioId, string Motivo);
public sealed record AnularEpisodioCmd(Guid EpisodioId, string Motivo);
public sealed record ReabrirEpisodioCmd(Guid EpisodioId, string Motivo);

/// <summary>ADT A40. D17: <paramref name="ValidadorUsuarioId"/> es un segundo usuario distinto de quien ejecuta
/// (en la Capa 8 sale del codigo generado en Autorizaciones por quien tiene episodios.autorizar_reconciliar_nn).</summary>
public sealed record ReconciliarNnCmd(Guid EpisodioId, Guid PacienteRealId, string Motivo, Guid ValidadorUsuarioId);

public sealed record AgregarParticipanteCmd(Guid EpisodioId, Guid ProfesionalId, ParticipanteRol Rol, DateTimeOffset? Desde);
public sealed record CerrarParticipacionCmd(Guid EpisodioId, Guid ParticipanteId, DateTimeOffset? Hasta);

/// <summary>Merge superficial de claves sobre Episodio.DatosExtraJson (una clave con valor null se elimina).</summary>
public sealed record ActualizarDatosExtraCmd(Guid EpisodioId, string DatosExtraJsonMerge);

public sealed record ReservarUbicacionCmd(Guid EpisodioId, Guid LocationId, string? Nota);
// HoraReal (Capa 9 D39): movimiento registrado tarde. null = reloj, como siempre. Con valor exige Nota, no puede ser
// futura ni cruzarse con otra estancia del recurso o del episodio, y queda auditada.
public sealed record OcuparUbicacionCmd(Guid EpisodioId, Guid LocationId, UbicacionMotivo Motivo, string? Nota, DateTimeOffset? HoraReal = null);
public sealed record MoverUbicacionCmd(Guid EpisodioId, Guid LocationDestinoId, UbicacionMotivo Motivo, string? Nota, bool SaltarLimpiezaOrigen, DateTimeOffset? HoraReal = null);
public sealed record LiberarUbicacionCmd(Guid EpisodioId, UbicacionMotivo Motivo, string? Nota, bool SaltarLimpieza, DateTimeOffset? HoraReal = null);
public sealed record CancelarReservaCmd(Guid EpisodioId, string? Nota);

/// <param name="Cantidad">Mayor que 1 solo al crear (Id == null) niveles ocupables: crea N nodos numerados en una transaccion.</param>
public sealed record GuardarLocationCmd(Guid? Id, Guid? ParentId, LocationNivel Nivel, string Nombre, string? Codigo,
    Guid? SucursalId, LocationServicio? Servicio, LocationAislamiento? AislamientoTipo, LocationSexoCohorte? SexoCohorte,
    int? Capacidad, bool EsContingencia, int Orden, string? AtributosJson = null,
    int Cantidad = 1);

/// <param name="HoraReal">Capa 9 (D39): hora real del cambio si se registra tarde (exige Motivo; solo recursos ocupables).</param>
public sealed record CambiarEstadoLocationCmd(Guid LocationId, LocationEstado NuevoEstado, string? Motivo, DateTimeOffset? HoraReal = null);

/// <summary>
/// Contexto de la operacion sobre Location. Si <paramref name="OrigenSistema"/> != null (ej.
/// "hospitalizacion.asignar_cama", "episodio.cerrar") es una operacion de sistema: se audita con ese
/// origen y NO exige el permiso ubicaciones.bloquear. Si es null mandan PuedeBloquear / PuedeSaltarLimpieza.
/// </summary>
public sealed record LocationOperacionContexto(bool PuedeBloquear, bool PuedeSaltarLimpieza, string? OrigenSistema = null);

/// <summary>Capa 9 (D37): causa de bloqueo de un recurso. Sin el episodio de origen: no es dato para limpieza.</summary>
public sealed record LocationBloqueoDto(Guid Id, Guid LocationId, LocationBloqueoTipo Tipo, string Motivo, Guid? OrigenLocationId,
    bool RequiereLimpieza, DateTimeOffset Desde, DateTimeOffset? VenceEn, DateTimeOffset? Hasta, string? LevantadoMotivo);

/// <summary>Capa 9 (D25, D37): causa que pone el sistema (AislamientoVecino o Cohorte).</summary>
public sealed record AgregarBloqueoCmd(Guid LocationId, LocationBloqueoTipo Tipo, string Motivo, Guid? OrigenLocationId = null,
    Guid? EpisodioOrigenId = null, bool RequiereLimpieza = false, DateTimeOffset? VenceEn = null);
