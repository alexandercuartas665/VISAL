using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using Visal.Infrastructure.Hospitalizacion;
using Visal.Infrastructure.Persistence;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 4 (doc 4 seccion 4): plazos con reloj falso. Dos pasadas no duplican avisos.</summary>
public sealed class HospitalizacionVencimientosTests
{
    private static async Task<AlertaClinica> UnaAsync(H h, string tipo, AlertaSeveridad severidad)
    {
        var r = await h.VencerAsync();
        Assert.Equal(0, r.PasosConError);
        Assert.Equal(0, (await h.VencerAsync()).AlertasCreadas);
        var a = Assert.Single(h.Alertas(tipo));
        Assert.Equal((severidad, h.Unidad), (a.Severidad, a.UnidadLocationId!.Value));
        Assert.DoesNotContain("PACIENTE", a.Titulo + a.Detalle, StringComparison.OrdinalIgnoreCase);
        return a;
    }

    // ---------- cola y reserva ----------

    [Fact]
    public async Task Solicitud_sin_cama_avisa_y_se_cierra_al_asignarla()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("8001");
        h.Avanzar(TimeSpan.FromMinutes(119));
        await h.VencerAsync();
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.SolicitudSinCama));
        h.Avanzar(TimeSpan.FromMinutes(2));

        await UnaAsync(h, HospitalizacionAlertaTipos.SolicitudSinCama, AlertaSeveridad.Advertencia);
        await h.ReservarAsync(s.Id, "101A");

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.SolicitudSinCama));
    }

    [Fact]
    public async Task Una_solicitud_programada_cuenta_desde_su_hora()
    {
        var h = await H.CrearAsync();
        var p = h.K.Paciente("8001");
        await h.Solicitudes.CrearAsync(h.Cmd(p.Id) with { ProgramadaPara = h.K.Clock.GetUtcNow().AddDays(1) }, H.Todo);
        h.Avanzar(TimeSpan.FromHours(10));

        await h.VencerAsync();

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.SolicitudSinCama));
    }

    [Fact]
    public async Task La_reserva_avisa_y_despues_se_libera_sola()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("8001");
        await h.ReservarAsync(s.Id, "101A");
        h.Avanzar(TimeSpan.FromMinutes(121));

        Assert.Equal(0, (await h.VencerAsync()).ReservasLiberadas);
        await UnaAsyncSinNuevas(h, AlertaSeveridad.Advertencia);
        Assert.Equal(LocationEstado.Reservada, h.Estado("101A"));
        h.Avanzar(TimeSpan.FromMinutes(120));

        Assert.Equal(1, (await h.VencerAsync()).ReservasLiberadas);

        Assert.Equal((LocationEstado.Disponible, SolicitudEstado.Pendiente), (h.Estado("101A"), h.Leer(db => db.SolicitudesIngreso.Single().Estado)));
        Assert.Contains("101A", (await UnaAsyncSinNuevas(h, AlertaSeveridad.Info)).Detalle);
        Assert.Equal(1, h.K.Auditorias("hospitalizacion.reserva_vencida", s.Id));
        Assert.Equal(0, (await h.VencerAsync()).ReservasLiberadas);
        // La misma solicitud puede volver a reservar.
        await h.ReservarAsync(s.Id, "101A");
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.ReservaVencida));
    }

    private static Task<AlertaClinica> UnaAsyncSinNuevas(H h, AlertaSeveridad severidad)
    {
        var a = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.ReservaVencida));
        Assert.Equal(severidad, a.Severidad);
        return Task.FromResult(a);
    }

    [Fact]
    public async Task Renovar_la_reserva_vuelve_a_contar()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("8001");
        await h.ReservarAsync(s.Id, "101A");
        h.Avanzar(TimeSpan.FromMinutes(200));
        await h.VencerAsync();

        await h.Solicitudes.RenovarReservaAsync(s.Id, "Viene en ambulancia", H.Todo);
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.ReservaVencida));
        h.Avanzar(TimeSpan.FromMinutes(100));
        Assert.Equal((0, 0), ((await h.VencerAsync()).ReservasLiberadas, h.Alertas(HospitalizacionAlertaTipos.ReservaVencida).Count));
        h.Avanzar(TimeSpan.FromMinutes(141));
        Assert.Equal(1, (await h.VencerAsync()).ReservasLiberadas);
        await Assert.ThrowsAsync<InvalidOperationException>(() => h.Solicitudes.RenovarReservaAsync(s.Id, null, H.Todo));
    }

    [Fact]
    public async Task La_reserva_de_un_ingreso_programado_cuenta_desde_la_hora_programada()
    {
        var h = await H.CrearAsync();
        var p = h.K.Paciente("8001");
        var s = await h.Solicitudes.CrearAsync(h.Cmd(p.Id) with { ProgramadaPara = h.K.Clock.GetUtcNow().AddHours(20) }, H.Todo);
        await h.ReservarAsync(s.Id, "101A");

        h.Avanzar(TimeSpan.FromHours(21));
        Assert.Equal((0, 0), ((await h.VencerAsync()).ReservasLiberadas, h.Alertas(HospitalizacionAlertaTipos.ReservaVencida).Count));
        h.Avanzar(TimeSpan.FromHours(4));
        Assert.Equal(1, (await h.VencerAsync()).ReservasLiberadas);
    }

    // ---------- estancia ----------

    [Fact]
    public async Task La_estancia_prolongada_pasa_a_critica_con_un_aviso_nuevo()
    {
        var h = await H.CrearAsync();
        await h.IngresadoAsync("8001", "101A");
        h.Avanzar(TimeSpan.FromDays(10));
        var primera = await UnaAsync(h, HospitalizacionAlertaTipos.EstanciaProlongada, AlertaSeveridad.Advertencia);
        h.Avanzar(TimeSpan.FromDays(10));

        var critica = await UnaAsync(h, HospitalizacionAlertaTipos.EstanciaProlongada, AlertaSeveridad.Critica);

        Assert.NotEqual(primera.Id, critica.Id);
    }

    [Theory]
    [InlineData(false, AlertaSeveridad.Advertencia)]
    [InlineData(true, AlertaSeveridad.Critica)]
    public async Task Permiso_vencido_avisa_y_el_regreso_lo_cierra(bool fuga, AlertaSeveridad severidad)
    {
        var h = await H.CrearAsync(p => p.PermisoSalidaExigeConsentimiento = false);
        var ep = await h.IngresadoAsync("8001", "101A");
        h.Editar(db => db.HospitalizacionIngresos.Single().RiesgoFuga = fuga);
        var p = await h.Permisos.RegistrarSalidaAsync(new(ep, null, h.K.Clock.GetUtcNow().AddMinutes(1), "Diligencia", h.Medico, "ANA", "1", "Hija", null), H.Todo);
        h.Avanzar(TimeSpan.FromMinutes(2));

        await UnaAsync(h, HospitalizacionAlertaTipos.PermisoSalidaVencido, severidad);
        Assert.Equal(PermisoSalidaEstado.Vencido, h.Leer(db => db.PermisosSalida.Single().Estado));
        await h.Permisos.RegistrarRetornoAsync(new(p.Id), H.Todo);

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.PermisoSalidaVencido));
    }

    [Fact]
    public async Task Sin_evolucion_avisa_y_se_cierra_sola_al_escribirla()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8001", "101A");
        h.Avanzar(TimeSpan.FromHours(20));
        h.Historia(ep);
        h.Avanzar(TimeSpan.FromHours(23));
        await h.VencerAsync();
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.SinEvolucion24h));
        h.Avanzar(TimeSpan.FromHours(2));
        await UnaAsync(h, HospitalizacionAlertaTipos.SinEvolucion24h, AlertaSeveridad.Advertencia);
        Assert.True((await h.Servicio.GetAsync(ep, H.Todo))!.SinEvolucion);

        h.Historia(ep, "EVOLUCION", cerrada: false);
        await h.VencerAsync();

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.SinEvolucion24h));
    }

    [Fact]
    public async Task Interconsulta_sin_respuesta_avisa_y_responderla_la_cierra()
    {
        var h = await H.CrearAsync(p => p.InterconsultaPermiteRespuestaTexto = true);
        var ep = await h.IngresadoAsync("8001", "101A");
        var i = await h.Interconsultas.SolicitarAsync(new(ep, null, "Cardiologia", InterconsultaPrioridad.Urgente, "Dolor toracico", null, h.Medico), H.Todo);
        h.Avanzar(TimeSpan.FromMinutes(61));

        await UnaAsync(h, HospitalizacionAlertaTipos.InterconsultaSinRespuesta, AlertaSeveridad.Critica);
        Assert.Equal(1, (await h.Servicio.GetAsync(ep, H.Todo))!.InterconsultasVencidas);
        await h.Interconsultas.AceptarAsync(i.Id, h.Medico, H.Todo);
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.InterconsultaSinRespuesta));
        await h.Interconsultas.ResponderAsync(new(i.Id, null, null, "Sin isquemia"), H.Todo);

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.InterconsultaSinRespuesta));
    }

    [Fact]
    public async Task Plan_vencido_avisa_y_uno_nuevo_lo_cierra()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8001", "101A");
        var f = new FormDefinition { TenantId = h.K.Tenant.TenantId!.Value, Codigo = "P", Nombre = "Plan", Tipo = HospitalizacionFormatos.PlanCuidado, SchemaJson = """{"children":[]}""" };
        h.Editar(db => db.FormDefinitions.Add(f));
        await h.Planes.RegistrarAsync(new(ep, f.Id, "{}", null, h.Enfermera), H.Todo);
        h.Avanzar(TimeSpan.FromHours(49));

        await UnaAsync(h, HospitalizacionAlertaTipos.PlanCuidadoVencido, AlertaSeveridad.Advertencia);
        await h.Planes.RegistrarAsync(new(ep, f.Id, "{}", null, h.Enfermera), H.Todo);

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.PlanCuidadoVencido));
    }

    [Fact]
    public async Task Traslado_sin_recibir_le_avisa_a_la_unidad_destino()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8001", "101A");
        await h.Estancia.TrasladarAsync(new(ep, h.Camas["102A"], UbicacionMotivo.CambioCama, "Cambio de cama"), H.Todo);
        h.Avanzar(TimeSpan.FromMinutes(61));

        await UnaAsync(h, HospitalizacionAlertaTipos.TrasladoSinRecibir, AlertaSeveridad.Advertencia);
        await h.Estancia.ConfirmarRecepcionAsync(new(ep), H.Todo);

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.TrasladoSinRecibir));
    }

    [Fact]
    public async Task Autorizacion_por_vencer_se_cierra_al_cambiar_la_fecha()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8001", "101A");
        void Vence(int horas) => h.Editar(db => db.HospitalizacionIngresos.Single(i => i.EpisodioId == ep).AutorizacionVenceEn = h.K.Clock.GetUtcNow().AddHours(horas));
        Vence(20);
        await UnaAsync(h, HospitalizacionAlertaTipos.AutorizacionVencida, AlertaSeveridad.Info);

        Vence(200);
        await h.VencerAsync();

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.AutorizacionVencida));
    }

    [Fact]
    public async Task Pasar_del_maximo_de_contingencia_es_critico()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("8001");
        await h.ReservarAsync(s.Id, "CT1", contingencia: true);
        await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id), H.Todo);
        h.CambiarPolitica(p => p.MaxContingenciaPorUnidad = 0);

        await h.VencerAsync();

        var alertas = h.Alertas(HospitalizacionAlertaTipos.ContingenciaActiva);
        Assert.Equal((2, 1), (alertas.Count, alertas.Count(a => a.Severidad == AlertaSeveridad.Critica && a.EpisodioId == null)));
        h.CambiarPolitica(p => p.MaxContingenciaPorUnidad = 2);
        await h.VencerAsync();
        Assert.NotNull(Assert.Single(h.Alertas(HospitalizacionAlertaTipos.ContingenciaActiva)).EpisodioId);
    }

    [Fact]
    public async Task Una_alerta_sin_acuse_se_escala_al_rol_de_la_politica()
    {
        var rol = Guid.NewGuid();
        // Sin conteo por turno: su aviso pendiente tambien se escalaria y aqui se cuenta solo el de la solicitud.
        var h = await H.CrearAsync(p => (p.EscalarAlertaARolId, p.ConteoFisicoPorTurno) = (rol, false));
        h.Editar(db => db.Roles.Add(new Rol { Id = rol, TenantId = h.K.Tenant.TenantId!.Value, Nombre = "Coordinacion", Activo = true }));
        await h.PedirAsync("8001");
        h.Avanzar(TimeSpan.FromMinutes(121));
        Assert.Equal(0, (await h.VencerAsync()).Escaladas);
        h.Avanzar(TimeSpan.FromMinutes(16));

        Assert.Equal(1, (await h.VencerAsync()).Escaladas);

        Assert.Equal("Coordinacion", Assert.Single(h.Alertas(HospitalizacionAlertaTipos.SolicitudSinCama)).EscaladaA);
        Assert.Equal(0, (await h.VencerAsync()).Escaladas);
    }

    // ---------- worker ----------

    private sealed class TenantAmbiente : ITenantContext
    {
        public Guid? TenantId => TenantAmbient.TenantId;
        public Guid? UserId => TenantAmbient.UserId;
        public Guid? SucursalId => TenantAmbient.SucursalId;
    }

    private sealed class ProcesadorFalso(Guid tenantMalo, List<Guid> procesados) : IHospitalizacionVencimientosService
    {
        public Task<IReadOnlyList<Guid>> ListarUnidadesAsync(bool incluirSedesPiloto = false, CancellationToken ct = default) => TenantAmbient.TenantId == tenantMalo
            ? throw new InvalidOperationException("falla simulada") : Task.FromResult<IReadOnlyList<Guid>>([TenantAmbient.TenantId!.Value]);

        public Task<HospitalizacionVencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default)
        {
            lock (procesados) procesados.Add(TenantAmbient.TenantId!.Value);
            return Task.FromResult(new HospitalizacionVencimientosResultado(0, 0, 0, 0, 60));
        }
    }

    [Fact]
    public async Task Worker_una_empresa_con_error_no_detiene_a_las_demas_respeta_el_intervalo_y_esta_apagado_por_defecto()
    {
        var (nombre, raiz) = (Guid.NewGuid().ToString(), new InMemoryDatabaseRoot());
        Guid malo = Guid.NewGuid(), bueno = Guid.NewGuid();
        foreach (var t in new[] { malo, bueno })
        {
            using var seed = new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(nombre, raiz).Options, new Kit.KitTenant { TenantId = t });
            seed.Locations.Add(new Location { TenantId = t, Nombre = "U", Nivel = LocationNivel.Unidad, Servicio = LocationServicio.Hospitalizacion, Activo = true });
            await seed.SaveChangesAsync();
        }
        var procesados = new List<Guid>();
        var services = new ServiceCollection();
        services.AddScoped<ITenantContext, TenantAmbiente>();
        services.AddDbContext<VisalDbContext>(o => o.UseInMemoryDatabase(nombre, raiz).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddScoped<IHospitalizacionVencimientosService>(_ => new ProcesadorFalso(malo, procesados));
        using var sp = services.BuildServiceProvider();
        var reloj = new Kit.KitClock(Kit.Ahora);
        HospitalizacionVencimientosWorker Worker(bool modulo, params (string, string?)[] claves) => new(sp.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(claves.ToDictionary(c => c.Item1, c => c.Item2)).Build(), reloj,
            NullLogger<HospitalizacionVencimientosWorker>.Instance, new HospitalizacionFeature(modulo));

        using var worker = Worker(true);
        Assert.Equal(1, await worker.EjecutarCicloAsync(CancellationToken.None));
        Assert.Equal(0, await worker.EjecutarCicloAsync(CancellationToken.None));
        reloj.Now += TimeSpan.FromSeconds(61);
        Assert.Equal(1, await worker.EjecutarCicloAsync(CancellationToken.None));
        Assert.Equal([bueno, bueno], procesados);

        // Sin la clave, o con el modulo apagado aunque la clave este, arranca y termina sin hacer nada.
        foreach (var w in new[] { Worker(true), Worker(false, (HospitalizacionVencimientosWorker.ClaveHabilitado, "true")) })
            using (w)
            {
                await w.StartAsync(CancellationToken.None);
                await w.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(2, procesados.Count);
            }
    }
}
