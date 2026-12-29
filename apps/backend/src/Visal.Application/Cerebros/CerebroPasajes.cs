using System.Text.RegularExpressions;

namespace Visal.Application.Cerebros;

/// <summary>Trozo de una nota que responde a una busqueda. <see cref="Desde"/> sirve para seguir leyendo desde ahi.</summary>
public sealed record CerebroPasaje(string Titulo, int Desde, string Texto);

/// <summary>
/// IMP-158: busqueda DENTRO de una nota larga (o de todas las partes de una norma dividida). Corta el texto en trozos
/// por lineas y devuelve los que mejor cubren las palabras pedidas, en el orden del documento. Determinista y sin IA,
/// con las mismas raices de <see cref="CerebroRelevancia"/>; una palabra rara en la norma pesa mas que una comun y un
/// numeral escrito tal cual ("24.5") pesa mas que todo.
/// </summary>
public static class CerebroPasajes
{
    public const int TamTrozo = 1_200;
    public const int MaxPasajes = 6;

    private static readonly Regex Numeral = new(@"\d+(?:\.\d+)+", RegexOptions.Compiled);

    public static IReadOnlyList<CerebroPasaje> Buscar(IEnumerable<(string Titulo, string Cuerpo)> notas, string? consulta, int maxCaracteres)
    {
        var terminos = CerebroRelevancia.Terminos(consulta);
        var numerales = Numeral.Matches(consulta ?? string.Empty).Select(m => m.Value).Distinct().ToList();
        if (terminos.Count == 0 && numerales.Count == 0) { return Array.Empty<CerebroPasaje>(); }

        var contador = new CerebroContador(terminos);
        var trozos = new List<(int Orden, CerebroPasaje Pasaje, int[] Conteos, int Numerales)>();
        var enCuantos = new int[terminos.Count];
        foreach (var (titulo, cuerpo) in notas)
        {
            foreach (var (desde, texto) in Trocear(cuerpo))
            {
                var c = new int[terminos.Count];
                if (terminos.Count > 0) { contador.Contar(texto, c); }
                for (var i = 0; i < c.Length; i++) { if (c[i] > 0) { enCuantos[i]++; } }
                trozos.Add((trozos.Count, new CerebroPasaje(titulo, desde, texto), c, numerales.Count(n => ContieneNumeral(texto, n))));
            }
        }

        var peso = enCuantos.Select(n => n == 0 ? 0 : Math.Log(1 + (double)trozos.Count / n)).ToArray();
        var elegidos = new List<(int Orden, CerebroPasaje Pasaje)>();
        var libre = maxCaracteres;
        foreach (var t in trozos
            .Select(t => (t.Orden, t.Pasaje, Puntaje: t.Numerales * 10 + t.Conteos.Select((n, i) => n == 0 ? 0 : peso[i] * (1 + 0.1 * Math.Min(n - 1, 3))).Sum()))
            .Where(t => t.Puntaje > 0).OrderByDescending(t => t.Puntaje).ThenBy(t => t.Orden))
        {
            if (elegidos.Count >= MaxPasajes) { break; }
            if (t.Pasaje.Texto.Length > libre) { continue; }
            libre -= t.Pasaje.Texto.Length;
            elegidos.Add((t.Orden, t.Pasaje));
        }
        return elegidos.OrderBy(e => e.Orden).Select(e => e.Pasaje).ToList();
    }

    /// <summary>"4.5" no aparece dentro de "24.5" ni de "4.51".</summary>
    private static bool ContieneNumeral(string texto, string numeral)
    {
        for (var i = texto.IndexOf(numeral, StringComparison.Ordinal); i >= 0; i = texto.IndexOf(numeral, i + 1, StringComparison.Ordinal))
        {
            var fin = i + numeral.Length;
            if ((i == 0 || !(char.IsDigit(texto[i - 1]) || texto[i - 1] == '.')) && (fin == texto.Length || !char.IsDigit(texto[fin]))) { return true; }
        }
        return false;
    }

    /// <summary>Trozos contiguos de unos <see cref="TamTrozo"/> caracteres; juntos son el texto completo.</summary>
    public static IEnumerable<(int Desde, string Texto)> Trocear(string cuerpo)
    {
        var inicio = 0;
        while (inicio < cuerpo.Length)
        {
            var fin = inicio + TamTrozo;
            if (fin >= cuerpo.Length) { fin = cuerpo.Length; }
            else
            {
                // Hasta el fin de la linea; una linea enorme (texto de OCR) se corta en un espacio.
                var salto = cuerpo.IndexOf('\n', fin, Math.Min(TamTrozo, cuerpo.Length - fin));
                if (salto >= 0) { fin = salto + 1; }
                else if (cuerpo.Length - fin > TamTrozo)
                {
                    var espacio = cuerpo.LastIndexOf(' ', fin + TamTrozo - 1, TamTrozo);
                    fin = espacio > inicio ? espacio + 1 : fin;
                }
                else { fin = cuerpo.Length; }
            }
            yield return (inicio, cuerpo[inicio..fin]);
            inicio = fin;
        }
    }
}
