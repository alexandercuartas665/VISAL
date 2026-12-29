using System.Text.Encodings.Web;
using System.Text.Json;

namespace Visal.Application.Cerebros;

/// <summary>
/// Mapa del cerebro POR PARTES (una linea JSON por lote) para que el navegador lo pinte a medida que llega, en vez de
/// esperar el grafo entero por el circuito de Blazor. Orden: las notas mas conectadas primero (la estructura se ve desde
/// el primer lote). Lineas:
/// Cuando una carpeta principal acapara el cerebro, sus "familias" (una carpeta con su nota indice: la norma y sus partes)
/// salen como grupos propios; si no, todo el mapa seria una sola nube de un color.
/// - meta: totales, grupos de la leyenda [nombre, color, total, hueco] y carpetas (rutas).
/// - lote: "n" = nodos [titulo, tipo, grupo, carpeta, id] (tipo 0 nota, 1 etiqueta, 2 pendiente, 3 adjunto; carpeta -1 =
///   ninguna; id = id de la nota o clave del resto) y "e" = enlaces como pares de posiciones ya enviadas.
/// - fin.
/// Puro (sin EF): se prueba en unitarias. Lleva titulos y carpetas, nunca el cuerpo de las notas.
/// </summary>
public static class CerebroMapa
{
    public const string ColorNeutro = "#aab2c5";
    public const string ColorDerogadas = "#5d6475";
    public const string ColorEtiquetas = "#5fd39a";
    public const string ColorPendientes = "#94a3b8";

    /// <summary>Colores por carpeta principal, en orden fijo (validados para fondo oscuro). De la novena en adelante: neutro.</summary>
    private static readonly string[] ColoresCarpeta = { "#3987e5", "#d95926", "#199e70", "#c98500", "#d55181", "#008300", "#9085e9", "#e66767" };

    /// <summary>Colores de las familias mas grandes; las demas llevan el de su carpeta principal.</summary>
    private static readonly string[] ColoresFamilia =
    {
        "#f2a541", "#e0567a", "#3fc1b0", "#b07cf0", "#8bc34a", "#ff7d5c", "#4fd0f7", "#d8c84a", "#f07cc8", "#2fbf71", "#c98a5e", "#7f9bff",
    };

    /// <summary>Notas que debe tener una familia para ser un grupo del mapa.</summary>
    public const int MinFamilia = 20;

    /// <summary>El primer lote es corto para que algo se vea enseguida.</summary>
    public const int PrimerLote = 120;
    public const int Lote = 400;

    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Carpeta principal (primer nivel) de una ruta; vacia = sin carpeta.</summary>
    public static string Principal(string? carpeta) => (carpeta ?? string.Empty).Split('/')[0];

    /// <summary>Color de cada carpeta principal con notas vigentes, por orden alfabetico (el arbol y el mapa coinciden).</summary>
    public static Dictionary<string, string> Colores(IEnumerable<(string? Carpeta, bool Derogada)> notas)
        => notas.Where(n => n.Carpeta is not null && !n.Derogada).Select(n => Principal(n.Carpeta))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Select((c, i) => (c, Color: i < ColoresCarpeta.Length ? ColoresCarpeta[i] : ColorNeutro))
            .ToDictionary(x => x.c, x => x.Color, StringComparer.OrdinalIgnoreCase);

    public static IEnumerable<string> Lineas(CerebroGrafoDto grafo)
    {
        var nodos = grafo.Nodos.OrderByDescending(n => n.Grado).ThenBy(n => n.Etiqueta, StringComparer.Ordinal)
            .ThenBy(n => n.Id, StringComparer.Ordinal).ToList();
        var colores = Colores(nodos.Where(n => n.Tipo == CerebroEnlaceTipos.Nota).Select(n => (n.Carpeta, n.Derogada)));

        var familias = Familias(nodos);
        string Clave(CerebroNodoDto n) => familias.DeNota.GetValueOrDefault(n.Id) ?? ClaveGrupo(n);
        var grupos = nodos.GroupBy(Clave, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Orden: OrdenGrupo(g.Key), Lugar: familias.Orden.GetValueOrDefault(g.Key), Datos: familias.Orden.TryGetValue(g.Key, out var lugar)
                ? new object[] { familias.Nombre[g.Key], lugar < ColoresFamilia.Length ? ColoresFamilia[lugar] : colores.GetValueOrDefault(Principal(g.Key), ColorNeutro), g.Count(), 0 }
                : Grupo(g.Key, g.Count(), colores)))
            .OrderBy(g => g.Orden).ThenBy(g => familias.Orden.ContainsKey(g.Key)).ThenBy(g => g.Lugar).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        var indiceGrupo = grupos.Select((g, i) => (g.Key, i)).ToDictionary(x => x.Key, x => x.i, StringComparer.OrdinalIgnoreCase);

        var carpetas = nodos.Where(n => n.Carpeta is not null).Select(n => n.Carpeta!)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList();
        var indiceCarpeta = carpetas.Select((c, i) => (c, i)).ToDictionary(x => x.c, x => x.i, StringComparer.OrdinalIgnoreCase);

