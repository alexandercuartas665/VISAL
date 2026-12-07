using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 7A (alcance aprobado por nivel4 2026-12-05 con J1-J12, Q1-Q8): indicadores por unidad con datos sembrados
/// y resultado exacto, percentiles nearest-rank, denominadores, clave ausente sin color, rango por llegada en dias de
/// Colombia, aislamiento de tenant y de sede, y export CSV de la Lista. Dia base: 2026-12-04 (Colombia) = 05:00 UTC.
/// </summary>
public sealed class UrgenciasKpiServiceTests
{
    private static readonly DateOnly Dia = new(2026, 12, 4);
    /// <summary>2026-12-04 09:00 hora Colombia.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);

    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Paciente, AuditorFalso Auditor, UrgenciasKpiService Kpi);

    private static async Task<Montaje> MontarAsync(string? dbName = null, Guid? tenantId = null, string codigoSuc = "SCL", int boxes = 3)
    {
        var k = new Kit(tenantId ?? Kit.TenantA, dbName ?? Guid.NewGuid().ToString());
        var s = k.Sucursal(codigoSuc);
        var (u, b) = await k.UnidadAsync(s, boxes: boxes);
        var p = k.Paciente("9" + codigoSuc.Length + Guid.NewGuid().ToString("N")[..6]);
        var auditor = new AuditorFalso();
        var kpi = new UrgenciasKpiService(k.Factory, k.Tenant, k.Clock, new MemoryCache(new MemoryCacheOptions()), k.Politicas, k.Urgencias, auditor);
        return new Montaje(k, s, u, b, p.Id, auditor, kpi);
    }

    private static Task<UrgenciasKpiResumenDto> ResumenAsync(Montaje m, DateOnly? desde = null, DateOnly? hasta = null, bool refrescar = false) =>
        m.Kpi.GetResumenAsync(m.Unidad, desde ?? Dia, hasta ?? desde ?? Dia, true, refrescar);

    private static Task UmbralesAsync(Montaje m, string json) => m.K.PoliticaAsync(m.Suc.Id, p => p with { KpiUmbralesJson = json });

    // ---------- siembra directa con horas exactas ----------

    private static Guid Ep(Montaje m, DateTimeOffset? llegada, EpisodioEstado estado = EpisodioEstado.Arrived, EpisodioTipoEgreso? tipo = null,
        DateTimeOffset? fin = null, string datos = "{}", Guid? unidad = null, Guid? sucursal = null)
    {
        using var db = m.K.Nuevo();
        var tenantId = m.K.Tenant.TenantId!.Value;
        var e = new Episodio
        {
            TenantId = tenantId, PacienteId = m.Paciente, Tipo = EpisodioTipo.Urgencias, Estado = estado, SucursalId = sucursal ?? m.Suc.Id,
            UnidadActualId = unidad ?? m.Unidad, FechaInicio = llegada ?? Kit.Ahora, FechaFin = fin, TipoEgreso = tipo,
            Numero = "URG-T-" + Guid.NewGuid().ToString("N")[..8], DatosExtraJson = datos,
        };
        db.Episodios.Add(e);
        db.UrgenciasIngresos.Add(new UrgenciasIngreso { TenantId = tenantId, EpisodioId = e.Id, MecanismoLlegada = MecanismoLlegada.Espontaneo, LlegadaEn = llegada });
        db.SaveChanges();
        return e.Id;
    }

    private static void Triaje(Montaje m, Guid ep, DateTimeOffset en, int nivel, int objetivoMin, Guid? profesional = null, int secuencia = 1,
        bool esOverride = false)
    {
        using var db = m.K.Nuevo();
        db.Triajes.Add(new Triaje
        {
            TenantId = m.K.Tenant.TenantId!.Value, EpisodioId = ep, ProtocoloVersionId = Guid.NewGuid(), Secuencia = secuencia,
            NivelCalculado = nivel, NivelFinal = nivel, EsOverride = esOverride, ProfesionalId = profesional ?? Guid.NewGuid(), OcurridoEn = en,
            TiempoObjetivoMin = objetivoMin,
        });
        db.SaveChanges();
    }

    private static void Medico(Montaje m, Guid ep, DateTimeOffset desde, Guid? profesional = null, DateTimeOffset? hasta = null)
    {
        using var db = m.K.Nuevo();
        db.EpisodioParticipantes.Add(new EpisodioParticipante
        {
            TenantId = m.K.Tenant.TenantId!.Value, EpisodioId = ep, ProfesionalId = profesional ?? Guid.NewGuid(), Rol = ParticipanteRol.MedicoTratante,
            Desde = desde, Hasta = hasta,
        });
        db.SaveChanges();
    }

    private static void Ubicacion(Montaje m, Guid box, DateTimeOffset desde, DateTimeOffset? hasta, Guid? ep = null, bool reserva = false)
    {
        using var db = m.K.Nuevo();
        db.EpisodioUbicaciones.Add(new EpisodioUbicacion
        {
            TenantId = m.K.Tenant.TenantId!.Value, EpisodioId = ep ?? Guid.NewGuid(), LocationId = box, Desde = desde, Hasta = hasta, EsReserva = reserva,
        });
        db.SaveChanges();
    }

    private static string Reconsulta(Guid de) => "{\"reconsultaDe\":{\"episodioId\":\"" + de + "\"}}";

    /// <summary>Hora local de Colombia del dia dado.</summary>
    private static DateTimeOffset Co(DateOnly dia, int h, int min = 0) => new DateTimeOffset(dia.ToDateTime(new TimeOnly(h, min)), TimeSpan.FromHours(-5)).ToUniversalTime();

    // ---------- utilidades puras ----------

    [Fact]
    public void Percentil_nearest_rank_con_n_par_impar_y_vacio()
    {
        decimal[] par = [40, 10, 30, 20];
        var ordenadoPar = par.OrderBy(x => x).ToList();
        Assert.Equal(20m, UrgenciasKpiService.Percentil(ordenadoPar, 0.5m));   // ceil(2) = 2
        Assert.Equal(30m, UrgenciasKpiService.Percentil(ordenadoPar, 0.75m));  // ceil(3) = 3
        Assert.Equal(40m, UrgenciasKpiService.Percentil(ordenadoPar, 0.95m));  // ceil(3.8) = 4
        List<decimal> impar = [10, 20, 30, 40, 50];
        Assert.Equal(30m, UrgenciasKpiService.Percentil(impar, 0.5m));         // ceil(2.5) = 3
        Assert.Equal(40m, UrgenciasKpiService.Percentil(impar, 0.75m));        // ceil(3.75) = 4
        Assert.Equal(7m, UrgenciasKpiService.Percentil([7m], 0.95m));
        Assert.Null(UrgenciasKpiService.Percentil([], 0.5m));
    }

    [Fact]
    public void Semaforo_segun_sentido_sin_umbral_y_sin_datos()
    {
        var u = new KpiUmbralDto(15, 30);
        Assert.Equal(KpiSemaforo.Cumple, UrgenciasKpiService.Semaforo(15, 5, u, KpiSentido.MenorEsMejor));
        Assert.Equal(KpiSemaforo.Atencion, UrgenciasKpiService.Semaforo(30, 5, u, KpiSentido.MenorEsMejor));
        Assert.Equal(KpiSemaforo.Alerta, UrgenciasKpiService.Semaforo(30.1m, 5, u, KpiSentido.MenorEsMejor));
        var a = new KpiUmbralDto(90, 70);
        Assert.Equal(KpiSemaforo.Cumple, UrgenciasKpiService.Semaforo(90, 5, a, KpiSentido.MayorEsMejor));
        Assert.Equal(KpiSemaforo.Atencion, UrgenciasKpiService.Semaforo(70, 5, a, KpiSentido.MayorEsMejor));
        Assert.Equal(KpiSemaforo.Alerta, UrgenciasKpiService.Semaforo(69.9m, 5, a, KpiSentido.MayorEsMejor));
        Assert.Equal(KpiSemaforo.SinUmbral, UrgenciasKpiService.Semaforo(10, 5, null, KpiSentido.MenorEsMejor));
        Assert.Equal(KpiSemaforo.SinDatos, UrgenciasKpiService.Semaforo(null, 0, u, KpiSentido.MenorEsMejor));
    }

    [Fact]
    public void Permiso_kpis_mapeado_fail_closed()
    {
        static System.Security.Claims.ClaimsPrincipal U(params (string, string)[] c) =>
            new(new System.Security.Claims.ClaimsIdentity(c.Select(x => new System.Security.Claims.Claim(x.Item1, x.Item2)), "test"));
        Assert.False(UrgenciasPermisos.Desde(U(("tenant_role", "Advisor"), ("perms", "urgencias"))).Kpis);
        Assert.True(UrgenciasPermisos.Desde(U(("tenant_role", "Advisor"), ("perms", "urgencias,urgencias.kpis"))).Kpis);
    }

    // ---------- permiso, rango y cache ----------

    [Fact]
    public async Task Resumen_sin_permiso_kpis_o_rango_invalido_lanza()
    {
        var m = await MontarAsync();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.Kpi.GetResumenAsync(m.Unidad, Dia, Dia, false));
        Assert.Equal(UrgenciasKpiService.MsgSinPermisoKpis, ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.Kpi.GetResumenAsync(m.Unidad, Dia, Dia.AddDays(-1), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.Kpi.GetResumenAsync(m.Unidad, Dia.AddDays(-93), Dia, true));   // 94 dias
        var r = await m.Kpi.GetResumenAsync(m.Unidad, Dia.AddDays(-92), Dia, true);                                                 // 93 dias
        Assert.Equal(0, r.Llegados);
        // Una ubicacion que no es unidad de urgencias no se acepta.
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.Kpi.GetResumenAsync(m.Boxes[0], Dia, Dia, true));
    }

    [Fact]
    public async Task Rango_por_llegada_en_dias_de_Colombia_con_extremos_inclusive()
    {
        var m = await MontarAsync();
        Ep(m, Co(Dia, 0, 0));                          // 05:00 UTC del 4: entra
        Ep(m, Co(Dia, 23, 59));                        // 04:59 UTC del 5: entra
        Ep(m, Co(Dia, 0, 0).AddMinutes(-1));           // 23:59 del 3 en Colombia: fuera
        Ep(m, Co(Dia.AddDays(1), 0, 0));               // 00:00 del 5: fuera
        Ep(m, null, EpisodioEstado.Planned);           // prealerta que no llego: fuera
        Ep(m, T, EpisodioEstado.EnteredInError);       // anulado: fuera
        var r = await ResumenAsync(m);
        Assert.Equal(2, r.Llegados);
        Assert.Equal(new DateTimeOffset(2026, 12, 4, 5, 0, 0, TimeSpan.Zero), r.DesdeUtc);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 5, 0, 0, TimeSpan.Zero), r.HastaUtc);
        Assert.Equal(Dia, r.Desde);
        Assert.Equal(Dia, r.Hasta);
    }

    [Fact]
    public async Task Cache_por_unidad_y_rango_y_refrescar_la_salta()
    {
        var m = await MontarAsync();
        Ep(m, T);
        Assert.Equal(1, (await ResumenAsync(m)).Llegados);
        Ep(m, T.AddMinutes(5));
        Assert.Equal(1, (await ResumenAsync(m)).Llegados);
        Assert.Equal(2, (await ResumenAsync(m, refrescar: true)).Llegados);
    }

    // ---------- 15.1 tiempos ----------

    [Fact]
    public async Task Llegada_triaje_y_triaje_medico_por_nivel_exactos()
    {
        var m = await MontarAsync();
        await UmbralesAsync(m, """{"llegadaTriajeP75Min":{"objetivo":15,"alerta":30},"triajeMedicoAlertaPct":{"objetivo":0,"alerta":50}}""");
        var e1 = Ep(m, T); Triaje(m, e1, T.AddMinutes(5), 3, 30); Medico(m, e1, T.AddMinutes(40));
        Triaje(m, e1, T.AddMinutes(90), 1, 0, secuencia: 2);   // re-triaje: no cambia el primer triaje
        var e2 = Ep(m, T); Triaje(m, e2, T.AddMinutes(10), 3, 30); Medico(m, e2, T.AddMinutes(50));
        Medico(m, e2, T.AddMinutes(70));                        // segundo medico: cuenta el primero
        var e3 = Ep(m, T); Triaje(m, e3, T.AddMinutes(20), 2, 15); Medico(m, e3, T.AddMinutes(25));
        var e4 = Ep(m, T); Triaje(m, e4, T.AddMinutes(40), 3, 30);                       // sin medico aun
        var e5 = Ep(m, T); Medico(m, e5, T.AddMinutes(3));                                // atendido sin triaje
        var e6 = Ep(m, T); Triaje(m, e6, T.AddMinutes(30), 4, 60); Medico(m, e6, T.AddMinutes(20));   // medico antes del triaje (D46)
        var e7 = Ep(m, T); Triaje(m, e7, T.AddMinutes(10), 4, 60); Medico(m, e7, T.AddMinutes(110));   // 100 > 60 * 1.5 -> Alerta

        var r = await ResumenAsync(m);
        Assert.Equal(7, r.Llegados);
        // Llegada -> triaje: 5, 10, 10, 20, 30, 40 (n par: p50 posicion 3, p75 posicion ceil(4.5) = 5).
        Assert.Equal(new KpiTiempoDto(6, 10m, 30m), r.LlegadaTriaje);
        Assert.Equal(30m, r.LlegadaTriajeP75.Valor);
        Assert.Equal(6, r.LlegadaTriajeP75.N);
        Assert.True(r.LlegadaTriajeP75.MuestraPequena);
        Assert.Equal(KpiSemaforo.Atencion, r.LlegadaTriajeP75.Semaforo);   // 15 < 30 <= 30

        var tm = r.TriajeMedico;
        Assert.Equal(2, tm.AtendidosSinTriaje);
        Assert.Equal([2, 3, 4], tm.Niveles.Select(n => n.Nivel));
        Assert.Equal((100m, 0m, KpiSemaforo.Alerta), (tm.Niveles[2].P50, tm.Niveles[2].PctATiempo, tm.Niveles[2].Semaforo));
        var n2 = tm.Niveles[0];
        Assert.Equal((1, 5m, 5m, 15, 100m, KpiSemaforo.Cumple), (n2.N, n2.P50, n2.P75, n2.ObjetivoMin, n2.PctATiempo, n2.Semaforo));
        var n3 = tm.Niveles[1];
        // 35 y 40 min; objetivo 30: mediana 35 > 30 pero <= 30 * 1.5 = 45 -> Atencion.
        Assert.Equal((2, 35m, 40m, 30, 0m, KpiSemaforo.Atencion), (n3.N, n3.P50, n3.P75, n3.ObjetivoMin, n3.PctATiempo, n3.Semaforo));
        Assert.True(n3.MuestraPequena);
    }

    [Fact]
    public async Task Clave_ausente_es_sin_umbral_y_n_cero_es_sin_datos()
    {
        var m = await MontarAsync();
        var vacio = await ResumenAsync(m);
        Assert.Equal(KpiSemaforo.SinDatos, vacio.LlegadaTriajeP75.Semaforo);
        Assert.Null(vacio.LlegadaTriajeP75.Valor);
        Assert.Equal(0, vacio.LlegadaTriajeP75.N);
        Assert.False(vacio.LlegadaTriajeP75.MuestraPequena);
        Assert.Null(vacio.Abandono.Pct.Valor);

        var e = Ep(m, T); Triaje(m, e, T.AddMinutes(12), 3, 30);
        var r = await ResumenAsync(m, refrescar: true);
        Assert.Equal(12m, r.LlegadaTriajeP75.Valor);
        Assert.Null(r.LlegadaTriajeP75.Umbral);
        Assert.Equal(KpiSemaforo.SinUmbral, r.LlegadaTriajeP75.Semaforo);
        Assert.Null(r.TriajeMedico.UmbralExcesoPct);
    }

    // ---------- reevaluaciones, abandono (Q1), estancia y reconsulta (J5) ----------

    [Fact]
    public async Task Abandono_reevaluaciones_estancia_y_reconsulta_con_denominadores()
    {
        var m = await MontarAsync();
        var s2 = m.K.Sucursal("PAL", "PALMIRA");
        var (u2, _) = await m.K.UnidadAsync(s2);
        await UmbralesAsync(m, """{"abandonoPct":{"objetivo":5,"alerta":10},"reingreso72hPct":{"objetivo":3,"alerta":5}}""");
        const string sello = """{"egreso":{"pendientes":[]}}""";
        var a = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.Abandono, T.AddMinutes(60));            // antes del sello
        Ep(m, T, EpisodioEstado.Cancelled);                                                                  // se fue antes del triaje
        var c = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.Fuga, T.AddMinutes(180));               // despues del sello, sin clave
        var d = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.AltaMedica, T.AddMinutes(120), sello);   // primer egreso sellado
        Ep(m, T.AddMinutes(1));                                                                              // sigue en urgencias
        // Reconsulta de d en OTRA sede del tenant (cruza sedes, D-6A-9) y una que apunta a un episodio fuera del rango.
        Ep(m, T.AddMinutes(200), datos: Reconsulta(d), unidad: u2, sucursal: s2.Id);
        Ep(m, T.AddMinutes(210), datos: Reconsulta(Guid.NewGuid()), unidad: u2, sucursal: s2.Id);

        // Reevaluaciones de d: a tiempo, tarde, vencida, pendiente vencida = 4; pendiente futura y cancelada fuera.
        using (var db = m.K.Nuevo())
        {
            var t = m.K.Tenant.TenantId!.Value;
            ReevaluacionProgramada R(ReevaluacionEstado e, DateTimeOffset vence, DateTimeOffset? cumplida = null) =>
                new() { TenantId = t, EpisodioId = d, TriajeOrigenId = Guid.NewGuid(), Estado = e, VenceEn = vence, CumplidaEn = cumplida };
            db.ReevaluacionesProgramadas.AddRange(
                R(ReevaluacionEstado.Cumplida, T.AddMinutes(30), T.AddMinutes(30)),
                R(ReevaluacionEstado.Cumplida, T.AddMinutes(30), T.AddMinutes(31)),
                R(ReevaluacionEstado.Vencida, T.AddMinutes(60)),
                R(ReevaluacionEstado.Pendiente, Kit.Ahora.AddMinutes(-1)),
                R(ReevaluacionEstado.Pendiente, Kit.Ahora.AddMinutes(30)),
                R(ReevaluacionEstado.Cancelada, T.AddMinutes(10)));
            db.SaveChanges();
        }

        var r = await ResumenAsync(m);
        Assert.Equal(5, r.Llegados);   // los 2 de Palmira no son de esta unidad
        Assert.Equal((1, 1, 1, 5), (r.Abandono.Abandonos, r.Abandono.CanceladosTrasLlegada, r.Abandono.Fugas, r.Abandono.Llegados));
        Assert.Equal(40m, r.Abandono.Pct.Valor);   // (1 + 1) / 5; la fuga no suma
        Assert.Equal(KpiSemaforo.Alerta, r.Abandono.Pct.Semaforo);

        Assert.Equal((1, 4), (r.Reevaluaciones.ATiempo, r.Reevaluaciones.Total));
        Assert.Equal(25m, r.Reevaluaciones.PctATiempo.Valor);
        Assert.Equal(KpiSentido.MayorEsMejor, r.Reevaluaciones.PctATiempo.Sentido);

        // Estancia: 60, 120, 180.
        Assert.Equal(new KpiTiempoDto(3, 120m, 180m), r.Estancia.General);
        Assert.Equal(180m, r.Estancia.P75Min.Valor);
        Assert.Equal([EpisodioTipoEgreso.AltaMedica, EpisodioTipoEgreso.Abandono, EpisodioTipoEgreso.Fuga], r.Estancia.PorTipo.Select(x => x.Tipo));
        Assert.Equal(60m, r.Estancia.PorTipo.Single(x => x.Tipo == EpisodioTipoEgreso.Abandono).Tiempo.P50);

        // Reconsulta: sello desde el egreso de d; denominador d y c (a queda antes del sello); 1 reconsulta.
        Assert.Equal(T.AddMinutes(120), r.Reconsulta.SelloDesde);
        Assert.Equal((2, 1), (r.Reconsulta.Egresos, r.Reconsulta.Reconsultas));
        Assert.Equal(50m, r.Reconsulta.Pct.Valor);
        Assert.Equal(KpiSemaforo.Alerta, r.Reconsulta.Pct.Semaforo);
        _ = a; _ = c;
    }

    [Fact]
    public async Task Reconsulta_sin_egresos_sellados_no_da_cero_falso()
    {
        var m = await MontarAsync();
        var a = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.AltaMedica, T.AddMinutes(60));
        Ep(m, T.AddMinutes(120), datos: Reconsulta(a));
        var r = await ResumenAsync(m);
        Assert.Null(r.Reconsulta.SelloDesde);
        Assert.Equal(0, r.Reconsulta.Egresos);
        Assert.Null(r.Reconsulta.Pct.Valor);
        Assert.Equal(KpiSemaforo.SinDatos, r.Reconsulta.Pct.Semaforo);
    }

    // ---------- ocupacion (Q4), saturacion y observacion ----------

    [Fact]
    public async Task Ocupacion_p95_por_dia_muestreo_15_min_sin_bloqueados_ni_reservas()
    {
        var m = await MontarAsync(boxes: 3);
        await UmbralesAsync(m, """{"ocupacionBoxP95Pct":{"objetivo":85,"alerta":95}}""");
        using (var db = m.K.Nuevo())
        {
            var bloqueado = db.Locations.First(l => l.Id == m.Boxes[2]);
            bloqueado.Estado = LocationEstado.Bloqueada;
            db.SaveChanges();
        }
        var d3 = Dia.AddDays(-1);
        // Dia 3: box 0 de 00:00 a 12:00 (48 muestras), box 1 de 06:00 a 07:00 (4 muestras) -> 48 x 0 %, 44 x 50 %, 4 x 100 %.
        Ubicacion(m, m.Boxes[0], Co(d3, 0), Co(d3, 12));
        Ubicacion(m, m.Boxes[1], Co(d3, 6), Co(d3, 7));
        Ubicacion(m, m.Boxes[1], Co(d3, 13), Co(d3, 20), reserva: true);   // reserva: no ocupa
        Ubicacion(m, m.Boxes[2], Co(d3, 13), Co(d3, 20));                  // box bloqueado: fuera del muestreo
        // Dia 4: los dos de 10:00 a 23:00 -> 52 muestras al 100 %.
        Ubicacion(m, m.Boxes[0], Co(Dia, 10), Co(Dia, 23));
        Ubicacion(m, m.Boxes[1], Co(Dia, 10), Co(Dia, 23));

        var r = await ResumenAsync(m, d3, Dia);
        var o = r.Ocupacion;
        Assert.Equal(2, o.BoxesActivosHoy);
        Assert.Equal(2, o.Dias.Count);
        Assert.Equal(new UrgenciasKpiOcupacionDiaDto(d3, 50m, 96), o.Dias[0]);   // posicion ceil(0.95 * 96) = 92 -> 50 %
        Assert.Equal(new UrgenciasKpiOcupacionDiaDto(Dia, 100m, 96), o.Dias[1]);
        Assert.Equal(100m, o.P95MaximoPct.Valor);
        Assert.Equal(Dia, o.DiaMaximo);
        Assert.Equal(192, o.P95MaximoPct.N);
        Assert.Equal(KpiSemaforo.Alerta, o.P95MaximoPct.Semaforo);
    }

    [Fact]
    public async Task Ocupacion_del_dia_en_curso_solo_muestrea_hasta_ahora()
    {
        var m = await MontarAsync(boxes: 2);
        var hoy = Dia.AddDays(1);   // Kit.Ahora = 2026-12-05 10:00 Colombia
        Ubicacion(m, m.Boxes[0], Co(hoy, 0), null);
        var r = await ResumenAsync(m, hoy);
        Assert.Equal(41, r.Ocupacion.Dias.Single().Muestras);   // 00:00 .. 10:00 inclusive
        Assert.Equal(50m, r.Ocupacion.Dias.Single().P95Pct);
    }

    [Fact]
    public async Task Saturacion_por_color_sobre_tiempo_evaluado_recortada_al_rango()
    {
        var m = await MontarAsync();
        var otra = await m.K.UnidadAsync(m.K.Sucursal("PAL", "PALMIRA"));
        await UmbralesAsync(m, """{"saturacionVerdePct":{"objetivo":90,"alerta":80},"saturacionNegraMin":{"objetivo":0,"alerta":60}}""");
        using (var db = m.K.Nuevo())
        {
            var t = m.K.Tenant.TenantId!.Value;
            EventoSaturacion E(Guid unidad, SaturacionNivel n, DateTimeOffset ini, DateTimeOffset? fin) =>
                new() { TenantId = t, UnidadLocationId = unidad, Nivel = n, Inicio = ini, Fin = fin };
            db.EventosSaturacion.AddRange(
                E(m.Unidad, SaturacionNivel.Verde, Co(Dia.AddDays(-1), 20), Co(Dia, 12)),   // empieza el dia anterior: 720 min dentro
                E(m.Unidad, SaturacionNivel.Roja, Co(Dia, 12), Co(Dia, 14)),
                E(m.Unidad, SaturacionNivel.Negra, Co(Dia, 14), Co(Dia, 14, 30)),
                E(otra.UnidadId, SaturacionNivel.Negra, Co(Dia, 0), Co(Dia, 23)));
            db.SaveChanges();
        }
        var s = (await ResumenAsync(m)).Saturacion;
        Assert.Equal(870, s.MinutosEvaluados);
        Assert.Equal(570, s.MinutosSinEvaluacion);
        Assert.Equal(720m, s.Niveles.Single(n => n.Nivel == SaturacionNivel.Verde).Minutos);
        Assert.Equal(0m, s.Niveles.Single(n => n.Nivel == SaturacionNivel.Amarilla).Minutos);
        Assert.Equal(82.8m, s.VerdePct.Valor);    // 720 / 870
        Assert.Equal(13.8m, s.RojaPct.Valor);     // 120 / 870
        Assert.Equal(30m, s.NegraMin.Valor);
        Assert.Equal(KpiSemaforo.Atencion, s.VerdePct.Semaforo);
        Assert.Equal(KpiSemaforo.Atencion, s.NegraMin.Semaforo);
        Assert.Equal(KpiSemaforo.SinUmbral, s.RojaPct.Semaforo);
    }

    [Fact]
    public async Task Observacion_de_la_sede_cuenta_estancia_en_sus_boxes()
    {
        var m = await MontarAsync();
        var (obs, obsBoxes) = await m.K.UnidadAsync(m.Suc, "OBS", LocationServicio.Observacion, boxes: 2);
        var e1 = Ep(m, T, unidad: obs);                 // paso a observacion: sigue siendo de la unidad (J2)
        var e2 = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.AltaMedica, T.AddHours(5), unidad: obs);
        Ep(m, T);                                       // nunca paso
        Ubicacion(m, obsBoxes[0], T.AddMinutes(60), T.AddMinutes(120), e1);
        Ubicacion(m, obsBoxes[1], T.AddMinutes(150), T.AddMinutes(180), e1);   // 60 + 30 = 90
        Ubicacion(m, obsBoxes[0], T.AddMinutes(130), T.AddMinutes(250), e2);   // 120
        Ubicacion(m, m.Boxes[0], T, T.AddMinutes(60), e1);                     // box de urgencias: no es observacion

        var r = await ResumenAsync(m);
        Assert.Equal(3, r.Llegados);
        Assert.True(r.Observacion.SedeConObservacion);
        Assert.Equal(2, r.Observacion.Pasaron);
        Assert.Equal(new KpiTiempoDto(2, 90m, 120m), r.Observacion.Estancia);

        var sinObs = await MontarAsync();
        Assert.False((await ResumenAsync(sinObs)).Observacion.SedeConObservacion);
    }

    // ---------- 15.2 codigos (Q5) ----------

    [Fact]
    public async Task Codigos_por_hito_desde_llegada_o_activacion_y_bundle()
    {
        var m = await MontarAsync();
        var otra = await m.K.UnidadAsync(m.K.Sucursal("PAL", "PALMIRA"));
        await UmbralesAsync(m, """{"codigo_ICTUS_tac":{"objetivo":90,"alerta":70}}""");
        const string checklist = """[{"hito":"tac","objetivoMin":25,"obligatorio":true,"desde":"llegada"},{"hito":"trombolisis","objetivoMin":60,"obligatorio":true},{"hito":"nota","obligatorio":false}]""";
        static string Hitos(params (string Hito, DateTimeOffset En)[] h) =>
            JsonSerializer.Serialize(h.Select(x => new { hito = x.Hito, en = x.En, por = Guid.Empty }));
        var hoy = Dia.AddDays(1);
        var e1 = Ep(m, T);
        var e2 = Ep(m, T.AddHours(1));
        var e3 = Ep(m, T.AddHours(2));
        var e6 = Ep(m, Kit.Ahora.AddMinutes(-10));
        using (var db = m.K.Nuevo())
        {
            var t = m.K.Tenant.TenantId!.Value;
            CodigoActivacion C(Guid? ep, Guid unidad, DateTimeOffset act, string hitos, DateTimeOffset? cerrado = null, DateTimeOffset? cancelado = null) => new()
            {
                TenantId = t, EpisodioId = ep, UnidadLocationId = unidad, Tipo = "ICTUS", Modulo = AlertaModulo.Urgencias, ActivadoEn = act,
                ActivadoPorUsuarioId = Kit.UsuarioA, HitosJson = hitos, ChecklistJson = checklist, CerradoEn = cerrado, CanceladoEn = cancelado,
            };
            var t2 = T.AddHours(1);
            var t3 = T.AddHours(2);
            db.CodigosActivacion.AddRange(
                // tac 20 min desde la llegada (a tiempo); trombolisis 70 min desde la activacion (tarde) -> bundle fallido.
                C(e1, m.Unidad, T.AddMinutes(10), Hitos(("tac", T.AddMinutes(20)), ("trombolisis", T.AddMinutes(80))), T.AddMinutes(100)),
                // tac 30 min desde la llegada (tarde; desde la activacion serian 25 = a tiempo); trombolisis 45 -> bundle fallido.
                C(e2, m.Unidad, t2.AddMinutes(5), Hitos(("tac", t2.AddMinutes(30)), ("trombolisis", t2.AddMinutes(50)))),
                // todo a tiempo y cerrado -> bundle completo.
                C(e3, m.Unidad, t3.AddMinutes(5), Hitos(("tac", t3.AddMinutes(10)), ("trombolisis", t3.AddMinutes(35))), t3.AddMinutes(60)),
                // abierto y sin marcar, objetivos aun no vencidos -> indeterminado (fuera del % y del bundle).
                C(e6, m.Unidad, Kit.Ahora.AddMinutes(-5), "[]"),
                C(e1, m.Unidad, T.AddMinutes(11), "[]", cancelado: T.AddMinutes(12)),       // cancelado: fuera
                C(null, otra.UnidadId, T.AddMinutes(10), Hitos(("tac", T.AddMinutes(11)))));   // otra sede: fuera
            db.SaveChanges();
        }

        var r = await ResumenAsync(m, Dia, hoy);
        var tac = r.CodigosHitos.Single(h => h.Hito == "tac");
        Assert.Equal(("ICTUS", UrgenciasKpiService.DesdeLlegada, (int?)25, 4, 3), (tac.Tipo, tac.Desde, tac.ObjetivoMin, tac.N, tac.Marcados));
        Assert.Equal(new KpiTiempoDto(3, 20m, 30m), tac.Tiempo);   // 10, 20, 30
        Assert.Equal(66.7m, tac.PctATiempo.Valor);                 // 2 de 3 determinados
        Assert.Equal(3, tac.PctATiempo.N);
        Assert.Equal(KpiSemaforo.Alerta, tac.PctATiempo.Semaforo);
        var tromb = r.CodigosHitos.Single(h => h.Hito == "trombolisis");
        Assert.Equal(UrgenciasKpiService.DesdeActivacion, tromb.Desde);
        Assert.Equal(new KpiTiempoDto(3, 45m, 70m), tromb.Tiempo);  // 30, 45, 70
        Assert.Equal(66.7m, tromb.PctATiempo.Valor);
        Assert.Equal(KpiSemaforo.SinUmbral, tromb.PctATiempo.Semaforo);
        var nota = r.CodigosHitos.Single(h => h.Hito == "nota");
        Assert.Null(nota.ObjetivoMin);
        Assert.Null(nota.PctATiempo.Valor);

        var b = Assert.Single(r.CodigosBundle);
        Assert.Equal(("ICTUS", 3, 1), (b.Tipo, b.N, b.Completos));
        Assert.Equal(33.3m, b.Pct.Valor);
        Assert.Equal(KpiSemaforo.SinUmbral, b.Pct.Semaforo);
    }

    // ---------- 15.3 calidad (J7, Q2, Q3) ----------

    [Fact]
    public async Task Overrides_por_profesional_por_nombre_con_k_desviaciones_y_aviso_etico()
    {
        var m = await MontarAsync();
        var carlos = m.K.Profesional("CARLOS").Id;
        var ana = m.K.Profesional("ANA").Id;
        var beto = m.K.Profesional("BETO").Id;
        void Triajes(Guid prof, int total, int overrides)
        {
            for (var i = 0; i < total; i++)
            {
                var e = Ep(m, T.AddMinutes(i));
                Triaje(m, e, T.AddMinutes(i + 5), 3, 30, prof, esOverride: i < overrides);
            }
        }
        Triajes(ana, 4, 0);     // 0 %
        Triajes(beto, 4, 1);    // 25 %
        Triajes(carlos, 2, 2);  // 100 %

        var sinUmbral = (await ResumenAsync(m)).Calidad;
        Assert.Equal(["ANA", "BETO", "CARLOS"], sinUmbral.Overrides.Select(o => o.Nombre));
        Assert.All(sinUmbral.Overrides, o => Assert.False(o.SobreUmbral));
        Assert.Equal(41.7m, sinUmbral.OverridesPromedioPct);
        Assert.Equal(42.5m, sinUmbral.OverridesDesviacionPct);   // poblacional
        Assert.Null(sinUmbral.UmbralDesviaciones);
        Assert.Equal(UrgenciasKpiService.AvisoEtico, sinUmbral.AvisoEtico);
        Assert.Equal(UrgenciasKpiService.SubtriajeNoDisponible, sinUmbral.SubtriajeNota);

        await UmbralesAsync(m, """{"overridesDesviaciones":{"objetivo":0,"alerta":1}}""");
        var c = (await ResumenAsync(m, refrescar: true)).Calidad;
        var o = c.Overrides.Single(x => x.Nombre == "CARLOS");
        Assert.Equal((2, 2, 100m, true), (o.Triajes, o.Overrides, o.Pct, o.SobreUmbral));   // 100 > 41.7 + 1 x 42.5
        Assert.False(c.Overrides.Single(x => x.Nombre == "BETO").SobreUmbral);
    }

    [Fact]
    public async Task Sobretriaje_aproximado_con_tipos_de_documento_configurados()
    {
        var m = await MontarAsync();
        Guid Critico(int nivel, EpisodioTipoEgreso tipo, int minutos, string? docTipo = null)
        {
            var e = Ep(m, T, EpisodioEstado.Finished, tipo, T.AddMinutes(minutos));
            Triaje(m, e, T.AddMinutes(2), nivel, nivel == 1 ? 0 : 15);
            if (docTipo is not null)
            {
                using var db = m.K.Nuevo();
                var t = m.K.Tenant.TenantId!.Value;
                var f = new FormDefinition { TenantId = t, Codigo = "HC-" + Guid.NewGuid().ToString("N")[..6], Nombre = "HC", Tipo = "HISTORIA CLINICA" };
                var hc = new HistoriaClinica { TenantId = t, PacienteId = m.Paciente, EpisodioId = e, FormDefinitionId = f.Id };
                db.FormDefinitions.Add(f);
                db.HistoriasClinicas.Add(hc);
                db.HistoriaClinicaDocumentos.Add(new HistoriaClinicaDocumento
                {
                    TenantId = t, HistoriaClinicaId = hc.Id, FormDefinitionId = f.Id, Tipo = docTipo, FechaApertura = T,
                });
                db.SaveChanges();
            }
            return e;
        }
        Critico(1, EpisodioTipoEgreso.AltaMedica, 60);                         // sobretriado
        Critico(2, EpisodioTipoEgreso.AltaVoluntaria, 90, "LABORATORIO");     // con estudios
        Critico(2, EpisodioTipoEgreso.AltaMedica, 150);                        // mas de 2 h
        Critico(1, EpisodioTipoEgreso.Traslado, 30);                           // no es alta
        Critico(2, EpisodioTipoEgreso.AltaMedica, 100, "CONSENTIMIENTO");     // documento fuera de la lista: sobretriado
        Critico(3, EpisodioTipoEgreso.AltaMedica, 30);                         // no critico

        var sin = (await ResumenAsync(m)).Calidad.Sobretriaje;
        Assert.False(sin.Configurado);
        Assert.Null(sin.Pct.Valor);
        Assert.Equal(KpiSemaforo.SinUmbral, sin.Pct.Semaforo);

        await UmbralesAsync(m, """{"sobretriajePct":{"objetivo":5,"alerta":10,"tiposDocumento":["laboratorio","FORMULA"]}}""");
        var s = (await ResumenAsync(m, refrescar: true)).Calidad.Sobretriaje;
        Assert.True(s.Configurado);
        Assert.Equal(["LABORATORIO", "FORMULA"], s.TiposDocumento);
        Assert.Equal((5, 2), (s.Criticos, s.Sobretriados));
        Assert.Equal(40m, s.Pct.Valor);
        Assert.Equal(KpiSemaforo.Alerta, s.Pct.Semaforo);
    }

    // ---------- aislamiento (J2, J9) ----------

    [Fact]
    public async Task Aislamiento_de_tenant_y_de_sede_en_kpis_y_export()
    {
        var db = Guid.NewGuid().ToString();
        var a = await MontarAsync(db, Kit.TenantA);
        var b = await MontarAsync(db, Kit.TenantB, "BOG");
        var (unidadPalmira, _) = await a.K.UnidadAsync(a.K.Sucursal("PAL", "PALMIRA"));
        var ea = Ep(a, T); Triaje(a, ea, T.AddMinutes(10), 3, 30);
        for (var i = 0; i < 3; i++) { var eb = Ep(b, T); Triaje(b, eb, T.AddMinutes(50), 1, 0); }
        // Misma unidad de otra sede de A con datos en rango.
        Ep(a, T, unidad: unidadPalmira); Ep(a, T, unidad: unidadPalmira);

        var ra = await ResumenAsync(a);
        Assert.Equal(1, ra.Llegados);
        Assert.Equal(10m, ra.LlegadaTriajeP75.Valor);
        Assert.Equal(3, (await ResumenAsync(b)).Llegados);
        // A no ve la unidad de B.
        await Assert.ThrowsAsync<InvalidOperationException>(() => a.Kpi.GetResumenAsync(b.Unidad, Dia, Dia, true));

        // Export: A por su unidad y por la sede de B no ve nada de B.
        var filtro = new UrgenciasFiltro(null, a.Unidad, null, null, null, T.AddDays(-1), T.AddDays(1), null, SoloAbiertos: false);
        var lineas = await Lineas(a.Kpi.ExportarEpisodiosCsvAsync(filtro, true, false));
        Assert.Equal(2, lineas.Count);   // encabezado + 1
        var deB = await Lineas(a.Kpi.ExportarEpisodiosCsvAsync(filtro with { UnidadLocationId = null, SucursalId = b.Suc.Id }, true, false));
        Assert.Single(deB);              // solo encabezado
    }

    // ---------- export (J6) ----------

    [Fact]
    public async Task Export_columnas_neutras_reservado_nn_medico_y_fila_de_exportacion_sin_texto()
    {
        var m = await MontarAsync();
        var medico = m.K.Profesional("MEDICO URGENCIAS").Id;
        var p = m.K.Paciente("2000");
        var sensible = (await m.K.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, m.Suc.Id, m.Unidad, p.Id, false, null, "Golpe en la cara",
            MecanismoLlegada.Espontaneo, null, "MARIA PEREZ", "Hija", "3001234567", false, false, null, SospechaViolencia: true,
            PermisoCasosSensibles: true))).Episodio.Id;
        using (var db = m.K.Nuevo())
        {
            var e = db.Episodios.First(x => x.Id == sensible);
            e.Estado = EpisodioEstado.Finished;
            e.TipoEgreso = EpisodioTipoEgreso.Traslado;
            e.DestinoEgreso = "HOSPITAL UNIVERSITARIO";
            e.FechaFin = Kit.Ahora.AddMinutes(95);
            db.SaveChanges();
        }
        Medico(m, sensible, Kit.Ahora.AddMinutes(5), medico, Kit.Ahora.AddMinutes(95));   // ya termino: igual sale
        var nn = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true)).Episodio;

        var filtro = new UrgenciasFiltro(null, m.Unidad, null, null, null, null, null, "  perez ", SoloAbiertos: false);
        // El texto "perez" filtra por nombre/documento; el NN no coincide: se usa un filtro sin texto para las columnas.
        var sinTexto = filtro with { Texto = null };
        var lineas = await Lineas(m.Kpi.ExportarEpisodiosCsvAsync(sinTexto, true, false));
        Assert.Equal(UrgenciasKpiService.Encabezado, lineas[0]);
        Assert.Equal(3, lineas.Count);
        var cols = lineas.Select(l => l.Split(';')).ToList();
        Assert.All(cols, c => Assert.Equal(13, c.Length));
        var fs = cols.Single(c => c[1] == "PACIENTE 2000");
        Assert.Equal("CC 2000", fs[2]);
        Assert.Equal("Egresado", fs[3]);
        Assert.Equal("2026-12-05 10:00", fs[5]);   // hora Colombia
        Assert.Equal("MEDICO URGENCIAS", fs[8]);
        Assert.Equal("Traslado", fs[9]);
        Assert.Equal(UrgenciasKpiService.Reservado, fs[10]);
        Assert.Equal("No", fs[12]);
        var fnn = cols.Single(c => c[1].StartsWith("NN ", StringComparison.Ordinal));
        Assert.Equal("NN " + nn.NnTemporalId, fnn[1]);
        Assert.Equal("", fnn[2]);
        Assert.Equal("En urgencias", fnn[3]);
        Assert.DoesNotContain(lineas, l => l.Contains("Golpe", StringComparison.OrdinalIgnoreCase) || l.Contains("violencia", StringComparison.OrdinalIgnoreCase));

        var conSensibles = await Lineas(m.Kpi.ExportarEpisodiosCsvAsync(sinTexto, true, true));
        Assert.Contains(conSensibles, l => l.Contains(";HOSPITAL UNIVERSITARIO;", StringComparison.Ordinal));

        // Fila de Exportacion de la Capa 20: filtros y filas; el texto buscado solo como true/false.
        await Lineas(m.Kpi.ExportarEpisodiosCsvAsync(filtro, true, false));
        var ex = m.Auditor.Exportaciones[^1];
        Assert.Equal((null, ObjetoClinicoTipo.Exportacion, UrgenciasKpiService.PantallaExport), (ex.PacienteId, ex.ObjetoTipo, ex.Pantalla));
        Assert.DoesNotContain("rez", ex.FiltrosJson, StringComparison.OrdinalIgnoreCase);
        using var j = JsonDocument.Parse(ex.FiltrosJson);
        Assert.True(j.RootElement.GetProperty("texto").GetBoolean());
        Assert.Equal(m.Unidad, j.RootElement.GetProperty("unidadLocationId").GetGuid());
        Assert.Equal(3, m.Auditor.Exportaciones.Count);
        Assert.Equal(2, m.Auditor.Exportaciones[0].FilasExportadas);
        Assert.False(JsonDocument.Parse(m.Auditor.Exportaciones[0].FiltrosJson).RootElement.GetProperty("texto").GetBoolean());
    }

    [Fact]
    public async Task Export_sin_permiso_sin_alcance_o_rango_largo_no_exporta_ni_audita()
    {
        var m = await MontarAsync();
        var f = new UrgenciasFiltro(null, m.Unidad, null, null, null, null, null, null);
        var sinVer = await Assert.ThrowsAsync<InvalidOperationException>(() => Lineas(m.Kpi.ExportarEpisodiosCsvAsync(f, false, true)));
        Assert.Equal(UrgenciasKpiService.MsgSinPermisoVer, sinVer.Message);
        var sinAlcance = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Lineas(m.Kpi.ExportarEpisodiosCsvAsync(f with { UnidadLocationId = null }, true, true)));
        Assert.Equal(UrgenciasKpiService.MsgExportSinAlcance, sinAlcance.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Lineas(m.Kpi.ExportarEpisodiosCsvAsync(f with { Desde = T.AddDays(-94), Hasta = T }, true, true)));
        Assert.Empty(m.Auditor.Exportaciones);

        // Por defecto 7 dias hacia atras: una llegada de hace 8 dias no sale.
        Ep(m, Kit.Ahora.AddDays(-8));
        Ep(m, Kit.Ahora.AddDays(-6));
        var lineas = await Lineas(m.Kpi.ExportarEpisodiosCsvAsync(f, true, false));
        Assert.Equal(2, lineas.Count);
        Assert.Single(m.Auditor.Exportaciones);
    }

    [Fact]
    public async Task Csv_con_bom_crlf_comillas_y_sin_formulas()
    {
        Assert.Equal("'=1+2", UrgenciasKpiService.Csv("=1+2"));
        Assert.Equal("'-5", UrgenciasKpiService.Csv("-5"));
        Assert.Equal("\"a;b\"", UrgenciasKpiService.Csv("a;b"));
        Assert.Equal("\"di \"\"x\"\"\"", UrgenciasKpiService.Csv("di \"x\""));
        Assert.Equal("", UrgenciasKpiService.Csv(null));

        using var ms = new MemoryStream();
        await UrgenciasKpiService.EscribirCsvAsync(ms, Lineas2(UrgenciasKpiService.Encabezado, "x;y"));
        var bytes = ms.ToArray();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        Assert.Equal(UrgenciasKpiService.Encabezado + "\r\nx;y\r\n", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }

    // ---------- R-fix H-R-14 (D46): fallecidos al llegar aparte ----------

    [Fact]
    public async Task RF_H_R_14_fallecidos_al_llegar_aparte_en_mortalidad_y_fuera_de_los_tiempos()
    {
        var m = await MontarAsync();
        const string alLlegar = """{"fallecimiento":{"causaCodigo":"PB00","fallecidoAlLlegar":true}}""";
        const string enAtencion = """{"fallecimiento":{"causaCodigo":"BA41","fallecidoAlLlegar":false}}""";
        // Fallecido al llegar: triaje y medico sembrados igual (no deben contar), estancia de 10 min.
        var muerto = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.Fallecimiento, T.AddMinutes(10), alLlegar);
        Triaje(m, muerto, T.AddMinutes(1), 1, 0);
        Medico(m, muerto, T.AddMinutes(2));
        // Fallecido en atencion (60 min) y dos altas (120 y 180 min): todos entran a los tiempos.
        var fa = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.Fallecimiento, T.AddMinutes(60), enAtencion);
        Triaje(m, fa, T.AddMinutes(20), 2, 10);
        var a1 = Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.AltaMedica, T.AddMinutes(120));
        Triaje(m, a1, T.AddMinutes(30), 2, 10);
        Ep(m, T, EpisodioEstado.Finished, EpisodioTipoEgreso.AltaMedica, T.AddMinutes(180));

        var r = await ResumenAsync(m);

        Assert.Equal(4, r.Llegados);
        Assert.Equal(new UrgenciasKpiMortalidadDto(4, 2, 1, 33.3m), r.Mortalidad);   // (2 - 1) / (4 - 1)
        Assert.Equal(new KpiTiempoDto(3, 120m, 180m), r.Estancia.General);            // sin los 10 min del fallecido al llegar
        Assert.Equal(new KpiTiempoDto(1, 60m, 60m), Assert.Single(r.Estancia.PorTipo, t => t.Tipo == EpisodioTipoEgreso.Fallecimiento).Tiempo);
        Assert.Equal(2, r.LlegadaTriaje.N);                                            // 20 y 30 min; no el de 1 min
        Assert.Equal(20m, r.LlegadaTriaje.P50);
        Assert.Equal(0, r.TriajeMedico.AtendidosSinTriaje);
        Assert.DoesNotContain(r.TriajeMedico.Niveles, n => n.Nivel == 1);

        var csv = UrgenciasKpiCsv.Lineas(r).ToList();
        Assert.Contains(csv, l => l.StartsWith("15.1;Mortalidad - fallecidos al llegar;;no entran a los tiempos;1;", StringComparison.Ordinal));
        Assert.Contains(csv, l => l.StartsWith("15.1;Mortalidad sin los fallecidos al llegar;;", StringComparison.Ordinal) && l.Contains(";33,3;"));
        Assert.Contains(csv, l => l.StartsWith("15.1;" + UrgenciasKpiMortalidadDto.LineaFueraDeTiempos + ";", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RF_H_R_14_sin_egresos_la_mortalidad_queda_sin_dato()
    {
        var m = await MontarAsync();
        Ep(m, T);
        var r = await ResumenAsync(m);
        Assert.Equal(new UrgenciasKpiMortalidadDto(0, 0, 0, null), r.Mortalidad);
    }

    private static async IAsyncEnumerable<string> Lineas2(params string[] l)
    {
        foreach (var x in l) { await Task.Yield(); yield return x; }
    }

    private static async Task<List<string>> Lineas(IAsyncEnumerable<string> e)
    {
        var r = new List<string>();
        await foreach (var l in e) r.Add(l);
        return r;
    }

    private sealed class AuditorFalso : IClinicalReadAuditor
    {
        public List<ExportacionClinicaCmd> Exportaciones { get; } = [];
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default)
        {
            Exportaciones.Add(cmd);
            return Task.CompletedTask;
        }
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
