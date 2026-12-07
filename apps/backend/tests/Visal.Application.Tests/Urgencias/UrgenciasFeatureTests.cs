using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Menu;
using Visal.Application.Tests.Plataforma;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Infrastructure.Urgencias;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// IMP-106 (hotfix): interruptor de Urgencias por entorno. Regla (variable "true" o Development; ausente + Production =
/// apagado), filtro del menu (catalogo, editor y menu personalizado del tenant), worker y conservacion de los permisos
/// urgencias.* de un rol al guardar con el interruptor apagado (solo pantalla: nada se borra).
/// </summary>
public sealed class UrgenciasFeatureTests
{
    private static readonly string[] ClavesUrgencias = ["urgencias", "cfg-urgencias", "cfg-ubicaciones", "cfg-aprobadores-clinicos"];

    [Theory]
    [InlineData(null, false, false)]
    [InlineData("", false, false)]
    [InlineData("false", false, false)]
    [InlineData("1", false, false)]
    [InlineData("si", false, false)]
    [InlineData("true", false, true)]
    [InlineData("TRUE", false, true)]
    [InlineData(" True ", false, true)]
    [InlineData(null, true, true)]
    [InlineData("false", true, true)]
    public void Regla_variable_true_o_development(string? valor, bool esDevelopment, bool esperado)
    {
        Assert.Equal(esperado, UrgenciasFeature.Desde(valor, esDevelopment).Habilitado);
    }

    [Fact]
    public void Nombre_de_la_variable_y_texto_unico()
    {
        Assert.Equal("VISAL_URGENCIAS_HABILITADO", UrgenciasFeature.Variable);
        Assert.Equal("Modulo no habilitado en este entorno", UrgenciasFeature.MensajeNoHabilitado);
    }

    [Theory]
    [InlineData("urgencias", true)]
    [InlineData("urgencias.kpis", true)]
    [InlineData("URGENCIAS.TRIAJE", true)]
    [InlineData("ubicaciones.operar", true)]
    [InlineData("cfg-urgencias", true)]
    [InlineData("cfg-ubicaciones", true)]
    [InlineData("cfg-aprobadores-clinicos", true)]
    [InlineData("pacientes", false)]
    [InlineData("episodios.reconciliar_nn", false)]
    [InlineData("autorizaciones", false)]
    [InlineData("urgenciasx", false)]
    [InlineData(null, false)]
    public void Claves_de_urgencias(string? clave, bool esperado)
    {
        Assert.Equal(esperado, UrgenciasFeature.EsClaveDeUrgencias(clave));
        Assert.Equal(!esperado, new UrgenciasFeature(false).Muestra(clave));
        Assert.True(new UrgenciasFeature(true).Muestra(clave));
    }

    [Fact]
    public void Las_cuatro_claves_de_menu_existen_en_el_catalogo()
    {
        foreach (var k in ClavesUrgencias) { Assert.Contains(NavMenuCatalog.Items, i => i.Key == k); }
        Assert.Equal(ClavesUrgencias.Length, UrgenciasFeature.ClavesMenu.Count);
    }

    [Fact]
    public async Task Menu_por_defecto_sin_urgencias_con_el_interruptor_apagado()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var apagado = new NavMenuConfigService(kit.Factory, new UrgenciasFeature(false));
        var encendido = new NavMenuConfigService(kit.Factory, new UrgenciasFeature(true));

