using System.Globalization;
using System.Text;

namespace Visal.Application.Cerebros;

/// <summary>Nota candidata para el ranking (sin dependencias de EF: se prueba en unitarias).</summary>
/// <param name="Orden">Orden del vinculo agente-cerebro (desempate: el cerebro listado primero gana).</param>
public sealed record CerebroNotaCandidata(Guid Id, Guid CerebroId, int Orden, string Titulo, string TituloClave, string Cuerpo,
    string? Carpeta = null, bool Derogada = false);

/// <summary>Nota con su puntaje. <see cref="Puntaje"/> en cuartos de punto (entero, para un orden determinista).</summary>
public sealed record CerebroNotaPuntuada(CerebroNotaCandidata Nota, int Puntaje, bool PorEnlace);

/// <summary>
/// IMP-150: relevancia por palabras clave (DETERMINISTA, sin IA ni embeddings) de las notas de los cerebros para una
/// consulta. Normaliza a minusculas sin tildes, quita stopwords del espanol y reduce plurales/genero con una raiz
/// ligera. Pesos (en cuartos de punto, enteros): titulo 12, etiqueta (#tag) 8, cuerpo 4 + 1 por aparicion extra
/// (tope 4) por cada termino; las notas enlazadas con [[...]] desde las mejores reciben un bono de 2. El mismo texto
/// de consulta y las mismas notas producen SIEMPRE el mismo orden (el cache del auditor compara el prompt).
/// </summary>
public static class CerebroRelevancia
{
    public const int PesoTitulo = 12;
    public const int PesoEtiqueta = 8;
    public const int PesoCuerpo = 4;
    public const int PesoCuerpoExtra = 1;
    public const int TopeCuerpoExtra = 4;
    public const int BonoEnlace = 2;

    /// <summary>Cuantas de las mejores notas reparten el bono a las notas que enlazan.</summary>
    public const int TopParaEnlaces = 5;

    /// <summary>Tope de terminos distintos de una consulta (una HC larga no dispara el costo del ranking).</summary>
    public const int MaxTerminos = 60;

    /// <summary>Stopwords del espanol (ya normalizadas: sin tildes) y ruido frecuente.</summary>
    public static readonly IReadOnlySet<string> Stopwords = new HashSet<string>(StringComparer.Ordinal)
    {
        "a", "al", "algo", "algun", "alguna", "algunas", "alguno", "algunos", "ante", "antes", "aqui", "asi", "aun",
        "bajo", "bien", "cada", "como", "con", "contra", "cual", "cuales", "cuando", "cuanto", "de", "del", "desde",
        "donde", "dos", "durante", "e", "el", "ella", "ellas", "ello", "ellos", "en", "entre", "era", "eran", "es",
        "esa", "esas", "ese", "eso", "esos", "esta", "estaba", "estan", "estar", "estas", "este", "esto",
        "estos", "fue", "fueron", "ha", "habia", "han", "hasta", "hay", "la", "las", "le", "les", "lo", "los", "mas",
        "me", "mi", "mis", "mismo", "muy", "nada", "ni", "no", "nos", "o", "otra", "otras", "otro", "otros", "para",
        "pero", "poco", "por", "porque", "que", "quien", "se", "sea", "segun", "ser", "si", "sido", "sin", "sobre",
        "solo", "son", "su", "sus", "tal", "tambien", "tan", "tanto", "te", "tiene", "tienen", "todo", "todos", "tras",
        "tu", "tus", "u", "un", "una", "unas", "uno", "unos", "usted", "y", "ya", "yo", "the", "and", "of",
        "hola", "gracias", "favor", "buenas", "buenos", "dias", "tardes", "noches", "quiero", "puedo", "necesito"
    };

    /// <summary>Minusculas, sin tildes y con todo lo que no sea letra o digito convertido en espacio.</summary>
    public static string Normalizar(string? texto)
    {
        if (string.IsNullOrEmpty(texto)) { return string.Empty; }
        var norm = texto.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        var espacio = true;
        foreach (var ch in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) { continue; }
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                espacio = false;
            }
            else if (!espacio)
            {
                sb.Append(' ');
                espacio = true;
            }
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Palabras normalizadas del texto (con repeticiones, en orden).</summary>
    public static IEnumerable<string> Palabras(string? texto)
        => Normalizar(texto).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Raiz ligera: quita una "s" final (plural) y luego una vocal final a/e/o (genero). Asi "pacientes" y
    /// "paciente", "lesiones" y "lesion", "diagnosticos" y "diagnostica" comparten raiz. Palabras cortas no se tocan.
    /// </summary>
    public static string Raiz(string palabra)
    {
        var r = Raiz(palabra.AsSpan());
        return r.Length == palabra.Length ? palabra : r.ToString();
    }

