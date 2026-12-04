using Microsoft.EntityFrameworkCore;

namespace Visal.Integration.Tests.Episodios;

/// <summary>Fase 8.1 Ola 2 (doc 5, cierra O5): consecutivo atomico por (tenant, clave) en Postgres real.</summary>
public sealed class ConsecutivoServicePgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    [Fact]
    public async Task Cincuenta_llamadas_paralelas_entregan_1_a_50_sin_repetir()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var valores = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(() => s.Consecutivos.SiguienteAsync("prueba:paralelo"))));
        Assert.Equal(Enumerable.Range(1, 50).Select(i => (long)i), valores.OrderBy(v => v));
    }

    [Fact]
    public async Task Cada_tenant_tiene_su_propia_serie()
    {
        var a = fx.Para(await fx.NuevoTenantAsync());
        var b = fx.Para(await fx.NuevoTenantAsync());
        Assert.Equal(1, await a.Consecutivos.SiguienteAsync("episodio:URG:SCL:2026"));
        Assert.Equal(2, await a.Consecutivos.SiguienteAsync("episodio:URG:SCL:2026"));
        Assert.Equal(1, await b.Consecutivos.SiguienteAsync("episodio:URG:SCL:2026"));
        Assert.Equal(1, await a.Consecutivos.SiguienteAsync("episodio:HOS:SCL:2026"));
    }

    [Fact]
    public async Task Sobrecarga_con_db_sin_transaccion_lanza()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        using var db = s.Factory.Create();
        await Assert.ThrowsAsync<InvalidOperationException>(() => s.Consecutivos.SiguienteAsync(db, "x"));
    }

    [Fact]
    public async Task Sobrecarga_con_db_respeta_el_rollback_del_llamador()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        using (var db = s.Factory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            Assert.Equal(1, await s.Consecutivos.SiguienteAsync(db, "rollback"));
            await tx.RollbackAsync();
        }
        Assert.Equal(1, await s.Consecutivos.SiguienteAsync("rollback"));
    }
}
