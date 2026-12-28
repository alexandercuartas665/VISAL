using System.Text.RegularExpressions;

namespace Visal.Application.Cerebros;

/// <summary>Fila visible del arbol de notas: una carpeta (<see cref="Nota"/> null) o una nota.</summary>
/// <param name="Ruta">Ruta de la carpeta, o de la carpeta que contiene la nota ("" = raiz).</param>
/// <param name="Notas">Carpeta: notas dentro de ella y de sus subcarpetas.</param>
public sealed record CerebroArbolFila(int Nivel, string Ruta, string Nombre, int Notas, bool Abierta, CerebroNotaResumenDto? Nota);

/// <summary>
/// IMP-155: CARPETAS de un cerebro. La carpeta es una ruta con '/' guardada en la nota (null = raiz): existe mientras
/// tenga notas. Aqui viven las reglas puras (sin BD): limpiar la ruta, quitar la carpeta contenedora del ZIP, armar el
/// arbol y reconocer lo derogado.
/// </summary>
public static partial class CerebroCarpetas
{
    public const int MaxLength = 300;
    public const int MaxNiveles = 8;

    /// <summary>Caracteres del inicio de la nota donde se busca el encabezado (propiedades de Obsidian).</summary>
    public const int MaxEncabezado = 4000;

    [GeneratedRegex("\\A---\\s*\\n(?<yaml>.*?)\\n---\\s*(\\n|\\z)", RegexOptions.Singleline)]
    private static partial Regex Encabezado();