    internal static ReadOnlySpan<char> Raiz(ReadOnlySpan<char> palabra)
    {
        var r = palabra;
        if (r.Length >= 4 && r[^1] == 's') { r = r[..^1]; }
        if (r.Length >= 5 && r[^1] is 'a' or 'e' or 'o') { r = r[..^1]; }
        return r;
    }

    /// <summary>Una palabra cuenta si no es stopword y tiene 3+ letras (o 2+ con algun digito, p.ej. codigos CIE).</summary>
    public static bool EsSignificativa(string palabra)
        => !Stopwords.Contains(palabra) && (palabra.Length >= 3 || (palabra.Length >= 2 && palabra.Any(char.IsDigit)));

    /// <summary>Terminos de busqueda (raices distintas, en orden de aparicion, max <see cref="MaxTerminos"/>).</summary>
    public static IReadOnlyList<string> Terminos(string? consulta)
    {
        var vistos = new HashSet<string>(StringComparer.Ordinal);
        var lista = new List<string>();
        foreach (var p in Palabras(consulta))
        {
            if (!EsSignificativa(p)) { continue; }
            var raiz = Raiz(p);
            if (vistos.Add(raiz))
            {
                lista.Add(raiz);
                if (lista.Count >= MaxTerminos) { break; }
            }
        }
        return lista;
    }

    /// <summary>Tokens estimados de un texto (aprox. 4 caracteres por token).</summary>
    public static int EstimarTokens(string? texto) => string.IsNullOrEmpty(texto) ? 0 : (texto.Length + 3) / 4;

    /// <summary>Puntaje (cuartos de punto) de una nota para los terminos dados.</summary>
    public static int Puntuar(IReadOnlyList<string> terminos, string titulo, string cuerpo)
        => Puntuar(new CerebroContador(terminos), titulo, cuerpo);

    private static int Puntuar(CerebroContador contador, string titulo, string cuerpo)
    {
        if (contador.Terminos == 0) { return 0; }
        var enTitulo = new int[contador.Terminos];
        var enCuerpo = new int[contador.Terminos];
        var enEtiquetas = new int[contador.Terminos];
        contador.Contar(titulo, enTitulo);
        contador.Contar(cuerpo, enCuerpo);
        if (PuedeTenerEtiquetas(cuerpo))
        {
            foreach (var e in CerebroEnlaces.Analizar(cuerpo).Where(e => e.Tipo == CerebroEnlaceTipos.Etiqueta))
            {
                contador.Contar(e.Clave, enEtiquetas);
            }
        }

        var total = 0;
        for (var i = 0; i < contador.Terminos; i++)
        {
            if (enTitulo[i] > 0) { total += PesoTitulo; }
            if (enEtiquetas[i] > 0) { total += PesoEtiqueta; }
            if (enCuerpo[i] > 0) { total += PesoCuerpo + Math.Min(enCuerpo[i] - 1, TopeCuerpoExtra) * PesoCuerpoExtra; }
        }
        return total;
    }

    /// <summary>
    /// Filtro barato antes de analizar los enlaces: una etiqueta es "#" pegado a una letra, un numero o "_". Los titulos
    /// de markdown ("# Titulo", "## Titulo") no obligan a recorrer la nota con las expresiones regulares.
    /// </summary>
    private static bool PuedeTenerEtiquetas(string? cuerpo)
    {
        if (string.IsNullOrEmpty(cuerpo)) { return false; }
        for (var i = cuerpo.IndexOf('#'); i >= 0 && i + 1 < cuerpo.Length; i = cuerpo.IndexOf('#', i + 1))
        {
            var sigue = cuerpo[i + 1];
            if (sigue == '_' || char.IsLetter(sigue) || char.IsNumber(sigue)) { return true; }
        }
        return false;
    }

