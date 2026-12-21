using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 7A: indicadores de `2.` seccion 15 y export CSV de la Lista. Solo lectura sobre sellos ya guardados
/// (llegada, triaje, primer medico tratante, reevaluaciones, ubicaciones, eventos de saturacion, hitos de codigos,
/// reconsultaDe); nada se recalcula en la UI. El query filter del contexto acota al tenant y toda consulta va por la
/// unidad (+ unidades de Observacion de su sede, J2). Percentiles nearest-rank (J4). Ver el bloque "Ola 7A construida".
/// </summary>
public sealed class UrgenciasKpiService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    TimeProvider clock,
    IMemoryCache cache,
    IUrgenciasPolicyService politicas,
    IUrgenciasEpisodioService urgencias,
    IClinicalReadAuditor auditor) : IUrgenciasKpiService
{
    public const int MaxDias = 93;
    public const int ExportDiasPorDefecto = 7;
    public const int MuestraPequenaN = 20;
    public const int MuestreoOcupacionMin = 15;
    /// <summary>Definicion del indicador 15.3 (Q3), no un umbral: egreso en menos de 2 h desde la llegada.</summary>
    public const int SobretriajeVentanaMin = 120;
    public const string PantallaExport = "GET /urgencias/export.csv";
    public const string MsgSinPermisoKpis = "Ver los indicadores requiere el permiso urgencias.kpis.";
    public const string MsgSinPermisoVer = "Exportar la lista requiere el permiso urgencias.";
    public const string MsgExportSinAlcance = "Para exportar elige la unidad o la sede.";
    public const string MsgRango = "El rango maximo es de 93 dias y la fecha final no puede ser anterior a la inicial.";
    // IMP-141: texto para el usuario (antes decia "hasta que exista el ingreso a hospitalizacion (H1)", que ya existe).
    public const string SubtriajeNoDisponible = "Aun no se calcula: falta construir el cruce del triaje con los ingresos a hospitalizacion.";
    /// <summary>J7: aviso de uso etico literal del requerimiento (`2.` seccion 15.3), sin tildes (ASCII).</summary>
    public const string AvisoEtico = "El tablero NO es herramienta de evaluacion punitiva automatica. Overrides y subtriaje se discuten en comite de calidad con contexto clinico. El sistema solo expone los datos.";
    public const string Encabezado = "Numero;Paciente;Documento;Estado;Nivel;Llegada;Triaje;Box;Medico;Egreso;Destino;Duracion;Reconsulta";
    public const string Reservado = "Reservado";

    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    // ---------------- indicadores ----------------

    public async Task<UrgenciasKpiResumenDto> GetResumenAsync(Guid unidadLocationId, DateOnly desde, DateOnly hasta, bool tienePermisoKpis,
        bool refrescar = false, CancellationToken ct = default)
    {
        if (!tienePermisoKpis) throw new InvalidOperationException(MsgSinPermisoKpis);
        if (hasta < desde || hasta.DayNumber - desde.DayNumber + 1 > MaxDias) throw new InvalidOperationException(MsgRango);
        var tenantId = tenant.TenantId ?? throw new InvalidOperationException("No hay un tenant activo.");
        var clave = $"urg-kpi:{tenantId:N}:{unidadLocationId:N}:{desde:yyyyMMdd}:{hasta:yyyyMMdd}";
        if (!refrescar && cache.TryGetValue(clave, out UrgenciasKpiResumenDto? enCache) && enCache is not null) return enCache;
        var r = await CalcularAsync(unidadLocationId, desde, hasta, ct);
        cache.Set(clave, r, CacheTtl);
        return r;
    }

    /// <summary>Inicio del dia de Colombia en UTC (J8).</summary>
    public static DateTimeOffset InicioDia(DateOnly dia) => new DateTimeOffset(dia.ToDateTime(TimeOnly.MinValue), Bogota).ToUniversalTime();

    private async Task<UrgenciasKpiResumenDto> CalcularAsync(Guid unidadLocationId, DateOnly desde, DateOnly hasta, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var ahora = clock.GetUtcNow();
        var ini = InicioDia(desde);
        var fin = InicioDia(hasta.AddDays(1));   // exclusivo
        var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId, ct)
            ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
        if (unidad.Nivel != LocationNivel.Unidad || unidad.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("La ubicacion elegida no es una unidad de urgencias.");
        var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct);
        var politica = sede is Guid s ? await politicas.GetAsync(s, ct) : await politicas.GetDelTenantAsync(ct);
        var umbrales = Umbrales.Leer(politica.KpiUmbralesJson);
        var unidadesObs = await UrgenciasTableroService.UnidadesObservacionAsync(db, sede, ct);
        var unidadIds = new List<Guid> { unidad.Id };
        unidadIds.AddRange(unidadesObs.Select(u => u.Id));

        // Episodios llegados en el rango (J8: por LlegadaEn), de la unidad o de su observacion; sin EnteredInError (Q1).
        var filas = await (from e in db.Episodios.AsNoTracking()
                           join i in db.UrgenciasIngresos.AsNoTracking() on e.Id equals i.EpisodioId
                           where e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.Estado != EpisodioEstado.EnteredInError
                               && e.UnidadActualId != null && unidadIds.Contains(e.UnidadActualId.Value)
                               && i.LlegadaEn != null && i.LlegadaEn >= ini && i.LlegadaEn < fin
                           select new EpFila(e.Id, e.Estado, e.TipoEgreso, i.LlegadaEn!.Value, e.FechaFin, e.DatosExtraJson))
            .ToListAsync(ct);
        var ids = filas.Select(f => f.Id).ToList();
        var triajes = ids.Count == 0 ? new List<TriajeFila>()
            : await db.Triajes.AsNoTracking().Where(t => ids.Contains(t.EpisodioId))
                .Select(t => new TriajeFila(t.EpisodioId, t.Secuencia, t.OcurridoEn, t.NivelFinal, t.TiempoObjetivoMin, t.EsOverride, t.ProfesionalId,
                    t.Tipo, t.Tipo == TriajeTipo.Abreviado ? t.RespuestasJson : null))
                .ToListAsync(ct);
        var primerTriaje = triajes.GroupBy(t => t.EpisodioId).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Secuencia).First());
        var primerMedico = ids.Count == 0 ? new Dictionary<Guid, DateTimeOffset>()
            : (await db.EpisodioParticipantes.AsNoTracking()
                    .Where(p => ids.Contains(p.EpisodioId) && p.Rol == ParticipanteRol.MedicoTratante)
                    .Select(p => new { p.EpisodioId, p.Desde }).ToListAsync(ct))
                .GroupBy(p => p.EpisodioId).ToDictionary(g => g.Key, g => g.Min(p => p.Desde));

        // R-fix H-R-14 (D46): los fallecidos al llegar se cuentan aparte y no entran a los tiempos (llegada a triaje, triaje a
        // medico, estancia y estancia por tipo de egreso).
        var paraTiempos = filas.Where(f => !f.FallecidoAlLlegar).ToList();
        // 15.1 llegada -> triaje (p75). 8G (T3): el abreviado SI cuenta (es el primer triaje: mide la espera para ser clasificado).
        var llegadaTriaje = Ordenar(paraTiempos.Where(f => primerTriaje.ContainsKey(f.Id)).Select(f => Min0(primerTriaje[f.Id].OcurridoEn - f.Llegada)));
        var llegadaTriajeDto = Tiempo(llegadaTriaje);
        var (hitos, bundles) = await CodigosAsync(db, unidadIds, ini, fin, ahora, umbrales, ct);

        return new UrgenciasKpiResumenDto(unidad.Id, unidad.Nombre, desde, hasta, ini, fin, ahora, filas.Count,
            Valor(UrgenciasKpiClaves.LlegadaTriajeP75Min, llegadaTriajeDto.P75, llegadaTriaje.Count, KpiSentido.MenorEsMejor, umbrales),
            llegadaTriajeDto,
            TriajeMedico(paraTiempos, primerTriaje, primerMedico, politica.OrdenNivelesAscendente, umbrales),
            await ReevaluacionesAsync(db, ids, ahora, umbrales, ct),
            Abandono(filas, umbrales),
            await OcupacionAsync(db, unidad.Id, desde, hasta, ahora, umbrales, ct),
            await SaturacionAsync(db, unidad.Id, ini, fin, ahora, umbrales, ct),
            await ReconsultaAsync(db, filas, umbrales, ct),
            Estancia(paraTiempos, umbrales),
            await ObservacionAsync(db, ids, unidadesObs, ahora, umbrales, ct),
            hitos,
            bundles,
            await CalidadAsync(db, filas, triajes, primerTriaje, politica, umbrales, ct),
            await DesvioAsync(db, unidadIds, ini, fin, ct),
            Mortalidad(filas));
    }

    /// <summary>
    /// R-fix H-R-14 (D46): fallecidos entre los egresos del periodo, de ellos los fallecidos al llegar
    /// (<c>DatosExtraJson.fallecimiento.fallecidoAlLlegar</c>) y la mortalidad sin ellos: (fallecidos - al llegar) /
    /// (egresos - al llegar). Sin umbral (la politica no tiene umbral de mortalidad).
    /// </summary>
    private static UrgenciasKpiMortalidadDto Mortalidad(List<EpFila> filas)
    {
        var egresos = filas.Where(f => f.Estado == EpisodioEstado.Finished && f.FechaFin is not null).ToList();
        var fallecidos = egresos.Count(f => f.TipoEgreso == EpisodioTipoEgreso.Fallecimiento);
        var alLlegar = egresos.Count(f => f.FallecidoAlLlegar);
        var base0 = egresos.Count - alLlegar;
        return new UrgenciasKpiMortalidadDto(egresos.Count, fallecidos, alLlegar,
            base0 <= 0 ? null : R(100m * (fallecidos - alLlegar) / base0));
    }

    /// <summary>
    /// Ola 8B-2 (N7): prealertas de la unidad (o de su observacion) por PrealertaEn en el periodo y cuantas llevan la clave
    /// desvio (jsonb, sin LIKE). Conteo, sin umbral.
    /// </summary>
    private static async Task<UrgenciasKpiDesvioDto> DesvioAsync(IApplicationDbContext db, List<Guid> unidadIds, DateTimeOffset ini, DateTimeOffset fin,
        CancellationToken ct)
    {
        var desviadas = await (from e in db.Episodios.AsNoTracking()
                               join i in db.UrgenciasIngresos.AsNoTracking() on e.Id equals i.EpisodioId
                               where e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.Estado != EpisodioEstado.EnteredInError
                                   && e.UnidadActualId != null && unidadIds.Contains(e.UnidadActualId.Value)
                                   && i.PrealertaEn != null && i.PrealertaEn >= ini && i.PrealertaEn < fin
                               select JsonbDb.Texto(e.DatosExtraJson, UrgenciasDatosExtra.Desvio) != null).ToListAsync(ct);
        return new UrgenciasKpiDesvioDto(desviadas.Count, desviadas.Count(d => d));
    }

    private static UrgenciasKpiTriajeMedicoDto TriajeMedico(List<EpFila> filas, Dictionary<Guid, TriajeFila> primerTriaje,
        Dictionary<Guid, DateTimeOffset> primerMedico, bool ascendente, Umbrales umbrales)
    {
        var porNivel = new Dictionary<int, List<(decimal Min, int Objetivo, DateTimeOffset Oc)>>();
        var sinTriaje = 0;
        // 8G (T3, V4): el episodio cuyo primer triaje es abreviado se cuenta aparte (total y por color) y no entra por nivel.
        var abreviados = filas.Select(f => primerTriaje.TryGetValue(f.Id, out var t0) ? t0.Abreviado : null).OfType<ColorAbreviado>().ToList();
        foreach (var f in filas)
        {
            if (!primerMedico.TryGetValue(f.Id, out var medico)) continue;
            if (primerTriaje.TryGetValue(f.Id, out var pt) && pt.Tipo == TriajeTipo.Abreviado) continue;
            // D46: atendido antes de (o sin) triaje = se cuenta aparte, no entra al denominador.
            if (!primerTriaje.TryGetValue(f.Id, out var t) || t.OcurridoEn > medico) { sinTriaje++; continue; }
            if (!porNivel.TryGetValue(t.NivelFinal, out var l)) porNivel[t.NivelFinal] = l = [];
            l.Add((Min0(medico - t.OcurridoEn), t.TiempoObjetivoMin, t.OcurridoEn));
        }
        var umbral = umbrales.Umbral(UrgenciasKpiClaves.TriajeMedicoAlertaPct);
        var niveles = (ascendente ? porNivel.OrderBy(k => k.Key) : porNivel.OrderByDescending(k => k.Key)).Select(k =>
        {
            var tiempos = Ordenar(k.Value.Select(x => x.Min));
            var objetivo = k.Value.OrderByDescending(x => x.Oc).First().Objetivo;   // el del triaje mas reciente del nivel
            // Alcance Ola 7 item 2: el color compara la MEDIANA con el objetivo del nivel + el % de exceso de la clave.
            var p50 = Percentil(tiempos, 0.5m);
            var semaforo = umbral is null ? KpiSemaforo.SinUmbral
                : p50 <= objetivo * (1 + umbral.Objetivo / 100m) ? KpiSemaforo.Cumple
                : p50 > objetivo * (1 + umbral.Alerta / 100m) ? KpiSemaforo.Alerta : KpiSemaforo.Atencion;
            return new UrgenciasKpiTriajeNivelDto(k.Key, tiempos.Count, R(p50), R(Percentil(tiempos, 0.75m)), objetivo,
                R(100m * k.Value.Count(x => x.Min <= x.Objetivo) / k.Value.Count), tiempos.Count < MuestraPequenaN, semaforo);
        }).ToList();
        var abrev = new UrgenciasKpiAbreviadosDto(abreviados.Count, TriajeAbreviado.Colores
            .Select(c => new UrgenciasKpiAbreviadoColorDto(c, TriajeAbreviado.Etiqueta(c), abreviados.Count(x => x == c))).ToList());
        return new UrgenciasKpiTriajeMedicoDto(niveles, sinTriaje, umbral, abrev);
    }

    private static async Task<UrgenciasKpiReevaluacionesDto> ReevaluacionesAsync(IApplicationDbContext db, List<Guid> ids, DateTimeOffset ahora,
        Umbrales umbrales, CancellationToken ct)
    {
        var reev = ids.Count == 0 ? []
            : await db.ReevaluacionesProgramadas.AsNoTracking().Where(r => ids.Contains(r.EpisodioId))
                .Select(r => new { r.Estado, r.VenceEn, r.CumplidaEn }).ToListAsync(ct);
        int total = 0, aTiempo = 0;
        foreach (var r in reev)
        {
            switch (r.Estado)
            {
                case ReevaluacionEstado.Cumplida:
                    total++;
                    if (r.CumplidaEn is { } c && c <= r.VenceEn) aTiempo++;
                    break;
                case ReevaluacionEstado.Vencida:
                    total++;
                    break;
                case ReevaluacionEstado.Pendiente when r.VenceEn < ahora:   // vencida y aun no detectada por el worker
                    total++;
                    break;
            }
        }
        return new UrgenciasKpiReevaluacionesDto(
            Valor(UrgenciasKpiClaves.ReevaluacionesATiempoPct, total == 0 ? null : 100m * aTiempo / total, total, KpiSentido.MayorEsMejor, umbrales),
            aTiempo, total);
    }

    private static UrgenciasKpiAbandonoDto Abandono(List<EpFila> filas, Umbrales umbrales)
    {
        var abandonos = filas.Count(f => f.Estado == EpisodioEstado.Finished && f.TipoEgreso == EpisodioTipoEgreso.Abandono);
        var cancelados = filas.Count(f => f.Estado == EpisodioEstado.Cancelled);   // llegaron (LlegadaEn) y se fueron antes del triaje (B3)
        var fugas = filas.Count(f => f.Estado == EpisodioEstado.Finished && f.TipoEgreso == EpisodioTipoEgreso.Fuga);
        var n = filas.Count;
        return new UrgenciasKpiAbandonoDto(
            Valor(UrgenciasKpiClaves.AbandonoPct, n == 0 ? null : 100m * (abandonos + cancelados) / n, n, KpiSentido.MenorEsMejor, umbrales),
            abandonos, cancelados, fugas, n);
    }

    private static async Task<UrgenciasKpiOcupacionDto> OcupacionAsync(IApplicationDbContext db, Guid unidadId, DateOnly desde, DateOnly hasta,
        DateTimeOffset ahora, Umbrales umbrales, CancellationToken ct)
    {
        // Q4: denominador = ocupables activos no bloqueados de HOY (no hay historial del estado del box).
        var boxes = (await UrgenciasTableroService.OcupablesDeUnidadAsync(db, unidadId, ct))
            .Where(b => b.Estado != LocationEstado.Bloqueada).Select(b => b.Id).ToList();
        var dias = new List<UrgenciasKpiOcupacionDiaDto>();
        var muestrasTotal = 0;
        if (boxes.Count > 0)
        {
            var ini = InicioDia(desde);
            var fin = InicioDia(hasta.AddDays(1));
            var ubic = await db.EpisodioUbicaciones.AsNoTracking()
                .Where(u => boxes.Contains(u.LocationId) && !u.EsReserva && u.Desde < fin && (u.Hasta == null || u.Hasta > ini))
                .Select(u => new { u.Desde, u.Hasta }).ToListAsync(ct);
            for (var d = desde; d <= hasta; d = d.AddDays(1))
            {
                var dIni = InicioDia(d);
                var muestras = new List<decimal>();
                for (var k = 0; k < 24 * 60 / MuestreoOcupacionMin; k++)
                {
                    var t = dIni.AddMinutes(k * MuestreoOcupacionMin);
                    if (t > ahora) break;
                    var ocupados = ubic.Count(u => u.Desde <= t && (u.Hasta == null || u.Hasta > t));
                    muestras.Add(100m * ocupados / boxes.Count);
                }
                if (muestras.Count == 0) continue;
                muestrasTotal += muestras.Count;
                dias.Add(new UrgenciasKpiOcupacionDiaDto(d, R(Percentil(Ordenar(muestras), 0.95m))!.Value, muestras.Count));
            }
        }
        var max = dias.Count == 0 ? null : dias.OrderByDescending(x => x.P95Pct).ThenBy(x => x.Dia).First();
        return new UrgenciasKpiOcupacionDto(
            Valor(UrgenciasKpiClaves.OcupacionBoxP95Pct, max?.P95Pct, muestrasTotal, KpiSentido.MenorEsMejor, umbrales),
            max?.Dia, boxes.Count, dias);
    }

    private static async Task<UrgenciasKpiSaturacionDto> SaturacionAsync(IApplicationDbContext db, Guid unidadId, DateTimeOffset ini,
        DateTimeOffset fin, DateTimeOffset ahora, Umbrales umbrales, CancellationToken ct)
    {
        var finEval = fin < ahora ? fin : ahora;
        var eventos = finEval <= ini ? []
            : await db.EventosSaturacion.AsNoTracking()
                .Where(x => x.UnidadLocationId == unidadId && x.Inicio < finEval && (x.Fin == null || x.Fin > ini))
                .Select(x => new { x.Nivel, x.Inicio, x.Fin }).ToListAsync(ct);
        var minutos = Enum.GetValues<SaturacionNivel>().ToDictionary(n => n, _ => 0m);
        foreach (var x in eventos)
        {
            var a = x.Inicio > ini ? x.Inicio : ini;
            var b = x.Fin is { } f && f < finEval ? f : finEval;
            if (b > a) minutos[x.Nivel] += (decimal)(b - a).TotalMinutes;
        }
        var evaluados = minutos.Values.Sum();
        var totalRango = finEval > ini ? (decimal)(finEval - ini).TotalMinutes : 0m;
        int Ent(decimal m) => (int)Math.Round(m, MidpointRounding.AwayFromZero);
        var n = Ent(evaluados);
        decimal? Pct(SaturacionNivel nivel) => evaluados == 0 ? null : 100m * minutos[nivel] / evaluados;
        return new UrgenciasKpiSaturacionDto(
            minutos.Select(kv => new UrgenciasKpiSaturacionNivelDto(kv.Key, Math.Round(kv.Value, 1, MidpointRounding.AwayFromZero), R(Pct(kv.Key)))).ToList(),
            n, Ent(Math.Max(0m, totalRango - evaluados)),
            Valor(UrgenciasKpiClaves.SaturacionVerdePct, Pct(SaturacionNivel.Verde), n, KpiSentido.MayorEsMejor, umbrales),
            Valor(UrgenciasKpiClaves.SaturacionRojaPct, Pct(SaturacionNivel.Roja), n, KpiSentido.MenorEsMejor, umbrales),
            Valor(UrgenciasKpiClaves.SaturacionNegraMin, evaluados == 0 ? null : Ent(minutos[SaturacionNivel.Negra]), n, KpiSentido.MenorEsMejor, umbrales));
    }

    private static async Task<UrgenciasKpiReconsultaDto> ReconsultaAsync(IApplicationDbContext db, List<EpFila> filas, Umbrales umbrales,
        CancellationToken ct)
    {
        // J5: solo cuentan los egresos desde el primer egreso del rango con sello de la Ola 6 (clave "egreso"); antes no se
        // detectaba la reconsulta y un 0 % seria falso.
        var egresos = filas.Where(f => f.Estado == EpisodioEstado.Finished && f.FechaFin is not null).ToList();
        var sellados = egresos.Where(f => UrgenciasDatosExtra.Leer(f.DatosExtraJson)[UrgenciasDatosExtra.Egreso] is JsonObject).ToList();
        DateTimeOffset? selloDesde = sellados.Count == 0 ? null : sellados.Min(f => f.FechaFin!.Value);
        var baseEgresos = selloDesde is { } sd ? egresos.Where(f => f.FechaFin >= sd).ToList() : [];
        var reconsultas = 0;
        if (baseEgresos.Count > 0)
        {
            var baseIds = baseEgresos.Select(f => f.Id).ToHashSet();
            var vIni = baseEgresos.Min(f => f.FechaFin!.Value);
            var vFin = baseEgresos.Max(f => f.FechaFin!.Value).AddHours(72);
            // Llegadas posteriores del tenant en cualquier sede (la reconsulta cruza sedes, D-6A-9); jsonb leido en memoria.
            var posteriores = await (from e in db.Episodios.AsNoTracking()
                                     join i in db.UrgenciasIngresos.AsNoTracking() on e.Id equals i.EpisodioId
                                     where e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.Estado != EpisodioEstado.EnteredInError
                                         && i.LlegadaEn != null && i.LlegadaEn >= vIni && i.LlegadaEn <= vFin
                                     select e.DatosExtraJson).ToListAsync(ct);
            reconsultas = posteriores
                .Select(j => UrgenciasDatosExtra.Leer(j)[UrgenciasDatosExtra.ReconsultaDe] is JsonObject r ? UrgenciasDatosExtra.G(r["episodioId"]) : null)
                .OfType<Guid>().Where(baseIds.Contains).Distinct().Count();
        }
        var n = baseEgresos.Count;
        return new UrgenciasKpiReconsultaDto(
            Valor(UrgenciasKpiClaves.Reingreso72hPct, n == 0 ? null : 100m * reconsultas / n, n, KpiSentido.MenorEsMejor, umbrales),
            n, reconsultas, selloDesde);
    }

    private static UrgenciasKpiEstanciaDto Estancia(List<EpFila> filas, Umbrales umbrales)
    {
        var egresos = filas.Where(f => f.Estado == EpisodioEstado.Finished && f.FechaFin is not null).ToList();
        var general = Ordenar(egresos.Select(f => Min0(f.FechaFin!.Value - f.Llegada)));
        var dto = Tiempo(general);
        var porTipo = egresos.Where(f => f.TipoEgreso is not null).GroupBy(f => f.TipoEgreso!.Value).OrderBy(g => g.Key)
            .Select(g => new UrgenciasKpiEstanciaTipoDto(g.Key, Tiempo(Ordenar(g.Select(f => Min0(f.FechaFin!.Value - f.Llegada)))))).ToList();
        return new UrgenciasKpiEstanciaDto(Valor(UrgenciasKpiClaves.EstanciaP75Min, dto.P75, general.Count, KpiSentido.MenorEsMejor, umbrales),
            dto, porTipo);
    }

    private static async Task<UrgenciasKpiObservacionDto> ObservacionAsync(IApplicationDbContext db, List<Guid> ids, List<Location> unidadesObs,
        DateTimeOffset ahora, Umbrales umbrales, CancellationToken ct)
    {
        var obsBoxes = new List<Guid>();
        foreach (var u in unidadesObs) obsBoxes.AddRange((await UrgenciasTableroService.OcupablesDeUnidadAsync(db, u.Id, ct)).Select(b => b.Id));
        var ubic = obsBoxes.Count == 0 || ids.Count == 0 ? []
            : await db.EpisodioUbicaciones.AsNoTracking()
                .Where(u => ids.Contains(u.EpisodioId) && obsBoxes.Contains(u.LocationId) && !u.EsReserva)
                .Select(u => new { u.EpisodioId, u.Desde, u.Hasta }).ToListAsync(ct);
        var estancias = Ordenar(ubic.GroupBy(u => u.EpisodioId).Select(g => g.Sum(u => Min0((u.Hasta ?? ahora) - u.Desde))));
        var dto = Tiempo(estancias);
        return new UrgenciasKpiObservacionDto(unidadesObs.Count > 0, estancias.Count,
            Valor(UrgenciasKpiClaves.ObservacionEstanciaP75Min, dto.P75, estancias.Count, KpiSentido.MenorEsMejor, umbrales), dto);
    }

    private static async Task<(List<UrgenciasKpiCodigoHitoDto>, List<UrgenciasKpiCodigoBundleDto>)> CodigosAsync(IApplicationDbContext db,
        List<Guid> unidadIds, DateTimeOffset ini, DateTimeOffset fin, DateTimeOffset ahora, Umbrales umbrales, CancellationToken ct)
    {
        // Q5: codigos activados en el rango (por ActivadoEn) en la unidad o su observacion; los cancelados no cuentan.
        var codigos = await db.CodigosActivacion.AsNoTracking()
            .Where(c => unidadIds.Contains(c.UnidadLocationId) && c.CanceladoEn == null && c.ActivadoEn >= ini && c.ActivadoEn < fin)
            .OrderBy(c => c.ActivadoEn)
            .Select(c => new { c.EpisodioId, c.Tipo, c.ActivadoEn, c.CerradoEn, c.HitosJson, c.ChecklistJson }).ToListAsync(ct);
        var epIds = codigos.Where(c => c.EpisodioId != null).Select(c => c.EpisodioId!.Value).Distinct().ToList();
        var llegadas = epIds.Count == 0 ? new Dictionary<Guid, DateTimeOffset?>()
            : await db.UrgenciasIngresos.AsNoTracking().Where(i => epIds.Contains(i.EpisodioId))
                .ToDictionaryAsync(i => i.EpisodioId, i => i.LlegadaEn, ct);

        var orden = new List<(string Tipo, string Hito, string Desde)>();
        var acc = new Dictionary<(string Tipo, string Hito, string Desde), HitoAcc>();
        var bundles = new Dictionary<string, (int Completos, int Fallidos)>();
        foreach (var c in codigos)
        {
            var items = LeerChecklist(c.ChecklistJson);
            var marcados = LeerHitos(c.HitosJson);
            DateTimeOffset? llegada = c.EpisodioId is Guid ep && llegadas.TryGetValue(ep, out var l) ? l : null;
            var obligatorios = 0;
            var fallo = false;
            var pendiente = false;
            foreach (var it in items)
            {
                DateTimeOffset? baseT = it.Desde == DesdeLlegada ? llegada : c.ActivadoEn;
                var marcado = marcados.TryGetValue(it.Hito, out var en);
                decimal? min = marcado && baseT is { } b0 ? Min0(en - b0) : null;
                bool? aTiempo = null;   // null = aun no se sabe
                if (baseT is { } b)
                {
                    if (marcado) aTiempo = it.ObjetivoMin is not int o || min <= o;
                    else if (c.CerradoEn is not null || (it.ObjetivoMin is int o2 && ahora >= b.AddMinutes(o2))) aTiempo = false;
                }
                else if (c.CerradoEn is not null && !marcado) aTiempo = false;
                if (baseT is not null)
                {
                    var k = (c.Tipo, it.Hito, it.Desde);
                    if (!acc.TryGetValue(k, out var a)) { acc[k] = a = new HitoAcc(it.ObjetivoMin); orden.Add(k); }
                    a.N++;
                    if (min is decimal m) { a.Marcados++; a.Tiempos.Add(m); }
                    if (it.ObjetivoMin is not null && aTiempo is bool at) { a.Determinados++; if (at) a.ATiempo++; }
                }
                if (it.Obligatorio)
                {
                    obligatorios++;
                    if (aTiempo == false) fallo = true;
                    else if (aTiempo is null) pendiente = true;
                }
            }
            if (obligatorios == 0 || (!fallo && pendiente)) continue;   // sin bundle o aun indeterminado
            var t = bundles.GetValueOrDefault(c.Tipo);
            bundles[c.Tipo] = fallo ? (t.Completos, t.Fallidos + 1) : (t.Completos + 1, t.Fallidos);
        }
        var hitos = orden.OrderBy(k => k.Tipo, StringComparer.OrdinalIgnoreCase).Select(k =>
        {
            var a = acc[k];
            var tiempos = Ordenar(a.Tiempos);
            return new UrgenciasKpiCodigoHitoDto(k.Tipo, k.Hito, k.Desde, a.ObjetivoMin, a.N, a.Marcados, Tiempo(tiempos),
                Valor(UrgenciasKpiClaves.CodigoHito(k.Tipo, k.Hito), a.Determinados == 0 ? null : 100m * a.ATiempo / a.Determinados,
                    a.Determinados, KpiSentido.MayorEsMejor, umbrales));
        }).ToList();
        var bundleDtos = bundles.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv =>
        {
            var n = kv.Value.Completos + kv.Value.Fallidos;
            return new UrgenciasKpiCodigoBundleDto(kv.Key, n, kv.Value.Completos,
                Valor(UrgenciasKpiClaves.CodigoBundle(kv.Key), 100m * kv.Value.Completos / n, n, KpiSentido.MayorEsMejor, umbrales));
        }).ToList();
        return (hitos, bundleDtos);
    }

    private static async Task<UrgenciasKpiCalidadDto> CalidadAsync(IApplicationDbContext db, List<EpFila> filas, List<TriajeFila> triajes,
        Dictionary<Guid, TriajeFila> primerTriaje, UrgenciasPolicyDto politica, Umbrales umbrales, CancellationToken ct)
    {
        // Overrides por profesional (J7): todos los triajes de los episodios del rango, por nombre, sin ranking.
        // 8G (Q-8G-4 a): sin los abreviados (miden el protocolo y a quien lo aplica).
        triajes = triajes.Where(t => t.Tipo != TriajeTipo.Abreviado).ToList();
        var profIds = triajes.Select(t => t.ProfesionalId).Distinct().ToList();
        var nombres = profIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        var porProf = triajes.GroupBy(t => t.ProfesionalId)
            .Select(g => (Id: g.Key, Nombre: nombres.GetValueOrDefault(g.Key) ?? "", Triajes: g.Count(), Overrides: g.Count(t => t.EsOverride)))
            .ToList();
        var pcts = porProf.Select(p => 100m * p.Overrides / p.Triajes).ToList();
        decimal? promedio = pcts.Count == 0 ? null : pcts.Average();
        decimal? desviacion = pcts.Count == 0 ? null
            : (decimal)Math.Sqrt(pcts.Select(x => Math.Pow((double)(x - promedio!.Value), 2)).Average());   // poblacional
        var umbralDe = umbrales.Umbral(UrgenciasKpiClaves.OverridesDesviaciones);
        var overrides = porProf.OrderBy(p => p.Nombre, StringComparer.OrdinalIgnoreCase).Select(p =>
        {
            var pct = 100m * p.Overrides / p.Triajes;
            var sobre = umbralDe is not null && desviacion > 0 && pct > promedio + umbralDe.Alerta * desviacion;
            return new UrgenciasKpiOverrideProfesionalDto(p.Id, p.Nombre, p.Triajes, p.Overrides, R(pct)!.Value, sobre);
        }).ToList();

        return new UrgenciasKpiCalidadDto(overrides, R(promedio), R(desviacion), umbralDe, SubtriajeNoDisponible,
            await SobretriajeAsync(db, filas, primerTriaje, politica, umbrales, ct), AvisoEtico,
            await ConcordanciaAsync(db, filas, umbrales, ct));
    }

    /// <summary>
    /// Ola 8E (U12, R5, Q-8E-7): muestras de concordancia de los episodios de la poblacion (llegada en el rango, unidad +
    /// Observacion). Kappa con 2 decimales (no pasa por R, que redondea a 1).
    /// </summary>
    private static async Task<UrgenciasKpiConcordanciaDto> ConcordanciaAsync(IApplicationDbContext db, List<EpFila> filas, Umbrales umbrales,
        CancellationToken ct)
    {
        var ids = filas.Select(f => f.Id).ToList();
        var muestras = ids.Count == 0 ? []
            : await db.TriajeMuestrasConcordancia.AsNoTracking().Where(m => ids.Contains(m.EpisodioId))
                .Select(m => new { m.NivelOriginal, m.NivelCiego }).ToListAsync(ct);
        var k = TriajeConcordancia.KappaPonderadoLineal(muestras.Where(m => m.NivelCiego != null && m.NivelOriginal != null)
            .Select(m => (m.NivelOriginal!.Value, m.NivelCiego!.Value)));
        var u = umbrales.Umbral(UrgenciasKpiClaves.ConcordanciaKappa);
        var valor = new KpiValorDto(UrgenciasKpiClaves.ConcordanciaKappa, k.Kappa, k.N, k.N > 0 && k.N < MuestraPequenaN, KpiSentido.MayorEsMejor,
            u, Semaforo(k.Kappa, k.N, u, KpiSentido.MayorEsMejor));
        return new UrgenciasKpiConcordanciaDto(valor, k.Matriz, muestras.Count(m => m.NivelCiego == null), k.FueraDeEscala, k.Nota);
    }

    private static async Task<UrgenciasKpiSobretriajeDto> SobretriajeAsync(IApplicationDbContext db, List<EpFila> filas,
        Dictionary<Guid, TriajeFila> primerTriaje, UrgenciasPolicyDto politica, Umbrales umbrales, CancellationToken ct)
    {
        var tipos = umbrales.Tipos(UrgenciasKpiClaves.SobretriajePct);
        if (tipos.Count == 0)   // Q3: sin la lista = sin configurar (ni valor ni color)
            return new UrgenciasKpiSobretriajeDto(false, [], new KpiValorDto(UrgenciasKpiClaves.SobretriajePct, null, 0, false,
                KpiSentido.MenorEsMejor, null, KpiSemaforo.SinUmbral), 0, 0);
        // Nivel critico segun la politica (NivelCriticoMax y orden de niveles), no 1-2 cableado.
        // 8G (Q-8G-4 a): el primer triaje abreviado no entra al sobretriaje.
        var criticos = filas.Where(f => primerTriaje.TryGetValue(f.Id, out var t) && t.Tipo != TriajeTipo.Abreviado
            && (politica.OrdenNivelesAscendente ? t.NivelFinal <= politica.NivelCriticoMax : t.NivelFinal >= politica.NivelCriticoMax)).ToList();
        var candidatos = criticos.Where(f => f.Estado == EpisodioEstado.Finished && f.FechaFin is { } ff
            && f.TipoEgreso is EpisodioTipoEgreso.AltaMedica or EpisodioTipoEgreso.AltaVoluntaria
            && (ff - f.Llegada).TotalMinutes < SobretriajeVentanaMin).Select(f => f.Id).ToList();
        var conDocumentos = candidatos.Count == 0 ? new HashSet<Guid>()
            : (await (from d in db.HistoriaClinicaDocumentos.AsNoTracking()
                      join h in db.HistoriasClinicas.AsNoTracking() on d.HistoriaClinicaId equals h.Id
                      where h.EpisodioId != null && candidatos.Contains(h.EpisodioId.Value) && tipos.Contains(d.Tipo)
                      select h.EpisodioId!.Value).ToListAsync(ct)).ToHashSet();
        var sobretriados = candidatos.Count(id => !conDocumentos.Contains(id));
        var n = criticos.Count;
        return new UrgenciasKpiSobretriajeDto(true, tipos,
            Valor(UrgenciasKpiClaves.SobretriajePct, n == 0 ? null : 100m * sobretriados / n, n, KpiSentido.MenorEsMejor, umbrales),
            n, sobretriados);
    }

    // ---------------- export agregado de indicadores (Ola 8E, U13) ----------------

    public async IAsyncEnumerable<string> ExportarIndicadoresCsvAsync(Guid unidadLocationId, DateOnly desde, DateOnly hasta, bool tienePermisoKpis,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        // Gate y rango antes de la primera linea (GetResumenAsync lanza sin permiso o con rango invalido).
        var r = await GetResumenAsync(unidadLocationId, desde, hasta, tienePermisoKpis, false, ct);
        var filtrosJson = JsonSerializer.Serialize(new
        {
            unidadLocationId, desde = desde.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            hasta = hasta.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        });
        var filas = 0;
        try
        {
            foreach (var l in UrgenciasKpiCsv.Lineas(r))
            {
                yield return l;
                filas++;
            }
        }
        finally
        {
            // R8: sin paciente; filas = lineas de datos (sin el encabezado).
            await auditor.RegistrarExportacionAsync(new ExportacionClinicaCmd(null, ObjetoClinicoTipo.Exportacion, UrgenciasKpiExportHttp.Pantalla,
                Math.Max(0, filas - 1), filtrosJson), CancellationToken.None);
        }
    }

    // ---------------- export de la Lista ----------------

    public async IAsyncEnumerable<string> ExportarEpisodiosCsvAsync(UrgenciasFiltro filtro, bool tienePermisoVer, bool tieneSensibles,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        if (ValidarExport(filtro, tienePermisoVer, clock.GetUtcNow()) is { } error) throw new InvalidOperationException(error);
        // Sin "hasta" = hasta ahora (la consulta queda abierta arriba para no perder la llegada de este mismo instante).
        var hasta = filtro.Hasta ?? clock.GetUtcNow();
        var desde = filtro.Desde ?? hasta.AddDays(-ExportDiasPorDefecto);
        var f = filtro with { Desde = desde, Pagina = 1, Tamano = 200 };
        // J6: el texto buscado puede ser nombre o documento (PHI): al log solo va si hubo texto.
        var filtrosJson = JsonSerializer.Serialize(new
        {
            sucursalId = f.SucursalId, unidadLocationId = f.UnidadLocationId, estados = f.Estados?.Select(e => e.ToString()).ToArray(),
            nivelMin = f.NivelMin, nivelMax = f.NivelMax, desde = desde.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            hasta = filtro.Hasta?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture), texto = !string.IsNullOrWhiteSpace(f.Texto),
            soloAbiertos = f.SoloAbiertos, casosSensibles = tieneSensibles, soloDesastre = f.SoloDesastre,
        });
        var filas = 0;
        try
        {
            yield return Encabezado;
            for (var pagina = 1; ; pagina++)
            {
                var p = await urgencias.ListarAsync(f with { Pagina = pagina }, ct);
                if (p.Items.Count == 0) break;
                var medicos = await MedicosAsync(p.Items.Select(x => x.Episodio.Id).ToList(), ct);
                foreach (var d in p.Items)
                {
                    yield return Linea(d, medicos.GetValueOrDefault(d.Episodio.Id), tieneSensibles);
                    filas++;
                }
                if ((long)pagina * f.Tamano >= p.Total) break;
            }
        }
        finally
        {
            await auditor.RegistrarExportacionAsync(new ExportacionClinicaCmd(null, ObjetoClinicoTipo.Exportacion, PantallaExport, filas, filtrosJson),
                CancellationToken.None);
        }
    }

    /// <summary>
    /// Regla unica del export (7B, K1): permiso Ver, unidad o sede, rango (por defecto 7 dias hacia atras desde ahora, maximo
    /// 93). Null = valido; si no, el mensaje fijo. La usan el iterador y el endpoint (que la aplica ANTES de empezar a
    /// escribir la respuesta, para devolver 403/400 en vez de cortar el archivo).
    /// </summary>
    public static string? ValidarExport(UrgenciasFiltro filtro, bool tienePermisoVer, DateTimeOffset ahora)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        if (!tienePermisoVer) return MsgSinPermisoVer;
        if (filtro.UnidadLocationId is null && filtro.SucursalId is null) return MsgExportSinAlcance;
        var hasta = filtro.Hasta ?? ahora;
        var desde = filtro.Desde ?? hasta.AddDays(-ExportDiasPorDefecto);
        return hasta < desde || (hasta - desde).TotalDays > MaxDias ? MsgRango : null;
    }

    public async Task<string> EtiquetaExportAsync(UrgenciasFiltro filtro, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        using var db = dbFactory.Create();
        string? codigo = null;
        if (filtro.UnidadLocationId is Guid u)
            codigo = await db.Locations.AsNoTracking().Where(l => l.Id == u).Select(l => l.Codigo).FirstOrDefaultAsync(ct);
        else if (filtro.SucursalId is Guid s)
            codigo = await db.Sucursales.AsNoTracking().Where(x => x.Id == s).Select(x => x.Codigo).FirstOrDefaultAsync(ct);
        var limpio = new string((codigo ?? "").Where(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-').ToArray());
        return limpio.Length == 0 ? "sin-codigo" : limpio.ToUpperInvariant();
    }

    /// <summary>
    /// J6: escribe las lineas en UTF-8 con BOM (Excel en espanol abre bien acentos y el separador ';'), CRLF, a medida que
    /// llegan (streaming). Lo usa el endpoint de la 7B.
    /// </summary>
    public static async Task EscribirCsvAsync(Stream destino, IAsyncEnumerable<string> lineas, CancellationToken ct = default)
    {
        await using var w = new StreamWriter(destino, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 16 * 1024, leaveOpen: true)
        {
            NewLine = "\r\n",
        };
        await foreach (var l in lineas.WithCancellation(ct)) await w.WriteLineAsync(l);
        await w.FlushAsync(ct);
    }

    /// <summary>Ultimo medico tratante de cada episodio (tambien el de los cerrados, cuyo participante ya termino).</summary>
    private async Task<Dictionary<Guid, string>> MedicosAsync(List<Guid> ids, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var filas = await (from p in db.EpisodioParticipantes.AsNoTracking()
                           join pr in db.Profesionales.AsNoTracking() on p.ProfesionalId equals pr.Id
                           where ids.Contains(p.EpisodioId) && p.Rol == ParticipanteRol.MedicoTratante
                           select new { p.EpisodioId, p.Desde, pr.NombreCompleto }).ToListAsync(ct);
        return filas.GroupBy(x => x.EpisodioId).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.Desde).First().NombreCompleto);
    }

    public static string Linea(UrgenciasEpisodioDto d, string? medico, bool tieneSensibles)
    {
        var ep = d.Episodio;
        // J6: sin motivo de consulta, sin marcas y sin DatosExtraJson; el destino de un caso sensible sale "Reservado".
        var sensible = d.Ingreso.SospechaViolencia || d.Ingreso.ConductaSuicida || d.Ingreso.MenorSinAcompanante;
        var destino = string.IsNullOrWhiteSpace(ep.DestinoEgreso) ? "" : sensible && !tieneSensibles ? Reservado : ep.DestinoEgreso.Trim();
        var dur = d.Duracion < TimeSpan.Zero ? TimeSpan.Zero : d.Duracion;
        return string.Join(';',
            Csv(ep.Numero),
            Csv(ep.EsNn ? "NN " + ep.NnTemporalId : d.PacienteNombre),
            Csv(ep.EsNn ? "" : $"{d.TipoDocumento} {d.NumeroDocumento}".Trim()),
            Csv(d.DesviadaA is { } h ? UrgenciasEpisodioService.MotivoDesvio(h) : Estado(ep.Estado)),   // N7: misma fuente que la Lista
            Csv(d.Nivel is { } n ? $"N{n.NivelFinal} {n.Nombre}".Trim()
                + (n.Abreviado is ColorAbreviado ca ? $" (abreviado {TriajeAbreviado.Etiqueta(ca)})" : "") : ""),   // 8G V3
            Csv(Hora(d.Ingreso.LlegadaEn)),
            Csv(Hora(d.Nivel?.OcurridoEn)),
            Csv(d.BoxCodigo),
            Csv(medico),
            Csv(ep.Estado == EpisodioEstado.Finished ? TipoEgreso(ep.TipoEgreso) : ""),
            Csv(destino),
            Csv($"{(int)dur.TotalHours:00}:{dur.Minutes:00}"),
            d.ReconsultaDe is null ? "No" : "Si");
    }

    public static string Estado(EpisodioEstado e) => e switch
    {
        EpisodioEstado.Planned => "Prealerta",
        EpisodioEstado.Arrived => "En urgencias",
        EpisodioEstado.Triaged => "Triado",
        EpisodioEstado.InProgress => "En atencion",
        EpisodioEstado.Finished => "Egresado",
        EpisodioEstado.Cancelled => "Cancelado",
        EpisodioEstado.EnteredInError => "Anulado",
        _ => e.ToString(),
    };

    public static string TipoEgreso(EpisodioTipoEgreso? t) => t switch
    {
        EpisodioTipoEgreso.AltaMedica => "Alta medica",
        EpisodioTipoEgreso.AltaVoluntaria => "Alta voluntaria",
        EpisodioTipoEgreso.Traslado => "Traslado",
        EpisodioTipoEgreso.Remision => "Remision",
        EpisodioTipoEgreso.Fallecimiento => "Fallecimiento",
        EpisodioTipoEgreso.Abandono => "Abandono",
        EpisodioTipoEgreso.Fuga => "Fuga",
        EpisodioTipoEgreso.CierreContractual => "Cierre contractual",
        EpisodioTipoEgreso.Hospitalizacion => "Hospitalizacion",
        _ => "",
    };

    private static string Hora(DateTimeOffset? t) =>
        t is { } v ? v.ToOffset(Bogota).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";

    /// <summary>Campo CSV con ';': comillas si hace falta y apostrofo ante =, +, -, @ (inyeccion de formulas en Excel).</summary>
    public static string Csv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s[0] is '=' or '+' or '-' or '@' or '\t' or '\r') s = "'" + s;
        return s.IndexOfAny([';', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    // ---------------- utilidades ----------------

    public const string DesdeLlegada = "llegada";
    public const string DesdeActivacion = "activacion";

    private sealed record EpFila(Guid Id, EpisodioEstado Estado, EpisodioTipoEgreso? TipoEgreso, DateTimeOffset Llegada, DateTimeOffset? FechaFin,
        string DatosExtraJson)
    {
        /// <summary>R-fix H-R-14: egreso por fallecimiento marcado como fallecido al llegar (lo escribe el cierre).</summary>
        public bool FallecidoAlLlegar { get; } = TipoEgreso == EpisodioTipoEgreso.Fallecimiento
            && UrgenciasDatosExtra.Leer(DatosExtraJson)[UrgenciasDatosExtra.Fallecimiento] is JsonObject fo
            && fo["fallecidoAlLlegar"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    }

    private sealed record TriajeFila(Guid EpisodioId, int Secuencia, DateTimeOffset OcurridoEn, int NivelFinal, int TiempoObjetivoMin, bool EsOverride,
        Guid ProfesionalId, TriajeTipo Tipo = TriajeTipo.Inicial, string? RespuestasAbreviado = null)
    {
        /// <summary>8G: color si es abreviado (V1: la exclusion del negro se decide por el color).</summary>
        public ColorAbreviado? Abreviado => TriajeAbreviado.Leer(Tipo, RespuestasAbreviado);
    }

    private sealed record ItemChecklist(string Hito, int? ObjetivoMin, bool Obligatorio, string Desde);

    private sealed class HitoAcc(int? objetivoMin)
    {
        public int? ObjetivoMin { get; } = objetivoMin;
        public int N { get; set; }
        public int Marcados { get; set; }
        public int Determinados { get; set; }
        public int ATiempo { get; set; }
        public List<decimal> Tiempos { get; } = [];
    }

    /// <summary>Foto del checklist del codigo: [{"hito","objetivoMin","obligatorio","desde"}]; "desde":"llegada" mide desde la puerta (Q5).</summary>
    private static List<ItemChecklist> LeerChecklist(string? json)
    {
        var r = new List<ItemChecklist>();
        if (string.IsNullOrWhiteSpace(json)) return r;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return r;
            foreach (var i in doc.RootElement.EnumerateArray())
            {
                if (i.ValueKind != JsonValueKind.Object || !i.TryGetProperty("hito", out var h) || h.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(h.GetString())) continue;
                int? objetivo = i.TryGetProperty("objetivoMin", out var o) && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var n) && n > 0 ? n : null;
                var obligatorio = i.TryGetProperty("obligatorio", out var ob) && ob.ValueKind == JsonValueKind.True;
                var desde = i.TryGetProperty("desde", out var de) && de.ValueKind == JsonValueKind.String
                    && string.Equals(de.GetString(), DesdeLlegada, StringComparison.OrdinalIgnoreCase) ? DesdeLlegada : DesdeActivacion;
                r.Add(new ItemChecklist(h.GetString()!.Trim(), objetivo, obligatorio, desde));
            }
        }
        catch (JsonException) { }
        return r;
    }

    /// <summary>Hitos marcados: [{"hito","en","por"}] -> primera hora por hito.</summary>
    private static Dictionary<string, DateTimeOffset> LeerHitos(string? json)
    {
        var r = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return r;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return r;
            foreach (var i in doc.RootElement.EnumerateArray())
            {
                if (i.ValueKind != JsonValueKind.Object || !i.TryGetProperty("hito", out var h) || h.ValueKind != JsonValueKind.String
                    || !i.TryGetProperty("en", out var en) || en.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(en.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t)) continue;
                var k = h.GetString()!.Trim();
                if (!r.TryGetValue(k, out var previo) || t < previo) r[k] = t;
            }
        }
        catch (JsonException) { }
        return r;
    }

    private static decimal Min0(TimeSpan t) => Math.Max(0m, (decimal)t.TotalMinutes);

    private static List<decimal> Ordenar(IEnumerable<decimal> v) => v.OrderBy(x => x).ToList();

    /// <summary>Nearest-rank (J4): elemento en la posicion ceil(p * n) de la lista ordenada; null si n = 0.</summary>
    public static decimal? Percentil(IReadOnlyList<decimal> ordenados, decimal p)
    {
        if (ordenados.Count == 0) return null;
        var i = (int)Math.Ceiling(p * ordenados.Count) - 1;
        return ordenados[Math.Clamp(i, 0, ordenados.Count - 1)];
    }

    private static KpiTiempoDto Tiempo(IReadOnlyList<decimal> ordenados) =>
        new(ordenados.Count, R(Percentil(ordenados, 0.5m)), R(Percentil(ordenados, 0.75m)));

    private static decimal? R(decimal? v) => v is decimal d ? Math.Round(d, 1, MidpointRounding.AwayFromZero) : null;

    private static KpiValorDto Valor(string clave, decimal? valor, int n, KpiSentido sentido, Umbrales umbrales)
    {
        var u = umbrales.Umbral(clave);
        var v = R(valor);
        return new KpiValorDto(clave, v, n, n > 0 && n < MuestraPequenaN, sentido, u, Semaforo(v, n, u, sentido));
    }

    /// <summary>J3/J4: sin datos primero; sin umbral = sin color; si no, objetivo/alerta segun el sentido del indicador.</summary>
    public static KpiSemaforo Semaforo(decimal? v, int n, KpiUmbralDto? u, KpiSentido sentido)
    {
        if (n == 0 || v is not decimal x) return KpiSemaforo.SinDatos;
        if (u is null) return KpiSemaforo.SinUmbral;
        return sentido == KpiSentido.MenorEsMejor
            ? x <= u.Objetivo ? KpiSemaforo.Cumple : x > u.Alerta ? KpiSemaforo.Alerta : KpiSemaforo.Atencion
            : x >= u.Objetivo ? KpiSemaforo.Cumple : x < u.Alerta ? KpiSemaforo.Alerta : KpiSemaforo.Atencion;
    }

    /// <summary>KpiUmbralesJson leido una vez: {"clave":{"objetivo":n,"alerta":n,...}}; JSON invalido = sin umbrales.</summary>
    private sealed class Umbrales
    {
        private readonly JsonObject _raiz;
        private Umbrales(JsonObject raiz) => _raiz = raiz;

        public static Umbrales Leer(string? json)
        {
            try { return new Umbrales(JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json) as JsonObject ?? []); }
            catch (JsonException) { return new Umbrales([]); }
        }

        public KpiUmbralDto? Umbral(string clave) =>
            _raiz[clave] is JsonObject o && Num(o["objetivo"]) is decimal obj && Num(o["alerta"]) is decimal al ? new KpiUmbralDto(obj, al) : null;

        /// <summary>Q3: "tiposDocumento" de la clave, en mayusculas como se guardan en HistoriaClinicaDocumento.Tipo.</summary>
        public List<string> Tipos(string clave) =>
            _raiz[clave] is JsonObject o && o["tiposDocumento"] is JsonArray a
                ? a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim().ToUpperInvariant() : null)
                    .Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).Distinct().ToList()
                : [];

        private static decimal? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<decimal>(out var d) ? d : null;
    }
}
