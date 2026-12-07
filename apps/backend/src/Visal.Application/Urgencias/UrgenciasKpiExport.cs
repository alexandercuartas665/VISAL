using System.Globalization;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 8E (U13, R7): parametros de <c>GET /urgencias/indicadores.csv</c>. Solo unidad y rango (dias de Colombia); sin
/// texto libre. Sin rango = los ultimos 7 dias, como la pestana Indicadores.
/// </summary>
public sealed record UrgenciasKpiExportConsulta(Guid? UnidadId, DateOnly? Desde, DateOnly? Hasta);

/// <summary>Decision del endpoint: con Ok trae la unidad y el rango efectivo.</summary>
public sealed record UrgenciasKpiExportPlan(UrgenciasExportResultado Resultado, string? Mensaje, Guid UnidadId, DateOnly Desde, DateOnly Hasta);

/// <summary>R7: plan puro del endpoint (sin ASP.NET): gate fail-closed urgencias.kpis y validacion ANTES de escribir.</summary>
public static class UrgenciasKpiExportHttp
{
    public const string Ruta = "/urgencias/indicadores.csv";
    public const string Pantalla = "GET /urgencias/indicadores.csv";
    public const string MsgSinUnidad = "Para exportar los indicadores elige la unidad.";
    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    public static UrgenciasKpiExportPlan Preparar(UrgenciasPermisos permisos, UrgenciasKpiExportConsulta q, DateTimeOffset ahora)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        ArgumentNullException.ThrowIfNull(q);
        if (!permisos.Kpis) return new(UrgenciasExportResultado.Prohibido, UrgenciasKpiService.MsgSinPermisoKpis, Guid.Empty, default, default);
        if (q.UnidadId is not Guid unidad || unidad == Guid.Empty)
            return new(UrgenciasExportResultado.Invalido, MsgSinUnidad, Guid.Empty, default, default);
        var hoy = DateOnly.FromDateTime(ahora.ToOffset(Bogota).DateTime);
        var hasta = q.Hasta ?? hoy;
        var desde = q.Desde ?? hasta.AddDays(-6);
        if (hasta < desde || hasta.DayNumber - desde.DayNumber + 1 > UrgenciasKpiService.MaxDias)
            return new(UrgenciasExportResultado.Invalido, UrgenciasKpiService.MsgRango, Guid.Empty, default, default);
        return new(UrgenciasExportResultado.Ok, null, unidad, desde, hasta);
    }

    /// <summary>R8: urgencias-indicadores-&lt;codigo unidad&gt;-&lt;desde&gt;-&lt;hasta&gt;-&lt;HHmmss&gt;.csv (hora de Colombia).</summary>
    public static string NombreArchivo(string etiqueta, DateOnly desde, DateOnly hasta, DateTimeOffset ahora) =>
        string.Create(CultureInfo.InvariantCulture,
            $"urgencias-indicadores-{etiqueta}-{desde:yyyyMMdd}-{hasta:yyyyMMdd}-{ahora.ToOffset(Bogota):HHmmss}.csv");
}

/// <summary>
/// R7: filas del CSV agregado de indicadores (15.1, 15.2, 15.3 y el aviso etico al final). Funcion pura sobre el resumen
/// de la pantalla: CERO datos de paciente y cero ids (ni episodio, paciente ni profesional). Decimales con coma
/// (Excel en espanol con separador ';').
/// </summary>
public static class UrgenciasKpiCsv
{
    public const string Encabezado = "Seccion;Indicador;Clave;Detalle;Valor;Unidad;N;MuestraPequena;Objetivo;Alerta;Semaforo";
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-CO");

