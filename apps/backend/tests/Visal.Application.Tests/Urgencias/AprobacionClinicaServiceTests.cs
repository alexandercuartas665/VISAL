using Microsoft.EntityFrameworkCore;
using Visal.Application.GobiernoClinico;
using Visal.Domain.Enums;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasConfigTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 2 (doc 5): gobierno de aprobacion clinica (ADR-001 seccion 3) y la traduccion PlatformUser -> TenantUser
/// en un solo sitio (A4 de nivel4).
/// </summary>
public sealed class AprobacionClinicaServiceTests
{
    private const string Ambito = AmbitosAprobacion.TriajeProtocolo;

    [Fact]
    public async Task Puede_aprobar_por_sede_exacta_y_por_todas_las_sedes()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var (s1, s2) = (k.Sucursal("S1"), k.Sucursal("S2"));
        var deSede = k.TenantUser(Guid.NewGuid());
        var deTodas = k.TenantUser(Guid.NewGuid());
        k.Aprobador(deSede, Ambito, s1);
        k.Aprobador(deTodas, Ambito, null);

        Assert.True(await k.Aprobacion.PuedeAprobarAsync(deSede, Ambito, s1));
        Assert.False(await k.Aprobacion.PuedeAprobarAsync(deSede, Ambito, s2));
        Assert.False(await k.Aprobacion.PuedeAprobarAsync(deSede, Ambito, null)); // version del tenant: solo aprobador de todas
        Assert.True(await k.Aprobacion.PuedeAprobarAsync(deTodas, Ambito, s2));
        Assert.True(await k.Aprobacion.PuedeAprobarAsync(deTodas, Ambito, null));
        Assert.False(await k.Aprobacion.PuedeAprobarAsync(deTodas, AmbitosAprobacion.UrgenciasPolicy, s1)); // otro ambito
    }

    [Fact]
    public async Task No_puede_aprobar_si_la_fila_o_el_usuario_estan_inactivos()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var filaInactiva = k.TenantUser(Guid.NewGuid());
        k.Aprobador(filaInactiva, Ambito, null, activo: false);
        var usuarioInactivo = k.TenantUser(Guid.NewGuid(), PlatformUserStatus.Suspended);
        k.Aprobador(usuarioInactivo, Ambito, null);

        Assert.False(await k.Aprobacion.PuedeAprobarAsync(filaInactiva, Ambito, null));
        Assert.False(await k.Aprobacion.PuedeAprobarAsync(usuarioInactivo, Ambito, null));
    }

    [Fact]
    public async Task Aprobar_escribe_el_TenantUser_del_usuario_actual_y_audita()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var tu = k.TenantUser();
        k.Aprobador(tu, Ambito, null);
        var v = k.Version(k.FormTriaje(), null, ProtocoloEstado.Borrador);

        await k.Aprobacion.AprobarAsync(Ambito, v, null, " /uploads/acta.pdf ");

        using var db = k.Nuevo();
        var fila = await db.ProtocolosTriajeVersion.SingleAsync(p => p.Id == v);
        Assert.Equal(ProtocoloEstado.Aprobado, fila.Estado);
        Assert.Equal(tu, fila.AprobadoPorUsuarioId);          // TenantUser.Id, no el PlatformUser del contexto
        Assert.NotEqual(k.Tenant.UserId, fila.AprobadoPorUsuarioId);
        Assert.Equal(Kit.Ahora, fila.AprobadoEn);
        Assert.Equal("/uploads/acta.pdf", fila.EvidenciaAprobacionUrl);
        Assert.Equal(1, k.Auditorias("gobierno_clinico.aprobar", v));
    }

    [Fact]
    public async Task Aprobar_sin_ser_aprobador_lanza_y_no_cambia_nada()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        k.TenantUser();
        var v = k.Version(k.FormTriaje(), null, ProtocoloEstado.Borrador);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Aprobacion.AprobarAsync(Ambito, v, null, null));
        Assert.Contains("no es aprobador clinico", ex.Message);
        using var db = k.Nuevo();
        Assert.Equal(ProtocoloEstado.Borrador, (await db.ProtocolosTriajeVersion.SingleAsync()).Estado);
        Assert.Equal(0, k.Auditorias("gobierno_clinico.aprobar"));
    }

    [Fact]
    public async Task Aprobar_sin_TenantUser_en_el_tenant_lanza()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var v = k.Version(k.FormTriaje(), null, ProtocoloEstado.Borrador);
        Assert.Null(await k.UsuarioActual.TenantUserIdAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Aprobacion.AprobarAsync(Ambito, v, null, null));
    }

    [Fact]
    public async Task Aprobar_con_sede_distinta_a_la_de_la_version_lanza()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        k.Aprobador(k.TenantUser(), Ambito, null);
        var v = k.Version(k.FormTriaje(), k.Sucursal("S1"), ProtocoloEstado.Borrador);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Aprobacion.AprobarAsync(Ambito, v, null, null));
        Assert.Contains("sede", ex.Message);
    }

    [Fact]
    public async Task Aprobar_una_version_ya_aprobada_o_activa_lanza()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        k.Aprobador(k.TenantUser(), Ambito, null);
        var form = k.FormTriaje();
        var activa = k.Version(form, null, ProtocoloEstado.Activo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Aprobacion.AprobarAsync(Ambito, activa, null, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Aprobacion.AprobarAsync("ambito.inexistente", activa, null, null));
    }

    [Fact]
    public async Task Usuario_de_plataforma_en_dos_tenants_resuelve_el_TenantUser_del_tenant_activo()
    {
        var db = Guid.NewGuid().ToString();
        var pu = Guid.NewGuid();
        var a = new Kit(Kit.TenantA, db, pu);
        var b = new Kit(Kit.TenantB, db, pu);
        var tuA = a.TenantUser();
        var tuB = b.TenantUser();
        Assert.NotEqual(tuA, tuB);
        Assert.Equal(tuA, await a.UsuarioActual.TenantUserIdAsync());
        Assert.Equal(tuB, await b.UsuarioActual.TenantUserIdAsync());

        // Aprobador en B no aprueba en A (aislamiento por tenant).
        b.Aprobador(tuB, Ambito, null);
        Assert.False(await a.Aprobacion.PuedeAprobarUsuarioActualAsync(Ambito, null));
        Assert.True(await b.Aprobacion.PuedeAprobarUsuarioActualAsync(Ambito, null));
        var vA = a.Version(a.FormTriaje(), null, ProtocoloEstado.Borrador);
        await Assert.ThrowsAsync<InvalidOperationException>(() => a.Aprobacion.AprobarAsync(Ambito, vA, null, null));
        // Y desde B la version de A ni siquiera existe.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => b.Aprobacion.AprobarAsync(Ambito, vA, null, null));
        Assert.Contains("no existe", ex.Message);
    }

    [Fact]
    public async Task TenantUser_inactivo_no_se_traduce()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        k.TenantUser(estado: PlatformUserStatus.Suspended);
        Assert.Null(await k.UsuarioActual.TenantUserIdAsync());
        Assert.False(await k.Aprobacion.PuedeAprobarUsuarioActualAsync(Ambito, null));
    }

    [Fact]
    public async Task Aprobadores_crud_sin_delete_unicidad_y_auditoria()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var tu = k.TenantUser(Guid.NewGuid(), nombre: "DRA DIRECTORA");
        var s1 = k.Sucursal("S1");
        var dto = await k.Aprobadores.GuardarAsync(new AprobadorClinicoDto(Guid.Empty, s1, null, tu, "", " Triaje.Protocolo ", "Directora medica", true));
        Assert.Equal("triaje.protocolo", dto.Ambito);
        Assert.Equal("DRA DIRECTORA", dto.UsuarioNombre);
        Assert.Equal("SEDE S1", dto.SucursalNombre);

        var dup = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Aprobadores.GuardarAsync(new AprobadorClinicoDto(Guid.Empty, s1, null, tu, "", "triaje.protocolo", null, true)));
        Assert.Contains("ya es aprobador", dup.Message);
        // Misma persona y ambito en "todas las sedes" es otra fila (sede NULL distinta de S1).
        await k.Aprobadores.GuardarAsync(new AprobadorClinicoDto(Guid.Empty, null, null, tu, "", "triaje.protocolo", null, true));

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Aprobadores.InactivarAsync(dto.Id, " "));
        await k.Aprobadores.InactivarAsync(dto.Id, "Cambio de cargo");
        Assert.Single(await k.Aprobadores.ListarAsync(null, null, incluirInactivos: false));
        Assert.Equal(2, (await k.Aprobadores.ListarAsync(null, null, incluirInactivos: true)).Count); // nunca DELETE
        Assert.Equal(2, k.Auditorias("gobierno_clinico.aprobador_guardar"));
        Assert.Equal(1, k.Auditorias("gobierno_clinico.aprobador_inactivar", dto.Id));

        var ambitos = await k.Aprobadores.ListarAmbitosAsync();
        Assert.Contains("triaje.protocolo", ambitos);

        var otroTenant = new Kit(Kit.TenantB, Guid.NewGuid().ToString(), Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() => // usuario de otro tenant
            otroTenant.Aprobadores.GuardarAsync(new AprobadorClinicoDto(Guid.Empty, null, null, tu, "", "triaje.protocolo", null, true)));
    }
}
