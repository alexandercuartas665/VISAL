using System.Text;
using System.Text.RegularExpressions;

namespace Visal.Application.Cerebros;

/// <summary>Tipos de destino de un enlace del cerebro (valor guardado en cerebro_nota_enlaces.tipo_destino).</summary>
public static class CerebroEnlaceTipos
{
    public const string Nota = "note";
    public const string Etiqueta = "tag";
}

/// <summary>Enlace encontrado en el cuerpo de una nota.</summary>
/// <param name="Tipo">note | tag.</param>
/// <param name="Clave">Llave de resolucion: titulo normalizado o etiqueta en minusculas.</param>
/// <param name="Etiqueta">Como se escribio el destino (titulo original o etiqueta).</param>
public sealed record CerebroEnlace(string Tipo, string Clave, string Etiqueta);

/// <summary>
/// Parser PURO de la sintaxis del cerebro (portado de ECOREX MockupBrainLinks), compatible con Obsidian:
/// <c>[[Titulo]]</c>, <c>[[Titulo|texto visible]]</c>, <c>[[Titulo#Seccion]]</c> -> nota; <c>#etiqueta</c> -> etiqueta.
/// Los bloques e intervalos de codigo no generan enlaces. Los embebidos de adjuntos (<c>![[imagen.png]]</c>) y los
/// enlaces a archivos (adjuntos o paginas .html, que en VISAL no existen como destino) se ignoran.
/// </summary>
public static partial class CerebroEnlaces
{
    public const int MaxTituloLength = 200;

    [GeneratedRegex(@"(!?)\[\[([^\[\]\r\n]+?)\]\]")]
    public static partial Regex WikiLink();

    [GeneratedRegex(@"(?<![\p{L}\p{N}_&/#\]])#([\p{L}\p{N}_][\p{L}\p{N}_\-/]*)")]
    public static partial Regex PatronEtiqueta();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacios();

    private static readonly string[] ExtensionesPagina = { ".html", ".htm" };

