using Visal.SuperAdmin.Facturacion;
using Xunit;

namespace Visal.SuperAdmin.Tests;

/// <summary>IMP-111: los PDF de autorizacion respetan "Ordenar por CUP".</summary>
public sealed class AutorizacionesZipOrdenTests
{
    private sealed record Aut(string? Cup, DateTimeOffset Creada, long Consecutivo);

    // Caso reportado: 890111 y 890101 creadas en el mismo instante; 890113 una semana despues.
    private static readonly DateTimeOffset Lote = new(2026, 11, 3, 11, 30, 22, TimeSpan.FromHours(-5));

    private static List<string?> Ordenar(bool porCup, params Aut[] items) =>
        AutorizacionesZipOrden.Ordenar(items, x => x.Cup, x => x.Creada, x => x.Consecutivo, porCup)
            .Select(x => x.Cup).ToList();

    [Fact]
    public void Con_ordenar_por_cup_sale_en_orden_de_cup_aunque_la_creacion_diga_otra_cosa()
    {
        var r = Ordenar(true,
            new Aut("890113", Lote.AddDays(-8), 1), new Aut("890111", Lote, 5534), new Aut("890101", Lote, 5533));
        Assert.Equal(new string?[] { "890101", "890111", "890113" }, r);
    }

    [Fact]
    public void El_cup_se_compara_como_numero_luego_letras_y_sin_cup_al_final()
    {
        var r = Ordenar(true,
            new Aut(null, Lote, 1), new Aut("S123", Lote, 2), new Aut("890101", Lote, 3), new Aut("9", Lote, 4));
        Assert.Equal(new string?[] { "9", "890101", "S123", null }, r);
    }

    [Fact]
    public void Sin_ordenar_por_cup_manda_la_fecha_y_el_empate_lo_decide_el_consecutivo()
    {
        var r = Ordenar(false,
            new Aut("890111", Lote, 5534), new Aut("890113", Lote.AddDays(-8), 1), new Aut("890101", Lote, 5533));
        Assert.Equal(new string?[] { "890113", "890101", "890111" }, r);
    }
}
