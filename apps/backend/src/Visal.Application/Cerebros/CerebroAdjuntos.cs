using System.Text.RegularExpressions;

namespace Visal.Application.Cerebros;

/// <summary>
/// Reglas PURAS de los adjuntos del cerebro (portado de ECOREX MockupBrainAssets). Se guardan en la tabla
/// cerebro_adjuntos (nombre = el que usa Obsidian en <c>![[nombre]]</c>). Como se serviran INLINE en el mismo origen
/// de la app, solo se aceptan formatos sin contenido activo (imagenes rasterizadas y PDF) y se verifica la firma de
/// los bytes: nada de SVG ni HTML.
/// </summary>
public static class CerebroAdjuntos
{
    public const int MaxBytes = 10 * 1024 * 1024;
    public const int MaxPorImportacion = 2_000;
    public const int MaxNombreLength = 150;

    private static readonly Dictionary<string, string> Tipos = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".bmp"] = "image/bmp",
        [".pdf"] = "application/pdf"
    };

    /// <summary>Tipo MIME permitido por la extension, o null si no se acepta (svg, html, docx...).</summary>
    public static string? TipoMimePara(string? nombreArchivo)
        => Tipos.TryGetValue(Path.GetExtension(nombreArchivo ?? string.Empty), out var tipo) ? tipo : null;

    public static bool EsImagen(string? nombreArchivo) => TipoMimePara(nombreArchivo)?.StartsWith("image/", StringComparison.Ordinal) == true;

    /// <summary>La firma de los bytes coincide con el tipo declarado (evita un HTML renombrado a .png).</summary>
    public static bool CoincideFirma(byte[] bytes, string tipoMime)
    {
        if (bytes is null || bytes.Length < 4) { return false; }
        bool Empieza(params byte[] firma) => bytes.Length >= firma.Length && firma.Select((b, i) => bytes[i] == b).All(x => x);
        return tipoMime switch
        {
            "image/png" => Empieza(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A),
            "image/jpeg" => Empieza(0xFF, 0xD8, 0xFF),
            "image/gif" => Empieza(0x47, 0x49, 0x46, 0x38),
            "image/webp" => bytes.Length >= 12 && Empieza(0x52, 0x49, 0x46, 0x46) && bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50,
            "image/bmp" => Empieza(0x42, 0x4D),
            "application/pdf" => Empieza(0x25, 0x50, 0x44, 0x46),
            _ => false
        };
    }

    /// <summary>Nombre de archivo seguro: sin carpeta, sin caracteres de ruta/enlace, max 150 (conserva la extension).</summary>
    public static string? NombreSeguro(string? nombreArchivo)
    {
        var nombre = Path.GetFileName((nombreArchivo ?? string.Empty).Replace('\\', '/').Split('/').Last()).Trim();
        if (nombre.Length == 0) { return null; }
        var invalidos = Path.GetInvalidFileNameChars();
        nombre = new string(nombre.Select(c => invalidos.Contains(c) || c is '[' or ']' or '|' or '#' or '^' ? '-' : c).ToArray());
        if (nombre.Length > MaxNombreLength)
        {
            var ext = Path.GetExtension(nombre);
            nombre = nombre[..(MaxNombreLength - ext.Length)] + ext;
        }
        return nombre;
    }

    /// <summary>Nombre libre: si ya existe (sin mayusculas), agrega " (2)", " (3)"... antes de la extension.</summary>
    public static string NombreUnico(string nombre, ISet<string> ocupados)
    {
        if (!ocupados.Contains(nombre)) { return nombre; }
        var raiz = Path.GetFileNameWithoutExtension(nombre);
        var ext = Path.GetExtension(nombre);
        for (var i = 2; ; i++)
        {
            var candidato = $"{raiz} ({i}){ext}";
            if (!ocupados.Contains(candidato)) { return candidato; }
        }
    }

    /// <summary>
    /// Llaves (ver <see cref="Clave"/>) de los adjuntos que embebe una nota: <c>![[foto.png]]</c>,
    /// <c>![[foto.png|300]]</c> y <c>![alt](ruta/foto.png)</c>. Ignora el codigo y las imagenes externas (http/https).
    /// </summary>
    public static IReadOnlyList<string> Embebidos(string? cuerpo)
    {
        var texto = CerebroEnlaces.QuitarCodigo(cuerpo ?? string.Empty);
        var claves = new List<string>();
        foreach (Match m in CerebroEnlaces.WikiLink().Matches(texto))
        {
            if (m.Groups[1].Value != "!") { continue; }
            Agregar(CerebroEnlaces.SepararAlias(m.Groups[2].Value).Destino);
        }
        foreach (Match m in PatronImagenMd.Matches(texto))
        {
            var destino = m.Groups[1].Value;
            if (destino.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || destino.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) { continue; }
            Agregar(destino);
        }
        return claves;

        void Agregar(string referencia)
        {
            var clave = Clave(referencia);
            if (TipoMimePara(clave) is null) { return; }
            if (!claves.Contains(clave)) { claves.Add(clave); }
        }
    }

    private static readonly Regex PatronImagenMd = new(@"!\[[^\[\]\n]*\]\(<?([^\s()<>]+)>?\)", RegexOptions.Compiled);

    /// <summary>
    /// Llave con la que se busca un adjunto desde un enlace: el nombre del archivo, sin carpeta, sin mayusculas y con
    /// los %20 decodificados (Obsidian usa el nombre; el markdown estandar puede traer ruta y espacios codificados).
    /// </summary>
    public static string Clave(string? referencia)
    {
        var r = (referencia ?? string.Empty).Trim();
        var hash = r.IndexOfAny(new[] { '#', '?' });
        if (hash >= 0) { r = r[..hash]; }
        try { r = Uri.UnescapeDataString(r); } catch (UriFormatException) { }
        return r.Replace('\\', '/').Split('/').Last().Trim().ToLowerInvariant();
    }
}
