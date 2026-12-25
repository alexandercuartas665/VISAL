using System.IO.Compression;
using System.Text;
using Visal.Application.Cerebros;

namespace Visal.Application.Tests.Cerebros;

/// <summary>Cerebros (portado de ECOREX MockupBrainLinksTests): sintaxis de enlaces tipo Obsidian, adjuntos y lectura de un vault.</summary>
public class CerebroEnlacesTests
{
    [Fact]
    public void Analizar_ClasificaNotasYEtiquetas_IgnoraArchivosYPaginas()
    {
        var cuerpo = """
            # Decision de menu
            Ver [[Modulo de Radicacion]] y [[modulo de radicacion|el modulo]] (repetido).
            La pantalla [[rq01-dependencias.html]] ya no es destino; [[t00046]] es una nota mas.
            Seccion: [[Flujo PQRS#Paso 2]]. Carpeta: [[Archivo/Tablas de retencion]].
            Etiquetas #ux y #ux/menu pero no # titulo ni #123 ni C#.
            Adjunto ![[captura.png]] y [[diagrama.pdf]] no son notas.
            """;

        var enlaces = CerebroEnlaces.Analizar(cuerpo);

        Assert.Contains(enlaces, l => l is { Tipo: "note", Clave: "modulo de radicacion", Etiqueta: "Modulo de Radicacion" });
        Assert.Single(enlaces, l => l.Clave == "modulo de radicacion");
        Assert.DoesNotContain(enlaces, l => l.Clave.Contains("rq01"));
        Assert.Contains(enlaces, l => l is { Tipo: "note", Clave: "t00046" });
        Assert.Contains(enlaces, l => l is { Tipo: "note", Clave: "flujo pqrs" });
        Assert.Contains(enlaces, l => l is { Tipo: "note", Clave: "tablas de retencion" });
        Assert.Contains(enlaces, l => l is { Tipo: "tag", Clave: "ux" });
        Assert.Contains(enlaces, l => l is { Tipo: "tag", Clave: "ux/menu" });
        Assert.DoesNotContain(enlaces, l => l.Tipo == "tag" && (l.Clave == "123" || l.Clave == "titulo"));
        Assert.DoesNotContain(enlaces, l => l.Clave.Contains("captura") || l.Clave.Contains("diagrama"));
        Assert.All(enlaces, l => Assert.True(l.Tipo is "note" or "tag"));
    }

    [Fact]
    public void Analizar_IgnoraBloquesYCodigoEnLinea()
    {
        var cuerpo = "Antes [[Real]]\n```\n[[En bloque]] #nobloque\n```\nY `[[En linea]]` #si\n~~~js\n[[Otro bloque]]\n~~~\n";

        var enlaces = CerebroEnlaces.Analizar(cuerpo);

        Assert.Equal(new[] { "real", "si" }, enlaces.Select(l => l.Clave));
    }

    [Theory]
    [InlineData("  Mi   nota.md ", "Mi nota", null)]
    [InlineData("", null, "obligatorio")]
    [InlineData("Con [corchete]", null, "[ ]")]
    [InlineData("T00046", "T00046", null)]
    [InlineData("inicio.html", null, ".html")]
    [InlineData("Usuarios / Funcionarios", null, "/")]
    public void LimpiarTitulo_ValidaYNormaliza(string entrada, string? esperado, string? error)
    {
        var (titulo, err) = CerebroEnlaces.LimpiarTitulo(entrada);
        Assert.Equal(esperado, titulo);
        if (error is null) { Assert.Null(err); } else { Assert.Contains(error, err); }
    }

    [Fact]
    public void ReescribirEnlacesNota_ConservaSeccionAliasYCodigo()
    {
        var cuerpo = "[[Vieja]] y [[vieja#Parte|alias]] y [[Otra]] y `[[Vieja]]`";

        var resultado = CerebroEnlaces.ReescribirEnlacesNota(cuerpo, "vieja", "Nueva");

        Assert.Equal("[[Nueva]] y [[Nueva#Parte|alias]] y [[Otra]] y `[[Vieja]]`", resultado);
    }

