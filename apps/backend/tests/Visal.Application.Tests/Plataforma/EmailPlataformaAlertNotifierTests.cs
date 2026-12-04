using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Tenancy.Email;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Plataforma;

/// <summary>
/// Capa 20 Ola 2 recortada (doc 4 seccion 9): aviso al Owner por la cuenta de correo de la agencia, con rate limit
/// via super_admin_audit_logs; sin cuenta no envia; un fallo nunca propaga.
/// </summary>
public sealed class EmailPlataformaAlertNotifierTests
{
    private static readonly PlataformaAlerta Alerta = new(PlataformaAlertTipos.BtgSolicitado, "Asunto", "Cuerpo sin datos del paciente", Guid.NewGuid());

    private static (PlataformaTestKit Kit, FakeSender Sender, EmailPlataformaAlertNotifier Notifier) Montar(bool cuenta = true, bool lanza = false)
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        foreach (var (mail, rol) in new[] { ("duena@ips.test", TenantRole.Owner), ("socio@ips.test", TenantRole.Owner), ("asesor@ips.test", TenantRole.Advisor) })
        {
            var u = kit.PlatformUser(nombre: mail);
            u.Email = mail;
            kit.Db.SaveChanges();
            kit.Miembro(u.Id, rol);
        }
        var sender = new FakeSender { TieneCuenta = cuenta, Lanza = lanza };
        return (kit, sender, new EmailPlataformaAlertNotifier(kit.Factory, kit.Tenant, sender, new AuditWriter(kit.Db), NullLogger<EmailPlataformaAlertNotifier>.Instance));
    }

    [Fact]
    public async Task Envia_a_los_owner_y_registra_para_el_rate_limit()
    {
        var (kit, sender, n) = Montar();
        await n.NotificarAsync(Alerta);
        Assert.Equal(new[] { "duena@ips.test", "socio@ips.test" }, sender.Enviados.OrderBy(x => x));
        using var c = kit.Nuevo();
        var log = Assert.Single(await c.SuperAdminAuditLogs.AsNoTracking().ToListAsync());
        Assert.Equal(EmailPlataformaAlertNotifier.AccionPrefijo + PlataformaAlertTipos.BtgSolicitado, log.ActionName);
        Assert.Equal(PlataformaTestKit.TenantA, log.TenantId);
        Assert.DoesNotContain("@", log.NewValue);
    }

    [Fact]
    public async Task Rafaga_dentro_de_la_ventana_envia_un_solo_correo()
    {
        var (_, sender, n) = Montar();
        await n.NotificarAsync(Alerta);
        await n.NotificarAsync(Alerta);
        await n.NotificarAsync(Alerta);
        Assert.Equal(2, sender.Enviados.Count);   // una vez a cada Owner
    }

    [Fact]
    public async Task Sin_cuenta_de_correo_no_envia_ni_registra()
    {
        var (kit, sender, n) = Montar(cuenta: false);
        await n.NotificarAsync(Alerta);
        Assert.Empty(sender.Enviados);
        Assert.Empty(kit.Db.SuperAdminAuditLogs);
    }

    [Fact]
    public async Task Un_fallo_del_correo_no_propaga()
    {
        var (_, _, n) = Montar(lanza: true);
        await n.NotificarAsync(Alerta);   // no lanza
    }

    private sealed class FakeSender : INotificacionEmailSender
    {
        public bool TieneCuenta { get; set; }
        public bool Lanza { get; set; }
        public List<string> Enviados { get; } = new();
        public Task<bool> TieneCuentaAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(TieneCuenta);
        public Task<EmailSendResult> SendAsync(Guid tenantId, string toEmail, string subject, string bodyText, CancellationToken ct = default)
        {
            if (Lanza) { throw new InvalidOperationException("SMTP caido"); }
            Enviados.Add(toEmail);
            return Task.FromResult(new EmailSendResult(true, null));
        }
    }
}
