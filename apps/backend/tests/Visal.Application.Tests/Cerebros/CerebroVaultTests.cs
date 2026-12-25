using System.IO.Compression;
using Visal.Application.Cerebros;

namespace Visal.Application.Tests.Cerebros;

/// <summary>Exportar el cerebro como vault de Obsidian y titulo al restaurar desde la papelera (portado de ECOREX MockupBrainExportTests).</summary>
public class CerebroVaultTests
{
    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
    private static readonly DateTimeOffset En = new(2026, 11, 18, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Construir_IdaYVuelta_ConLeer_ConservaNotasEnlacesYAdjuntos()
    {
        var notas = new[]
        {
            new CerebroExportNota("Inicio", "Ver [[Ideas]] y [[Criterios]] #tema\n![[boceto.png|300]]", En),
            new CerebroExportNota("Ideas", "- [ ] [[Inicio]]", En)
        };
        var adjuntos = new[] { new CerebroExportAdjunto("boceto.png", Png), new CerebroExportAdjunto("Manual.pdf", "%PDF-1.4 x"u8.ToArray()) };

        var zip = CerebroVault.Construir("auditoria-hc", notas, adjuntos);

        Assert.Equal(2, zip.Notas);
        Assert.Equal(2, zip.Adjuntos);
        Assert.Empty(zip.Renombradas);
        Assert.Equal(new[] { "auditoria-hc/Ideas.md", "auditoria-hc/Inicio.md", "auditoria-hc/adjuntos/Manual.pdf", "auditoria-hc/adjuntos/boceto.png" },
            Entradas(zip.Zip).OrderBy(e => e, StringComparer.Ordinal));

        var leido = CerebroVault.Leer(zip.Zip);
        Assert.Null(leido.Error);
        Assert.Equal(0, leido.ArchivosIgnorados);
        Assert.Equal(notas.Select(n => (n.Titulo, n.Cuerpo)).OrderBy(t => t.Titulo), leido.Notas.Select(n => (n.Titulo, n.Cuerpo)).OrderBy(t => t.Titulo));
        Assert.Equal(new[] { "Manual.pdf", "boceto.png" }, leido.Adjuntos.Select(a => a.Nombre).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public void Construir_TitulosQueWindowsNoAcepta_RenombraArchivoYReescribeEnlaces()
    {
        var notas = new[]
        {
            new CerebroExportNota("Hora: 10am?", "reunion", En),
            new CerebroExportNota("Hora- 10am-", "otra que ya se llamaba asi", En),
            new CerebroExportNota("CON", "nombre reservado", En),
            new CerebroExportNota("Indice", "[[Hora: 10am?]] [[hora: 10am?#Agenda|la reunion]] [[CON]] `[[Hora: 10am?]]`", En)
        };

        var zip = CerebroVault.Construir("demo", notas, Array.Empty<CerebroExportAdjunto>());

        Assert.Contains("Hora: 10am? -> Hora- 10am- (2).md", zip.Renombradas);
        Assert.Contains("CON -> CON (nota).md", zip.Renombradas);
        Assert.Contains("demo/LEEME-exportacion.txt", Entradas(zip.Zip));
        var leido = CerebroVault.Leer(zip.Zip);
        Assert.Equal("[[Hora- 10am- (2)]] [[Hora- 10am- (2)#Agenda|la reunion]] [[CON (nota)]] `[[Hora: 10am?]]`",
            leido.Notas.Single(n => n.Titulo == "Indice").Cuerpo);
        Assert.Equal("otra que ya se llamaba asi", leido.Notas.Single(n => n.Titulo == "Hora- 10am-").Cuerpo);
    }

    [Theory]
    [InlineData("Normal", "Normal")]
    [InlineData("a<b>c*d\"e", "a-b-c-d-e")]
    [InlineData("Final.", "Final")]
    [InlineData("aux", "aux (nota)")]
    public void TituloArchivo_LimpiaSoloLoQueWindowsNoAcepta(string titulo, string esperado)
        => Assert.Equal(esperado, CerebroVault.TituloArchivo(titulo));

    [Fact]
    public void TituloRestaurado_ConservaElTitulo_OAgregaRestaurada()
    {
        Assert.Equal("Idea", CerebroNotasService.TituloRestaurado("Idea", new HashSet<string>()));
        Assert.Equal("Idea (restaurada)", CerebroNotasService.TituloRestaurado("Idea", new HashSet<string> { "idea" }));
        Assert.Equal("Idea (restaurada 2)", CerebroNotasService.TituloRestaurado("Idea", new HashSet<string> { "idea", "idea (restaurada)" }));
        var largo = new string('x', 200);
        var r = CerebroNotasService.TituloRestaurado(largo, new HashSet<string> { largo });
        Assert.Equal(200, r.Length);
        Assert.EndsWith(" (restaurada)", r);
    }

    private static List<string> Entradas(byte[] zip)
    {
        using var archive = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read);
        return archive.Entries.Select(e => e.FullName).ToList();
    }
}
