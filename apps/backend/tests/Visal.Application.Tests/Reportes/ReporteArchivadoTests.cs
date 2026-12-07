using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Visal.Application.Common;
using Visal.Application.Tenancy.Reportes;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Reportes;

/// <summary>IMP-102: "Eliminar" en el Constructor archiva (no borra) y se puede recuperar.</summary>
public sealed class ReporteArchivadoTests
{
    private static readonly Guid TenantId = Guid.Parse("dddddddd-1111-2222-3333-444444444444");
    private static readonly Guid UserId = Guid.Parse("eeeeeeee-1111-2222-3333-444444444444");

    private sealed class Tc : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private static (VisalDbContext Ctx, ReporteBuilderService Svc) Crear()
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var tc = new Tc { TenantId = TenantId, UserId = UserId };
        var ctx = new VisalDbContext(opts, tc);
        ctx.PlatformUsers.Add(new PlatformUser { Id = UserId, Email = "u@test.local", DisplayName = "Usuario Prueba" });
        ctx.SaveChanges();
        var svc = new ReporteBuilderService(
            new TestDbContextFactory(ctx, tc), tc, new ReportSemanticModel(), null!, new FakeReporteCamposDinamicos());
        return (ctx, svc);
    }

    private static GuardarPlantillaRequest Req(string nombre) => new(
        nombre, null, "Pruebas", 0, true,
        [ReporteHojaDef.Detalle("Hoja", "paciente", [new ReporteColumnaDef("numero_documento")])]);

    [Fact]
    public async Task Archivar_saca_de_la_lista_sin_borrar_y_recuperar_lo_devuelve()
    {
        var (ctx, svc) = Crear();
        var id = await svc.GuardarAsync(null, Req("Atenciones"));
        var otro = await svc.GuardarAsync(null, Req("Censo"));

        Assert.True(await svc.ArchivarAsync(id));

        Assert.Equal([otro], (await svc.ListarAsync()).Select(p => p.Id));
        var arch = Assert.Single(await svc.ListarArchivadosAsync());
        Assert.Equal(id, arch.Id);
        Assert.Equal("Atenciones", arch.Nombre);
        Assert.Equal(1, arch.Hojas);
        Assert.Equal("Usuario Prueba", arch.ArchivadoPor);
        // No se borro nada: la plantilla y su hoja siguen en la base.
        Assert.True(await ctx.ReportePlantillas.AnyAsync(p => p.Id == id));
        Assert.Equal(1, await ctx.ReporteHojas.CountAsync(h => h.ReportePlantillaId == id));
        // Un archivado no se descarga.
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.GenerarExcelAsync(id));

        Assert.True(await svc.RecuperarAsync(id));
        Assert.Empty(await svc.ListarArchivadosAsync());
        Assert.Equal(2, (await svc.ListarAsync()).Count);
    }

    [Fact]
    public async Task Archivar_o_recuperar_un_id_inexistente_devuelve_false()
    {
        var (_, svc) = Crear();
        Assert.False(await svc.ArchivarAsync(Guid.NewGuid()));
        Assert.False(await svc.RecuperarAsync(Guid.NewGuid()));
    }
}