    /// <summary>
    /// Ranking completo: puntua, da el bono de enlace (una vez por nota, dentro del mismo cerebro) a las notas que
    /// enlazan las <see cref="TopParaEnlaces"/> mejores y ordena por puntaje desc, orden del vinculo, titulo e id.
    /// Solo devuelve notas con puntaje mayor que cero.
    /// </summary>
    public static IReadOnlyList<CerebroNotaPuntuada> Rankear(IEnumerable<CerebroNotaCandidata> notas, IReadOnlyList<string> terminos)
    {
        var todas = notas.ToList();
        if (terminos.Count == 0 || todas.Count == 0) { return Array.Empty<CerebroNotaPuntuada>(); }
        var contador = new CerebroContador(terminos);
        var puntajes = todas.ToDictionary(n => n.Id, n => Puntuar(contador, n.Titulo, n.Cuerpo));

        var top = todas.Where(n => puntajes[n.Id] > 0)
            .OrderByDescending(n => puntajes[n.Id]).ThenBy(n => n.Orden).ThenBy(n => n.TituloClave, StringComparer.Ordinal).ThenBy(n => n.Id)
            .Take(TopParaEnlaces)
            .ToList();
        var porClave = todas.GroupBy(n => (n.CerebroId, n.TituloClave)).ToDictionary(g => g.Key, g => g.OrderBy(n => n.Id).First());
        var conBono = new HashSet<Guid>();
        foreach (var t in top)
        {
            foreach (var e in CerebroEnlaces.Analizar(t.Cuerpo).Where(e => e.Tipo == CerebroEnlaceTipos.Nota))
            {
                if (porClave.TryGetValue((t.CerebroId, e.Clave), out var destino) && destino.Id != t.Id) { conBono.Add(destino.Id); }
            }
        }

        return todas
            .Select(n => new CerebroNotaPuntuada(n, puntajes[n.Id] + (conBono.Contains(n.Id) ? BonoEnlace : 0), conBono.Contains(n.Id) && puntajes[n.Id] == 0))
            .Where(x => x.Puntaje > 0)
            .OrderByDescending(x => x.Puntaje).ThenBy(x => x.Nota.Orden).ThenBy(x => x.Nota.TituloClave, StringComparer.Ordinal).ThenBy(x => x.Nota.Id)
            .ToList();
    }

    /// <summary>
    /// Corta el texto a <paramref name="maxCaracteres"/> (de preferencia en un salto de linea o espacio del ultimo
    /// tercio). Sin cortar si ya cabe.
    /// </summary>
    public static string Recortar(string texto, int maxCaracteres)
    {
        if (maxCaracteres <= 0) { return string.Empty; }
        if (texto.Length <= maxCaracteres) { return texto; }
        var corte = texto[..maxCaracteres];
        var minimo = maxCaracteres * 2 / 3;
        var salto = corte.LastIndexOf('\n');
        if (salto >= minimo) { return corte[..salto].TrimEnd(); }
        var espacio = corte.LastIndexOf(' ');
        return (espacio >= minimo ? corte[..espacio] : corte).TrimEnd();
    }

    /// <summary>Fragmento (texto plano, una linea) alrededor del primer termino encontrado en el cuerpo.</summary>
    public static string Fragmento(string cuerpo, IReadOnlyList<string> terminos, int largo = 220)
    {
        var plano = CerebroEnlaces.QuitarCodigo(cuerpo ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ');
        if (plano.Length <= largo) { return plano.Trim(); }
        var normal = Normalizar(plano);
        var pos = -1;
        foreach (var t in terminos)
        {
            var i = normal.IndexOf(t, StringComparison.Ordinal);
            if (i >= 0 && (pos < 0 || i < pos)) { pos = i; }
        }
        // La posicion en el texto normalizado es aproximada (se colapsan simbolos): sirve para centrar el fragmento.
        var inicio = Math.Clamp(pos < 0 ? 0 : pos - largo / 3, 0, Math.Max(0, plano.Length - largo));
        var trozo = plano.Substring(inicio, Math.Min(largo, plano.Length - inicio)).Trim();
        return (inicio > 0 ? "..." : string.Empty) + trozo + (inicio + largo < plano.Length ? "..." : string.Empty);
    }
}
