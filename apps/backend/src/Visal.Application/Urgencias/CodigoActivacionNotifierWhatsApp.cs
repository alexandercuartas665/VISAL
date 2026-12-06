using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tenancy.WhatsApp;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>Resultado de un envio de la notificacion de un codigo (solo conteos; nunca telefonos).</summary>
public sealed record CodigoNotificacionResultado(int Destinatarios, int Enviados, int Fallidos, bool SinLinea);

/// <summary>
/// Capa 8 Ola 8D (U14, P5, Q-8D-4): notificacion WhatsApp real de un codigo activado. Reemplaza al notificador pendiente
/// de la Ola 5A. La activacion NO espera: <see cref="NotificarActivacionAsync"/> lanza el envio en segundo plano (scope
/// propio con <see cref="IServiceScopeFactory"/>, sin el contexto de la peticion, tenant ambiente) con tope de 15 s y
/// devuelve enseguida. Destinatarios de la politica de la sede (filtrados por tipo de codigo), primera linea WhatsApp
/// Connected del tenant (patron RC8c de Revision; la linea no tiene sede). Texto sin datos del paciente. El log y la
/// auditoria urgencias.codigo_notificado llevan solo ids y conteos: nunca telefonos, nombres ni el texto.
/// </summary>
public sealed class CodigoActivacionNotifierWhatsApp(IServiceScopeFactory scopes, ILogger<CodigoActivacionNotifierWhatsApp> log)
    : ICodigoActivacionNotifier
{
    /// <summary>Tope total del envio en segundo plano.</summary>
    public static readonly TimeSpan Tope = TimeSpan.FromSeconds(15);

    private static readonly TimeZoneInfo Bogota = ResolverBogota();

    private static TimeZoneInfo ResolverBogota()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Bogota"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time"); }
    }

    /// <summary>Ultimo envio lanzado por esta instancia (para pruebas; la activacion nunca lo espera).</summary>
    public Task? UltimoEnvio { get; private set; }

    /// <summary>Tope del envio en segundo plano; configurable solo para pruebas.</summary>
    public TimeSpan TopeEnvio { get; init; } = Tope;

    public Task NotificarActivacionAsync(CodigoActivacionNotificacion n, CancellationToken ct = default)
    {
        // Sin el ExecutionContext de la peticion: el HttpContext no viaja y el tenant sale del ambiente (TenantAmbient).
        using (ExecutionContext.SuppressFlow())
        {
            UltimoEnvio = Task.Run(() => EnviarEnSegundoPlanoAsync(n));
        }
        return Task.CompletedTask;
    }

    private async Task EnviarEnSegundoPlanoAsync(CodigoActivacionNotificacion n)
    {
        using var cts = new CancellationTokenSource(TopeEnvio);
        try
        {
            await EnviarAsync(n, cts.Token);
        }
        catch (OperationCanceledException)
        {
            log.LogWarning("La notificacion del codigo {CodigoId} ({Tipo}) supero el tope de {Segundos} s.", n.CodigoId, n.Tipo, TopeEnvio.TotalSeconds);
        }
        catch (Exception ex)
        {
            log.LogWarning("La notificacion del codigo {CodigoId} ({Tipo}) fallo: {Error}", n.CodigoId, n.Tipo, ex.GetType().Name);
        }
    }

    /// <summary>Texto del aviso (P5): sin numero de episodio, paciente ni motivo.</summary>
    public static string Texto(string tipo, string unidad, string sede, DateTimeOffset activadoEn) =>
        $"VISAL - Codigo {tipo} activado en {unidad} ({sede}) a las {TimeZoneInfo.ConvertTime(activadoEn, Bogota):HH:mm}.";

    /// <summary>El envio en si (lo usa el segundo plano y las pruebas). Best-effort: un destinatario que falla no detiene a los demas.</summary>
    public async Task<CodigoNotificacionResultado> EnviarAsync(CodigoActivacionNotificacion n, CancellationToken ct)
    {
        using var ambiente = TenantAmbient.Scope(n.TenantId, null, n.SucursalId);
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        var politica = await sp.GetRequiredService<IUrgenciasPolicyService>().GetAsync(n.SucursalId, ct);
        if (!politica.NotificarCodigosWhatsApp) return new CodigoNotificacionResultado(0, 0, 0, false);
        var destinatarios = (UrgenciasPolicyValidator.LeerDestinatariosWhatsApp(politica.CodigosWhatsAppDestinatariosJson) ?? [])
            .Where(d => d.Tipos.Count == 0 || d.Tipos.Contains(n.Tipo, StringComparer.OrdinalIgnoreCase)).ToList();
        if (destinatarios.Count == 0)
        {
            log.LogInformation("Notificacion del codigo {CodigoId} ({Tipo}): la sede {SucursalId} no tiene destinatarios para este codigo.",
                n.CodigoId, n.Tipo, n.SucursalId);
            return new CodigoNotificacionResultado(0, 0, 0, false);
        }

        using var db = sp.GetRequiredService<IApplicationDbContextFactory>().Create();
        var linea = await db.WhatsAppLines.AsNoTracking().Where(l => l.Status == WhatsAppLineStatus.Connected)
            .OrderBy(l => l.CreatedAt).FirstOrDefaultAsync(ct);
        int enviados = 0, fallidos = 0;
        if (linea is null)
        {
            log.LogInformation("Notificacion del codigo {CodigoId} ({Tipo}): sin linea WA conectada, omitida.", n.CodigoId, n.Tipo);
        }
        else
        {
            var unidad = await db.Locations.AsNoTracking().Where(l => l.Id == n.UnidadLocationId).Select(l => l.Nombre).FirstOrDefaultAsync(ct) ?? "urgencias";
            var sede = await db.Sucursales.AsNoTracking().Where(s => s.Id == n.SucursalId).Select(s => s.Nombre).FirstOrDefaultAsync(ct) ?? "";
            var texto = Texto(n.Tipo, unidad, sede, n.ActivadoEn);
            var proveedor = sp.GetRequiredService<IWhatsAppProviderResolver>().ForLine(linea);
            foreach (var d in destinatarios)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var r = await proveedor.SendTextAsync(linea, d.Telefono.Trim(), texto, ct);
                    if (r.Ok) enviados++; else fallidos++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception) { fallidos++; }
            }
            log.LogInformation("Notificacion del codigo {CodigoId} ({Tipo}) sede {SucursalId} linea {LineId}: {Enviados} enviados, {Fallidos} fallidos.",
                n.CodigoId, n.Tipo, n.SucursalId, linea.Id, enviados, fallidos);
        }

        // Q-8D-5: auditoria con conteos en el mismo scope, SaveChanges propio, best-effort.
        try
        {
            sp.GetRequiredService<IAuditWriter>().Auditar(db, sp.GetRequiredService<ITenantContext>(), "urgencias.codigo_notificado",
                nameof(CodigoActivacion), n.CodigoId, null,
                new { Destinatarios = destinatarios.Count, Enviados = enviados, Fallidos = fallidos, SinLinea = linea is null }, n.TenantId);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("La auditoria de la notificacion del codigo {CodigoId} fallo: {Error}", n.CodigoId, ex.GetType().Name);
        }
        return new CodigoNotificacionResultado(destinatarios.Count, enviados, fallidos, linea is null);
    }
}
