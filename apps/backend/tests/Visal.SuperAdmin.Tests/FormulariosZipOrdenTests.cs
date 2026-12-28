using Visal.SuperAdmin.Facturacion;

namespace Visal.SuperAdmin.Tests;

/// <summary>IMP-154: varias evoluciones o notas dentro de la misma HC no tumban el ZIP.</summary>
public sealed class FormulariosZipOrdenTests
{
    private sealed record Fila(Guid Hc, Guid? Doc, string? Cup, DateTimeOffset Fecha);

    private static DateTimeOffset Dia(int d) => new(2026, 12, d, 12, 0, 0, TimeSpan.Zero);

    private static List<Fila> Ordenar(IEnumerable<Fila> filas, params bool[] desc)
        => FormulariosZipOrden.PorCup(filas, f => f.Cup, f => f.Fecha, desc);

    [Fact]
    public void Dos_documentos_de_la_misma_historia_salen_los_dos()
    {
        var hc = Guid.NewGuid();
        var a = new Fila(hc, Guid.NewGuid(), "890101", Dia(10));
        var b = new Fila(hc, Guid.NewGuid(), "890101", Dia(3));

        Assert.Equal(new[] { b, a }, Ordenar(new[] { a, b }));
    }

    [Fact]
    public void Manda_el_cup_y_luego_la_fecha()
    {
        var letra = new Fila(Guid.NewGuid(), null, "S11304", Dia(1));
        var mayor = new Fila(Guid.NewGuid(), null, "931000", Dia(1));
        var menorTarde = new Fila(Guid.NewGuid(), null, "890101", Dia(9));
        var menorPronto = new Fila(Guid.NewGuid(), null, "890101", Dia(2));

        Assert.Equal(new[] { menorPronto, menorTarde, mayor, letra },
            Ordenar(new[] { letra, mayor, menorTarde, menorPronto }));
    }

    [Fact]
    public void Respeta_la_fecha_descendente_configurada()
    {
        var hc = Guid.NewGuid();
        var pronto = new Fila(hc, Guid.NewGuid(), "890101", Dia(2));
        var tarde = new Fila(hc, Guid.NewGuid(), "890101", Dia(9));

        Assert.Equal(new[] { tarde, pronto }, Ordenar(new[] { pronto, tarde }, true));
    }
}
