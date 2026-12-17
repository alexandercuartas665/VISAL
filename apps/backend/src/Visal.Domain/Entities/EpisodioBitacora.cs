using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 17.3 (D31, D33, D34, D37): avisos, objeciones y pendientes del episodio. Solo se agregan filas:
/// una correccion es una fila nueva con <see cref="CorrigeId"/>. Sin relato clinico, que va en la historia.
/// </summary>
public class EpisodioBitacora : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }
    public EpisodioBitacoraTipo Tipo { get; set; }
    /// <summary>Hora del hecho; CreatedAt es la del registro.</summary>
    public DateTimeOffset OcurridoEn { get; set; }
    public Guid RegistradoPorUsuarioId { get; set; }
    public string Detalle { get; set; } = null!;

    /// <summary>Quien recibio el aviso o quien objeto.</summary>
    public string? PersonaNombre { get; set; }
    public string? PersonaParentesco { get; set; }
    /// <summary>Presencial, telefono, correo...</summary>
    public string? Canal { get; set; }
    /// <summary>Numero del reporte de seguridad o radicado ante la autoridad.</summary>
    public string? Referencia { get; set; }
    /// <summary>Conteo, egreso o traslado que origino la fila.</summary>
    public Guid? ReferenciaId { get; set; }
    public Guid? AlertaId { get; set; }
    /// <summary>true = solo se muestra con hospitalizacion.ver_casos_sensibles.</summary>
    public bool Sensible { get; set; }

    // Pendiente obligatorio (D31): uno sin resolver de cada tipo por episodio.
    public bool EsPendiente { get; set; }
    public DateTimeOffset? ResueltoEn { get; set; }
    public Guid? ResueltoPorUsuarioId { get; set; }
    public string? ResolucionNota { get; set; }

    public Guid? CorrigeId { get; set; }
    public EpisodioBitacora? Corrige { get; set; }
}

public enum EpisodioBitacoraTipo
{
    AvisoFamilia = 0, ObjecionFamilia = 1, AvisoTrabajoSocial = 2, AvisoAutoridad = 3, PendienteSalida = 4,
    ReporteSeguridad = 5, ContactoExpuesto = 6, Otro = 99,
}
