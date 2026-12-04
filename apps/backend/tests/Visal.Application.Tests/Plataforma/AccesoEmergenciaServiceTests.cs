using Microsoft.EntityFrameworkCore;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Plataforma;

/// <summary>
/// Capa 20 Ola 2 recortada (doc 3 seccion 2, PLA-RN-01): reglas del acceso de emergencia en servidor (permiso,
/// politica, justificacion minima, un activo por usuario-paciente, revisor distinto y con permiso), vencimiento
/// perezoso, auditoria sin datos del paciente, aviso al Owner y aislamiento por tenant.
/// </summary>
public sealed class AccesoEmergenciaServiceTests
{
    private const string Justificacion = "Paciente critico trasladado sin profesional asignado en turno";

    private static (PlataformaTestKit Kit, Paciente Pac, Guid Uid) Montar(string? db = null, Guid? tenant = null)
    {
        var uid = Guid.NewGuid();
        var kit = new PlataformaTestKit(tenant ?? PlataformaTestKit.TenantA, db ?? Guid.NewGuid().ToString(), uid);
        kit.PlatformUser(uid, "Dr Solicitante");
        kit.Miembro(uid);
        return (kit, kit.Paciente("10525254", "PACIENTE PRUEBA"), uid);
    }

    private static SolicitarAccesoEmergenciaCmd Cmd(Guid pac, string? just = null) =>
        new(pac, null, AccesoEmergenciaMotivo.PacienteCriticoSinAsignacion, just ?? Justificacion);

