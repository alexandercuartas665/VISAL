using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Tenancy.Email;
using Visal.Domain.Enums;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20 Ola 2 recortada (doc 4 seccion 9): alerta de plataforma por correo a los Owner del tenant, desde la cuenta
/// de correo de la agencia (<see cref="INotificacionEmailSender"/>, el mismo canal de las alertas existentes; no se crea
/// otro). Rate limit por tenant y tipo con super_admin_audit_logs (patron TryDispatchQuotaAlertAsync): como maximo un
/// correo por <see cref="VentanaRateLimit"/>. Sin cuenta de correo no envia y no falla. Nunca lanza; los logs no llevan
/// direcciones de correo ni datos del paciente.
/// </summary>
public sealed class EmailPlataformaAlertNotifier(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    INotificacionEmailSender email,
    IAuditWriter audit,
    ILogger<EmailPlataformaAlertNotifier> logger) : IPlataformaAlertNotifier
{
    public static readonly TimeSpan VentanaRateLimit = TimeSpan.FromMinutes(15);
    public const string AccionPrefijo = "plataforma.alerta.";

    public async Task NotificarAsync(PlataformaAlerta alerta, CancellationToken ct = default)
    {
        try
        {
            if (tenant.TenantId is not Guid tid) { return; }
            if (!await email.TieneCuentaAsync(tid, ct))
            {
                logger.LogInformation("Alerta de plataforma {Tipo}: la entidad no tiene cuenta de correo configurada; no se envia.", alerta.Tipo);
                return;
            }

            using var db = dbFactory.Create();
            var accion = AccionPrefijo + alerta.Tipo;
            var desde = DateTimeOffset.UtcNow - VentanaRateLimit;
            if (await db.SuperAdminAuditLogs.AsNoTracking().AnyAsync(a => a.TenantId == tid && a.ActionName == accion && a.CreatedAt >= desde, ct))
            {
                return;
            }

            var destinos = await db.TenantUsers.AsNoTracking()
                .Where(t => t.TenantRole == TenantRole.Owner)
                .Join(db.PlatformUsers.AsNoTracking(), t => t.PlatformUserId, u => u.Id, (t, u) => u.Email)
                .Where(e => e != null && e != "")
                .Distinct()
                .ToListAsync(ct);
            if (destinos.Count == 0)
            {
                logger.LogInformation("Alerta de plataforma {Tipo}: sin Owner con correo; no se envia.", alerta.Tipo);
                return;
            }

            var enviados = 0;
            foreach (var d in destinos)
            {
                var r = await email.SendAsync(tid, d, alerta.Asunto, alerta.Cuerpo, ct);
                if (r.Ok) { enviados++; }
            }
            if (enviados < destinos.Count)
            {
                logger.LogWarning("Alerta de plataforma {Tipo}: {Fallidos} de {Total} correos no se enviaron.", alerta.Tipo, destinos.Count - enviados, destinos.Count);
            }

            audit.Write(db, Guid.Empty, accion, "PlataformaAlerta", alerta.EntidadId, null,
                new { tipo = alerta.Tipo, enviados, intentados = destinos.Count }, tid, actorType: AuditActorType.System);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Alerta de plataforma {Tipo}: fallo el envio (ignorado).", alerta.Tipo);
        }
    }
}