    [Fact]
    public void PipeEscapadoDeTablas_ResuelveLaNota_YConservaElEscape()
    {
        // Obsidian escribe [[Nota\|alias]] dentro de las tablas para no partir la celda.
        var cuerpo = "| Modulo | Spec |\n|---|---|\n| Datos | [[Modelo de Datos\\|Modelo]] |\n| Sec | [[Flujo#Paso 2\\|paso]] |";

        var enlaces = CerebroEnlaces.Analizar(cuerpo);

        Assert.Contains(enlaces, l => l is { Tipo: "note", Clave: "modelo de datos", Etiqueta: "Modelo de Datos" });
        Assert.Contains(enlaces, l => l is { Tipo: "note", Clave: "flujo" });
        Assert.DoesNotContain(enlaces, l => l.Clave.EndsWith('\\'));

        var reescrito = CerebroEnlaces.ReescribirEnlacesNota(cuerpo, "modelo de datos", "Modelo ER");
        Assert.Contains("[[Modelo ER\\|Modelo]]", reescrito);
        Assert.Equal("Datos Modelo", CerebroEnlaces.Resumen("Datos [[Modelo de Datos\\|Modelo]]"));
        Assert.Equal(("Nota", "alias", "\\|"), CerebroEnlaces.SepararAlias("Nota\\|alias"));
        Assert.Equal(("Nota", "alias", "|"), CerebroEnlaces.SepararAlias("Nota|alias"));
        Assert.Equal(("Nota", (string?)null, ""), CerebroEnlaces.SepararAlias("Nota"));
    }

    [Fact]
    public void Resumen_OmiteLosAdjuntosEmbebidos()
        => Assert.Equal("Antes despues", CerebroEnlaces.Resumen("Antes\n\n![[azul.png|80]]\n\ndespues"));

    [Fact]
    public void Resumen_QuitaMarcasYUsaElAlias()
    {
        var s = CerebroEnlaces.Resumen("# Titulo\n\n**Hola** [[Nota|mundo]] y [[Otra]]\n```\ncodigo\n```");
        Assert.Equal("Titulo Hola mundo y Otra", s);
    }

    [Fact]
    public void LeerVault_TomaLosMd_IgnoraObsidianYAdjuntos_YDesambiguaDuplicados()
    {
        var zip = Zip(
            ("Vault/Inicio.md", "\uFEFFHola [[Ideas]]\r\nlinea 2"),
            ("Vault/Proyectos/Ideas.md", "Ideas #tema"),
            ("Vault/Archivo/Ideas.md", "Ideas viejas"),
            ("Vault/.obsidian/workspace.json", "{}"),
            ("Vault/img/foto.png", "no soy un png"),
            ("Vault/img/dibujo.svg", "<svg/>"),
            ("Vault/Raro [x].md", "nombre con corchetes"));

        var leido = CerebroVault.Leer(zip);

        Assert.Null(leido.Error);
        Assert.Equal(new[] { "Inicio", "Raro -x- (nota)", "Ideas", "Ideas (Proyectos)" }.OrderBy(t => t), leido.Notas.Select(n => n.Titulo).OrderBy(t => t));
        Assert.Equal("Hola [[Ideas]]\nlinea 2", leido.Notas.Single(n => n.Titulo == "Inicio").Cuerpo);
        // El SVG se ignora (contenido activo) y un .png falso se rechaza por su firma.
        Assert.Equal(1, leido.ArchivosIgnorados);
        Assert.Empty(leido.Adjuntos);
        Assert.Contains(leido.Avisos, w => w.Contains("foto.png") && w.Contains("no es un image/png valido"));
        Assert.Contains(leido.Avisos, w => w.Contains("repite el titulo"));
    }

