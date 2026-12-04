using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 7: codigo tiempo-dependiente (evento con inicio y fin; nunca va en Episodio.Prioridad).
/// Tipo es string contra el catalogo por tenant <see cref="CodigoActivacionTipo"/> (FK compuesta (tenant_id, tipo)).
/// Un solo codigo activo del mismo tipo por episodio. Modulo: Urgencias o Hospitalizacion (Capa 9).
/// </summary>
public class CodigoActivacion : TenantEntity
{
    /// <summary>null para codigos de unidad (p. ej. desastre).</summary>
    public Guid? EpisodioId { get; set; }
    public Guid UnidadLocationId { get; set; }
    /// <summary>CodigoActivacionTipo.Codigo ("Azul", "Ictus", "Iam", "Sepsis", "Trauma", "Obstetrico", "Desastre", ...).</summary>
    public string Tipo { get; set; } = null!;
    /// <summary>Quien lo activo: Urgencias (esta capa) u Hospitalizacion (Capa 9, codigo azul en piso).</summary>
    public AlertaModulo Modulo { get; set; }
    public DateTimeOffset ActivadoEn { get; set; }
    public Guid ActivadoPorUsuarioId { get; set; }
    public string? MotivoActivacion { get; set; }
    public DateTimeOffset? CanceladoEn { get; set; }
    public Guid? CanceladoPorUsuarioId { get; set; }
    public string? MotivoCancelacion { get; set; }
    /// <summary>Fin del protocolo (p. ej. paciente a hemodinamia).</summary>
    public DateTimeOffset? CerradoEn { get; set; }
    public string? Resultado { get; set; }
    /// <summary>Hitos con hora: [{"hito":"primera_descarga","en":"...","por":"..."}]. Alimenta los KPIs 15.2.</summary>
    public string HitosJson { get; set; } = "[]";
    /// <summary>Bundle sepsis 1 h, etc., definido en UrgenciasPolicy.CodigosChecklistJson[Tipo].</summary>
    public string? ChecklistJson { get; set; }
}
