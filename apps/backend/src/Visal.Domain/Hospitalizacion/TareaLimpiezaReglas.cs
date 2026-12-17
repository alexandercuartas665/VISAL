using Visal.Domain.Entities;

namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Capa 9 doc 3 seccion 5 (ola 5): estados de una tarea de limpieza y lo que exige terminarla. Puro.
/// Pendiente -> EnCurso -> Terminada -> Verificada; Pendiente y EnCurso pueden cancelarse (la cama paso a mantenimiento o se
/// bloqueo) y Pendiente puede terminarse sin iniciar (el operario la hizo de una vez).
/// </summary>
public static class TareaLimpiezaReglas
{
    public static bool EstaAbierta(TareaLimpiezaEstado e) => e is TareaLimpiezaEstado.Pendiente or TareaLimpiezaEstado.EnCurso;

    public static string? Validar(TareaLimpiezaEstado actual, TareaLimpiezaEstado nuevo) => (actual, nuevo) switch
    {
        (TareaLimpiezaEstado.Pendiente, TareaLimpiezaEstado.EnCurso) => null,
        (TareaLimpiezaEstado.Pendiente or TareaLimpiezaEstado.EnCurso, TareaLimpiezaEstado.Terminada) => null,
        (TareaLimpiezaEstado.Pendiente or TareaLimpiezaEstado.EnCurso, TareaLimpiezaEstado.Cancelada) => null,
        (TareaLimpiezaEstado.Terminada, TareaLimpiezaEstado.Verificada) => null,
        _ => $"La limpieza esta {Texto(actual).ToLowerInvariant()}; no puede pasar a {Texto(nuevo).ToLowerInvariant()}.",
    };

    public static string Texto(TareaLimpiezaEstado e) => e switch
    {
        TareaLimpiezaEstado.Pendiente => "Pendiente",
        TareaLimpiezaEstado.EnCurso => "En curso",
        TareaLimpiezaEstado.Terminada => "Terminada",
        TareaLimpiezaEstado.Verificada => "Verificada",
        _ => "Cancelada",
    };

    public static string Texto(TareaLimpiezaTipo t) => t switch
    {
        TareaLimpiezaTipo.Rutinaria => "Rutinaria",
        TareaLimpiezaTipo.Terminal => "Terminal",
        TareaLimpiezaTipo.TerminalAislamiento => "Terminal por aislamiento",
        _ => "Mantenimiento",
    };

    /// <summary>Tipo segun de donde viene la cama: un paciente aislado o una vecina de un aislamiento piden limpieza terminal.</summary>
    public static TareaLimpiezaTipo TipoPara(LocationAislamiento? aislamientoPrevio, bool fueVecinaDeAislamiento) =>
        aislamientoPrevio is not null || fueVecinaDeAislamiento ? TareaLimpiezaTipo.TerminalAislamiento : TareaLimpiezaTipo.Rutinaria;

    /// <summary>
    /// Lista de la sede para el tipo (la Terminal sirve tambien para la de aislamiento si esta no tiene la suya) contra las
    /// claves marcadas. Devuelve las etiquetas obligatorias que faltan.
    /// </summary>
    public static IReadOnlyList<string> Faltantes(IReadOnlyList<ChecklistItem> lista, IReadOnlyCollection<string> marcadas) =>
        lista.Where(i => i.Obligatorio && !marcadas.Contains(i.Clave)).Select(i => i.Etiqueta).ToList();

    public static IReadOnlyList<ChecklistItem> ListaPara(IReadOnlyDictionary<TareaLimpiezaTipo, List<ChecklistItem>> listas, TareaLimpiezaTipo tipo) =>
        listas.TryGetValue(tipo, out var l) && l.Count > 0 ? l
        : tipo == TareaLimpiezaTipo.TerminalAislamiento && listas.TryGetValue(TareaLimpiezaTipo.Terminal, out var t) ? t
        : [];

    /// <summary>Percentil 75 (minutos) de las limpiezas terminadas; null sin datos.</summary>
    public static int? P75(IEnumerable<double> minutos)
    {
        var l = minutos.Where(m => m >= 0).OrderBy(m => m).ToList();
        if (l.Count == 0) return null;
        var pos = (int)Math.Ceiling(0.75 * l.Count) - 1;
        return (int)Math.Round(l[Math.Clamp(pos, 0, l.Count - 1)]);
    }
}
