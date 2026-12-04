using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 20 Ola 1 (doc 3 seccion 3): politica de acceso clinico, singleton por tenant (UNIQUE tenant_id, patron
/// RevisionPolicy). Mientras <see cref="HabilitadoProduccion"/> sea false la capa audita y mide pero no bloquea
/// aperturas ni exige MFA (modo observacion). Los valores por defecto son propuesta tecnica a calibrar por el
/// cliente. Las secciones de MFA y sesiones se guardan desde la Ola 1 pero no tienen efecto hasta que el login
/// las lea (MFA/sesiones, sin fecha).
/// </summary>
public class PoliticaAccesoClinico : TenantEntity
{
    public bool HabilitadoProduccion { get; set; }

    // Auditoria de lectura
    public bool AuditarLecturaHabilitada { get; set; } = true;
    public bool AuditarBusquedasPaciente { get; set; }
    /// <summary>20 anos (mismo horizonte que la HC). Nunca menor a 60.</summary>
    public int RetencionAuditLecturaMeses { get; set; } = 240;
    public int AlertarLecturasNoAsignadasPorUsuarioDia { get; set; } = 20;

    // Relacion asistencial y acceso de emergencia (break-the-glass)
    public bool ExigirRelacionAsistencial { get; set; }
    public bool BreakTheGlassHabilitado { get; set; } = true;
    public int BreakTheGlassDuracionMin { get; set; } = 240;
    public int BreakTheGlassJustificacionMinChars { get; set; } = 20;
    public int BreakTheGlassRevisionMaxHoras { get; set; } = 72;
    public bool BreakTheGlassNotificarOwnerEmail { get; set; } = true;

    // MFA (TOTP) - sin efecto hasta la ola de MFA/sesiones
    public bool MfaObligatoriaOwnerAdmin { get; set; }
    public string MfaObligatoriaPermisosCsv { get; set; } = "";
    public int MfaGraciaDias { get; set; } = 7;
    public bool MfaRecordarDispositivoDias { get; set; }

    // Sesiones y login - sin efecto hasta la ola de MFA/sesiones
    public int SesionMaxHoras { get; set; } = 8;
    public int SesionInactividadMin { get; set; } = 60;
    public int SesionesConcurrentesMax { get; set; } = 3;
    public int LoginIntentosMax { get; set; } = 5;
    public int LoginBloqueoMin { get; set; } = 15;
    public bool CerrarSesionesAlCambiarRol { get; set; } = true;
}
