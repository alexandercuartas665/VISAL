using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy.Menu;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>
/// Fase 8.1 Ola 4 (doc 5, IMP-13): la entrada "Ubicaciones fisicas" (permiso cfg-ubicaciones) aparece sola en
/// el grupo "Configuracion de la Entidad" aunque el tenant tenga un menu personalizado guardado antes de que
/// existiera, justo debajo de "Configuracion de Empresa", sin reordenar lo que el tenant ya tenia.
/// </summary>
public sealed class UbicacionesMenuTests
{
    private static readonly Guid Tenant = Guid.Parse("dddddddd-0000-0000-0000-000000000081");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private static NavMenuConfigService Svc(VisalDbContext ctx) =>
        new(new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }), new Visal.Application.Urgencias.UrgenciasFeature(true));

    private static VisalDbContext NewCtx() =>
        new(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FakeTenantContext { TenantId = Tenant });

    [Fact]
    public void Catalogo_trae_ubicaciones_con_su_permiso_y_ruta()
    {
        var def = Assert.Single(NavMenuCatalog.Items, i => i.Key == "cfg-ubicaciones");
        Assert.Equal("Ubicaciones fisicas", def.Label);
        Assert.Equal("config/ubicaciones", def.Href);
        Assert.Equal("cfg-ubicaciones", def.Permission);
        Assert.Equal("Configuracion de la Entidad", def.Group);
        Assert.Equal(NavGate.Permission, def.Gate);
    }

    [Fact]
    public async Task Menu_guardado_muestra_ubicaciones_debajo_de_empresa_sin_reordenar()
    {
        await using var ctx = NewCtx();
        var svc = Svc(ctx);
        // Menu personalizado guardado ANTES de existir "cfg-ubicaciones", con un orden propio del tenant.
        await svc.SaveAsync(new NavMenuTreeDto
        {
            Groups = new()
            {
                new NavMenuGroupDto
                {
                    Id = "configuracion-de-la-entidad", Label = "Configuracion de la Entidad", IconKey = "edificio",
                    Items = new()
                    {
                        new NavMenuItemDto { Key = "cfg-roles", Label = "Roles", IconKey = "llave" },
                        new NavMenuItemDto { Key = "cfg-empresa", Label = "Mi empresa", IconKey = "edificio" },
                        new NavMenuItemDto { Key = "cfg-usuarios", Label = "Usuarios", IconKey = "usuarios" },
                    },
                },
            },
        });

        // En la app el interceptor sella el TenantId al guardar; en InMemory se sella a mano.
        var fila = await ctx.TenantNavMenuConfigs.IgnoreQueryFilters().SingleAsync();
        fila.TenantId = Tenant;
        await ctx.SaveChangesAsync();

        var tree = await svc.GetEffectiveAsync(Tenant); // mismo camino que NavMenu.razor
        Assert.True(tree.EsPersonalizado);
        var grupo = tree.Groups.Single(g => g.Label == "Configuracion de la Entidad");
        var keys = grupo.Items.Select(i => i.Key).ToList();
        // Justo debajo de Configuracion de Empresa, y el orden propio del tenant (roles, empresa, usuarios) se conserva.
        Assert.Equal(keys.IndexOf("cfg-empresa") + 1, keys.IndexOf("cfg-ubicaciones"));
        Assert.True(keys.IndexOf("cfg-roles") < keys.IndexOf("cfg-empresa"));
        Assert.True(keys.IndexOf("cfg-empresa") < keys.IndexOf("cfg-usuarios"));
        var item = grupo.Items.Single(i => i.Key == "cfg-ubicaciones");
        Assert.Equal("cfg-ubicaciones", item.Permission);
        Assert.Equal("config/ubicaciones", item.Href);
        Assert.Equal("Mi empresa", grupo.Items.Single(i => i.Key == "cfg-empresa").Label); // lo del tenant se respeta
    }
}
