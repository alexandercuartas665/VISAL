using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Contador generico por tenant y clave libre (Fase 8.1, compartido con Capas 8, 9, 17, 20 y 27).
/// Entidad PLANA: no hereda BaseEntity (sin Id ni auditoria); implementa ITenantScoped, asi que el
/// query filter por tenant se aplica solo. PK compuesta (tenant_id, clave). La avanza
/// <c>IConsecutivoService</c> con un solo INSERT ... ON CONFLICT ... DO UPDATE ... RETURNING.
/// Ejemplos de clave: "episodio:URG:CALI:2026", "incidente:2026".
/// </summary>
public class Consecutivo : ITenantScoped
{
    public Guid TenantId { get; set; }
    public string Clave { get; set; } = null!;

    /// <summary>Ultimo valor entregado.</summary>
    public long Valor { get; set; }
}