    [GeneratedRegex("^estado\\s*:\\s*[\"']?derogad[ao]s?[\"']?\\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex EstadoDerogada();

    /// <summary>Ruta limpia: '/' como separador, sin segmentos vacios ni espacios de sobra. Vacia = raiz (null).</summary>
    public static (string? Ruta, string? Error) Limpiar(string? carpeta)
    {
        var segmentos = Segmentos(carpeta);
        if (segmentos.Count == 0) { return (null, null); }
        if (segmentos.Count > MaxNiveles) { return (null, $"La carpeta tiene mas de {MaxNiveles} niveles."); }
        if (segmentos.Any(s => s.StartsWith('.'))) { return (null, "El nombre de una carpeta no puede empezar con punto."); }
        if (segmentos.Any(s => s.Any(c => char.IsControl(c) || "[]|#^:*?\"<>".Contains(c))))
        {
            return (null, "El nombre de la carpeta no puede llevar [ ] | # ^ : * ? \" < >.");
        }
        var ruta = string.Join('/', segmentos);
        return ruta.Length > MaxLength ? (null, $"La ruta de la carpeta supera {MaxLength} caracteres.") : (ruta, null);
    }

    /// <summary>Como <see cref="Limpiar"/> pero sin rechazar (importacion): cambia lo que no se admite por '-' y acota.</summary>
    public static string? Tolerante(string? carpeta)
    {
        var limpios = Segmentos(carpeta)
            .Select(s => new string(s.Select(c => char.IsControl(c) || "[]|#^:*?\"<>".Contains(c) ? '-' : c).ToArray()).TrimStart('.').Trim())
            .Where(s => s.Length > 0)
            .Take(MaxNiveles)
            .ToList();
        while (limpios.Count > 0 && string.Join('/', limpios).Length > MaxLength) { limpios.RemoveAt(limpios.Count - 1); }
        return limpios.Count == 0 ? null : string.Join('/', limpios);
    }

    private static List<string> Segmentos(string? carpeta)
        => (carpeta ?? string.Empty).Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>
    /// Carpeta contenedora del ZIP: al comprimir un vault todo queda dentro de una carpeta con su nombre, que no es una
    /// carpeta del cerebro. Es el primer segmento comun a TODAS las rutas, o null si no lo hay.
    /// </summary>
    public static string? Contenedora(IEnumerable<string> rutas)
    {
        string? comun = null;
        foreach (var r in rutas)
        {
            var i = r.IndexOf('/');
            if (i <= 0) { return null; }
            var primero = r[..i];
            if (comun is null) { comun = primero; }
            else if (!string.Equals(comun, primero, StringComparison.Ordinal)) { return null; }
        }
        return comun;
    }

    /// <summary>Carpeta de un archivo del ZIP, sin la <paramref name="contenedora"/>.</summary>
    public static string? DeArchivo(string ruta, string? contenedora)
    {
        var i = ruta.LastIndexOf('/');
        if (i < 0) { return null; }
        var carpeta = ruta[..i];
        if (contenedora is not null)
        {
            if (string.Equals(carpeta, contenedora, StringComparison.Ordinal)) { return null; }
            if (carpeta.StartsWith(contenedora + "/", StringComparison.Ordinal)) { carpeta = carpeta[(contenedora.Length + 1)..]; }
        }
        return Tolerante(carpeta);
    }

    /// <summary>True si <paramref name="carpeta"/> es <paramref name="raiz"/> o esta dentro de ella.</summary>
    public static bool EstaEn(string? carpeta, string raiz)
        => carpeta is not null
            && (string.Equals(carpeta, raiz, StringComparison.OrdinalIgnoreCase) || carpeta.StartsWith(raiz + "/", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// La nota ya no esta vigente: vive en una carpeta "Derogadas" (o dentro de ella) o su encabezado dice
    /// <c>estado: derogada</c>. Una derogatoria parcial NO cuenta.
    /// </summary>
    public static bool EsDerogada(string? carpeta, string? cuerpo)
    {
        if (Segmentos(carpeta).Any(s => CerebroRelevancia.Normalizar(s) is "derogada" or "derogadas" or "derogado" or "derogados")) { return true; }
        if (string.IsNullOrEmpty(cuerpo) || !cuerpo.StartsWith("---", StringComparison.Ordinal)) { return false; }
        // El encabezado va al principio: no se recorre el cuerpo de una norma larga.
        var inicio = cuerpo.Length > MaxEncabezado ? cuerpo[..MaxEncabezado] : cuerpo;
        var m = Encabezado().Match(inicio.Replace("\r\n", "\n"));
        return m.Success && EstadoDerogada().IsMatch(m.Groups["yaml"].Value);
    }

    /// <summary>Todas las carpetas (con sus padres) de las notas y de <paramref name="extra"/>, en orden de ruta.</summary>
    public static IReadOnlyList<string> Rutas(IEnumerable<string?> carpetas, IEnumerable<string>? extra = null)
    {
        var rutas = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in carpetas.Concat(extra ?? Array.Empty<string>()))
        {
            for (var r = c; !string.IsNullOrEmpty(r); r = Padre(r)) { rutas.Add(r); }
        }
        return rutas.ToList();
    }

    public static string? Padre(string ruta)
    {
        var i = ruta.LastIndexOf('/');
        return i < 0 ? null : ruta[..i];
    }

    public static string Nombre(string ruta) => ruta[(ruta.LastIndexOf('/') + 1)..];

    /// <summary>
    /// Filas VISIBLES del arbol: carpetas primero (alfabeticas; si todas son numeros, como los anios, la mayor primero)
    /// y luego las notas por titulo. Solo baja a las carpetas <paramref name="abiertas"/>.
    /// </summary>
    public static IReadOnlyList<CerebroArbolFila> Filas(IReadOnlyList<CerebroNotaResumenDto> notas, ISet<string> abiertas,
        IEnumerable<string>? vacias = null)
    {
        var porCarpeta = notas.GroupBy(n => n.Carpeta ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(n => n.Titulo, StringComparer.CurrentCultureIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase);
        var rutas = Rutas(notas.Select(n => n.Carpeta), vacias);
        var hijas = rutas.GroupBy(r => Padre(r) ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var totales = rutas.ToDictionary(r => r, _ => 0, StringComparer.OrdinalIgnoreCase);
        foreach (var (carpeta, lista) in porCarpeta)
        {
            for (var r = carpeta; !string.IsNullOrEmpty(r); r = Padre(r)) { totales[r] += lista.Count; }
        }

        var filas = new List<CerebroArbolFila>();
        Bajar(string.Empty, 0);
        return filas;

        void Bajar(string padre, int nivel)
        {
            if (hijas.TryGetValue(padre, out var subcarpetas))
            {
                var numericas = subcarpetas.All(r => int.TryParse(Nombre(r), out _));
                var ordenadas = numericas
                    ? subcarpetas.OrderByDescending(r => int.Parse(Nombre(r)))
                    : subcarpetas.OrderBy(Nombre, StringComparer.CurrentCultureIgnoreCase);
                foreach (var r in ordenadas)
                {
                    var abierta = abiertas.Contains(r);
                    filas.Add(new CerebroArbolFila(nivel, r, Nombre(r), totales[r], abierta, null));
                    if (abierta) { Bajar(r, nivel + 1); }
                }
            }
            if (porCarpeta.TryGetValue(padre, out var propias))
            {
                filas.AddRange(propias.Select(n => new CerebroArbolFila(nivel, padre, n.Titulo, 0, false, n)));
            }
        }
    }
}
