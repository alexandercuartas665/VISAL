using Microsoft.Extensions.Caching.Memory;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Application.Tests.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 2 (doc 5): politica por sede, aprobacion de formatos, habilitar la sede y versiones de la lista de egreso.</summary>
public class HospitalizacionPolicyServiceTests
{
    private const string Items = """[{"clave":"epicrisis","etiqueta":"Epicrisis cerrada","obligatorio":true,"automatico":"EpicrisisDocumentoId"}]""";
    private const string Acta = "/uploads/gobierno-clinico/acta.pdf";

    private static UrgenciasConfigTestKit Kit(Guid? tenantId = null, string? db = null, IMemoryCache? cache = null) =>
        new(tenantId ?? UrgenciasConfigTestKit.TenantA, db ?? Guid.NewGuid().ToString(), Guid.NewGuid(), cache);

    private static HospitalizacionPolicyService Svc(UrgenciasConfigTestKit k) => k.Hospitalizacion;

    private static Guid Form(UrgenciasConfigTestKit k, string tipo, bool activo = true)
    {
        using var db = k.Nuevo();
        var f = new FormDefinition { TenantId = k.Tenant.TenantId!.Value, Codigo = tipo, Nombre = tipo, Tipo = tipo, Version = "1", Activo = activo };
        db.FormDefinitions.Add(f);
        db.SaveChanges();
        return f.Id;
    }

    private static void Cama(UrgenciasConfigTestKit k, Guid sede)
    {
        using var db = k.Nuevo();
        // Como en la base real: la sede solo esta en la raiz y la cama cuelga de habitacion y unidad.
        var t = k.Tenant.TenantId!.Value;
        var raiz = new Location { TenantId = t, SucursalId = sede, Nivel = LocationNivel.Sede, Nombre = "Sede" };
        var unidad = new Location { TenantId = t, ParentId = raiz.Id, Nivel = LocationNivel.Unidad, Servicio = LocationServicio.Hospitalizacion, Nombre = "Piso 1" };
        var hab = new Location { TenantId = t, ParentId = unidad.Id, Nivel = LocationNivel.Habitacion, Nombre = "101" };
        db.Locations.AddRange(raiz, unidad, hab, new Location { TenantId = t, ParentId = hab.Id, Nivel = LocationNivel.Cama, Codigo = "C1", Nombre = "Cama 1" });
        db.SaveChanges();
    }

    /// <summary>El usuario del kit aprueba los tres ambitos en todas las sedes.</summary>
    private static void Aprobador(UrgenciasConfigTestKit k)
    {
        var tu = k.TenantUser();
        foreach (var a in new[] { AmbitosAprobacion.HospitalizacionPolicy, AmbitosAprobacion.HospitalizacionChecklistEgreso, AmbitosAprobacion.FormularioClinico })
            k.Aprobador(tu, a, null);
    }

    private static Task<EgresoChecklistVersionDto> ListaAsync(UrgenciasConfigTestKit k, Guid? sede, string? servicio = null) =>
        Svc(k).CrearChecklistVersionAsync(new CrearChecklistVersionCmd(null, sede, servicio, "Lista de egreso", Items, null));

    /// <summary>Politica de la sede lista para habilitar.</summary>
    private static async Task<(Guid Politica, Guid Lista, Guid Plan)> TodoAprobadoAsync(UrgenciasConfigTestKit k, Guid sede)
    {
        Aprobador(k);
        Cama(k, sede);
        var (plan, epicrisis) = (Form(k, "PLAN_CUIDADO"), Form(k, "EPICRISIS"));
        var p = await Svc(k).SaveAsync(HospitalizacionPolicyDto.Defaults(sede));
        await Svc(k).AprobarAsync(p.Id, Acta);
        await Svc(k).AprobarFormatoAsync(p.Id, plan, Acta);
        await Svc(k).AprobarFormatoAsync(p.Id, epicrisis, Acta);
        var lista = await ListaAsync(k, sede);
        await Svc(k).AprobarChecklistAsync(lista.Id, Acta);
        await Svc(k).ActivarChecklistAsync(lista.Id);
        return (p.Id, lista.Id, plan);
    }

    [Fact]
    public void El_dto_tiene_todas_las_columnas_editables_de_la_politica()
    {
        string[] noEditables = ["Id", "TenantId", "CreatedAt", "CreatedBy", "UpdatedAt", "UpdatedBy", "SucursalId", "Sucursal", "Estado", "AprobadoPorUsuarioId",
            "AprobadoEn", "EvidenciaAprobacionUrl", "EsSeed", "HabilitadoProduccion", "FormatosAprobadosJson"];
        Assert.Equal(typeof(HospitalizacionPolicy).GetProperties().Select(p => p.Name).Except(noEditables).Order(), HospitalizacionPolicyDto.CamposEditables.Order());
    }

