using Visal.Application.Common;

namespace Visal.Application.Episodios;

/// <summary>
/// Ciclo de vida del Episodio (Fase 8.1 doc 4 seccion 2.3). Contrato de transaccion (doc 4 seccion 3, D16):
/// el metodo sin db crea su contexto y es dueno de su transaccion; la sobrecarga con db trabaja sobre el
/// contexto y la transaccion del llamador, no abre ni commitea, y lanza si no hay transaccion abierta.
/// Los permisos los evalua el llamador y llegan como bool.
/// </summary>
public interface IEpisodioService
{
    Task<EpisodioDto> AbrirAsync(AbrirEpisodioCmd cmd, CancellationToken ct = default);
    Task<EpisodioDto> AbrirAsync(IApplicationDbContext db, AbrirEpisodioCmd cmd, CancellationToken ct = default);
    Task<EpisodioDto?> GetAsync(Guid episodioId, CancellationToken ct = default);
    Task<EpisodioDto?> BuscarPorNumeroAsync(string numero, CancellationToken ct = default);
    Task<IReadOnlyList<EpisodioDto>> ListarPorPacienteAsync(Guid pacienteId, bool soloAbiertos = false, CancellationToken ct = default);
    Task<IReadOnlyList<EpisodioDto>> ListarAbiertosAsync(Guid sucursalId, Visal.Domain.Entities.EpisodioTipo? tipo, CancellationToken ct = default);
    Task<EpisodioDto> CambiarEstadoAsync(CambiarEstadoEpisodioCmd cmd, CancellationToken ct = default);
    Task<EpisodioDto> CambiarEstadoAsync(IApplicationDbContext db, CambiarEstadoEpisodioCmd cmd, CancellationToken ct = default);
    Task<EpisodioDto> CerrarAsync(CerrarEpisodioCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default);
    Task<EpisodioDto> CerrarAsync(IApplicationDbContext db, CerrarEpisodioCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default);
    /// <summary>
    /// IMP-98 (Capa 8 cierre de la Ola 8, C1, D21): SEGUNDA excepcion declarada a "no cerrar un padre con hijos abiertos".
    /// Cierra un episodio de urgencias con egreso Hospitalizacion dejando abierto su UNICO hijo abierto, que debe ser
    /// <paramref name="episodioHijoId"/>, de tipo Hospitalizacion, del mismo paciente. Exige la transaccion de quien llama
    /// (el ingreso a cama). Cualquier otro hijo abierto se rechaza como en <see cref="CerrarAsync(IApplicationDbContext, CerrarEpisodioCmd, bool, CancellationToken)"/>.
    /// </summary>
    Task<EpisodioDto> CerrarPorIngresoCamaAsync(IApplicationDbContext db, CerrarEpisodioCmd cmd, Guid episodioHijoId, CancellationToken ct = default);
    Task<EpisodioDto> CancelarAsync(CancelarEpisodioCmd cmd, CancellationToken ct = default);
    /// <summary>Capa 9: cancelar dentro de la transaccion del llamador (solicitud + reserva + episodio).</summary>
    Task<EpisodioDto> CancelarAsync(IApplicationDbContext db, CancelarEpisodioCmd cmd, CancellationToken ct = default);
    Task<EpisodioDto> AnularAsync(AnularEpisodioCmd cmd, bool tienePermisoAnular, CancellationToken ct = default);
    Task<EpisodioDto> ReabrirAsync(ReabrirEpisodioCmd cmd, bool tienePermisoReabrir, CancellationToken ct = default);
    /// <summary>
    /// IMP-135 (Capa 9): deshace <see cref="CerrarPorIngresoCamaAsync"/> cuando el ingreso se anula por error, dentro de la
    /// transaccion del llamador. Solo si el episodio cerro con egreso Hospitalizacion y su hijo ya esta cancelado. No pide
    /// episodios.reabrir: deshace lo que hizo el sistema, no un egreso medico.
    /// </summary>
    Task<EpisodioDto> ReabrirPorIngresoAnuladoAsync(IApplicationDbContext db, ReabrirEpisodioCmd cmd, Guid episodioHijoId, CancellationToken ct = default);
    Task<EpisodioDto> ReconciliarNnAsync(ReconciliarNnCmd cmd, bool tienePermisoReconciliar, CancellationToken ct = default);
    Task<EpisodioParticipanteDto> AgregarParticipanteAsync(AgregarParticipanteCmd cmd, CancellationToken ct = default);
    Task<EpisodioParticipanteDto> AgregarParticipanteAsync(IApplicationDbContext db, AgregarParticipanteCmd cmd, CancellationToken ct = default);
    Task CerrarParticipacionAsync(CerrarParticipacionCmd cmd, CancellationToken ct = default);
    Task CerrarParticipacionAsync(IApplicationDbContext db, CerrarParticipacionCmd cmd, CancellationToken ct = default);
    Task<IReadOnlyList<EpisodioParticipanteDto>> ListarParticipantesAsync(Guid episodioId, bool soloActivos, CancellationToken ct = default);
    Task<EpisodioDto> ActualizarDatosExtraAsync(ActualizarDatosExtraCmd cmd, CancellationToken ct = default);
    Task<EpisodioDto> ActualizarDatosExtraAsync(IApplicationDbContext db, ActualizarDatosExtraCmd cmd, CancellationToken ct = default);
    Task<IReadOnlyList<EpisodioTimelineItemDto>> GetTimelineAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>
    /// IMP-159: el motivo de un caso sensible de urgencias, o de la hospitalizacion que viene de el, solo sale con
    /// verMotivoReservado (VerMotivoReservado de UrgenciasPermisos o de HospitalizacionPermisos, segun el tipo de episodio);
    /// sin el, el inicio del episodio dice que esta reservado.
    /// </summary>
    Task<IReadOnlyList<EpisodioTimelineItemDto>> GetTimelineAsync(Guid episodioId, bool verMotivoReservado, CancellationToken ct = default);
}

