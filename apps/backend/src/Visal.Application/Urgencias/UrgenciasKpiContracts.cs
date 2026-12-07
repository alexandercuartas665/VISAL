using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 7A (doc 4 seccion 5.7, `2.` seccion 15, alcance aprobado con J1-J12): indicadores de una unidad de
/// urgencias y export CSV de la Lista. Solo lectura. Los umbrales salen de <c>UrgenciasPolicy.KpiUmbralesJson</c> de la
/// sede (J3: clave ausente = sin umbral, nunca un default en C#); el sentido de cada indicador si va en C#.
/// </summary>
public interface IUrgenciasKpiService
{
    /// <summary>
    /// Indicadores de la unidad (+ unidades de Observacion de su sede) para las llegadas entre <paramref name="desde"/> y
    /// <paramref name="hasta"/>, dias de Colombia inclusive (J8). Requiere urgencias.kpis (J1, fail-closed). Cache 60 s por
    /// tenant + unidad + rango; <paramref name="refrescar"/> la salta.
    /// </summary>
    Task<UrgenciasKpiResumenDto> GetResumenAsync(Guid unidadLocationId, DateOnly desde, DateOnly hasta, bool tienePermisoKpis,
        bool refrescar = false, CancellationToken ct = default);

    /// <summary>
    /// CSV de la Lista con sus mismos filtros (J6): primera linea = encabezado; el BOM lo escribe quien entrega el archivo.
    /// Requiere Ver; exige unidad o sede (J2); rango por defecto 7 dias, maximo 93. Al terminar (o si se corta) deja la fila
    /// de Exportacion de la Capa 20 con los filtros (el texto buscado solo como true/false) y las filas exportadas.
    /// </summary>
    IAsyncEnumerable<string> ExportarEpisodiosCsvAsync(UrgenciasFiltro filtro, bool tienePermisoVer, bool tieneSensibles,
        CancellationToken ct = default);

    /// <summary>7B (K1): codigo de la unidad o de la sede del filtro para el nombre del archivo (solo A-Z, 0-9 y guion; sin PHI).</summary>
    Task<string> EtiquetaExportAsync(UrgenciasFiltro filtro, CancellationToken ct = default);

    /// <summary>
    /// Ola 8E (U13, R7, R8): CSV agregado de los indicadores de la pantalla (15.1, 15.2, 15.3 + aviso etico), sin datos de
    /// paciente ni ids. Requiere urgencias.kpis. Al terminar (o si se corta) deja la fila de Exportacion de la Capa 20.
    /// </summary>
    IAsyncEnumerable<string> ExportarIndicadoresCsvAsync(Guid unidadLocationId, DateOnly desde, DateOnly hasta, bool tienePermisoKpis,
        CancellationToken ct = default);
}

/// <summary>Sentido del indicador (J3): semantica en C#, el valor del umbral en la politica.</summary>
public enum KpiSentido { MenorEsMejor = 0, MayorEsMejor = 1 }

/// <summary>Color del indicador. SinDatos = n 0 (J4); SinUmbral = clave ausente en KpiUmbralesJson (J3).</summary>
public enum KpiSemaforo { SinDatos = 0, SinUmbral = 1, Cumple = 2, Atencion = 3, Alerta = 4 }

public sealed record KpiUmbralDto(decimal Objetivo, decimal Alerta);

/// <summary>Valor de un indicador con su n (J4: siempre visible; n &lt; 20 = muestra pequena), umbral y color.</summary>
public sealed record KpiValorDto(string Clave, decimal? Valor, int N, bool MuestraPequena, KpiSentido Sentido, KpiUmbralDto? Umbral,
    KpiSemaforo Semaforo);

/// <summary>Tiempos en minutos (nearest-rank, J4). Sin datos: n 0 y percentiles null.</summary>
public sealed record KpiTiempoDto(int N, decimal? P50, decimal? P75);

public sealed record UrgenciasKpiTriajeNivelDto(int Nivel, int N, decimal? P50, decimal? P75, int ObjetivoMin, decimal? PctATiempo,
    bool MuestraPequena, KpiSemaforo Semaforo);

/// <summary>
/// 15.1 triaje -> primera valoracion medica por nivel del primer triaje. A tiempo = dentro del TiempoObjetivoMin guardado
/// en ese triaje. Color por nivel: mediana (p50) contra el objetivo + los % de exceso de la clave triajeMedicoAlertaPct.
/// </summary>
public sealed record UrgenciasKpiTriajeMedicoDto(IReadOnlyList<UrgenciasKpiTriajeNivelDto> Niveles, int AtendidosSinTriaje, KpiUmbralDto? UmbralExcesoPct,
    UrgenciasKpiAbreviadosDto? Abreviados = null);

