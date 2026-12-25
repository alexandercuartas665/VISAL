using Visal.Application.Cerebros;
using Xunit;

namespace Visal.Application.Tests.Cerebros;

/// <summary>IMP-150: ranking determinista de notas (normalizacion, stopwords, raiz ligera, pesos, bono de enlace, recorte).</summary>
public sealed class CerebroRelevanciaTests
{
    private static readonly Guid C1 = Guid.Parse("00000000-0000-0000-0000-0000000000c1");

    private static CerebroNotaCandidata Nota(string titulo, string cuerpo, int n, Guid? cerebro = null, int orden = 0)
        => new(Guid.Parse($"00000000-0000-0000-0000-{n:D12}"), cerebro ?? C1, orden, titulo, titulo.ToLowerInvariant(), cuerpo);

    [Fact]
    public void Normaliza_sin_tildes_minusculas_y_sin_simbolos()
    {
        Assert.Equal("diagnostico cie10 z251 ninos", CerebroRelevancia.Normalizar("  DIAGN\u00d3STICO: (CIE10) z251 - Ni\u00f1os!! "));
        Assert.Equal(string.Empty, CerebroRelevancia.Normalizar(null));
    }

    [Fact]
    public void Terminos_quitan_stopwords_y_palabras_cortas_y_se_deduplican_por_raiz()
    {
        var t = CerebroRelevancia.Terminos("El paciente y los pacientes de la terapia con dolor, dolores y el codigo Z25 y la I10");
        Assert.DoesNotContain("el", t);
        Assert.DoesNotContain("los", t);
        Assert.DoesNotContain("de", t);
        Assert.DoesNotContain("con", t);
        Assert.Single(t, x => x == CerebroRelevancia.Raiz("paciente"));
        Assert.Single(t, x => x == "dolor");
        Assert.Contains("z25", t);
        Assert.Contains("i10", t);
        Assert.Empty(CerebroRelevancia.Terminos("de la y el los con para que"));
    }

    [Theory]
    [InlineData("pacientes", "paciente")]
    [InlineData("lesiones", "lesion")]
    [InlineData("diagnosticos", "diagnostica")]
    [InlineData("dolores", "dolor")]
    public void Raiz_une_plural_y_genero(string a, string b) => Assert.Equal(CerebroRelevancia.Raiz(a), CerebroRelevancia.Raiz(b));

    [Fact]
    public void Titulo_pesa_mas_que_cuerpo_y_etiqueta_cuenta()
    {
        var terminos = CerebroRelevancia.Terminos("ulcera");
        var enTitulo = CerebroRelevancia.Puntuar(terminos, "Ulcera por presion", "Texto sin relacion.");
        var enCuerpo = CerebroRelevancia.Puntuar(terminos, "Curaciones", "Manejo de la \u00falcera.");
        var conEtiqueta = CerebroRelevancia.Puntuar(terminos, "Curaciones", "Protocolo #ulcera");
        Assert.Equal(CerebroRelevancia.PesoTitulo, enTitulo);
        Assert.Equal(CerebroRelevancia.PesoCuerpo, enCuerpo);
        // La etiqueta suma su peso y ademas su palabra aparece en el cuerpo.
        Assert.Equal(CerebroRelevancia.PesoEtiqueta + CerebroRelevancia.PesoCuerpo, conEtiqueta);
        Assert.True(enTitulo > enCuerpo);
        Assert.Equal(0, CerebroRelevancia.Puntuar(terminos, "Otra", "nada que ver"));
    }

    [Fact]
    public void Repeticiones_en_el_cuerpo_suman_con_tope()
    {
        var t = CerebroRelevancia.Terminos("glucometria");
        var una = CerebroRelevancia.Puntuar(t, "x", "glucometria");
        var muchas = CerebroRelevancia.Puntuar(t, "x", string.Join(' ', Enumerable.Repeat("glucometria", 50)));
        Assert.Equal(CerebroRelevancia.PesoCuerpo, una);
        Assert.Equal(CerebroRelevancia.PesoCuerpo + CerebroRelevancia.TopeCuerpoExtra * CerebroRelevancia.PesoCuerpoExtra, muchas);
    }

    [Fact]
    public void Ranking_es_determinista_y_da_bono_a_las_notas_enlazadas_desde_las_mejores()
    {
        var notas = new[]
        {
            Nota("Escala de Braden", "Riesgo de ulcera. Ver [[Cambios de posicion]].", 1),
            Nota("Cambios de posicion", "Cada dos horas.", 2),
            Nota("Nutricion", "Dieta hiperproteica.", 3),
            Nota("Ulcera por presion", "Clasificacion por estadios.", 4),
        };
        var t = CerebroRelevancia.Terminos("ulcera");
        var r1 = CerebroRelevancia.Rankear(notas, t);
        var r2 = CerebroRelevancia.Rankear(notas.Reverse(), t);
        Assert.Equal(r1.Select(x => x.Nota.Titulo), r2.Select(x => x.Nota.Titulo));
        Assert.Equal("Ulcera por presion", r1[0].Nota.Titulo);
        Assert.Equal("Escala de Braden", r1[1].Nota.Titulo);
        var enlazada = Assert.Single(r1, x => x.Nota.Titulo == "Cambios de posicion");
        Assert.True(enlazada.PorEnlace);
        Assert.Equal(CerebroRelevancia.BonoEnlace, enlazada.Puntaje);
        Assert.DoesNotContain(r1, x => x.Nota.Titulo == "Nutricion");
        Assert.Empty(CerebroRelevancia.Rankear(notas, Array.Empty<string>()));
    }

    [Fact]
    public void Empate_se_resuelve_por_orden_del_vinculo_y_titulo()
    {
        var otro = Guid.Parse("00000000-0000-0000-0000-0000000000c2");
        var notas = new[]
        {
            Nota("Beta", "sonda", 1, otro, orden: 1),
            Nota("Alfa", "sonda", 2, otro, orden: 1),
            Nota("Zeta", "sonda", 3, C1, orden: 0),
        };
        var r = CerebroRelevancia.Rankear(notas, CerebroRelevancia.Terminos("sonda"));
        Assert.Equal(new[] { "Zeta", "Alfa", "Beta" }, r.Select(x => x.Nota.Titulo));
    }

    [Fact]
    public void Estimar_tokens_es_chars_entre_cuatro_hacia_arriba()
    {
        Assert.Equal(0, CerebroRelevancia.EstimarTokens(""));
        Assert.Equal(1, CerebroRelevancia.EstimarTokens("abc"));
        Assert.Equal(1, CerebroRelevancia.EstimarTokens("abcd"));
        Assert.Equal(2, CerebroRelevancia.EstimarTokens("abcde"));
        Assert.Equal(250, CerebroRelevancia.EstimarTokens(new string('x', 1000)));
    }

    [Fact]
    public void Recortar_respeta_el_maximo_y_prefiere_cortar_en_salto_o_espacio()
    {
        var texto = "linea uno larga\nlinea dos larga\nlinea tres larga";
        Assert.Equal(texto, CerebroRelevancia.Recortar(texto, 500));
        var corto = CerebroRelevancia.Recortar(texto, 36);
        Assert.True(corto.Length <= 36);
        Assert.Equal("linea uno larga\nlinea dos larga", corto);
        var sinSaltos = CerebroRelevancia.Recortar(new string('a', 100), 40);
        Assert.Equal(40, sinSaltos.Length);
        Assert.Equal(string.Empty, CerebroRelevancia.Recortar("abc", 0));
    }
}
