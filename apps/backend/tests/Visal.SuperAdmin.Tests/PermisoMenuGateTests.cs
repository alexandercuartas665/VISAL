using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Menu;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Visal.SuperAdmin.Components.Shared;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// IMP-99 (H-C2-1): gate de pagina con la MISMA clave y la MISMA regla del menu.
/// B1: toda pagina con sesion tiene gate [PermisoMenu] o esta en la lista blanca explicita con su motivo.
/// Host real: sin permiso el router pinta el aviso sin instanciar la pagina; /admision sin "pacientes" va a /atencion si es profesional, si no a /mi-perfil;
/// Owner/Admin por bypass. B2: la auditoria del guardado de permisos va en la misma transaccion que las filas.
/// </summary>
public sealed class PermisoMenuGateTests(SuperAdminFactory fx) : IClassFixture<SuperAdminFactory>
{
    private const string Aviso = "data-testid=\"sin-permiso-modulo\"";

    /// <summary>Paginas con sesion SIN gate de router, a proposito. Ruta -> motivo. Una pagina nueva sin gate rompe el test.</summary>
    private static readonly Dictionary<string, string> ListaBlanca = new(StringComparer.Ordinal)
    {
        // Del propio usuario / seleccion de contexto.
        ["/mi-perfil"] = "propia del usuario; destino del gate de /admision (B3: sin gate, sin bucle)",
        ["/mi-formacion"] = "propia del usuario (clave null en el menu)",
        ["/mi-cuenta"] = "opcion AdminAgency del menu; sin gate de pagina (alcance aprobado)",
        ["/seleccionar-empresa"] = "seleccion de empresa del login",
        ["/seleccionar-sede"] = "seleccion de sede del login",
        // Clave null en el catalogo del menu (todo usuario del tenant).
        ["/reportes"] = "clave null en el menu",
        ["/tableros"] = "clave null en el menu",
        ["/seguimiento"] = "clave null en el menu",
        ["/config/correos-pqr"] = "clave null en el menu",
        ["/config/reportes"] = "clave null en el menu",
        // Placeholders / heredadas fuera del menu.
        ["/turnos"] = "placeholder",
        ["/cfg-servicios"] = "placeholder",
        ["/plantillas"] = "heredada (cotizaciones), fuera del menu",
        // Gate propio dentro de la pagina (ya existia).
        ["/atencion"] = "gate propio NavGate.Atencion (profesional / admin)",
        ["/pacientes-prueba"] = "gate propio: solo admin de agencia",
        ["/admin/ai-usage"] = "gate propio: Owner / SuperAdmin",
        ["/plataforma/copias"] = "gate propio: admin",
        ["/admin/reportes-catalogo"] = "gate propio: solo plataforma (NavGate.Platform)",
        ["/admin/reportes-plantillas"] = "gate propio: solo plataforma (NavGate.Platform)",
        ["/admin/cerebros-plantilla"] = "gate propio: solo plataforma (claim platform_role, NavGate.Platform)",
        ["/autorizaciones"] = "gate propio con la clave autorizaciones",
        ["/revision/bitacora-ia"] = "gate propio con la clave revision.bitacora-ia",
        ["/reportes/constructor"] = "gate propio con la clave reportes-constructor",
        ["/admin/plataforma"] = "gate propio con la clave plataforma (Capa 20)",
        ["/config/acceso-clinico"] = "gate propio con la clave cfg-acceso-clinico (Capa 20)",
        ["/urgencias"] = "gate propio con la clave urgencias + [ModuloUrgencias]",
        ["/config/urgencias"] = "gate propio con la clave cfg-urgencias + [ModuloUrgencias]",
        ["/hospitalizacion"] = "gate propio con la clave hospitalizacion + [ModuloUrgencias]",
        ["/config/hospitalizacion"] = "gate propio: cfg-hospitalizacion configura y hospitalizacion.policy_aprobar entra en solo lectura para aprobar + [ModuloUrgencias]",
        ["/config/ubicaciones"] = "gate propio con la clave cfg-ubicaciones + [ModuloUrgencias]",
        ["/config/aprobadores-clinicos"] = "gate propio con la clave cfg-aprobadores-clinicos + [ModuloUrgencias]",
        ["/oauth/autorizar"] = "gate propio con la clave conectar-ia (consentimiento OAuth del MCP, EmptyLayout); el POST /oauth/autorizar valida lo mismo (IMP-149)",
        // Documentos por id abiertos desde un modulo gateado: deuda "autorizacion por recurso".
        ["/historia-doc/{Id:guid}"] = "documento por id (deuda: autorizacion por recurso)",
        ["/orden-doc/{HcId:guid}/{Tipo}"] = "documento por id (deuda: autorizacion por recurso)",
        ["/orden-doc/{HcId:guid}/{Tipo}/{NumeroOrden:int}"] = "documento por id (deuda: autorizacion por recurso)",
        ["/formulario-doc/{Id:guid}"] = "documento por id (deuda: autorizacion por recurso)",
        ["/imprimir-hcs-paciente/{PacienteId:guid}"] = "documento por id (deuda: autorizacion por recurso)",
        ["/imprimir-paquete/{HcId:guid}"] = "documento por id (deuda: autorizacion por recurso)",
        ["/imprimir-ordenes-filtradas"] = "impresion desde Ordenes (deuda: autorizacion por recurso)",
        ["/tableros/{BoardId:guid}"] = "tablero por id (deuda: autorizacion por recurso)",
        // Sin sesion a proposito.
        ["/Error"] = "pagina de error del host (sin sesion a proposito)",
    };

