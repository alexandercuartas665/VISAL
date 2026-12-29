using System.Text.Json;
using Visal.Application.Cerebros;

namespace Visal.Application.Tests.Cerebros;

/// <summary>Mapa por partes: meta, lotes (los enlaces solo apuntan a nodos ya enviados) y fin.</summary>
public sealed class CerebroMapaTests
{
    private static CerebroNodoDto Nota(string titulo, int grado = 0, string? carpeta = null, bool derogada = false)
        => new("note:" + titulo, CerebroEnlaceTipos.Nota, titulo, grado, Guid.NewGuid(), titulo.ToLowerInvariant(), carpeta, derogada);

    private static List<JsonElement> Leer(CerebroGrafoDto g)
        => CerebroMapa.Lineas(g).Select(l => JsonDocument.Parse(l).RootElement).ToList();

    [Fact]
    public void Cerebro_vacio_entrega_meta_y_fin()
    {
        var lineas = Leer(new CerebroGrafoDto([], []));

        Assert.Equal(["meta", "fin"], lineas.Select(l => l.GetProperty("t").GetString()));
        Assert.Equal(0, lineas[0].GetProperty("nodos").GetInt32());
    }

    [Fact]
    public void Cada_enlace_llega_una_vez_y_cuando_sus_dos_notas_ya_estan()
    {
        var notas = Enumerable.Range(0, 1000).Select(i => Nota($"N{i:0000}", 1000 - i, i % 2 == 0 ? "A/B" : "C")).ToList();
        // Cadena, en ambos sentidos, mas un enlace a un nodo que no existe.
        var aristas = Enumerable.Range(1, 999).Select(i => new CerebroAristaDto(notas[i].Id, notas[i - 1].Id))
            .Append(new CerebroAristaDto(notas[0].Id, notas[1].Id)).Append(new CerebroAristaDto(notas[0].Id, "note:no-existe")).ToList();

        var lineas = Leer(new CerebroGrafoDto(notas, aristas));

        var recibidos = 0;
        var enlaces = new HashSet<(int, int)>();
        foreach (var lote in lineas.Where(l => l.GetProperty("t").GetString() == "lote"))
        {
            recibidos += lote.GetProperty("n").GetArrayLength();
            var e = lote.GetProperty("e").EnumerateArray().Select(x => x.GetInt32()).ToList();
            Assert.All(e, i => Assert.InRange(i, 0, recibidos - 1));
            for (var i = 0; i < e.Count; i += 2) { Assert.True(enlaces.Add((e[i], e[i + 1]))); }
        }
        Assert.Equal(1000, recibidos);
        Assert.Equal(999, enlaces.Count);
        Assert.Equal(999, lineas[0].GetProperty("enlaces").GetInt32());
        Assert.Equal(CerebroMapa.PrimerLote, lineas[1].GetProperty("n").GetArrayLength());
        Assert.Equal("fin", lineas[^1].GetProperty("t").GetString());
    }

    [Fact]
    public void Grupos_en_orden_carpetas_sueltas_derogadas_etiquetas_y_pendientes()
    {
        var g = new CerebroGrafoDto(
            [
                new("missing:x", "missing", "Por crear", 1, null, "x"), new("tag:t", CerebroEnlaceTipos.Etiqueta, "#t", 1, null, "t"),
                Nota("Suelta"), Nota("Vieja", carpeta: "Leyes", derogada: true), Nota("Ley 100", 5, "Leyes/Salud"), Nota("Abecedario", 1, "Conceptos"),
            ], []);

        var lineas = Leer(g);

        var grupos = lineas[0].GetProperty("grupos").EnumerateArray().Select(x => x[0].GetString()).ToList();
        Assert.Equal(["Conceptos", "Leyes", "Sin carpeta", "Derogadas", "Etiquetas", "Pendientes de crear"], grupos);
        Assert.Equal(4, lineas[0].GetProperty("notas").GetInt32());
        // La mas conectada va primero, con su grupo y su carpeta completa.
        var primera = lineas[1].GetProperty("n")[0];
        Assert.Equal("Ley 100", primera[0].GetString());
        Assert.Equal("Leyes", grupos[primera[2].GetInt32()]);
        Assert.Equal("Leyes/Salud", lineas[0].GetProperty("carpetas")[primera[3].GetInt32()].GetString());
    }

    [Fact]
    public void Una_carpeta_que_acapara_se_parte_en_familias_con_su_nota_indice()
    {
        var notas = Enumerable.Range(1, 30).Select(i => Nota($"Decreto 780 de 2016 - parte {i:00}", 2, "Normas/2016/Decreto 780 de 2016 (partes)"))
            .Concat(Enumerable.Range(1, 25).Select(i => Nota($"Norma {i:00}", 1, "Normas/2016"))) // sin nota indice: no es familia
            .Append(Nota("Decreto 780 de 2016", 30, "Normas/2016")).Append(Nota("Tema - Salud", 9, "Temas")).ToList();

        var lineas = Leer(new CerebroGrafoDto(notas, []));

        var grupos = lineas[0].GetProperty("grupos").EnumerateArray().Select(g => (g[0].GetString(), g[2].GetInt32())).ToList();
        Assert.Equal([("Normas", 25), ("Temas", 1), ("Decreto 780 de 2016", 31)], grupos);
        // Sin una carpeta dominante no hay familias.
        var repartidas = notas.Concat(Enumerable.Range(1, 80).Select(i => Nota($"Concepto {i}", 0, "Conceptos"))).ToList();
        repartidas.AddRange(Enumerable.Range(1, 80).Select(i => Nota($"Otra {i}", 0, "Otras")));
        Assert.Equal(["Conceptos", "Normas", "Otras", "Temas"],
            Leer(new CerebroGrafoDto(repartidas, []))[0].GetProperty("grupos").EnumerateArray().Select(g => g[0].GetString()));
    }

    [Fact]
    public void Colores_no_dependen_de_las_derogadas_y_la_novena_carpeta_es_neutra()
    {
        var colores = CerebroMapa.Colores(Enumerable.Range(1, 9).Select(i => ((string?)$"C{i}/x", false)).Append(("B", true)));

        Assert.False(colores.ContainsKey("B"));
        Assert.Equal(8, colores.Values.Where(c => c != CerebroMapa.ColorNeutro).Distinct().Count());
        Assert.Equal(CerebroMapa.ColorNeutro, colores["C9"]);
    }
}
