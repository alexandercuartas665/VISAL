using Visal.Application.Common;
using Visal.Application.Common.Auth;
using Visal.Infrastructure.Auth;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;
using Visal.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Visal.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = Environment.GetEnvironmentVariable("VISAL_DB_CONNECTION");
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "Cadena de conexion 'Default' no configurada (usa ConnectionStrings:Default o VISAL_DB_CONNECTION).");
        }

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<AuditableTenantInterceptor>();

        services.AddDbContext<VisalDbContext>((sp, options) =>
            Persistence.VisalDbContextOptionsSetup.Configure(
                options, connectionString, sp.GetRequiredService<AuditableTenantInterceptor>()));

        services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<VisalDbContext>());

        // Ola 2 estabilizacion (P0): factory por-operacion. Los servicios que se migren dejan de
        // compartir el DbContext scoped del circuito y crean uno corto por metodo
        // (using var db = _factory.Create()), eliminando el choque "second operation".
        services.AddScoped<IApplicationDbContextFactory>(sp => new Persistence.ScopedApplicationDbContextFactory(
            connectionString,
            sp.GetRequiredService<AuditableTenantInterceptor>(),
            sp.GetRequiredService<Application.Common.ITenantContext>()));

        // Fase 8.1: contador generico por tenant y clave (episodios, incidentes, Capas 8/9/17/20/27).
        services.AddScoped<Visal.Application.Common.IConsecutivoService, Visal.Infrastructure.Common.ConsecutivoService>();
        // Capa 8 IMP-90: siembra de urgencias del tenant nuevo (mismos scripts de las migraciones).
        services.AddScoped<Visal.Application.Urgencias.IUrgenciasTenantSeeder, Persistence.Etl.UrgenciasTenantSeeder>();
        services.AddScoped<Visal.Application.Hospitalizacion.IHospitalizacionTenantSeeder, Persistence.Etl.HospitalizacionTenantSeeder>();

        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        // Llaves de Data Protection compartidas en la base de datos + nombre de aplicacion comun,
        // para que cualquier app (Api, SuperAdmin, Workers) descifre los secretos cifrados por otra.
        services.AddDataProtection()
            .SetApplicationName("Visal")
            .PersistKeysToDbContext<VisalDbContext>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        // Correo saliente via SMTP configurable por el Super Admin (clave cifrada).
        services.AddScoped<Application.Common.IEmailSender, Email.SmtpEmailSender>();
        services.AddHttpClient<Visal.Application.Admin.IWompiApiClient, Wompi.WompiApiClient>();
        services.AddHttpClient<Visal.Application.Admin.IEvolutionApiClient, Evolution.EvolutionApiClient>();
        services.AddHttpClient<Visal.Application.Admin.IGupshupApiClient, Gupshup.GupshupApiClient>();
        // Voz IA (Retell/Telnyx): cliente HTTP tipado. La config (IRetellConfig) +
        // el servicio de configuracion por tenant se registran en Application.
        services.AddHttpClient<Visal.Application.Voz.IRetellClient, Voz.RetellHttpClient>();
        // Providers WhatsApp: resolver + implementaciones concretas (Evolution y
        // Gupshup). Scoped porque comparten DbContext scoped.
        services.AddScoped<WhatsApp.EvolutionWhatsAppProvider>();
        services.AddScoped<WhatsApp.GupshupWhatsAppProvider>();
        services.AddScoped<Application.Tenancy.WhatsApp.IWhatsAppProviderResolver, WhatsApp.WhatsAppProviderResolver>();
        // Timeout HTTP del proveedor IA: el default de HttpClient (100 s) cortaba auditorias clinicas
        // grandes (~90K tokens de entrada). Cada llamador acota con su propio CancellationToken.
        services.AddHttpClient<Visal.Application.Tenancy.IAiProviderClient, Ai.AiProviderClient>(
            c => c.Timeout = TimeSpan.FromMinutes(5));
        services.AddHttpClient<Visal.Application.Auth.IGoogleOAuthClient, Auth.GoogleOAuthClient>();
        services.AddScoped<DatabaseSeeder>();
        services.AddScoped<Visal.Application.Tenancy.ISqlConsoleService, Sql.SqlConsoleService>();
        services.AddHttpClient("api-colombia");
        services.AddScoped<Geo.ApiColombiaSeeder>();

        // Comprobantes PDF (QuestPDF). Licencia Community: gratis para empresas con ingresos < USD 1M/ano.
        QuestPDF.Settings.License = QuestPDF.Infrastructure.LicenseType.Community;
        services.AddScoped<Application.Common.IReceiptPdfRenderer, Pdf.QuestPdfReceiptRenderer>();
        // PDF de cotizaciones desde HTML libre (Chromium headless via PuppeteerSharp).
        services.AddScoped<Application.Common.IQuotePdfRenderer, Rendering.PuppeteerQuotePdfRenderer>();
        // QR de verificacion de ordenes de medicamentos (QRCoder, PNG managed).
        services.AddSingleton<Application.Common.IQrCodeGenerator, Rendering.QRCoderQrCodeGenerator>();
        services.AddSingleton<Application.Common.IPdfTextExtractor, Rendering.PdfPigTextExtractor>();

        // IMP-123: los workers con efectos reales fuera de VISAL (EmailIngestWorker, AlertasWorker y RdaReintentoWorker)
        // no corren en Development; VISAL_WORKERS_EXTERNOS_HABILITADOS=true|false manda sobre el entorno.
        services.TryAddSingleton<IWorkersExternosFeature>(sp =>
            WorkersExternosFeature.DesdeEntorno(sp.GetRequiredService<IHostEnvironment>().IsDevelopment()));

        // Ingesta de correos -> PQR: lector IMAP (MailKit) + poller en background (patron PreRevisionIaWorker).
        services.AddSingleton<Visal.Application.Tenancy.Email.IImapEmailReader, Email.MailKitImapReader>();
        services.AddSingleton<Visal.Application.Tenancy.Email.IPqrEmailReplySender, Email.MailKitPqrReplySender>();
        services.AddHostedService<Email.EmailIngestWorker>();

        // Ola 8 RC8e — cola in-process del orquestador REVISOR CLINICO IA. La cola
        // como singleton porque el Channel<T> sobrevive al request HTTP que encola
        // y al worker que consume. El BackgroundService se registra aparte para
        // que el host lo arranque durante Startup.
        services.AddSingleton<Revision.PreRevisionIaQueue>();
        services.AddSingleton<Application.Revision.Ia.IPreRevisionIaQueue>(sp =>
            sp.GetRequiredService<Revision.PreRevisionIaQueue>());
        // Ola 9 RC9c — staging table para no perder jobs si el proceso muere.
        // Scoped porque usa IApplicationDbContext scoped.
        services.AddScoped<Application.Revision.Ia.IPreRevisionIaPendingStore, Revision.PreRevisionIaPendingStore>();
        services.AddHostedService<Revision.PreRevisionIaWorker>();

        // Encuesta SIAU resuelta por IA sin-manos: cola in-process + worker que corre
        // la inferencia (tenant-scoped) fuera del webhook anonimo de Retell.
        services.AddSingleton<Voz.SeguimientoIaQueue>();
        services.AddSingleton<Application.Voz.ISeguimientoIaQueue>(sp =>
            sp.GetRequiredService<Voz.SeguimientoIaQueue>());
        services.AddHostedService<Voz.SeguimientoIaWorker>();

        // Motor de alertas: worker diario que evalua reglas y dispara envios.
        services.AddHostedService<Alertas.AlertasWorker>();
        // Reintento automatico de envios RDA fallidos por causa transitoria (EVOL/timeout).
        services.AddHostedService<Interoperabilidad.RdaReintentoWorker>();
        // Fase 8.1 Ola 3 (D15, IMP-17): cierre diario de episodios domiciliarios vencidos; se apaga con
        // Episodios:CierreDomiciliario:Enabled = false.
        services.AddHostedService<Episodios.EpisodiosDomiciliariosCierreWorker>();
        // Capa 8 Ola 4A (doc 4 seccion 4, C2): vencimientos de urgencias. Apagado por defecto (opt-in) porque
        // AddInfrastructure corre en Api, SuperAdmin y Workers: se enciende con Urgencias:Worker:Habilitado = true en UN host.
        services.AddHostedService<Urgencias.UrgenciasVencimientosWorker>();
        // Capa 9: plazos de hospitalizacion, igual que el anterior (Hospitalizacion:Worker:Habilitado = true en UN host).
        services.AddHostedService<Hospitalizacion.HospitalizacionVencimientosWorker>();
        // IMP-106: interruptor de Urgencias por entorno (VISAL_URGENCIAS_HABILITADO o Development). El host SuperAdmin lo
        // registra en Program.cs; TryAdd cubre a Api y Workers, que tambien corren AddInfrastructure.
        services.TryAddSingleton<Visal.Application.Urgencias.IUrgenciasFeature>(sp =>
            Visal.Application.Urgencias.UrgenciasFeature.DesdeEntorno(sp.GetRequiredService<IHostEnvironment>().IsDevelopment()));
        // Capa 9: interruptor propio de Hospitalizacion (VISAL_HOSPITALIZACION_HABILITADO o Development).
        services.TryAddSingleton<Visal.Application.Hospitalizacion.IHospitalizacionFeature>(sp =>
            Visal.Application.Hospitalizacion.HospitalizacionFeature.DesdeEntorno(sp.GetRequiredService<IHostEnvironment>().IsDevelopment()));

        return services;
    }
}
