using Visal.Application.Urgencias;

namespace Visal.Application.Tests.Urgencias;

/// <summary>Ola 8D: notificador de codigos que no hace nada (reemplaza en los tests al pendiente borrado de la Ola 5A).</summary>
internal sealed class NotificadorCodigoNulo : ICodigoActivacionNotifier
{
    public static readonly NotificadorCodigoNulo Instancia = new();
    public Task NotificarActivacionAsync(CodigoActivacionNotificacion n, CancellationToken ct = default) => Task.CompletedTask;
}
