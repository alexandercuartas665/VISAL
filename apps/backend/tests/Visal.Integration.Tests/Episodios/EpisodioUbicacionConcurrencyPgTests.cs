using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// Fase 8.1 Ola 2 (doc 5): carreras sobre recursos fisicos con FOR UPDATE + indices unicos parciales (R1/R2)
/// y contrato D16 (sobrecargas con db en la transaccion del llamador) en Postgres real.
/// </summary>
public sealed class EpisodioUbicacionConcurrencyPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static async Task<Exception?> Capturar(Func<Task> accion)
    {
        try { await accion(); return null; }
        catch (Exception ex) { return ex; }
    }

    [Fact]
    public async Task Dos_episodios_ocupan_la_misma_cama_en_paralelo_gana_uno()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, boxes, pac) = await fx.SembrarAsync(s, 2);
        var e1 = await s.AbrirAsync(pac[0], suc);
        var e2 = await s.AbrirAsync(pac[1], suc);

        var r = await Task.WhenAll(
            Task.Run(() => Capturar(() => s.Ubicaciones.OcuparAsync(new OcuparUbicacionCmd(e1.Id, boxes[0], UbicacionMotivo.Ingreso, null)))),
            Task.Run(() => Capturar(() => s.Ubicaciones.OcuparAsync(new OcuparUbicacionCmd(e2.Id, boxes[0], UbicacionMotivo.Ingreso, null)))));

        Assert.Single(r, x => x is null);
        Assert.IsType<InvalidOperationException>(Assert.Single(r, x => x is not null));
        await using var c = fx.NewContext(s.TenantId);
        Assert.Equal(1, await c.EpisodioUbicaciones.CountAsync(u => u.LocationId == boxes[0] && u.Hasta == null));
        Assert.Equal(LocationEstado.Ocupada, (await c.Locations.FirstAsync(l => l.Id == boxes[0])).Estado);
    }

    [Fact]
    public async Task Un_episodio_a_dos_camas_en_paralelo_queda_en_una_sola()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, boxes, pac) = await fx.SembrarAsync(s, 1);
        var e = await s.AbrirAsync(pac[0], suc);

        var r = await Task.WhenAll(
            Task.Run(() => Capturar(() => s.Ubicaciones.OcuparAsync(new OcuparUbicacionCmd(e.Id, boxes[0], UbicacionMotivo.Ingreso, null)))),
            Task.Run(() => Capturar(() => s.Ubicaciones.OcuparAsync(new OcuparUbicacionCmd(e.Id, boxes[1], UbicacionMotivo.Ingreso, null)))));

        Assert.Single(r, x => x is null);
        Assert.IsType<InvalidOperationException>(Assert.Single(r, x => x is not null));
        await using var c = fx.NewContext(s.TenantId);
        Assert.Equal(1, await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == e.Id && u.Hasta == null));
        var estados = await c.Locations.Where(l => l.Id == boxes[0] || l.Id == boxes[1]).Select(l => l.Estado).ToListAsync();
        Assert.Single(estados, x => x == LocationEstado.Ocupada);
        Assert.Single(estados, x => x == LocationEstado.Disponible);
    }

    [Fact]
    public async Task Transaccion_externa_con_rollback_no_deja_nada()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, boxes, pac) = await fx.SembrarAsync(s, 1);
        var e = await s.AbrirAsync(pac[0], suc, EpisodioEstado.Planned);

        using (var db = s.Factory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await s.Ubicaciones.ReservarAsync(db, new ReservarUbicacionCmd(e.Id, boxes[0], null));
            await s.Locations.CambiarEstadoAsync(db, new CambiarEstadoLocationCmd(boxes[1], LocationEstado.Bloqueada, "Prueba de rollback"),
                new LocationOperacionContexto(true, false));
            await tx.RollbackAsync();
        }

        await using var c = fx.NewContext(s.TenantId);
        Assert.Equal(0, await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == e.Id));
        Assert.All(await c.Locations.Where(l => boxes.Contains(l.Id)).ToListAsync(), l => Assert.Equal(LocationEstado.Disponible, l.Estado));
        Assert.Null((await c.Episodios.FirstAsync(x => x.Id == e.Id)).UbicacionActualId);
    }

    [Fact]
    public async Task Sobrecargas_con_db_sin_transaccion_lanzan()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, boxes, pac) = await fx.SembrarAsync(s, 1);
        var e = await s.AbrirAsync(pac[0], suc, EpisodioEstado.Planned);
        using var db = s.Factory.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Ubicaciones.ReservarAsync(db, new ReservarUbicacionCmd(e.Id, boxes[0], null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Locations.CambiarEstadoAsync(db,
            new CambiarEstadoLocationCmd(boxes[1], LocationEstado.Bloqueada, "x"), new LocationOperacionContexto(true, false)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Arrived, null)));
    }

    [Fact]
    public async Task Abrir_con_recurso_ocupado_no_deja_episodio_a_medias()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, boxes, pac) = await fx.SembrarAsync(s, 2);
        await s.AbrirAsync(pac[0], suc, EpisodioEstado.Arrived, boxes[0]);

        await Assert.ThrowsAsync<InvalidOperationException>(() => s.AbrirAsync(pac[1], suc, EpisodioEstado.Arrived, boxes[0]));

        await using var c = fx.NewContext(s.TenantId);
        Assert.Equal(0, await c.Episodios.CountAsync(x => x.PacienteId == pac[1]));
        // El consecutivo tambien se revierte: el siguiente numero no deja hueco.
        var siguiente = await s.AbrirAsync(pac[1], suc);
        Assert.EndsWith("-00002", siguiente.Numero);
    }

    [Fact]
    public async Task Aislamiento_por_tenant_en_postgres()
    {
        var a = fx.Para(await fx.NuevoTenantAsync());
        var (sucA, unidadA, boxesA, pacA) = await fx.SembrarAsync(a, 1);
        var ea = await a.AbrirAsync(pacA[0], sucA, EpisodioEstado.Arrived, boxesA[0]);
        var b = fx.Para(await fx.NuevoTenantAsync());
        await fx.SembrarAsync(b, 1);

        Assert.Null(await b.Episodios.GetAsync(ea.Id));
        Assert.Empty(await b.Ubicaciones.GetOcupacionUnidadAsync(unidadA));
        Assert.DoesNotContain(await b.Locations.ListarAsync(null, null, null), l => l.Id == boxesA[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Locations.CambiarEstadoAsync(
            new CambiarEstadoLocationCmd(boxesA[1], LocationEstado.Bloqueada, "Intento cruzado"), new LocationOperacionContexto(true, false)));
    }
}
