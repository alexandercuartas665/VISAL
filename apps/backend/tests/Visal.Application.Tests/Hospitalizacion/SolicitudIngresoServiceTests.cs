using Visal.Application.Episodios;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 3 (doc 5 y plan de olas): solicitudes de ingreso, reserva de cama e ingreso.</summary>
public sealed class SolicitudIngresoServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    // ---------- crear ----------

    [Fact]
    public async Task Crear_abre_el_episodio_HOS_en_Planned_y_no_admite_una_segunda_solicitud()
    {
        var h = await H.CrearAsync();
        var p = h.K.Paciente("2001");

        var s = await h.Solicitudes.CrearAsync(h.Cmd(p.Id), H.Todo);

        Assert.Matches(@"^HOS-SCL-\d{4}-\d{5}$", s.EpisodioNumero);
        Assert.Equal(SolicitudEstado.Pendiente, s.Estado);
        var e = h.K.Episodio(s.EpisodioId);
        Assert.Equal((EpisodioEstado.Planned, EpisodioTipo.Hospitalizacion, EpisodioTipoIngreso.Planeado), (e.Estado, e.Tipo, e.TipoIngreso));
        Assert.Equal(1, h.K.Auditorias("hospitalizacion.solicitar", s.Id));
        Assert.Contains("Ya existe una solicitud", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(p.Id), H.Todo)));
    }

    [Fact]
    public async Task Crear_valida_el_origen_la_prioridad_y_la_unidad()
    {
        var h = await H.CrearAsync();
        var p = h.K.Paciente("2002").Id;
        var (urgencias, _) = await h.K.UnidadAsync(h.Suc, "URG2");

        Assert.Contains("institucion que remite", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(p, SolicitudOrigen.Referencia), H.Todo)));
        Assert.Contains("episodio de origen", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(p, SolicitudOrigen.Urgencias), H.Todo)));
        Assert.Contains("inmediata", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(p, prioridad: SolicitudPrioridad.Inmediata), H.Todo)));
        Assert.Contains("no es de hospitalizacion", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(p) with { UnidadSolicitadaId = urgencias }, H.Todo)));
        Assert.Contains("futura", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(p) with { SolicitadaEn = h.K.Clock.GetUtcNow().AddHours(1) }, H.Todo)));
        Assert.Contains("ingreso programado", await ErrorAsync(() => h.Solicitudes.CrearAsync(
            h.Cmd(p, SolicitudOrigen.Referencia, referencia: "R-1") with { ProgramadaPara = h.K.Clock.GetUtcNow() }, H.Todo)));
        Assert.Contains("anterior a hoy", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(p) with { ProgramadaPara = h.K.Clock.GetUtcNow().AddDays(-1) }, H.Todo)));
        Assert.Empty(h.Leer(db => db.SolicitudesIngreso.ToList()));
    }

    [Fact]
    public async Task Desde_urgencias_exige_atencion_iniciada_mismo_paciente_y_permiso_de_atender()
    {
        var h = await H.CrearAsync();
        var (ep, _) = await h.EnAtencionUrgenciasAsync();
        var cmd = h.Cmd(h.K.Episodio(ep).PacienteId, SolicitudOrigen.Urgencias, ep);

        Assert.Contains("urgencias.atender", await ErrorAsync(() => h.Solicitudes.CrearAsync(cmd, H.Todo with { AtenderUrgencias = false })));
        Assert.Contains("otro paciente", await ErrorAsync(() => h.Solicitudes.CrearAsync(cmd with { PacienteId = h.K.Paciente("2003").Id }, H.Todo)));
        h.Editar(db => db.Episodios.Single(e => e.Id == ep).Estado = EpisodioEstado.Triaged);
        Assert.Contains("iniciado la atencion", await ErrorAsync(() => h.Solicitudes.CrearAsync(cmd, H.Todo)));
        h.Editar(db => db.Episodios.Single(e => e.Id == ep).Estado = EpisodioEstado.InProgress);

        var s = await h.Solicitudes.CrearAsync(cmd, H.Todo);

        Assert.Equal(ep, h.K.Episodio(s.EpisodioId).EpisodioPadreId);
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
        Assert.True(s.OrigenAbierto);
        Assert.Equal(s.SolicitadaEn, (await h.K.Urgencias.GetAsync(ep))!.EsperaCama!.Desde);
    }

    [Fact]
    public async Task Adopta_el_episodio_HOS_que_no_tenia_solicitud()
    {
        var h = await H.CrearAsync();
        var p = h.K.Paciente("2004").Id;
        var suelto = await h.K.Episodios.AbrirAsync(new AbrirEpisodioCmd(p, EpisodioTipo.Hospitalizacion, h.Suc.Id, EpisodioEstado.Planned, EpisodioPrioridad.Electivo,
            null, EpisodioTipoIngreso.Planeado, null, null, false, null, null, null));
        Assert.Equal(suelto.Id, Assert.Single(await h.Solicitudes.ListarHuerfanosAsync(new HuerfanosFiltro(h.Suc.Id), H.Todo)).Id);

        var s = await h.Solicitudes.CrearAsync(h.Cmd(p), H.Todo);

        Assert.Equal(suelto.Id, s.EpisodioId);
        Assert.Empty(await h.Solicitudes.ListarHuerfanosAsync(new HuerfanosFiltro(h.Suc.Id), H.Todo));
    }

    [Fact]
    public async Task Requisitos_y_prioridad_se_cambian_con_nota_y_solo_en_pendiente()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("2005");
        var cmd = new ActualizarRequisitosCmd(s.Id, "Cirugia", null, LocationAislamiento.Contacto, true, "Cultivo positivo");

        Assert.Contains("minimo 5", await ErrorAsync(() => h.Solicitudes.ActualizarRequisitosAsync(cmd with { Nota = "x" }, H.Todo)));
        var r = await h.Solicitudes.ActualizarRequisitosAsync(cmd, H.Todo);
        Assert.Equal(("Cirugia", LocationAislamiento.Contacto, true), (r.ServicioSolicitado, r.AislamientoRequerido!.Value, r.RequiereMonitoreo));
        Assert.Equal(1, h.K.Auditorias("hospitalizacion.solicitud_requisitos", s.Id));

        var pri = await h.Solicitudes.CambiarPrioridadAsync(s.Id, SolicitudPrioridad.Prioritaria, "Empeora la disnea", H.Todo);
        Assert.Equal(SolicitudPrioridad.Prioritaria, pri.Prioridad);
        Assert.Equal(EpisodioPrioridad.Urgente, h.K.Episodio(s.EpisodioId).Prioridad);

        await h.ReservarAsync(s.Id, "103");
        Assert.Equal(SolicitudIngresoService.MsgSoloPendiente, await ErrorAsync(() => h.Solicitudes.ActualizarRequisitosAsync(cmd, H.Todo)));
    }

    // ---------- proponer y reservar ----------

    [Fact]
    public async Task Propone_primero_las_compatibles_y_explica_las_demas()
    {
        var h = await H.CrearAsync(p => p.PermitirContingencia = false);
        var s = await h.PedirAsync("2010", monitoreo: true);

        var camas = await h.Solicitudes.ProponerCamasAsync(s.Id, null, H.Todo);

        Assert.Equal("103", camas[0].Cama.Codigo);
        Assert.Equal("103", Assert.Single(camas, c => c.Compatible).Cama.Codigo);
        Assert.Contains("no tiene monitor", string.Join(" ", camas.First(c => c.Cama.Codigo == "101A").Motivos));
        Assert.Contains("contingencia", string.Join(" ", camas.First(c => c.Cama.Codigo == "CT1").Motivos));
        Assert.Contains("no es compatible", await ErrorAsync(() => h.ReservarAsync(s.Id, "101A")));
        Assert.Equal(LocationEstado.Disponible, h.Estado("101A"));
    }

    [Fact]
    public async Task Reservar_aislado_bloquea_la_vecina_sin_permiso_de_ubicaciones_y_liberar_la_devuelve()
    {
        var h = await H.CrearAsync();
        h.Editar(db => db.Locations.Where(l => l.Codigo == "101A").ToList().ForEach(l => l.AislamientoTipo = LocationAislamiento.Contacto));
        var s = await h.PedirAsync("2011", LocationAislamiento.Contacto);
        var soloCamas = new HospitalizacionPermisos(false, false, false, Ver: true, AsignarCama: true);

        var r = await h.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(s.Id, h.Camas["101A"]), soloCamas);

        Assert.Equal((SolicitudEstado.CamaAsignada, "101A"), (r.Estado, r.CamaAsignadaCodigo));
        Assert.Equal((LocationEstado.Reservada, LocationEstado.Bloqueada, LocationEstado.Disponible), (h.Estado("101A"), h.Estado("101B"), h.Estado("102A")));
        Assert.Equal(1, h.K.Auditorias("location.bloquear", h.Camas["101B"]));

        var libre = await h.Solicitudes.LiberarReservaAsync(s.Id, "La familia pide esperar", H.Todo);
        Assert.Equal((SolicitudEstado.Pendiente, (Guid?)null), (libre.Estado, libre.CamaAsignadaId));
        Assert.Equal((LocationEstado.Disponible, LocationEstado.Disponible), (h.Estado("101A"), h.Estado("101B")));
    }

    [Fact]
    public async Task Una_vecina_reservada_para_un_aislado_o_de_otro_sexo_cuenta_como_ocupada()
    {
        var h = await H.CrearAsync(p => p.AislamientoBloqueaHermanas = false);
        h.Editar(db => db.Locations.Where(l => l.Codigo == "101A").ToList().ForEach(l => l.AislamientoTipo = LocationAislamiento.Gotas));
        await h.ReservarAsync((await h.PedirAsync("2012", LocationAislamiento.Gotas)).Id, "101A");
        var sinAislamiento = await h.PedirAsync("2013");

        Assert.Contains("otra condicion de aislamiento", await ErrorAsync(() => h.ReservarAsync(sinAislamiento.Id, "101B")));
        await h.ReservarAsync(sinAislamiento.Id, "102A");
    }

    [Fact]
    public async Task La_contingencia_pide_confirmacion_y_respeta_el_maximo_de_la_unidad()
    {
        var h = await H.CrearAsync(p => p.MaxContingenciaPorUnidad = 1);
        var otra = (await h.K.Locations.GuardarAsync(new GuardarLocationCmd(null, h.Unidad, LocationNivel.Cama, "Camilla 2", "CT2", null, null, null, null, null, true, 9))).Id;
        h.Camas["CT2"] = otra;
        var a = await h.PedirAsync("2014");
        var b = await h.PedirAsync("2015");

        Assert.Equal(SolicitudIngresoService.MsgContingenciaSinConfirmar, await ErrorAsync(() => h.ReservarAsync(a.Id, "CT1")));
        await h.ReservarAsync(a.Id, "CT1", contingencia: true);
        Assert.Equal(1, h.K.Auditorias("hospitalizacion.contingencia_forzada", a.Id));
        var k = (await h.Tablero.GetMapaAsync(h.Unidad, H.Todo)).Contadores;
        Assert.Equal((1, 1), (k.ContingenciaEnUso, k.ContingenciaMax));
        Assert.Contains("maximo de espacios de contingencia", await ErrorAsync(() => h.ReservarAsync(b.Id, "CT2", contingencia: true)));
        Assert.Equal(SolicitudIngresoService.MsgContingenciaSinReserva, await ErrorAsync(async () =>
        {
            await h.Solicitudes.LiberarReservaAsync(a.Id, "Se libera para probar", H.Todo);
            await h.Solicitudes.IngresarAsync(h.CmdIngreso(a.Id, "CT1"), H.Todo);
        }));
    }

    // ---------- ingresar ----------

    [Fact]
    public async Task Ingresar_desde_urgencias_ocupa_la_cama_crea_el_ingreso_y_cierra_urgencias()
    {
        var h = await H.CrearAsync();
        var (ep, box, s) = await h.DesdeUrgenciasAsync();
        await h.ReservarAsync(s.Id, "101A");
        h.Avanzar(TimeSpan.FromMinutes(40));

        var hos = await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id) with { EnfermeraJefeProfesionalId = h.Enfermera }, H.Todo);

        Assert.Equal(EpisodioEstado.Arrived, h.K.Episodio(hos).Estado);
        Assert.Equal(LocationEstado.Ocupada, h.Estado("101A"));
        var urg = h.K.Episodio(ep);
        Assert.Equal((EpisodioEstado.Finished, EpisodioTipoEgreso.Hospitalizacion, s.EpisodioNumero), (urg.Estado, urg.TipoEgreso!.Value, urg.DestinoEgreso));
        Assert.Equal(LocationEstado.Limpieza, h.K.Location(box).Estado);
        var dto = (await h.Servicio.GetAsync(hos, H.Todo))!;
        Assert.Equal(("MEDICO TRATANTE", "ENFERMERA JEFE", "101A", "101", "Piso 1"),
            (dto.MedicoTratanteNombre, dto.EnfermeraJefeNombre, dto.CamaCodigo, dto.HabitacionNombre, dto.UnidadNombre));
        Assert.Equal((urg.Numero, EpisodioTipo.Urgencias), (dto.EpisodioPadreNumero, dto.EpisodioPadreTipo));
        Assert.Equal((h.K.Clock.GetUtcNow(), 0), (dto.IngresadaEn, dto.DiasEstancia));
        Assert.Equal(SolicitudEstado.Ingresada, dto.SolicitudEstado);
        Assert.Contains("ya esta en estado Ingresada", await ErrorAsync(() => h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id), H.Todo)));
    }

    [Fact]
    public async Task Un_codigo_activo_en_urgencias_impide_el_ingreso_y_se_ve_antes()
    {
        var h = await H.CrearAsync();
        var (ep, _, s) = await h.DesdeUrgenciasAsync();
        h.Editar(db => db.CodigosActivacion.Add(new CodigoActivacion
        {
            TenantId = h.K.Tenant.TenantId!.Value, EpisodioId = ep, UnidadLocationId = Guid.NewGuid(), Modulo = AlertaModulo.Urgencias, Tipo = "Ictus", ActivadoEn = h.K.Clock.GetUtcNow(), ActivadoPorUsuarioId = h.K.Tenant.UserId!.Value,
        }));

        Assert.Equal(["Ictus"], (await h.Solicitudes.GetAsync(s.Id, H.Todo))!.CodigosOrigenActivos);
        Assert.Contains("codigos activos", await ErrorAsync(() => h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), H.Todo)));
    }

    [Fact]
    public async Task Ingreso_directo_aislado_deja_la_cama_en_aislamiento_y_la_vecina_debiendo_limpieza()
    {
        var h = await H.CrearAsync();
        h.Editar(db => db.Locations.Where(l => l.Codigo == "102A").ToList().ForEach(l => l.AislamientoTipo = LocationAislamiento.Contacto));
        var s = await h.PedirAsync("2021");

        await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "102A", LocationAislamiento.Contacto) with { AislamientoMotivo = "KPC" }, H.Todo);

        Assert.Equal((LocationEstado.Aislamiento, LocationEstado.Bloqueada), (h.Estado("102A"), h.Estado("102B")));
        Assert.True(Assert.Single(h.Leer(db => db.LocationBloqueos.Where(b => b.Hasta == null).ToList())).RequiereLimpieza);
    }

    [Fact]
    public async Task Ingresar_en_otra_cama_suelta_la_reservada()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("2022");
        await h.ReservarAsync(s.Id, "101A");

        await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "102B"), H.Todo);

        Assert.Equal((LocationEstado.Disponible, LocationEstado.Ocupada), (h.Estado("101A"), h.Estado("102B")));
        Assert.Equal(h.Camas["102B"], (await h.Solicitudes.GetAsync(s.Id, H.Todo))!.CamaAsignadaId);
    }

    [Fact]
    public async Task Ingresar_exige_sede_habilitada_acompanante_si_hay_riesgo_y_motivo_si_se_registra_tarde()
    {
        // La marca de migracion no reemplaza la habilitacion de la sede.
        var h = await H.CrearAsync(p => (p.HabilitadoProduccion, p.PermitirIngresoDirectoSinSolicitud) = (false, true));
        var s = await h.PedirAsync("2023");

        Assert.Equal(SolicitudIngresoService.MsgSedeNoHabilitada, await ErrorAsync(() => h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), H.Todo)));
        Assert.Contains("acompanante", await ErrorAsync(() => h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A") with { RiesgoFuga = true }, H.Todo)));
        Assert.Contains("otra hora", await ErrorAsync(() => h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A") with { LlegadaEn = h.K.Clock.GetUtcNow() }, H.Todo)));

        var tarde = await H.CrearAsync();
        var t = await tarde.PedirAsync("2024");
        tarde.Avanzar(TimeSpan.FromHours(3));
        var llego = tarde.K.Clock.GetUtcNow().AddHours(-2);
        var hos = await tarde.Solicitudes.IngresarAsync(tarde.CmdIngreso(t.Id, "101A") with { LlegadaEn = llego, LlegadaMotivo = "Sin sistema en el piso" }, H.Todo);
        Assert.Equal(llego, (await tarde.Servicio.GetAsync(hos, H.Todo))!.IngresadaEn);
    }

    // ---------- cerrar sin ingreso ----------

    [Fact]
    public async Task Rechazar_o_cancelar_devuelve_la_cama_y_avisa_a_urgencias_que_puede_volver_a_pedir()
    {
        var h = await H.CrearAsync();
        var (ep, _, s) = await h.DesdeUrgenciasAsync();
        await h.ReservarAsync(s.Id, "101A");

        Assert.Contains("libera primero la reserva", await ErrorAsync(() => h.Solicitudes.RechazarAsync(s.Id, "Sin especialista", H.Todo)));
        var c = await h.Solicitudes.CancelarAsync(s.Id, "Mejora en observacion", H.Todo);

        Assert.Equal((SolicitudEstado.Cancelada, LocationEstado.Disponible), (c.Estado, h.Estado("101A")));
        Assert.Equal(EpisodioEstado.Cancelled, h.K.Episodio(s.EpisodioId).Estado);
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
        Assert.Null((await h.K.Urgencias.GetAsync(ep))!.EsperaCama);
        AlertaClinica Alerta() => Assert.Single(h.Leer(db => db.AlertasClinicas.Where(a => a.Tipo == UrgenciasAlertaTipos.IngresoDevuelto).ToList()));
        Assert.Equal((ep, AlertaEstado.Abierta), (Alerta().EpisodioId!.Value, Alerta().Estado));

        var nueva = await h.Solicitudes.CrearAsync(h.Cmd(h.K.Episodio(ep).PacienteId, SolicitudOrigen.Urgencias, ep), H.Todo);
        Assert.NotEqual(s.EpisodioId, nueva.EpisodioId);
        Assert.Equal(AlertaEstado.Cerrada, Alerta().Estado);

        // Si la decision la revierte el medico de urgencias no se avisa a si mismo.
        await h.Solicitudes.CancelarAsync(nueva.Id, "Decision revertida", H.Todo, desdeUrgencias: true);
        Assert.Equal(AlertaEstado.Cerrada, Alerta().Estado);
    }

    [Theory]
    [InlineData(EpisodioTipoEgreso.Fuga)]
    [InlineData(EpisodioTipoEgreso.Remision)]
    [InlineData(EpisodioTipoEgreso.Fallecimiento)]
    public async Task Si_el_paciente_muere_se_remite_o_se_va_mientras_espera_la_solicitud_se_cancela_con_el_egreso(EpisodioTipoEgreso egreso)
    {
        var h = await H.CrearAsync();
        var (ep, _, s) = await h.DesdeUrgenciasAsync(LocationAislamiento.Contacto);
        await h.ReservarAsync(s.Id, "103");
        Guid tipo = Guid.NewGuid();
        h.Editar(db => { db.TiposProfesional.Add(new TipoProfesional { Id = tipo, TenantId = h.K.Tenant.TenantId!.Value, Nombre = "Medico" }); db.Profesionales.Single(p => p.Id == h.Medico).TipoProfesionalId = tipo; });
        await h.K.PoliticaAsync(h.Suc.Id, p => p with { CertificantesTiposJson = $"[\"{tipo}\"]" });

        await h.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep, egreso, egreso == EpisodioTipoEgreso.Remision ? "Clinica Norte" : null, null, null, false, null, null,
            egreso == EpisodioTipoEgreso.Fallecimiento ? "BA41" : null, egreso == EpisodioTipoEgreso.Fallecimiento ? "Infarto" : null,
            MedicoCertificanteProfesionalId: egreso == EpisodioTipoEgreso.Fallecimiento ? h.Medico : null), true, false, false);

        Assert.Equal(egreso, h.K.Episodio(ep).TipoEgreso);
        var c = (await h.Solicitudes.GetAsync(s.Id, H.Todo))!;
        Assert.Equal(SolicitudEstado.Cancelada, c.Estado);
        Assert.Contains("Egreso de urgencias", c.CierreMotivo);
        Assert.Equal((EpisodioEstado.Cancelled, LocationEstado.Disponible), (h.K.Episodio(s.EpisodioId).Estado, h.Estado("103")));
    }

    [Fact]
    public async Task Sin_el_gancho_de_la_Capa_9_urgencias_se_comporta_como_antes()
    {
        var h = await H.CrearAsync();
        var (ep, _, _) = await h.DesdeUrgenciasAsync();

        Assert.Contains("hijos abiertos", await ErrorAsync(() => h.K.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.Fuga, null, null, null, false, null, null), true, false, false)));
    }

    // ---------- permisos y aislamiento de datos ----------

    [Fact]
    public async Task Cada_accion_exige_su_permiso_en_el_servicio()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("2030");
        var nada = new HospitalizacionPermisos(false, false, false);

        Assert.Contains("hospitalizacion.solicitar", await ErrorAsync(() => h.Solicitudes.CrearAsync(h.Cmd(h.K.Paciente("2031").Id), nada)));
        Assert.Contains("hospitalizacion.solicitar", await ErrorAsync(() => h.Solicitudes.CancelarAsync(s.Id, "Motivo valido", nada)));
        Assert.Contains("hospitalizacion.solicitar", await ErrorAsync(() => h.Solicitudes.CambiarPrioridadAsync(s.Id, SolicitudPrioridad.Prioritaria, "Motivo valido", nada)));
        Assert.Contains("hospitalizacion.asignar_cama", await ErrorAsync(() => h.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(s.Id, h.Camas["101A"]), nada)));
        Assert.Contains("hospitalizacion.asignar_cama", await ErrorAsync(() => h.Solicitudes.RechazarAsync(s.Id, "Motivo valido", nada)));
        Assert.Contains("hospitalizacion.asignar_cama", await ErrorAsync(() => h.Solicitudes.LiberarReservaAsync(s.Id, "Motivo valido", nada)));
        Assert.Contains("hospitalizacion.asignar_cama", await ErrorAsync(() => h.Solicitudes.ProponerCamasAsync(s.Id, null, nada)));
        Assert.Contains("hospitalizacion.ingresar", await ErrorAsync(() => h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), nada)));
        Assert.Contains("permiso hospitalizacion", await ErrorAsync(() => h.Solicitudes.ListarColaAsync(h.Suc.Id, null, false, nada)));
        Assert.Equal(LocationEstado.Disponible, h.Estado("101A"));
    }

    [Fact]
    public async Task Sin_permiso_para_ver_el_nombre_llegan_iniciales_y_ningun_dato_clinico()
    {
        var h = await H.CrearAsync();
        await h.PedirAsync("2032");

        var s = Assert.Single(await h.Solicitudes.ListarColaAsync(h.Suc.Id, h.Unidad, false, new HospitalizacionPermisos(false, false, false, Ver: true)));

        Assert.Equal("P2", s.PacienteNombre);
        Assert.All(new[] { s.PacienteDocumento, s.MotivoIngreso, s.DiagnosticoCodigo, s.DiagnosticoNombre }, Assert.Null);
    }

    [Fact]
    public async Task La_cola_ordena_por_prioridad_y_antiguedad_y_marca_la_espera_excedida()
    {
        var h = await H.CrearAsync(p => p.SolicitudSinCamaAlertaMin = 60);
        var a = await h.PedirAsync("2040");
        h.Avanzar(TimeSpan.FromMinutes(50));
        var b = await h.PedirAsync("2041");
        var c = await h.PedirAsync("2042");
        await h.Solicitudes.CambiarPrioridadAsync(c.Id, SolicitudPrioridad.Prioritaria, "Requiere cama pronto", H.Todo);
        h.Avanzar(TimeSpan.FromMinutes(20));

        var cola = await h.Solicitudes.ListarColaAsync(h.Suc.Id, h.Unidad, false, H.Todo);
        Assert.Equal([c.Id, a.Id, b.Id], cola.Select(x => x.Id));
        Assert.Equal([false, true, false], cola.Select(x => x.EsperaExcedida));

        await h.Solicitudes.RechazarAsync(b.Id, "Paciente no llego", H.Todo);
        Assert.Equal(2, (await h.Solicitudes.ListarColaAsync(h.Suc.Id, h.Unidad, false, H.Todo)).Count);
        Assert.Equal(b.Id, (await h.Solicitudes.ListarColaAsync(h.Suc.Id, h.Unidad, true, H.Todo))[^1].Id);
    }

    [Fact]
    public async Task Otra_empresa_no_ve_ni_toca_la_solicitud()
    {
        var bd = Guid.NewGuid().ToString();
        var a = await H.CrearAsync(db: bd);
        var s = await a.PedirAsync("2050");
        var b = await H.CrearAsync(db: bd, tenantId: Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit.TenantB);

        Assert.Null(await b.Solicitudes.GetAsync(s.Id, H.Todo));
        Assert.Empty(await b.Solicitudes.ListarColaAsync(a.Suc.Id, null, true, H.Todo));
        Assert.Contains("no existe", await ErrorAsync(() => b.Solicitudes.CancelarAsync(s.Id, "Motivo valido", H.Todo)));
        Assert.Contains("no existe", await ErrorAsync(() => b.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(s.Id, b.Camas["101A"]), H.Todo)));
    }
}
