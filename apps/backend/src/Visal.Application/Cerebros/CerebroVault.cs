using System.IO.Compression;
using System.Text;

namespace Visal.Application.Cerebros;

/// <summary>Nota a exportar (titulo y cuerpo markdown tal cual se guardan).</summary>
public sealed record CerebroExportNota(string Titulo, string Cuerpo, DateTimeOffset ActualizadaEn, string? Carpeta = null);

/// <summary>Adjunto a exportar (nombre y bytes).</summary>
public sealed record CerebroExportAdjunto(string Nombre, byte[] Contenido);

/// <summary>ZIP del vault ya armado.</summary>
/// <param name="Renombradas">Notas cuyo archivo no pudo llamarse igual que el titulo (caracteres invalidos en Windows
/// o repetidos): "titulo -> archivo". Sus <c>[[enlaces]]</c> se reescribieron en el ZIP para que Obsidian los resuelva.</param>
public sealed record CerebroExportZip(byte[] Zip, int Notas, int Adjuntos, IReadOnlyList<string> Renombradas);

/// <summary>Nota leida del vault.</summary>
/// <param name="Carpeta">Carpeta dentro del cerebro, sin la carpeta contenedora del ZIP. Null = raiz.</param>
public sealed record VaultNota(string Titulo, string Cuerpo, string Ruta, string? Carpeta = null);

/// <summary>Adjunto leido del vault (imagen o PDF ya validado por extension y firma).</summary>
public sealed record VaultAdjunto(string Nombre, string Ruta, string TipoMime, byte[] Contenido);

/// <summary>Resultado de leer un ZIP de vault. <see cref="Error"/> no nulo = el ZIP se rechaza completo.</summary>
public sealed record VaultLectura(string? Error, IReadOnlyList<VaultNota> Notas, int ArchivosIgnorados, IReadOnlyList<string> Avisos,
    IReadOnlyList<VaultAdjunto> Adjuntos);

/// <summary>
/// Vault de Obsidian (portado de ECOREX MockupBrainExport + ReadVault), PURO (sin BD) para probarlo con un ida y
/// vuelta. Exportar: <c>{slug}/{carpeta}/{Titulo}.md</c> (el titulo es el nombre del archivo, asi enlaza Obsidian) y
/// <c>{slug}/adjuntos/{nombre}</c> (Obsidian resuelve <c>![[nombre]]</c> por nombre en todo el vault).
/// </summary>
public static class CerebroVault
{
    public const string CarpetaAdjuntos = "adjuntos";
    public const int MaxCuerpoLength = 200_000;
    /// <summary>Tope del ZIP del vault (con imagenes).</summary>
    public const int MaxZipBytes = 80 * 1024 * 1024;
    public const int MaxNotasPorVault = 3_000;
    public const int MaxEntradas = 10_000;

    /// <summary>Caracteres que el titulo admite pero un nombre de archivo de Windows no.</summary>
    private static readonly char[] CaracteresArchivoInvalidos = { ':', '*', '?', '"', '<', '>' };

    private static readonly HashSet<string> NombresReservados = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    // ------------------------------------------------------------------ exportar

    /// <summary>Nombre de archivo (sin .md) para el titulo: igual al titulo salvo caracteres que Windows no acepta.</summary>
    public static string TituloArchivo(string titulo)
    {
        var sb = new StringBuilder(titulo.Length);
        foreach (var ch in titulo)
        {
            sb.Append(char.IsControl(ch) || Array.IndexOf(CaracteresArchivoInvalidos, ch) >= 0 ? '-' : ch);
        }
        var nombre = sb.ToString().Trim().TrimEnd('.', ' ');
        if (nombre.Length == 0) { nombre = "nota"; }
        if (NombresReservados.Contains(nombre)) { nombre += " (nota)"; }
        return nombre;
    }