    public static IEnumerable<string> Lineas(UrgenciasKpiResumenDto r)
    {
        ArgumentNullException.ThrowIfNull(r);
        yield return Encabezado;
        const string s1 = "15.1", s2 = "15.2", s3 = "15.3";

        yield return Fila(s1, "Episodios llegados en el rango", "", $"{r.Desde:yyyy-MM-dd} a {r.Hasta:yyyy-MM-dd}", r.Llegados, "episodios", r.Llegados);
        yield return Valor(s1, "Llegada a triaje p75", "", r.LlegadaTriajeP75, "min");
        yield return Fila(s1, "Llegada a triaje p50", "", "", r.LlegadaTriaje.P50, "min", r.LlegadaTriaje.N);

        foreach (var n in r.TriajeMedico.Niveles)
        {
            var u = r.TriajeMedico.UmbralExcesoPct;
            yield return Fila(s1, "Triaje a primera valoracion medica p50", "", $"Nivel {n.Nivel}; objetivo {n.ObjetivoMin} min", n.P50, "min", n.N,
                n.MuestraPequena, u?.Objetivo, u?.Alerta, Sem(n.Semaforo));
            yield return Fila(s1, "Triaje a primera valoracion medica p75", "", $"Nivel {n.Nivel}", n.P75, "min", n.N, n.MuestraPequena);
            yield return Fila(s1, "Triaje a primera valoracion medica a tiempo", "", $"Nivel {n.Nivel}", n.PctATiempo, "%", n.N, n.MuestraPequena);
        }
        yield return Fila(s1, "Atendidos sin triaje", "", "", r.TriajeMedico.AtendidosSinTriaje, "episodios", null);
        if (r.TriajeMedico.Abreviados is { } ab)
        {
            // 8G (V4): conteo de triajes abreviados del Desastre, total y por color (no entran a los tiempos por nivel).
            yield return Fila(s1, "Triajes abreviados (Desastre)", "", "Total; no entran a los tiempos por nivel", ab.Total, "episodios", null);
            foreach (var col in ab.PorColor)
                yield return Fila(s1, "Triajes abreviados (Desastre)", "", col.Etiqueta, col.N, "episodios", null);
        }
        yield return Valor(s1, "Reevaluaciones a tiempo", $"{r.Reevaluaciones.ATiempo} de {r.Reevaluaciones.Total}", r.Reevaluaciones.PctATiempo, "%");
        yield return Valor(s1, "Abandono sin atencion", $"abandonos {r.Abandono.Abandonos}; cancelados tras llegar {r.Abandono.CanceladosTrasLlegada}",
            r.Abandono.Pct, "%");
        yield return Fila(s1, "Fugas (fuera del abandono)", "", "", r.Abandono.Fugas, "episodios", r.Abandono.Llegados);
        yield return Valor(s1, "Ocupacion de box p95 (dia maximo)", r.Ocupacion.DiaMaximo is { } dm ? $"{dm:yyyy-MM-dd}" : "",
            r.Ocupacion.P95MaximoPct, "%");
        foreach (var d in r.Ocupacion.Dias)
            yield return Fila(s1, "Ocupacion de box p95 por dia", "", $"{d.Dia:yyyy-MM-dd}", d.P95Pct, "%", d.Muestras);
        yield return Fila(s1, "Boxes activos hoy", "", "", r.Ocupacion.BoxesActivosHoy, "boxes", null);
        foreach (var n in r.Saturacion.Niveles)
            yield return Fila(s1, "Tiempo en saturacion", "", UrgenciasKpiCsvNombres.Saturacion(n.Nivel), n.Minutos, "min", null, null, null, null, "",
                n.Pct);
        yield return Fila(s1, "Tiempo sin evaluacion de saturacion", "", $"evaluados {r.Saturacion.MinutosEvaluados} min",
            r.Saturacion.MinutosSinEvaluacion, "min", null);
        yield return Valor(s1, "Saturacion Verde", "", r.Saturacion.VerdePct, "%");
        yield return Valor(s1, "Saturacion Roja", "", r.Saturacion.RojaPct, "%");
        yield return Valor(s1, "Saturacion Negra", "", r.Saturacion.NegraMin, "min");
        yield return Valor(s1, "Reconsulta en menos de 72 h", $"egresos {r.Reconsulta.Egresos}; reconsultas {r.Reconsulta.Reconsultas}",
            r.Reconsulta.Pct, "%");
        yield return Valor(s1, "Estancia p75", "", r.Estancia.P75Min, "min");
        yield return Fila(s1, "Estancia p50", "", "", r.Estancia.General.P50, "min", r.Estancia.General.N);
        foreach (var t in r.Estancia.PorTipo)
        {
            yield return Fila(s1, "Estancia por tipo de egreso p50", "", UrgenciasKpiService.TipoEgreso(t.Tipo), t.Tiempo.P50, "min", t.Tiempo.N);
            yield return Fila(s1, "Estancia por tipo de egreso p75", "", UrgenciasKpiService.TipoEgreso(t.Tipo), t.Tiempo.P75, "min", t.Tiempo.N);
        }
        if (r.Observacion.SedeConObservacion)
        {
            yield return Fila(s1, "Pasaron por observacion", "", "", r.Observacion.Pasaron, "episodios", null);
            yield return Valor(s1, "Estancia en observacion p75", "", r.Observacion.EstanciaP75Min, "min");
        }
        if (r.Mortalidad is { } mo)
        {
            // R-fix H-R-14 (D46): bloque de mortalidad; los fallecidos al llegar no entran a los tiempos de arriba.
            yield return Fila(s1, "Mortalidad - fallecidos", "", $"de {mo.Egresos} egresos", mo.Fallecidos, "episodios", mo.Egresos);
            yield return Fila(s1, "Mortalidad - fallecidos al llegar", "", "no entran a los tiempos", mo.FallecidosAlLlegar, "episodios", mo.Egresos);
            yield return Fila(s1, "Mortalidad sin los fallecidos al llegar", "", "(fallecidos - al llegar) / (egresos - al llegar)",
                mo.MortalidadSinAlLlegarPct, "%", mo.Egresos - mo.FallecidosAlLlegar);
            yield return Fila(s1, UrgenciasKpiMortalidadDto.LineaFueraDeTiempos, "", "llegada a triaje, triaje a medico y estancia",
                mo.FallecidosAlLlegar, "episodios", null);
        }
        if (r.Desvio is { } dv)
            yield return Fila(s1, "Prealertas desviadas a hospital de red", "", $"de {dv.Prealertas} prealertas", dv.Desviadas, "prealertas", dv.Prealertas);

        foreach (var h in r.CodigosHitos)
        {
            var det = $"desde {h.Desde}" + (h.ObjetivoMin is int o ? $"; objetivo {o} min" : "") + $"; marcados {h.Marcados}";
            yield return Fila(s2, $"Codigo {h.Tipo} - {h.Hito} p50", h.PctATiempo.Clave, det, h.Tiempo.P50, "min", h.Tiempo.N);
            yield return Valor(s2, $"Codigo {h.Tipo} - {h.Hito} a tiempo", det, h.PctATiempo, "%");
        }
        foreach (var b in r.CodigosBundle)
            yield return Valor(s2, $"Codigo {b.Tipo} - bundle completo", $"{b.Completos} de {b.N}", b.Pct, "%");

        var c = r.Calidad;
        // J7 / R7: solo como en pantalla (nombre, triajes, cambios, %, "sobre el umbral"); orden alfabetico, sin ranking, sin ids.
        foreach (var o in c.Overrides)
            yield return Fila(s3, "Cambios de nivel por profesional", "", $"{(string.IsNullOrWhiteSpace(o.Nombre) ? "(sin nombre)" : o.Nombre)}; cambios {o.Overrides}",
                o.Pct, "%", o.Triajes, null, null, null, o.SobreUmbral ? "Sobre el umbral" : "");
        yield return Fila(s3, "Cambios de nivel - promedio", UrgenciasKpiClaves.OverridesDesviaciones, "", c.OverridesPromedioPct, "%", null);
        yield return Fila(s3, "Cambios de nivel - desviacion estandar", UrgenciasKpiClaves.OverridesDesviaciones, "desviaciones para marcar",
            c.OverridesDesviacionPct, "%", null, null, c.UmbralDesviaciones?.Objetivo, c.UmbralDesviaciones?.Alerta);
        yield return Fila(s3, "Subtriaje", "", c.SubtriajeNota, null, "", null);
        if (c.Sobretriaje.Configurado)
            yield return Valor(s3, "Sobretriaje (aproximado)", $"{c.Sobretriaje.Sobretriados} de {c.Sobretriaje.Criticos} criticos", c.Sobretriaje.Pct, "%");
        else
            yield return Fila(s3, "Sobretriaje (aproximado)", UrgenciasKpiClaves.SobretriajePct, "sin configurar", null, "%", null);
        if (c.Concordancia is { } k)
        {
            yield return Fila(s3, "Concordancia entre observadores (kappa)", k.Kappa.Clave,
                (k.Nota is null ? "" : k.Nota + "; ") + "evaluacion ciega por Calidad; excluye casos sensibles", k.Kappa.Valor, "kappa", k.Kappa.N,
                k.Kappa.MuestraPequena, k.Kappa.Umbral?.Objetivo, k.Kappa.Umbral?.Alerta, Sem(k.Kappa.Semaforo), formato: "0.00");
            for (var i = 0; i < k.Matriz.Count; i++)
                yield return Fila(s3, "Concordancia - matriz de conteos", "", $"original {i + 1}; ciego 1 a 5: {string.Join(" | ", k.Matriz[i])}",
                    k.Matriz[i].Sum(), "muestras", null);
            yield return Fila(s3, "Concordancia - muestras pendientes", "", "", k.Pendientes, "muestras", null);
            yield return Fila(s3, "Concordancia - fuera de escala", "", "niveles fuera de 1 a 5", k.FueraDeEscala, "muestras", null);
        }
        yield return Fila(s3, "Aviso de uso etico", "", c.AvisoEtico, null, "", null);
    }

