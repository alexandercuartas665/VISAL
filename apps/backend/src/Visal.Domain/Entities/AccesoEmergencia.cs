using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 20 Ola 2 recortada (doc 3 seccion 2): acceso de emergencia (break-the-glass) de un usuario sobre un paciente
/// con quien no tiene relacion asistencial. Solo con permiso explicito <c>historias.acceso_emergencia</c> y
/// <c>PoliticaAccesoClinico.BreakTheGlassHabilitado</c>. Habilita LECTURA durante la ventana; no otorga escritura
/// adicional. Revision posterior obligatoria (PLA-RN-01) por un usuario distinto del solicitante.
/// Un solo acceso activo por usuario-paciente (UNIQUE parcial WHERE estado = 0). Nunca DELETE fisico.
/// </summary>
public class AccesoEmergencia : TenantEntity
{
    public Guid UsuarioId { get; set; }
    public Guid? ProfesionalId { get; set; }
    public Guid PacienteId { get; set; }
    public Guid? EpisodioId { get; set; }
    public AccesoEmergenciaMotivo Motivo { get; set; }
    /// <summary>Texto libre, minimo <c>PoliticaAccesoClinico.BreakTheGlassJustificacionMinChars</c>.</summary>
    public string Justificacion { get; set; } = null!;
    public DateTimeOffset SolicitadoEn { get; set; }
    /// <summary>SolicitadoEn + BreakTheGlassDuracionMin. VenceEn &lt;= ahora = no vigente aunque Estado siga Activo.</summary>
    public DateTimeOffset VenceEn { get; set; }
    public AccesoEmergenciaEstado Estado { get; set; } = AccesoEmergenciaEstado.Activo;
    public DateTimeOffset? RevocadoEn { get; set; }
    public Guid? RevocadoPorUsuarioId { get; set; }
    public string? RevocadoMotivo { get; set; }
    public Guid? RevisadoPorUsuarioId { get; set; }
    public DateTimeOffset? RevisadoEn { get; set; }
    public AccesoEmergenciaRevision Revision { get; set; } = AccesoEmergenciaRevision.Pendiente;
    public string? RevisionNota { get; set; }
    /// <summary>SolicitadoEn + BreakTheGlassRevisionMaxHoras.</summary>
    public DateTimeOffset RevisionVenceEn { get; set; }
    /// <summary>Cache: lecturas de AuditLecturaHc con este id (incremento atomico desde IClinicalReadAuditor).</summary>
    public int LecturasRegistradas { get; set; }
    /// <summary>AlertaClinica creada al solicitar (cuando exista la Capa 8).</summary>
    public Guid? AlertaId { get; set; }
    public string? IpAddress { get; set; }
}

public enum AccesoEmergenciaMotivo
{
    PacienteCriticoSinAsignacion = 0,
    ProfesionalTratanteNoDisponible = 1,
    Interconsulta = 2,
    Traslado = 3,
    CodigoActivado = 4,
    Otro = 99,
}

public enum AccesoEmergenciaEstado { Activo = 0, Vencido = 1, Revocado = 2 }

public enum AccesoEmergenciaRevision { Pendiente = 0, Justificado = 1, NoJustificado = 2, RequiereInvestigacion = 3 }