/// <summary>Movimientos de un episodio por recursos fisicos ocupables (doc 4 secciones 2.3 y 3).</summary>
public interface IEpisodioUbicacionService
{
    Task<EpisodioUbicacionDto> ReservarAsync(ReservarUbicacionCmd cmd, CancellationToken ct = default);
    Task<EpisodioUbicacionDto> OcuparAsync(OcuparUbicacionCmd cmd, CancellationToken ct = default);
    Task<EpisodioUbicacionDto> MoverAsync(MoverUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default);
    Task LiberarAsync(LiberarUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default);
    Task CancelarReservaAsync(CancelarReservaCmd cmd, CancellationToken ct = default);
    Task<EpisodioUbicacionDto> ReservarAsync(IApplicationDbContext db, ReservarUbicacionCmd cmd, CancellationToken ct = default);
    Task<EpisodioUbicacionDto> OcuparAsync(IApplicationDbContext db, OcuparUbicacionCmd cmd, CancellationToken ct = default);
    Task<EpisodioUbicacionDto> MoverAsync(IApplicationDbContext db, MoverUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default);
    Task LiberarAsync(IApplicationDbContext db, LiberarUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default);
    Task CancelarReservaAsync(IApplicationDbContext db, CancelarReservaCmd cmd, CancellationToken ct = default);
    Task<EpisodioUbicacionDto?> GetActualAsync(Guid episodioId, CancellationToken ct = default);
    Task<IReadOnlyList<EpisodioUbicacionDto>> ListarHistorialAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>Para tableros: episodio que ocupa cada location ocupable de la unidad (null = libre).</summary>
    Task<IReadOnlyDictionary<Guid, EpisodioDto?>> GetOcupacionUnidadAsync(Guid unidadLocationId, CancellationToken ct = default);
}

