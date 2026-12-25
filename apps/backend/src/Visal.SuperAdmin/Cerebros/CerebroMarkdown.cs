using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Visal.Application.Cerebros;

namespace Visal.SuperAdmin.Cerebros;

/// <summary>
/// Markdown -> HTML MINIMO y SANITIZADO para el modulo Cerebros (portado de ECOREX MockupMarkdown, sin dependencias:
/// VISAL no trae Markdig). Nada de HTML crudo del usuario: TODO el texto se codifica y solo se emiten etiquetas fijas
/// (encabezados, parrafos, listas, tareas, citas, callouts, tablas, codigo, enfasis, enlaces http/https). El editor vive
/// en el mismo origen de la app, asi que un XSS aqui seria grave.
/// Los <c>[[...]]</c> salen como <c>a.ce-wl[data-kind][data-key]</c> (cerebro.js intercepta el clic) y las
/// <c>#etiquetas</c> como <c>span.ce-tag</c>. Los adjuntos embebidos solo se sirven desde el endpoint del modulo.
/// </summary>
public static partial class CerebroMarkdown
{
    /// <summary>Dice si una nota enlazada existe (para pintar los pendientes): llave normalizada -> existe.</summary>
    public delegate bool NotaExiste(string clave);

    /// <summary>URL de un adjunto del cerebro por su referencia (nombre o ruta), o null si no existe.</summary>
    public delegate string? UrlAdjunto(string referencia);

    /// <summary>Prefijo obligatorio de las URL de adjuntos (las sirve <see cref="CerebroEndpoints"/>).</summary>
    public const string PrefijoAdjuntos = "/cerebros/";

    [GeneratedRegex(@"^(#{1,6})\s+(.*?)\s*#*\s*$")]
    private static partial Regex Encabezado();

    [GeneratedRegex(@"^\s*([-*+])\s+\[([ xX])\]\s+(.*)$")]
    private static partial Regex Tarea();

    [GeneratedRegex(@"^\s*([-*+])\s+(.*)$")]
    private static partial Regex Vineta();

    [GeneratedRegex(@"^\s*(\d{1,9})[.)]\s+(.*)$")]
    private static partial Regex Numerada();

    [GeneratedRegex(@"^\s{0,3}([-*_])(\s*\1){2,}\s*$")]
    private static partial Regex Regla();

    [GeneratedRegex(@"`([^`\n]+)`")]
    private static partial Regex CodigoEnLinea();

    [GeneratedRegex(@"\[([^\[\]\n]+)\]\((https?://[^\s()]+)\)")]
    private static partial Regex EnlaceMd();

    [GeneratedRegex(@"!\[([^\[\]\n]*)\]\(<?([^\s()<>]+)>?\)")]
    private static partial Regex ImagenMd();

    [GeneratedRegex(@"(?<![\w/""'=])https?://[^\s<>()\[\]]+[^\s<>()\[\].,;:!?""']")]
    private static partial Regex UrlSuelta();

    [GeneratedRegex(@"\*\*(?=\S)(.+?)(?<=\S)\*\*")]
    private static partial Regex Negrita();

    [GeneratedRegex(@"(?<![\w*])\*(?=\S)(.+?)(?<=\S)\*(?![\w*])")]
    private static partial Regex CursivaAsterisco();

    [GeneratedRegex(@"(?<![\w_])_(?=\S)(.+?)(?<=\S)_(?![\w_])")]
    private static partial Regex CursivaGuion();

    [GeneratedRegex(@"~~(?=\S)(.+?)(?<=\S)~~")]
    private static partial Regex Tachado();

    [GeneratedRegex(@"==(?=\S)(.+?)(?<=\S)==")]
    private static partial Regex Resaltado();

