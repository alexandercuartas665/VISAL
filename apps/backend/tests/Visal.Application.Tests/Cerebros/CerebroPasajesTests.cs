using Visal.Application.Cerebros;
using Visal.Application.Tenancy;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Cerebros;

public class CerebroPasajesTests
{
    private static string Norma(params (int Articulo, string Texto)[] especiales)
        => string.Join("\n", Enumerable.Range(1, 300).Select(i =>
            especiales.FirstOrDefault(e => e.Articulo == i).Texto ?? $"Articulo {i}. Regla general de los prestadores de servicios de salud numero {i}."));

    [Fact]
    public void Los_trozos_juntos_son_el_texto_completo()
    {
        foreach (var texto in new[] { "", "corto", Norma(), new string('x', 10_000), string.Join(" ", Enumerable.Repeat("palabra", 3_000)), Norma() + "\n" + new string('y', 5_000) + "\nfin" })
        {
            var trozos = CerebroPasajes.Trocear(texto).ToList();
            Assert.Equal(texto, string.Concat(trozos.Select(t => t.Texto)));
            Assert.All(trozos, t => Assert.Equal(t.Texto, texto.Substring(t.Desde, t.Texto.Length)));
            Assert.All(trozos, t => Assert.InRange(t.Texto.Length, 1, CerebroPasajes.TamTrozo * 2 + 1));
        }
    }

    [Fact]
    public void Va_directo_al_pasaje_y_da_la_posicion_para_seguir()
    {
        var cuerpo = Norma((210, "Articulo 210. Las PLATAFORMAS tecnologicas de telemedicina cifran la informacion."));
        var p = CerebroPasajes.Buscar(new[] { ("Norma", cuerpo) }, "plataforma de telemedicina", 8_000);
        Assert.Contains("Articulo 210.", Assert.Single(p).Texto);
        Assert.StartsWith(p[0].Texto, cuerpo[p[0].Desde..]);
    }

    [Fact]
    public void Un_numeral_se_busca_tal_cual()
    {
        var cuerpo = Norma((40, "4.5. Otro asunto."), (150, "24.5. No cumplen las aplicaciones de mensajeria."), (260, "24.51. Otro mas."));
        var p = CerebroPasajes.Buscar(new[] { ("Norma", cuerpo) }, "24.5", 1_300);
        Assert.Contains("24.5. No cumplen", Assert.Single(p).Texto);
    }

    [Fact]
    public void Busca_en_todas_las_partes_respeta_el_tope_y_el_orden()
    {
        var partes = Enumerable.Range(1, 20).Select(i => ($"Norma - parte {i:D2} de 20", Norma((7, $"Articulo 7. Cifrado de la parte {i}.")))).ToList();
        var p = CerebroPasajes.Buscar(partes, "cifrado", 5_000);
        Assert.InRange(p.Count, 2, CerebroPasajes.MaxPasajes);
        Assert.True(p.Sum(x => x.Texto.Length) <= 5_000);
        Assert.Equal(p.Select(x => x.Titulo).OrderBy(t => t, StringComparer.Ordinal), p.Select(x => x.Titulo));
        Assert.Empty(CerebroPasajes.Buscar(partes, "inexistente", 5_000));
        Assert.Empty(CerebroPasajes.Buscar(partes, "de la", 5_000));
    }

    [Fact]
    public void El_costo_usa_la_tarifa_del_modelo_si_la_tiene()
    {
        Assert.Equal(0.27m, AiCostEstimator.Estimate(AiProvider.DeepSeek, 1_000_000, 0));
        Assert.Equal(0.27m, AiCostEstimator.Estimate(AiProvider.DeepSeek, 1_000_000, 0, "deepseek-flash"));
        Assert.Equal(2.64m, AiCostEstimator.Estimate(AiProvider.DeepSeek, 1_000_000, 1_000_000, "deepseek-v4-pro"));
    }
}