    [Fact]
    public async Task Resuelve_sede_tenant_y_valores_por_defecto_y_el_cambio_invalida_la_cache()
    {
        var k = Kit();
        var (a, b) = (k.Sucursal("A"), k.Sucursal("B"));
        Assert.Equal(HospitalizacionPolicyOrigen.Defaults, (await Svc(k).GetAsync(a)).Origen);

        await Svc(k).SaveAsync(HospitalizacionPolicyDto.Defaults() with { HorasEpicrisisVencida = 30 });
        Assert.Equal((HospitalizacionPolicyOrigen.Tenant, 30), ((await Svc(k).GetAsync(a)).Origen, (await Svc(k).GetAsync(a)).HorasEpicrisisVencida));

        await Svc(k).SaveAsync(await Svc(k).GetAsync(a) with { SucursalId = a, HorasEpicrisisVencida = 12 });
        Assert.Equal((HospitalizacionPolicyOrigen.Sede, 12), ((await Svc(k).GetAsync(a)).Origen, (await Svc(k).GetAsync(a)).HorasEpicrisisVencida));
        Assert.Equal(30, (await Svc(k).GetAsync(b)).HorasEpicrisisVencida);
        Assert.Equal(2, (await Svc(k).ListarAsync()).Count);
    }

    [Fact]
    public async Task Aprobar_y_habilitar_se_ven_en_la_siguiente_lectura()
    {
        var k = Kit();
        var sede = k.Sucursal();
        var (p, _, _) = await TodoAprobadoAsync(k, sede);
        Assert.Equal(ProtocoloEstado.Aprobado, (await Svc(k).GetAsync(sede)).Estado);   // queda en cache

        await Svc(k).HabilitarProduccionAsync(p, true, true);
        Assert.True((await Svc(k).GetAsync(sede)).HabilitadoProduccion);
        await Svc(k).HabilitarProduccionAsync(p, false, true);
        Assert.False((await Svc(k).GetAsync(sede)).HabilitadoProduccion);

        await Svc(k).SaveAsync(await Svc(k).GetAsync(sede) with { HorasEpicrisisVencida = 9 });
        Assert.Equal(ProtocoloEstado.Borrador, (await Svc(k).GetAsync(sede)).Estado);
        await Svc(k).AprobarAsync(p, Acta);
        Assert.Equal(ProtocoloEstado.Aprobado, (await Svc(k).GetAsync(sede)).Estado);
    }

    [Fact]
    public async Task Editar_lo_leido_no_toca_la_cache()
    {
        var k = Kit();
        (await Svc(k).GetDelTenantAsync()).HorasEpicrisisVencida = 99;
        Assert.Equal(24, (await Svc(k).GetDelTenantAsync()).HorasEpicrisisVencida);
    }

    [Fact]
    public async Task Un_cambio_devuelve_la_politica_aprobada_a_borrador_y_guardar_igual_no()
    {
        var k = Kit();
        Aprobador(k);
        var p = await Svc(k).SaveAsync(HospitalizacionPolicyDto.Defaults() with { TurnosJson = """[{"nombre":"Dia","inicio":"07:00"}]""" });
        var aprobada = await Svc(k).AprobarAsync(p.Id, Acta);
        Assert.Equal((ProtocoloEstado.Aprobado, Acta), (aprobada.Estado, aprobada.EvidenciaAprobacionUrl));

        // jsonb devuelve las claves en otro orden: no es un cambio.
        Assert.Equal(ProtocoloEstado.Aprobado, (await Svc(k).SaveAsync(aprobada with { TurnosJson = """[{ "inicio": "07:00", "nombre": "Dia" }]""" })).Estado);

        var cambiada = await Svc(k).SaveAsync(aprobada with { ReservaCohorteHoras = 8 });
        Assert.Equal((ProtocoloEstado.Borrador, null, 8), (cambiada.Estado, cambiada.AprobadoEn, cambiada.ReservaCohorteHoras));
        Assert.Equal(1, k.Auditorias("gobierno_clinico.aprobar", p.Id));
        Assert.Equal(2, k.Auditorias("hospitalizacion.policy.guardar", p.Id));
    }

