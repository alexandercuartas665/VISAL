using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Menu;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-104: todo permiso que gatea una opcion del menu lateral debe poder asignarse en Roles y
/// Permisos. Si el slug no esta en ModuloCatalogo no hay casilla y la opcion solo la ven
/// Owner/Admin por bypass (caso Consola RDA: "interoperabilidad.rda").
/// </summary>
public sealed class PermisosCatalogoMenuTests
{
    // Opciones del menu que a proposito NO se asignan por rol (decision del usuario 2026-12-07,
    // IMP-104): solo Owner/Admin. Cualquier otra opcion del menu debe tener casilla en Roles.
    private static readonly HashSet<string> SoloAdministrador = ["admin.ai-usage", "admin.sql-console"];

    [Fact]
    public void Consola_rda_es_asignable_en_roles_y_distinta_de_la_configuracion()
    {
        var rda = Assert.Single(ModuloCatalogo.Todos, m => m.Key == "interoperabilidad.rda");
        Assert.Equal("Consola RDA", rda.Label);
        var menu = Assert.Single(NavMenuCatalog.Items, i => i.Key == "interoperabilidad-rda");
        Assert.Equal(rda.Key, menu.Permission);
        Assert.Equal("Configuracion de Interoperabilidad",
            Assert.Single(ModuloCatalogo.Todos, m => m.Key == "cfg-interoperabilidad").Label);
    }

    [Fact]
    public void Todo_permiso_del_menu_es_asignable_en_roles()
    {
        var asignables = ModuloCatalogo.Todos.Select(m => m.Key).ToHashSet();
        asignables.UnionWith(SoloAdministrador);
        var faltantes = NavMenuCatalog.Items
            .Where(i => i.Gate == NavGate.Permission && i.Permission is not null)
            .Select(i => i.Permission!)
            .Where(p => !asignables.Contains(p))
            .Distinct()
            .OrderBy(p => p)
            .ToList();
        Assert.True(faltantes.Count == 0, "Permisos del menu sin casilla en Roles: " + string.Join(", ", faltantes));
    }
}
