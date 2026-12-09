namespace Visal.SuperAdmin.Facturacion;

/// <summary>
/// IMP-111: orden de los PDF de autorizacion dentro de un archivo de cuenta medica. Con "Ordenar por
/// CUP" manda el CUP (numericos ascendentes, luego los que empiezan por letra, sin CUP al final). En
/// los dos casos sigue la fecha de creacion de la asignacion y, a igual fecha (asignaciones creadas en
/// el mismo lote), el consecutivo AS: sin ese desempate el orden quedaba al azar.
/// </summary>
public static class AutorizacionesZipOrden
{
    public static List<T> Ordenar<T>(
        IEnumerable<T> items, Func<T, string?> cup, Func<T, DateTimeOffset> creada, Func<T, long> consecutivo, bool porCup)
    {
        var ordenados = porCup
            ? items.OrderBy(x => TipologiaZipService.CupSortKey(cup(x)).Grupo)
                .ThenBy(x => TipologiaZipService.CupSortKey(cup(x)).Alfa, StringComparer.Ordinal)
                .ThenBy(x => TipologiaZipService.CupSortKey(cup(x)).Num)
                .ThenBy(creada)
            : items.OrderBy(creada);
        return ordenados.ThenBy(consecutivo).ToList();
    }
}