    [GeneratedRegex(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$")]
    private static partial Regex SeparadorTabla();

    [GeneratedRegex(@"^\[!(\w+)\][+-]?\s*(.*)$")]
    private static partial Regex Callout();

    [GeneratedRegex("\u0001(\\d+)\u0002")]
    private static partial Regex Marcador();

    /// <summary>Celdas de una fila de tabla. Separa por '|' pero NO por el "\|" escapado ni por un '|' dentro de
    /// <c>[[...]]</c> o de <c>`codigo`</c>; el "\|" queda como '|' literal (SepararAlias lo entiende como alias).</summary>
    private static List<string> Celdas(string linea)
    {
        var s = linea.Trim();
        if (s.StartsWith('|')) { s = s[1..]; }
        if (s.EndsWith('|') && !s.EndsWith("\\|", StringComparison.Ordinal)) { s = s[..^1]; }
        var celdas = new List<string>();
        var celda = new StringBuilder();
        var enEnlace = false;
        var enCodigo = false;
        for (var k = 0; k < s.Length; k++)
        {
            var ch = s[k];
            if (ch == '\\' && k + 1 < s.Length && s[k + 1] == '|') { celda.Append('|'); k++; continue; }
            if (ch == '`') { enCodigo = !enCodigo; }
            else if (!enCodigo && ch == '[' && k + 1 < s.Length && s[k + 1] == '[') { enEnlace = true; }
            else if (!enCodigo && ch == ']' && k + 1 < s.Length && s[k + 1] == ']') { enEnlace = false; }
            else if (ch == '|' && !enEnlace && !enCodigo)
            {
                celdas.Add(celda.ToString().Trim());
                celda.Clear();
                continue;
            }
            celda.Append(ch);
        }
        celdas.Add(celda.ToString().Trim());
        return celdas;
    }

    /// <summary>Alineacion de una columna segun su separador (valores fijos, nunca texto del usuario).</summary>
    private static string? Alineacion(string separador)
    {
        var izq = separador.StartsWith(':');
        var der = separador.EndsWith(':');
        return izq && der ? "center" : der ? "right" : izq ? "left" : null;
    }

    public static string AHtml(string? markdown, NotaExiste? existe = null, UrlAdjunto? adjuntos = null)
        => AHtml(markdown, existe, adjuntos, 0);

    private static string AHtml(string? markdown, NotaExiste? existe, UrlAdjunto? adjuntos, int profundidad)
    {
        var lineas = (markdown ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var html = new StringBuilder();
        var parrafo = new List<string>();
        string? lista = null;
        var i = 0;

        // Propiedades (frontmatter YAML de Obsidian) al inicio: se muestran como bloque discreto.
        if (profundidad == 0 && lineas.Length > 1 && lineas[0].Trim() == "---")
        {
            var fin = Array.FindIndex(lineas, 1, l => l.Trim() == "---");
            if (fin > 0)
            {
                html.Append("<pre class=\"ce-props\">").Append(Cod(string.Join('\n', lineas[1..fin]))).Append("</pre>");
                i = fin + 1;
            }
        }

        void CerrarParrafo()
        {
            if (parrafo.Count == 0) { return; }
            html.Append("<p>").Append(string.Join("<br>", parrafo.Select(p => EnLinea(p, existe, adjuntos)))).Append("</p>");
            parrafo.Clear();
        }

        void CerrarLista()
        {
            if (lista is null) { return; }
            html.Append("</").Append(lista).Append('>');
            lista = null;
        }

        void AbrirLista(string tag)
        {
            if (lista == tag) { return; }
            CerrarLista();
            html.Append('<').Append(tag).Append('>');
            lista = tag;
        }

        void Celda(string tag, string texto, string? alinear)
        {
            html.Append('<').Append(tag);
            if (alinear is not null) { html.Append(" style=\"text-align:").Append(alinear).Append('"'); }
            html.Append('>').Append(EnLinea(texto, existe, adjuntos)).Append("</").Append(tag).Append('>');
        }

        for (; i < lineas.Length; i++)
        {
            var linea = lineas[i];
            var recortada = linea.TrimStart();

            if (recortada.StartsWith("```", StringComparison.Ordinal) || recortada.StartsWith("~~~", StringComparison.Ordinal))
            {
                CerrarParrafo();
                CerrarLista();
                var cerca = recortada[..3];
                var codigo = new List<string>();
                for (i++; i < lineas.Length && !lineas[i].TrimStart().StartsWith(cerca, StringComparison.Ordinal); i++) { codigo.Add(lineas[i]); }
                html.Append("<pre class=\"ce-code\"><code>").Append(Cod(string.Join('\n', codigo))).Append("</code></pre>");
                continue;
            }

            if (recortada.Length == 0)
            {
                CerrarParrafo();
                CerrarLista();
                continue;
            }

            if (Regla().IsMatch(linea))
            {
                CerrarParrafo();
                CerrarLista();
                html.Append("<hr>");
                continue;
            }

            var h = Encabezado().Match(linea);
            if (h.Success)
            {
                CerrarParrafo();
                CerrarLista();
                var nivel = h.Groups[1].Value.Length;
                html.Append("<h").Append(nivel).Append('>').Append(EnLinea(h.Groups[2].Value, existe, adjuntos)).Append("</h").Append(nivel).Append('>');
                continue;
            }

            // Tabla (GFM / Obsidian): fila de encabezado con '|' seguida de la fila separadora |---|:--:|.
            if (linea.Contains('|') && i + 1 < lineas.Length && lineas[i + 1].Contains('|') && SeparadorTabla().IsMatch(lineas[i + 1]))
            {
                var encabezado = Celdas(linea);
                var alineaciones = Celdas(lineas[i + 1]).Select(Alineacion).ToList();
                if (encabezado.Count == alineaciones.Count)
                {
                    CerrarParrafo();
                    CerrarLista();
                    html.Append("<div class=\"ce-table-wrap\"><table class=\"ce-table\"><thead><tr>");
                    for (var c = 0; c < encabezado.Count; c++) { Celda("th", encabezado[c], alineaciones[c]); }
                    html.Append("</tr></thead>");
                    var cuerpo = false;
                    for (i += 2; i < lineas.Length && lineas[i].Trim().Length > 0 && lineas[i].Contains('|'); i++)
                    {
                        if (!cuerpo) { html.Append("<tbody>"); cuerpo = true; }
                        var celdas = Celdas(lineas[i]);
                        html.Append("<tr>");
                        for (var c = 0; c < encabezado.Count; c++) { Celda("td", c < celdas.Count ? celdas[c] : string.Empty, alineaciones[c]); }
                        html.Append("</tr>");
                    }
                    i--;
                    if (cuerpo) { html.Append("</tbody>"); }
                    html.Append("</table></div>");
                    continue;
                }
            }

            if (recortada.StartsWith('>'))
            {
                CerrarParrafo();
                CerrarLista();
                var cita = new List<string>();
                for (; i < lineas.Length && lineas[i].TrimStart().StartsWith('>'); i++)
                {
                    var q = lineas[i].TrimStart()[1..];
                    cita.Add(q.StartsWith(' ') ? q[1..] : q);
                }
                i--;
                // Tope de anidamiento: una cita dentro de otra se pinta, pero no se recursa sin limite.
                if (profundidad >= 8)
                {
                    html.Append("<blockquote><p>").Append(Cod(string.Join(' ', cita))).Append("</p></blockquote>");
                    continue;
                }
                // Callout de Obsidian: > [!nota] Titulo
                var primera = cita.Count > 0 ? cita[0] : string.Empty;
                var callout = Callout().Match(primera);
                if (callout.Success)
                {
                    html.Append("<div class=\"ce-callout\"><div class=\"ce-callout-title\">")
                        .Append(EnLinea(callout.Groups[2].Value.Length > 0 ? callout.Groups[2].Value : callout.Groups[1].Value, existe, adjuntos))
                        .Append("</div>").Append(AHtml(string.Join('\n', cita.Skip(1)), existe, adjuntos, profundidad + 1)).Append("</div>");
                }
                else
                {
                    html.Append("<blockquote>").Append(AHtml(string.Join('\n', cita), existe, adjuntos, profundidad + 1)).Append("</blockquote>");
                }
                continue;
            }

            var t = Tarea().Match(linea);
            if (t.Success)
            {
                CerrarParrafo();
                AbrirLista("ul");
                var hecha = t.Groups[2].Value is "x" or "X";
                html.Append(hecha
                        ? "<li class=\"ce-task done\"><input type=\"checkbox\" checked disabled> "
                        : "<li class=\"ce-task\"><input type=\"checkbox\" disabled> ")
                    .Append(EnLinea(t.Groups[3].Value, existe, adjuntos)).Append("</li>");
                continue;
            }

            var b = Vineta().Match(linea);
            if (b.Success)
            {
                CerrarParrafo();
                AbrirLista("ul");
                html.Append("<li>").Append(EnLinea(b.Groups[2].Value, existe, adjuntos)).Append("</li>");
                continue;
            }

            var o = Numerada().Match(linea);
            if (o.Success)
            {
                CerrarParrafo();
                AbrirLista("ol");
                html.Append("<li>").Append(EnLinea(o.Groups[2].Value, existe, adjuntos)).Append("</li>");
                continue;
            }

            CerrarLista();
            parrafo.Add(linea.Trim());
        }
        CerrarParrafo();
        CerrarLista();
        return html.ToString();
    }

    /// <summary>Formato en linea. Los tokens (codigo, enlaces, URLs, etiquetas) se apartan con marcadores ANTES de
    /// codificar, asi su HTML no se re-procesa ni se puede inyectar nada.</summary>
    public static string EnLinea(string texto, NotaExiste? existe = null, UrlAdjunto? adjuntos = null)
    {
        var tokens = new List<string>();
        string Apartar(string html)
        {
            tokens.Add(html);
            return "\u0001" + (tokens.Count - 1) + "\u0002";
        }

        var s = (texto ?? string.Empty).Replace("\u0001", string.Empty).Replace("\u0002", string.Empty);
        s = CodigoEnLinea().Replace(s, m => Apartar("<code>" + Cod(m.Groups[1].Value) + "</code>"));
        s = CerebroEnlaces.WikiLink().Replace(s, m => Apartar(WikiHtml(m, existe, adjuntos)));
        s = ImagenMd().Replace(s, m => Apartar(ImagenMdHtml(m.Groups[1].Value, m.Groups[2].Value, adjuntos)));
        s = EnlaceMd().Replace(s, m => Apartar(EnlaceExterno(m.Groups[2].Value, m.Groups[1].Value)));
        s = UrlSuelta().Replace(s, m => Apartar(EnlaceExterno(m.Value, m.Value)));
        s = CerebroEnlaces.PatronEtiqueta().Replace(s, m =>
        {
            var etiqueta = m.Groups[1].Value.TrimEnd('/', '-');
            if (etiqueta.Length == 0 || etiqueta.All(char.IsDigit)) { return m.Value; }
            var resto = m.Groups[1].Value[etiqueta.Length..];
            return Apartar($"<span class=\"ce-tag\" data-kind=\"tag\" data-key=\"{Cod(etiqueta.ToLowerInvariant())}\">#{Cod(etiqueta)}</span>") + resto;
        });

        s = Cod(s);
        s = Negrita().Replace(s, "<strong>$1</strong>");
        s = CursivaAsterisco().Replace(s, "<em>$1</em>");
        s = CursivaGuion().Replace(s, "<em>$1</em>");
        s = Tachado().Replace(s, "<del>$1</del>");
        s = Resaltado().Replace(s, "<mark>$1</mark>");
        // Los marcadores pueden anidar (un token cuyo HTML contiene otro): se restauran hasta agotar.
        for (var guarda = 0; guarda < 4 && s.Contains('\u0001'); guarda++)
        {
            s = Marcador().Replace(s, m => int.TryParse(m.Groups[1].Value, out var n) && n < tokens.Count ? tokens[n] : string.Empty);
        }
        return s;
    }

    private static string WikiHtml(Match m, NotaExiste? existe, UrlAdjunto? adjuntos)
    {
        // SepararAlias acepta tambien el "\|" que Obsidian escribe dentro de las tablas.
        var (destino, alias, _) = CerebroEnlaces.SepararAlias(m.Groups[2].Value);
        var visible = alias is not null ? alias.Trim() : destino.Trim();
        if (m.Groups[1].Value == "!")
        {
            // ![[foto.png]] o ![[foto.png|300]]: el alias numerico es el ancho (sintaxis de Obsidian).
            return EmbebidoHtml(destino.Trim(), alias?.Trim(), adjuntos);
        }
        var enlace = CerebroEnlaces.Clasificar(destino);
        if (enlace is null)
        {
            // Un [[archivo.pdf]] sin "!" es un enlace al adjunto (Obsidian); cualquier otro destino queda como texto.
            var url = adjuntos?.Invoke(destino.Trim());
            return url is not null && EsUrlAdjunto(url)
                ? $"<a class=\"ce-file\" href=\"{Cod(url)}\" target=\"_blank\" rel=\"noopener\">{Cod(visible)}</a>"
                : Cod(m.Value);
        }
        var ok = existe?.Invoke(enlace.Clave) ?? true;
        var titulo = ok ? "Abrir la nota" : "Nota pendiente: clic para crearla";
        return $"<a href=\"#\" class=\"ce-wl{(ok ? string.Empty : " missing")}\" data-kind=\"note\" data-key=\"{Cod(enlace.Etiqueta)}\" title=\"{titulo}\">{Cod(visible)}</a>";
    }

    /// <summary>Adjunto embebido: imagen -> img (servida por el endpoint del modulo); PDF -> enlace; sin resolver -> aviso.</summary>
    private static string EmbebidoHtml(string referencia, string? alias, UrlAdjunto? adjuntos)
    {
        var url = adjuntos?.Invoke(referencia);
        var nombre = referencia.Replace('\\', '/').Split('/').Last();
        if (url is null || !EsUrlAdjunto(url))
        {
            return $"<span class=\"ce-embed missing\" title=\"Adjunto no encontrado en el cerebro: subelo o importalo\">[adjunto] {Cod(nombre)}</span>";
        }
        if (!CerebroAdjuntos.EsImagen(nombre))
        {
            return $"<a class=\"ce-file\" href=\"{Cod(url)}\" target=\"_blank\" rel=\"noopener\">[PDF] {Cod(nombre)}</a>";
        }
        var ancho = string.Empty;
        if (alias is not null)
        {
            var w = alias.Split('x')[0];
            if (int.TryParse(w, out var px) && px is > 0 and <= 4000) { ancho = $" width=\"{px}\""; }
        }
        var alt = alias is not null && ancho.Length == 0 ? alias : nombre;
        return $"<img class=\"ce-img\" src=\"{Cod(url)}\" alt=\"{Cod(alt)}\" loading=\"lazy\"{ancho}>";
    }

    /// <summary>![alt](ruta): si la ruta es un adjunto del cerebro se embebe; una URL externa queda como enlace (no se
    /// cargan imagenes de terceros dentro de la app).</summary>
    private static string ImagenMdHtml(string alt, string destino, UrlAdjunto? adjuntos)
    {
        if (destino.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || destino.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return EnlaceExterno(destino, string.IsNullOrWhiteSpace(alt) ? destino : alt);
        }
        return EmbebidoHtml(destino, string.IsNullOrWhiteSpace(alt) ? null : alt, adjuntos);
    }

    /// <summary>Solo URLs relativas del propio modulo (nunca javascript:, data: ni otro origen).</summary>
    private static bool EsUrlAdjunto(string url)
        => url.StartsWith(PrefijoAdjuntos, StringComparison.Ordinal) && !url.StartsWith("//", StringComparison.Ordinal);

    private static string EnlaceExterno(string url, string texto)
        => Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            ? $"<a href=\"{Cod(u.AbsoluteUri)}\" target=\"_blank\" rel=\"noopener noreferrer nofollow\">{Cod(texto)}</a>"
            : Cod(texto);

    private static string Cod(string s) => WebUtility.HtmlEncode(s);
}