    private static IEnumerable<(Type Pagina, string Ruta)> Rutas() => typeof(Program).Assembly.GetTypes()
        .SelectMany(t => t.GetCustomAttributes<RouteAttribute>(inherit: false).Select(r => (t, r.Template)));

    [Fact]
    public void B1_toda_pagina_con_sesion_tiene_gate_o_esta_en_la_lista_blanca()
    {
        var faltan = new List<string>();
        foreach (var (pagina, ruta) in Rutas())
        {
            if (pagina.IsDefined(typeof(AllowAnonymousAttribute), false)) { continue; }
            var auth = pagina.GetCustomAttribute<AuthorizeAttribute>(false);
            if (auth?.Policy == "PlatformOperator") { continue; } // politica propia del operador de plataforma
            if (PermisoMenuAttribute.De(pagina) is not null) { continue; }
            if (ListaBlanca.ContainsKey(ruta)) { continue; }
            faltan.Add($"{ruta} ({pagina.Name}){(auth is null ? " sin [Authorize]" : "")}");
        }
        Assert.True(faltan.Count == 0, "Paginas sin gate ni lista blanca: " + string.Join(", ", faltan));
    }

    [Fact]
    public void B1_la_lista_blanca_no_tiene_rutas_muertas_ni_paginas_gateadas()
    {
        var rutas = Rutas().ToDictionary(x => x.Ruta, x => x.Pagina, StringComparer.Ordinal);
        Assert.Empty(ListaBlanca.Keys.Where(r => !rutas.ContainsKey(r)));
        Assert.Empty(ListaBlanca.Keys.Where(r => PermisoMenuAttribute.De(rutas[r]) is not null));
    }

    [Fact]
    public void Invariante_cada_gate_usa_la_clave_del_menu_para_su_ruta()
    {
        foreach (var (pagina, ruta) in Rutas())
        {
            var gate = PermisoMenuAttribute.De(pagina);
            if (gate is null) { continue; }
            Assert.True(pagina.IsDefined(typeof(AuthorizeAttribute), false), $"{ruta}: gate sin [Authorize]");
            if (gate.PorRuta)
            {
                // Toda opcion del menu bajo esa ruta resuelve a su clave.
                var prefijo = ruta.TrimStart('/').Split('{')[0];
                var opciones = NavMenuCatalog.Items.Where(i => i.Href.StartsWith(prefijo, StringComparison.Ordinal)).ToList();
                Assert.NotEmpty(opciones);
                Assert.All(opciones, i => Assert.Equal(i.Permission, PermisoMenu.ClaveDelCatalogo("/" + i.Href)));
                continue;
            }
            // Ruta con parametro (ej. /cerebros/{Slug}): el gate es la clave de la opcion del menu de su prefijo fijo.
            Assert.Equal(PermisoMenu.ClaveDelCatalogo(ruta.Split('{')[0]), gate.Clave);
        }
    }