    /// <summary>Arma el ZIP. Notas en orden de titulo; los adjuntos con nombre repetido (sin mayusculas) se omiten.</summary>
    public static CerebroExportZip Construir(string slug, IReadOnlyList<CerebroExportNota> notas, IReadOnlyList<CerebroExportAdjunto> adjuntos,
        IReadOnlyList<string>? avisos = null)
    {
        var raiz = string.IsNullOrWhiteSpace(slug) ? "cerebro" : slug.Trim();
        var ordenadas = notas.OrderBy(n => n.Titulo, StringComparer.OrdinalIgnoreCase).ToList();

        // 1) Nombre de archivo por nota (unico sin mayusculas, como en Windows/macOS).
        var ocupados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var archivos = new List<(CerebroExportNota Nota, string Archivo)>(ordenadas.Count);
        var renombradas = new List<string>();
        foreach (var n in ordenadas)
        {
            var baseNombre = TituloArchivo(n.Titulo);
            var archivo = baseNombre;
            for (var i = 2; !ocupados.Add(archivo); i++) { archivo = $"{baseNombre} ({i})"; }
            archivos.Add((n, archivo));
            if (!string.Equals(archivo, n.Titulo, StringComparison.Ordinal)) { renombradas.Add($"{n.Titulo} -> {archivo}.md"); }
        }

        // 2) Si una nota cambio de nombre, los [[enlaces]] que la nombran pasan al nombre del archivo.
        var cuerpos = archivos.Select(f => f.Nota.Cuerpo.Replace("\r\n", "\n")).ToArray();
        foreach (var (nota, archivo) in archivos.Where(f => !string.Equals(f.Archivo, f.Nota.Titulo, StringComparison.Ordinal)))
        {
            var claveVieja = CerebroEnlaces.NormalizarTitulo(nota.Titulo);
            for (var i = 0; i < cuerpos.Length; i++) { cuerpos[i] = CerebroEnlaces.ReescribirEnlacesNota(cuerpos[i], claveVieja, archivo); }
        }

        using var ms = new MemoryStream();
        var totalAdjuntos = 0;
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var i = 0; i < archivos.Count; i++)
            {
                var carpeta = CarpetaArchivo(archivos[i].Nota.Carpeta);
                var entry = zip.CreateEntry($"{raiz}/{carpeta}{archivos[i].Archivo}.md", CompressionLevel.Optimal);
                entry.LastWriteTime = Acotar(archivos[i].Nota.ActualizadaEn);
                using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                w.Write(cuerpos[i]);
            }

