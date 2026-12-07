using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Visal.Application.Common;
using Visal.Application.Tenancy.Reportes;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Reportes;

/// <summary>IMP-103: el Super Admin planta las plantillas de plataforma en las agencias elegidas.</summary>
public sealed class ReportePlantillaPlataformaTests
{
    private static readonly Guid TenantA = Guid.Parse("a1a1a1a1-1111-2222-3333-444444444444");
    private static readonly Guid TenantB = Guid.Parse("b2b2b2b2-1111-2222-3333-444444444444");
    private static readonly Guid Actor = Guid.Parse("c3c3c3c3-1111-2222-3333-444444444444");

    private sealed class Tc : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private static (VisalDbContext Ctx, ReportePlantillaPlataformaService Svc) Crear()
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        // El Super Admin opera SIN tenant en su contexto.
        var tc = new Tc { UserId = Actor };
        var ctx = new VisalDbContext(opts, tc);
        ctx.Tenants.Add(new Tenant { Id = TenantA, Name = "Agencia A" });
        ctx.Tenants.Add(new Tenant { Id = TenantB, Name = "Agencia B" });
        ctx.SaveChanges();
        var factory = new TestDbContextFactory(ctx, tc);
        return (ctx, new ReportePlantillaPlataformaService(factory, new AuditWriter(ctx)));
    }

    [Fact]
    public async Task Plantar_crea_solo_en_las_agencias_elegidas_y_audita()
    {
        var (ctx, svc) = Crear();

        var r = await svc.PlantarAsync("atenciones-hc-cerradas", [TenantA], Actor);

        Assert.Equal(1, r.Creadas);
        var plantillas = await ctx.ReportePlantillas.IgnoreQueryFilters().ToListAsync();
        var p = Assert.Single(plantillas);
        Assert.Equal(TenantA, p.TenantId);
        Assert.Equal(AtencionesBlueprint.Nombre, p.Nombre);
        var hoja = Assert.Single(await ctx.ReporteHojas.IgnoreQueryFilters().ToListAsync());
        Assert.Equal(TenantA, hoja.TenantId);
        Assert.Equal(ReporteAtenciones.EntidadKey, hoja.EntidadKey);

        var log = Assert.Single(await ctx.SuperAdminAuditLogs.ToListAsync());
        Assert.Equal("reporte-plantilla.plantar", log.ActionName);
        Assert.Equal(TenantA, log.TenantId);
        Assert.Equal(Actor, log.ActorUserId);

        var agencias = await svc.AgenciasAsync();
        Assert.NotNull(agencias.Single(a => a.TenantId == TenantA).Plantillas.Single(x => x.Clave == "atenciones-hc-cerradas").PlantadaEn);
        Assert.Null(agencias.Single(a => a.TenantId == TenantB).Plantillas.Single(x => x.Clave == "atenciones-hc-cerradas").PlantadaEn);
    }

    [Fact]
    public async Task Volver_a_plantar_actualiza_sin_duplicar()
    {
        var (ctx, svc) = Crear();
        await svc.PlantarAsync("censo-2026", [TenantA], Actor);

        var r = await svc.PlantarAsync("censo-2026", [TenantA, TenantB], Actor);

        Assert.Equal(1, r.Creadas);
        Assert.Equal(1, r.Reemplazadas);
        Assert.Equal(1, await ctx.ReportePlantillas.IgnoreQueryFilters().CountAsync(p => p.TenantId == TenantA));
        var hojasCenso = CensoBlueprint.Crear().Hojas.Count;
        Assert.Equal(hojasCenso, await ctx.ReporteHojas.IgnoreQueryFilters().CountAsync(h => h.TenantId == TenantA));
        Assert.Equal(hojasCenso, await ctx.ReporteHojas.IgnoreQueryFilters().CountAsync(h => h.TenantId == TenantB));
    }

    [Fact]
    public async Task Plantilla_desconocida_o_sin_agencias_falla()
    {
        var (_, svc) = Crear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.PlantarAsync("no-existe", [TenantA], Actor));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.PlantarAsync("censo-2026", [], Actor));
    }
}