/// <summary>
/// 8G (T3, V4): episodios del rango cuyo primer triaje es abreviado (Desastre), total y por color. No entran a los tiempos
/// por nivel, al cumplimiento, al sobretriaje, a los overrides ni a la concordancia; si a la llegada a triaje.
/// </summary>
public sealed record UrgenciasKpiAbreviadosDto(int Total, IReadOnlyList<UrgenciasKpiAbreviadoColorDto> PorColor)
{
    public const string Nota = "Triajes abreviados del Desastre: no entran a los tiempos por nivel.";
}

public sealed record UrgenciasKpiAbreviadoColorDto(ColorAbreviado Color, string Etiqueta, int N);

public sealed record UrgenciasKpiReevaluacionesDto(KpiValorDto PctATiempo, int ATiempo, int Total);

/// <summary>Q1: % = (Abandono + cancelados tras llegar) / llegados; las fugas van aparte y fuera del numerador.</summary>
public sealed record UrgenciasKpiAbandonoDto(KpiValorDto Pct, int Abandonos, int CanceladosTrasLlegada, int Fugas, int Llegados);

public sealed record UrgenciasKpiOcupacionDiaDto(DateOnly Dia, decimal P95Pct, int Muestras);

/// <summary>Q4: muestreo cada 15 min; denominador = boxes activos no bloqueados de HOY (no hay historial de bloqueo).</summary>
public sealed record UrgenciasKpiOcupacionDto(KpiValorDto P95MaximoPct, DateOnly? DiaMaximo, int BoxesActivosHoy,
    IReadOnlyList<UrgenciasKpiOcupacionDiaDto> Dias);

/// <summary>Ola 8A (O4 de la 7B): minutos con 1 decimal (un color con menos de medio minuto ya no se ve como 0 min).</summary>
public sealed record UrgenciasKpiSaturacionNivelDto(SaturacionNivel Nivel, decimal Minutos, decimal? Pct);

/// <summary>Tiempo con evento por color sobre el tiempo evaluado; el tiempo sin evento sale aparte (no cuenta como Verde).</summary>
public sealed record UrgenciasKpiSaturacionDto(IReadOnlyList<UrgenciasKpiSaturacionNivelDto> Niveles, int MinutosEvaluados,
    int MinutosSinEvaluacion, KpiValorDto VerdePct, KpiValorDto RojaPct, KpiValorDto NegraMin);

/// <summary>J5: reconsulta por reconsultaDe.episodioId; SelloDesde = primer egreso del rango con sello de la Ola 6.</summary>
public sealed record UrgenciasKpiReconsultaDto(KpiValorDto Pct, int Egresos, int Reconsultas, DateTimeOffset? SelloDesde);

public sealed record UrgenciasKpiEstanciaTipoDto(EpisodioTipoEgreso Tipo, KpiTiempoDto Tiempo);

public sealed record UrgenciasKpiEstanciaDto(KpiValorDto P75Min, KpiTiempoDto General, IReadOnlyList<UrgenciasKpiEstanciaTipoDto> PorTipo);

public sealed record UrgenciasKpiObservacionDto(bool SedeConObservacion, int Pasaron, KpiValorDto EstanciaP75Min, KpiTiempoDto Estancia);

/// <summary>Q5: por tipo de codigo y hito de la foto del checklist; Desde = "activacion" o "llegada" (dato de la politica).</summary>
public sealed record UrgenciasKpiCodigoHitoDto(string Tipo, string Hito, string Desde, int? ObjetivoMin, int N, int Marcados,
    KpiTiempoDto Tiempo, KpiValorDto PctATiempo);

/// <summary>Q5: bundle = todos los hitos obligatorios marcados dentro de su objetivo.</summary>
public sealed record UrgenciasKpiCodigoBundleDto(string Tipo, int N, int Completos, KpiValorDto Pct);

public sealed record UrgenciasKpiOverrideProfesionalDto(Guid ProfesionalId, string Nombre, int Triajes, int Overrides, decimal Pct, bool SobreUmbral);

/// <summary>Q3: aproximado (sin documentos de HC de los tipos configurados); sin lista = no configurado.</summary>
public sealed record UrgenciasKpiSobretriajeDto(bool Configurado, IReadOnlyList<string> TiposDocumento, KpiValorDto Pct, int Criticos, int Sobretriados);

/// <summary>
/// Ola 8E (U12, R5, R6): concordancia entre observadores. Kappa ponderado lineal con 2 decimales (MayorEsMejor, clave
/// concordanciaKappa), matriz 5x5 de conteos (filas = nivel original, columnas = nivel ciego), muestras pendientes de la
/// poblacion y pares fuera de escala. Nota = "sin datos" o "indeterminado" cuando no hay valor. Sin ids ni pacientes.
/// </summary>
public sealed record UrgenciasKpiConcordanciaDto(KpiValorDto Kappa, IReadOnlyList<IReadOnlyList<int>> Matriz, int Pendientes, int FueraDeEscala,
    string? Nota);