    private static string Valor(string seccion, string indicador, string detalle, KpiValorDto v, string unidad) =>
        Fila(seccion, indicador, v.Clave, detalle, v.Valor, unidad, v.N, v.MuestraPequena, v.Umbral?.Objetivo, v.Umbral?.Alerta, Sem(v.Semaforo));

    private static string Fila(string seccion, string indicador, string clave, string detalle, decimal? valor, string unidad, int? n,
        bool? muestraPequena = null, decimal? objetivo = null, decimal? alerta = null, string semaforo = "", decimal? pct = null,
        string formato = "0.##")
    {
        var det = pct is decimal p ? (detalle.Length > 0 ? detalle + "; " : "") + Num(p, "0.##") + " %" : detalle;
        return string.Join(';',
            UrgenciasKpiService.Csv(seccion), UrgenciasKpiService.Csv(indicador), UrgenciasKpiService.Csv(clave), UrgenciasKpiService.Csv(det),
            Num(valor, formato), UrgenciasKpiService.Csv(unidad), n?.ToString(CultureInfo.InvariantCulture) ?? "",
            muestraPequena is bool mp ? (mp ? "Si" : "No") : "", Num(objetivo, "0.##"), Num(alerta, "0.##"), UrgenciasKpiService.Csv(semaforo));
    }

    private static string Num(decimal? v, string formato) => v is decimal d ? d.ToString(formato, Es) : "";

    private static string Sem(KpiSemaforo s) => s switch
    {
        KpiSemaforo.SinDatos => "Sin datos",
        KpiSemaforo.SinUmbral => "Sin umbral",
        KpiSemaforo.Cumple => "Cumple",
        KpiSemaforo.Atencion => "Atencion",
        KpiSemaforo.Alerta => "Alerta",
        _ => "",
    };
}

internal static class UrgenciasKpiCsvNombres
{
    public static string Saturacion(Visal.Domain.Entities.SaturacionNivel n) => n switch
    {
        Visal.Domain.Entities.SaturacionNivel.Verde => "Verde",
        Visal.Domain.Entities.SaturacionNivel.Amarilla => "Amarilla",
        Visal.Domain.Entities.SaturacionNivel.Roja => "Roja",
        _ => "Negra",
    };
}