    [Fact]
    public async Task Sin_permiso_falla()
    {
        var (kit, pac, _) = Montar();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Accesos.SolicitarAsync(Cmd(pac.Id), tienePermiso: false));
        Assert.Contains("permiso", ex.Message);
        Assert.Empty(kit.Db.AccesosEmergencia);
    }

    [Fact]
    public async Task Con_el_break_the_glass_deshabilitado_falla()
    {
        var (kit, pac, _) = Montar();
        await kit.PoliticaProduccionAsync(btg: false);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Accesos.SolicitarAsync(Cmd(pac.Id), true));
        Assert.Contains("deshabilitado", ex.Message);
    }

    [Fact]
    public async Task Justificacion_corta_falla()
    {
        var (kit, pac, _) = Montar();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Accesos.SolicitarAsync(Cmd(pac.Id, "  urgente  "), true));
        Assert.Contains("20 caracteres", ex.Message);
    }

    [Fact]
    public async Task Solicitar_crea_con_ventanas_de_la_politica_audita_sin_datos_del_paciente_y_avisa()
    {
        var (kit, pac, uid) = Montar();
        var antes = DateTimeOffset.UtcNow;

        var dto = await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);

        var a = Assert.Single(kit.Db.AccesosEmergencia.AsNoTracking());
        Assert.Equal(dto.Id, a.Id);
        Assert.Equal(PlataformaTestKit.TenantA, a.TenantId);
        Assert.Equal(uid, a.UsuarioId);
        Assert.Equal(AccesoEmergenciaEstado.Activo, a.Estado);
        Assert.Equal(AccesoEmergenciaRevision.Pendiente, a.Revision);
        Assert.InRange(a.VenceEn - a.SolicitadoEn, TimeSpan.FromMinutes(240), TimeSpan.FromMinutes(240));
        Assert.InRange(a.RevisionVenceEn - a.SolicitadoEn, TimeSpan.FromHours(72), TimeSpan.FromHours(72));
        Assert.True(a.SolicitadoEn >= antes);
        Assert.Equal("10.20.30.40", a.IpAddress);
        Assert.True(dto.Vigente);
        Assert.Equal("CC 10******", dto.PacienteDocumentoEnmascarado);

        var log = Assert.Single(kit.Db.SuperAdminAuditLogs.AsNoTracking(), l => l.ActionName == "plataforma.acceso_emergencia.solicitar");
        Assert.Equal(a.Id, log.EntityId);
        Assert.Equal(PlataformaTestKit.TenantA, log.TenantId);
        Assert.Equal(Justificacion, log.Reason);
        Assert.DoesNotContain("10525254", log.NewValue);
        Assert.DoesNotContain("PACIENTE", log.NewValue);

        var alerta = Assert.Single(kit.Notifier.Alertas);
        Assert.Equal(PlataformaAlertTipos.BtgSolicitado, alerta.Tipo);
        Assert.Contains("Dr Solicitante", alerta.Cuerpo);
        Assert.DoesNotContain("10525254", alerta.Cuerpo);
        Assert.DoesNotContain("PACIENTE", alerta.Cuerpo);
        Assert.DoesNotContain(Justificacion, alerta.Cuerpo);
    }

    [Fact]
    public async Task Sin_aviso_cuando_la_politica_no_lo_pide()
    {
        var (kit, pac, _) = Montar();
        await kit.PoliticaProduccionAsync(notificar: false);
        await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);
        Assert.Empty(kit.Notifier.Alertas);
    }

    [Fact]
    public async Task Un_solo_activo_por_usuario_paciente()
    {
        var (kit, pac, _) = Montar();
        var a = await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);
        var b = await kit.Accesos.SolicitarAsync(Cmd(pac.Id, Justificacion + " (segunda vez)"), true);
        Assert.Equal(a.Id, b.Id);
        Assert.Single(kit.Db.AccesosEmergencia);
        Assert.Single(kit.Notifier.Alertas);
    }

    [Fact]
    public async Task Vencido_con_estado_activo_no_habilita_y_permite_uno_nuevo()
    {
        var (kit, pac, uid) = Montar();
        var viejo = kit.Acceso(uid, pac.Id, DateTimeOffset.UtcNow.AddMinutes(-1));

        Assert.Null(await kit.Accesos.GetActivoAsync(uid, pac.Id));
        var nuevo = await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);

        Assert.NotEqual(viejo.Id, nuevo.Id);
        using var c = kit.Nuevo();
        Assert.Equal(AccesoEmergenciaEstado.Vencido, (await c.AccesosEmergencia.SingleAsync(x => x.Id == viejo.Id)).Estado);
        Assert.Equal(AccesoEmergenciaEstado.Activo, (await c.AccesosEmergencia.SingleAsync(x => x.Id == nuevo.Id)).Estado);
    }

    [Fact]
    public async Task Expirar_vencidos_marca_solo_los_pasados()
    {
        var (kit, pac, uid) = Montar();
        kit.Acceso(uid, pac.Id, DateTimeOffset.UtcNow.AddMinutes(-5));
        var otro = kit.Paciente("777");
        kit.Acceso(uid, otro.Id, DateTimeOffset.UtcNow.AddMinutes(30));

        Assert.Equal(1, await kit.Accesos.ExpirarVencidosAsync());
        Assert.Equal(0, await kit.Accesos.ExpirarVencidosAsync());
        var lista = await kit.Accesos.ListarAsync(new AccesoEmergenciaFiltro(AccesoEmergenciaEstado.Activo, null, null, null, null, null));
        Assert.Equal(otro.Id, Assert.Single(lista).PacienteId);
    }

    [Fact]
    public async Task Quien_solicito_no_puede_revisar_y_revisar_exige_permiso()
    {
        var db = Guid.NewGuid().ToString();
        var (kit, pac, _) = Montar(db);
        var a = await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            kit.Accesos.RevisarAsync(new RevisarAccesoEmergenciaCmd(a.Id, AccesoEmergenciaRevision.Justificado, null), tienePermisoRevisar: true));
        Assert.Contains("no puede revisarlo", ex.Message);

        var revisor = new PlataformaTestKit(PlataformaTestKit.TenantA, db);
        revisor.PlatformUser(revisor.Tenant.UserId, "Auditora");
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            revisor.Accesos.RevisarAsync(new RevisarAccesoEmergenciaCmd(a.Id, AccesoEmergenciaRevision.Justificado, null), tienePermisoRevisar: false));
        Assert.Contains("permiso", ex2.Message);
    }

    [Fact]
    public async Task Revision_por_otra_persona_investigacion_luego_resultado_final_y_no_se_repite()
    {
        var db = Guid.NewGuid().ToString();
        var (kit, pac, _) = Montar(db);
        var a = await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);
        var revisor = new PlataformaTestKit(PlataformaTestKit.TenantA, db);
        revisor.PlatformUser(revisor.Tenant.UserId, "Auditora");

        var r1 = await revisor.Accesos.RevisarAsync(new RevisarAccesoEmergenciaCmd(a.Id, AccesoEmergenciaRevision.RequiereInvestigacion, "Pedir soporte"), true);
        Assert.Equal(AccesoEmergenciaRevision.RequiereInvestigacion, r1.Revision);
        var r2 = await revisor.Accesos.RevisarAsync(new RevisarAccesoEmergenciaCmd(a.Id, AccesoEmergenciaRevision.Justificado, "Soporte recibido"), true);
        Assert.Equal(AccesoEmergenciaRevision.Justificado, r2.Revision);
        Assert.Equal("Auditora", r2.RevisadoPorNombre);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            revisor.Accesos.RevisarAsync(new RevisarAccesoEmergenciaCmd(a.Id, AccesoEmergenciaRevision.NoJustificado, null), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            revisor.Accesos.RevisarAsync(new RevisarAccesoEmergenciaCmd(a.Id, AccesoEmergenciaRevision.Pendiente, null), true));

        using var c = kit.Nuevo();
        var logs = await c.SuperAdminAuditLogs.AsNoTracking().Where(l => l.ActionName == "plataforma.acceso_emergencia.revisar").ToListAsync();
        Assert.Equal(2, logs.Count);
        Assert.All(logs, l => Assert.Equal(revisor.Tenant.UserId, l.ActorUserId));
    }

    [Fact]
    public async Task Revocar_solo_solicitante_o_revisor_y_solo_si_esta_vigente()
    {
        var db = Guid.NewGuid().ToString();
        var (kit, pac, uid) = Montar(db);
        var a = await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);
        var otro = Guid.NewGuid();

        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Accesos.RevocarAsync(a.Id, otro, "Ya no se requiere", tienePermisoRevisar: false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Accesos.RevocarAsync(a.Id, uid, "no"));

        var r = await kit.Accesos.RevocarAsync(a.Id, uid, "Ya llego el medico tratante");
        Assert.Equal(AccesoEmergenciaEstado.Revocado, r.Estado);
        Assert.False(r.Vigente);
        Assert.Null(await kit.Accesos.GetActivoAsync(uid, pac.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Accesos.RevocarAsync(a.Id, otro, "Segunda revocacion", tienePermisoRevisar: true));

        using var c = kit.Nuevo();
        var log = Assert.Single(await c.SuperAdminAuditLogs.AsNoTracking().Where(l => l.ActionName == "plataforma.acceso_emergencia.revocar").ToListAsync());
        Assert.Equal("Ya llego el medico tratante", log.Reason);
        // Revocado no bloquea uno nuevo.
        var nuevo = await kit.Accesos.SolicitarAsync(Cmd(pac.Id), true);
        Assert.NotEqual(a.Id, nuevo.Id);
    }

    [Fact]
    public async Task Listar_pone_pendientes_primero_y_marca_la_revision_vencida()
    {
        var (kit, pac, uid) = Montar();
        var ahora = DateTimeOffset.UtcNow;
        var revisado = kit.Acceso(uid, kit.Paciente("1").Id, ahora.AddHours(1), revision: AccesoEmergenciaRevision.Justificado);
        var vencida = kit.Acceso(uid, kit.Paciente("2").Id, ahora.AddMinutes(-10), revisionVenceEn: ahora.AddHours(-1));
        var pendiente = kit.Acceso(uid, pac.Id, ahora.AddHours(2), revisionVenceEn: ahora.AddHours(10));

        var lista = await kit.Accesos.ListarAsync(new AccesoEmergenciaFiltro(null, null, null, null, null, null));
        Assert.Equal(new[] { vencida.Id, pendiente.Id, revisado.Id }, lista.Select(x => x.Id));
        Assert.True(lista[0].RevisionVencida);
        Assert.Equal(AccesoEmergenciaEstado.Vencido, lista[0].Estado);   // estado efectivo
        Assert.False(lista[1].RevisionVencida);
        var vencidos = await kit.Accesos.ListarAsync(new AccesoEmergenciaFiltro(AccesoEmergenciaEstado.Vencido, null, null, null, null, null));
        Assert.Equal(vencida.Id, Assert.Single(vencidos).Id);
    }

    [Fact]
    public async Task Aislamiento_por_tenant()
    {
        var db = Guid.NewGuid().ToString();
        var (kitA, pacA, _) = Montar(db, PlataformaTestKit.TenantA);
        var a = await kitA.Accesos.SolicitarAsync(Cmd(pacA.Id), true);
        var kitB = new PlataformaTestKit(PlataformaTestKit.TenantB, db);
        kitB.PlatformUser(kitB.Tenant.UserId, "Otro tenant");

        Assert.Empty(await kitB.Accesos.ListarAsync(new AccesoEmergenciaFiltro(null, null, null, null, null, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            kitB.Accesos.RevisarAsync(new RevisarAccesoEmergenciaCmd(a.Id, AccesoEmergenciaRevision.Justificado, null), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kitB.Accesos.RevocarAsync(a.Id, kitB.Tenant.UserId!.Value, "Intento cruzado", true));
        // El paciente del tenant A no existe para B.
        await Assert.ThrowsAsync<InvalidOperationException>(() => kitB.Accesos.SolicitarAsync(Cmd(pacA.Id), true));
        Assert.Equal(0, await kitB.Accesos.ExpirarVencidosAsync());
    }
}
