using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>
/// Capa 8 Ola 8C, parte 8.1 (IMP-95 EsTraspaso e IMP-96 DTO sin DatosExtraJson; revision nivel4 M1-M7).
/// El kit InMemory no tiene el interceptor que sella CreatedAt: los casos por hora del cierre la sellan a mano
/// (SellarCierre), igual que lo hace el interceptor en Postgres con el mismo TimeProvider.
/// </summary>
public class EpisodioTraspasoTests
{
    private static readonly DateTimeOffset Ahora = EpisodiosTestKit.Ahora;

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

    private static CerrarEpisodioCmd Cierre(Guid padreId) =>
        new(padreId, EpisodioTipoEgreso.Traslado, "Observacion", null, null, false);

    private static async Task<Montaje> PadreCerradoAsync()
    {
        var m = await PadreEnAtencionAsync();
        await m.K.Episodios.CerrarAsync(Cierre(m.Padre.Id), false);
        return m;
    }

    private static AbrirEpisodioCmd Hijo(Montaje m, EpisodioTipo tipo = EpisodioTipo.Observacion, bool traspaso = true, Guid? paciente = null,
        Guid? padre = null, bool sinPadre = false) =>
        new(paciente ?? m.P.Id, tipo, m.Suc.Id, EpisodioEstado.Arrived, EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias,
            sinPadre ? null : padre ?? m.Padre.Id, null, false, null, null, null, traspaso);

    /// <summary>Lo que hace el interceptor en Postgres al guardar la fila episodio.cerrar.</summary>
    private static void SellarCierre(EpisodiosTestKit k, Guid padreId, DateTimeOffset en)
    {
        using var c = k.Nuevo();
        var a = c.SuperAdminAuditLogs.Single(x => x.ActionName == "episodio.cerrar" && x.EntityId == padreId);
        a.CreatedAt = en;
        c.SaveChanges();
    }

