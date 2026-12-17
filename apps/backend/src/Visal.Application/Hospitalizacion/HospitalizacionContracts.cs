using Visal.Application.Episodios;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;

namespace Visal.Application.Hospitalizacion;

/// <summary>Estancia del episodio de Hospitalizacion despues del ingreso (Capa 9 doc 4 seccion 3).</summary>
public interface IHospitalizacionService
{
    Task<HospitalizacionEpisodioDto?> GetAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<PaginaDto<HospitalizacionEpisodioDto>> ListarAsync(HospitalizacionFiltro filtro, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Enfermeria recibe al paciente en la cama: Arrived pasa a InProgress.</summary>
    Task<HospitalizacionEpisodioDto> RecibirAsync(RecibirCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>No se desmarca; repetirlo no cambia quien ni cuando lo verifico.</summary>
    Task<HospitalizacionEpisodioDto> VerificarBrazaleteAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<HospitalizacionEpisodioDto> ActualizarDatosIngresoAsync(ActualizarDatosIngresoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
}

/// <summary>Mapa de camas. Un numero fijo de consultas por llamada, sin importar cuantas camas haya.</summary>
public interface IHospitalizacionTableroService
{
    Task<MapaCamasDto> GetMapaAsync(Guid unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<IReadOnlyList<UnidadResumenDto>> GetResumenSedeAsync(Guid sucursalId, CancellationToken ct = default);
}

public sealed record RecibirCmd(Guid EpisodioId, Guid EnfermeraProfesionalId, string? Nota = null);

public sealed record ActualizarDatosIngresoCmd(Guid EpisodioId, string? AcompananteNombre, string? AcompananteParentesco, string? AcompananteTelefono,
    bool RequiereAcompanantePermanente, bool RiesgoFuga, string? AutorizacionNumero, int? DiasAutorizados, DateTimeOffset? AutorizacionVenceEn,
    string? Observaciones);

public sealed record HospitalizacionFiltro(Guid? SucursalId, Guid? UnidadLocationId = null, IReadOnlyList<EpisodioEstado>? Estados = null,
    string? ServicioTratante = null, Guid? MedicoTratanteId = null, DateTimeOffset? Desde = null, DateTimeOffset? Hasta = null, string? Texto = null,
    bool SoloAbiertos = true, int Pagina = 1, int Tamano = 50);

public sealed record HospitalizacionIngresoDto(string ServicioTratante, string? DiagnosticoIngresoCodigo, string? DiagnosticoIngresoNombre,
    LocationAislamiento? AislamientoRequerido, string? AislamientoMotivo, bool RequiereMonitoreo, bool RequiereAcompanantePermanente,
    bool BrazaleteVerificado, DateTimeOffset? BrazaleteVerificadoEn, string? BrazaleteVerificadoPorNombre,
    bool RiesgoCaidas, bool RiesgoUlceras, bool RiesgoFuga, bool MonitoreoIntensivoEnPiso,
    string? AcompananteNombre, string? AcompananteParentesco, string? AcompananteTelefono,
    string? AutorizacionNumero, int? DiasAutorizados, DateTimeOffset? AutorizacionVenceEn, string? Observaciones,
    DateTimeOffset? AltaPrevistaEn = null, string? AltaPrevistaNota = null);

/// <param name="Resumen">null sin permiso para ver datos clinicos.</param>
public sealed record PlanCuidadoResumenDto(int Secuencia, string? Turno, string? Resumen, DateTimeOffset OcurridoEn, bool Vencido);

public sealed record PermisoSalidaResumenDto(Guid Id, DateTimeOffset SalidaEn, DateTimeOffset RetornoEsperadoEn, bool Vencido, bool CamaLiberada);

/// <summary>
/// Episodio de Hospitalizacion para el mapa, la lista y la ficha. Mismo recorte que <see cref="SolicitudIngresoDto"/>: sin
/// VerNombre no trae nombre, documento ni datos clinicos. Egreso y codigo azul se agregan al final en las olas que los llenan.
/// </summary>
/// <param name="EnCamaDesde">Inicio de la ubicacion actual.</param>
/// <param name="IngresadaEn">Llegada fisica a la primera cama; de aqui salen los dias de estancia.</param>
/// <param name="UltimaEvolucionEn">Ultima historia o evolucion del episodio.</param>
/// <param name="SinEvolucion">Paso el plazo de la sede sin una.</param>
/// <param name="HijoCriticoNumero">Episodio de UCI o quirofano abierto, si lo hay.</param>
public sealed record HospitalizacionEpisodioDto(EpisodioDto Episodio, Guid PacienteId, string PacienteNombre, string PacienteIniciales,
    int? Edad, string? Sexo, string? TipoDocumento, string? NumeroDocumento, string? AseguradoraNombre,
    Guid? SolicitudId, SolicitudOrigen? Origen, SolicitudEstado? SolicitudEstado, DateTimeOffset? SolicitadaEn,
    Guid? EpisodioPadreId, string? EpisodioPadreNumero, EpisodioTipo? EpisodioPadreTipo, string? ReferenciaExterna,
    HospitalizacionIngresoDto? Ingreso, string? CamaCodigo, Guid? CamaLocationId, bool CamaEsReserva, string? HabitacionNombre, string? UnidadNombre,
    Guid? UnidadLocationId, DateTimeOffset? EnCamaDesde, bool CamaEsContingencia, DateTimeOffset? IngresadaEn,
    Guid? MedicoTratanteProfesionalId, string? MedicoTratanteNombre, Guid? EnfermeraJefeProfesionalId, string? EnfermeraJefeNombre,
    int DiasEstancia, int AlertasAbiertas, bool EstanciaProlongada, string? HijoCriticoNumero, bool TienePlanVigente, bool PuedeVerNombre,
    PlanCuidadoResumenDto? Plan = null, int InterconsultasAbiertas = 0, int InterconsultasVencidas = 0, PermisoSalidaResumenDto? Permiso = null,
    TrasladoPendienteDto? Traslado = null, DateTimeOffset? UltimaEvolucionEn = null, bool SinEvolucion = false);

public sealed record MapaCamasDto(Guid UnidadLocationId, string UnidadNombre, string? UnidadCodigo, Guid SucursalId, DateTimeOffset GeneradoEn,
    IReadOnlyList<HabitacionMapaDto> Habitaciones, MapaCamasContadoresDto Contadores, IReadOnlyList<SolicitudIngresoDto> SolicitudesPendientes,
    bool HabilitadoProduccion, int TableroRefrescoSeg, bool PuedeVerNombre);

/// <param name="Habitacion">null = camas que cuelgan directo de la unidad (sala abierta o pasillo).</param>
public sealed record HabitacionMapaDto(LocationDto? Habitacion, IReadOnlyList<CamaMapaDto> Camas);

/// <param name="Reserva">Solicitud que tiene reservada la cama.</param>
/// <param name="Llega">Paciente que viene en traslado a esta cama; sigue en la suya hasta que lo reciban.</param>
/// <param name="NivelRealce">1 aislamiento, 2 estancia prolongada o riesgo, 4 contingencia ocupada, 0 ninguno. El 3 (alta medica) llega con el egreso.</param>
/// <param name="Limpieza">Ola 5: la tarea de la cama en limpieza (sin datos del paciente).</param>
/// <param name="CodigoAzul">Ola 5: el ocupante tiene un codigo activo (la cama parpadea).</param>
public sealed record CamaMapaDto(LocationDto Cama, HospitalizacionEpisodioDto? Ocupante, SolicitudIngresoDto? Reserva, bool TieneMonitor, int NivelRealce,
    HospitalizacionEpisodioDto? Llega = null, CamaLimpiezaDto? Limpieza = null, bool CodigoAzul = false);

/// <param name="Estado">null = en limpieza y nadie la ha tomado.</param>
public sealed record CamaLimpiezaDto(TareaLimpiezaTipo Tipo, TareaLimpiezaEstado? Estado, string? Operario, bool EsperaVerificacion);

public sealed record MapaCamasContadoresDto(int Disponibles, int Ocupadas, int Reservadas, int Limpieza, int Aislamiento, int Bloqueadas, int Mantenimiento,
    int ContingenciaEnUso, int ContingenciaMax, int SolicitudesPendientes, int CapacidadActiva, decimal OcupacionPct, int? LimpiezaP75MinHoy = null);

public sealed record UnidadResumenDto(Guid UnidadLocationId, string Nombre, string? Codigo, int Ocupadas, int CapacidadActiva, int Disponibles, int SolicitudesPendientes);
