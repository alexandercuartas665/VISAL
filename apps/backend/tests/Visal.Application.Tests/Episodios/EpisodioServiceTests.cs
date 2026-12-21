using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>Fase 8.1 Ola 2 (doc 5): ciclo de vida, egreso, reapertura, NN, consecutivo, D14 y aislamiento por tenant.</summary>
public class EpisodioServiceTests
{
    private static EpisodiosTestKit Kit(string? db = null) => new(EpisodiosTestKit.TenantA, db ?? Guid.NewGuid().ToString());

    private static async Task<EpisodioDto> EnAtencionAsync(EpisodiosTestKit k, EpisodioDto e)
    {
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Triaged, null));
        return await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, null));
    }

    [Fact]
    public async Task Abrir_genera_numero_y_persiste_sin_db_del_llamador()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id);
        Assert.Equal("URG-SCL-2026-00001", e.Numero);
        Assert.Equal(EpisodioEstado.Arrived, e.Estado);
        Assert.Equal(e.Numero, (await k.Episodios.BuscarPorNumeroAsync("urg-scl-2026-00001"))!.Numero);
        Assert.Equal(EpisodioEstado.Arrived, k.Episodio(e.Id).Estado);
    }

    [Fact]
    public async Task Consecutivo_incrementa_por_tipo_y_sede()
    {
        var k = Kit();
        var scl = k.Sucursal();
        var bog = k.Sucursal("BOG", "BOGOTA");
        var e1 = await k.AbrirUrgenciasAsync(k.Paciente("1").Id, scl.Id);
        var e2 = await k.AbrirUrgenciasAsync(k.Paciente("2").Id, scl.Id);
        var e3 = await k.AbrirUrgenciasAsync(k.Paciente("3").Id, bog.Id);
        var p4 = k.Paciente("4");
        var e4 = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(p4.Id, EpisodioTipo.Hospitalizacion, scl.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Electivo, null, EpisodioTipoIngreso.Planeado, null, null, false, null, null, null));
        Assert.Equal("URG-SCL-2026-00001", e1.Numero);
        Assert.Equal("URG-SCL-2026-00002", e2.Numero);
        Assert.Equal("URG-BOG-2026-00001", e3.Numero);
        Assert.Equal("HOS-SCL-2026-00001", e4.Numero);
    }

    [Fact]
    public async Task Numero_usa_el_anio_de_Bogota()
    {
        var k = Kit();
        k.Clock.Now = new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero); // 31-dic-2026 22:00 en Bogota
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);
        Assert.Equal("URG-SCL-2026-00001", e.Numero);
    }

    [Fact]
    public async Task Segundo_urgencias_abierto_misma_sede_falla()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var p = k.Paciente();
        await k.AbrirUrgenciasAsync(p.Id, suc.Id);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.AbrirUrgenciasAsync(p.Id, suc.Id));
        Assert.Contains("ya tiene un episodio", ex.Message);
    }

    [Fact]
    public async Task Dos_domiciliarios_con_distinta_asignacion_se_permiten_y_misma_asignacion_falla()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var p = k.Paciente();
        var a1 = k.Asignacion(p.Id);
        var a2 = k.Asignacion(p.Id);
        AbrirEpisodioCmd Dom(Guid asig) => new(p.Id, EpisodioTipo.Domiciliario, suc.Id, EpisodioEstado.InProgress,
            EpisodioPrioridad.Electivo, null, EpisodioTipoIngreso.Domiciliario, null, asig, false, null, null, null);
        var d1 = await k.Episodios.AbrirAsync(Dom(a1.Id));
        var d2 = await k.Episodios.AbrirAsync(Dom(a2.Id));
        Assert.NotEqual(d1.Numero, d2.Numero);
        Assert.StartsWith("DOM-SCL-2026-", d1.Numero);
        using (var c = k.Nuevo())
            Assert.Equal(d1.Id, (await c.Asignaciones.FirstAsync(x => x.Id == a1.Id)).EpisodioId); // Ola 3: la asignacion apunta a su episodio
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.AbrirAsync(Dom(a1.Id)));
    }

    [Fact]
    public async Task Estado_inicial_invalido_falla()
    {
        var k = Kit();
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id, null, EpisodioEstado.InProgress));
    }

    [Fact]
    public async Task Transicion_invalida_falla_y_terminal_solo_por_accion_propia()
    {
        var k = Kit();
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.OnLeave, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Finished, null)));
        Assert.Equal(EpisodioEstado.Arrived, k.Episodio(e.Id).Estado);
    }

    [Fact]
    public async Task Cerrar_triado_sin_abandono_falla_y_con_abandono_cierra()
    {
        var k = Kit();
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Triaged, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, null, null, false), false));
        var cerrado = await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.Abandono, null, null, null, false), false);
        Assert.Equal(EpisodioEstado.Finished, cerrado.Estado);
        Assert.Equal(EpisodioTipoEgreso.Abandono, cerrado.TipoEgreso);
    }

    [Fact]
    public async Task D46_critico_sin_triaje_pasa_de_llego_a_en_atencion()
    {
        var k = Kit();
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);
        var r = await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, "Critico sin triaje"));
        Assert.Equal(EpisodioEstado.InProgress, r.Estado);
    }

    [Fact]
    public async Task D46_cerrar_desde_llego_solo_por_fallecimiento()
    {
        var k = Kit();
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, null, null, false), false));
        var r = await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.Fallecimiento, null, null, "Fallecido al llegar", false), false);
        Assert.Equal(EpisodioEstado.Finished, r.Estado);
        Assert.Equal(EpisodioTipoEgreso.Fallecimiento, r.TipoEgreso);
    }

    [Fact]
    public async Task Cerrar_traslado_sin_destino_falla()
    {
        var k = Kit();
        var e = await EnAtencionAsync(k, await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.Traslado, " ", null, null, false), false));
    }

    [Fact]
    public async Task Cerrar_con_hijo_abierto_falla()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var p = k.Paciente();
        var padre = await EnAtencionAsync(k, await k.AbrirUrgenciasAsync(p.Id, suc.Id));
        await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(p.Id, EpisodioTipo.Observacion, suc.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, padre.Id, null, false, null, null, null));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CerrarAsync(new CerrarEpisodioCmd(padre.Id, EpisodioTipoEgreso.AltaMedica, null, null, null, false), false));
        Assert.Contains("hijos abiertos", ex.Message);
    }

    [Fact]
    public async Task Cerrar_libera_el_recurso_a_limpieza_y_cierra_participantes()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var prof = k.Profesional();
        var e = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(k.Paciente().Id, EpisodioTipo.Urgencias, suc.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, null, null, false, null, a.Boxes[0], prof.Id));
        await EnAtencionAsync(k, e);
        await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, null, "Alta", false), false);

        Assert.Equal(LocationEstado.Limpieza, k.Location(a.Boxes[0]).Estado);
        Assert.Empty(await k.Episodios.ListarParticipantesAsync(e.Id, soloActivos: true));
        Assert.Single(await k.Episodios.ListarParticipantesAsync(e.Id, soloActivos: false));
    }

    // ---------- R-fix D50 (IMP-100): tercera excepcion declarada de la 8.1 ----------

    [Fact]
    public async Task ConservarUbicacion_solo_retiene_el_box_cuando_se_pide()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var prof = k.Profesional();
        var conservado = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(k.Paciente().Id, EpisodioTipo.Urgencias, suc.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, null, null, false, null, a.Boxes[0], prof.Id));
        await EnAtencionAsync(k, conservado);
        await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(conservado.Id, EpisodioTipoEgreso.Fallecimiento, null, null, null, false,
            ConservarUbicacion: true), false);

        // El box sigue ocupado con la ubicacion abierta; los participantes si se cierran; la auditoria del cierre lo dice.
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
        using (var db = k.Nuevo())
        {
            Assert.Single(db.EpisodioUbicaciones.Where(u => u.EpisodioId == conservado.Id && u.Hasta == null && u.LocationId == a.Boxes[0]));
            var audit = db.SuperAdminAuditLogs.Where(x => x.ActionName == "episodio.cerrar" && x.EntityId == conservado.Id).Select(x => x.NewValue).Single();
            Assert.Contains("onservaUbicacion\":true", audit);   // camelCase o PascalCase segun el serializador de auditoria
            Assert.Contains(a.Boxes[0].ToString(), audit);
        }
        Assert.Empty(await k.Episodios.ListarParticipantesAsync(conservado.Id, soloActivos: true));

        // Sin pedirlo, el mismo egreso libera el box a limpieza como siempre.
        var normal = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(k.Paciente("2000").Id, EpisodioTipo.Urgencias, suc.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, null, null, false, null, a.Boxes[1], prof.Id));
        await EnAtencionAsync(k, normal);
        await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(normal.Id, EpisodioTipoEgreso.Fallecimiento, null, null, null, false), false);
        Assert.Equal(LocationEstado.Limpieza, k.Location(a.Boxes[1]).Estado);
    }

    [Fact]
    public async Task ConservarUbicacion_con_otro_egreso_o_sin_limpieza_se_rechaza_y_no_cierra()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(k.Paciente().Id, EpisodioTipo.Urgencias, suc.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, null, null, false, null, a.Boxes[0], k.Profesional().Id));
        await EnAtencionAsync(k, e);

        Assert.Equal(EpisodioService.MsgConservarUbicacionSoloFallecimiento, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, null, null, false, ConservarUbicacion: true), false))).Message);
        Assert.Equal(EpisodioService.MsgConservarUbicacionSinLimpieza, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.Fallecimiento, null, null, null, true, ConservarUbicacion: true), true))).Message);
        Assert.Equal(EpisodioEstado.InProgress, (await k.Episodios.GetAsync(e.Id))!.Estado);
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
    }

    [Fact]
    public async Task Reabrir_sin_permiso_falla_y_con_permiso_vuelve_a_en_atencion()
    {
        var k = Kit();
        var e = await EnAtencionAsync(k, await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id));
        await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, null, null, false), false);

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.ReabrirAsync(new ReabrirEpisodioCmd(e.Id, "Error de egreso"), false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.ReabrirAsync(new ReabrirEpisodioCmd(e.Id, "x"), true));
        var r = await k.Episodios.ReabrirAsync(new ReabrirEpisodioCmd(e.Id, "Error de egreso"), true);
        Assert.Equal(EpisodioEstado.InProgress, r.Estado);
        Assert.Null(r.FechaFin);
        Assert.Null(r.TipoEgreso);
    }

    [Fact]
    public async Task Anular_sin_permiso_falla_y_con_permiso_libera_recurso()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.AnularAsync(new AnularEpisodioCmd(e.Id, "Paciente equivocado"), false));
        var r = await k.Episodios.AnularAsync(new AnularEpisodioCmd(e.Id, "Paciente equivocado"), true);
        Assert.Equal(EpisodioEstado.EnteredInError, r.Estado);
        Assert.NotEqual(LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
    }

    [Fact]
    public async Task Reconciliar_nn_mueve_historias_y_notas_desactiva_provisional_y_llama_listeners()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var nn = k.Paciente("NN-0001", null, "NN");
        var real = k.Paciente("123456");
        var e = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(nn.Id, EpisodioTipo.Urgencias, suc.Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Emergencia, "Trauma", EpisodioTipoIngreso.Urgencias, null, null, true, null, null, null));
        Assert.Equal("NN-0001", e.NnTemporalId);
        var hc = new HistoriaClinica { TenantId = EpisodiosTestKit.TenantA, PacienteId = nn.Id, FormDefinitionId = Guid.NewGuid(), FechaApertura = EpisodiosTestKit.Ahora };
        k.Db.HistoriasClinicas.Add(hc);
        k.Db.SaveChanges();
        k.Db.NotasMedicas.Add(new NotaMedica { TenantId = EpisodiosTestKit.TenantA, PacienteId = nn.Id, HistoriaClinicaId = hc.Id, FechaNota = new DateOnly(2026, 12, 3) });
        k.Db.SaveChanges();

        var validador = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.ReconciliarNnAsync(new ReconciliarNnCmd(e.Id, real.Id, "Identificado por familiar", validador), false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.ReconciliarNnAsync(new ReconciliarNnCmd(e.Id, real.Id, "Identificado por familiar", EpisodiosTestKit.UsuarioA), true));

        var r = await k.Episodios.ReconciliarNnAsync(new ReconciliarNnCmd(e.Id, real.Id, "Identificado por familiar", validador), true);

        Assert.Equal(real.Id, r.PacienteId);
        using var c = k.Nuevo();
        Assert.All(await c.HistoriasClinicas.ToListAsync(), h => Assert.Equal(real.Id, h.PacienteId));
        Assert.All(await c.NotasMedicas.ToListAsync(), n => Assert.Equal(real.Id, n.PacienteId));
        Assert.False((await c.Pacientes.FirstAsync(p => p.Id == nn.Id)).Activo);
        Assert.Equal((e.Id, nn.Id, real.Id), Assert.Single(k.Reconciliaciones));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.ReconciliarNnAsync(new ReconciliarNnCmd(e.Id, real.Id, "Otra vez", validador), true));
    }

    [Fact]
    public async Task Episodio_nn_sobre_paciente_con_documento_real_falla()
    {
        var k = Kit();
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.AbrirAsync(new AbrirEpisodioCmd(k.Paciente().Id, EpisodioTipo.Urgencias,
            k.Sucursal().Id, EpisodioEstado.Arrived, EpisodioPrioridad.Emergencia, null, null, null, null, true, null, null, null)));
    }

    [Fact]
    public async Task Medico_tratante_nuevo_reemplaza_al_activo()
    {
        var k = Kit();
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);
        var m1 = k.Profesional("MEDICO UNO");
        var m2 = k.Profesional("MEDICO DOS");
        await k.Episodios.AgregarParticipanteAsync(new AgregarParticipanteCmd(e.Id, m1.Id, ParticipanteRol.MedicoTratante, null));
        await k.Episodios.AgregarParticipanteAsync(new AgregarParticipanteCmd(e.Id, m2.Id, ParticipanteRol.MedicoTratante, null));
        var activos = await k.Episodios.ListarParticipantesAsync(e.Id, soloActivos: true);
        Assert.Equal(m2.Id, Assert.Single(activos).ProfesionalId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Episodios.AgregarParticipanteAsync(new AgregarParticipanteCmd(e.Id, m2.Id, ParticipanteRol.MedicoTratante, null)));
    }

    [Fact]
    public async Task Datos_extra_merge_superficial_y_null_elimina()
    {
        var k = Kit();
        var e = await k.Episodios.AbrirAsync(new AbrirEpisodioCmd(k.Paciente().Id, EpisodioTipo.Urgencias, k.Sucursal().Id, EpisodioEstado.Arrived,
            EpisodioPrioridad.Urgente, null, null, null, null, false, "{\"triage\":3,\"aislamiento\":\"Gotas\"}", null, null));
        var r = await k.Episodios.ActualizarDatosExtraAsync(new ActualizarDatosExtraCmd(e.Id, "{\"triage\":2,\"aislamiento\":null,\"via\":\"ambulancia\"}"));
        var json = System.Text.Json.Nodes.JsonNode.Parse(r.DatosExtraJson)!.AsObject();
        Assert.Equal(2, (int)json["triage"]!);
        Assert.Equal("ambulancia", (string)json["via"]!);
        Assert.False(json.ContainsKey("aislamiento"));
    }

    [Fact]
    public async Task Timeline_incluye_inicio_ubicacion_y_cambios_auditados()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await EnAtencionAsync(k, await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0]));
        await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, null, null, false), false);
        var t = await k.Episodios.GetTimelineAsync(e.Id);
        Assert.True(t.Count >= 3);
        Assert.Contains(t, x => x.Titulo == "Pasa a Triado");
        Assert.Contains(t, x => x.Titulo == "Pasa a En atencion");
        using (var c = k.Nuevo())
            Assert.Equal(2, await c.SuperAdminAuditLogs.CountAsync(x => x.EntityId == e.Id && x.ActionName == "episodio.estado"));
        Assert.Equal(t.OrderBy(x => x.En).Select(x => x.En), t.Select(x => x.En));
        Assert.Single(t, x => x.Titulo == "Episodio cerrado"); // el cierre auditado no se duplica con el deducido
    }

    [Fact]
    public async Task Timeline_de_urgencias_incluye_la_solicitud_de_cama_y_la_reserva()
    {
        // IMP-141 (punto 17): la solicitud de cama y su reserva se auditan sobre la solicitud, no sobre el episodio de origen.
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var pac = k.Paciente();
        var e = await k.AbrirUrgenciasAsync(pac.Id, suc.Id, a.Boxes[0]);
        var sol = new SolicitudIngreso
        {
            TenantId = EpisodiosTestKit.TenantA, EpisodioId = Guid.NewGuid(), PacienteId = pac.Id, SucursalId = suc.Id,
            EpisodioOrigenId = e.Id, ServicioSolicitado = "Medicina interna", SolicitadaEn = DateTimeOffset.UtcNow,
        };
        k.Db.SolicitudesIngreso.Add(sol);
        var ajena = new SolicitudIngreso
        {
            TenantId = EpisodiosTestKit.TenantA, EpisodioId = Guid.NewGuid(), PacienteId = pac.Id, SucursalId = suc.Id,
            EpisodioOrigenId = Guid.NewGuid(), ServicioSolicitado = "Cirugia", SolicitadaEn = DateTimeOffset.UtcNow,
        };
        k.Db.SolicitudesIngreso.Add(ajena);
        var cama = a.Camas[0];
        k.Db.SuperAdminAuditLogs.AddRange(
            new SuperAdminAuditLog { TenantId = EpisodiosTestKit.TenantA, ActionName = "hospitalizacion.solicitar", EntityName = nameof(SolicitudIngreso), EntityId = sol.Id, ActorUserId = Guid.NewGuid() },
            new SuperAdminAuditLog { TenantId = EpisodiosTestKit.TenantA, ActionName = "hospitalizacion.asignar_cama", EntityName = nameof(SolicitudIngreso), EntityId = sol.Id, ActorUserId = Guid.NewGuid(),
                NewValue = "{\"Estado\":\"CamaAsignada\",\"CamaLocationId\":\"" + cama + "\"}", Reason = "nota" },
            new SuperAdminAuditLog { TenantId = EpisodiosTestKit.TenantA, ActionName = "hospitalizacion.solicitar", EntityName = nameof(SolicitudIngreso), EntityId = ajena.Id, ActorUserId = Guid.NewGuid() });
        await k.Db.SaveChangesAsync();

        var t = await k.Episodios.GetTimelineAsync(e.Id);
        Assert.Single(t, x => x.Titulo == "hospitalizacion.solicitar"); // la solicitud de otro episodio no entra
        var reserva = Assert.Single(t, x => x.Titulo == "hospitalizacion.asignar_cama");
        Assert.StartsWith("Cama ", reserva.Detalle);
        Assert.EndsWith(" - nota", reserva.Detalle);
    }

    [Fact]
    public async Task Timeline_de_episodio_cerrado_sin_auditoria_muestra_el_cierre()
    {
        // Ola 4: los domiciliarios que el ETL creo ya cerrados no tienen auditoria de cierre.
        var k = Kit();
        var suc = k.Sucursal();
        var pac = k.Paciente();
        var inicio = new DateTimeOffset(2026, 11, 1, 5, 0, 0, TimeSpan.Zero);
        var fin = new DateTimeOffset(2026, 11, 30, 5, 0, 0, TimeSpan.Zero);
        var ep = new Episodio
        {
            TenantId = EpisodiosTestKit.TenantA, PacienteId = pac.Id, Tipo = EpisodioTipo.Domiciliario,
            Estado = EpisodioEstado.Finished, SucursalId = suc.Id, FechaInicio = inicio, FechaFin = fin,
            TipoEgreso = EpisodioTipoEgreso.CierreContractual, Numero = "DOM-SCL-2026-00001",
        };
        k.Db.Episodios.Add(ep);
        await k.Db.SaveChangesAsync();

        var t = await k.Episodios.GetTimelineAsync(ep.Id);
        Assert.Equal(2, t.Count);
        Assert.Equal("Inicio del episodio DOM-SCL-2026-00001", t[0].Titulo);
        Assert.Equal("Episodio cerrado", t[1].Titulo);
        Assert.Equal(fin, t[1].En);
        Assert.Equal("Cierre contractual", t[1].Detalle);
    }

    [Fact]
    public async Task Aislamiento_por_tenant_lecturas_y_escrituras()
    {
        var store = Guid.NewGuid().ToString();
        var ka = new EpisodiosTestKit(EpisodiosTestKit.TenantA, store);
        var ea = await ka.AbrirUrgenciasAsync(ka.Paciente().Id, ka.Sucursal().Id);
        var kb = new EpisodiosTestKit(EpisodiosTestKit.TenantB, store);
        var sucB = kb.Sucursal("BOG", "BOGOTA");

        Assert.Null(await kb.Episodios.GetAsync(ea.Id));
        Assert.Null(await kb.Episodios.BuscarPorNumeroAsync(ea.Numero));
        Assert.Empty(await kb.Episodios.ListarPorPacienteAsync(ea.PacienteId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            kb.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(ea.Id, EpisodioEstado.Triaged, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kb.AbrirUrgenciasAsync(ea.PacienteId, sucB.Id)); // paciente de A
        Assert.Equal(EpisodioEstado.Arrived, ka.Episodio(ea.Id).Estado);
    }
}
