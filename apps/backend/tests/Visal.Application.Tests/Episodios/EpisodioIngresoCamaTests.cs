using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>
/// Capa 8 cierre de la Ola 8, C1 (D21, IMP-98): segunda excepcion declarada de la 8.1. Un padre de urgencias se cierra por
/// ingreso a cama con su UNICO hijo abierto de hospitalizacion; todo lo demas sigue como antes (no regresion). Mas T1: todo
/// texto sobre EpisodioTipoEgreso cubre todos los valores. InMemory no tiene transacciones: el "sin transaccion" va en Pg.
/// </summary>
public class EpisodioIngresoCamaTests
{
    private sealed record Montaje(EpisodiosTestKit K, Sucursal Suc, Paciente P, EpisodioDto Padre);

    private static async Task<Montaje> PadreEnAtencionAsync()
    {
        var k = new EpisodiosTestKit(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());
        var suc = k.Sucursal();
        var p = k.Paciente();
        var e = await k.AbrirUrgenciasAsync(p.Id, suc.Id);
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Triaged, null));
        var padre = await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, null));
        return new Montaje(k, suc, p, padre);
    }

    private static Task<EpisodioDto> HijoAsync(Montaje m, EpisodioTipo tipo = EpisodioTipo.Hospitalizacion, Guid? paciente = null, Guid? padre = null) =>
        m.K.Episodios.AbrirAsync(new AbrirEpisodioCmd(paciente ?? m.P.Id, tipo, m.Suc.Id, EpisodioEstado.Planned, EpisodioPrioridad.Urgente, null,
            EpisodioTipoIngreso.Urgencias, padre ?? m.Padre.Id, null, false, null, null, null));

    private static CerrarEpisodioCmd Ingreso(Guid padreId, EpisodioTipoEgreso tipo = EpisodioTipoEgreso.Hospitalizacion) =>
        new(padreId, tipo, "HOS-SCL-2026-00001", null, "Ingreso a cama", false);

    private static async Task<EpisodioDto> CerrarPorIngresoAsync(Montaje m, Guid hijoId, CerrarEpisodioCmd? cmd = null)
    {
        using var db = m.K.Nuevo();
        return await m.K.Episodios.CerrarPorIngresoCamaAsync(db, cmd ?? Ingreso(m.Padre.Id), hijoId);
    }

    private static List<SuperAdminAuditLog> Auditorias(EpisodiosTestKit k, string accion, Guid entidad)
    {
        using var c = k.Nuevo();
        return c.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion && a.EntityId == entidad).ToList();
    }

    [Fact]
    public async Task Ingreso_a_cama_cierra_el_padre_y_deja_abierto_el_hijo_de_hospitalizacion()
    {
        var m = await PadreEnAtencionAsync();
        var hijo = await HijoAsync(m);

        var cerrado = await CerrarPorIngresoAsync(m, hijo.Id);

        Assert.Equal(EpisodioEstado.Finished, cerrado.Estado);
        Assert.Equal(EpisodioTipoEgreso.Hospitalizacion, cerrado.TipoEgreso);
        Assert.Equal(EpisodioEstado.Planned, m.K.Episodio(hijo.Id).Estado);
        var a = Assert.Single(Auditorias(m.K, "episodio.cerrar", m.Padre.Id));
        Assert.Contains("\"excepcionIngresoCama\":true", a.NewValue, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(hijo.Id.ToString(), a.NewValue);
        Assert.DoesNotContain("PACIENTE", a.NewValue);
    }

    [Fact]
    public async Task No_regresion_el_cierre_comun_cancelar_y_anular_siguen_rechazando_con_hijo_abierto()
    {
        var m = await PadreEnAtencionAsync();
        await HijoAsync(m);
        const string msg = "El episodio tiene episodios hijos abiertos; cierralos primero.";

        Assert.Equal(msg, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Episodios.CerrarAsync(new CerrarEpisodioCmd(m.Padre.Id, EpisodioTipoEgreso.AltaMedica, null, null, null, false), false))).Message);
        Assert.Equal(msg, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Episodios.AnularAsync(new AnularEpisodioCmd(m.Padre.Id, "Registro equivocado"), true))).Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(m.Padre.Id).Estado);

        // Cancelar solo aplica antes de la atencion: padre de urgencias en Llegado con su hijo de hospitalizacion abierto.
        var llegado = await m.K.AbrirUrgenciasAsync(m.K.Paciente("3000").Id, m.Suc.Id);
        await HijoAsync(m with { Padre = llegado }, paciente: m.K.Episodio(llegado.Id).PacienteId);
        Assert.Equal(msg, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Episodios.CancelarAsync(new CancelarEpisodioCmd(llegado.Id, "Se fue sin atencion")))).Message);
        Assert.Equal(EpisodioEstado.Arrived, m.K.Episodio(llegado.Id).Estado);
    }

    [Fact]
    public async Task El_egreso_Hospitalizacion_no_va_por_el_cierre_comun_ni_el_ingreso_con_otro_egreso()
    {
        var m = await PadreEnAtencionAsync();
        var hijo = await HijoAsync(m);

        Assert.Equal(EpisodioService.MsgHospitalizacionSoloIngresoCama, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Episodios.CerrarAsync(Ingreso(m.Padre.Id), false))).Message);
        Assert.Equal(EpisodioService.MsgIngresoCamaSoloHospitalizacion, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarPorIngresoAsync(m, hijo.Id, Ingreso(m.Padre.Id, EpisodioTipoEgreso.AltaMedica)))).Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(m.Padre.Id).Estado);
    }

    [Fact]
    public async Task Ingreso_a_cama_rechaza_hijo_de_observacion_o_de_UCI_y_un_episodio_que_no_es_su_hijo()
    {
        var m = await PadreEnAtencionAsync();
        var obs = await HijoAsync(m, EpisodioTipo.Observacion);
        Assert.Equal(EpisodioService.MsgIngresoCamaHijoInvalido,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarPorIngresoAsync(m, obs.Id))).Message);

        var m2 = await PadreEnAtencionAsync();
        var uci = await HijoAsync(m2, EpisodioTipo.Uci);
        Assert.Equal(EpisodioService.MsgIngresoCamaHijoInvalido,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarPorIngresoAsync(m2, uci.Id))).Message);

        // Un episodio de hospitalizacion de otro paciente, sin padre: no es hijo de este episodio.
        var m3 = await PadreEnAtencionAsync();
        var otro = m3.K.Paciente("2000");
        var suelto = await m3.K.Episodios.AbrirAsync(new AbrirEpisodioCmd(otro.Id, EpisodioTipo.Hospitalizacion, m3.Suc.Id, EpisodioEstado.Planned,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, null, null, false, null, null, null));
        Assert.Equal(EpisodioService.MsgIngresoCamaHijoInvalido,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarPorIngresoAsync(m3, suelto.Id))).Message);
        Assert.Equal(EpisodioEstado.InProgress, m3.K.Episodio(m3.Padre.Id).Estado);
    }

    [Fact]
    public async Task Ingreso_a_cama_rechaza_si_hay_otro_hijo_abierto_ademas_del_de_hospitalizacion()
    {
        var m = await PadreEnAtencionAsync();
        var hos = await HijoAsync(m);
        await HijoAsync(m, EpisodioTipo.Observacion);

        Assert.Equal("El episodio tiene episodios hijos abiertos; cierralos primero.",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarPorIngresoAsync(m, hos.Id))).Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(m.Padre.Id).Estado);
    }

    [Fact]
    public async Task Ingreso_a_cama_rechaza_un_padre_que_no_es_de_urgencias()
    {
        var k = new EpisodiosTestKit(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());
        var suc = k.Sucursal();
        var p = k.Paciente();
        var padre = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(p.Id, EpisodioTipo.Hospitalizacion, suc.Id, EpisodioEstado.Planned,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, null, null, false, null, null, null));
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(padre.Id, EpisodioEstado.Arrived, null));
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(padre.Id, EpisodioEstado.InProgress, null));
        var otraSede = k.Sucursal("PAL", "PALMIRA");   // un solo episodio de hospitalizacion abierto por sede
        var hijo = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(p.Id, EpisodioTipo.Hospitalizacion, otraSede.Id, EpisodioEstado.Planned,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Traslado, padre.Id, null, false, null, null, null));
        using var db = k.Nuevo();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CerrarPorIngresoCamaAsync(db, new CerrarEpisodioCmd(padre.Id, EpisodioTipoEgreso.Hospitalizacion, null, null, null, false), hijo.Id));
        Assert.Equal("El egreso a hospitalizacion (ingreso a cama) solo aplica a un episodio de urgencias.", ex.Message);
    }

    // ---------- T1: todo texto sobre EpisodioTipoEgreso cubre todos los valores ----------

    [Fact]
    public void T1_los_nombres_del_tipo_de_egreso_cubren_todos_los_valores()
    {
        foreach (var t in Enum.GetValues<EpisodioTipoEgreso>())
        {
            Assert.False(string.IsNullOrWhiteSpace(EpisodioService.EgresoNombre(t)), t.ToString());
            Assert.False(string.IsNullOrWhiteSpace(UrgenciasKpiService.TipoEgreso(t)), t.ToString());
        }
        Assert.Equal("Hospitalizacion (ingreso a cama)", EpisodioService.EgresoNombre(EpisodioTipoEgreso.Hospitalizacion));
        Assert.Equal("Hospitalizacion", UrgenciasKpiService.TipoEgreso(EpisodioTipoEgreso.Hospitalizacion));
        Assert.Equal(8, (int)EpisodioTipoEgreso.Hospitalizacion);
    }
}
