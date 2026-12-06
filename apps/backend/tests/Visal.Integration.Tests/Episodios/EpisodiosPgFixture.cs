using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Infrastructure.Common;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// Postgres 16 real (Testcontainers) con todas las migraciones, compartido por los tests de una clase.
/// Cada test crea su propio tenant, asi no se pisan. La factory es espejo de ScopedApplicationDbContextFactory:
/// contexto nuevo por Create() con el tenant del scope y el interceptor de auditoria.
/// </summary>
public sealed class EpisodiosPgFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:16-alpine").Build();
    public static readonly Guid Actor = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaab");

    public async Task InitializeAsync()
    {
        await _pg.StartAsync();
        await using var ctx = NewContext(null);
        await ctx.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _pg.DisposeAsync();

    /// <param name="extra">Ola 8B-2: interceptor adicional (p. ej. una falla simulada para probar el rollback).</param>
    public VisalDbContext NewContext(Guid? tenantId, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? extra = null)
    {
        var tenant = new FixedTenant(tenantId);
        var builder = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(_pg.GetConnectionString())
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new AuditableTenantInterceptor(tenant, TimeProvider.System));
        if (extra is not null) builder.AddInterceptors(extra);
        var options = builder.Options;
        return new VisalDbContext(options, tenant);
    }

    public async Task<Guid> NuevoTenantAsync()
    {
        var id = Guid.CreateVersion7();
        await using var ctx = NewContext(null);
        ctx.Tenants.Add(new Tenant { Id = id, Name = "Tenant " + id.ToString("N")[..8] });
        await ctx.SaveChangesAsync();
        return id;
    }

    public Servicios Para(Guid tenantId, TimeProvider? clock = null)
    {
        var reloj = clock ?? TimeProvider.System;
        var tenant = new FixedTenant(tenantId);
        var factory = new Factory(this, tenantId);
        var audit = new AuditWriter(factory.Create());
        var consecutivos = new ConsecutivoService(factory, tenant);
        var numeros = new EpisodioNumeroService(factory, consecutivos);
        var locations = new LocationService(factory, tenant, audit, reloj);
        var ubicaciones = new EpisodioUbicacionService(factory, tenant, audit, reloj);
        var episodios = new EpisodioService(factory, tenant, audit, reloj, numeros, ubicaciones, Array.Empty<IReconciliacionNnListener>());
        var cierre = new EpisodiosDomiciliariosCierreService(factory, episodios, reloj);
        return new Servicios(tenantId, factory, consecutivos, locations, ubicaciones, episodios, cierre);
    }

    /// <summary>Sucursal + sede + unidad de urgencias con 3 boxes, y N pacientes.</summary>
    public async Task<(Guid SucursalId, Guid UnidadId, IReadOnlyList<Guid> Boxes, IReadOnlyList<Guid> Pacientes)> SembrarAsync(Servicios s, int pacientes)
    {
        Guid sucId;
        var ids = new List<Guid>();
        await using (var ctx = NewContext(s.TenantId))
        {
            var suc = new Sucursal { TenantId = s.TenantId, Codigo = "SCL", Nombre = "SANTIAGO DE CALI" };
            ctx.Sucursales.Add(suc);
            for (var i = 0; i < pacientes; i++)
            {
                var p = new Paciente { TenantId = s.TenantId, NumeroDocumento = "90" + i, TipoDocumento = "CC", NombreCompleto = "PACIENTE " + i };
                ctx.Pacientes.Add(p);
                ids.Add(p.Id);
            }
            await ctx.SaveChangesAsync();
            sucId = suc.Id;
        }
        var sede = await s.Locations.AsegurarSedeAsync(sucId);
        var unidad = await s.Locations.GuardarAsync(new GuardarLocationCmd(null, sede, LocationNivel.Unidad, "Urgencias", "URG",
            null, LocationServicio.Urgencias, null, null, null, false, 1));
        var boxes = await s.Locations.GuardarVariosAsync(new GuardarLocationCmd(null, unidad.Id, LocationNivel.Box, "Box", "BOX",
            null, null, null, null, null, false, 1, Cantidad: 3));
        return (sucId, unidad.Id, boxes.Select(b => b.Id).ToList(), ids);
    }

    public sealed record Servicios(Guid TenantId, IApplicationDbContextFactory Factory, ConsecutivoService Consecutivos,
        LocationService Locations, EpisodioUbicacionService Ubicaciones, EpisodioService Episodios,
        EpisodiosDomiciliariosCierreService Cierre)
    {
        public Task<EpisodioDto> AbrirAsync(Guid pacienteId, Guid sucursalId, EpisodioEstado inicial = EpisodioEstado.Arrived, Guid? location = null) =>
            Episodios.AbrirAsync(new AbrirEpisodioCmd(pacienteId, EpisodioTipo.Urgencias, sucursalId, inicial, EpisodioPrioridad.Urgente,
                null, EpisodioTipoIngreso.Urgencias, null, null, false, null, location, null));
    }

    private sealed class Factory(EpisodiosPgFixture owner, Guid tenantId) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.NewContext(tenantId);
    }

    private sealed class FixedTenant(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => Actor;
        public Guid? SucursalId => null;
    }
}