        var off = Claves(await apagado.GetEffectiveAsync(kit.TenantId));
        var offEditor = Claves(await apagado.GetForEditAsync());
        var on = Claves(await encendido.GetEffectiveAsync(kit.TenantId));
        foreach (var k in ClavesUrgencias)
        {
            Assert.DoesNotContain(k, off);
            Assert.DoesNotContain(k, offEditor);
            Assert.Contains(k, on);
        }
        // El resto del menu no cambia y el grupo que queda vacio no se pinta.
        Assert.Equal(on.Count - ClavesUrgencias.Length, off.Count);
        Assert.DoesNotContain((await apagado.GetEffectiveAsync(kit.TenantId)).Groups, g => g.Label == "Operacion Hospitalaria");
    }

    [Fact]
    public async Task Menu_personalizado_del_tenant_con_los_items_guardados_tampoco_los_pinta()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        // Como el menu personalizado de VISAL: los items de urgencias ya quedaron guardados al final de sus grupos.
        kit.Db.TenantNavMenuConfigs.Add(new TenantNavMenuConfig
        {
            TenantId = kit.TenantId,
            ConfigJson = """
            {"groups":[
              {"id":"operacion-clinica","label":"Operacion Clinica","iconKey":"carpeta","order":0,"items":[
                {"key":"admision","order":0},{"key":"atencion","order":1}]},
              {"id":"configuracion-de-la-entidad","label":"Configuracion de la Entidad","iconKey":"edificio","order":1,"items":[
                {"key":"cfg-roles","order":0},{"key":"cfg-ubicaciones","order":1},{"key":"cfg-urgencias","order":2},
                {"key":"cfg-aprobadores-clinicos","order":3}]},
              {"id":"operacion-hospitalaria","label":"Operacion Hospitalaria","iconKey":"corazon","order":2,"items":[
                {"key":"urgencias","label":"Urgencias SCL","order":0}]}
            ]}
            """,
        });
        await kit.Db.SaveChangesAsync();

        var off = await new NavMenuConfigService(kit.Factory, new UrgenciasFeature(false)).GetEffectiveAsync(kit.TenantId);
        var on = await new NavMenuConfigService(kit.Factory, new UrgenciasFeature(true)).GetEffectiveAsync(kit.TenantId);

        Assert.True(off.EsPersonalizado);
        foreach (var k in ClavesUrgencias)
        {
            Assert.DoesNotContain(k, Claves(off));
            Assert.Contains(k, Claves(on));
        }
        Assert.DoesNotContain(off.Groups, g => g.Label == "Operacion Hospitalaria");
        // El resto del menu personalizado se respeta (orden del tenant; el merge agrega solo los items nuevos del catalogo).
        var clinica = off.Groups.Single(g => g.Label == "Operacion Clinica").Items.Select(i => i.Key).ToList();
        Assert.Equal("admision", clinica[0]);
        Assert.True(clinica.IndexOf("admision") < clinica.IndexOf("atencion"));
        Assert.Equal("Urgencias SCL", on.Groups.SelectMany(g => g.Items).Single(i => i.Key == "urgencias").Label);
    }

    [Fact]
    public async Task Worker_no_corre_con_el_interruptor_apagado_aunque_la_configuracion_lo_pida()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [UrgenciasVencimientosWorker.ClaveHabilitado] = "true",
        }).Build();
        using var sp = new ServiceCollection().BuildServiceProvider();
        using var worker = new UrgenciasVencimientosWorker(sp.GetRequiredService<IServiceScopeFactory>(), config, TimeProvider.System,
            NullLogger<UrgenciasVencimientosWorker>.Instance, new UrgenciasFeature(false));

        await worker.StartAsync(CancellationToken.None);
        // Encendido esperaria 20 s antes del primer ciclo; apagado termina de inmediato.
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
        await worker.StopAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Guardar_un_rol_con_el_interruptor_apagado_conserva_sus_permisos_de_urgencias()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var rol = new Rol { TenantId = kit.TenantId, Nombre = "Coordinador" };
        kit.Db.Roles.Add(rol);
        kit.Db.RolPermisos.AddRange(
            new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "pacientes", Ver = true },
            new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "urgencias.kpis", Ver = true },
            new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "ubicaciones.operar", Ver = true, Editar = true });
        await kit.Db.SaveChangesAsync();
        var kpisId = await kit.Db.RolPermisos.Where(p => p.Modulo == "urgencias.kpis").Select(p => p.Id).SingleAsync();

        // La pantalla (sin las casillas de urgencias) manda pacientes + ordenes; si llegara una clave de urgencias se ignora.
        var svc = new RolService(kit.Factory, kit.Tenant, new UrgenciasFeature(false));
        await svc.SavePermisosAsync(rol.Id, [
            new PermisoDto("pacientes", true, false, false, false),
            new PermisoDto("ordenes", true, false, false, false),
            new PermisoDto("urgencias.triaje", true, false, false, false),
        ], Guid.NewGuid(), puedeGestionar: true);

        kit.Db.ChangeTracker.Clear();
        var filas = await kit.Db.RolPermisos.AsNoTracking().Where(p => p.RolId == rol.Id).ToListAsync();
        Assert.Equal(["ordenes", "pacientes", "ubicaciones.operar", "urgencias.kpis"], filas.Select(f => f.Modulo).Order());
        Assert.Equal(kpisId, filas.Single(f => f.Modulo == "urgencias.kpis").Id); // la misma fila: no se reescribio
        Assert.True(filas.Single(f => f.Modulo == "ubicaciones.operar").Editar);

        // Encendido: la lista que manda la pantalla manda (urgencias.kpis sin marcar se quita).
        await new RolService(kit.Factory, kit.Tenant, new UrgenciasFeature(true)).SavePermisosAsync(rol.Id, [
            new PermisoDto("pacientes", true, false, false, false),
            new PermisoDto("urgencias.triaje", true, false, false, false),
        ], Guid.NewGuid(), puedeGestionar: true);
        kit.Db.ChangeTracker.Clear();
        Assert.Equal(["pacientes", "urgencias.triaje"],
            (await kit.Db.RolPermisos.AsNoTracking().Where(p => p.RolId == rol.Id).Select(p => p.Modulo).ToListAsync()).Order());
    }

    private static List<string> Claves(NavMenuTreeDto tree) => tree.Groups.SelectMany(g => g.Items).Select(i => i.Key).ToList();
}
