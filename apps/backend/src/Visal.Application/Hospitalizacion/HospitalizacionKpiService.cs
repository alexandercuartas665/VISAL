using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 7: indicadores de `2.` seccion 15 (7 operativos + 4 nuevos + mortalidad) y export CSV de la Lista y de la
/// Limpieza. El query filter del contexto acota al tenant y toda consulta va por la sede (y la unidad si se elige).
/// Percentiles nearest-rank, como Urgencias. Ver el bloque "Ola 7" del doc 6.
/// </summary>
public sealed class HospitalizacionKpiService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    TimeProvider clock,
    IMemoryCache cache,
    IHospitalizacionPolicyService politicas,
    IHospitalizacionService hospitalizacion,
    IClinicalReadAuditor auditor) : IHospitalizacionKpiService
{
    public const int MaxDias = 93;
    public const int MuestreoOcupacionMin = 60;
    /// <summary>Definicion del indicador (`2.` 15.1), no un umbral: reingreso = nuevo ingreso dentro de 30 dias de una salida.</summary>
    public const int ReingresoVentanaDias = 30;
    /// <summary>Definicion del indicador, no un umbral: historico del servicio = los 180 dias antes del rango.</summary>
    public const int HistoricoEstanciaDias = 180;
    public const string PantallaExport = "GET /hospitalizacion/export.csv";
    public const string MsgSinPermisoKpis = "Ver los indicadores requiere el permiso hospitalizacion.kpis.";
    public const string MsgSinPermisoLimpieza = "Exportar la limpieza requiere el permiso hospitalizacion.limpieza.";
    public const string MsgRango = "El rango maximo es de 93 dias y la fecha final no puede ser anterior a la inicial.";
    public const string MsgSinSede = "Elige la sede.";
    public const string AvisoEtico = "Uso etico: los indicadores son de la unidad, sin ordenamiento por profesional; se discuten en comite con contexto clinico. Infecciones, caidas y ulceras: sin datos hasta que exista su fuente.";
    public const string EncabezadoLista = "Numero;Paciente;Documento;Estado;Servicio;Unidad;Cama;Ingreso;Dias;Medico tratante;Alta prevista;Alertas";
    public const string EncabezadoLimpieza = "Cama;Habitacion;Unidad;Tipo;Estado;Pedida;Iniciada;Terminada;Minutos;Operario;Verificada";

    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-CO");

    // ---------------- indicadores ----------------

    public async Task<HospitalizacionKpiResumenDto> GetResumenAsync(Guid sucursalId, Guid? unidadLocationId, DateOnly desde, DateOnly hasta,
        HospitalizacionPermisos permisos, bool refrescar = false, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        if (!permisos.Kpis) throw new InvalidOperationException(MsgSinPermisoKpis);
        if (sucursalId == Guid.Empty) throw new InvalidOperationException(MsgSinSede);
        ValidarRango(desde, hasta);
        var tenantId = tenant.TenantId ?? throw new InvalidOperationException("No hay un tenant activo.");
        var clave = $"hos-kpi:{tenantId:N}:{sucursalId:N}:{unidadLocationId:N}:{desde:yyyyMMdd}:{hasta:yyyyMMdd}";
        if (!refrescar && cache.TryGetValue(clave, out HospitalizacionKpiResumenDto? enCache) && enCache is not null) return enCache;
        var r = await CalcularAsync(sucursalId, unidadLocationId, desde, hasta, ct);
        cache.Set(clave, r, CacheTtl);
        return r;
    }

    private static void ValidarRango(DateOnly desde, DateOnly hasta)
    {
        if (hasta < desde || hasta.DayNumber - desde.DayNumber + 1 > MaxDias) throw new InvalidOperationException(MsgRango);
    }

    private sealed record Egreso(Guid EpisodioId, Guid PacienteId, DateTimeOffset Inicio, DateTimeOffset Salida, EpisodioTipoEgreso Tipo, string? Servicio);

    private async Task<HospitalizacionKpiResumenDto> CalcularAsync(Guid sede, Guid? unidadId, DateOnly desde, DateOnly hasta, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var ahora = clock.GetUtcNow();
        var ini = UrgenciasKpiService.InicioDia(desde);
        var fin = UrgenciasKpiService.InicioDia(hasta.AddDays(1));   // exclusivo
        var dias = hasta.DayNumber - desde.DayNumber + 1;
        var unidades = await HospitalizacionCamas.UnidadesAsync(db, sede, ct);
        if (unidadId is Guid u)
        {
            unidades = unidades.Where(x => x.Id == u).ToList();
            if (unidades.Count == 0) throw new InvalidOperationException("La unidad no es de hospitalizacion de esta sede o esta inactiva.");
        }
        var uIds = unidades.Select(x => x.Id).ToList();
        var camas = await HospitalizacionCamas.CamasAsync(db, unidades, ct);
        var camaIds = camas.Select(c => c.Cama.Id).ToList();
        var politica = await politicas.GetAsync(sede, ct);
        var umbrales = politica.KpiUmbralesJson;
        var alcance = unidadId is null ? "Toda la sede" : unidades[0].Nombre;

        var egresos = await EgresosAsync(db, sede, unidadId, ini, fin, ct);
        var capacidad = camas.Count(c => !c.Cama.EsContingencia && c.Cama.Estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento));

        var operativos = new List<KpiFilaDto>
        {
            await OcupacionAsync(db, camas, desde, hasta, ahora, umbrales, ct),
            Giro(egresos.Count, capacidad, dias, umbrales),
            await EstanciaAsync(db, sede, unidadId, ini, egresos, umbrales, ct),
            await LimpiezaAsync(db, uIds, ini, fin, umbrales, ct),
            await SinCamaAsync(db, sede, unidadId, ahora, politica.SolicitudSinCamaAlertaMin, umbrales, ct),
            await TrasladosAsync(db, camaIds, ini, fin, dias, umbrales, ct),
            await ReingresoAsync(db, sede, unidadId, ini, fin, umbrales, ct),
        };
        var nuevos = new List<KpiFilaDto>
        {
            await SolicitudCamaAsync(db, sede, unidadId, camaIds, ini, fin, umbrales, ct),
            await InterconsultasAsync(db, sede, unidadId, ini, fin, ahora, umbrales, ct),
            AltasAntes12(egresos, umbrales),
            await DiscrepanciasAsync(db, uIds, ini, fin, umbrales, ct),
        };
        var fallecidos = egresos.Count(e => e.Tipo == EpisodioTipoEgreso.Fallecimiento);
        var mortalidad = Pct(fallecidos, egresos.Count);
        const string sinFuente = "Sin fuente hasta que Calidad registre los eventos (Capa 18).";
        var clinicos = new List<KpiFilaDto>
        {
            Fila("mortalidadPct", "Mortalidad intrahospitalaria", mortalidad, egresos.Count, "%", $"{egresos.Count} egresos", umbrales, KpiSentido.MenorEsMejor,
                "Segun complejidad de la institucion; desde el tipo de egreso."),
            SinDatos("iaasPor1000", "Infecciones asociadas a la atencion", "por 1000 dias-paciente", sinFuente),
            SinDatos("caidasPor1000", "Caidas", "por 1000 dias-cama", sinFuente),
            SinDatos("ulcerasPct", "Ulceras por presion", "%", sinFuente),
        };
        return new HospitalizacionKpiResumenDto(sede, unidadId, alcance, desde, hasta, ahora, operativos, nuevos, clinicos, AvisoEtico);
    }

    /// <summary>Salidas fisicas no anuladas del rango de episodios de la sede (y de la unidad donde terminaron).</summary>
    private static async Task<List<Egreso>> EgresosAsync(IApplicationDbContext db, Guid sede, Guid? unidadId, DateTimeOffset ini, DateTimeOffset fin,
        CancellationToken ct) =>
        await (from g in db.EgresosHospitalarios.AsNoTracking()
               join e in db.Episodios.AsNoTracking() on g.EpisodioId equals e.Id
               join i in db.HospitalizacionIngresos.AsNoTracking() on e.Id equals i.EpisodioId into ii
               from i in ii.DefaultIfEmpty()
               where !g.Anulado && g.SalidaFisicaEn != null && g.SalidaFisicaEn >= ini && g.SalidaFisicaEn < fin
                   && e.Tipo == EpisodioTipo.Hospitalizacion && e.SucursalId == sede && (unidadId == null || e.UnidadActualId == unidadId)
               select new Egreso(e.Id, e.PacienteId, e.FechaInicio, g.SalidaFisicaEn!.Value, g.TipoEgreso, i != null ? i.ServicioTratante : null))
            .ToListAsync(ct);

    /// <summary>
    /// Ocupacion por dia = promedio de muestras horarias; el indicador es el p75 de los dias. Denominador de cada muestra =
    /// camas no contingencia que en ese instante existian y no estaban bloqueadas ni en mantenimiento, segun el historial de
    /// estados (ola 9, doc 3 seccion 17.6); la contingencia cuenta solo mientras esta ocupada. Antes de la primera fila de
    /// una cama se usa su primer estado conocido (el anterior de esa fila, o el nuevo si es la inicial); sin filas, su estado
    /// de hoy. Una cama creada despues del instante no cuenta.
    /// </summary>
    private static async Task<KpiFilaDto> OcupacionAsync(IApplicationDbContext db, List<CamaUbicada> camas, DateOnly desde, DateOnly hasta,
        DateTimeOffset ahora, string umbrales, CancellationToken ct)
    {
        var normalesCamas = camas.Where(c => !c.Cama.EsContingencia).Select(c => c.Cama).ToList();
        var normales = normalesCamas.Select(c => c.Id).ToHashSet();
        var activasHoy = normalesCamas.Count(c => c.Estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento));
        var contingencia = camas.Where(c => c.Cama.EsContingencia).Select(c => c.Cama.Id).ToHashSet();
        var ids = normales.Concat(contingencia).ToList();
        var porDia = new List<decimal>();
        if (normales.Count > 0)
        {
            var ini = UrgenciasKpiService.InicioDia(desde);
            var fin = UrgenciasKpiService.InicioDia(hasta.AddDays(1));
            var ubic = await db.EpisodioUbicaciones.AsNoTracking()
                .Where(x => ids.Contains(x.LocationId) && !x.EsReserva && x.Desde < fin && (x.Hasta == null || x.Hasta > ini))
                .Select(x => new { x.LocationId, x.Desde, x.Hasta }).ToListAsync(ct);
            var normalesIds = normales.ToList();
            var cambios = (await db.LocationEstadosHistorial.AsNoTracking()
                    .Where(h => normalesIds.Contains(h.LocationId) && h.Desde < fin)
                    .Select(h => new { h.LocationId, h.Desde, h.EstadoAnterior, h.EstadoNuevo, h.CreatedAt }).ToListAsync(ct))
                .GroupBy(h => h.LocationId)
                .ToDictionary(g => g.Key, g => g.OrderBy(h => h.Desde).ThenBy(h => h.CreatedAt).Select(h => (h.Desde, h.EstadoAnterior, h.EstadoNuevo)).ToList());
            for (var d = desde; d <= hasta; d = d.AddDays(1))
            {
                var dIni = UrgenciasKpiService.InicioDia(d);
                var dFin = dIni.AddDays(1);
                // Ola 8 (O5 de la ola 7): cada muestra recorre solo las estancias que tocan el dia, no las de todo el rango.
                var delDia = ubic.Where(x => x.Desde < dFin && (x.Hasta == null || x.Hasta > dIni)).ToList();
                var muestras = new List<decimal>();
                var ocupadas = new HashSet<Guid>();
                for (var k = 0; k < 24 * 60 / MuestreoOcupacionMin; k++)
                {
                    var t = dIni.AddMinutes(k * MuestreoOcupacionMin);
                    if (t > ahora) break;
                    ocupadas.Clear();
                    foreach (var x in delDia)
                        if (x.Desde <= t && (x.Hasta == null || x.Hasta > t)) ocupadas.Add(x.LocationId);
                    // Una cama ocupada esta en servicio aunque su historial diga otra cosa (dato corregido despues): asi nunca pasa de 100 %.
                    var capacidad = normalesCamas.Count(c => ocupadas.Contains(c.Id) || ActivaEn(c, t));
                    var enContingencia = ocupadas.Count(contingencia.Contains);
                    var base_ = capacidad + enContingencia;
                    if (base_ > 0) muestras.Add(100m * (ocupadas.Count(normales.Contains) + enContingencia) / base_);
                }
                if (muestras.Count > 0) porDia.Add(muestras.Average());
            }

            bool ActivaEn(Location cama, DateTimeOffset t)
            {
                if (cama.CreatedAt > t) return false;
                LocationEstado estado;
                if (!cambios.TryGetValue(cama.Id, out var lista) || lista.Count == 0) estado = cama.Estado;
                else
                {
                    estado = lista[0].EstadoAnterior ?? lista[0].EstadoNuevo;
                    foreach (var (cuando, _, nuevo) in lista)
                    {
                        if (cuando > t) break;
                        estado = nuevo;
                    }
                }
                return estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento);
            }
        }
        var p75 = UrgenciasKpiService.Percentil(porDia.OrderBy(x => x).ToList(), 0.75m);
        return Fila("ocupacionP75Pct", "Ocupacion por unidad (p75 dia)", p75, porDia.Count, "%", $"{activasHoy} camas activas hoy", umbrales,
            KpiSentido.MenorEsMejor, $"{porDia.Count} dias; promedio horario; camas activas hora a hora segun el historial de estados");
    }

    private static KpiFilaDto Giro(int egresos, int capacidad, int dias, string umbrales)
    {
        // O2 del veredicto de la ola 7: sin egresos en el rango no hay giro que colorear ("sin datos"), no un 0 en atencion.
        decimal? giro = capacidad == 0 || egresos == 0 ? null : (decimal)egresos / capacidad * 30m / dias;
        var nota = capacidad == 0 ? "Sin camas activas." : egresos == 0 ? $"{capacidad} camas; sin egresos en el rango." : $"{capacidad} camas; llevado a 30 dias";
        return Fila("giroCamaMes", "Giro cama (egresos / camas, mes)", giro, giro is null ? 0 : egresos, "", $"{egresos} egresos", umbrales,
            KpiSentido.MayorEsMejor, nota);
    }

    /// <summary>Promedio de dias por servicio tratante; el color compara cada servicio con su historico (180 dias antes).</summary>
    private static async Task<KpiFilaDto> EstanciaAsync(IApplicationDbContext db, Guid sede, Guid? unidadId, DateTimeOffset ini, List<Egreso> egresos,
        string umbrales, CancellationToken ct)
    {
        static decimal Dias(Egreso e) => Math.Max(0m, (decimal)(e.Salida - e.Inicio).TotalDays);
        static string Servicio(Egreso e) => string.IsNullOrWhiteSpace(e.Servicio) ? "Sin servicio" : e.Servicio.Trim();
        var actual = egresos.GroupBy(Servicio).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (Servicio: g.Key, Promedio: g.Average(Dias), N: g.Count())).ToList();
        var historico = (await EgresosAsync(db, sede, unidadId, ini.AddDays(-HistoricoEstanciaDias), ini, ct))
            .GroupBy(Servicio).ToDictionary(g => g.Key, g => g.Average(Dias));
        var sobre = actual.Where(a => historico.TryGetValue(a.Servicio, out var h) && h > 0)
            .Select(a => (a.Promedio / historico[a.Servicio] - 1m) * 100m).ToList();
        var texto = actual.Count == 0 ? "-" : string.Join(" / ", actual.Select(a => $"{a.Servicio} {F(a.Promedio)} d"));
        var nota = historico.Count == 0 ? "Sin historico del servicio para comparar."
            : "Historico (180 dias antes): " + string.Join(" / ", historico.OrderBy(h => h.Key, StringComparer.Ordinal).Select(h => $"{h.Key} {F(h.Value)} d"));
        var max = sobre.Count == 0 ? (decimal?)null : sobre.Max();
        // Con egresos pero sin historico con que comparar no hay color (SinUmbral); la nota lo dice.
        var semaforo = actual.Count == 0 ? KpiSemaforo.SinDatos : sobre.Count == 0 ? KpiSemaforo.SinUmbral
            : HospitalizacionKpiSemaforo.De(max, sobre.Count, umbrales, "estanciaSobreHistoricoPct", KpiSentido.MenorEsMejor);
        return new KpiFilaDto("estanciaPromedioServicio", "Estancia promedio por servicio", texto,
            actual.Count == 0 ? null : R(egresos.Average(Dias)), "dias", Umbral(umbrales, "estanciaSobreHistoricoPct", "objetivo", "% sobre historico"),
            Umbral(umbrales, "estanciaSobreHistoricoPct", "alerta", "% sobre historico"), $"{egresos.Count} egresos", egresos.Count, semaforo, nota);
    }

    private static async Task<KpiFilaDto> LimpiezaAsync(IApplicationDbContext db, List<Guid> uIds, DateTimeOffset ini, DateTimeOffset fin, string umbrales,
        CancellationToken ct)
    {
        var tiempos = (await db.TareasLimpieza.AsNoTracking()
                .Where(t => uIds.Contains(t.UnidadLocationId) && t.TerminadaEn != null && t.TerminadaEn >= ini && t.TerminadaEn < fin
                    && (t.Estado == TareaLimpiezaEstado.Terminada || t.Estado == TareaLimpiezaEstado.Verificada))
                .Select(t => new { t.SolicitadaEn, Fin = t.TerminadaEn!.Value }).ToListAsync(ct))
            .Select(t => Math.Max(0m, (decimal)(t.Fin - t.SolicitadaEn).TotalMinutes)).OrderBy(x => x).ToList();
        return Fila("limpiezaP75Min", "Tiempo de limpieza (p75)", UrgenciasKpiService.Percentil(tiempos, 0.75m), tiempos.Count, "min",
            $"{tiempos.Count} tareas", umbrales, KpiSentido.MenorEsMejor, "Desde que la cama entra a limpieza hasta que se termina.");
    }

    /// <summary>Foto de ahora (no depende del rango): pendientes que esperan mas que el plazo de la sede.</summary>
    private static async Task<KpiFilaDto> SinCamaAsync(IApplicationDbContext db, Guid sede, Guid? unidadId, DateTimeOffset ahora, int plazoMin,
        string umbrales, CancellationToken ct)
    {
        var pendientes = await db.SolicitudesIngreso.AsNoTracking()
            .Where(s => s.SucursalId == sede && s.Estado == SolicitudEstado.Pendiente && (unidadId == null || s.UnidadSolicitadaId == unidadId))
            .Select(s => new { s.SolicitadaEn, s.ProgramadaPara }).ToListAsync(ct);
        var esperando = pendientes.Count(s => ahora - Max(s.SolicitadaEn, s.ProgramadaPara) > TimeSpan.FromMinutes(plazoMin));
        return Fila("solicitudesSinCama", $"Solicitudes sin cama mas de {F(plazoMin / 60m)} h", esperando, 1, "", $"{pendientes.Count} pendientes ahora",
            umbrales, KpiSentido.MenorEsMejor, "Foto de este momento; no depende del rango.");
    }

    private static async Task<KpiFilaDto> TrasladosAsync(IApplicationDbContext db, List<Guid> camaIds, DateTimeOffset ini, DateTimeOffset fin,
        int dias, string umbrales, CancellationToken ct)
    {
        var movs = await db.EpisodioUbicaciones.AsNoTracking()
            .Where(x => camaIds.Contains(x.LocationId) && !x.EsReserva && x.Desde >= ini && x.Desde < fin
                && (x.Motivo == UbicacionMotivo.Traslado || x.Motivo == UbicacionMotivo.CambioCama))
            .Select(x => x.Desde).ToListAsync(ct);
        var porDia = movs.GroupBy(d => DateOnly.FromDateTime(d.ToOffset(TimeSpan.FromHours(-5)).DateTime)).ToDictionary(g => g.Key, g => g.Count());
        var promedio = (decimal)movs.Count / dias;
        var nota = "Monitoreo.";
        if (porDia.Count > 0)
        {
            var (dia, cuantos) = porDia.OrderByDescending(p => p.Value).ThenBy(p => p.Key).Select(p => (p.Key, p.Value)).First();
            nota = $"Monitoreo. Pico: {cuantos} el {dia.ToString("dd/MM", CultureInfo.InvariantCulture)} ({F((cuantos / promedio - 1m) * 100m)} % sobre el promedio).";
        }
        return Fila("trasladosDia", "Traslados internos por dia", promedio, dias, "", $"{movs.Count} movimientos", umbrales, KpiSentido.MenorEsMejor, nota);
    }

    /// <summary>Ingresos del rango cuyo paciente salio de hospitalizacion de la misma sede en los 30 dias anteriores.</summary>
    private static async Task<KpiFilaDto> ReingresoAsync(IApplicationDbContext db, Guid sede, Guid? unidadId, DateTimeOffset ini, DateTimeOffset fin,
        string umbrales, CancellationToken ct)
    {
        var ingresos = await (from i in db.HospitalizacionIngresos.AsNoTracking()
                              join e in db.Episodios.AsNoTracking() on i.EpisodioId equals e.Id
                              where e.Tipo == EpisodioTipo.Hospitalizacion && e.SucursalId == sede && e.FechaInicio >= ini && e.FechaInicio < fin
                                  && e.Estado != EpisodioEstado.EnteredInError && e.Estado != EpisodioEstado.Cancelled
                                  && (unidadId == null || e.UnidadActualId == unidadId)
                              select new { e.Id, e.PacienteId, e.FechaInicio }).ToListAsync(ct);
        var pacientes = ingresos.Select(i => i.PacienteId).Distinct().ToList();
        var desdeVentana = ini.AddDays(-ReingresoVentanaDias);
        var salidas = pacientes.Count == 0 ? []
            : await (from g in db.EgresosHospitalarios.AsNoTracking()
                     join e in db.Episodios.AsNoTracking() on g.EpisodioId equals e.Id
                     where !g.Anulado && g.SalidaFisicaEn != null && g.SalidaFisicaEn >= desdeVentana && g.SalidaFisicaEn < fin
                         && e.Tipo == EpisodioTipo.Hospitalizacion && e.SucursalId == sede && pacientes.Contains(e.PacienteId)
                     select new { e.Id, e.PacienteId, Salida = g.SalidaFisicaEn!.Value }).ToListAsync(ct);
        var reingresos = ingresos.Count(i => salidas.Any(s => s.PacienteId == i.PacienteId && s.Id != i.Id
            && s.Salida <= i.FechaInicio && s.Salida > i.FechaInicio.AddDays(-ReingresoVentanaDias)));
        return Fila("reingreso30dPct", "Reingreso antes de 30 dias", Pct(reingresos, ingresos.Count), ingresos.Count, "%", $"{ingresos.Count} ingresos",
            umbrales, KpiSentido.MenorEsMejor, $"{reingresos} reingresos; mismo paciente y sede, sin comparar la patologia.");
    }

    /// <summary>
    /// Desde la solicitud hasta la cama: la reserva si la hubo, si no el ingreso directo. Una solicitud programada cuenta
    /// desde la hora programada. Con unidad: la que se pidio o la de la cama que se le dio.
    /// </summary>
    private static async Task<KpiFilaDto> SolicitudCamaAsync(IApplicationDbContext db, Guid sede, Guid? unidadId, List<Guid> camaIds, DateTimeOffset ini,
        DateTimeOffset fin, string umbrales, CancellationToken ct)
    {
        var tiempos = (await db.SolicitudesIngreso.AsNoTracking()
                .Where(s => s.SucursalId == sede && (s.CamaAsignadaEn ?? s.IngresadaEn) != null
                    && (s.CamaAsignadaEn ?? s.IngresadaEn) >= ini && (s.CamaAsignadaEn ?? s.IngresadaEn) < fin)
                .Select(s => new { s.SolicitadaEn, s.ProgramadaPara, Cama = (s.CamaAsignadaEn ?? s.IngresadaEn)!.Value, s.UnidadSolicitadaId, s.CamaAsignadaId })
                .ToListAsync(ct))
            .Where(s => unidadId is null || s.UnidadSolicitadaId == unidadId || (s.CamaAsignadaId is Guid c && camaIds.Contains(c)))
            .Select(s => Math.Max(0m, (decimal)(s.Cama - Max(s.SolicitadaEn, s.ProgramadaPara)).TotalMinutes)).OrderBy(x => x).ToList();
        return Fila("solicitudCamaP75Min", "Solicitud a cama (p75)", UrgenciasKpiService.Percentil(tiempos, 0.75m), tiempos.Count, "min",
            $"{tiempos.Count} solicitudes", umbrales, KpiSentido.MenorEsMejor, "Hasta la reserva o, sin reserva, hasta el ingreso; la programada cuenta desde su hora.");
    }

    /// <summary>Interconsultas cuyo plazo vencio en el rango (o ya respondidas): a tiempo = respondida antes del vencimiento.</summary>
    private static async Task<KpiFilaDto> InterconsultasAsync(IApplicationDbContext db, Guid sede, Guid? unidadId, DateTimeOffset ini, DateTimeOffset fin,
        DateTimeOffset ahora, string umbrales, CancellationToken ct)
    {
        var filas = await (from ic in db.Interconsultas.AsNoTracking()
                           join e in db.Episodios.AsNoTracking() on ic.EpisodioId equals e.Id
                           where e.SucursalId == sede && (unidadId == null || e.UnidadActualId == unidadId)
                               && ic.VenceEn >= ini && ic.VenceEn < fin
                               && ic.Estado != InterconsultaEstado.Cancelada && ic.Estado != InterconsultaEstado.Rechazada
                           select new { ic.VenceEn, ic.RespondidaEn }).ToListAsync(ct);
        var cuentan = filas.Where(f => f.RespondidaEn != null || f.VenceEn <= ahora).ToList();
        var aTiempo = cuentan.Count(f => f.RespondidaEn is DateTimeOffset r && r <= f.VenceEn);
        return Fila("interconsultasATiempoPct", "Interconsultas a tiempo", Pct(aTiempo, cuentan.Count), cuentan.Count, "%", $"{cuentan.Count} interconsultas",
            umbrales, KpiSentido.MayorEsMejor, "Plazo por prioridad de la politica de la sede.");
    }

    private static KpiFilaDto AltasAntes12(List<Egreso> egresos, string umbrales)
    {
        var altas = egresos.Where(e => e.Tipo is not (EpisodioTipoEgreso.Fallecimiento or EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono)).ToList();
        var antes = altas.Count(e => e.Salida.ToOffset(TimeSpan.FromHours(-5)).Hour < 12);
        return Fila("altasAntes12Pct", "Altas antes de las 12:00", Pct(antes, altas.Count), altas.Count, "%", $"{altas.Count} altas", umbrales,
            KpiSentido.MayorEsMejor, "Hora de la salida fisica; sin fallecimientos, fugas ni abandonos.");
    }

    private static async Task<KpiFilaDto> DiscrepanciasAsync(IApplicationDbContext db, List<Guid> uIds, DateTimeOffset ini, DateTimeOffset fin, string umbrales,
        CancellationToken ct)
    {
        var conteos = await db.ConteosFisicosCamas.AsNoTracking()
            .Where(c => uIds.Contains(c.UnidadLocationId) && c.CerradoEn != null && c.CerradoEn >= ini && c.CerradoEn < fin)
            .Select(c => c.Discrepancias).ToListAsync(ct);
        decimal? promedio = conteos.Count == 0 ? null : (decimal)conteos.Sum() / conteos.Count;
        return Fila("discrepanciasTurno", "Discrepancias por turno (conteo fisico)", promedio, conteos.Count, "", $"{conteos.Count} conteos", umbrales,
            KpiSentido.MenorEsMejor, $"{conteos.Sum()} camas con discrepancia en total.");
    }

    // ---------------- export ----------------

    public async IAsyncEnumerable<string> ExportarEpisodiosCsvAsync(HospitalizacionFiltro filtro, HospitalizacionPermisos permisos,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Ver, "Exportar la lista", HospitalizacionPermisos.PermVer);
        if (filtro.SucursalId is null) throw new InvalidOperationException(MsgSinSede);
        var f = filtro with { Pagina = 1, Tamano = 200 };
        // El texto buscado puede ser nombre o documento (PHI): al registro solo va si hubo texto.
        var filtrosJson = JsonSerializer.Serialize(new
        {
            sucursalId = f.SucursalId, unidadLocationId = f.UnidadLocationId, estados = f.Estados?.Select(e => e.ToString()).ToArray(),
            servicio = f.ServicioTratante, medicoTratanteId = f.MedicoTratanteId, desde = f.Desde?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
            hasta = f.Hasta?.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture), texto = !string.IsNullOrWhiteSpace(f.Texto),
            soloAbiertos = f.SoloAbiertos, verNombre = permisos.VerNombre,
        });
        var filas = 0;
        try
        {
            yield return EncabezadoLista;
            for (var pagina = 1; ; pagina++)
            {
                var p = await hospitalizacion.ListarAsync(f with { Pagina = pagina }, permisos, ct);
                if (p.Items.Count == 0) break;
                foreach (var d in p.Items)
                {
                    yield return LineaEpisodio(d);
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

    public static string LineaEpisodio(HospitalizacionEpisodioDto d)
    {
        ArgumentNullException.ThrowIfNull(d);
        var nombre = d.PuedeVerNombre ? d.PacienteNombre : d.PacienteIniciales;
        var documento = d.PuedeVerNombre ? $"{d.TipoDocumento} {d.NumeroDocumento}".Trim() : "";
        var cama = string.Join(" ", new[] { d.HabitacionNombre, d.CamaCodigo }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return string.Join(';', UrgenciasKpiService.Csv(d.Episodio.Numero), UrgenciasKpiService.Csv(nombre), UrgenciasKpiService.Csv(documento),
            UrgenciasKpiService.Csv(EstadoTexto(d.Episodio.Estado)), UrgenciasKpiService.Csv(d.Ingreso?.ServicioTratante), UrgenciasKpiService.Csv(d.UnidadNombre),
            UrgenciasKpiService.Csv(cama), Hora(d.IngresadaEn ?? d.Episodio.FechaInicio), d.DiasEstancia.ToString(CultureInfo.InvariantCulture),
            UrgenciasKpiService.Csv(d.MedicoTratanteNombre), Hora(d.Ingreso?.AltaPrevistaEn), d.AlertasAbiertas.ToString(CultureInfo.InvariantCulture));
    }

    public async IAsyncEnumerable<string> ExportarLimpiezaCsvAsync(Guid sucursalId, Guid? unidadLocationId, DateOnly desde, DateOnly hasta,
        HospitalizacionPermisos permisos, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        if (!permisos.Limpieza && !permisos.VerificarLimpieza) throw new InvalidOperationException(MsgSinPermisoLimpieza);
        if (sucursalId == Guid.Empty) throw new InvalidOperationException(MsgSinSede);
        ValidarRango(desde, hasta);
        var ini = UrgenciasKpiService.InicioDia(desde);
        var fin = UrgenciasKpiService.InicioDia(hasta.AddDays(1));
        using var db = dbFactory.Create();
        var unidades = (await HospitalizacionCamas.UnidadesAsync(db, sucursalId, ct)).Where(u => unidadLocationId is null || u.Id == unidadLocationId).ToList();
        var uIds = unidades.Select(u => u.Id).ToList();
        var nombresUnidad = unidades.ToDictionary(u => u.Id, u => u.Nombre);
        var tareas = await db.TareasLimpieza.AsNoTracking()
            .Where(t => uIds.Contains(t.UnidadLocationId) && t.SolicitadaEn >= ini && t.SolicitadaEn < fin)
            .OrderBy(t => t.SolicitadaEn).ThenBy(t => t.Id).ToListAsync(ct);
        var camaIds = tareas.Select(t => t.LocationId).Distinct().ToList();
        var camas = await db.Locations.AsNoTracking().Where(l => camaIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var habIds = camas.Values.Where(c => c.ParentId != null).Select(c => c.ParentId!.Value).Distinct().ToList();
        var habitaciones = await db.Locations.AsNoTracking().Where(l => habIds.Contains(l.Id) && l.Nivel == LocationNivel.Habitacion)
            .ToDictionaryAsync(l => l.Id, l => l.Nombre, ct);
        var nombres = await UrgenciasNombres.UsuariosAsync(db, tareas.SelectMany(t => new[] { t.AsignadaAUsuarioId, t.VerificadaPorUsuarioId }), ct);

        yield return EncabezadoLimpieza;
        foreach (var t in tareas)
        {
            var cama = camas.GetValueOrDefault(t.LocationId);
            var habitacion = cama?.ParentId is Guid h ? habitaciones.GetValueOrDefault(h) : null;
            var minutos = t.TerminadaEn is DateTimeOffset term ? ((int)Math.Max(0, (term - t.SolicitadaEn).TotalMinutes)).ToString(CultureInfo.InvariantCulture) : "";
            var verificada = t.VerificadaEn is DateTimeOffset v
                ? $"{Hora(v)} {(t.VerificadaPorUsuarioId is Guid vp ? nombres.GetValueOrDefault(vp) : null)}".Trim() : "";
            yield return string.Join(';', UrgenciasKpiService.Csv(cama?.Codigo ?? cama?.Nombre), UrgenciasKpiService.Csv(habitacion),
                UrgenciasKpiService.Csv(nombresUnidad.GetValueOrDefault(t.UnidadLocationId)), TipoLimpieza(t.Tipo), EstadoLimpieza(t.Estado),
                Hora(t.SolicitadaEn), Hora(t.IniciadaEn), Hora(t.TerminadaEn), minutos,
                UrgenciasKpiService.Csv(t.AsignadaAUsuarioId is Guid a ? nombres.GetValueOrDefault(a) : null), UrgenciasKpiService.Csv(verificada));
        }
    }

    // ---------------- textos ----------------

    /// <summary>Texto del estado del episodio de hospitalizacion (una sola definicion para pantalla y CSV).</summary>
    public static string EstadoTexto(EpisodioEstado e) => e switch
    {
        EpisodioEstado.Planned => "Espera cama",
        EpisodioEstado.Arrived => "En cama, sin recibir",
        EpisodioEstado.InProgress => "Hospitalizado",
        EpisodioEstado.OnLeave => "Permiso de salida",
        EpisodioEstado.Finished => "Egresado",
        EpisodioEstado.Cancelled => "Cancelado",
        EpisodioEstado.EnteredInError => "Anulado",
        _ => e.ToString(),
    };

    private static string TipoLimpieza(TareaLimpiezaTipo t) => t switch
    {
        TareaLimpiezaTipo.Rutinaria => "Rutinaria",
        TareaLimpiezaTipo.Terminal => "Terminal",
        TareaLimpiezaTipo.TerminalAislamiento => "Terminal de aislamiento",
        TareaLimpiezaTipo.Mantenimiento => "Mantenimiento",
        _ => t.ToString(),
    };

    private static string EstadoLimpieza(TareaLimpiezaEstado e) => e switch
    {
        TareaLimpiezaEstado.Pendiente => "Pendiente",
        TareaLimpiezaEstado.EnCurso => "En curso",
        TareaLimpiezaEstado.Terminada => "Terminada",
        TareaLimpiezaEstado.Verificada => "Verificada",
        TareaLimpiezaEstado.Cancelada => "Cancelada",
        _ => e.ToString(),
    };

    // ---------------- utilidades ----------------

    private static KpiFilaDto Fila(string clave, string indicador, decimal? valor, int n, string unidad, string denominador, string umbrales,
        KpiSentido sentido, string? nota = null)
    {
        var v = valor is null || n == 0 ? null : R(valor);
        var texto = v is decimal x ? (unidad.Length == 0 ? F(x) : $"{F(x)} {unidad}") : "-";
        return new KpiFilaDto(clave, indicador, texto, v, unidad, Umbral(umbrales, clave, "objetivo", unidad), Umbral(umbrales, clave, "alerta", unidad),
            denominador, n, HospitalizacionKpiSemaforo.De(v, n, umbrales, clave, sentido), nota);
    }

    private static KpiFilaDto SinDatos(string clave, string indicador, string unidad, string nota) =>
        new(clave, indicador, "-", null, unidad, null, null, "-", 0, KpiSemaforo.SinDatos, nota);

    private static string? Umbral(string json, string clave, string que, string unidad)
    {
        var t = Visal.Domain.Hospitalizacion.HospitalizacionKpis.Texto(json, clave, que);
        return t.Length == 0 ? null : unidad.Length == 0 ? t : $"{t} {unidad}";
    }

    private static decimal? Pct(int parte, int total) => total == 0 ? null : 100m * parte / total;
    private static decimal? R(decimal? v) => v is decimal d ? Math.Round(d, 1, MidpointRounding.AwayFromZero) : null;
    private static string F(decimal v) => v.ToString("0.#", Es);
    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset? b) => b is DateTimeOffset x && x > a ? x : a;

    private static string Hora(DateTimeOffset? t) =>
        t is DateTimeOffset v ? v.ToOffset(TimeSpan.FromHours(-5)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
}
