using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tenancy.WhatsApp;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

public sealed record HospitalizacionAltaNotificacion(Guid TenantId, Guid SucursalId, Guid EpisodioId, DateTimeOffset AltaMedicaEn);

/// <summary>Resultado de un aviso de alta (sin telefonos ni nombres).</summary>
public sealed record AltaNotificacionResultado(bool Enviado, bool Apagado, bool SinTelefono, bool SinLinea);

/// <summary>Aviso de alta al acompanante (Capa 9 doc 4 seccion 6, politica NotificarAltaWhatsApp). Best-effort: nunca detiene el alta.</summary>
public interface IHospitalizacionAltaNotifier
{
    /// <summary>Lanza el envio y vuelve enseguida.</summary>
    Task NotificarAltaAsync(HospitalizacionAltaNotificacion n, CancellationToken ct = default);
}

/// <summary>
/// Decision del usuario 2026-12-17 (ola 6): el aviso se construye ya. Mismo patron que el aviso del codigo azul de Urgencias
/// (CodigoActivacionNotifierWhatsApp): segundo plano con scope propio y tope de 15 s, primera linea WhatsApp conectada del
/// tenant, texto sin datos del paciente. Log y auditoria con ids y banderas: nunca el telefono, el nombre ni el texto.
/// </summary>
public sealed class HospitalizacionAltaNotifierWhatsApp(IServiceScopeFactory scopes, ILogger<HospitalizacionAltaNotifierWhatsApp> log)
    : IHospitalizacionAltaNotifier
{
    public static readonly TimeSpan Tope = TimeSpan.FromSeconds(15);

    /// <summary>Ultimo envio lanzado por esta instancia (para pruebas; el alta nunca lo espera).</summary>
    public Task? UltimoEnvio { get; private set; }

    public Task NotificarAltaAsync(HospitalizacionAltaNotificacion n, CancellationToken ct = default)
    {
        using (ExecutionContext.SuppressFlow())
        {
            UltimoEnvio = Task.Run(() => EnviarEnSegundoPlanoAsync(n));
        }
        return Task.CompletedTask;
    }

    private async Task EnviarEnSegundoPlanoAsync(HospitalizacionAltaNotificacion n)
    {
        using var cts = new CancellationTokenSource(Tope);
        try { await EnviarAsync(n, cts.Token); }
        catch (OperationCanceledException) { log.LogWarning("El aviso de alta del episodio {EpisodioId} supero el tope.", n.EpisodioId); }
        catch (Exception ex) { log.LogWarning("El aviso de alta del episodio {EpisodioId} fallo: {Error}", n.EpisodioId, ex.GetType().Name); }
    }

    /// <summary>Texto del aviso: sin nombre ni documento del paciente.</summary>
    public static string Texto(string sede, string unidad, DateTimeOffset altaEn) =>
        $"VISAL - {sede}: el paciente que usted acompana tiene orden de salida desde las {HospitalizacionHora.Local(altaEn):HH:mm}. "
        + $"Por favor acerquese a {unidad} para el egreso.";

    /// <summary>Solo digitos; un celular colombiano de 10 digitos recibe el 57. null si no parece un telefono.</summary>
    public static string? Telefono(string? texto)
    {
        var d = new string((texto ?? "").Where(char.IsDigit).ToArray());
        if (d.Length == 10 && d[0] == '3') d = "57" + d;
        return d.Length is >= 11 and <= 15 ? d : null;
    }

    public async Task<AltaNotificacionResultado> EnviarAsync(HospitalizacionAltaNotificacion n, CancellationToken ct)
    {
        using var ambiente = TenantAmbient.Scope(n.TenantId, null, n.SucursalId);
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        if (!(await sp.GetRequiredService<IHospitalizacionPolicyService>().GetAsync(n.SucursalId, ct)).NotificarAltaWhatsApp)
            return new AltaNotificacionResultado(false, true, false, false);
        using var db = sp.GetRequiredService<IApplicationDbContextFactory>().Create();
        var telefono = Telefono(await db.HospitalizacionIngresos.AsNoTracking().Where(i => i.EpisodioId == n.EpisodioId)
            .Select(i => i.AcompananteTelefono).FirstOrDefaultAsync(ct));
        var linea = telefono is null ? null
            : await db.WhatsAppLines.AsNoTracking().Where(l => l.Status == WhatsAppLineStatus.Connected).OrderBy(l => l.CreatedAt).FirstOrDefaultAsync(ct);
        var enviado = false;
        if (telefono is not null && linea is not null)
        {
            var e = await db.Episodios.AsNoTracking().Where(x => x.Id == n.EpisodioId).Select(x => new { x.UnidadActualId }).FirstAsync(ct);
            var unidad = await db.Locations.AsNoTracking().Where(l => l.Id == e.UnidadActualId).Select(l => l.Nombre).FirstOrDefaultAsync(ct) ?? "hospitalizacion";
            var sede = await db.Sucursales.AsNoTracking().Where(s => s.Id == n.SucursalId).Select(s => s.Nombre).FirstOrDefaultAsync(ct) ?? "";
            try
            {
                enviado = (await sp.GetRequiredService<IWhatsAppProviderResolver>().ForLine(linea).SendTextAsync(linea, telefono, Texto(sede, unidad, n.AltaMedicaEn), ct)).Ok;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { log.LogWarning("El aviso de alta del episodio {EpisodioId} no salio: {Error}", n.EpisodioId, ex.GetType().Name); }
        }
        var r = new AltaNotificacionResultado(enviado, false, telefono is null, telefono is not null && linea is null);
        log.LogInformation("Aviso de alta del episodio {EpisodioId}: enviado {Enviado}, sin telefono {SinTelefono}, sin linea {SinLinea}.",
            n.EpisodioId, r.Enviado, r.SinTelefono, r.SinLinea);
        try
        {
            sp.GetRequiredService<IAuditWriter>().Auditar(db, sp.GetRequiredService<ITenantContext>(), "hospitalizacion.alta_notificada", nameof(Episodio),
                n.EpisodioId, null, new { r.Enviado, r.SinTelefono, r.SinLinea, LineId = linea?.Id }, n.TenantId);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("La auditoria del aviso de alta del episodio {EpisodioId} fallo: {Error}", n.EpisodioId, ex.GetType().Name);
        }
        return r;
    }
}
