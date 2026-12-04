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
/// Decide antes de abrir un objeto clinico (Ola 2 recortada, D4). Orden: modo observacion (politica no habilitada en
/// produccion) -> Permitido; relacion asistencial -> Permitido; acceso de emergencia vigente -> Permitido con su id;
/// sin <c>ExigirRelacionAsistencial</c> -> Permitido; si no, <see cref="AccesoClinicoResultado.RequiereAccesoEmergencia"/>
/// (o <see cref="AccesoClinicoResultado.Denegado"/> si el break-the-glass esta deshabilitado). Solo decide LECTURA: no
/// toca permisos de escritura.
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

// ---------- Ola 2 recortada: acceso de emergencia (doc 4 seccion 3.1) ----------

/// <summary>
/// Break-the-glass (doc 3 seccion 2, PLA-RN-01). Reglas en servidor: permiso explicito <c>historias.acceso_emergencia</c>
/// (lo resuelve la web y lo pasa en <c>tienePermiso</c>), <c>BreakTheGlassHabilitado</c>, justificacion minima, un activo
/// por usuario-paciente, revisor distinto del solicitante y con <c>plataforma.accesos_emergencia.revisar</c>.
/// Vencimiento perezoso: <c>VenceEn &lt;= ahora</c> no es vigente aunque <c>Estado</c> siga Activo; Solicitar marca los
/// vencidos en la misma transaccion antes de insertar. <see cref="ExpirarVencidosAsync"/> queda para el worker.
/// </summary>
public interface IAccesoEmergenciaService
{
    /// <summary>Si ya hay un acceso vigente del usuario sobre el paciente lo devuelve (no crea otro).</summary>
    Task<AccesoEmergenciaDto> SolicitarAsync(SolicitarAccesoEmergenciaCmd cmd, bool tienePermiso, CancellationToken ct = default);
    /// <summary>Acceso vigente (Activo y VenceEn &gt; ahora) del usuario sobre el paciente, o null.</summary>
    Task<AccesoEmergenciaDto?> GetActivoAsync(Guid usuarioId, Guid pacienteId, CancellationToken ct = default);
    /// <summary><paramref name="usuarioId"/> = quien revoca: el propio solicitante o un revisor (<paramref name="tienePermisoRevisar"/>).</summary>
    Task<AccesoEmergenciaDto> RevocarAsync(Guid id, Guid usuarioId, string motivo, bool tienePermisoRevisar = false, CancellationToken ct = default);
    Task<AccesoEmergenciaDto> RevisarAsync(RevisarAccesoEmergenciaCmd cmd, bool tienePermisoRevisar, CancellationToken ct = default);
    /// <summary>Pendientes de revision primero (por RevisionVenceEn), luego por SolicitadoEn DESC. Maximo 500.</summary>
    Task<IReadOnlyList<AccesoEmergenciaDto>> ListarAsync(AccesoEmergenciaFiltro filtro, CancellationToken ct = default);
    /// <summary>Marca Vencido los Activo con VenceEn &lt;= ahora del tenant actual. Devuelve cuantos.</summary>
    Task<int> ExpirarVencidosAsync(CancellationToken ct = default);
}

public sealed record SolicitarAccesoEmergenciaCmd(Guid PacienteId, Guid? EpisodioId, AccesoEmergenciaMotivo Motivo, string Justificacion);

public sealed record RevisarAccesoEmergenciaCmd(Guid AccesoId, AccesoEmergenciaRevision Revision, string? Nota);

public sealed record AccesoEmergenciaFiltro(AccesoEmergenciaEstado? Estado, AccesoEmergenciaRevision? Revision, Guid? UsuarioId, Guid? PacienteId,
    DateTimeOffset? Desde, DateTimeOffset? Hasta);

/// <summary>
/// <see cref="Estado"/> es el efectivo (Activo con VenceEn pasado se informa como Vencido). Sin nombre del paciente:
/// solo su documento enmascarado (mismo criterio del tab Auditoria de lectura).
/// </summary>
public sealed record AccesoEmergenciaDto(Guid Id, Guid UsuarioId, string UsuarioNombre, Guid? ProfesionalId, Guid PacienteId,
    string PacienteDocumentoEnmascarado, Guid? EpisodioId, AccesoEmergenciaMotivo Motivo, string Justificacion, DateTimeOffset SolicitadoEn,
    DateTimeOffset VenceEn, AccesoEmergenciaEstado Estado, bool Vigente, DateTimeOffset? RevocadoEn, string? RevocadoPorNombre, string? RevocadoMotivo,
    AccesoEmergenciaRevision Revision, string? RevisadoPorNombre, DateTimeOffset? RevisadoEn, string? RevisionNota, DateTimeOffset RevisionVenceEn,
    bool RevisionVencida, int LecturasRegistradas, string? IpAddress);

/// <summary>
/// Alertas de la plataforma (doc 4 seccion 9). Hoy la Capa 20 va antes que la 8: la implementacion es correo al Owner
/// por la cuenta de correo de la agencia; cuando llegue la Capa 8 se registra la de AlertaClinica sin tocar llamadores.
/// Nunca lanza. Sin datos del paciente en el texto.
/// </summary>
public interface IPlataformaAlertNotifier
{
    Task NotificarAsync(PlataformaAlerta alerta, CancellationToken ct = default);
}

/// <summary><paramref name="Tipo"/>: una de <see cref="PlataformaAlertTipos"/>. Cuerpo en texto plano, sin PHI.</summary>
public sealed record PlataformaAlerta(string Tipo, string Asunto, string Cuerpo, Guid? EntidadId);

public static class PlataformaAlertTipos
{
    /// <summary>Acceso de emergencia solicitado (BreakTheGlassNotificarOwnerEmail).</summary>
    public const string BtgSolicitado = "plat.btg_solicitado";
}