/// <summary>15.3 sin ranking (J7): overrides ordenados por nombre; subtriaje no disponible (Q2); kappa desde la 8E (U12).</summary>
public sealed record UrgenciasKpiCalidadDto(IReadOnlyList<UrgenciasKpiOverrideProfesionalDto> Overrides, decimal? OverridesPromedioPct,
    decimal? OverridesDesviacionPct, KpiUmbralDto? UmbralDesviaciones, string SubtriajeNota, UrgenciasKpiSobretriajeDto Sobretriaje,
    string AvisoEtico,
    // Ola 8E (R6, opcional al final como Desvio): concordancia entre observadores.
    UrgenciasKpiConcordanciaDto? Concordancia = null);

/// <summary>
/// Ola 8B-2 (N7): prealertas de la unidad creadas en el periodo (n) y cuantas se desviaron a un hospital de red con
/// saturacion Negra. Conteo sin umbral ni color.
/// </summary>
public sealed record UrgenciasKpiDesvioDto(int Prealertas, int Desviadas);

/// <summary>Resumen de indicadores (J8: devuelve el rango efectivo aplicado, en dias de Colombia y en UTC).</summary>
public sealed record UrgenciasKpiResumenDto(
    Guid UnidadLocationId, string UnidadNombre, DateOnly Desde, DateOnly Hasta, DateTimeOffset DesdeUtc, DateTimeOffset HastaUtc,
    DateTimeOffset GeneradoEn, int Llegados,
    KpiValorDto LlegadaTriajeP75, KpiTiempoDto LlegadaTriaje,
    UrgenciasKpiTriajeMedicoDto TriajeMedico,
    UrgenciasKpiReevaluacionesDto Reevaluaciones,
    UrgenciasKpiAbandonoDto Abandono,
    UrgenciasKpiOcupacionDto Ocupacion,
    UrgenciasKpiSaturacionDto Saturacion,
    UrgenciasKpiReconsultaDto Reconsulta,
    UrgenciasKpiEstanciaDto Estancia,
    UrgenciasKpiObservacionDto Observacion,
    IReadOnlyList<UrgenciasKpiCodigoHitoDto> CodigosHitos,
    IReadOnlyList<UrgenciasKpiCodigoBundleDto> CodigosBundle,
    UrgenciasKpiCalidadDto Calidad,
    // Ola 8B-2 (N7, opcional al final): prealertas desviadas del periodo.
    UrgenciasKpiDesvioDto? Desvio = null,
    // R-fix H-R-14 (opcional al final): mortalidad con los fallecidos al llegar aparte.
    UrgenciasKpiMortalidadDto? Mortalidad = null);

/// <summary>
/// R-fix H-R-14 (D46): egresos del periodo, fallecidos, de ellos fallecidos al llegar y mortalidad sin ellos
/// ((fallecidos - al llegar) / (egresos - al llegar), %). Los fallecidos al llegar tampoco entran a los tiempos. Sin umbral.
/// </summary>
public sealed record UrgenciasKpiMortalidadDto(int Egresos, int Fallecidos, int FallecidosAlLlegar, decimal? MortalidadSinAlLlegarPct)
{
    public const string LineaFueraDeTiempos = "Fallecidos al llegar (no entran al calculo)";
}

/// <summary>Claves de KpiUmbralesJson que lee la Ola 7 ({"clave":{"objetivo":n,"alerta":n}}; ausente = sin color).</summary>
public static class UrgenciasKpiClaves
{
    public const string LlegadaTriajeP75Min = "llegadaTriajeP75Min";
    /// <summary>Objetivo y alerta = % de exceso de la mediana sobre el TiempoObjetivoMin del nivel (el requerimiento propone 0 y 50).</summary>
    public const string TriajeMedicoAlertaPct = "triajeMedicoAlertaPct";
    public const string ReevaluacionesATiempoPct = "reevaluacionesATiempoPct";
    public const string AbandonoPct = "abandonoPct";
    public const string OcupacionBoxP95Pct = "ocupacionBoxP95Pct";
    public const string SaturacionVerdePct = "saturacionVerdePct";
    public const string SaturacionRojaPct = "saturacionRojaPct";
    public const string SaturacionNegraMin = "saturacionNegraMin";
    public const string Reingreso72hPct = "reingreso72hPct";
    public const string EstanciaP75Min = "estanciaP75Min";
    public const string ObservacionEstanciaP75Min = "observacionEstanciaP75Min";
    /// <summary>Alerta = k desviaciones estandar sobre el promedio de overrides (el requerimiento propone 2).</summary>
    public const string OverridesDesviaciones = "overridesDesviaciones";
    /// <summary>Ademas de objetivo y alerta lleva "tiposDocumento": ["..."] (Q3); sin la lista el indicador no se calcula.</summary>
    public const string SobretriajePct = "sobretriajePct";
    /// <summary>Ola 8E (R5): kappa ponderado lineal, MayorEsMejor (requerimiento 15.3: objetivo 0.70).</summary>
    public const string ConcordanciaKappa = "concordanciaKappa";
    public static string CodigoHito(string tipo, string hito) => $"codigo_{tipo}_{hito}";
    public static string CodigoBundle(string tipo) => $"codigo_{tipo}_bundle";
}
