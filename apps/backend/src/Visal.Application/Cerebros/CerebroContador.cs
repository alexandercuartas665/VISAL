using System.Globalization;
using System.Text;

namespace Visal.Application.Cerebros;

/// <summary>
/// Cuenta en UNA pasada, sin crear cadenas, cuantas veces aparece cada termino en un texto. Equivale a comparar
/// <c>Palabras(texto).Select(Raiz)</c> con los terminos (misma normalizacion y misma raiz de
/// <see cref="CerebroRelevancia"/>), pero no asigna memoria por palabra: un cerebro de miles de notas largas se
/// recorre completo en cada busqueda de los agentes.
/// </summary>
internal sealed class CerebroContador
{
    private const char Separador = '\0';
    private const char Omitir = '\u0001';
    private const char Varias = '\u0002';

    /// <summary>Por cada caracter: su letra en minuscula sin tilde, separador, omitir (tilde suelta) o varias letras.</summary>
    private static readonly char[] Tabla = CrearTabla();

    private readonly string[] _terminos;
    private readonly bool[] _iniciales = new bool[128];
    private readonly bool _inicialNoAscii;
    private readonly char[] _palabra;

    public CerebroContador(IReadOnlyList<string> terminos)
    {
        _terminos = terminos.ToArray();
        foreach (var t in _terminos)
        {
            if (t.Length == 0) { continue; }
            if (t[0] < 128) { _iniciales[t[0]] = true; } else { _inicialNoAscii = true; }
        }
        // La raiz quita como mucho dos letras: una palabra mas larga que esto no puede ser ninguno de los terminos.
        _palabra = new char[_terminos.Select(t => t.Length).DefaultIfEmpty(0).Max() + 2];
    }

    public int Terminos => _terminos.Length;

    /// <summary>Suma en <paramref name="conteos"/> (uno por termino) las apariciones en el texto.</summary>
    public void Contar(string? texto, int[] conteos)
    {
        if (string.IsNullOrEmpty(texto)) { return; }
        var largo = 0;
        foreach (var ch in texto)
        {
            var c = Tabla[ch];
            if (c == Omitir) { continue; }
            if (c == Separador)
            {
                if (largo > 0) { Cerrar(largo, conteos); largo = 0; }
                continue;
            }
            if (c == Varias)
            {
                foreach (var d in ch.ToString().Normalize(NormalizationForm.FormD))
                {
                    var f = Plegar(d);
                    if (f == Omitir) { continue; }
                    if (f == Separador)
                    {
                        if (largo > 0) { Cerrar(largo, conteos); largo = 0; }
                        continue;
                    }
                    if (largo < _palabra.Length) { _palabra[largo] = f; }
                    largo++;
                }
                continue;
            }
            if (largo < _palabra.Length) { _palabra[largo] = c; }
            largo++;
        }
        if (largo > 0) { Cerrar(largo, conteos); }
    }

    private void Cerrar(int largo, int[] conteos)
    {
        if (largo > _palabra.Length) { return; }
        var inicial = _palabra[0];
        if (inicial < 128 ? !_iniciales[inicial] : !_inicialNoAscii) { return; }
        var raiz = CerebroRelevancia.Raiz(_palabra.AsSpan(0, largo));
        for (var i = 0; i < _terminos.Length; i++)
        {
            if (raiz.SequenceEqual(_terminos[i])) { conteos[i]++; }
        }
    }

    private static char Plegar(char ch)
        => CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark ? Omitir
            : char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch)
            : Separador;

    private static char[] CrearTabla()
    {
        var tabla = new char[char.MaxValue + 1];
        for (var i = 0; i <= char.MaxValue; i++)
        {
            var ch = (char)i;
            // Los pares suplentes nunca son letra para char.IsLetterOrDigit: separan, igual que en Normalizar.
            // 0xFFFE y 0xFFFF no son caracteres (Normalize los rechaza).
            if (char.IsSurrogate(ch) || i >= 0xFFFE) { tabla[i] = Separador; continue; }
            if (i < 128) { tabla[i] = Plegar(ch); continue; }
            var partes = ch.ToString().Normalize(NormalizationForm.FormD);
            if (partes.Length == 1) { tabla[i] = Plegar(partes[0]); continue; }
            // Letra con tilde: queda la letra. Si hay mas de una pieza con efecto (silabas coreanas), se resuelve al leer.
            var utiles = partes.Select(Plegar).Where(c => c != Omitir).ToArray();
            tabla[i] = utiles.Length switch { 0 => Omitir, 1 => utiles[0], _ => Varias };
        }
        return tabla;
    }
}