/// <summary>Arbol fisico y estado operativo de los recursos (doc 4 seccion 2.3).</summary>
public interface ILocationService
{
    Task<IReadOnlyList<LocationArbolDto>> GetArbolAsync(Guid? sucursalId, bool incluirInactivos = false, CancellationToken ct = default);
    Task<IReadOnlyList<LocationDto>> ListarAsync(Visal.Domain.Entities.LocationNivel? nivel, Guid? parentId, Visal.Domain.Entities.LocationServicio? servicio, bool soloActivos = true, CancellationToken ct = default);
    /// <summary>sexoPaciente crudo de Paciente.Sexo; se normaliza con SexoNormalizer (desconocido no restringe).</summary>
    Task<IReadOnlyList<LocationDto>> ListarOcupablesDisponiblesAsync(Guid unidadLocationId, Visal.Domain.Entities.LocationAislamiento? aislamientoRequerido, string? sexoPaciente, CancellationToken ct = default);
    /// <summary>Con Cantidad mayor que 1 devuelve el primer nodo creado.</summary>
    Task<LocationDto> GuardarAsync(GuardarLocationCmd cmd, CancellationToken ct = default);
    Task<IReadOnlyList<LocationDto>> GuardarVariosAsync(GuardarLocationCmd cmd, CancellationToken ct = default);
    /// <summary>Soft-delete; falla si tiene ocupacion abierta o hijos activos.</summary>
    Task DesactivarAsync(Guid locationId, string motivo, CancellationToken ct = default);
    Task<LocationDto> CambiarEstadoAsync(CambiarEstadoLocationCmd cmd, LocationOperacionContexto ctx, CancellationToken ct = default);
    Task<LocationDto> CambiarEstadoAsync(IApplicationDbContext db, CambiarEstadoLocationCmd cmd, LocationOperacionContexto ctx, CancellationToken ct = default);
    /// <summary>Capa 9 (D37): causas de bloqueo de un recurso, la mas reciente primero.</summary>
    Task<IReadOnlyList<LocationBloqueoDto>> ListarBloqueosAsync(Guid locationId, bool soloVigentes = true, CancellationToken ct = default);
    /// <summary>
    /// Capa 9 (D25, D37): suma una causa del SISTEMA (cama vecina de un aislado, reserva de cohorte) en la transaccion de
    /// quien llama. Repetirla no duplica. Las causas del usuario siguen entrando por CambiarEstadoAsync.
    /// </summary>
    Task<LocationBloqueoDto> AgregarBloqueoAsync(IApplicationDbContext db, AgregarBloqueoCmd cmd, string origenSistema, CancellationToken ct = default);
    /// <summary>Levanta una causa del sistema. El recurso se libera (o pasa a limpieza) solo si era la ultima.</summary>
    Task<LocationDto> LevantarBloqueoAsync(IApplicationDbContext db, Guid bloqueoId, string motivo, string origenSistema, CancellationToken ct = default);
    /// <summary>Crea el Location Sede de la sucursal si no existe (idempotente). Devuelve su Id.</summary>
    Task<Guid> AsegurarSedeAsync(Guid sucursalId, CancellationToken ct = default);
}

/// <summary>Compone "{PREFIJO}-{SEDE}-{yyyy}-{00000}" con IConsecutivoService (clave "episodio:{PREFIJO}:{SEDE}:{yyyy}").</summary>
public interface IEpisodioNumeroService
{
    Task<string> SiguienteAsync(Visal.Domain.Entities.EpisodioTipo tipo, Guid sucursalId, int anio, CancellationToken ct = default);
    Task<string> SiguienteAsync(IApplicationDbContext db, Visal.Domain.Entities.EpisodioTipo tipo, Guid sucursalId, int anio, CancellationToken ct = default);
}

/// <summary>
/// Gancho para capas que guardan PacienteId redundante (Lab, Imagen, Farmacia, Referencia, Cuentas): se
/// invoca dentro de la transaccion de ReconciliarNnAsync y recibe su contexto (D20, contrato D16: escribe
/// con <paramref name="db"/>, no abre ni commitea). Sin implementaciones registradas no hace nada.
/// </summary>
public interface IReconciliacionNnListener
{
    Task OnPacienteReconciliadoAsync(IApplicationDbContext db, Guid episodioId, Guid pacienteProvisionalId, Guid pacienteRealId, CancellationToken ct);
}