        // Cada enlace viaja con el lote de su extremo mas tardio: al llegar, los dos nodos ya estan.
        var indice = nodos.Select((n, i) => (n.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.Ordinal);
        var vistos = new HashSet<(int, int)>();
        var porNodo = new Dictionary<int, List<int>>();
        foreach (var a in grafo.Aristas)
        {
            if (!indice.TryGetValue(a.Origen, out var o) || !indice.TryGetValue(a.Destino, out var d) || o == d) { continue; }
            var (antes, despues) = o < d ? (o, d) : (d, o);
            if (!vistos.Add((antes, despues))) { continue; }
            if (!porNodo.TryGetValue(despues, out var lista)) { porNodo[despues] = lista = new List<int>(); }
            lista.Add(antes);
        }

        yield return JsonSerializer.Serialize(new
        {
            t = "meta", nodos = nodos.Count, enlaces = vistos.Count,
            notas = nodos.Count(n => n.Tipo == CerebroEnlaceTipos.Nota),
            grupos = grupos.Select(g => g.Datos), carpetas,
        }, Json);

        for (var inicio = 0; inicio < nodos.Count;)
        {
            var fin = Math.Min(nodos.Count, inicio + (inicio == 0 ? PrimerLote : Lote));
            var n = new List<object[]>(fin - inicio);
            var e = new List<int>();
            for (var i = inicio; i < fin; i++)
            {
                var nodo = nodos[i];
                n.Add(new object[]
                {
                    nodo.Etiqueta, Tipo(nodo.Tipo), indiceGrupo[Clave(nodo)],
                    nodo.Carpeta is null ? -1 : indiceCarpeta[nodo.Carpeta], nodo.NotaId?.ToString("D") ?? nodo.Clave ?? string.Empty,
                });
                if (!porNodo.TryGetValue(i, out var otros)) { continue; }
                foreach (var j in otros) { e.Add(j); e.Add(i); }
            }
            yield return JsonSerializer.Serialize(new { t = "lote", n, e }, Json);
            inicio = fin;
        }
        yield return "{\"t\":\"fin\"}";
    }

    private sealed record FamiliasDelMapa(Dictionary<string, string> DeNota, Dictionary<string, int> Orden, Dictionary<string, string> Nombre);

    /// <summary>
    /// Familias de la carpeta principal que tiene mas de la mitad de las notas vigentes: carpetas con
    /// <see cref="MinFamilia"/> notas o mas y su nota indice (una nota de la carpeta de arriba con el mismo nombre, sin el
    /// sufijo "(partes)" de las normas largas). De mayor a menor. DeNota: id del nodo -> ruta de su familia.
    /// </summary>
    private static FamiliasDelMapa Familias(IReadOnlyList<CerebroNodoDto> nodos)
    {
        var deNota = new Dictionary<string, string>(StringComparer.Ordinal);
        var orden = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nombre = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var res = new FamiliasDelMapa(deNota, orden, nombre);
        var notas = nodos.Where(n => n.Tipo == CerebroEnlaceTipos.Nota && !n.Derogada).ToList();
        var mayor = notas.Where(n => n.Carpeta is not null).GroupBy(n => Principal(n.Carpeta), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).FirstOrDefault();
        if (mayor is null || mayor.Count() * 2 <= notas.Count) { return res; }

        var porCarpeta = mayor.GroupBy(n => n.Carpeta!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var (ruta, suyas) in porCarpeta.OrderByDescending(x => x.Value.Count).ThenBy(x => x.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (suyas.Count < MinFamilia || CerebroCarpetas.Padre(ruta) is not { } padre || !porCarpeta.TryGetValue(padre, out var arriba)) { continue; }
            var buscado = CerebroCarpetas.Nombre(ruta).Replace("(partes)", string.Empty, StringComparison.OrdinalIgnoreCase).Trim();
            if (buscado.Length == 0) { continue; }
            // El nombre de la carpeta puede venir recortado: basta que el titulo empiece igual (el mas corto gana).
            var indice = arriba.Where(n => !deNota.ContainsKey(n.Id) && n.Etiqueta.StartsWith(buscado, StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n.Etiqueta.Length).ThenBy(n => n.Etiqueta, StringComparer.Ordinal).FirstOrDefault();
            if (indice is null) { continue; }
            orden[ruta] = orden.Count;
            nombre[ruta] = indice.Etiqueta;
            deNota[indice.Id] = ruta;
            foreach (var n in suyas) { deNota[n.Id] = ruta; }
        }
        return res;
    }

    // Grupos que no son una carpeta ('|' no se admite en el nombre de una carpeta).
    private const string Derogadas = "|1";
    private const string Etiquetas = "|2";
    private const string Adjuntos = "|3";
    private const string Pendientes = "|4";

    private static string ClaveGrupo(CerebroNodoDto n)
        => n.Tipo == CerebroEnlaceTipos.Nota ? (n.Derogada ? Derogadas : Principal(n.Carpeta))
            : n.Tipo == CerebroEnlaceTipos.Etiqueta ? Etiquetas
            : n.Tipo == "missing" ? Pendientes : Adjuntos;

    private static int OrdenGrupo(string clave) => clave.Length == 0 ? 1 : clave[0] == '|' ? 1 + (clave[1] - '0') : 0;

    private static object[] Grupo(string clave, int total, IReadOnlyDictionary<string, string> colores) => clave switch
    {
        Derogadas => new object[] { "Derogadas", ColorDerogadas, total, 0 },
        Etiquetas => new object[] { "Etiquetas", ColorEtiquetas, total, 0 },
        Adjuntos => new object[] { "Adjuntos", ColorPendientes, total, 0 },
        Pendientes => new object[] { "Pendientes de crear", ColorPendientes, total, 1 },
        "" => new object[] { "Sin carpeta", ColorNeutro, total, 0 },
        _ => new object[] { clave, colores.GetValueOrDefault(clave, ColorNeutro), total, 0 },
    };

    private static int Tipo(string tipo)
        => tipo == CerebroEnlaceTipos.Nota ? 0 : tipo == CerebroEnlaceTipos.Etiqueta ? 1 : tipo == "missing" ? 2 : 3;
}
