using System.Text;
using Visal.Application.Cerebros;
using Xunit;

namespace Visal.Application.Tests.Cerebros;

/// <summary>El conteo en una pasada da EXACTAMENTE el puntaje de la version que separaba el texto palabra por palabra.</summary>
public sealed class CerebroContadorTests
{
    /// <summary>Version anterior de <see cref="CerebroRelevancia.Puntuar"/>: es la referencia.</summary>
    private static int PuntuarReferencia(IReadOnlyList<string> terminos, string titulo, string cuerpo)
    {
        if (terminos.Count == 0) { return 0; }
        var enTitulo = CerebroRelevancia.Palabras(titulo).Select(CerebroRelevancia.Raiz).ToHashSet(StringComparer.Ordinal);
        var enCuerpo = CerebroRelevancia.Palabras(cuerpo).Select(CerebroRelevancia.Raiz).GroupBy(p => p).ToDictionary(g => g.Key, g => g.Count());
        var etiquetas = CerebroEnlaces.Analizar(cuerpo).Where(e => e.Tipo == CerebroEnlaceTipos.Etiqueta)
            .SelectMany(e => CerebroRelevancia.Palabras(e.Clave)).Select(CerebroRelevancia.Raiz).ToHashSet(StringComparer.Ordinal);
        var total = 0;
        foreach (var t in terminos)
        {
            if (enTitulo.Contains(t)) { total += CerebroRelevancia.PesoTitulo; }
            if (etiquetas.Contains(t)) { total += CerebroRelevancia.PesoEtiqueta; }
            if (enCuerpo.TryGetValue(t, out var n))
            {
                total += CerebroRelevancia.PesoCuerpo + Math.Min(n - 1, CerebroRelevancia.TopeCuerpoExtra) * CerebroRelevancia.PesoCuerpoExtra;
            }
        }
        return total;
    }

    private static readonly string[] Piezas =
    {
        "paciente", "pacientes", "PACIENTE", "lesi\u00f3n", "lesiones", "lesio\u0301n", "ni\u00f1os", "nin\u0303o", "z25", "Z25.1", "art\u00edculo",
        "a", "as", "eso", "casas", "ulcera", "\u00dalceras", "super\u00adior", "\u01c4ep", "\ufb01n", "\u1e9e", "\u0130stmo", "\uac00\uac01", "\u00bd", "\u2167", "x\u00b2",
        "\ud83d\ude00", "\ud835\udc00", "\u0928\u093f", "\u4e2d\u6587", "#ulcera", "#lesi\u00f3n-piel", "#_z25", "#2024", "##", "#", "`#ulcera`", "```\n#ulcera\n```",
        "[[Paciente]]", "[[Nota#ulcera|ver]]", "![[ulcera.png]]", "#ulcera[[x]]piel", "estadisticamente-imposible"
    };

    private static readonly string[] Uniones = { " ", "\n", "", ".", ", ", "-", "/", "\t", "\u00a0", "\u0301", "\r\n" };

    [Fact]
    public void Mismo_puntaje_que_la_version_por_palabras_en_miles_de_textos()
    {
        var azar = new Random(20261229);
        string Texto(int max)
        {
            var sb = new StringBuilder();
            for (var i = azar.Next(max); i > 0; i--) { sb.Append(Piezas[azar.Next(Piezas.Length)]).Append(Uniones[azar.Next(Uniones.Length)]); }
            return sb.ToString();
        }
        var conPuntaje = 0;
        for (var n = 0; n < 6000; n++)
        {
            var terminos = CerebroRelevancia.Terminos(Texto(9));
            string titulo = Texto(4), cuerpo = Texto(30);
            var esperado = PuntuarReferencia(terminos, titulo, cuerpo);
            Assert.True(esperado == CerebroRelevancia.Puntuar(terminos, titulo, cuerpo), $"caso {n}: [{string.Join('|', terminos)}] / {titulo} / {cuerpo}");
            if (esperado > 0) { conPuntaje++; }
        }
        Assert.True(conPuntaje > 2000, $"pocos casos con puntaje: {conPuntaje}");
    }

    [Fact]
    public void Cada_caracter_se_normaliza_igual_que_en_Normalizar()
    {
        for (var i = 1; i < 0xFFFE; i++)
        {
            var ch = (char)i;
            if (char.IsSurrogate(ch)) { continue; }
            // El caracter en medio de una palabra: puede separar, omitirse o volverse letra.
            var texto = "ab" + ch + "cd";
            var palabras = CerebroRelevancia.Palabras(texto).Select(CerebroRelevancia.Raiz).Distinct().ToList();
            Assert.True(PuntuarReferencia(palabras, string.Empty, texto) == CerebroRelevancia.Puntuar(palabras, string.Empty, texto), $"U+{i:X4}");
        }
    }

    [Fact]
    public void Textos_vacios_y_palabras_mas_largas_que_los_terminos()
    {
        var t = CerebroRelevancia.Terminos("sonda");
        Assert.Equal(0, CerebroRelevancia.Puntuar(t, string.Empty, string.Empty));
        Assert.Equal(0, CerebroRelevancia.Puntuar(t, "x", "sondasondasonda"));
        Assert.Equal(CerebroRelevancia.PesoCuerpo, CerebroRelevancia.Puntuar(t, "x", "sondas"));
        Assert.Equal(0, CerebroRelevancia.Puntuar(Array.Empty<string>(), "sonda", "sonda"));
    }
}
