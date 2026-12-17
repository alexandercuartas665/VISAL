using Visal.Application.Episodios;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using Visal.Domain.Urgencias;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 4: traslados con recepcion, aislamiento, responsables y anulacion de un ingreso por error.</summary>
public sealed class HospitalizacionEstanciaServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static TrasladarCmd A(H h, Guid ep, string cama, UbicacionMotivo motivo = UbicacionMotivo.CambioCama, bool contingencia = false) =>
        new(ep, h.Camas[cama], motivo, "Cambio por ruido en la habitacion", contingencia);

    // ---------- traslado ----------

    [Fact]
    public async Task Un_traslado_aparta_la_cama_y_el_paciente_se_mueve_cuando_lo_reciben()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");

        var r = await h.Estancia.TrasladarAsync(A(h, ep, "102A"), H.Todo);

        Assert.Equal(("101A", "102A", h.K.Clock.GetUtcNow().AddMinutes(60)), (r.CamaCodigo, r.Traslado!.CamaDestinoCodigo, r.Traslado.VenceEn));
        Assert.Equal((LocationEstado.Ocupada, LocationEstado.Reservada), (h.Estado("101A"), h.Estado("102A")));
        var mapa = (await h.Tablero.GetMapaAsync(h.Unidad, H.Todo)).Habitaciones.SelectMany(x => x.Camas).ToDictionary(c => c.Cama.Codigo!);
        Assert.Equal((ep, ep), (mapa["101A"].Ocupante!.Episodio.Id, mapa["102A"].Llega!.Episodio.Id));
        Assert.Null(mapa["102A"].Ocupante);
        // Nadie mas toma la cama, ni la suelta desde el mapa, ni abre otro traslado.
        Assert.Contains("no es compatible", await ErrorAsync(async () => await h.ReservarAsync((await h.PedirAsync("4002")).Id, "102A")));
        Assert.Equal(LocationService.MsgEsperaTraslado, await ErrorAsync(() => h.K.Locations.CambiarEstadoAsync(
            new CambiarEstadoLocationCmd(h.Camas["102A"], LocationEstado.Disponible, "La necesito"), new LocationOperacionContexto(true, true))));
        Assert.Equal(HospitalizacionEstanciaService.MsgTrasladoAbierto, await ErrorAsync(() => h.Estancia.TrasladarAsync(A(h, ep, "103"), H.Todo)));

        h.Avanzar(TimeSpan.FromMinutes(10));
        r = await h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), H.Todo);

        Assert.Equal("102A", r.CamaCodigo);
        Assert.Null(r.Traslado);
        Assert.Equal((LocationEstado.Limpieza, LocationEstado.Ocupada), (h.Estado("101A"), h.Estado("102A")));
        Assert.Equal(1, h.K.Auditorias("hospitalizacion.trasladar", ep));
        Assert.Contains("no tiene un traslado", await ErrorAsync(() => h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), H.Todo)));
    }

    [Fact]
    public async Task Cancelar_un_traslado_devuelve_la_cama()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");
        await h.Estancia.TrasladarAsync(A(h, ep, "102A"), H.Todo);

        Assert.Contains("motivo", await ErrorAsync(() => h.Estancia.CancelarTrasladoAsync(ep, " ", H.Todo)));
        var r = await h.Estancia.CancelarTrasladoAsync(ep, "El paciente no quiso", H.Todo);

        Assert.Equal(("101A", LocationEstado.Disponible), (r.CamaCodigo, h.Estado("102A")));
        Assert.Null(r.Traslado);
    }

    [Fact]
    public async Task La_recepcion_tardia_exige_motivo_y_queda_con_las_dos_horas()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");
        await h.Estancia.TrasladarAsync(A(h, ep, "102A"), H.Todo);
        var real = h.K.Clock.GetUtcNow().AddMinutes(5);
        h.Avanzar(TimeSpan.FromMinutes(30));

        Assert.Contains("motivo", await ErrorAsync(() => h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep, real), H.Todo)));
        Assert.Contains("antes de pedirse", await ErrorAsync(() => h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep, real.AddHours(-1), "Sin sistema"), H.Todo)));
        await h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep, real, "Sin sistema"), H.Todo);

        var t = Assert.Single(h.Leer(db => db.TrasladosPendientes.ToList()));
        Assert.Equal((real, h.K.Clock.GetUtcNow(), "Sin sistema"), (t.RecibidoEn!.Value, t.RecibidoRegistradoEn!.Value, t.RecibidoTardeMotivo));
        Assert.Equal(real, h.Leer(db => db.EpisodioUbicaciones.Single(u => u.EpisodioId == ep && u.Hasta == null).Desde));
    }

    [Fact]
    public async Task La_correccion_mueve_de_una_vez()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");

        var r = await h.Estancia.TrasladarAsync(A(h, ep, "102A", UbicacionMotivo.Correccion), H.Todo);

        Assert.Equal("102A", r.CamaCodigo);
        Assert.Null(r.Traslado);
        Assert.Equal(TrasladoPendienteEstado.Recibido, Assert.Single(h.Leer(db => db.TrasladosPendientes.ToList())).Estado);
    }

    [Fact]
    public async Task Trasladar_a_un_paciente_aislado_bloquea_las_vecinas_de_las_dos_habitaciones_hasta_recibirlo()
    {
        var h = await H.CrearAsync();
        h.DeContacto("101A", "102A");
        var ep = await h.IngresadoAsync("4001", "101A", LocationAislamiento.Contacto);
        Assert.Equal((LocationEstado.Aislamiento, LocationEstado.Bloqueada), (h.Estado("101A"), h.Estado("101B")));

        await h.Estancia.TrasladarAsync(A(h, ep, "102A"), H.Todo);
        Assert.Equal((LocationEstado.Bloqueada, LocationEstado.Bloqueada), (h.Estado("101B"), h.Estado("102B")));
        await h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), H.Todo);

        Assert.Equal((LocationEstado.Limpieza, LocationEstado.Limpieza), (h.Estado("101A"), h.Estado("101B")));
        Assert.Equal((LocationEstado.Aislamiento, LocationEstado.Bloqueada), (h.Estado("102A"), h.Estado("102B")));
    }

    [Fact]
    public async Task Cancelar_el_traslado_de_un_aislado_solo_suelta_las_vecinas_del_destino()
    {
        var h = await H.CrearAsync();
        h.DeContacto("101A", "102A");
        var ep = await h.IngresadoAsync("4001", "101A", LocationAislamiento.Contacto);
        await h.Estancia.TrasladarAsync(A(h, ep, "102A"), H.Todo);

        await h.Estancia.CancelarTrasladoAsync(ep, "Se queda donde esta", H.Todo);

        Assert.Equal((LocationEstado.Bloqueada, LocationEstado.Disponible, LocationEstado.Disponible), (h.Estado("101B"), h.Estado("102A"), h.Estado("102B")));
    }

    [Fact]
    public async Task El_aislamiento_de_quien_viene_en_camino_cuenta_para_la_habitacion()
    {
        var h = await H.CrearAsync(p => p.AislamientoBloqueaHermanas = false);
        h.DeContacto("101A", "102A");
        var ep = await h.IngresadoAsync("4001", "101A", LocationAislamiento.Contacto);
        var otro = await h.PedirAsync("4002");
        await h.Estancia.TrasladarAsync(A(h, ep, "102A"), H.Todo);

        Assert.Equal(LocationEstado.Disponible, h.Estado("102B"));
        Assert.Contains("no es compatible", await ErrorAsync(() => h.ReservarAsync(otro.Id, "102B")));
    }

    [Fact]
    public async Task Pasar_a_contingencia_se_confirma_y_el_aviso_se_cierra_al_salir_de_ella()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");

        Assert.Equal(SolicitudIngresoService.MsgContingenciaSinConfirmar, await ErrorAsync(() => h.Estancia.TrasladarAsync(A(h, ep, "CT1"), H.Todo)));
        await h.Estancia.TrasladarAsync(A(h, ep, "CT1", contingencia: true), H.Todo);
        await h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), H.Todo);
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.ContingenciaActiva));

        await h.Estancia.TrasladarAsync(A(h, ep, "102A"), H.Todo);
        await h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), H.Todo);
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.ContingenciaActiva));
    }

    [Fact]
    public async Task Proponer_camas_no_ofrece_la_actual()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");

        var camas = await h.Estancia.ProponerCamasAsync(ep, null, H.Todo);

        Assert.DoesNotContain(camas, c => c.Cama.Id == h.Camas["101A"]);
        Assert.Contains(camas, c => c.Cama.Id == h.Camas["101B"] && c.Compatible);
    }

    // ---------- aislamiento ----------

    [Fact]
    public async Task Declarar_el_aislamiento_aisla_la_cama_bloquea_las_vecinas_y_avisa_al_comite()
    {
        var comite = Guid.NewGuid();
        var h = await H.CrearAsync(p => p.RolComiteInfeccionesId = comite);
        h.Editar(db => db.Roles.Add(new Rol { Id = comite, TenantId = h.K.Tenant.TenantId!.Value, Nombre = "Comite de infecciones" }));
        var ep = await h.IngresadoAsync("4001", "101A");
        await h.IngresadoAsync("4002", "101B");

        var r = await h.Estancia.DeclararAislamientoAsync(new(ep, LocationAislamiento.Contacto, "Cultivo positivo"), H.Todo);

        Assert.Equal((LocationAislamiento.Contacto, "Cultivo positivo"), (r.Ingreso!.AislamientoRequerido!.Value, r.Ingreso.AislamientoMotivo));
        Assert.Equal((LocationEstado.Aislamiento, LocationEstado.Ocupada), (h.Estado("101A"), h.Estado("101B")));
        var alerta = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.AislamientoDeclarado));
        Assert.Equal("Comite de infecciones", alerta.DestinatarioRol);
        Assert.Contains("otro paciente", alerta.Detalle);
        Assert.Contains("ya esta en ese", await ErrorAsync(() => h.Estancia.DeclararAislamientoAsync(new(ep, LocationAislamiento.Contacto, "Otra vez lo mismo"), H.Todo)));
        // Cambiar el tipo reemplaza el aviso.
        await h.Estancia.DeclararAislamientoAsync(new(ep, LocationAislamiento.Gotas, "Panel viral positivo"), H.Todo);
        Assert.Contains("gotas", Assert.Single(h.Alertas(HospitalizacionAlertaTipos.AislamientoDeclarado)).Titulo, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Levantar_el_aislamiento_exige_su_permiso_y_manda_las_vecinas_a_limpieza()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");
        await h.Estancia.DeclararAislamientoAsync(new(ep, LocationAislamiento.Contacto, "Cultivo positivo"), H.Todo);
        Assert.Equal(LocationEstado.Bloqueada, h.Estado("101B"));

        Assert.Contains(HospitalizacionPermisos.PermLevantarAislamiento, await ErrorAsync(() => h.Estancia.LevantarAislamientoAsync(ep, "Cultivo negativo", H.Todo with { LevantarAislamiento = false })));
        var r = await h.Estancia.LevantarAislamientoAsync(ep, "Cultivo negativo", H.Todo);

        Assert.Null(r.Ingreso!.AislamientoRequerido);
        Assert.Equal((LocationEstado.Ocupada, LocationEstado.Limpieza), (h.Estado("101A"), h.Estado("101B")));
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.AislamientoDeclarado));
    }

    // ---------- responsables y alta prevista ----------

    [Fact]
    public async Task Cambiar_tratante_servicio_y_alta_prevista()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");
        var otro = h.K.Profesional("OTRO MEDICO").Id;

        var r = await h.Estancia.CambiarMedicoTratanteAsync(ep, otro, "Cambio de turno", H.Todo);
        Assert.Equal("OTRO MEDICO", r.MedicoTratanteNombre);
        Assert.Contains("ya es el medico", await ErrorAsync(() => h.Estancia.CambiarMedicoTratanteAsync(ep, otro, "Cambio de turno", H.Todo)));
        r = await h.Estancia.CambiarServicioTratanteAsync(ep, "Cirugia", "Pasa a cirugia", H.Todo);
        Assert.Equal("Cirugia", r.Ingreso!.ServicioTratante);
        var alta = h.K.Clock.GetUtcNow().AddDays(2);
        r = await h.Estancia.RegistrarAltaPrevistaAsync(ep, alta, "Si tolera la dieta", H.Todo);
        Assert.Equal((alta, "Si tolera la dieta"), (r.Ingreso!.AltaPrevistaEn!.Value, r.Ingreso.AltaPrevistaNota));
        Assert.Contains("anterior a hoy", await ErrorAsync(() => h.Estancia.RegistrarAltaPrevistaAsync(ep, alta.AddDays(-5), null, H.Todo)));
        Assert.Null((await h.Estancia.RegistrarAltaPrevistaAsync(ep, null, "x", H.Todo)).Ingreso!.AltaPrevistaNota);
    }

    [Fact]
    public async Task Sin_su_permiso_ninguna_accion_pasa()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");
        var solo = new HospitalizacionPermisos(false, false, false, Ver: true, VerNombre: true);

        Assert.Contains(HospitalizacionPermisos.PermTrasladar, await ErrorAsync(() => h.Estancia.TrasladarAsync(A(h, ep, "102A"), solo)));
        Assert.Contains(HospitalizacionPermisos.PermIngresar, await ErrorAsync(() => h.Estancia.ConfirmarRecepcionAsync(new(ep), solo)));
        Assert.Contains(HospitalizacionPermisos.PermPlanCuidado, await ErrorAsync(() => h.Estancia.DeclararAislamientoAsync(new(ep, LocationAislamiento.Contacto, "Cultivo"), solo)));
        Assert.Contains(HospitalizacionPermisos.PermCambiarTratante, await ErrorAsync(() => h.Estancia.CambiarMedicoTratanteAsync(ep, h.Medico, "Cambio", solo)));
        Assert.Contains(HospitalizacionPermisos.PermIngresar, await ErrorAsync(() => h.Estancia.AnularIngresoAsync(ep, "Error de paciente", solo)));
    }

    // ---------- anular el ingreso ----------

    [Fact]
    public async Task Anular_el_ingreso_manda_la_cama_a_limpieza_y_cancela_la_solicitud()
    {
        var h = await H.CrearAsync();
        h.DeContacto("101A", "102A");
        var ep = await h.IngresadoAsync("4001", "101A", LocationAislamiento.Contacto, recibido: false);

        Assert.Contains("motivo", await ErrorAsync(() => h.Estancia.AnularIngresoAsync(ep, "", H.Todo)));
        var r = await h.Estancia.AnularIngresoAsync(ep, "Era otro paciente", H.Todo);

        Assert.False(r.UrgenciasReabierta);
        Assert.Equal((EpisodioEstado.Cancelled, SolicitudEstado.Cancelada),
            (h.K.Episodio(ep).Estado, h.Leer(db => db.SolicitudesIngreso.Single(s => s.EpisodioId == ep).Estado)));
        Assert.Equal((LocationEstado.Limpieza, LocationEstado.Limpieza), (h.Estado("101A"), h.Estado("101B")));
        // Se puede volver a pedir cama para el mismo paciente.
        var paciente = h.K.Episodio(ep).PacienteId;
        await h.Solicitudes.CrearAsync(h.Cmd(paciente), H.Todo);
    }

    [Fact]
    public async Task Despues_de_recibido_el_ingreso_no_se_anula()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("4001", "101A");

        Assert.Equal(HospitalizacionEstanciaService.MsgYaRecibido, await ErrorAsync(() => h.Estancia.AnularIngresoAsync(ep, "Era otro paciente", H.Todo)));
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Anular_un_ingreso_de_urgencias_reabre_su_episodio_sin_box_y_pide_ubicarlo()
    {
        var h = await H.CrearAsync();
        var (urg, box, s) = await h.DesdeUrgenciasAsync();
        var hos = await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), H.Todo);
        Assert.Equal(EpisodioEstado.Finished, h.K.Episodio(urg).Estado);

        var r = await h.Estancia.AnularIngresoAsync(hos, "Era otro paciente", H.Todo);

        Assert.True(r.UrgenciasReabierta);
        var e = h.K.Episodio(urg);
        Assert.Equal((EpisodioEstado.InProgress, null, null, null), (e.Estado, e.FechaFin, e.TipoEgreso, e.DestinoEgreso));
        Assert.DoesNotContain("\"egreso\"", e.DatosExtraJson ?? "");
        Assert.False(h.Leer(db => db.EpisodioUbicaciones.Any(u => u.EpisodioId == urg && u.Hasta == null)));
        Assert.Equal(h.Medico, h.Leer(db => db.EpisodioParticipantes.Single(p => p.EpisodioId == urg && p.Rol == ParticipanteRol.MedicoTratante && p.Hasta == null).ProfesionalId));
        var aviso = Assert.Single(h.Alertas(UrgenciasAlertaTipos.IngresoAnulado));
        Assert.Equal(AlertaSeveridad.Critica, aviso.Severidad);
        // O8 (ola 5): el motivo libre no viaja en el aviso; queda en la auditoria.
        Assert.DoesNotContain("Era otro paciente", aviso.Titulo + aviso.Detalle);
        Assert.Equal(1, h.K.Auditorias("urgencias.reabrir_ingreso_anulado", urg));

        // Ubicarlo cierra el aviso, y puede volver a pedir cama.
        var otroBox = h.Leer(db => db.Locations.First(l => l.Nivel == LocationNivel.Box && l.Id != box).Id);
        await h.Urgencias.UbicarAsync(new UbicarCmd(urg, otroBox, null));
        Assert.Empty(h.Alertas(UrgenciasAlertaTipos.IngresoAnulado));
        await h.Solicitudes.CrearAsync(h.Cmd(e.PacienteId, SolicitudOrigen.Urgencias, urg), H.Todo);
    }

    [Fact]
    public async Task La_reevaluacion_cancelada_por_el_cierre_vuelve_si_la_sede_reevalua_en_atencion()
    {
        var h = await H.CrearAsync();
        await h.K.PoliticaAsync(h.Suc.Id, p => p with { SeguirReevaluandoEnAtencion = true });
        var (urg, _, s) = await h.DesdeUrgenciasAsync();
        var antes = h.Leer(db => db.ReevaluacionesProgramadas.Count(r => r.EpisodioId == urg && r.Estado == ReevaluacionEstado.Pendiente));
        var hos = await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), H.Todo);
        Assert.Equal(0, h.Leer(db => db.ReevaluacionesProgramadas.Count(r => r.EpisodioId == urg && r.Estado == ReevaluacionEstado.Pendiente)));

        await h.Estancia.AnularIngresoAsync(hos, "Era otro paciente", H.Todo);

        Assert.Equal((1, 1), (antes, h.Leer(db => db.ReevaluacionesProgramadas.Count(r => r.EpisodioId == urg && r.Estado == ReevaluacionEstado.Pendiente))));
    }

    [Fact]
    public async Task Reabrir_por_ingreso_anulado_exige_que_el_ingreso_este_anulado()
    {
        var h = await H.CrearAsync();
        var (urg, _, s) = await h.DesdeUrgenciasAsync();
        var hos = await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), H.Todo);

        using var db = h.K.Nuevo();
        await using var tx = await db.Database.BeginTransactionAsync();
        Assert.Contains("no se cerro por un ingreso", await ErrorAsync(() => h.K.Episodios.ReabrirPorIngresoAnuladoAsync(db, new ReabrirEpisodioCmd(urg, "Prueba de guarda"), hos)));
    }
}