    [Fact]
    public void Puede_es_la_regla_del_menu()
    {
        Assert.True(PermisoMenu.Puede(true, new HashSet<string>(), "cfg-roles"));          // admin: bypass
        Assert.False(PermisoMenu.Puede(false, null, "cfg-roles"));                         // H-HB-1: null = sin permisos
        Assert.False(PermisoMenu.Puede(false, new HashSet<string>(), "cfg-roles"));        // rol vacio
        Assert.True(PermisoMenu.Puede(false, new HashSet<string> { "cfg-roles" }, "cfg-roles"));
        Assert.False(PermisoMenu.Puede(false, new HashSet<string> { "pacientes" }, "cfg-roles"));
        Assert.Equal("cfg-roles", PermisoMenu.ClaveDelCatalogo("cfg-roles?x=1"));
        Assert.Equal("catalogo.rx", PermisoMenu.ClaveDelCatalogo("/catalogo/rx-imagenologia"));
        Assert.Null(PermisoMenu.ClaveDelCatalogo("/catalogo/no-existe"));
    }

    [Fact]
    public void H_HB_1_Perms_sin_claim_o_vacio_es_conjunto_vacio()
    {
        static System.Security.Claims.ClaimsPrincipal U(params (string T, string V)[] c) =>
            new(new System.Security.Claims.ClaimsIdentity(c.Select(x => new System.Security.Claims.Claim(x.T, x.V)), "t"));

        Assert.Empty(PermisoMenu.Perms(U(("tenant_role", "Advisor"))));
        Assert.Empty(PermisoMenu.Perms(U(("tenant_role", "Advisor"), ("perms", ""))));
        Assert.False(PermisoMenu.Puede(U(("tenant_role", "Advisor")), "pacientes"));
        Assert.False(PermisoMenu.Puede(U(("tenant_role", "Advisor"), ("perms", "")), "pacientes"));
        Assert.True(PermisoMenu.Puede(U(("tenant_role", "Owner")), "pacientes"));
        Assert.True(PermisoMenu.Puede(U(("tenant_role", "Advisor"), ("rol_nombre", "Administrador")), "pacientes"));
        Assert.True(PermisoMenu.Puede(U(("platform_role", "SuperAdmin")), "pacientes"));
        Assert.True(PermisoMenu.Puede(U(("tenant_role", "Advisor"), ("perms", "pacientes, ordenes")), "ordenes"));
    }

    [Theory]
    [InlineData("")]     // rol con cero permisos (el login emite el claim vacio)
    [InlineData(null)]   // cookie sin claim (sesion anterior al hotfix)
    public async Task H_HB_1_rol_vacio_o_cookie_sin_claim_no_ve_menu_ni_abre_paginas(string? perms)
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var cliente = fx.Cliente(tenantId, suc, perms);

        var roles = await (await cliente.GetAsync("/cfg-roles")).Content.ReadAsStringAsync();
        var perfil = await (await cliente.GetAsync("/mi-perfil")).Content.ReadAsStringAsync();
        var admision = await cliente.GetAsync("/admision");

