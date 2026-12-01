using Visal.Application.Tenancy;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-77: candado por sesion de /atencion alrededor de CrearAsync/CopiarAsync. Incidente
/// 2026-11-30: tres aperturas casi simultaneas de la misma sesion crearon 3 HC.
/// </summary>
public sealed class CandadoSesionHcTests
{
    [Fact]
    public void Clave_por_sesion_por_turno_y_sin_contexto()
    {
        var s = Guid.NewGuid();
        var t = Guid.NewGuid();
        Assert.StartsWith("s:", HistoriaClinicaService.ClaveCandadoSesion(s, t, 1));
        Assert.Equal(HistoriaClinicaService.ClaveCandadoSesion(null, t, 1), HistoriaClinicaService.ClaveCandadoSesion(null, t, 1));
        Assert.NotEqual(HistoriaClinicaService.ClaveCandadoSesion(null, t, 1), HistoriaClinicaService.ClaveCandadoSesion(null, t, 2));
        Assert.Null(HistoriaClinicaService.ClaveCandadoSesion(null, null, null));
        Assert.Null(HistoriaClinicaService.ClaveCandadoSesion(null, t, null));
    }

    [Fact]
    public async Task Misma_sesion_se_serializa_y_sesiones_distintas_no()
    {
        var clave = HistoriaClinicaService.ClaveCandadoSesion(null, Guid.NewGuid(), 1);
        var dentro = 0;
        var maxDentro = 0;
        async Task<int> Trabajo()
        {
            var n = Interlocked.Increment(ref dentro);
            InterlockedMax(ref maxDentro, n);
            await Task.Delay(40);
            Interlocked.Decrement(ref dentro);
            return n;
        }
        await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => HistoriaClinicaService.ConCandadoSesionAsync(clave, Trabajo, CancellationToken.None)));
        Assert.Equal(1, maxDentro);

        dentro = 0; maxDentro = 0;
        await Task.WhenAll(Enumerable.Range(1, 3)
            .Select(i => HistoriaClinicaService.ConCandadoSesionAsync(
                HistoriaClinicaService.ClaveCandadoSesion(null, Guid.NewGuid(), i), Trabajo, CancellationToken.None)));
        Assert.True(maxDentro > 1);
    }

    [Fact]
    public async Task Sin_contexto_de_sesion_no_bloquea_y_libera_aunque_falle()
    {
        var clave = HistoriaClinicaService.ClaveCandadoSesion(null, Guid.NewGuid(), 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            HistoriaClinicaService.ConCandadoSesionAsync<int>(clave, () => throw new InvalidOperationException("x"), CancellationToken.None));
        // Si el candado no se hubiera liberado, esta segunda llamada quedaria esperando.
        var r = await HistoriaClinicaService.ConCandadoSesionAsync(clave, () => Task.FromResult(7), CancellationToken.None)
            .WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(7, r);
        Assert.Equal(5, await HistoriaClinicaService.ConCandadoSesionAsync(null, () => Task.FromResult(5), CancellationToken.None));
    }

    private static void InterlockedMax(ref int destino, int valor)
    {
        int actual;
        while ((actual = Volatile.Read(ref destino)) < valor
               && Interlocked.CompareExchange(ref destino, valor, actual) != actual) { }
    }
}
