using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Xunit;

namespace Visal.Domain.Tests.Urgencias;

/// <summary>Capa 8 cierre de la Ola 8, 8G (Q-C-5 a, V1, V6): color del triaje abreviado y su lectura.</summary>
public class TriajeAbreviadoTests
{
    [Theory]
    [InlineData(ColorAbreviado.Rojo, 1, "ROJO")]
    [InlineData(ColorAbreviado.Amarillo, 3, "AMARILLO")]
    [InlineData(ColorAbreviado.Verde, 4, "VERDE")]
    [InlineData(ColorAbreviado.Negro, 5, "NEGRO")]
    public void Nivel_y_etiqueta_por_color(ColorAbreviado c, int nivel, string etiqueta)
    {
        Assert.Equal(nivel, TriajeAbreviado.Nivel(c));
        Assert.Equal(etiqueta, TriajeAbreviado.Etiqueta(c));
    }

    [Fact]
    public void Todos_los_colores_tienen_nivel_etiqueta_y_color_de_pantalla()
    {
        Assert.Equal(Enum.GetValues<ColorAbreviado>(), TriajeAbreviado.Colores);
        foreach (var c in Enum.GetValues<ColorAbreviado>())
        {
            Assert.InRange(TriajeAbreviado.Nivel(c), 1, 5);
            Assert.Matches("^#[0-9a-f]{6}$", TriajeAbreviado.Hex(c));
            Assert.NotEqual("#6b7280", TriajeAbreviado.Hex(c));
            Assert.Equal(c.ToString().ToUpperInvariant(), TriajeAbreviado.Etiqueta(c));
        }
    }

    [Fact]
    public void Leer_solo_un_abreviado_con_color_valido()
    {
        var json = TriajeAbreviado.Respuestas(ColorAbreviado.Negro, Guid.NewGuid(), "nota");
        Assert.Equal(ColorAbreviado.Negro, TriajeAbreviado.Leer(TriajeTipo.Abreviado, json));
        Assert.True(TriajeAbreviado.EsNegro(TriajeTipo.Abreviado, json));
        Assert.Null(TriajeAbreviado.Leer(TriajeTipo.Inicial, json));                        // no es abreviado
        Assert.Null(TriajeAbreviado.Leer(TriajeTipo.Abreviado, "{\"fc\":\"80\"}"));         // respuestas normales
        Assert.Null(TriajeAbreviado.Leer(TriajeTipo.Abreviado, "{no es json"));
        Assert.Null(TriajeAbreviado.Leer(TriajeTipo.Abreviado, "{\"abreviado\":{\"color\":\"morado\"}}"));
        Assert.Null(TriajeAbreviado.Leer(TriajeTipo.Abreviado, null));
        Assert.Null(TriajeAbreviado.Leer(TriajeTipo.Abreviado, "{\"abreviado\":{\"color\":\"3\"}}"));   // un numero no es un color
        Assert.False(TriajeAbreviado.EsNegro(TriajeTipo.Abreviado, TriajeAbreviado.Respuestas(ColorAbreviado.Rojo, Guid.NewGuid(), null)));
    }

    [Fact]
    public void V6_las_respuestas_solo_llevan_color_codigo_y_nota()
    {
        var id = Guid.NewGuid();
        Assert.Equal($"{{\"abreviado\":{{\"color\":\"amarillo\",\"codigoDesastreId\":\"{id}\"}}}}",
            TriajeAbreviado.Respuestas(ColorAbreviado.Amarillo, id, null));
        Assert.Contains("\"nota\":\"herida\"", TriajeAbreviado.Respuestas(ColorAbreviado.Amarillo, id, "herida"));
    }
}
