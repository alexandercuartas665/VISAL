using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Tenancy.Email;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Plataforma;

/// <summary>
/// Capa 20 Ola 2 recortada, hallazgo H2 (AE-8): el aviso al Owner no bloquea a quien solicita; corre en su propio scope
/// con el tenant pasado por TenantAmbient, conserva el rate limit y la fila de auditoria, y un fallo no propaga.
/// </summary>
public sealed class PlataformaAlertNotifierEnSegundoPlanoTests
{
    private static readonly PlataformaAlerta Alerta = new(PlataformaAlertTipos.BtgSolicitado, "Asunto", "Cuerpo", Guid.NewGuid());

    private static (PlataformaTestKit Kit, BloqueoSender Sender, PlataformaAlertNotifierEnSegundoPlano Notifier) Montar(bool lanza = false)
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var u = kit.PlatformUser(nombre: "Duena");
        u.Email = "duena@ips.test";
        kit.Db.SaveChanges();
        kit.Miembro(u.Id, TenantRole.Owner);

        var sender = new BloqueoSender { Lanza = lanza };
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        services.AddScoped<ITenantContext, AmbientTenant>();
        services.AddSingleton<IApplicationDbContextFactory>(kit.Factory);
        services.AddSingleton<INotificacionEmailSender>(sender);
        services.AddScoped<IAuditWriter>(_ => new AuditWriter(kit.Nuevo()));
        services.AddScoped<EmailPlataformaAlertNotifier>();
        var sp = services.BuildServiceProvider();
        return (kit, sender, new PlataformaAlertNotifierEnSegundoPlano(sp.GetRequiredService<IServiceScopeFactory>(), kit.Tenant,
            NullLogger<PlataformaAlertNotifierEnSegundoPlano>.Instance));
    }

    [Fact]
    public async Task Devuelve_sin_esperar_al_correo_y_envia_en_segundo_plano_con_el_tenant()
    {
        var (kit, sender, n) = Montar();

        var t = n.NotificarAsync(Alerta);
        Assert.True(t.IsCompletedSuccessfully);              // no espero al SMTP (el envio sigue bloqueado)

        Assert.Equal(PlataformaTestKit.TenantA, await sender.Llamado.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        sender.Liberar.SetResult();

        var log = await EsperarAuditoriaAsync(kit);
        Assert.Equal(EmailPlataformaAlertNotifier.AccionPrefijo + PlataformaAlertTipos.BtgSolicitado, log.ActionName);
        Assert.Equal(PlataformaTestKit.TenantA, log.TenantId);
        Assert.DoesNotContain("@", log.NewValue);
    }

    [Fact]
    public async Task Un_fallo_en_segundo_plano_no_propaga()
    {
        var (_, sender, n) = Montar(lanza: true);
        await n.NotificarAsync(Alerta);
        await sender.Llamado.Task.WaitAsync(TimeSpan.FromSeconds(10));   // se intento y fallo sin afectar a nadie
    }

    private static async Task<Domain.Entities.SuperAdminAuditLog> EsperarAuditoriaAsync(PlataformaTestKit kit)
    {
        // O-HA-1 (hotfix IMP-99): margen de 30 s en vez de 5 s; con la maquina cargada la escritura en segundo plano
        // tardaba mas de 5 s y el test fallaba sin defecto. Sale apenas aparece la fila, asi que no alarga la corrida normal.
        for (var i = 0; i < 600; i++)
        {
            using var c = kit.Nuevo();
            var fila = await c.SuperAdminAuditLogs.AsNoTracking().FirstOrDefaultAsync();
            if (fila is not null) { return fila; }
            await Task.Delay(50);
        }
        throw new TimeoutException("No se registro la auditoria del aviso.");
    }

    private sealed class AmbientTenant : ITenantContext
    {
        public Guid? TenantId => TenantAmbient.TenantId;
        public Guid? UserId => TenantAmbient.UserId;
        public Guid? SucursalId => TenantAmbient.SucursalId;
    }

    private sealed class BloqueoSender : INotificacionEmailSender
    {
        public bool Lanza { get; set; }
        public TaskCompletionSource<Guid> Llamado { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Liberar { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<bool> TieneCuentaAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(true);
        public async Task<EmailSendResult> SendAsync(Guid tenantId, string toEmail, string subject, string bodyText, CancellationToken ct = default)
        {
            Llamado.TrySetResult(tenantId);
            if (Lanza) { throw new InvalidOperationException("SMTP caido"); }
            await Liberar.Task;
            return new EmailSendResult(true, null);
        }
    }
}
