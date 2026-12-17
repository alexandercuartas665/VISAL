using Microsoft.EntityFrameworkCore;
using Visal.Application.Hospitalizacion;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Menu;
using Visal.Application.Tests.Plataforma;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Xunit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 (decision 7): interruptor propio de Hospitalizacion. Apagado por defecto, separado del de Urgencias; Ubicaciones
/// y Aprobadores clinicos se muestran si cualquiera de los dos esta encendido. Apagado no borra permisos ya guardados.
/// </summary>
public sealed class HospitalizacionFeatureTests
{
    [Theory]
    [InlineData(null, false, false)]
    [InlineData("", false, false)]
    [InlineData("false", false, false)]
    [InlineData("1", false, false)]
    [InlineData(" True ", false, true)]
    [InlineData(null, true, true)]
    public void Regla_variable_true_o_development(string? valor, bool esDevelopment, bool esperado) =>
        Assert.Equal(esperado, HospitalizacionFeature.Desde(valor, esDevelopment).Habilitado);

    [Fact]
    public void La_variable_es_propia()
    {
        Assert.Equal("VISAL_HOSPITALIZACION_HABILITADO", HospitalizacionFeature.Variable);
        Assert.NotEqual(UrgenciasFeature.Variable, HospitalizacionFeature.Variable);
    }

    // clave, urgencias, hospitalizacion, se muestra
    [Theory]
    [InlineData("hospitalizacion", true, false, false)]
    [InlineData("hospitalizacion.egresar", true, false, false)]
    [InlineData("cfg-hospitalizacion", true, false, false)]
    [InlineData("HOSPITALIZACION.KPIS", false, true, true)]
    [InlineData("cfg-hospitalizacion", false, true, true)]
    [InlineData("urgencias", false, true, false)]
    [InlineData("urgencias.triaje", false, true, false)]
    [InlineData("cfg-urgencias", false, true, false)]
    [InlineData("urgencias", true, false, true)]
    [InlineData("ubicaciones.operar", false, false, false)]
    [InlineData("ubicaciones.operar", false, true, true)]
    [InlineData("ubicaciones.operar", true, false, true)]
    [InlineData("cfg-ubicaciones", false, true, true)]
    [InlineData("cfg-aprobadores-clinicos", false, true, true)]
    [InlineData("cfg-aprobadores-clinicos", false, false, false)]
    [InlineData("pacientes", false, false, true)]
    [InlineData("hospitalizacionx", false, false, true)]
    [InlineData("hospitalizacion-limpieza", true, false, false)]
    [InlineData("hospitalizacion-limpieza", false, true, true)]
    [InlineData(null, false, false, true)]
    public void Que_claves_se_muestran(string? clave, bool urgencias, bool hospitalizacion, bool esperado) =>
        Assert.Equal(esperado, ModulosHospitalarios.Muestra(new UrgenciasFeature(urgencias), new HospitalizacionFeature(hospitalizacion), clave));

    [Fact]
    public void Sin_interruptor_registrado_queda_apagada()
    {
        Assert.False(ModulosHospitalarios.Muestra(new UrgenciasFeature(true), null, "hospitalizacion"));
        Assert.True(ModulosHospitalarios.Muestra(new UrgenciasFeature(true), null, "cfg-ubicaciones"));
    }

    [Fact]
    public async Task Menu_con_solo_hospitalizacion_muestra_lo_compartido_y_no_urgencias()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var menu = await new NavMenuConfigService(kit.Factory, new UrgenciasFeature(false), new HospitalizacionFeature(true)).GetEffectiveAsync(kit.TenantId);
        var claves = menu.Groups.SelectMany(g => g.Items).Select(i => i.Key).ToList();
        Assert.Contains("cfg-ubicaciones", claves);
        Assert.Contains("cfg-aprobadores-clinicos", claves);
        Assert.DoesNotContain("urgencias", claves);
        Assert.DoesNotContain("cfg-urgencias", claves);
    }

    /// <summary>Ola 3: la pantalla de operacion sale en el menu solo con su interruptor, este como este el de Urgencias.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task El_menu_muestra_hospitalizacion_solo_con_su_interruptor(bool urgencias, bool hospitalizacion)
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var svc = new NavMenuConfigService(kit.Factory, new UrgenciasFeature(urgencias), new HospitalizacionFeature(hospitalizacion));
        foreach (var menu in new[] { await svc.GetEffectiveAsync(kit.TenantId), await svc.GetForEditAsync() })
        {
            var items = menu.Groups.SelectMany(g => g.Items).ToList();
            Assert.Equal(hospitalizacion, items.Any(i => i.Key == "hospitalizacion"));
            Assert.Equal(urgencias, items.Any(i => i.Key == "urgencias"));
        }
    }

    [Fact]
    public async Task Guardar_un_rol_con_hospitalizacion_apagada_conserva_sus_permisos()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var rol = new Rol { TenantId = kit.TenantId, Nombre = "Jefe de piso" };
        kit.Db.Roles.Add(rol);
        kit.Db.RolPermisos.AddRange(
            new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "pacientes", Ver = true },
            new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "urgencias.kpis", Ver = true },
            new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "hospitalizacion.egresar", Ver = true });
        await kit.Db.SaveChangesAsync();

        // Urgencias encendida y Hospitalizacion apagada (hoy en PROD): se conserva lo oculto y se ignora lo que llegue oculto.
        await new RolService(kit.Factory, kit.Tenant, new UrgenciasFeature(true), new HospitalizacionFeature(false)).SavePermisosAsync(rol.Id,
            [new PermisoDto("pacientes", true, false, false, false), new PermisoDto("hospitalizacion.kpis", true, false, false, false)],
            Guid.NewGuid(), puedeGestionar: true);
        Assert.Equal(["hospitalizacion.egresar", "pacientes"], await ModulosAsync(kit, rol.Id));

        // Encendida: manda la lista de la pantalla.
        await new RolService(kit.Factory, kit.Tenant, new UrgenciasFeature(true), new HospitalizacionFeature(true)).SavePermisosAsync(rol.Id,
            [new PermisoDto("hospitalizacion.kpis", true, false, false, false)], Guid.NewGuid(), puedeGestionar: true);
        Assert.Equal(["hospitalizacion.kpis"], await ModulosAsync(kit, rol.Id));
    }

    private static async Task<List<string>> ModulosAsync(PlataformaTestKit kit, Guid rolId)
    {
        kit.Db.ChangeTracker.Clear();
        return (await kit.Db.RolPermisos.AsNoTracking().Where(p => p.RolId == rolId).Select(p => p.Modulo).ToListAsync())
            .Order(StringComparer.Ordinal).ToList();
    }
}
