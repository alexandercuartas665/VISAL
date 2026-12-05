using Microsoft.EntityFrameworkCore;
using Visal.Application.GobiernoClinico;
using Visal.Application.Urgencias;
using Visal.Domain.Enums;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasConfigTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>Capa 8 Ola 2 (doc 5): politica por sede, cache, combinaciones prohibidas, aprobacion y catalogo de codigos.</summary>
public sealed class UrgenciasPolicyServiceTests
{
    private static Kit NuevoKit() => new(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());

    [Fact]
    public async Task Resolucion_sede_tenant_defaults()
    {
        var k = NuevoKit();
        var (s1, s2) = (k.Sucursal("S1"), k.Sucursal("S2"));
        var d = await k.Politicas.GetAsync(s1);
        Assert.Equal(UrgenciasPolicyOrigen.Defaults, d.Origen);
        Assert.Equal(2, d.NivelCriticoMax);

        await k.PoliticaAsync(null, nivelCritico: 3);
        await k.PoliticaAsync(s2, nivelCritico: 1);
        var p1 = await new Kit(Kit.TenantA, "x-" + Guid.NewGuid(), Guid.NewGuid()).Politicas.GetAsync(s1); // otro store: defaults
        Assert.Equal(UrgenciasPolicyOrigen.Defaults, p1.Origen);

        var k2 = new Kit(Kit.TenantA, k.DbName, k.Tenant.UserId!.Value);   // mismo store, cache nueva
        Assert.Equal((UrgenciasPolicyOrigen.Tenant, 3), Par(await k2.Politicas.GetAsync(s1)));
        Assert.Equal((UrgenciasPolicyOrigen.Sede, 1), Par(await k2.Politicas.GetAsync(s2)));
        Assert.Equal(2, (await k2.Politicas.ListarAsync()).Count);
    }

    [Fact]
    public async Task Cache_por_sede_se_invalida_al_guardar_y_una_sede_no_afecta_a_otra()
    {
        var k = NuevoKit();
        var (s1, s2) = (k.Sucursal("S1"), k.Sucursal("S2"));
        await k.PoliticaAsync(null, nivelCritico: 3);
        Assert.Equal(3, (await k.Politicas.GetAsync(s1)).NivelCriticoMax); // queda en cache (hereda del tenant)
        Assert.Equal(3, (await k.Politicas.GetAsync(s2)).NivelCriticoMax);

        await k.PoliticaAsync(s2, nivelCritico: 1);                        // fila propia de S2
        Assert.Equal(3, (await k.Politicas.GetAsync(s1)).NivelCriticoMax);
        Assert.Equal(1, (await k.Politicas.GetAsync(s2)).NivelCriticoMax);

        await k.PoliticaAsync(null, nivelCritico: 4);                      // cambia el tenant: S1 (heredada) lo ve ya
        Assert.Equal(4, (await k.Politicas.GetAsync(s1)).NivelCriticoMax);
        Assert.Equal(1, (await k.Politicas.GetAsync(s2)).NivelCriticoMax);

        // Un cambio por fuera del servicio NO se ve mientras dure la cache (prueba de que la cache existe).
        using (var db = k.Nuevo())
        {
            (await db.UrgenciasPolicies.SingleAsync(p => p.SucursalId == null)).NivelCriticoMax = 5;
            await db.SaveChangesAsync();
        }
        Assert.Equal(4, (await k.Politicas.GetAsync(s1)).NivelCriticoMax);
    }