        Assert.Contains(Aviso, roles, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"cfg-roles\"", perfil, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"cfg-usuarios\"", perfil, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"admision\"", perfil, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, admision.StatusCode);
        Assert.EndsWith("/mi-perfil", admision.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task H_HB_1_owner_sin_claim_ve_todo_y_rol_con_un_permiso_solo_ese()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var owner = fx.Cliente(tenantId, suc, null, tenantRole: "Owner");
        var uno = fx.Cliente(tenantId, suc, "cfg-roles");

        var ownerRoles = await (await owner.GetAsync("/cfg-roles")).Content.ReadAsStringAsync();
        var ownerUsuarios = await (await owner.GetAsync("/cfg-usuarios")).Content.ReadAsStringAsync();
        var unoRoles = await (await uno.GetAsync("/cfg-roles")).Content.ReadAsStringAsync();
        var unoUsuarios = await (await uno.GetAsync("/cfg-usuarios")).Content.ReadAsStringAsync();

        Assert.DoesNotContain(Aviso, ownerRoles, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, ownerUsuarios, StringComparison.Ordinal);
        Assert.Contains("href=\"cfg-roles\"", ownerRoles, StringComparison.Ordinal);
        Assert.Contains("href=\"cfg-usuarios\"", ownerRoles, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, unoRoles, StringComparison.Ordinal);
        Assert.Contains("href=\"cfg-roles\"", unoRoles, StringComparison.Ordinal);
        Assert.DoesNotContain("href=\"cfg-usuarios\"", unoRoles, StringComparison.Ordinal);
        Assert.Contains(Aviso, unoUsuarios, StringComparison.Ordinal);
        Assert.Contains("(cfg-usuarios)", unoUsuarios, StringComparison.Ordinal);
    }

    [Fact]
    public async Task H_HB_1_el_login_emite_siempre_el_claim_perms()
    {
        var (tenantId, _) = await fx.NuevoTenantAsync();
        var vacio = new Rol { TenantId = tenantId, Nombre = "Rol vacio" };
        var uno = new Rol { TenantId = tenantId, Nombre = "Rol uno" };
        await using (var c = fx.NewContext())
        {
            c.Roles.AddRange(vacio, uno);
            c.RolPermisos.Add(new RolPermiso { TenantId = tenantId, RolId = uno.Id, Modulo = "pacientes", Ver = true });
            c.RolPermisos.Add(new RolPermiso { TenantId = tenantId, RolId = uno.Id, Modulo = "ordenes", Ver = false });
            await c.SaveChangesAsync();
        }

        await using var db = fx.NewContext();
        async Task<List<System.Security.Claims.Claim>> Claims(Guid? rolId)
        {
            var l = new List<System.Security.Claims.Claim>();
            await Visal.SuperAdmin.Auth.ClaimsDeRol.AgregarAsync(db, l, rolId);
            return l;
        }

        var sinRol = await Claims(null);
        var conVacio = await Claims(vacio.Id);
        var conUno = await Claims(uno.Id);

        Assert.Equal("", Assert.Single(sinRol, c => c.Type == "perms").Value);
        Assert.DoesNotContain(sinRol, c => c.Type == "rol_id");
        Assert.Equal("", Assert.Single(conVacio, c => c.Type == "perms").Value);
        Assert.Equal("Rol vacio", Assert.Single(conVacio, c => c.Type == "rol_nombre").Value);
        Assert.Equal("pacientes", Assert.Single(conUno, c => c.Type == "perms").Value);
        Assert.Equal(uno.Id.ToString(), Assert.Single(conUno, c => c.Type == "rol_id").Value);
    }

    [Fact]
    public async Task Cfg_roles_sin_permiso_pinta_el_aviso_y_con_permiso_no()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var sin = await (await fx.Cliente(tenantId, suc, "pacientes").GetAsync("/cfg-roles")).Content.ReadAsStringAsync();
        var con = await (await fx.Cliente(tenantId, suc, "cfg-roles").GetAsync("/cfg-roles")).Content.ReadAsStringAsync();
        var owner = await (await fx.Cliente(tenantId, suc, "pacientes", tenantRole: "Owner").GetAsync("/cfg-roles")).Content.ReadAsStringAsync();

