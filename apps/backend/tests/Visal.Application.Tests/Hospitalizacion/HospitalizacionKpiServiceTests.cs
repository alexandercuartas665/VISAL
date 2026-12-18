using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Hospitalizacion;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 7: indicadores con datos sembrados, percentiles, denominador de ocupacion, reingreso y export CSV.</summary>
public sealed class HospitalizacionKpiServiceTests
{
    private static readonly HospitalizacionPermisos P = H.Todo with { Kpis = true };
    private static readonly DateOnly Hoy = new(2026, 12, 5);   // el reloj del kit arranca el 2026-12-05 10:00 de Colombia
    private const string Umbrales = """{"ocupacionP75Pct":{"objetivoMin":75,"objetivoMax":90,"alertaMin":50,"alertaMax":95},"giroCamaMes":{"objetivoMin":3,"objetivoMax":5,"alerta":7},"limpiezaP75Min":{"objetivo":60,"alerta":120},"interconsultasATiempoPct":{"objetivo":90,"alerta":75}}""";

    private sealed class Auditor : IClinicalReadAuditor
    {
        public List<ExportacionClinicaCmd> Exportaciones { get; } = [];
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) { Exportaciones.Add(cmd); return Task.CompletedTask; }
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static HospitalizacionKpiService Kpis(H h, Auditor? auditor = null) =>
        new(h.K.Factory, h.K.Tenant, h.K.Clock, new MemoryCache(new MemoryCacheOptions()), h.Politicas, h.Servicio, auditor ?? new Auditor());

    private static KpiFilaDto Fila(HospitalizacionKpiResumenDto r, string clave) =>
        r.Operativos.Concat(r.Nuevos).Concat(r.Clinicos).Single(f => f.Clave == clave);

    private static async Task<List<string>> TodasAsync(IAsyncEnumerable<string> lineas)
    {
        var r = new List<string>();
        await foreach (var l in lineas) r.Add(l);
        return r;
    }

    [Theory]
    [InlineData("ocupacionP75Pct", 82, KpiSemaforo.Cumple)]
    [InlineData("ocupacionP75Pct", 92, KpiSemaforo.Atencion)]
    [InlineData("ocupacionP75Pct", 96, KpiSemaforo.Alerta)]
    [InlineData("ocupacionP75Pct", 40, KpiSemaforo.Alerta)]
    [InlineData("giroCamaMes", 4, KpiSemaforo.Cumple)]
    [InlineData("giroCamaMes", 6, KpiSemaforo.Atencion)]
    [InlineData("giroCamaMes", 8, KpiSemaforo.Alerta)]
    [InlineData("limpiezaP75Min", 48, KpiSemaforo.Cumple)]
    [InlineData("limpiezaP75Min", 90, KpiSemaforo.Atencion)]
    [InlineData("limpiezaP75Min", 130, KpiSemaforo.Alerta)]
    [InlineData("interconsultasATiempoPct", 95, KpiSemaforo.Cumple)]
    [InlineData("interconsultasATiempoPct", 80, KpiSemaforo.Atencion)]
    [InlineData("interconsultasATiempoPct", 70, KpiSemaforo.Alerta)]
    [InlineData("reingreso30dPct", 3, KpiSemaforo.SinUmbral)]
    public void El_color_sale_del_umbral_de_la_sede_y_la_alerta_suelta_se_lee_contra_el_objetivo(string clave, int valor, KpiSemaforo esperado) =>
        // El sentido pasado es el contrario a proposito en giro: el umbral manda cuando lo dice.
        Assert.Equal(esperado, HospitalizacionKpiSemaforo.De(valor, 10, Umbrales, clave, clave == "giroCamaMes" ? KpiSentido.MayorEsMejor : KpiSentido.MenorEsMejor));

    [Fact]
    public void Sin_datos_no_hay_color() =>
        Assert.Equal(KpiSemaforo.SinDatos, HospitalizacionKpiSemaforo.De(null, 0, Umbrales, "limpiezaP75Min", KpiSentido.MenorEsMejor));

