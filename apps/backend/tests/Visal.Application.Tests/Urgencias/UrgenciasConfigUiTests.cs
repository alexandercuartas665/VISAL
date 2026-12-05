using System.Security.Claims;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Menu;
using Visal.Application.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasConfigTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 2B: gate de las pantallas (UrgenciasPermisos, FAIL-CLOSED, aprobar EXPLICITO), los 2 items de menu
/// (IMP-13) y A2/IMP-06: los formularios TRIAJE no salen como formato de historia de un servicio.
/// </summary>
public sealed class UrgenciasConfigUiTests
{
    private static ClaimsPrincipal Usuario(params (string Tipo, string Valor)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Tipo, c.Valor)), "test"));

    [Fact]
    public void Sin_rol_ni_permisos_no_hay_acceso()
    {
        var p = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor")));
        Assert.False(p.CfgUrgencias);
        Assert.False(p.CfgAprobadoresClinicos);
        Assert.False(p.ProtocoloAprobar);
    }

    [Theory]
    [InlineData("tenant_role", "Owner")]
    [InlineData("tenant_role", "Admin")]
    [InlineData("rol_nombre", "Administrador")]
    [InlineData("platform_role", "SuperAdmin")]
    public void Admin_configura_pero_no_aprueba_sin_el_permiso_explicito(string tipo, string valor)
    {
        var p = UrgenciasPermisos.Desde(Usuario((tipo, valor)));
        Assert.True(p.CfgUrgencias);
        Assert.True(p.CfgAprobadoresClinicos);
        Assert.False(p.ProtocoloAprobar);   // separacion de funciones: editar no aprueba
    }

    [Fact]
    public void Permisos_explicitos_del_rol()
    {
        var editor = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "cfg-urgencias,urgencias")));
        Assert.True(editor.CfgUrgencias);
        Assert.False(editor.CfgAprobadoresClinicos);
        Assert.False(editor.ProtocoloAprobar);

        var aprobador = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "urgencias, URGENCIAS.PROTOCOLO_APROBAR")));
        Assert.False(aprobador.CfgUrgencias);
        Assert.True(aprobador.ProtocoloAprobar);
    }

    [Fact]
    public void Ola3A_operacion_fail_closed_sin_permisos()
    {
        var p = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "pacientes,cfg-urgencias")));
        Assert.False(p.Ver);
        Assert.False(p.Admitir);
        Assert.False(p.Ubicar);
        Assert.False(p.ReconciliarNn);
        Assert.False(p.AutorizarReconciliarNn);
        var vacio = UrgenciasPermisos.Desde(Usuario());
        Assert.False(vacio.Ver || vacio.Admitir || vacio.Ubicar || vacio.ReconciliarNn || vacio.AutorizarReconciliarNn);
    }

    [Fact]
    public void Ola3A_operacion_permiso_por_permiso()
    {
        var admisor = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "urgencias, URGENCIAS.ADMITIR")));
        Assert.True(admisor.Ver);
        Assert.True(admisor.Admitir);
        Assert.False(admisor.Ubicar);
        Assert.False(admisor.ReconciliarNn);

        var enfermeria = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "urgencias,urgencias.ubicar")));
        Assert.True(enfermeria.Ubicar);
        Assert.False(enfermeria.Admitir);

        var solicita = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "episodios.reconciliar_nn")));
        Assert.True(solicita.ReconciliarNn);
        Assert.False(solicita.AutorizarReconciliarNn);
        Assert.False(solicita.Ver);
        var autoriza = UrgenciasPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "episodios.autorizar_reconciliar_nn")));
        Assert.True(autoriza.AutorizarReconciliarNn);
        Assert.False(autoriza.ReconciliarNn);
    }

    [Theory]
    [InlineData("tenant_role", "Owner")]
    [InlineData("rol_nombre", "Administrador")]
    [InlineData("platform_role", "SuperAdmin")]
    public void Ola3A_admin_opera_con_permisos_implicitos(string tipo, string valor)
    {
        var p = UrgenciasPermisos.Desde(Usuario((tipo, valor)));
        Assert.True(p.Ver && p.Admitir && p.Ubicar && p.ReconciliarNn && p.AutorizarReconciliarNn);
        Assert.False(p.ProtocoloAprobar);
    }

    [Fact]
    public void Menu_trae_configuracion_de_urgencias_y_aprobadores_con_su_permiso()
    {
        var cfg = Assert.Single(NavMenuCatalog.Items, i => i.Key == "cfg-urgencias");
        Assert.Equal(("config/urgencias", "cfg-urgencias", "Configuracion de la Entidad"), (cfg.Href, cfg.Permission, cfg.Group));
        var apr = Assert.Single(NavMenuCatalog.Items, i => i.Key == "cfg-aprobadores-clinicos");
        Assert.Equal(("config/aprobadores-clinicos", "cfg-aprobadores-clinicos", "Configuracion de la Entidad"), (apr.Href, apr.Permission, apr.Group));
        var urg = Assert.Single(NavMenuCatalog.Items, i => i.Key == "urgencias");   // Ola 3B (IMP-13, B8)
        Assert.Equal(("urgencias", "urgencias", "Operacion Hospitalaria", NavGate.Permission), (urg.Href, urg.Permission, urg.Group, urg.Gate));
        Assert.Contains("Operacion Hospitalaria", NavMenuCatalog.DefaultGroups);
        Assert.Contains(ModuloCatalogo.Todos, m => m.Key == "urgencias");
        Assert.Contains(ModuloCatalogo.Todos, m => m.Key == "cfg-urgencias");
        Assert.Contains(ModuloCatalogo.Todos, m => m.Key == "cfg-aprobadores-clinicos");
    }

    [Fact]
    public async Task Formularios_de_triaje_no_son_formato_de_historia_de_un_servicio()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        k.FormTriaje("TRIAJE-ADULTO");
        k.FormTriaje("HC-GENERAL", tipo: null);
        k.FormTriaje("EVO-01", tipo: "EVOLUCION");
        var svc = new AseguradoraService(k.Factory, k.Tenant);

        var formatos = (await svc.ListFormatosHistoriaActivosAsync()).Select(f => f.Codigo).OrderBy(c => c).ToList();

        Assert.Equal(new[] { "EVO-01", "HC-GENERAL" }, formatos);
    }
}