        Assert.Contains(Aviso, sin, StringComparison.Ordinal);
        Assert.Contains("(cfg-roles)", sin, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, con, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, owner, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Admision_sin_pacientes_redirige_a_mi_perfil_y_mi_perfil_no_tiene_gate()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var cliente = fx.Cliente(tenantId, suc, "capacitaciones");

        var r = await cliente.GetAsync("/admision");
        var perfil = await cliente.GetAsync("/mi-perfil");
        var con = await fx.Cliente(tenantId, suc, "pacientes").GetAsync("/admision");

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.EndsWith("/mi-perfil", r.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, perfil.StatusCode);
        Assert.Equal(HttpStatusCode.OK, con.StatusCode);
        Assert.DoesNotContain(Aviso, await con.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>IMP-134: el menu reducido del profesional suma Urgencias y Hospitalizacion solo con permiso del rol y el modulo
    /// encendido. Entornos: "urgencias" (como PROD), "hospitalizacion" y "apagado".</summary>
    [Theory]
    [InlineData("urgencias", "urgencias,hospitalizacion", true, false)]
    [InlineData("urgencias", "pacientes,hospitalizacion", false, false)]
    [InlineData("urgencias", "pacientes", false, false)]
    [InlineData("urgencias", null, false, false)]
    [InlineData("hospitalizacion", "urgencias,hospitalizacion", false, true)]
    [InlineData("hospitalizacion", "pacientes", false, false)]
    [InlineData("apagado", "urgencias,hospitalizacion", false, false)]
    public async Task IMP_134_menu_del_profesional(string entorno, string? perms, bool urgencias, bool hospitalizacion)
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var prof = Guid.CreateVersion7();
        var cliente = entorno switch
        {
            "hospitalizacion" => fx.ClienteSoloHospitalizacion(tenantId, suc, perms!, prof),
            "apagado" => fx.ClienteUrgenciasApagado(tenantId, suc, perms!, prof),
            _ => fx.Cliente(tenantId, suc, perms, profesionalId: prof),
        };

        var html = await (await cliente.GetAsync("/mi-perfil")).Content.ReadAsStringAsync();

        Assert.Contains("href=\"atencion\"", html, StringComparison.Ordinal);
        Assert.Equal(urgencias, html.Contains("href=\"urgencias\"", StringComparison.Ordinal));
        Assert.Equal(hospitalizacion, html.Contains("href=\"hospitalizacion\"", StringComparison.Ordinal));
        // Nada mas del menu completo, aunque el rol tenga el permiso.
        Assert.DoesNotContain("href=\"admision\"", html, StringComparison.Ordinal);
    }

    /// <summary>Capa 9 ola 5 (IMP-136): la cola de limpieza entra solo con hospitalizacion.limpieza, sin el permiso del mapa,
    /// y sale del menu con el modulo apagado.</summary>
    [Theory]
    [InlineData("hospitalizacion", "hospitalizacion.limpieza", true)]
    [InlineData("hospitalizacion", "hospitalizacion", false)]
    [InlineData("urgencias", "hospitalizacion.limpieza", false)]
    public async Task Limpieza_de_camas_entra_solo_con_su_permiso_y_el_modulo_encendido(string entorno, string perms, bool entra)
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var cliente = entorno == "hospitalizacion" ? fx.ClienteSoloHospitalizacion(tenantId, suc, perms) : fx.Cliente(tenantId, suc, perms);

        var html = await (await cliente.GetAsync("/hospitalizacion/limpieza")).Content.ReadAsStringAsync();
        var menu = await (await cliente.GetAsync("/mi-perfil")).Content.ReadAsStringAsync();

        Assert.Equal(entra, !html.Contains(Aviso, StringComparison.Ordinal) && !html.Contains("modulo-no-habilitado", StringComparison.Ordinal));
        Assert.Equal(entra, menu.Contains("href=\"hospitalizacion/limpieza\"", StringComparison.Ordinal));
        // Con solo la cola no aparece el mapa de camas.
        Assert.DoesNotContain("href=\"hospitalizacion\"", entra ? menu : "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Admision_sin_pacientes_con_profesional_id_redirige_a_atencion()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var prof = await fx.Cliente(tenantId, suc, "profesionales", profesionalId: Guid.CreateVersion7()).GetAsync("/admision");
        var profConPacientes = await fx.Cliente(tenantId, suc, "pacientes,profesionales", profesionalId: Guid.CreateVersion7()).GetAsync("/admision");

        Assert.Equal(HttpStatusCode.Redirect, prof.StatusCode);
        Assert.EndsWith("/atencion", prof.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, profConPacientes.StatusCode);
        Assert.DoesNotContain(Aviso, await profConPacientes.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Catalogo_por_slug_usa_la_clave_del_menu_y_exige_sesion()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var sinSesion = await fx.SinSesion().GetAsync("/catalogo/laboratorios");
        var sin = await (await fx.Cliente(tenantId, suc, "catalogo.rx").GetAsync("/catalogo/laboratorios")).Content.ReadAsStringAsync();
        var con = await (await fx.Cliente(tenantId, suc, "catalogo.laboratorios").GetAsync("/catalogo/laboratorios")).Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Redirect, sinSesion.StatusCode);
        Assert.Contains("/login", sinSesion.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Contains(Aviso, sin, StringComparison.Ordinal);
        Assert.Contains("(catalogo.laboratorios)", sin, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, con, StringComparison.Ordinal);
    }

    [Fact]
    public async Task B2_si_la_auditoria_falla_no_se_guarda_ninguna_fila_del_rol()
    {
        var (tenantId, _) = await fx.NuevoTenantAsync();
        var rol = new Rol { TenantId = tenantId, Nombre = "Rol B2" };
        await using (var c = fx.NewContext())
        {
            c.Roles.Add(rol);
            c.RolPermisos.Add(new RolPermiso { TenantId = tenantId, RolId = rol.Id, Modulo = "pacientes", Ver = true });
            await c.SaveChangesAsync();
        }

        // La fila de auditoria sale con un jsonb invalido: Postgres rechaza el INSERT y la transaccion de SaveChanges se revierte.
        var svc = new RolService(new FabricaConAuditoriaRota(fx, tenantId), new Tenant1(tenantId), new UrgenciasFeature(true));
        await Assert.ThrowsAnyAsync<Exception>(() => svc.SavePermisosAsync(rol.Id,
            [new PermisoDto("ordenes", true, false, false, false)], Guid.NewGuid(), puedeGestionar: true));

        await using var v = fx.NewContext();
        Assert.Equal(["pacientes"], await v.RolPermisos.IgnoreQueryFilters().AsNoTracking().Where(p => p.RolId == rol.Id).Select(p => p.Modulo).ToListAsync());
        Assert.False(await v.SuperAdminAuditLogs.AsNoTracking().AnyAsync(a => a.EntityId == rol.Id));

        // Control: con la auditoria sana el mismo guardado entra completo (filas + 1 auditoria).
        await new RolService(new FabricaConAuditoriaRota(fx, tenantId, romper: false), new Tenant1(tenantId), new UrgenciasFeature(true))
            .SavePermisosAsync(rol.Id, [new PermisoDto("ordenes", true, false, false, false)], Guid.NewGuid(), puedeGestionar: true);
        Assert.Equal(["ordenes"], await v.RolPermisos.IgnoreQueryFilters().AsNoTracking().Where(p => p.RolId == rol.Id).Select(p => p.Modulo).ToListAsync());
        Assert.Equal(1, await v.SuperAdminAuditLogs.AsNoTracking().CountAsync(a => a.EntityId == rol.Id && a.ActionName == RolService.AccionGuardarPermisos));
    }

    private sealed class Tenant1(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId => tenantId;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }

    private sealed class FabricaConAuditoriaRota(SuperAdminFactory fx, Guid tenantId, bool romper = true) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create()
        {
            using var baseCtx = fx.NewContext();
            var b = new DbContextOptionsBuilder<VisalDbContext>()
                .UseNpgsql(baseCtx.Database.GetConnectionString())
                .UseSnakeCaseNamingConvention();
            if (romper) { b.AddInterceptors(new RomperAuditoria()); }
            return new VisalDbContext(b.Options, new Tenant1(tenantId));
        }
    }

    private sealed class RomperAuditoria : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            foreach (EntityEntry<SuperAdminAuditLog> e in eventData.Context!.ChangeTracker.Entries<SuperAdminAuditLog>())
            {
                e.Entity.PreviousValue = "esto no es json";
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
