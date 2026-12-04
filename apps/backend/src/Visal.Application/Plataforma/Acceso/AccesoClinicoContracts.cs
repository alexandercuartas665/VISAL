using Visal.Application.Tenancy;
using Visal.Domain.Entities;

namespace Visal.Application.Plataforma.Acceso;

// Capa 20 Ola 1 (doc 4 seccion 3.1): contratos de acceso clinico. Estilo IRevisionClinicaService: records sealed,
// CancellationToken ct = default, InvalidOperationException con mensaje en espanol.

/// <summary>
/// Unico escritor de <see cref="AuditLecturaHc"/>. Insert sincrono en contexto corto (D3). Nunca lanza: captura
/// las excepciones, las logea sin PHI y sigue (la lectura clinica no se bloquea por un fallo de auditoria).
/// Toma usuario y tenant de <c>ITenantContext</c>; IP, correlation id y sesion de <see cref="IClinicalAccessOrigen"/>.
/// </summary>
public interface IClinicalReadAuditor
{
    Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default);
    Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default);
    /// <summary>Solo registra si la politica tiene <c>AuditarBusquedasPaciente</c>. Nunca guarda el texto buscado, solo su hash.</summary>
    Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default);
}

public sealed record LecturaClinicaCmd(Guid PacienteId, ObjetoClinicoTipo ObjetoTipo, Guid ObjetoId, string? ObjetoNumero, string Pantalla,
    AccesoClinicoFinalidad Finalidad, Guid? EpisodioId, Guid? AccesoEmergenciaId, string? DetalleJson);

public sealed record ExportacionClinicaCmd(Guid? PacienteId, ObjetoClinicoTipo ObjetoTipo, string Pantalla, int FilasExportadas, string FiltrosJson,
    AccesoClinicoAccion Accion = AccesoClinicoAccion.Exportacion);

/// <summary>
/// Origen tecnico de la peticion (IP, correlation id, sesion). Lo implementa la capa web; en procesos sin peticion
/// (tests, workers) devuelve null en todo.
/// </summary>
public interface IClinicalAccessOrigen
{
    string? IpAddress { get; }
    string? CorrelationId { get; }
    string? SesionId { get; }
}

/// <summary>Origen vacio (tests, workers, Visal.Api).</summary>
public sealed class NullClinicalAccessOrigen : IClinicalAccessOrigen
{
    public string? IpAddress => null;
    public string? CorrelationId => null;
    public string? SesionId => null;
}

/// <summary>
/// Relacion asistencial vigente usuario-paciente. Fuentes, en orden: (1) turno de asignacion sin cierre de periodo
/// del profesional del usuario; (2) participante activo de un episodio del paciente; (3) rol Owner/Admin del tenant
/// (o SuperAdmin de plataforma); (4) permiso <c>historias.revisar</c>. Cache 60 s por (usuario, paciente).
/// </summary>
public interface IRelacionAsistencialResolver
{
    Task<RelacionAsistencialDto> ResolverAsync(Guid usuarioId, Guid pacienteId, CancellationToken ct = default);
}

/// <summary>Fuente: "asignacion_turno:{id}" | "episodio_participante:{id}" | "rol:Owner" | "rol:Admin" | "rol:SuperAdmin" | "permiso:historias.revisar".</summary>
public sealed record RelacionAsistencialDto(bool TieneRelacion, string? Fuente);

/// <summary>
/// Decide antes de abrir un objeto clinico. Ola 1: modo observacion, siempre <see cref="AccesoClinicoResultado.Permitido"/>
/// pero informa si habia relacion asistencial. El bloqueo (break-the-glass) llega con la Ola 2 recortada.
/// </summary>
public interface IClinicalAccessGuard
{
    Task<AccesoClinicoDecision> EvaluarAsync(Guid usuarioId, Guid pacienteId, ObjetoClinicoTipo objetoTipo, CancellationToken ct = default);
}

public sealed record AccesoClinicoDecision(AccesoClinicoResultado Resultado, bool TieneRelacionAsistencial, Guid? AccesoEmergenciaActivoId, string? Mensaje);

public enum AccesoClinicoResultado { Permitido = 0, RequiereAccesoEmergencia = 1, Denegado = 2 }

/// <summary>Lectura del tab "Auditoria de lectura" (H1). <see cref="IClinicalReadAuditor"/> solo escribe; este servicio solo lee.</summary>
public interface IAuditLecturaConsultaService
{
    /// <summary>OcurridoEn DESC. Hasta - Desde maximo 93 dias.</summary>
    Task<PaginaDto<AuditLecturaDto>> ListarAsync(AuditLecturaFiltro f, int pagina, int tam, CancellationToken ct = default);
    Task<IReadOnlyList<AuditLecturaResumenUsuarioDto>> ResumenPorUsuarioAsync(DateTimeOffset desde, DateTimeOffset hasta, CancellationToken ct = default);
    /// <summary>Todas las lecturas de un paciente, sin tope de 93 dias (derecho de acceso del titular, PLA-CA-02).</summary>
    Task<PaginaDto<AuditLecturaDto>> GetHistorialPacienteAsync(Guid pacienteId, int pagina, int tam, CancellationToken ct = default);
    /// <summary>Fuente "Consola SQL": SqlConsoleLog del tenant actual, solo lectura.</summary>
    Task<IReadOnlyList<SqlConsoleLogDto>> ListarConsolaSqlAsync(DateTimeOffset desde, DateTimeOffset hasta, Guid? usuarioId, CancellationToken ct = default);
    /// <summary>Encabezado + una linea por fila. Lo consume GET /admin/plataforma/auditoria-lectura/export.csv.</summary>
    IAsyncEnumerable<string> ExportarCsvAsync(AuditLecturaFiltro f, CancellationToken ct = default);
}

