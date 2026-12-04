using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 20 Ola 1 (doc 3 seccion 1): quien abrio que objeto clinico, cuando, desde que pantalla y con que
/// finalidad. Una fila por apertura, exportacion, impresion, intercambio o busqueda de paciente. Append-only:
/// nunca se edita ni se borra; la retencion se hace desacoplando particiones (tabla particionada por mes
/// sobre <see cref="OcurridoEn"/>, PK compuesta <c>(id, ocurrido_en)</c>). La escribe solo IClinicalReadAuditor.
/// </summary>
public class AuditLecturaHc : TenantEntity
{
    /// <summary>PlatformUser que leyo (o el actor del job si la lectura es de un worker).</summary>
    public Guid UsuarioId { get; set; }
    /// <summary>TenantUser.ProfesionalId del usuario, si tiene.</summary>
    public Guid? ProfesionalId { get; set; }
    /// <summary>Paciente leido. Guid.Empty en las busquedas de paciente (no hay paciente todavia).</summary>
    public Guid PacienteId { get; set; }
    public Guid? EpisodioId { get; set; }
    public ObjetoClinicoTipo ObjetoTipo { get; set; }
    /// <summary>Id de la HC, nota, episodio, documento, orden... Guid.Empty en exportaciones y busquedas.</summary>
    public Guid ObjetoId { get; set; }
    /// <summary>Numero visible (HC-000123, URG-SCL-2026-00142) para reportes sin join.</summary>
    public string? ObjetoNumero { get; set; }
    public AccesoClinicoAccion Accion { get; set; }
    public AccesoClinicoFinalidad Finalidad { get; set; }
    /// <summary>Ruta Blazor o endpoint: "/atencion", "GET /admin/plataforma/auditoria-lectura/export.csv".</summary>
    public string Pantalla { get; set; } = null!;
    /// <summary>Resultado de IRelacionAsistencialResolver al momento del acceso.</summary>
    public bool TeniaRelacionAsistencial { get; set; }
    /// <summary>No null si la apertura fue bajo acceso de emergencia (break-the-glass, Ola 2).</summary>
    public Guid? AccesoEmergenciaId { get; set; }
    /// <summary>Copia de la justificacion del acceso de emergencia (desnormalizada para el export).</summary>
    public string? Justificacion { get; set; }
    /// <summary>Claim sid de la cookie (llega con la Ola 2 de sesiones).</summary>
    public string? SesionId { get; set; }
    public string? CorrelationId { get; set; }
    public string? IpAddress { get; set; }
    /// <summary>Clave de particion.</summary>
    public DateTimeOffset OcurridoEn { get; set; }
    /// <summary>Solo para Accion = Exportacion.</summary>
    public int? FilasExportadas { get; set; }
    /// <summary>Filtros de un export, hash de una busqueda, tab abierto... Nunca PHI.</summary>
    public string? DetalleJson { get; set; }
}

public enum ObjetoClinicoTipo
{
    HistoriaClinica = 0,
    NotaMedica = 1,
    Episodio = 2,
    Paciente = 3,
    DocumentoHc = 4,
    Orden = 5,
    Estudio = 6,
    Escala = 7,
    Revision = 8,
    Exportacion = 9,
}

public enum AccesoClinicoAccion
{
    Lectura = 0,
    Exportacion = 1,
    Impresion = 2,
    Intercambio = 3,
    BusquedaPaciente = 4,
}

public enum AccesoClinicoFinalidad
{
    AtencionDirecta = 0,
    Auditoria = 1,
    Administrativa = 2,
    Emergencia = 3,
    Facturacion = 4,
    Investigacion = 5,
    SoporteTecnico = 6,
    Desconocida = 99,
}
