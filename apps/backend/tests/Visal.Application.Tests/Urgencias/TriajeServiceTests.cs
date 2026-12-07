using Microsoft.EntityFrameworkCore;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 4A: ITriajeService (doc 5 Ola 4 + condiciones C4-C8, C11, C18 de nivel4). InMemory: la composicion
/// transaccional real esta en UrgenciasTriajePgTests.
/// </summary>
public sealed class TriajeServiceTests
{
    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Protocolo, Guid Profesional);

    private static async Task<Montaje> MontarAsync(string? db = null, Guid? tenant = null, bool aprobado = true)
    {
        var k = new Kit(tenant ?? Kit.TenantA, db ?? Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s);
        var prot = k.Protocolo(s.Id, aprobado: aprobado);
        return new Montaje(k, s, u, b, prot, k.Profesional("ENFERMERA TRIAJE").Id);
    }

    [Fact]
    public async Task Inicial_mueve_a_Triaged_agrega_triador_programa_reevaluacion_y_extrae_signos()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        var t = await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(spo2: 85, eva: 0));

        Assert.Equal((1, TriajeTipo.Inicial, 2, 2), (t.Secuencia, t.Tipo, t.NivelCalculado, t.NivelFinal));
        Assert.Equal(("Emergencia", "#ea580c", 15, "Reanimacion"), (t.NivelNombre, t.NivelColor, t.TiempoObjetivoMin, t.Circuito));
        Assert.Contains(t.ReglasDisparadas, r => r.Id == "R10");
        Assert.Equal(EpisodioEstado.Triaged, m.K.Episodio(ep).Estado);
        using (var db = m.K.Nuevo())
        {
            Assert.True(await db.EpisodioParticipantes.AnyAsync(p => p.EpisodioId == ep && p.Rol == ParticipanteRol.Triador && p.ProfesionalId == m.Profesional));
            var signos = await db.SignosVitales.Where(s => s.EpisodioId == ep).ToListAsync();
            Assert.Equal(4, signos.Count);   // glasgow, fc, spo2, dolor_eva (motivo_consulta no es signo)
            var eva = Assert.Single(signos, s => s.Tipo == SignoVitalTipo.DolorEva);
            Assert.Equal((0m, "EVA", t.Id), (eva.Valor, eva.Unidad, eva.TriajeId!.Value));   // C11: EVA 0 se extrae
            Assert.Equal("%", signos.Single(s => s.Tipo == SignoVitalTipo.SpO2).Unidad);
        }
        var r = Assert.Single(m.K.ReevaluacionesDb(ep));
        Assert.Equal((ReevaluacionEstado.Pendiente, Kit.Ahora.AddMinutes(15), t.Id), (r.Estado, r.VenceEn, r.TriajeOrigenId));
        Assert.Equal(1, m.K.Auditorias("urgencias.triaje.registrar", t.Id));
        var vigente = await m.K.Triaje.GetVigenteAsync(ep);
        Assert.Equal(t.Id, vigente!.Id);
    }

    [Fact]
    public async Task Mapa_de_signos_del_protocolo_reemplaza_los_nombres_estandar()
    {
        var m = await MontarAsync();
        var def = Kit.Definicion.Replace("\"modoResolucion\"", "\"mapaSignos\":{\"pulso\":\"FrecuenciaCardiaca\",\"sat\":5},\"modoResolucion\"");
        var prot = m.K.Protocolo(m.Suc.Id, PoblacionTriaje.Adulto, definicion: def);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        await m.K.TriarAsync(ep, prot, m.Profesional, "{\"glasgow\":\"15\",\"fc\":\"80\",\"pulso\":\"92\",\"sat\":\"95,5\",\"spo2\":\"50\"}");

        using var db = m.K.Nuevo();
        var signos = await db.SignosVitales.Where(s => s.EpisodioId == ep).OrderBy(s => s.Tipo).Select(s => new { s.Tipo, s.Valor }).ToListAsync();
        Assert.Equal(2, signos.Count);
        Assert.Equal((SignoVitalTipo.FrecuenciaCardiaca, 92m), (signos[0].Tipo, signos[0].Valor));
        Assert.Equal((SignoVitalTipo.SpO2, 95.5m), (signos[1].Tipo, signos[1].Valor));
    }

    [Fact]
    public async Task Reevaluacion_cumple_la_pendiente_y_programa_otra_con_la_cadencia_del_nuevo_nivel()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        var t1 = await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));   // N3, 30 min
        m.K.Clock.Now = Kit.Ahora.AddMinutes(20);

        var t2 = await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(), TriajeTipo.Reevaluacion);   // N5, 120 min

        Assert.Equal((2, t1.Id, 5), (t2.Secuencia, t2.TriajePrevioId!.Value, t2.NivelFinal));
        var rs = m.K.ReevaluacionesDb(ep);
        Assert.Equal(2, rs.Count);
        Assert.Equal((ReevaluacionEstado.Cumplida, t2.Id), (rs[0].Estado, rs[0].CumplidaConTriajeId!.Value));
        Assert.Equal((ReevaluacionEstado.Pendiente, Kit.Ahora.AddMinutes(140)), (rs[1].Estado, rs[1].VenceEn));
        Assert.Equal(1, m.K.Auditorias("urgencias.triaje.reevaluar", t2.Id));
        Assert.Equal(EpisodioEstado.Triaged, m.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Reevaluacion_tardia_cierra_la_alerta_y_registra_con_que_se_cumplio()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(spo2: 85));   // N2, 15 min
        m.K.Clock.Now = Kit.Ahora.AddMinutes(20);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Contains(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.ReevaluacionVencida && a.Estado == AlertaEstado.Abierta);

        var t2 = await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(spo2: 85), TriajeTipo.Reevaluacion);

        var vencida = m.K.ReevaluacionesDb(ep).First();
        Assert.Equal((ReevaluacionEstado.Vencida, t2.Id), (vencida.Estado, vencida.CumplidaConTriajeId!.Value));   // no cuenta "a tiempo"
        Assert.Equal(AlertaEstado.Cerrada, m.K.AlertasDb(ep).Single(a => a.Tipo == UrgenciasAlertaTipos.ReevaluacionVencida).Estado);
    }

    [Fact]
    public async Task Override_conserva_el_calculado_copia_respuestas_y_reprograma_sin_cumplir_URG_CA_02()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        var t1 = await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));   // N3, reevaluacion a los 30 min
        m.K.Clock.Now = Kit.Ahora.AddMinutes(5);
        var medico = m.K.Profesional("MEDICO REGULADOR").Id;

        var o = await m.K.Triaje.OverrideAsync(new OverrideTriajeCmd(ep, 2, "Dolor toracico tipico, sospecha de sindrome coronario", medico, null), true);

        Assert.Equal((TriajeTipo.Override, true, 3, 2, 2, t1.Id), (o.Tipo, o.EsOverride, o.NivelCalculado, o.NivelFinal, o.Secuencia, o.TriajePrevioId!.Value));
        Assert.Equal(t1.RespuestasJson, o.RespuestasJson);
        Assert.Equal(("Dolor toracico tipico, sospecha de sindrome coronario", medico, 15), (o.OverrideMotivo, o.ProfesionalId, o.TiempoObjetivoMin));
        Assert.Equal(2, (await m.K.Triaje.GetVigenteAsync(ep))!.NivelFinal);
        // C7: la pendiente pasa a Cancelada (no Cumplida) y se reprograma desde el override con la cadencia del N2.
        var rs = m.K.ReevaluacionesDb(ep);
        var vieja = rs.Single(r => r.TriajeOrigenId == t1.Id);
        var nueva = rs.Single(r => r.TriajeOrigenId == o.Id);
        Assert.Equal((ReevaluacionEstado.Cancelada, TriajeService.MotivoReprogramada), (vieja.Estado, vieja.CanceladaMotivo));
        Assert.Null(vieja.CumplidaConTriajeId);
        Assert.Equal((ReevaluacionEstado.Pendiente, Kit.Ahora.AddMinutes(20)), (nueva.Estado, nueva.VenceEn));
        using var db = m.K.Nuevo();
        var log = await db.SuperAdminAuditLogs.SingleAsync(a => a.ActionName == "urgencias.triaje.override" && a.EntityId == o.Id);
        Assert.Contains("\"nivelFinal\":3", log.PreviousValue);
        Assert.Contains("\"nivelFinal\":2", log.NewValue);
        Assert.Contains("\"nivelCalculado\":3", log.NewValue);
        Assert.Equal(0, await db.SignosVitales.CountAsync(s => s.TriajeId == o.Id));
    }

    [Fact]
    public async Task Override_exige_permiso_motivo_minimo_nivel_existente_y_distinto()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));
        OverrideTriajeCmd Cmd(int nivel, string motivo) => new(ep, nivel, motivo, m.Profesional, null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.OverrideAsync(Cmd(2, "Justificacion suficiente"), false));
        var corto = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.OverrideAsync(Cmd(2, "corto"), true));
        Assert.Contains("minimo 10", corto.Message);   // OverrideMinChars default de la politica
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.OverrideAsync(Cmd(7, "Justificacion suficiente"), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.OverrideAsync(Cmd(3, "Justificacion suficiente"), true));
        Assert.Single(await m.K.Triaje.ListarPorEpisodioAsync(ep));
    }

    [Fact]
    public async Task Politica_con_segundo_usuario_rechaza_el_override_mientras_no_exista_IMP_34()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { OverrideRequiereSegundoUsuario = true });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.OverrideAsync(new OverrideTriajeCmd(ep, 2, "Justificacion suficiente", m.Profesional, Guid.NewGuid()), true));

        Assert.Equal(TriajeService.MsgOverrideSegundoUsuario, ex.Message);
        Assert.Contains("Autorizaciones", ex.Message);
        Assert.Single(await m.K.Triaje.ListarPorEpisodioAsync(ep));
    }

    [Fact]
    public async Task Campos_faltantes_rechazan_con_la_lista_y_no_guardan_nada()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.TriarAsync(ep, m.Protocolo, m.Profesional, "{\"spo2\":\"97\"}"));

        Assert.Contains("glasgow", ex.Message);
        Assert.Contains("fc", ex.Message);
        Assert.Empty(await m.K.Triaje.ListarPorEpisodioAsync(ep));
        Assert.Equal(EpisodioEstado.Arrived, m.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Protocolo_no_aprobado_rechaza_salvo_que_la_politica_de_la_sede_lo_permita()
    {
        var m = await MontarAsync(aprobado: false);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.TriarAsync(ep, m.Protocolo, m.Profesional));
        Assert.Contains("no esta aprobado", ex.Message);

        await m.K.PoliticaAsync(m.Suc.Id, p => p with { PermitirProtocoloNoAprobado = true });
        var t = await m.K.TriarAsync(ep, m.Protocolo, m.Profesional);
        Assert.Equal(5, t.NivelFinal);
    }

    [Fact]
    public async Task El_protocolo_se_resuelve_por_la_sede_de_la_unidad_C4()
    {
        var m = await MontarAsync();
        var otra = m.K.Sucursal("PAL", "PALMIRA");
        var (unidadPal, _) = await m.K.UnidadAsync(otra, "URP");
        var protPal = m.K.Protocolo(otra.Id);
        var epCali = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "1001");
        var epPal = await m.K.LlegadoAsync(otra.Id, unidadPal, "1002");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.TriarAsync(epCali, protPal, m.Profesional));
        Assert.Contains("no es el vigente de la sede", ex.Message);

        Assert.Equal(m.Protocolo, (await m.K.TriarAsync(epCali, m.Protocolo, m.Profesional)).ProtocoloVersionId);
        Assert.Equal(protPal, (await m.K.TriarAsync(epPal, protPal, m.Profesional)).ProtocoloVersionId);
        // Disponibles: la propia de la sede gana a la del tenant; Pediatria solo si tiene version propia.
        m.K.Protocolo(null, PoblacionTriaje.Pediatria, codigo: "PED");
        var epNuevo = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "1003");
        var disp = await m.K.Triaje.ProtocolosDisponiblesAsync(epNuevo);
        Assert.Equal(new[] { PoblacionTriaje.General, PoblacionTriaje.Pediatria }, disp.Select(d => d.Poblacion).ToArray());
        Assert.Equal(m.Protocolo, disp[0].Id);
    }

    [Fact]
    public async Task Reglas_de_estado_y_hora_C8()
    {
        var m = await MontarAsync();
        var pre = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("2000").Id);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.TriarAsync(pre.Episodio.Id, m.Protocolo, m.Profesional));
        Assert.Contains("registra la llegada", ex.Message);

        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.TriarAsync(ep, m.Protocolo, m.Profesional, tipo: TriajeTipo.Reevaluacion));                       // sin inicial
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.TriarAsync(ep, m.Protocolo, m.Profesional, ocurrido: Kit.Ahora.AddMinutes(2)));                    // futura (+1 min de tolerancia)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.TriarAsync(ep, m.Protocolo, m.Profesional, ocurrido: Kit.Ahora.AddMinutes(-1)));                   // antes de la llegada
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.TriarAsync(ep, m.Protocolo, Guid.NewGuid()));                                                       // sin profesional
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.TriarAsync(ep, m.Protocolo, m.Profesional, tipo: TriajeTipo.Override));
        var t = await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, ocurrido: Kit.Ahora.AddSeconds(30));
        Assert.Equal(Kit.Ahora.AddSeconds(30), t.OcurridoEn);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.TriarAsync(ep, m.Protocolo, m.Profesional));   // segundo inicial
    }

    [Fact]
    public async Task Un_NN_y_un_NN_con_reconciliacion_pendiente_se_pueden_triar()
    {
        var m = await MontarAsync();
        var nn = await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true);
        await m.K.Urgencias.SolicitarReconciliacionAsync(nn.Episodio.Id, m.K.Paciente("3000").Id, "Familiar trae documento", true);

        var t = await m.K.TriarAsync(nn.Episodio.Id, m.Protocolo, m.Profesional);

        Assert.Equal(EpisodioEstado.Triaged, m.K.Episodio(nn.Episodio.Id).Estado);
        Assert.Equal(1, t.Secuencia);
    }

    [Fact]
    public async Task Sin_permiso_de_triaje_no_registra_ni_previsualiza_ni_toca_signos()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarAsync(new RegistrarTriajeCmd(ep, m.Protocolo, Kit.Respuestas(), m.Profesional, null, TriajeTipo.Inicial), false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.PrevisualizarAsync(m.Protocolo, Kit.Respuestas(), false));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarSignoAsync(new RegistrarSignoCmd(ep, SignoVitalTipo.Temperatura, 37m, null, m.Profesional), false));

        var prev = await m.K.Triaje.PrevisualizarAsync(m.Protocolo, "{\"glasgow\":\"7\"}", true);
        Assert.Equal(1, prev.Nivel);
        Assert.Contains("fc", prev.CamposFaltantes);
        Assert.Empty(await m.K.Triaje.ListarPorEpisodioAsync(ep));
    }

    [Fact]
    public async Task Signos_sueltos_aceptan_cero_rechazan_negativo_y_se_anulan_con_motivo_C11()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        var eva = await m.K.Triaje.RegistrarSignoAsync(new RegistrarSignoCmd(ep, SignoVitalTipo.DolorEva, 0m, null, m.Profesional), true);
        Assert.Equal((0m, "EVA", Kit.Ahora), (eva.Valor, eva.Unidad, eva.TomadoEn));
        var glu = await m.K.Triaje.RegistrarSignoAsync(new RegistrarSignoCmd(ep, SignoVitalTipo.Glucometria, 98m, null, m.Profesional), true);
        Assert.Equal("mg/dL", glu.Unidad);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarSignoAsync(new RegistrarSignoCmd(ep, SignoVitalTipo.Temperatura, -1m, null, m.Profesional), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarSignoAsync(new RegistrarSignoCmd(ep, SignoVitalTipo.Otro, 1m, null, m.Profesional), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarSignoAsync(new RegistrarSignoCmd(ep, SignoVitalTipo.Peso, 70m, Kit.Ahora.AddMinutes(-5), m.Profesional), true));

        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.AnularSignoAsync(glu.Id, "mal", true));
        await m.K.Triaje.AnularSignoAsync(glu.Id, "Glucometro sin calibrar", true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.AnularSignoAsync(glu.Id, "Glucometro sin calibrar", true));

        var lista = await m.K.Triaje.ListarSignosAsync(ep);
        Assert.Equal(2, lista.Count);   // sin DELETE: el anulado sigue visible
        Assert.True(lista.Single(s => s.Id == glu.Id).Anulado);
        Assert.Equal(1, m.K.Auditorias("urgencias.signo.registrar", eva.Id));
        Assert.Equal(1, m.K.Auditorias("urgencias.signo.anular", glu.Id));
    }

    [Fact]
    public async Task Aislamiento_por_tenant()
    {
        var db = Guid.NewGuid().ToString();
        var a = await MontarAsync(db, Kit.TenantA);
        var ep = await a.K.LlegadoAsync(a.Suc.Id, a.Unidad);
        await a.K.TriarAsync(ep, a.Protocolo, a.Profesional);
        var b = new Kit(Kit.TenantB, db);

        Assert.Empty(await b.Triaje.ListarPorEpisodioAsync(ep));
        Assert.Null(await b.Triaje.GetVigenteAsync(ep));
        Assert.Empty(await b.Triaje.ListarSignosAsync(ep));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            b.Triaje.RegistrarAsync(new RegistrarTriajeCmd(ep, a.Protocolo, Kit.Respuestas(), a.Profesional, null, TriajeTipo.Reevaluacion), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Triaje.PrevisualizarAsync(a.Protocolo, Kit.Respuestas(), true));
    }

    [Fact]
    public async Task Lista_y_detalle_traen_el_nivel_y_filtran_por_nivel()
    {
        var m = await MontarAsync();
        var e2 = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "1001");
        var e5 = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "1002");
        await m.K.TriarAsync(e2, m.Protocolo, m.Profesional, Kit.Respuestas(spo2: 85));
        await m.K.TriarAsync(e5, m.Protocolo, m.Profesional);

        var d = (await m.K.Urgencias.GetAsync(e2))!;
        Assert.Equal((2, "Emergencia", "#ea580c"), (d.Nivel!.NivelFinal, d.Nivel.Nombre, d.Nivel.Color));
        var criticos = await m.K.Urgencias.ListarAsync(new UrgenciasFiltro(m.Suc.Id, null, null, null, 2, null, null, null));
        Assert.Equal(e2, Assert.Single(criticos.Items).Episodio.Id);
        var leves = await m.K.Urgencias.ListarAsync(new UrgenciasFiltro(m.Suc.Id, null, null, 4, null, null, null, null));
        Assert.Equal(e5, Assert.Single(leves.Items).Episodio.Id);
    }

    [Fact]
    public async Task Cancelar_el_episodio_cancela_reevaluaciones_y_cierra_sus_alertas()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional);
        // Triaged -> Cancelled no es transicion de la 8.1: se cancela el que sigue en Arrived. Se usa otro episodio.
        var otro = await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("4000").Id);
        using (var db = m.K.Nuevo())
        {
            db.AlertasClinicas.Add(new AlertaClinica { TenantId = Kit.TenantA, Modulo = AlertaModulo.Urgencias, Tipo = UrgenciasAlertaTipos.NnProlongado,
                Titulo = "x", EpisodioId = otro.Episodio.Id, CreadaEn = Kit.Ahora });
            db.ReevaluacionesProgramadas.Add(new ReevaluacionProgramada { TenantId = Kit.TenantA, EpisodioId = otro.Episodio.Id, TriajeOrigenId = Guid.NewGuid(),
                VenceEn = Kit.Ahora.AddMinutes(30) });
            await db.SaveChangesAsync();
        }

        await m.K.Urgencias.CancelarAsync(otro.Episodio.Id, "Se retiro antes del triaje");

        Assert.All(m.K.AlertasDb(otro.Episodio.Id), a => Assert.Equal(("Episodio cancelado: Se retiro antes del triaje", AlertaEstado.Cerrada), (a.CerradaMotivo, a.Estado)));   // R-fix H-R-11
        Assert.Equal(ReevaluacionEstado.Cancelada, Assert.Single(m.K.ReevaluacionesDb(otro.Episodio.Id)).Estado);
        Assert.Equal(ReevaluacionEstado.Pendiente, Assert.Single(m.K.ReevaluacionesDb(ep)).Estado);   // el otro episodio no se toca
    }
}