    [Fact]
    public async Task Sin_ser_aprobador_clinico_no_se_aprueba_nada()
    {
        var k = Kit();
        k.TenantUser();
        var p = await Svc(k).SaveAsync(HospitalizacionPolicyDto.Defaults());
        var lista = await ListaAsync(k, null);
        var form = Form(k, "EPICRISIS");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).AprobarAsync(p.Id, Acta));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).AprobarChecklistAsync(lista.Id, Acta));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).AprobarFormatoAsync(p.Id, form, Acta));
        Assert.Equal(0, k.Auditorias("gobierno_clinico.aprobar"));
    }

    [Fact]
    public async Task Guardar_rechaza_valores_invalidos_y_roles_de_otro_tenant()
    {
        var k = Kit();
        var d = HospitalizacionPolicyDto.Defaults();
        foreach (var malo in new[]
        {
            d with { TrasladoSinRecibirMin = 0 },
            d with { RolCalidadId = Guid.NewGuid() },
            d with { SucursalId = Guid.NewGuid() },
            d with { LimpiezaChecklistJson = """{"Terminal":[{"clave":"a","etiqueta":"A","obligatorio":true},{"clave":"a","etiqueta":"B","obligatorio":true}]}""" },
        })
            await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).SaveAsync(malo));
        Assert.Empty(await Svc(k).ListarAsync());
    }

    [Fact]
    public async Task Habilitar_la_sede_exige_permiso_y_todo_aprobado()
    {
        var k = Kit();
        var sede = k.Sucursal();
        var (p, _, plan) = await TodoAprobadoAsync(k, sede);

        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).HabilitarProduccionAsync(p, true, tienePermiso: false));
        Assert.True((await Svc(k).HabilitarProduccionAsync(p, true, true)).HabilitadoProduccion);
        Assert.Equal(1, k.Auditorias("hospitalizacion.policy.habilitar_sede", p));

        // Habilitada no se edita.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Svc(k).SaveAsync(await Svc(k).GetAsync(sede) with { HorasEpicrisisVencida = 1 }));
        Assert.Equal(HospitalizacionPolicyService.MsgHabilitada, ex.Message);

        // Un formato editado sin cambiar la version pierde la aprobacion.
        await Svc(k).HabilitarProduccionAsync(p, false, true);
        using (var db = k.Nuevo())
        {
            db.FormDefinitions.Single(f => f.Id == plan).SchemaJson = "{\"children\":[{}]}";
            db.SaveChanges();
        }
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).HabilitarProduccionAsync(p, true, true));
        Assert.Contains("formatos", ex.Message);
        var f = (await Svc(k).ListarFormatosAsync(p)).Single(x => x.Tipo == "PLAN_CUIDADO");
        Assert.True(f.Aprobado is not null && !f.Vigente);
        await Svc(k).AprobarFormatoAsync(p, plan, Acta);
        Assert.True((await Svc(k).HabilitarProduccionAsync(p, true, true)).HabilitadoProduccion);
    }

    [Fact]
    public async Task No_se_habilita_sin_camas_ni_con_una_lista_sin_aprobar_que_la_sede_usaria()
    {
        var k = Kit();
        var sede = k.Sucursal();
        var (p, _, _) = await TodoAprobadoAsync(k, sede);
        var cirugia = await ListaAsync(k, sede, "Cirugia");
        await Svc(k).ActivarChecklistAsync(cirugia.Id);   // en pruebas se puede activar sin aprobar

        Assert.Equal(HospitalizacionPolicyService.MsgListaSinAprobar,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).HabilitarProduccionAsync(p, true, true))).Message);
        await Svc(k).RetirarChecklistAsync(cirugia.Id, "Sin aprobar");
        using (var db = k.Nuevo()) { db.Locations.Single(l => l.Nivel == LocationNivel.Cama).Activo = false; db.SaveChanges(); }
        Cama(k, k.Sucursal("Otra sede"));   // las camas de otra sede no cuentan
        Assert.Equal(HospitalizacionPolicyService.MsgSinCamas,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).HabilitarProduccionAsync(p, true, true))).Message);
    }

    [Fact]
    public async Task La_lista_de_una_sola_sede_no_habilita_la_politica_del_tenant()
    {
        var k = Kit();
        var sede = k.Sucursal();
        await TodoAprobadoAsync(k, sede);
        var p = await Svc(k).SaveAsync(HospitalizacionPolicyDto.Defaults());
        await Svc(k).AprobarAsync(p.Id, Acta);
        foreach (var f in await Svc(k).ListarFormatosAsync(p.Id)) await Svc(k).AprobarFormatoAsync(p.Id, f.FormDefinitionId, Acta);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).HabilitarProduccionAsync(p.Id, true, true));
        Assert.Contains("lista de egreso", ex.Message);
    }

    [Fact]
    public async Task Con_la_sede_habilitada_la_lista_no_se_activa_sin_aprobar_ni_se_retira_la_ultima()
    {
        var k = Kit();
        var sede = k.Sucursal();
        var (p, lista, _) = await TodoAprobadoAsync(k, sede);
        await Svc(k).HabilitarProduccionAsync(p, true, true);

        var v2 = await Svc(k).CrearChecklistVersionAsync(new(lista, sede, null, "Lista v2", null, null));
        Assert.Equal((2, ProtocoloEstado.Borrador), (v2.Version, v2.Estado));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).ActivarChecklistAsync(v2.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).RetirarChecklistAsync(lista, "Prueba"));

        await Svc(k).AprobarChecklistAsync(v2.Id, Acta);
        Assert.Equal(ProtocoloEstado.Activo, (await Svc(k).ActivarChecklistAsync(v2.Id)).Estado);
        Assert.Equal(ProtocoloEstado.Retirado, (await Svc(k).ListarChecklistVersionesAsync(sede)).Single(v => v.Id == lista).Estado);
    }

    [Fact]
    public async Task Solo_se_edita_un_borrador_sin_egresos_y_con_claves_unicas()
    {
        var k = Kit();
        var v = await ListaAsync(k, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).ActualizarChecklistBorradorAsync(v.Id, "X",
            """[{"clave":"a","etiqueta":"A","obligatorio":true},{"clave":"a","etiqueta":"B","obligatorio":true}]""", null));
        Assert.Equal("Nueva", (await Svc(k).ActualizarChecklistBorradorAsync(v.Id, " Nueva ", Items, null)).Nombre);

        await Svc(k).ActivarChecklistAsync(v.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(k).ActualizarChecklistBorradorAsync(v.Id, "Otra", Items, null));
    }

    [Fact]
    public async Task La_lista_se_resuelve_por_sede_y_servicio_luego_sede_luego_tenant()
    {
        var k = Kit();
        var (a, b) = (k.Sucursal("A"), k.Sucursal("B"));
        Assert.Null(await Svc(k).ResolverChecklistActivoAsync(a, "Cirugia"));

        async Task<Guid> ActivaAsync(Guid? sede, string? servicio) => (await Svc(k).ActivarChecklistAsync((await ListaAsync(k, sede, servicio)).Id)).Id;
        var tenant = await ActivaAsync(null, null);
        var tenantCirugia = await ActivaAsync(null, "Cirugia");
        var sede = await ActivaAsync(a, null);
        var sedeCirugia = await ActivaAsync(a, "Cirugia");

        async Task<Guid?> Resuelta(Guid s, string? servicio) => (await Svc(k).ResolverChecklistActivoAsync(s, servicio))?.Id;
        Assert.Equal(sedeCirugia, await Resuelta(a, " cirugia "));
        Assert.Equal(sede, await Resuelta(a, "Medicina interna"));
        Assert.Equal(tenantCirugia, await Resuelta(b, "Cirugia"));
        Assert.Equal(tenant, await Resuelta(b, null));
    }

    [Fact]
    public async Task Otro_tenant_no_ve_ni_toca_la_configuracion()
    {
        var bd = Guid.NewGuid().ToString();
        var cache = new MemoryCache(new MemoryCacheOptions());
        var a = Kit(db: bd, cache: cache);
        var b = Kit(UrgenciasConfigTestKit.TenantB, bd, cache);
        var p = await Svc(a).SaveAsync(HospitalizacionPolicyDto.Defaults() with { HorasEpicrisisVencida = 12 });
        var v = await ListaAsync(a, null);
        await Svc(a).GetDelTenantAsync();

        Assert.Equal(HospitalizacionPolicyOrigen.Defaults, (await Svc(b).GetDelTenantAsync()).Origen);
        Assert.Empty(await Svc(b).ListarChecklistVersionesAsync(null));
        await Svc(a).ActivarChecklistAsync(v.Id);
        var sedeA = a.Sucursal();
        Assert.NotNull(await Svc(a).ResolverChecklistActivoAsync(sedeA, null));
        Assert.Null(await Svc(b).ResolverChecklistActivoAsync(sedeA, null));
        Assert.Equal(HospitalizacionPolicyOrigen.Defaults, (await Svc(b).GetAsync(sedeA)).Origen);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(b).HabilitarProduccionAsync(p.Id, true, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(b).ActivarChecklistAsync(v.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(b).SaveAsync(HospitalizacionPolicyDto.Defaults(a.Sucursal())));
    }

    [Theory]
    [InlineData("cfg-hospitalizacion", "", true, false)]
    [InlineData("hospitalizacion.policy_aprobar", "", false, true)]
    [InlineData("", "Admin", true, false)]   // el administrador configura, pero no aprueba sin el permiso explicito
    [InlineData("cfg-urgencias", "", false, false)]
    public void Configurar_y_aprobar_son_permisos_distintos(string perms, string rol, bool configura, bool aprueba)
    {
        var p = HospitalizacionPermisos.Desde(new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
            [new("perms", perms), new("tenant_role", rol)], "test")));
        Assert.Equal((configura, aprueba), (p.Configurar, p.PolicyAprobar));
    }
}