    private static List<SuperAdminAuditLog> Auditorias(EpisodiosTestKit k, string accion)
    {
        using var c = k.Nuevo();
        return c.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion).ToList();
    }

    [Fact]
    public async Task Traspaso_en_la_misma_transaccion_abre_el_hijo_y_audita()
    {
        var m = await PadreEnAtencionAsync();
        using var db = m.K.Nuevo();
        await m.K.Episodios.CerrarAsync(db, Cierre(m.Padre.Id), false);
        m.K.Clock.Now = Ahora.AddHours(5);   // misma transaccion: la fila del cierre esta en el contexto, el margen no aplica

        var hijo = await m.K.Episodios.AbrirAsync(db, Hijo(m));

        Assert.Equal(m.Padre.Id, hijo.EpisodioPadreId);
        Assert.Equal(EpisodioTipo.Observacion, hijo.Tipo);
        Assert.Equal(EpisodioEstado.Arrived, hijo.Estado);
        Assert.Equal(EpisodioEstado.Finished, m.K.Episodio(m.Padre.Id).Estado);
        var a = Assert.Single(Auditorias(m.K, "episodio.abrir_traspaso"));
        Assert.Equal(hijo.Id, a.EntityId);
        Assert.Contains("\"mismaTransaccion\":true", a.NewValue);
        Assert.Contains("\"margenMinutos\":10", a.NewValue);
        Assert.Contains(m.Padre.Id.ToString(), a.NewValue);
        Assert.DoesNotContain("PACIENTE", a.NewValue);
    }

    [Fact]
    public async Task Traspaso_dentro_del_margen_por_la_hora_real_del_cierre()
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);
        m.K.Clock.Now = Ahora.AddMinutes(9);

        var hijo = await m.K.Episodios.AbrirAsync(Hijo(m, EpisodioTipo.Hospitalizacion));

        Assert.Equal(m.Padre.Id, hijo.EpisodioPadreId);
        var a = Assert.Single(Auditorias(m.K, "episodio.abrir_traspaso"));
        Assert.Contains("\"mismaTransaccion\":false", a.NewValue);
        Assert.Contains("\"cierreRegistradoEn\":\"2026-12-03T15:00:00", a.NewValue);
    }

    [Fact]
    public async Task Sin_EsTraspaso_el_padre_cerrado_sigue_rechazado_igual_que_hoy()
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m, traspaso: false)));

        Assert.Equal("El episodio padre ya esta cerrado.", ex.Message);
        Assert.Empty(Auditorias(m.K, "episodio.abrir_traspaso"));
    }

    [Theory]
    [InlineData(EpisodioEstado.Cancelled)]
    [InlineData(EpisodioEstado.EnteredInError)]
    public async Task Padre_cancelado_o_anulado_no_admite_traspaso(EpisodioEstado estado)
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);
        using (var c = m.K.Nuevo())
        {
            c.Episodios.Single(e => e.Id == m.Padre.Id).Estado = estado;
            c.SaveChanges();
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m)));

        Assert.Equal("El episodio padre fue cancelado o anulado; no admite traspaso.", ex.Message);
    }

    [Fact]
    public async Task Otro_paciente_no_admite_traspaso()
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);
        var otro = m.K.Paciente("2000");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m, paciente: otro.Id)));

        Assert.Equal("El traspaso debe ser del mismo paciente del episodio padre.", ex.Message);
    }

    [Fact]
    public async Task Fuera_de_margen_se_rechaza_con_los_minutos()
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);
        m.K.Clock.Now = Ahora.AddMinutes(11);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m)));

        Assert.Equal("El traspaso debe hacerse dentro de los 10 minutos del cierre del episodio padre.", ex.Message);
        Assert.Empty(Auditorias(m.K, "episodio.abrir_traspaso"));
    }

    [Fact]
    public async Task Padre_abierto_con_EsTraspaso_se_rechaza()
    {
        var m = await PadreEnAtencionAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m)));

        Assert.Equal("El traspaso solo aplica a un episodio padre cerrado.", ex.Message);
    }

    [Fact]
    public async Task EsTraspaso_sin_padre_se_rechaza()
    {
        var m = await PadreCerradoAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m, sinPadre: true)));

        Assert.Equal("Un traspaso requiere el episodio padre.", ex.Message);
    }

    [Fact]
    public async Task Segundo_hijo_vivo_se_rechaza()
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);
        await m.K.Episodios.AbrirAsync(Hijo(m));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m, EpisodioTipo.Hospitalizacion)));

        Assert.Equal("El episodio padre ya tiene un episodio hijo abierto.", ex.Message);
    }

    [Fact]
    public async Task Padre_cerrado_sin_auditoria_de_cierre_no_admite_traspaso()
    {
        var m = await PadreEnAtencionAsync();
        using (var c = m.K.Nuevo())
        {
            // Como lo deja el ETL homecare: cerrado sin fila episodio.cerrar.
            var e = c.Episodios.Single(x => x.Id == m.Padre.Id);
            e.Estado = EpisodioEstado.Finished;
            e.FechaFin = Ahora;
            e.TipoEgreso = EpisodioTipoEgreso.AltaMedica;
            c.SaveChanges();
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m)));

        Assert.Equal("El traspaso debe hacerse dentro de los 10 minutos del cierre del episodio padre.", ex.Message);
    }

    [Theory]
    [InlineData(EpisodioTipo.Urgencias)]
    [InlineData(EpisodioTipo.ConsultaExterna)]
    [InlineData(EpisodioTipo.Quirofano)]
    public async Task Tipo_de_hijo_fuera_de_observacion_hospitalizacion_uci_se_rechaza(EpisodioTipo tipo)
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m, tipo)));

        Assert.Equal("Un traspaso solo va de urgencias a observacion, hospitalizacion o UCI.", ex.Message);
    }

    [Fact]
    public async Task Padre_que_no_es_de_urgencias_no_admite_traspaso()
    {
        var m = await PadreCerradoAsync();
        SellarCierre(m.K, m.Padre.Id, Ahora);
        using (var c = m.K.Nuevo())
        {
            c.Episodios.Single(e => e.Id == m.Padre.Id).Tipo = EpisodioTipo.ConsultaExterna;
            c.SaveChanges();
        }

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Episodios.AbrirAsync(Hijo(m, EpisodioTipo.Uci)));

        Assert.Equal("Un traspaso solo va de urgencias a observacion, hospitalizacion o UCI.", ex.Message);
    }

    // ---------- IMP-96 ----------

    [Fact]
    public async Task Dto_de_lecturas_y_listados_no_lleva_DatosExtraJson()
    {
        var k = new EpisodiosTestKit(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());
        var suc = k.Sucursal();
        var p = k.Paciente();
        const string crudo = "{\"triage\":3,\"marcaSensible\":true}";

        var abierto = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(p.Id, EpisodioTipo.Urgencias, suc.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, null, null, false, crudo, null, null));

        Assert.Equal("{}", abierto.DatosExtraJson);
        Assert.Equal("{}", (await k.Episodios.GetAsync(abierto.Id))!.DatosExtraJson);
        Assert.Equal("{}", Assert.Single(await k.Episodios.ListarPorPacienteAsync(p.Id)).DatosExtraJson);
        Assert.Equal("{}", Assert.Single(await k.Episodios.ListarAbiertosAsync(suc.Id, EpisodioTipo.Urgencias)).DatosExtraJson);
        Assert.Equal("{}", (await k.Episodios.BuscarPorNumeroAsync(abierto.Numero))!.DatosExtraJson);
        Assert.Contains("marcaSensible", k.Episodio(abierto.Id).DatosExtraJson);   // la entidad lo conserva
    }

    [Fact]
    public async Task Dto_de_ActualizarDatosExtra_devuelve_el_json_escrito()
    {
        var k = new EpisodiosTestKit(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);

        var r = await k.Episodios.ActualizarDatosExtraAsync(new ActualizarDatosExtraCmd(e.Id, "{\"via\":\"ambulancia\"}"));

        Assert.Contains("\"via\":\"ambulancia\"", r.DatosExtraJson);
        Assert.Equal("{}", (await k.Episodios.GetAsync(e.Id))!.DatosExtraJson);
    }
}