public sealed record AuditLecturaFiltro(Guid? PacienteId, Guid? UsuarioId, ObjetoClinicoTipo? ObjetoTipo, AccesoClinicoAccion? Accion, AccesoClinicoFinalidad? Finalidad,
    bool SoloSinRelacion, bool SoloBajoEmergencia, Guid? AccesoEmergenciaId, string? Pantalla, AuditLecturaFuente Fuente, Guid? SucursalId, string? Texto,
    DateTimeOffset Desde, DateTimeOffset Hasta);

public enum AuditLecturaFuente { AuditLectura = 0, ConsolaSql = 1 }

public sealed record AuditLecturaDto(Guid Id, Guid UsuarioId, string UsuarioNombre, Guid? ProfesionalId, Guid PacienteId, string PacienteDocumentoEnmascarado,
    Guid? EpisodioId, ObjetoClinicoTipo ObjetoTipo, Guid ObjetoId, string? ObjetoNumero, AccesoClinicoAccion Accion, AccesoClinicoFinalidad Finalidad,
    string Pantalla, bool TeniaRelacionAsistencial, Guid? AccesoEmergenciaId, string? Justificacion, string? SesionId, string? CorrelationId,
    string? IpAddress, DateTimeOffset OcurridoEn, int? FilasExportadas, string? DetalleJson);

public sealed record AuditLecturaResumenUsuarioDto(Guid UsuarioId, string UsuarioNombre, int Lecturas, int SinRelacion, int BajoEmergencia,
    int Exportaciones, int PacientesDistintos);

/// <summary>Pagina server-side. Compartido por toda la Capa 20 (bandeja, auditoria, registros de contingencia).</summary>
public sealed record PaginaDto<T>(IReadOnlyList<T> Items, int Pagina, int Tamano, long Total);

/// <summary>Singleton por tenant. GetAsync nunca null (defaults si no hay fila); SaveAsync upsert + auditoria.</summary>
public interface IPoliticaAccesoClinicoService
{
    Task<PoliticaAccesoClinicoDto> GetAsync(CancellationToken ct = default);
    Task<PoliticaAccesoClinicoDto> SaveAsync(PoliticaAccesoClinicoDto dto, CancellationToken ct = default);
}

public sealed record PoliticaAccesoClinicoDto(
    bool HabilitadoProduccion,
    bool AuditarLecturaHabilitada,
    bool AuditarBusquedasPaciente,
    int RetencionAuditLecturaMeses,
    int AlertarLecturasNoAsignadasPorUsuarioDia,
    bool ExigirRelacionAsistencial,
    bool BreakTheGlassHabilitado,
    int BreakTheGlassDuracionMin,
    int BreakTheGlassJustificacionMinChars,
    int BreakTheGlassRevisionMaxHoras,
    bool BreakTheGlassNotificarOwnerEmail,
    bool MfaObligatoriaOwnerAdmin,
    string MfaObligatoriaPermisosCsv,
    int MfaGraciaDias,
    bool MfaRecordarDispositivoDias,
    int SesionMaxHoras,
    int SesionInactividadMin,
    int SesionesConcurrentesMax,
    int LoginIntentosMax,
    int LoginBloqueoMin,
    bool CerrarSesionesAlCambiarRol)
{
    /// <summary>Valores por defecto de la entidad (propuesta tecnica a calibrar por el cliente).</summary>
    public static PoliticaAccesoClinicoDto Defaults { get; } = Desde(new PoliticaAccesoClinico());

    public static PoliticaAccesoClinicoDto Desde(PoliticaAccesoClinico p) => new(
        p.HabilitadoProduccion, p.AuditarLecturaHabilitada, p.AuditarBusquedasPaciente, p.RetencionAuditLecturaMeses,
        p.AlertarLecturasNoAsignadasPorUsuarioDia, p.ExigirRelacionAsistencial, p.BreakTheGlassHabilitado, p.BreakTheGlassDuracionMin,
        p.BreakTheGlassJustificacionMinChars, p.BreakTheGlassRevisionMaxHoras, p.BreakTheGlassNotificarOwnerEmail, p.MfaObligatoriaOwnerAdmin,
        p.MfaObligatoriaPermisosCsv, p.MfaGraciaDias, p.MfaRecordarDispositivoDias, p.SesionMaxHoras, p.SesionInactividadMin,
        p.SesionesConcurrentesMax, p.LoginIntentosMax, p.LoginBloqueoMin, p.CerrarSesionesAlCambiarRol);
}
