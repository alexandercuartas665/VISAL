using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20 Ola 2 recortada, hallazgo H2 (AE-8 en doc 4): el aviso al Owner sale en segundo plano para que la solicitud
/// de acceso de emergencia no espere al SMTP. Se llama despues del commit; toma el tenant del contexto actual, abre su
/// propio scope (<see cref="IServiceScopeFactory"/>) con el tenant en <see cref="TenantAmbient"/> y delega en
/// <see cref="EmailPlataformaAlertNotifier"/>, que conserva el rate limit y escribe su fila de auditoria con su propio
/// DbContext. No hereda el contexto de ejecucion del circuito (sin HttpContext ajeno). Nunca lanza; los logs no llevan
/// direcciones ni datos del paciente. Cuando exista el worker de mantenimiento puede pasar a una cola.
/// </summary>
public sealed class PlataformaAlertNotifierEnSegundoPlano(
    IServiceScopeFactory scopes,
    ITenantContext tenant,
    ILogger<PlataformaAlertNotifierEnSegundoPlano> logger) : IPlataformaAlertNotifier
{
    public Task NotificarAsync(PlataformaAlerta alerta, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { return Task.CompletedTask; }
        var uid = tenant.UserId;
        try
        {
            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(() => DespacharAsync(tid, uid, alerta), CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Alerta de plataforma {Tipo}: no se pudo programar el envio (ignorado).", alerta.Tipo);
        }
        return Task.CompletedTask;
    }

    private async Task DespacharAsync(Guid tenantId, Guid? userId, PlataformaAlerta alerta)
    {
        try
        {
            using var _ = TenantAmbient.Scope(tenantId, userId);
            await using var scope = scopes.CreateAsyncScope();
            var directo = scope.ServiceProvider.GetRequiredService<EmailPlataformaAlertNotifier>();
            await directo.NotificarAsync(alerta, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Alerta de plataforma {Tipo}: fallo el envio en segundo plano (ignorado).", alerta.Tipo);
        }
    }
}
