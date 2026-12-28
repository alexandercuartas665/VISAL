namespace Visal.SuperAdmin.Facturacion;

/// <summary>
/// IMP-154: orden de los formularios por tipo dentro de un archivo de cuenta medica con "Ordenar por
/// CUP": manda el CUP (numericos ascendentes, luego los que empiezan por letra) y dentro de cada CUP
/// la fecha. Una misma HC base puede aportar VARIAS filas (dos evoluciones o notas guardadas dentro de
/// ella), asi que no se puede indexar por el id de la HC: eso tumbaba el ZIP completo.
/// </summary>
public static class FormulariosZipOrden
{
    public static List<T> PorCup<T>(
        IEnumerable<T> filas, Func<T, string?> cup, Func<T, DateTimeOffset> fecha, IReadOnlyList<bool> fechasDesc)
    {
        var ordenadas = filas
            .Select(f => (Fila: f, Clave: TipologiaZipService.CupSortKey(cup(f))))
            .OrderBy(x => x.Clave.Grupo)
            .ThenBy(x => x.Clave.Alfa, StringComparer.Ordinal)
            .ThenBy(x => x.Clave.Num);
        if (fechasDesc.Count == 0) { fechasDesc = new[] { false }; }
        foreach (var desc in fechasDesc)
        {
            ordenadas = desc
                ? ordenadas.ThenByDescending(x => fecha(x.Fila))
                : ordenadas.ThenBy(x => fecha(x.Fila));
        }
        return ordenadas.Select(x => x.Fila).ToList();
    }
}
