namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 (IMP-90, ajuste A3 de nivel4): siembra de urgencias de UN tenant nuevo con los MISMOS scripts idempotentes de
/// las migraciones (7 tipos de codigo, 2 formatos TRIAJE, SET v1 y ESI v1 en Borrador, policy del tenant). La llama el
/// onboarding despues de su SaveChanges, fuera de su transaccion.
/// </summary>
public interface IUrgenciasTenantSeeder
{
    /// <summary>
    /// Nunca lanza: si falla deja log con tenantId y correlation id (sin datos del tenant) y devuelve false; se puede
    /// volver a correr sin duplicar.
    /// </summary>
    Task<bool> SembrarAsync(Guid tenantId, CancellationToken ct = default);
}
