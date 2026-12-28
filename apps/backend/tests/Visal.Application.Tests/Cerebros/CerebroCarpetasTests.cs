using System.IO.Compression;
using Visal.Application.Cerebros;

namespace Visal.Application.Tests.Cerebros;

/// <summary>IMP-155: carpetas de un cerebro (ruta limpia, contenedora del ZIP, arbol y marca de derogada).</summary>
public sealed class CerebroCarpetasTests
{
    private static readonly DateTimeOffset En = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    private static CerebroNotaResumenDto Nota(string titulo, string? carpeta)
        => new(Guid.NewGuid(), titulo, string.Empty, En, null, 0, 0, carpeta);

    [Theory]
    [InlineData(null, null)]
    [InlineData("  / ", null)]
    [InlineData("Normas", "Normas")]
    [InlineData(" Normas \\ 2025 / ", "Normas/2025")]
    public void Limpiar_deja_una_ruta_normal(string? entrada, string? esperado)
    {
        var (ruta, error) = CerebroCarpetas.Limpiar(entrada);
        Assert.Null(error);
        Assert.Equal(esperado, ruta);
    }

    [Theory]
    [InlineData("a|b")]
    [InlineData("a:b")]
    [InlineData("Normas/.oculta")]
    [InlineData("1/2/3/4/5/6/7/8/9")]
    public void Limpiar_rechaza_lo_que_no_se_puede_exportar(string entrada)
        => Assert.NotNull(CerebroCarpetas.Limpiar(entrada).Error);

    [Fact]
    public void Limpiar_rechaza_una_ruta_demasiado_larga()
        => Assert.NotNull(CerebroCarpetas.Limpiar(new string('x', CerebroCarpetas.MaxLength + 1)).Error);

    [Fact]
    public void La_carpeta_que_envuelve_el_zip_no_es_una_carpeta_del_cerebro()
    {
        var rutas = new[] { "Vault/00 Inicio.md", "Vault/Normas/2025/A.md", "Vault/img/foto.png" };
        var raiz = CerebroCarpetas.Contenedora(rutas);
        Assert.Equal("Vault", raiz);
        Assert.Null(CerebroCarpetas.DeArchivo(rutas[0], raiz));
        Assert.Equal("Normas/2025", CerebroCarpetas.DeArchivo(rutas[1], raiz));
        // Sin contenedora comun se conserva todo.
        Assert.Null(CerebroCarpetas.Contenedora(new[] { "Normas/A.md", "Temas/B.md" }));
        Assert.Null(CerebroCarpetas.Contenedora(new[] { "Inicio.md", "Normas/A.md" }));
        Assert.Equal("Normas", CerebroCarpetas.DeArchivo("Normas/A.md", null));
    }

    [Theory]
    [InlineData("Derogadas/1998", "texto", true)]
    [InlineData("Normas/derogada", "texto", true)]
    [InlineData("Normas/2025", "---\nestado: derogada\n---\ntexto", true)]
    [InlineData("Normas/2025", "---\r\ntipo: x\r\nestado: \"Derogado\"\r\n---\r\ntexto", true)]
    [InlineData("Normas/2025", "---\nestado: derogada_parcial\n---\ntexto", false)]
    [InlineData("Normas/2025", "---\nestado: vigente\n---\nestado: derogada", false)]
    [InlineData("No derogadas", "texto", false)]
    [InlineData(null, "Esta norma derogada se cita como antecedente", false)]
    public void EsDerogada_por_carpeta_o_por_encabezado(string? carpeta, string cuerpo, bool esperado)
        => Assert.Equal(esperado, CerebroCarpetas.EsDerogada(carpeta, cuerpo));

    [Fact]
    public void EstaEn_no_confunde_prefijos()
    {
        Assert.True(CerebroCarpetas.EstaEn("Normas/2025", "Normas"));
        Assert.True(CerebroCarpetas.EstaEn("normas", "Normas"));
        Assert.False(CerebroCarpetas.EstaEn("Normas viejas", "Normas"));
        Assert.False(CerebroCarpetas.EstaEn(null, "Normas"));
    }

    [Fact]
    public void Filas_cerradas_cuentan_lo_de_adentro_y_abiertas_muestran_los_anios_del_mas_reciente_al_mas_viejo()
    {
        var notas = new[] { Nota("Inicio", null), Nota("B", "Normas/2011"), Nota("A", "Normas/2011"), Nota("C", "Normas/2025"), Nota("T", "Temas") };

        var cerradas = CerebroCarpetas.Filas(notas, new HashSet<string>());
        Assert.Equal(new[] { "Normas:3", "Temas:1", "Inicio:0" }, cerradas.Select(f => $"{f.Nombre}:{f.Notas}"));

        var abiertas = CerebroCarpetas.Filas(notas, new HashSet<string> { "Normas", "Normas/2011" }, new[] { "Vacia/Hija" });
        Assert.Equal(new[] { "0 Normas", "1 2025", "1 2011", "2 A", "2 B", "0 Temas", "0 Vacia", "0 Inicio" }, abiertas.Select(f => $"{f.Nivel} {f.Nombre}"));
        Assert.Equal(0, abiertas.Single(f => f.Nombre == "Vacia").Notas);
    }

    [Fact]
    public void Exportar_e_importar_conserva_las_carpetas()
    {
        var notas = new[]
        {
            new CerebroExportNota("Inicio", "[[Acuerdo 91]]", En),
            new CerebroExportNota("Acuerdo 91", "texto", En, "Derogadas/1998"),
            new CerebroExportNota("Decreto 58", "texto", En, "Normas/2015")
        };
        var zip = CerebroVault.Construir("aseguramiento", notas, Array.Empty<CerebroExportAdjunto>());
        using (var archive = new ZipArchive(new MemoryStream(zip.Zip), ZipArchiveMode.Read))
        {
            Assert.Contains("aseguramiento/Derogadas/1998/Acuerdo 91.md", archive.Entries.Select(e => e.FullName));
        }
        var leido = CerebroVault.Leer(zip.Zip);
        Assert.Null(leido.Error);
        Assert.Equal(notas.Select(n => (n.Titulo, n.Carpeta)).OrderBy(x => x.Titulo), leido.Notas.Select(n => (n.Titulo, n.Carpeta)).OrderBy(x => x.Titulo));
    }
}
