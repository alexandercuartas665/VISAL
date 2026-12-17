using System.Security.Claims;
using Visal.Application.Hospitalizacion;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 3: recepcion del paciente, lista, mapa de camas y permisos.</summary>
public sealed class HospitalizacionServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static async Task<(H Kit, Guid Episodio)> IngresadoAsync(string cama = "101A", Action<HospitalizacionPolicy>? politica = null)
    {
        var h = await H.CrearAsync(politica);
        var s = await h.PedirAsync("3001");
        return (h, await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, cama), H.Todo));
    }

    [Fact]
    public async Task Recibir_exige_brazalete_y_plan_segun_la_politica()
    {
        var (h, ep) = await IngresadoAsync(politica: p => p.ExigirPlanCuidadoParaRecibir = true);
        var cmd = new RecibirCmd(ep, h.Enfermera);

        Assert.Equal("Para recibir al paciente falta verificar el brazalete y registrar el plan de cuidados de ingreso.", await ErrorAsync(() => h.Servicio.RecibirAsync(cmd, H.Todo)));
        var v = await h.Servicio.VerificarBrazaleteAsync(ep, H.Todo);
        h.Avanzar(TimeSpan.FromMinutes(5));
        // Repetirlo no cambia quien ni cuando.
        Assert.Equal(v.Ingreso!.BrazaleteVerificadoEn, (await h.Servicio.VerificarBrazaleteAsync(ep, H.Todo)).Ingreso!.BrazaleteVerificadoEn);
        Assert.Contains("falta registrar el plan", await ErrorAsync(() => h.Servicio.RecibirAsync(cmd, H.Todo)));
        h.Editar(db => db.PlanesCuidadoEnfermeria.Add(new PlanCuidadoEnfermeria
        {
            TenantId = h.K.Tenant.TenantId!.Value, EpisodioId = ep, FormDefinitionId = Guid.NewGuid(), Secuencia = 1, ProfesionalId = h.Enfermera,
            OcurridoEn = h.K.Clock.GetUtcNow(), Estado = PlanCuidadoEstado.Cerrado,
        }));

        var r = await h.Servicio.RecibirAsync(cmd, H.Todo);

        Assert.Equal((EpisodioEstado.InProgress, "ENFERMERA JEFE", true), (r.Episodio.Estado, r.EnfermeraJefeNombre, r.TienePlanVigente));
        Assert.Equal(1, h.K.Auditorias("hospitalizacion.recibir", ep));
        Assert.Contains("ya fue recibido", await ErrorAsync(() => h.Servicio.RecibirAsync(cmd, H.Todo)));
    }

    [Fact]
    public async Task Los_datos_del_ingreso_se_cambian_sin_dejar_datos_personales_en_la_auditoria()
    {
        var (h, ep) = await IngresadoAsync();
        var cmd = new ActualizarDatosIngresoCmd(ep, "MARIA LOPEZ", "Hija", "3001234567", true, true, "AUT-9", 5, null, "Duerme con luz");

        Assert.Contains("acompanante", await ErrorAsync(() => h.Servicio.ActualizarDatosIngresoAsync(cmd with { AcompananteTelefono = null }, H.Todo)));
        Assert.Contains("no puede ver estos datos", await ErrorAsync(() => h.Servicio.ActualizarDatosIngresoAsync(cmd, H.Todo with { VerNombre = false })));
        var r = await h.Servicio.ActualizarDatosIngresoAsync(cmd, H.Todo);

        Assert.Equal(("MARIA LOPEZ", true, 5), (r.Ingreso!.AcompananteNombre, r.Ingreso.RiesgoFuga, r.Ingreso.DiasAutorizados));
        var fila = Assert.Single(h.Leer(db => db.SuperAdminAuditLogs.Where(a => a.ActionName == "hospitalizacion.datos_ingreso").ToList()));
        Assert.DoesNotContain("MARIA", fila.NewValue);
        Assert.DoesNotContain("3001234567", fila.NewValue);
    }

    [Fact]
    public async Task Los_dias_de_estancia_cuentan_noches_de_Colombia_desde_la_llegada_a_la_cama()
    {
        var h = await H.CrearAsync(p => { p.EstanciaProlongadaDias = 2; });
        var s = await h.PedirAsync("3002");
        // 15:00 UTC son las 10:00 en Colombia. La espera de un dia por la cama no cuenta.
        h.Avanzar(TimeSpan.FromDays(1));
        var ep = await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), H.Todo);

        h.Avanzar(TimeSpan.FromHours(13));   // 23:00 en Colombia, 04:00 UTC del dia siguiente
        Assert.Equal(0, (await h.Servicio.GetAsync(ep, H.Todo))!.DiasEstancia);
        h.Avanzar(TimeSpan.FromHours(2));
        Assert.Equal((1, false), ((await h.Servicio.GetAsync(ep, H.Todo))!.DiasEstancia, (await h.Servicio.GetAsync(ep, H.Todo))!.EstanciaProlongada));
        h.Avanzar(TimeSpan.FromDays(1));
        Assert.True((await h.Servicio.GetAsync(ep, H.Todo))!.EstanciaProlongada);
    }

    [Fact]
    public async Task La_lista_filtra_pagina_y_no_busca_por_nombre_sin_permiso()
    {
        var h = await H.CrearAsync();
        foreach (var doc in new[] { "3010", "3011", "3012" }) await h.PedirAsync(doc);
        var baja = await h.PedirAsync("3013");
        await h.Solicitudes.CancelarAsync(baja.Id, "Ya no se requiere", H.Todo);
        var f = new HospitalizacionFiltro(h.Suc.Id, Tamano: 2);

        var p1 = await h.Servicio.ListarAsync(f, H.Todo);
        Assert.Equal((3L, 2), (p1.Total, p1.Items.Count));
        Assert.Single((await h.Servicio.ListarAsync(f with { Pagina = 2 }, H.Todo)).Items);
        Assert.Equal(4, (await h.Servicio.ListarAsync(f with { SoloAbiertos = false }, H.Todo)).Total);
        Assert.Equal(1, (await h.Servicio.ListarAsync(f with { Texto = "3011" }, H.Todo)).Total);
        Assert.Equal(0, (await h.Servicio.ListarAsync(f with { Texto = "PACIENTE 3011" }, H.Todo with { VerNombre = false })).Total);
        Assert.Contains("permiso hospitalizacion", await ErrorAsync(() => h.Servicio.ListarAsync(f, H.Todo with { Ver = false })));
    }

    [Fact]
    public async Task El_mapa_muestra_ocupante_reserva_y_contadores()
    {
        var (h, ep) = await IngresadoAsync();
        var reservada = await h.PedirAsync("3020");
        await h.ReservarAsync(reservada.Id, "102A");
        await h.PedirAsync("3021");
        h.Editar(db => { db.Locations.Single(l => l.Codigo == "102B").Estado = LocationEstado.Mantenimiento; });

        var m = await h.Tablero.GetMapaAsync(h.Unidad, H.Todo);

        var camas = m.Habitaciones.SelectMany(x => x.Camas).ToDictionary(c => c.Cama.Codigo!);
        Assert.Equal(["101", "102", "103", null], m.Habitaciones.Select(x => x.Habitacion?.Nombre));
        Assert.Equal((ep, false), (camas["101A"].Ocupante!.Episodio.Id, camas["101A"].Ocupante!.CamaEsReserva));
        Assert.Equal(reservada.Id, camas["102A"].Reserva!.Id);
        Assert.True(camas["103"].TieneMonitor);
        Assert.Equal("3021", Assert.Single(m.SolicitudesPendientes).PacienteDocumento!.Split(' ')[1]);
        // 5 camas de planta menos la de mantenimiento; la camilla de contingencia no es capacidad.
        Assert.Equal((4, 1, 1, 1, 25m), (m.Contadores.CapacidadActiva, m.Contadores.Ocupadas, m.Contadores.Reservadas, m.Contadores.Mantenimiento, m.Contadores.OcupacionPct));

        Assert.Equal(2, m.Contadores.Disponibles);
        var r = Assert.Single(await h.Tablero.GetResumenSedeAsync(h.Suc.Id));
        Assert.Equal((1, 4, 2, 1), (r.Ocupadas, r.CapacidadActiva, r.Disponibles, r.SolicitudesPendientes));
        Assert.Equal("P3", (await h.Tablero.GetMapaAsync(h.Unidad, H.Todo with { VerNombre = false })).Habitaciones[0].Camas[0].Ocupante!.PacienteNombre);
    }

    [Fact]
    public async Task Al_identificar_a_un_NN_la_solicitud_pasa_al_paciente_real()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("3030");
        var real = h.K.Paciente("3031");
        h.Editar(db => db.Pacientes.Single(p => p.Id == real.Id).Sexo = "MASCULINO");

        using (var db = h.K.Nuevo())
        {
            await new SolicitudIngresoReconciliacion().OnPacienteReconciliadoAsync(db, s.EpisodioId, s.PacienteId, real.Id, CancellationToken.None);
            await db.SaveChangesAsync();
        }

        var fila = h.Leer(db => db.SolicitudesIngreso.Single(x => x.Id == s.Id));
        Assert.Equal((real.Id, "MASCULINO"), (fila.PacienteId, fila.SexoPaciente));
    }

    [Theory]
    [InlineData(AccesoClinicoResultado.Permitido, 1)]
    [InlineData(AccesoClinicoResultado.RequiereAccesoEmergencia, 0)]
    [InlineData(AccesoClinicoResultado.Denegado, 0)]
    public async Task Abrir_la_ficha_pasa_por_el_control_de_acceso_y_solo_registra_la_lectura_permitida(AccesoClinicoResultado resultado, int lecturas)
    {
        var (h, ep) = await IngresadoAsync();
        var paciente = h.K.Episodio(ep).PacienteId;
        var guard = new GuardFijo(new AccesoClinicoDecision(resultado, false, null, "mensaje"));
        var auditor = new AuditorEspia();
        var svc = new HospitalizacionAccesoClinicoService(h.K.Factory, h.K.Tenant, guard, auditor);

        var r = await svc.AbrirEpisodioAsync(ep);

        Assert.Equal((resultado, "mensaje", paciente), (r.Resultado, r.Mensaje, r.PacienteId));
        Assert.Equal((paciente, ObjetoClinicoTipo.Episodio), Assert.Single(guard.Llamadas));
        Assert.Equal(lecturas, auditor.Lecturas.Count);
        Assert.All(auditor.Lecturas, l => Assert.Equal((paciente, (Guid?)ep, HospitalizacionAccesoClinicoService.Pantalla), (l.PacienteId, l.EpisodioId, l.Pantalla)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.AbrirEpisodioAsync(Guid.NewGuid()));
        Assert.Single(guard.Llamadas);
    }

    private sealed class GuardFijo(AccesoClinicoDecision decision) : IClinicalAccessGuard
    {
        public List<(Guid Paciente, ObjetoClinicoTipo Objeto)> Llamadas { get; } = [];
        public Task<AccesoClinicoDecision> EvaluarAsync(Guid usuarioId, Guid pacienteId, ObjetoClinicoTipo objetoTipo, CancellationToken ct = default)
        {
            Llamadas.Add((pacienteId, objetoTipo));
            return Task.FromResult(decision);
        }
    }

    private sealed class AuditorEspia : IClinicalReadAuditor
    {
        public List<LecturaClinicaCmd> Lecturas { get; } = [];
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) { Lecturas.Add(cmd); return Task.CompletedTask; }
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public void Los_permisos_salen_de_los_claims_y_sin_ellos_no_hay_acceso()
    {
        static HospitalizacionPermisos Con(string perms) => HospitalizacionPermisos.Desde(new ClaimsPrincipal(new ClaimsIdentity([new Claim("perms", perms)], "x")));

        Assert.Equal(new HospitalizacionPermisos(false, false, false), HospitalizacionPermisos.Desde(new ClaimsPrincipal(new ClaimsIdentity())));
        var camas = Con("hospitalizacion,hospitalizacion.solicitar,hospitalizacion.asignar_cama,ubicaciones.operar");
        Assert.True(camas is { Ver: true, Solicitar: true, AsignarCama: true, OperarUbicaciones: true, Ingresar: false, VerNombre: false, AtenderUrgencias: false });
        Assert.True(Con("historias").VerNombre);
        Assert.True(Con("hospitalizacion.ingresar") is { VerNombre: true, Ingresar: true, Ver: false });
        Assert.True(Con("urgencias.atender").AtenderUrgencias);
    }
}
