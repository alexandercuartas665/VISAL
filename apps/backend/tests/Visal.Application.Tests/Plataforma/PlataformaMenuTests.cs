using Microsoft.EntityFrameworkCore;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Menu;

namespace Visal.Application.Tests.Plataforma;

/// <summary>
/// Capa 20 Ola 1 (IMP-13 parcial, doc 3 seccion 22): 3 permisos nuevos en ModuloCatalogo y 2 entradas de menu que
/// aparecen solas en un menu personalizado guardado antes de que existieran (merge por tenant, mismo camino que
/// NavMenu.razor), sin cambiar el orden ni las etiquetas del tenant.
/// </summary>
public sealed class PlataformaMenuTests
{
    [Fact]
    public void Catalogo_de_permisos_trae_los_de_las_olas_1_y_2_recortada()
    {
        var keys = ModuloCatalogo.Todos.Select(m => m.Key).ToList();
        Assert.Contains("plataforma", keys);
        Assert.Contains("plataforma.auditoria_lectura", keys);
        Assert.Contains("cfg-acceso-clinico", keys);
        Assert.Equal("Infraestructura & IA", ModuloCatalogo.Todos.Single(m => m.Key == "plataforma").Grupo);
        Assert.Equal("Infraestructura & IA", ModuloCatalogo.Todos.Single(m => m.Key == "plataforma.auditoria_lectura").Grupo);
        Assert.Equal("Configuracion de la Entidad", ModuloCatalogo.Todos.Single(m => m.Key == "cfg-acceso-clinico").Grupo);
        // Ola 2 recortada: los 2 del acceso de emergencia.
        Assert.Equal("Operacion Clinica", ModuloCatalogo.Todos.Single(m => m.Key == "historias.acceso_emergencia").Grupo);
        Assert.Equal("Infraestructura & IA", ModuloCatalogo.Todos.Single(m => m.Key == "plataforma.accesos_emergencia.revisar").Grupo);
        // Los demas permisos de la capa llegan con sus olas.
        Assert.DoesNotContain("plataforma.sesiones", keys);
        Assert.DoesNotContain("plataforma.integraciones", keys);
    }

    [Fact]
    public void Menu_trae_centro_de_operaciones_y_politica_con_su_permiso()
    {
        var plat = Assert.Single(NavMenuCatalog.Items, i => i.Key == "plataforma");
        Assert.Equal("Centro de operaciones", plat.Label);
        Assert.Equal("admin/plataforma", plat.Href);
        Assert.Equal("plataforma", plat.Permission);
        Assert.Equal("escudo", plat.IconKey);
        Assert.Equal("Infraestructura & IA", plat.Group);
        var cfg = Assert.Single(NavMenuCatalog.Items, i => i.Key == "cfg-acceso-clinico");
        Assert.Equal("Politica de acceso clinico", cfg.Label);
        Assert.Equal("config/acceso-clinico", cfg.Href);
        Assert.Equal("cfg-acceso-clinico", cfg.Permission);
        Assert.Equal("Configuracion de la Entidad", cfg.Group);
    }

    [Fact]
    public async Task Menu_guardado_antes_muestra_las_entradas_nuevas_sin_reordenar()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var svc = new NavMenuConfigService(kit.Factory, new Visal.Application.Urgencias.UrgenciasFeature(true));
        await svc.SaveAsync(new NavMenuTreeDto
        {
            Groups = new()
            {
                new NavMenuGroupDto
                {
                    Id = "infraestructura-ia", Label = "Infraestructura & IA", IconKey = "robot",
                    Items = new()
                    {
                        new NavMenuItemDto { Key = "metricas", Label = "Mis metricas", IconKey = "grafico" },
                        new NavMenuItemDto { Key = "cfg-voz", Label = "Voz", IconKey = "telefono" },
                        new NavMenuItemDto { Key = "agentes", Label = "Agentes", IconKey = "robot" },
                    },
                },
                new NavMenuGroupDto
                {
                    Id = "configuracion-de-la-entidad", Label = "Configuracion de la Entidad", IconKey = "edificio",
                    Items = new()
                    {
                        new NavMenuItemDto { Key = "cfg-roles", Label = "Roles", IconKey = "llave" },
                        new NavMenuItemDto { Key = "cfg-revision-policy", Label = "Revision", IconKey = "escudo-check" },
                        new NavMenuItemDto { Key = "cfg-usuarios", Label = "Usuarios", IconKey = "usuarios" },
                    },
                },
            },
        });
        var fila = await kit.Db.TenantNavMenuConfigs.IgnoreQueryFilters().SingleAsync();
        fila.TenantId = kit.TenantId; // en la app lo sella el interceptor
        await kit.Db.SaveChangesAsync();

        var tree = await svc.GetEffectiveAsync(kit.TenantId);
        Assert.True(tree.EsPersonalizado);
        var infra = tree.Groups.Single(g => g.Label == "Infraestructura & IA").Items.Select(i => i.Key).ToList();
        Assert.Contains("plataforma", infra);
        Assert.Equal(new[] { "metricas", "cfg-voz", "agentes" }, infra.Where(k => k is "metricas" or "cfg-voz" or "agentes"));
        var ent = tree.Groups.Single(g => g.Label == "Configuracion de la Entidad").Items.Select(i => i.Key).ToList();
        Assert.Equal(ent.IndexOf("cfg-revision-policy") + 1, ent.IndexOf("cfg-acceso-clinico"));
        Assert.True(ent.IndexOf("cfg-roles") < ent.IndexOf("cfg-revision-policy"));
        Assert.Equal("Mis metricas", tree.Groups.Single(g => g.Label == "Infraestructura & IA").Items.Single(i => i.Key == "metricas").Label);
    }
}
