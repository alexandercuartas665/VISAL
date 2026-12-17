using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Solicitudes de ingreso (Capa 9 doc 4 seccion 3, D3, D24, D28): nacen con un episodio de Hospitalizacion en Planned,
/// reservan cama y terminan en el ingreso fisico. Cada accion es una sola transaccion: si falla un paso no queda nada.
/// </summary>
public interface ISolicitudIngresoService
{
    /// <summary>Abre el episodio HOS en Planned (o adopta el que el paciente ya tenga sin solicitud) y su solicitud Pendiente.</summary>
    Task<SolicitudIngresoDto> CrearAsync(CrearSolicitudCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Todas las camas de la unidad (o de la sede), las compatibles primero. Las demas dicen por que no sirven.</summary>
    Task<IReadOnlyList<CamaPropuestaDto>> ProponerCamasAsync(Guid solicitudId, Guid? unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<SolicitudIngresoDto> AsignarCamaAsync(AsignarCamaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<SolicitudIngresoDto> LiberarReservaAsync(Guid solicitudId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Vuelve a contar desde ahora el plazo para que llegue el paciente.</summary>
    Task<SolicitudIngresoDto> RenovarReservaAsync(Guid solicitudId, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Llegada a la cama: ocupa, cierra urgencias si el paciente viene de alli (D28) y crea el ingreso.</summary>
    Task<Guid> IngresarAsync(IngresarCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <param name="desdeUrgencias">La decision la revierte quien la tomo: no hace falta avisarle.</param>
    Task<SolicitudIngresoDto> CancelarAsync(Guid solicitudId, string motivo, HospitalizacionPermisos permisos, bool desdeUrgencias = false, CancellationToken ct = default);
    Task<SolicitudIngresoDto> RechazarAsync(Guid solicitudId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<SolicitudIngresoDto> CambiarPrioridadAsync(Guid solicitudId, SolicitudPrioridad prioridad, string nota, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>D24: solo en Pendiente; con cama asignada primero se libera la reserva.</summary>
    Task<SolicitudIngresoDto> ActualizarRequisitosAsync(ActualizarRequisitosCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<SolicitudIngresoDto?> GetAsync(Guid solicitudId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Ultima solicitud que nacio de un episodio de urgencias, quirofano o UCI (abierta o cerrada); null si no hay.</summary>
    Task<SolicitudIngresoDto?> GetPorOrigenAsync(Guid episodioOrigenId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<IReadOnlyList<SolicitudIngresoDto>> ListarColaAsync(Guid sucursalId, Guid? unidadLocationId, bool incluirCerradasHoy, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Episodios HOS en Planned sin solicitud, creados por otra via.</summary>
    Task<IReadOnlyList<EpisodioDto>> ListarHuerfanosAsync(HuerfanosFiltro filtro, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Profesionales vinculados a la sede (todos si la sede no tiene ninguno vinculado).</summary>
    Task<IReadOnlyList<ProfesionalOpcionDto>> ListarProfesionalesAsync(Guid sucursalId, CancellationToken ct = default);
    /// <summary>Unidades de hospitalizacion activas de la sede.</summary>
    Task<IReadOnlyList<LocationDto>> ListarUnidadesAsync(Guid sucursalId, CancellationToken ct = default);
}

public sealed record ProfesionalOpcionDto(Guid Id, string Nombre);

public sealed record HuerfanosFiltro(Guid SucursalId, Guid? UnidadLocationId = null, DateTimeOffset? Desde = null, int Max = 100);

public sealed record CrearSolicitudCmd(Guid PacienteId, Guid SucursalId, SolicitudOrigen Origen, Guid? EpisodioOrigenId, string? ReferenciaExterna,
    SolicitudPrioridad Prioridad, string ServicioSolicitado, Guid? UnidadSolicitadaId, LocationAislamiento? AislamientoRequerido,
    bool RequiereMonitoreo, string? MotivoIngreso, string? DiagnosticoCodigo, string? DiagnosticoNombre, Guid SolicitadaPorProfesionalId,
    DateTimeOffset? SolicitadaEn = null, DateTimeOffset? ProgramadaPara = null, string? Nota = null);

public sealed record ActualizarRequisitosCmd(Guid SolicitudId, string ServicioSolicitado, Guid? UnidadSolicitadaId,
    LocationAislamiento? AislamientoRequerido, bool RequiereMonitoreo, string Nota);

public sealed record AsignarCamaCmd(Guid SolicitudId, Guid CamaLocationId, string? Nota = null, bool ForzarContingencia = false);

/// <param name="CamaLocationId">null = la reservada.</param>
/// <param name="LlegadaMotivo">Obligatorio si LlegadaEn no es la hora actual (registro tardio).</param>
public sealed record IngresarCmd(Guid SolicitudId, Guid? CamaLocationId, DateTimeOffset? LlegadaEn, string ServicioTratante,
    Guid MedicoTratanteProfesionalId, Guid? EnfermeraJefeProfesionalId, string? DiagnosticoIngresoCodigo, string? DiagnosticoIngresoNombre,
    LocationAislamiento? AislamientoRequerido, string? AislamientoMotivo, bool RequiereAcompanantePermanente, bool RiesgoFuga,
    string? AcompananteNombre, string? AcompananteParentesco, string? AcompananteTelefono, string? AutorizacionNumero, int? DiasAutorizados,
    DateTimeOffset? AutorizacionVenceEn, string? Observaciones, string? LlegadaMotivo = null);

public sealed record CamaPropuestaDto(LocationDto Cama, string? HabitacionNombre, string UnidadNombre, bool Compatible, IReadOnlyList<string> Motivos, int Puntaje);

/// <summary>
/// Solicitud para la cola y el mapa. Sin <see cref="HospitalizacionPermisos.VerNombre"/> llega con iniciales y sin documento,
/// motivo ni diagnostico: el recorte se hace en el servidor.
/// </summary>
/// <param name="OrigenAbierto">El episodio de origen sigue abierto: el paciente espera la cama alli.</param>
/// <param name="CodigosOrigenActivos">Codigos sin cerrar en el episodio de origen; impiden el ingreso.</param>
/// <param name="EsperaExcedida">Pendiente por mas tiempo que el plazo de la politica de la sede.</param>
public sealed record SolicitudIngresoDto(Guid Id, Guid EpisodioId, string EpisodioNumero, Guid PacienteId, string PacienteNombre, string? PacienteDocumento,
    int? Edad, string? Sexo, bool EsNn, Guid SucursalId,
    SolicitudOrigen Origen, Guid? EpisodioOrigenId, string? EpisodioOrigenNumero, EpisodioTipo? EpisodioOrigenTipo, bool OrigenAbierto,
    string? OrigenUbicacion, IReadOnlyList<string> CodigosOrigenActivos, string? ReferenciaExterna,
    SolicitudPrioridad Prioridad, string ServicioSolicitado, Guid? UnidadSolicitadaId, string? UnidadSolicitadaNombre,
    LocationAislamiento? AislamientoRequerido, bool RequiereMonitoreo, string? MotivoIngreso, string? DiagnosticoCodigo, string? DiagnosticoNombre,
    Guid SolicitadaPorProfesionalId, string? SolicitadaPorNombre, DateTimeOffset SolicitadaEn, DateTimeOffset? ProgramadaPara,
    SolicitudEstado Estado, Guid? CamaAsignadaId, string? CamaAsignadaCodigo, DateTimeOffset? CamaAsignadaEn, string? CamaAsignadaPorNombre,
    DateTimeOffset? IngresadaEn, DateTimeOffset? CerradaEn, string? CierreMotivo, string? Nota, bool EsperaExcedida);

/// <summary>
/// Cierra una solicitud abierta con su reserva, los bloqueos de las camas vecinas y su episodio, en la transaccion de quien
/// llama. Va aparte de <see cref="ISolicitudIngresoService"/> porque tambien lo usa el egreso de urgencias.
/// </summary>
public interface ISolicitudIngresoCierre
{
    /// <param name="hacia">Cancelada o Rechazada.</param>
    Task CerrarAsync(IApplicationDbContext db, SolicitudIngreso solicitud, SolicitudEstado hacia, string motivo, CancellationToken ct);
}
