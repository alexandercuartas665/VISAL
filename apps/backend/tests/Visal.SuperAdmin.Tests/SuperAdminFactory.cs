using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Testcontainers.PostgreSql;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// Capa 8 Ola 8A (U16, Q9 de nivel4): host real de Visal.SuperAdmin (entorno Testing) contra Postgres 16 efimero
/// (Testcontainers); la fabrica aplica las migraciones. Autenticacion: esquema de prueba que arma el usuario con los
/// mismos claims del login real (NameIdentifier, tenant_id, tenant_role, sucursal_id, perms) desde una cabecera; sin
/// cabecera no autentica y el desafio sigue siendo el de la cookie (redirige a /login). Los workers de Visal no corren.
/// </summary>
public sealed class SuperAdminFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string Esquema = "Test";
    public const string Cabecera = "X-Test-Claims";

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16-alpine").Build();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // O3 8A: en Testing el host toma la rama !IsDevelopment de Program (manejador de errores, HSTS) y el seeder de dev
        // no corre: la cuenta e2e no existe en este host; los usuarios de prueba salen de la cabecera X-Test-Claims.
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Default", _db.GetConnectionString());
        builder.ConfigureTestServices(services =>
        {
            foreach (var d in services.Where(d => d.ServiceType == typeof(IHostedService)
                         && (d.ImplementationType?.Namespace?.StartsWith("Visal", StringComparison.Ordinal) ?? false)).ToList())
                services.Remove(d);
            // IMP-106: en Testing el interruptor de Urgencias quedaria apagado (fail-closed); este host prueba el modulo
            // encendido. El apagado se prueba con ConUrgenciasApagado().
            services.RemoveAll<Visal.Application.Urgencias.IUrgenciasFeature>();
            services.AddSingleton<Visal.Application.Urgencias.IUrgenciasFeature>(new Visal.Application.Urgencias.UrgenciasFeature(true));
            // Capa 9: Hospitalizacion queda con su valor real en Testing (apagada: sin variable y fuera de Development).
            services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, CabeceraAuthHandler>(Esquema, null);
            services.PostConfigure<AuthenticationOptions>(o => o.DefaultAuthenticateScheme = Esquema);
        });
    }

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        await using var ctx = NewContext();
        await ctx.Database.MigrateAsync();
        _ = Services;   // arranca el host con la base ya migrada
    }

    public new async Task DisposeAsync()
    {
        if (_apagado is not null) await _apagado.DisposeAsync();
        if (_soloHospitalizacion is not null) await _soloHospitalizacion.DisposeAsync();
        await base.DisposeAsync();
        await _db.DisposeAsync();
    }

    /// <summary>Contexto sin tenant para sembrar y verificar (las consultas usan IgnoreQueryFilters y filtran el tenant a mano).</summary>
    public VisalDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(_db.GetConnectionString())
            .UseSnakeCaseNamingConvention()
            .Options;
        return new VisalDbContext(options, new SinTenant());
    }

    /// <summary>Tenant + sede SCL; devuelve sus ids.</summary>
    public async Task<(Guid TenantId, Guid SucursalId)> NuevoTenantAsync()
    {
        var tenantId = Guid.CreateVersion7();
        await using var ctx = NewContext();
        ctx.Tenants.Add(new Tenant { Id = tenantId, Name = "Tenant " + tenantId.ToString("N")[..8] });
        var suc = new Sucursal { TenantId = tenantId, Codigo = "SCL", Nombre = "SANTIAGO DE CALI", Ciudad = "CALI", Activo = true };
        ctx.Sucursales.Add(suc);
        await ctx.SaveChangesAsync();
        return (tenantId, suc.Id);
    }

    /// <summary>Cliente autenticado con los claims del login real; perms separados por coma como en la cookie.
    /// perms null = cookie sin el claim (sesion anterior a IMP-99 H-HB-1).</summary>
    public HttpClient Cliente(Guid tenantId, Guid sucursalId, string? perms, Guid? usuarioId = null, string tenantRole = "Advisor",
        Guid? profesionalId = null) =>
        ConClaims(SinSesion(), tenantId, sucursalId, perms, usuarioId, tenantRole, profesionalId);

    /// <summary>IMP-106: mismo host (misma base) con el interruptor de Urgencias apagado, como en PROD.</summary>
    public HttpClient ClienteUrgenciasApagado(Guid tenantId, Guid sucursalId, string perms, Guid? profesionalId = null)
    {
        _apagado ??= WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<Visal.Application.Urgencias.IUrgenciasFeature>();
            s.AddSingleton<Visal.Application.Urgencias.IUrgenciasFeature>(new Visal.Application.Urgencias.UrgenciasFeature(false));
        }));
        return ConClaims(_apagado.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }),
            tenantId, sucursalId, perms, null, "Advisor", profesionalId);
    }

    /// <summary>Capa 9: solo Hospitalizacion encendida (Urgencias apagada), para las paginas compartidas.</summary>
    public HttpClient ClienteSoloHospitalizacion(Guid tenantId, Guid sucursalId, string perms, Guid? profesionalId = null)
    {
        _soloHospitalizacion ??= WithWebHostBuilder(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<Visal.Application.Urgencias.IUrgenciasFeature>();
            s.AddSingleton<Visal.Application.Urgencias.IUrgenciasFeature>(new Visal.Application.Urgencias.UrgenciasFeature(false));
            s.RemoveAll<Visal.Application.Hospitalizacion.IHospitalizacionFeature>();
            s.AddSingleton<Visal.Application.Hospitalizacion.IHospitalizacionFeature>(new Visal.Application.Hospitalizacion.HospitalizacionFeature(true));
        }));
        return ConClaims(_soloHospitalizacion.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false }),
            tenantId, sucursalId, perms, null, "Advisor", profesionalId);
    }

    private WebApplicationFactory<Program>? _soloHospitalizacion;
    private WebApplicationFactory<Program>? _apagado;

    private static HttpClient ConClaims(HttpClient c, Guid tenantId, Guid sucursalId, string? perms, Guid? usuarioId, string tenantRole,
        Guid? profesionalId = null)
    {
        var claims = new Dictionary<string, string>
        {
            [ClaimTypes.NameIdentifier] = (usuarioId ?? Guid.CreateVersion7()).ToString(),
            ["tenant_id"] = tenantId.ToString(),
            ["tenant_role"] = tenantRole,
            ["sucursal_id"] = sucursalId.ToString(),
        };
        if (perms is not null) { claims["perms"] = perms; }
        if (profesionalId is { } pid) { claims["profesional_id"] = pid.ToString(); }
        c.DefaultRequestHeaders.Add(Cabecera, Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(claims)));
        return c;
    }

    public HttpClient SinSesion() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private sealed class SinTenant : ITenantContext
    {
        public Guid? TenantId => null;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }

    private sealed class CabeceraAuthHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(Cabecera, out var valor) || string.IsNullOrEmpty(valor)) return Task.FromResult(AuthenticateResult.NoResult());
            var datos = JsonSerializer.Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(Convert.FromBase64String(valor!)))!;
            var identidad = new ClaimsIdentity(datos.Select(kv => new Claim(kv.Key, kv.Value)), Esquema);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identidad), Esquema)));
        }
    }
}