            var nombresAdjuntos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in adjuntos.OrderBy(a => a.Nombre, StringComparer.OrdinalIgnoreCase))
            {
                if (!nombresAdjuntos.Add(a.Nombre)) { continue; }
                var entry = zip.CreateEntry($"{raiz}/{CarpetaAdjuntos}/{a.Nombre}", CompressionLevel.Fastest);
                using var s = entry.Open();
                s.Write(a.Contenido);
                totalAdjuntos++;
            }

            var aviso = new List<string>();
            if (renombradas.Count > 0)
            {
                aviso.Add("Notas cuyo archivo no se llama igual que su titulo (caracteres no validos en un nombre de archivo o repetidos):");
                aviso.AddRange(renombradas.Select(r => "- " + r));
            }
            if (avisos is { Count: > 0 })
            {
                if (aviso.Count > 0) { aviso.Add(string.Empty); }
                aviso.Add("Avisos:");
                aviso.AddRange(avisos.Select(x => "- " + x));
            }
            if (aviso.Count > 0)
            {
                using var w = new StreamWriter(zip.CreateEntry($"{raiz}/LEEME-exportacion.txt").Open(), new UTF8Encoding(false));
                w.Write(string.Join("\n", aviso) + "\n");
            }
        }
        return new CerebroExportZip(ms.ToArray(), archivos.Count, totalAdjuntos, renombradas);
    }

    /// <summary>Carpeta de la nota como prefijo dentro del ZIP ("Normas/2025/"), con nombres validos en Windows. "" = raiz.</summary>
    private static string CarpetaArchivo(string? carpeta)
        => CerebroCarpetas.Tolerante(carpeta) is { } c ? string.Concat(c.Split('/').Select(s => TituloArchivo(s) + "/")) : string.Empty;

    /// <summary>El formato ZIP solo guarda fechas entre 1980 y 2107.</summary>
    private static DateTimeOffset Acotar(DateTimeOffset d)
    {
        var min = new DateTimeOffset(1980, 1, 2, 0, 0, 0, TimeSpan.Zero);
        return d < min ? min : d;
    }

    // ------------------------------------------------------------------ leer (importar)

    /// <summary>
    /// Lee los .md de un ZIP de vault de Obsidian: el titulo es el nombre del archivo (asi enlaza Obsidian). Ignora la
    /// carpeta .obsidian, ocultos y __MACOSX; las imagenes y PDF validos son adjuntos. Si dos archivos de carpetas
    /// distintas se llaman igual, el segundo se titula "Nombre (carpeta)" y se avisa.
    /// </summary>
    public static VaultLectura Leer(byte[] zip)
    {
        if (zip is null || zip.Length == 0) { return Falla("El archivo esta vacio."); }
        if (zip.Length > MaxZipBytes) { return Falla($"El ZIP supera {MaxZipBytes / (1024 * 1024)} MB."); }
        var notas = new List<VaultNota>();
        var avisos = new List<string>();
        var claves = new HashSet<string>(StringComparer.Ordinal);
        var adjuntos = new List<VaultAdjunto>();
        var nombresAdjuntos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rutas = new List<string>();
        var rutasNotas = new List<string>();
        var ignorados = 0;
        try
        {
            using var archive = new ZipArchive(new MemoryStream(zip, writable: false), ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntradas) { return Falla($"El ZIP tiene mas de {MaxEntradas} entradas."); }
            foreach (var e in archive.Entries.OrderBy(e => e.FullName.Count(c => c == '/' || c == '\\')).ThenBy(e => e.FullName, StringComparer.Ordinal))
            {
                var ruta = NormalizarEntrada(e.FullName);
                if (ruta is null) { return Falla($"Ruta no permitida en el ZIP: '{e.FullName}'."); }
                if (ruta.Length == 0 || ruta.EndsWith('/')) { continue; }
                if (EsRutaOculta(ruta)) { continue; }
                rutas.Add(ruta);
                if (!ruta.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
                {
                    // Imagenes y PDF del vault son adjuntos (los embebe ![[nombre]]).
                    var tipo = CerebroAdjuntos.TipoMimePara(ruta);
                    if (tipo is null) { ignorados++; continue; }
                    if (adjuntos.Count >= CerebroAdjuntos.MaxPorImportacion) { avisos.Add($"'{ruta}': tope de {CerebroAdjuntos.MaxPorImportacion} adjuntos; se omitio."); continue; }
                    if (e.Length > CerebroAdjuntos.MaxBytes) { avisos.Add($"'{ruta}' supera {CerebroAdjuntos.MaxBytes / (1024 * 1024)} MB; se omitio."); continue; }
                    var nombreAdjunto = CerebroAdjuntos.NombreSeguro(ruta)!;
                    if (!nombresAdjuntos.Add(nombreAdjunto)) { avisos.Add($"'{ruta}' repite el nombre de otro adjunto ('{nombreAdjunto}'); se omitio."); continue; }
                    byte[] bytes;
                    using (var ms = new MemoryStream())
                    {
                        using (var s = e.Open()) { s.CopyTo(ms); }
                        bytes = ms.ToArray();
                    }
                    if (!CerebroAdjuntos.CoincideFirma(bytes, tipo)) { avisos.Add($"'{ruta}' no es un {tipo} valido; se omitio."); continue; }
                    adjuntos.Add(new VaultAdjunto(nombreAdjunto, ruta, tipo, bytes));
                    continue;
                }
                if (notas.Count >= MaxNotasPorVault) { return Falla($"El vault trae mas de {MaxNotasPorVault} notas (tope por importacion)."); }
                if (e.Length > MaxCuerpoLength * 4L) { avisos.Add($"'{ruta}' es demasiado grande; se omitio."); continue; }

                string cuerpo;
                using (var reader = new StreamReader(e.Open(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
                {
                    cuerpo = reader.ReadToEnd().Replace("\r\n", "\n");
                }
                if (cuerpo.Length > MaxCuerpoLength) { avisos.Add($"'{ruta}' supera {MaxCuerpoLength:N0} caracteres; se omitio."); continue; }

                var nombre = Path.GetFileNameWithoutExtension(ruta);
                var (titulo, error) = CerebroEnlaces.LimpiarTitulo(nombre);
                if (error is not null)
                {
                    // Nombres con caracteres reservados: se limpian para no perder la nota.
                    (titulo, error) = CerebroEnlaces.LimpiarTitulo(CerebroEnlaces.TituloSeguro(nombre) + " (nota)");
                    if (error is not null) { avisos.Add($"'{ruta}': {error} Se omitio."); continue; }
                    avisos.Add($"'{ruta}' se importo como '{titulo}' (el nombre tenia caracteres reservados).");
                }
                if (!claves.Add(CerebroEnlaces.NormalizarTitulo(titulo)))
                {
                    var carpeta = ruta.Contains('/') ? ruta[..ruta.LastIndexOf('/')].Split('/').Last() : "raiz";
                    var alterno = CerebroEnlaces.LimpiarTitulo($"{titulo} ({carpeta})").Titulo;
                    if (alterno is null || !claves.Add(CerebroEnlaces.NormalizarTitulo(alterno)))
                    {
                        avisos.Add($"'{ruta}' repite el titulo '{titulo}'; se omitio.");
                        continue;
                    }
                    avisos.Add($"'{ruta}' repite el titulo '{titulo}'; se importo como '{alterno}'.");
                    titulo = alterno;
                }
                notas.Add(new VaultNota(titulo!, cuerpo, ruta.Length > 400 ? ruta[^400..] : ruta));
                rutasNotas.Add(ruta);
            }
        }
        catch (InvalidDataException)
        {
            return Falla("El archivo no es un ZIP valido.");
        }
        if (notas.Count == 0) { return Falla("El ZIP no trae notas .md."); }
        // La carpeta que envuelve todo el vault en el ZIP no es una carpeta del cerebro.
        var contenedora = CerebroCarpetas.Contenedora(rutas);
        for (var i = 0; i < notas.Count; i++) { notas[i] = notas[i] with { Carpeta = CerebroCarpetas.DeArchivo(rutasNotas[i], contenedora) }; }
        if (ignorados > 0) { avisos.Add($"Se ignoraron {ignorados} archivos que no son notas .md ni adjuntos permitidos (imagenes PNG/JPG/GIF/WEBP/BMP o PDF)."); }
        return new VaultLectura(null, notas, ignorados, avisos, adjuntos);

        static VaultLectura Falla(string error) => new(error, Array.Empty<VaultNota>(), 0, Array.Empty<string>(), Array.Empty<VaultAdjunto>());
    }

    /// <summary>Normaliza una entrada del ZIP a ruta relativa con '/'. Null si es insegura (absoluta o con '..').</summary>
    public static string? NormalizarEntrada(string nombreCompleto)
    {
        var p = (nombreCompleto ?? string.Empty).Replace('\\', '/');
        if (p.StartsWith('/') || (p.Length > 1 && p[1] == ':')) { return null; }
        var segmentos = p.Split('/');
        if (segmentos.Any(s => s == "..")) { return null; }
        return string.Join('/', segmentos.Where(s => s != "."));
    }

    /// <summary>True si algun segmento es oculto (empieza por '.') o es basura de macOS.</summary>
    public static bool EsRutaOculta(string ruta)
        => ruta.Split('/').Any(s => s.StartsWith('.') || string.Equals(s, "__MACOSX", StringComparison.OrdinalIgnoreCase));
}