    [Fact]
    public void LeerVault_ImagenesYPdf_ConFirmaValida_SonAdjuntos()
    {
        var zip = ZipBytes(
            ("v/Nota.md", Encoding.UTF8.GetBytes("![[foto.png|300]] y ![[Manual.pdf]]")),
            ("v/img/foto.png", Png),
            ("v/docs/Manual.pdf", Encoding.ASCII.GetBytes("%PDF-1.4 x")),
            ("v/otra/foto.png", Png));

        var leido = CerebroVault.Leer(zip);

        Assert.Null(leido.Error);
        Assert.Equal(new[] { "Manual.pdf", "foto.png" }, leido.Adjuntos.Select(a => a.Nombre).OrderBy(n => n, StringComparer.Ordinal));
        Assert.Equal(new[] { "application/pdf", "image/png" }, leido.Adjuntos.Select(a => a.TipoMime).OrderBy(t => t, StringComparer.Ordinal));
        Assert.Contains(leido.Avisos, w => w.Contains("repite el nombre de otro adjunto"));
    }

    [Theory]
    [InlineData("foto.PNG", "image/png")]
    [InlineData("scan.jpeg", "image/jpeg")]
    [InlineData("doc.pdf", "application/pdf")]
    [InlineData("logo.svg", null)]
    [InlineData("pagina.html", null)]
    [InlineData("hoja.xlsx", null)]
    public void Adjuntos_SoloFormatosSinContenidoActivo(string nombre, string? tipo)
        => Assert.Equal(tipo, CerebroAdjuntos.TipoMimePara(nombre));

    [Fact]
    public void Adjuntos_FirmaNombreSeguroYUnico()
    {
        Assert.True(CerebroAdjuntos.CoincideFirma(Png, "image/png"));
        Assert.False(CerebroAdjuntos.CoincideFirma(Encoding.ASCII.GetBytes("<html><script>"), "image/png"));
        Assert.Equal("a-b-.png", CerebroAdjuntos.NombreSeguro("C:\\x\\a[b].png"));
        var ocupados = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "foto.png", "foto (2).png" };
        Assert.Equal("FOTO (3).png", CerebroAdjuntos.NombreUnico("FOTO.png", ocupados));
        Assert.Equal("mi foto.png", CerebroAdjuntos.Clave("img/Mi%20Foto.png"));
    }

    [Fact]
    public void Embebidos_DevuelveLlavesDeAdjuntos_SinCodigoNiExternos()
    {
        var claves = CerebroAdjuntos.Embebidos(
            "![[Boceto.png|300]] ![[Manual.pdf]] ![[otra nota]] ![x](img/Mi%20Foto.png) ![y](https://web.test/a.png)\n" +
            "`![[en-codigo.png]]` ![[Boceto.png]] [[no-embebido.png]]");

        Assert.Equal(new[] { "boceto.png", "manual.pdf", "mi foto.png" }, claves);
    }

    [Fact]
    public void LeerVault_RechazaZipSinNotasOInvalido()
    {
        Assert.NotNull(CerebroVault.Leer(Zip(("a/b.png", "x"))).Error);
        Assert.NotNull(CerebroVault.Leer(new byte[] { 1, 2, 3 }).Error);
        Assert.NotNull(CerebroVault.Leer(Zip(("../fuera.md", "x"))).Error);
    }

    [Theory]
    [InlineData("Auditoria de Historias", "auditoria-de-historias")]
    [InlineData("  Criterios  IPS / 2026 ", "criterios-ips-2026")]
    [InlineData("---", "")]
    public void Slug_DesdeNombre(string nombre, string esperado)
        => Assert.Equal(esperado, CerebroSlug.Desde(nombre));

    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };

    private static byte[] ZipBytes(params (string Ruta, byte[] Contenido)[] entradas)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (ruta, contenido) in entradas)
            {
                using var s = archive.CreateEntry(ruta).Open();
                s.Write(contenido);
            }
        }
        return ms.ToArray();
    }

    private static byte[] Zip(params (string Ruta, string Contenido)[] entradas)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (ruta, contenido) in entradas)
            {
                using var w = new StreamWriter(archive.CreateEntry(ruta).Open(), new UTF8Encoding(false));
                w.Write(contenido);
            }
        }
        return ms.ToArray();
    }
}