    /// <summary>Extensiones que en Obsidian son archivos (no notas): sus enlaces se ignoran.</summary>
    private static readonly HashSet<string> ExtensionesArchivo = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".svg", ".webp", ".bmp", ".pdf", ".mp3", ".mp4", ".webm", ".wav", ".ogg",
        ".m4a", ".mov", ".canvas", ".excalidraw", ".zip", ".xlsx", ".docx", ".pptx", ".csv", ".json", ".txt",
        ".html", ".htm"
    };

    /// <summary>Caracteres que no van en un titulo: los de la sintaxis de enlaces y los separadores de carpeta.</summary>
    public static readonly char[] CaracteresReservados = { '[', ']', '|', '#', '^', '/', '\\' };

    /// <summary>Llave de un titulo: espacios colapsados, sin .md final, minusculas (invariante).</summary>
    public static string NormalizarTitulo(string? titulo)
    {
        var t = Espacios().Replace((titulo ?? string.Empty).Trim(), " ");
        if (t.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) { t = t[..^3].TrimEnd(); }
        return t.ToLowerInvariant();
    }

    /// <summary>Titulo limpio para guardar (espacios colapsados, max 200) o el error de validacion.</summary>
    public static (string? Titulo, string? Error) LimpiarTitulo(string? titulo)
    {
        var t = Espacios().Replace((titulo ?? string.Empty).Trim(), " ");
        if (t.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) { t = t[..^3].TrimEnd(); }
        if (t.Length == 0) { return (null, "El titulo es obligatorio."); }
        if (t.Length > MaxTituloLength) { return (null, $"El titulo admite maximo {MaxTituloLength} caracteres."); }
        if (t.IndexOfAny(CaracteresReservados) >= 0) { return (null, "El titulo no puede llevar [ ] | # ^ / \\ (se usan en los enlaces y carpetas)."); }
        if (EsDestinoPagina(t)) { return (null, "Un titulo terminado en .html se confunde con un archivo."); }
        return (t, null);
    }

    /// <summary>Reemplaza los caracteres reservados por guion (titulos generados: archivos importados).</summary>
    public static string TituloSeguro(string? crudo)
        => new((crudo ?? string.Empty).Select(c => Array.IndexOf(CaracteresReservados, c) >= 0 ? '-' : c).ToArray());

    /// <summary>
    /// Separa el destino y el alias de un <c>[[...]]</c>. Acepta el pipe escapado <c>\|</c> que Obsidian escribe
    /// dentro de las tablas (<c>[[Nota\|texto]]</c>). <paramref name="interior"/> es el texto entre los corchetes;
    /// Separador es "", "|" o "\|".
    /// </summary>
    public static (string Destino, string? Alias, string Separador) SepararAlias(string interior)
    {
        interior ??= string.Empty;
        var pipe = interior.IndexOf('|');
        if (pipe < 0) { return (interior, null, string.Empty); }
        var escapado = pipe > 0 && interior[pipe - 1] == '\\';
        var destino = escapado ? interior[..(pipe - 1)] : interior[..pipe];
        return (destino, interior[(pipe + 1)..], escapado ? "\\|" : "|");
    }

    public static bool EsDestinoPagina(string destino)
        => ExtensionesPagina.Any(e => destino.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    /// <summary>Clasifica el destino de un <c>[[...]]</c> (sin alias). Null si no es enlazable (archivo, vacio).</summary>
    public static CerebroEnlace? Clasificar(string destinoCrudo)
    {
        var destino = (destinoCrudo ?? string.Empty).Trim();
        var hash = destino.IndexOf('#');
        if (hash >= 0) { destino = destino[..hash].TrimEnd(); }
        if (destino.Length == 0) { return null; }

        var ext = Path.GetExtension(destino);
        if (ext.Length > 0 && ExtensionesArchivo.Contains(ext)) { return null; }

        // Obsidian admite rutas "carpeta/Nota": la nota se identifica por su nombre.
        var slash = destino.LastIndexOf('/');
        if (slash >= 0) { destino = destino[(slash + 1)..].Trim(); }
        var clave = NormalizarTitulo(destino);
        if (clave.Length == 0 || clave.Length > MaxTituloLength) { return null; }
        var etiqueta = Espacios().Replace(destino, " ");
        if (etiqueta.EndsWith(".md", StringComparison.OrdinalIgnoreCase)) { etiqueta = etiqueta[..^3].TrimEnd(); }
        return new CerebroEnlace(CerebroEnlaceTipos.Nota, clave, etiqueta);
    }

    /// <summary>Todos los enlaces distintos (por tipo y llave) del cuerpo, en orden de aparicion.</summary>
    public static IReadOnlyList<CerebroEnlace> Analizar(string? cuerpo)
    {
        var resultado = new List<CerebroEnlace>();
        var vistos = new HashSet<(string, string)>();
        var texto = QuitarCodigo(cuerpo ?? string.Empty);

        foreach (Match m in WikiLink().Matches(texto))
        {
            if (m.Groups[1].Value == "!") { continue; }
            var enlace = Clasificar(SepararAlias(m.Groups[2].Value).Destino);
            if (enlace is not null && vistos.Add((enlace.Tipo, enlace.Clave))) { resultado.Add(enlace); }
        }

        // Las etiquetas se buscan fuera de los [[...]] (un "#" dentro del enlace es una seccion).
        var sinEnlaces = WikiLink().Replace(texto, " ");
        foreach (Match m in PatronEtiqueta().Matches(sinEnlaces))
        {
            var tag = m.Groups[1].Value.TrimEnd('/', '-');
            if (tag.Length == 0 || tag.All(char.IsDigit) || tag.Length > 100) { continue; }
            var clave = tag.ToLowerInvariant();
            if (vistos.Add((CerebroEnlaceTipos.Etiqueta, clave))) { resultado.Add(new CerebroEnlace(CerebroEnlaceTipos.Etiqueta, clave, tag)); }
        }
        return resultado;
    }

    /// <summary>
    /// Reemplaza los enlaces a la nota <paramref name="claveVieja"/> por <paramref name="tituloNuevo"/>, conservando la
    /// seccion (<c>#...</c>) y el alias (<c>|...</c>). No toca los bloques de codigo. Devuelve el cuerpo (igual si no
    /// hubo cambios).
    /// </summary>
    public static string ReescribirEnlacesNota(string cuerpo, string claveVieja, string tituloNuevo)
    {
        if (string.IsNullOrEmpty(cuerpo)) { return cuerpo ?? string.Empty; }
        var codigo = RangosCodigo(cuerpo);
        return WikiLink().Replace(cuerpo, m =>
        {
            if (m.Groups[1].Value == "!" || codigo.Any(r => m.Index >= r.Inicio && m.Index < r.Fin)) { return m.Value; }
            var (destino, alias, separador) = SepararAlias(m.Groups[2].Value);
            var enlace = Clasificar(destino);
            if (enlace is null || enlace.Tipo != CerebroEnlaceTipos.Nota || enlace.Clave != claveVieja) { return m.Value; }
            var hash = destino.IndexOf('#');
            var seccion = hash >= 0 ? destino[hash..] : string.Empty;
            // Conserva el separador original ("\|" dentro de tablas) para no romper la fila.
            return "[[" + tituloNuevo + seccion + separador + (alias ?? string.Empty) + "]]";
        });
    }

    /// <summary>Resumen corto (texto plano) para listas y backlinks.</summary>
    public static string Resumen(string? cuerpo, int max = 160)
    {
        var texto = QuitarCodigo(cuerpo ?? string.Empty);
        var sb = new StringBuilder();
        foreach (var crudo in texto.Split('\n'))
        {
            var linea = crudo.Trim().TrimStart('#', '>', '-', '*', ' ').Trim();
            if (linea.Length == 0 || linea == "---") { continue; }
            if (sb.Length > 0) { sb.Append(' '); }
            sb.Append(linea);
            if (sb.Length >= max) { break; }
        }
        var s = WikiLink().Replace(sb.ToString(), m =>
        {
            // Adjunto embebido (![[img.png|300]]): no es texto (el alias es el ancho).
            if (m.Groups[1].Value == "!") { return string.Empty; }
            var (destino, alias, _) = SepararAlias(m.Groups[2].Value);
            return alias ?? destino;
        });
        s = Regex.Replace(s, " {2,}", " ").Trim();
        s = s.Replace("**", string.Empty).Replace("__", string.Empty);
        return s.Length > max ? s[..max].TrimEnd() + "..." : s;
    }

    /// <summary>Quita bloques ``` y ~~~ y codigo en linea (`...`), conservando los saltos de linea.</summary>
    public static string QuitarCodigo(string cuerpo)
    {
        var rangos = RangosCodigo(cuerpo);
        if (rangos.Count == 0) { return cuerpo; }
        var chars = cuerpo.ToCharArray();
        foreach (var (inicio, fin) in rangos)
        {
            for (var i = inicio; i < fin; i++)
            {
                if (chars[i] != '\n' && chars[i] != '\r') { chars[i] = ' '; }
            }
        }
        return new string(chars);
    }

    /// <summary>Rangos [inicio, fin) de codigo: bloques cercados (``` o ~~~) y tramos `en linea`.</summary>
    private static List<(int Inicio, int Fin)> RangosCodigo(string cuerpo)
    {
        var rangos = new List<(int Inicio, int Fin)>();
        var i = 0;
        var inicioLinea = true;
        string? cerca = null;
        var inicioCerca = 0;
        while (i < cuerpo.Length)
        {
            if (inicioLinea)
            {
                var j = i;
                while (j < cuerpo.Length && (cuerpo[j] == ' ' || cuerpo[j] == '\t') && j - i < 4) { j++; }
                var marca = j + 3 <= cuerpo.Length ? cuerpo.Substring(j, 3) : string.Empty;
                if (marca is "```" or "~~~")
                {
                    if (cerca is null)
                    {
                        cerca = marca;
                        inicioCerca = i;
                    }
                    else if (marca == cerca)
                    {
                        var eol = cuerpo.IndexOf('\n', j);
                        var fin = eol < 0 ? cuerpo.Length : eol;
                        rangos.Add((inicioCerca, fin));
                        cerca = null;
                        i = fin;
                        continue;
                    }
                }
            }

            var c = cuerpo[i];
            if (cerca is null && c == '`')
            {
                var cierre = cuerpo.IndexOf('`', i + 1);
                var eol = cuerpo.IndexOf('\n', i + 1);
                if (cierre > i && (eol < 0 || cierre < eol))
                {
                    rangos.Add((i, cierre + 1));
                    i = cierre + 1;
                    inicioLinea = false;
                    continue;
                }
            }
            inicioLinea = c == '\n';
            i++;
        }
        if (cerca is not null) { rangos.Add((inicioCerca, cuerpo.Length)); }
        return rangos;
    }
}
