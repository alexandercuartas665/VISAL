namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Siembra de Hospitalizacion de un tenant nuevo con el mismo script idempotente de la migracion. La llama el onboarding
/// despues de su SaveChanges. Nunca lanza: si falla deja log y devuelve false; se puede volver a correr sin duplicar.
/// </summary>
public interface IHospitalizacionTenantSeeder
{
    Task<bool> SembrarAsync(Guid tenantId, CancellationToken ct = default);
}
