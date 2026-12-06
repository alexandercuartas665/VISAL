using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// Capa 8 Ola 8C, parte 8.1 (IMP-95, revision nivel4 M1/M4): traspaso urgencias -> observacion en Postgres real.
/// Cierre y apertura en la misma transaccion del llamador (contrato D16), cierre en otra transaccion con la hora
/// sellada por el interceptor, y reversion completa si la transaccion no se confirma.
/// </summary>
public sealed class EpisodioTraspasoPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static async Task<EpisodioDto> EnAtencionAsync(EpisodiosPgFixture.Servicios s, Guid paciente, Guid suc)
    {
        var e = await s.AbrirAsync(paciente, suc);
        await s.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Triaged, null));
        return await s.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, null));
    }

    private static CerrarEpisodioCmd Cierre(Guid id) => new(id, EpisodioTipoEgreso.Traslado, "Observacion", null, null, false);

    private static AbrirEpisodioCmd HijoObs(Guid paciente, Guid suc, Guid padre) =>
        new(paciente, EpisodioTipo.Observacion, suc, EpisodioEstado.Arrived, EpisodioPrioridad.Urgente, null,
            EpisodioTipoIngreso.Urgencias, padre, null, false, null, null, null, EsTraspaso: true);

    [Fact]
    public async Task Cerrar_y_abrir_el_hijo_en_la_misma_transaccion()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, _, pac) = await fx.SembrarAsync(s, 1);
        var padre = await EnAtencionAsync(s, pac[0], suc);

        Guid hijoId;
        await using (var db = fx.NewContext(s.TenantId))
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await s.Episodios.CerrarAsync(db, Cierre(padre.Id), false);
            hijoId = (await s.Episodios.AbrirAsync(db, HijoObs(pac[0], suc, padre.Id))).Id;
            await tx.CommitAsync();
        }

        await using var c = fx.NewContext(s.TenantId);
        Assert.Equal(EpisodioEstado.Finished, (await c.Episodios.SingleAsync(e => e.Id == padre.Id)).Estado);
        var hijo = await c.Episodios.SingleAsync(e => e.Id == hijoId);
        Assert.Equal(padre.Id, hijo.EpisodioPadreId);
        Assert.Equal(EpisodioTipo.Observacion, hijo.Tipo);
        var a = await c.SuperAdminAuditLogs.SingleAsync(x => x.ActionName == "episodio.abrir_traspaso" && x.EntityId == hijoId);
        var v = JsonDocument.Parse(a.NewValue!).RootElement;
        Assert.True(v.GetProperty("mismaTransaccion").GetBoolean());
        Assert.Equal(10, v.GetProperty("margenMinutos").GetInt32());
    }

    [Fact]
    public async Task Cierre_en_otra_transaccion_dentro_del_margen_usa_la_hora_sellada()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, _, pac) = await fx.SembrarAsync(s, 1);
        var padre = await EnAtencionAsync(s, pac[0], suc);
        await s.Episodios.CerrarAsync(Cierre(padre.Id), false);

        var hijo = await s.Episodios.AbrirAsync(HijoObs(pac[0], suc, padre.Id));

        await using var c = fx.NewContext(s.TenantId);
        var a = await c.SuperAdminAuditLogs.SingleAsync(x => x.ActionName == "episodio.abrir_traspaso" && x.EntityId == hijo.Id);
        var v = JsonDocument.Parse(a.NewValue!).RootElement;
        Assert.False(v.GetProperty("mismaTransaccion").GetBoolean());
        Assert.Equal(JsonValueKind.String, v.GetProperty("cierreRegistradoEn").ValueKind);
    }

    [Fact]
    public async Task Sin_confirmar_la_transaccion_no_queda_ni_cierre_ni_hijo()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, _, pac) = await fx.SembrarAsync(s, 1);
        var padre = await EnAtencionAsync(s, pac[0], suc);

        await using (var db = fx.NewContext(s.TenantId))
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await s.Episodios.CerrarAsync(db, Cierre(padre.Id), false);
            await s.Episodios.AbrirAsync(db, HijoObs(pac[0], suc, padre.Id));
            await tx.RollbackAsync();
        }

        await using var c = fx.NewContext(s.TenantId);
        Assert.Equal(EpisodioEstado.InProgress, (await c.Episodios.SingleAsync(e => e.Id == padre.Id)).Estado);
        Assert.False(await c.Episodios.AnyAsync(e => e.EpisodioPadreId == padre.Id));
        Assert.False(await c.SuperAdminAuditLogs.AnyAsync(x => x.ActionName == "episodio.abrir_traspaso" && x.TenantId == s.TenantId));
    }
}
