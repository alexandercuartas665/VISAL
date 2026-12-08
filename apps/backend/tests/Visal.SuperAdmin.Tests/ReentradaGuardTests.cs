using Visal.SuperAdmin.Components.Shared;

namespace Visal.SuperAdmin.Tests;

/// <summary>IMP-107 (O-S1-2): candado de reentrada del boton "Generar" de Autorizaciones.</summary>
public sealed class ReentradaGuardTests
{
    [Fact]
    public void Segundo_entrar_sin_salir_es_rechazado()
    {
        var g = new ReentradaGuard();
        Assert.True(g.Entrar());
        Assert.True(g.EnCurso);
        Assert.False(g.Entrar());
    }

    [Fact]
    public void Tras_salir_se_puede_volver_a_entrar()
    {
        var g = new ReentradaGuard();
        Assert.True(g.Entrar());
        g.Salir();
        Assert.False(g.EnCurso);
        Assert.True(g.Entrar());
    }

    [Fact]
    public async Task Doble_clic_mientras_el_primero_espera_ejecuta_una_sola_vez()
    {
        // Reproduce el patron del manejador: el segundo "clic" llega durante el await del primero.
        var g = new ReentradaGuard();
        var ejecuciones = 0;
        var puerta = new TaskCompletionSource();

        async Task ClicAsync()
        {
            if (!g.Entrar()) { return; }
            try
            {
                await puerta.Task;
                ejecuciones++;
            }
            finally { g.Salir(); }
        }

        var primero = ClicAsync();
        var segundo = ClicAsync();
        puerta.SetResult();
        await Task.WhenAll(primero, segundo);

        Assert.Equal(1, ejecuciones);
        Assert.False(g.EnCurso);
        await ClicAsync();
        Assert.Equal(2, ejecuciones);
    }
}