    [Fact]
    public async Task Sin_permiso_o_con_rango_largo_no_calcula()
    {
        var h = await H.CrearAsync();
        var kpis = Kpis(h);
        Assert.Equal(HospitalizacionKpiService.MsgSinPermisoKpis,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => kpis.GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, H.Todo))).Message);
        Assert.Equal(HospitalizacionKpiService.MsgRango,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => kpis.GetResumenAsync(h.Suc.Id, null, Hoy, Hoy.AddDays(93), P))).Message);
    }

    [Fact]
    public async Task La_ocupacion_no_cuenta_camas_bloqueadas_ni_en_mantenimiento_y_la_contingencia_solo_ocupada()
    {
        var h = await H.CrearAsync(p => p.KpiUmbralesJson = Umbrales);
        var a = await h.IngresadoAsync("9001", "101A");
        var b = await h.IngresadoAsync("9002", "101B");
        var c = await h.IngresadoAsync("9003", "102B");
        var inicioDia = new DateTimeOffset(2026, 12, 5, 5, 0, 0, TimeSpan.Zero);
        h.Editar(db =>
        {
            foreach (var u in db.EpisodioUbicaciones.Where(u => new[] { a, b, c }.Contains(u.EpisodioId)).ToList()) u.Desde = inicioDia;
            db.EpisodioUbicaciones.Single(u => u.EpisodioId == c && u.Hasta == null).LocationId = h.Camas["CT1"];
            // Las camas existen desde ayer: su fila inicial del historial tambien.
            foreach (var l in db.Locations.ToList()) l.CreatedAt = inicioDia.AddDays(-1);
            foreach (var x in db.LocationEstadosHistorial.ToList()) x.Desde = inicioDia.AddDays(-1);
            // Ola 9: bloqueo y mantenimiento desde el inicio del dia, asi el historial los ve todo el dia.
            var bloqueada = db.Locations.Single(l => l.Id == h.Camas["102A"]);
            (bloqueada.Estado, bloqueada.EstadoDesde) = (LocationEstado.Bloqueada, inicioDia);
            var mantenimiento = db.Locations.Single(l => l.Id == h.Camas["103"]);
            (mantenimiento.Estado, mantenimiento.EstadoDesde) = (LocationEstado.Mantenimiento, inicioDia);
        });
        h.Avanzar(TimeSpan.FromDays(1));

        var r = await Kpis(h).GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P);

        var o = Fila(r, "ocupacionP75Pct");
        // 101A y 101B ocupadas de 3 camas activas (101A, 101B, 102B) + la camilla de contingencia ocupada: 3 / 4.
        Assert.Equal((75m, "3 camas activas hoy", KpiSemaforo.Cumple), (o.ValorNumerico!.Value, o.Denominador, o.Semaforo));
        Assert.Equal(("75 - 90 %", "50 - 95 %"), (o.UmbralObjetivo, o.UmbralAlerta));
        Assert.Equal(KpiSemaforo.SinDatos, Fila(r, "iaasPor1000").Semaforo);
        Assert.Equal(HospitalizacionKpiService.AvisoEtico, r.AvisoUsoEtico);
    }

    [Fact]
    public async Task Egresos_dan_giro_mortalidad_altas_antes_de_las_12_estancia_y_reingreso()
    {
        var h = await H.CrearAsync(p => p.KpiUmbralesJson = Umbrales);
        var a = await h.IngresadoAsync("9011", "101A");
        var b = await h.IngresadoAsync("9012", "101B");
        h.Avanzar(TimeSpan.FromHours(1));                       // 11:00 de Colombia
        await h.EgresadoAsync(a);
        h.Avanzar(TimeSpan.FromHours(3));                       // 14:00
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(b, EpisodioTipoEgreso.Fallecimiento) with
        {
            CausaMuerteCodigo = "CA40", CausaMuerteNombre = "Neumonia", MedicoCertificanteProfesionalId = h.Medico, CondicionEgreso = null,
        }, H.Todo);
        await h.Egresos.RegistrarSalidaFisicaAsync(new SalidaFisicaCmd(b), H.Todo);
        // El mismo paciente de "a" vuelve el mismo dia: reingreso.
        h.Avanzar(TimeSpan.FromHours(1));
        var s = await h.Solicitudes.CrearAsync(h.Cmd(h.K.Episodio(a).PacienteId), H.Todo);
        await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "102A"), H.Todo);

        var r = await Kpis(h).GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P);

        // 2 egresos / 5 camas, llevado a 30 dias = 12 por cama al mes: por encima de la alerta (7).
        Assert.Equal((12m, KpiSemaforo.Alerta), (Fila(r, "giroCamaMes").ValorNumerico, Fila(r, "giroCamaMes").Semaforo));
        Assert.Equal(50m, Fila(r, "mortalidadPct").ValorNumerico);
        var altas = Fila(r, "altasAntes12Pct");
        Assert.Equal((100m, 1), (altas.ValorNumerico, altas.DenominadorN));   // el fallecimiento no cuenta como alta
        var estancia = Fila(r, "estanciaPromedioServicio");
        Assert.Equal(("Medicina Interna 0,1 d", 2), (estancia.Valor, estancia.DenominadorN));
        Assert.Equal(KpiSemaforo.SinUmbral, estancia.Semaforo);
        var reingreso = Fila(r, "reingreso30dPct");
        Assert.Equal((33.3m, 3), (reingreso.ValorNumerico, reingreso.DenominadorN));

        // Con la unidad elegida da lo mismo (una sola unidad) y otra sede del mismo tenant no ve nada (O4 del veredicto de la ola 7).
        Assert.Equal(12m, Fila(await Kpis(h).GetResumenAsync(h.Suc.Id, h.Unidad, Hoy, Hoy, P), "giroCamaMes").ValorNumerico);
        var otraSede = h.K.Sucursal("OTRA");
        var otra = await Kpis(h).GetResumenAsync(otraSede.Id, null, Hoy, Hoy, P);
        Assert.Equal((0, 0, 0, KpiSemaforo.SinDatos), (Fila(otra, "mortalidadPct").DenominadorN, Fila(otra, "reingreso30dPct").DenominadorN,
            Fila(otra, "giroCamaMes").DenominadorN, Fila(otra, "giroCamaMes").Semaforo));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Kpis(h).GetResumenAsync(otraSede.Id, h.Unidad, Hoy, Hoy, P));
        Assert.Equal([HospitalizacionKpiService.EncabezadoLimpieza], await TodasAsync(Kpis(h).ExportarLimpiezaCsvAsync(otraSede.Id, null, Hoy, Hoy, H.Todo)));
        Assert.Single(await TodasAsync(Kpis(h).ExportarEpisodiosCsvAsync(new HospitalizacionFiltro(otraSede.Id, SoloAbiertos: false), H.Todo)));
    }

    [Fact]
    public async Task La_estancia_del_servicio_se_compara_con_su_historico()
    {
        var h = await H.CrearAsync(p => p.KpiUmbralesJson = """{"estanciaSobreHistoricoPct":{"objetivo":10,"alerta":25}}""");
        var viejo = await h.IngresadoAsync("9071", "101A");
        await h.EgresadoAsync(viejo);
        var nuevo = await h.IngresadoAsync("9072", "101B");
        await h.EgresadoAsync(nuevo);
        h.Editar(db =>
        {
            // Historico: 1 dia de estancia hace 20 dias. Periodo: 2 dias.
            var e = db.Episodios.Single(x => x.Id == viejo);
            var g = db.EgresosHospitalarios.Single(x => x.EpisodioId == viejo);
            g.SalidaFisicaEn = g.SalidaFisicaEn!.Value.AddDays(-20);
            e.FechaInicio = g.SalidaFisicaEn.Value.AddDays(-1);
            db.Episodios.Single(x => x.Id == nuevo).FechaInicio = db.EgresosHospitalarios.Single(x => x.EpisodioId == nuevo).SalidaFisicaEn!.Value.AddDays(-2);
        });

        var estancia = Fila(await Kpis(h).GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P), "estanciaPromedioServicio");

        Assert.Equal(("Medicina Interna 2 d", KpiSemaforo.Alerta), (estancia.Valor, estancia.Semaforo));   // +100 % sobre el historico
        Assert.Contains("Medicina Interna 1 d", estancia.Nota);
        Assert.Equal(("10 % sobre historico", "25 % sobre historico"), (estancia.UmbralObjetivo, estancia.UmbralAlerta));
    }

    [Fact]
    public async Task Limpieza_solicitud_a_cama_interconsultas_conteos_traslados_y_solicitudes_sin_cama()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("9021", "101A");
        var tenantId = h.K.Tenant.TenantId!.Value;
        var ahora = h.K.Clock.GetUtcNow();
        h.Editar(db =>
        {
            // Solicitud a cama: 95 min.
            foreach (var s in db.SolicitudesIngreso.ToList()) s.SolicitadaEn = (s.CamaAsignadaEn ?? s.IngresadaEn)!.Value.AddMinutes(-95);
            // Limpiezas terminadas de 30, 48 y 200 min: p75 (nearest-rank) = 200.
            foreach (var (min, cama) in new[] { (30, "102A"), (48, "102B"), (200, "103") })
                db.TareasLimpieza.Add(new TareaLimpieza
                {
                    TenantId = tenantId, LocationId = h.Camas[cama], UnidadLocationId = h.Unidad, Tipo = TareaLimpiezaTipo.Rutinaria,
                    SolicitadaEn = ahora.AddMinutes(-min), TerminadaEn = ahora, Estado = TareaLimpiezaEstado.Terminada,
                });
            // Interconsultas: una a tiempo, una vencida sin responder, una que aun no vence (no cuenta) y una cancelada.
            Interconsulta Ic(DateTimeOffset vence, DateTimeOffset? respondida, InterconsultaEstado estado) => new()
            {
                TenantId = tenantId, EpisodioId = ep, EspecialidadNombre = "Cardiologia", Motivo = "Valoracion", SolicitadaPorProfesionalId = h.Medico,
                SolicitadaEn = ahora.AddHours(-6), VenceEn = vence, RespondidaEn = respondida, Estado = estado,
            };
            db.Interconsultas.AddRange(Ic(ahora.AddHours(-1), ahora.AddHours(-2), InterconsultaEstado.Respondida),
                Ic(ahora.AddHours(-1), null, InterconsultaEstado.Solicitada), Ic(ahora.AddHours(3), null, InterconsultaEstado.Solicitada),
                Ic(ahora.AddHours(-1), null, InterconsultaEstado.Cancelada));
            // Conteos con 1 y 0 discrepancias: 0,5 por turno.
            foreach (var d in new[] { 1, 0 })
                db.ConteosFisicosCamas.Add(new ConteoFisicoCamas
                {
                    TenantId = tenantId, UnidadLocationId = h.Unidad, Turno = "Manana", Fecha = Hoy, IniciadoEn = ahora.AddMinutes(-20), CerradoEn = ahora,
                    RealizadoPorUsuarioId = Guid.NewGuid(), ItemsJson = "[]", TotalCamas = 5, Discrepancias = d,
                });
            // Un traslado interno en el dia.
            db.EpisodioUbicaciones.Add(new EpisodioUbicacion
            {
                TenantId = tenantId, EpisodioId = ep, LocationId = h.Camas["102A"], Desde = ahora.AddMinutes(-10), Hasta = ahora.AddMinutes(-5),
                Motivo = UbicacionMotivo.Traslado,
            });
        });
        await h.PedirAsync("9022");                              // pendiente sin cama
        h.Avanzar(TimeSpan.FromMinutes(121));

        var r = await Kpis(h).GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P);

        Assert.Equal((200m, 3), (Fila(r, "limpiezaP75Min").ValorNumerico, Fila(r, "limpiezaP75Min").DenominadorN));
        Assert.Equal(95m, Fila(r, "solicitudCamaP75Min").ValorNumerico);
        Assert.Equal((50m, 2), (Fila(r, "interconsultasATiempoPct").ValorNumerico, Fila(r, "interconsultasATiempoPct").DenominadorN));
        Assert.Equal(0.5m, Fila(r, "discrepanciasTurno").ValorNumerico);
        Assert.Equal(1m, Fila(r, "trasladosDia").ValorNumerico);
        var sinCama = Fila(r, "solicitudesSinCama");
        Assert.Equal((1m, "1 pendientes ahora"), (sinCama.ValorNumerico, sinCama.Denominador));
        Assert.Equal(KpiSemaforo.SinUmbral, sinCama.Semaforo);
    }

    [Fact]
    public async Task Sin_egresos_el_giro_queda_sin_datos_con_la_nota()
    {
        var h = await H.CrearAsync(p => p.KpiUmbralesJson = Umbrales);
        var giro = Fila(await Kpis(h).GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P), "giroCamaMes");
        Assert.Equal(("-", KpiSemaforo.SinDatos, "5 camas; sin egresos en el rango."), (giro.Valor, giro.Semaforo, giro.Nota));
    }

    [Fact]
    public async Task El_resumen_se_guarda_60_segundos_y_refrescar_lo_recalcula()
    {
        var h = await H.CrearAsync();
        var kpis = Kpis(h);
        var uno = await kpis.GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P);
        await h.EgresadoAsync(await h.IngresadoAsync("9031", "101A"));

        Assert.Same(uno, await kpis.GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P));
        Assert.Equal(1, Fila(await kpis.GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P, refrescar: true), "mortalidadPct").DenominadorN);
    }

    [Fact]
    public async Task Otro_tenant_no_ve_los_indicadores_ni_exporta_la_lista()
    {
        var nombre = Guid.NewGuid().ToString();
        var h = await H.CrearAsync(db: nombre);
        await h.EgresadoAsync(await h.IngresadoAsync("9041", "101A"));
        var b = await H.CrearAsync(db: nombre, tenantId: Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit.TenantB);

        var r = await Kpis(b).GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P);
        Assert.Equal(0, Fila(r, "mortalidadPct").DenominadorN);
        Assert.Equal(KpiSemaforo.SinDatos, Fila(r, "ocupacionP75Pct").Semaforo);
        var csv = await TodasAsync(Kpis(b).ExportarEpisodiosCsvAsync(new HospitalizacionFiltro(h.Suc.Id, SoloAbiertos: false), H.Todo));
        Assert.Equal([HospitalizacionKpiService.EncabezadoLista], csv);
    }

    [Fact]
    public async Task El_csv_de_la_lista_oculta_nombre_y_documento_sin_permiso_y_deja_la_exportacion()
    {
        var h = await H.CrearAsync();
        await h.IngresadoAsync("9051", "101A");
        var auditor = new Auditor();

        var con = await TodasAsync(Kpis(h, auditor).ExportarEpisodiosCsvAsync(new HospitalizacionFiltro(h.Suc.Id), H.Todo));
        var sin = await TodasAsync(Kpis(h, auditor).ExportarEpisodiosCsvAsync(new HospitalizacionFiltro(h.Suc.Id, Texto: "9051"), H.Todo with { VerNombre = false }));

        Assert.Equal(HospitalizacionKpiService.EncabezadoLista, con[0]);
        Assert.Contains("PACIENTE 9051;CC 9051;Hospitalizado;Medicina Interna;Piso 1;101 101A;", con[1]);
        Assert.Single(sin);   // sin permiso de nombre tampoco se busca por documento
        Assert.Equal([1, 0], auditor.Exportaciones.Select(e => e.FilasExportadas));
        Assert.All(auditor.Exportaciones, e => Assert.DoesNotContain("9051", e.FiltrosJson));
        await Assert.ThrowsAsync<InvalidOperationException>(() => TodasAsync(Kpis(h).ExportarEpisodiosCsvAsync(new HospitalizacionFiltro(h.Suc.Id),
            H.Todo with { Ver = false })));
    }

    [Fact]
    public async Task El_csv_de_limpieza_no_lleva_paciente_y_exige_permiso()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("9061", "101A");
        await h.EgresadoAsync(ep);

        var csv = await TodasAsync(Kpis(h).ExportarLimpiezaCsvAsync(h.Suc.Id, null, Hoy, Hoy, H.Todo));

        Assert.Equal(HospitalizacionKpiService.EncabezadoLimpieza, csv[0]);
        Assert.StartsWith("101A;101;Piso 1;", Assert.Single(csv.Skip(1)));
        Assert.DoesNotContain(csv, l => l.Contains("9061") || l.Contains("PACIENTE"));
        Assert.Equal(HospitalizacionKpiService.MsgSinPermisoLimpieza, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TodasAsync(Kpis(h).ExportarLimpiezaCsvAsync(h.Suc.Id, null, Hoy, Hoy, H.Todo with { Limpieza = false, Ingresar = false, OperarUbicaciones = false })))).Message);
    }
}