    [Fact]
    public async Task Combinaciones_prohibidas_y_produccion_sin_aprobar_se_rechazan()
    {
        var k = NuevoKit();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.PoliticaAsync(null, permitirNoAprobado: true, produccion: true));
        Assert.Contains("no aprobados", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.PoliticaAsync(null, produccion: true)); // Borrador + produccion
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults() with { KpiUmbralesJson = "{\"x\":5}" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults() with { EscalarAlertaARolId = Guid.NewGuid() }));
        using var db = k.Nuevo();
        Assert.Equal(0, await db.UrgenciasPolicies.CountAsync());
    }

    [Fact]
    public async Task Estado_y_aprobacion_no_salen_del_dto_y_un_cambio_a_una_aprobada_pide_nueva_aprobacion()
    {
        var k = NuevoKit();
        var tu = k.TenantUser();
        k.Aprobador(tu, AmbitosAprobacion.UrgenciasPolicy, null);
        var p = await k.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults() with { Estado = ProtocoloEstado.Aprobado, AprobadoPorUsuarioId = Guid.NewGuid() });
        Assert.Equal(ProtocoloEstado.Borrador, p.Estado);
        Assert.Null(p.AprobadoPorUsuarioId);

        var aprobada = await k.Politicas.AprobarAsync(p.Id, "/uploads/acta-politica.pdf");
        Assert.Equal(ProtocoloEstado.Aprobado, aprobada.Estado);
        Assert.Equal(tu, aprobada.AprobadoPorUsuarioId);

        // Guardar sin cambios no toca la aprobacion; cualquier cambio la devuelve a Borrador.
        var igual = await k.Politicas.SaveAsync(aprobada);
        Assert.Equal(ProtocoloEstado.Aprobado, igual.Estado);                  // sin cambios: nada que aprobar
        var cambio = await k.Politicas.SaveAsync(aprobada with { NivelCriticoMax = 3 });
        Assert.Equal(ProtocoloEstado.Borrador, cambio.Estado);                 // cambio: vuelve a Borrador
        Assert.Null(cambio.AprobadoPorUsuarioId);
        Assert.Equal(2, k.Auditorias("urgencias.policy.guardar"));
        Assert.Equal(1, k.Auditorias("gobierno_clinico.aprobar", p.Id));
    }

    [Fact]
    public async Task Umbrales_de_saturacion_fuera_de_orden_no_se_guardan()
    {
        var k = NuevoKit();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults() with
        {
            SaturacionAmarillaPct = 90, SaturacionRojaPct = 85, SaturacionNegraPct = 95,
        }));
        Assert.Contains("umbrales de saturacion", ex.Message);
        using var db = k.Nuevo();
        Assert.Equal(0, await db.UrgenciasPolicies.CountAsync());
    }

    /// <summary>Ajuste 2C: guardar con produccion suma el error del protocolo solo cuando la sede no tiene uno Activo aprobado.</summary>
    [Fact]
    public async Task Guardar_con_produccion_exige_protocolo_activo_aprobado_resoluble_para_la_sede()
    {
        var k = NuevoKit();
        var (s1, s2) = (k.Sucursal("S1"), k.Sucursal("S2"));
        var form = k.FormTriaje();
        k.Version(form, s2, ProtocoloEstado.Activo, aprobado: true);                       // de OTRA sede
        k.Version(form, s1, ProtocoloEstado.Activo, codigo: "ESI");                        // Activo sin aprobar (piloto)
        var sin = await Assert.ThrowsAsync<InvalidOperationException>(() => k.PoliticaAsync(s1, produccion: true));
        Assert.Contains(UrgenciasPolicyService.ErrorProduccionSinProtocolo, sin.Message);

        k.Version(form, null, ProtocoloEstado.Activo, version: 2, aprobado: true);          // del tenant: resuelve para S1
        var con = await Assert.ThrowsAsync<InvalidOperationException>(() => k.PoliticaAsync(s1, produccion: true));
        Assert.DoesNotContain(UrgenciasPolicyService.ErrorProduccionSinProtocolo, con.Message);
        Assert.Contains("debe estar aprobada", con.Message);                                // sigue el validador (Borrador)
        using var db = k.Nuevo();
        Assert.Equal(0, await db.UrgenciasPolicies.CountAsync());
    }

    /// <summary>Ajuste 2C: aprobar una politica con produccion exige protocolo Activo aprobado (sede o tenant).</summary>
    [Fact]
    public async Task Aprobar_con_produccion_exige_protocolo_activo_aprobado_y_no_cambia_nada_si_falta()
    {
        var k = NuevoKit();
        var tu = k.TenantUser();
        var (s1, s2) = (k.Sucursal("S1"), k.Sucursal("S2"));
        k.Aprobador(tu, AmbitosAprobacion.UrgenciasPolicy, null);
        var form = k.FormTriaje();
        k.Version(form, s2, ProtocoloEstado.Activo, aprobado: true);
        k.Version(form, s1, ProtocoloEstado.Aprobado, codigo: "ESI", aprobado: true);      // aprobado pero no Activo
        var pS1 = k.PoliticaSembrada(s1, produccion: true);                                  // estado que el servicio no produce
        var pTenant = k.PoliticaSembrada(null, produccion: true);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Politicas.AprobarAsync(pS1, "/uploads/acta.pdf"));
        Assert.Equal(UrgenciasPolicyService.ErrorProduccionSinProtocolo, ex.Message);
        // La fila del tenant no se apoya en protocolos de una sede.
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Politicas.AprobarAsync(pTenant, "/uploads/acta.pdf"));
        using (var db = k.Nuevo())
        {
            Assert.All(await db.UrgenciasPolicies.ToListAsync(), p => Assert.Equal(ProtocoloEstado.Borrador, p.Estado));
        }
        Assert.Equal(0, k.Auditorias("gobierno_clinico.aprobar"));

        k.Version(form, s1, ProtocoloEstado.Activo, version: 2, aprobado: true);
        var aprobada = await k.Politicas.AprobarAsync(pS1, "/uploads/acta.pdf");
        Assert.Equal(ProtocoloEstado.Aprobado, aprobada.Estado);
        Assert.True(aprobada.HabilitadoProduccion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Politicas.AprobarAsync(pTenant, "/uploads/acta.pdf"));
    }

    [Fact]
    public async Task Catalogo_de_codigos_sin_delete_y_codigo_inmutable()
    {
        var k = NuevoKit();
        var nuevo = await k.Codigos.GuardarTipoAsync(new CodigoActivacionTipoDto(Guid.Empty, "Quemado", "Codigo quemado", "#ff0000", true, true, true, 8));
        Assert.False(nuevo.EsSeed); // EsSeed no sale del dto
        var dup = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Codigos.GuardarTipoAsync(new CodigoActivacionTipoDto(Guid.Empty, "quemado", "otro", null, true, false, true, 9)));
        Assert.Contains("Ya existe", dup.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Codigos.GuardarTipoAsync(new CodigoActivacionTipoDto(Guid.Empty, "con espacio", "x", null, true, false, true, 9)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Codigos.GuardarTipoAsync(nuevo with { Color = "rojo" }));
        var cambioClave = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Codigos.GuardarTipoAsync(nuevo with { Codigo = "Fuego" }));
        Assert.Contains("no se cambia", cambioClave.Message);

        var inactivo = await k.Codigos.GuardarTipoAsync(nuevo with { Activo = false, Nombre = "Codigo quemado (inactivo)" });
        Assert.False(inactivo.Activo);
        Assert.Empty(await k.Codigos.ListarTiposAsync(soloActivos: true));
        Assert.Single(await k.Codigos.ListarTiposAsync(soloActivos: false));
        Assert.Equal(2, k.Auditorias("urgencias.codigo_tipo.guardar", nuevo.Id));
    }

    private static (UrgenciasPolicyOrigen, int) Par(UrgenciasPolicyDto d) => (d.Origen, d.NivelCriticoMax);
}
