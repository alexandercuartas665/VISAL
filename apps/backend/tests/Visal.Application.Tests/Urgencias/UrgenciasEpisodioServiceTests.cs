using Microsoft.EntityFrameworkCore;
using Visal.Application.Tests.Common;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>Capa 8 Ola 3A (doc 5 + alcance aprobado P1-P10, B1-B9): prealerta, llegada, NN, box, datos, reconciliacion.</summary>
public sealed class UrgenciasEpisodioServiceTests
{
    private static Kit NuevoKit() => new(Kit.TenantA, Guid.NewGuid().ToString());

    [Fact]
    public async Task Prealerta_con_paciente_crea_Planned_con_ingreso_numero_y_unidad()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var pac = k.Paciente();

        var d = await k.PrealertaAsync(suc.Id, unidad, pac.Id);

        Assert.Equal(EpisodioEstado.Planned, d.Episodio.Estado);
        Assert.Equal(EpisodioTipo.Urgencias, d.Episodio.Tipo);
        Assert.Matches(@"^URG-SCL-\d{4}-\d{5}$", d.Episodio.Numero);   // B6: siempre via IEpisodioNumeroService
        Assert.Equal(unidad, d.Episodio.UnidadActualId);                // P2 (a)
        Assert.Null(d.Episodio.UbicacionActualId);
        Assert.False(d.Episodio.EsNn);
        Assert.Equal(Kit.Ahora, d.Ingreso.PrealertaEn);
        Assert.Equal(15, d.Ingreso.EtaMinutos);
        Assert.Equal("ABC123", d.Ingreso.AmbulanciaPlaca);
        Assert.Equal(MecanismoLlegada.AmbulanciaMedicalizada, d.Ingreso.MecanismoLlegada);
        Assert.Null(d.Ingreso.LlegadaEn);
        Assert.Equal(36, d.Edad);
        Assert.Equal(1, k.Auditorias("urgencias.prealerta.crear", d.Episodio.Id));
    }

    [Fact]
    public async Task Prealerta_sin_paciente_crea_NN_provisional_unico()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);

        var a = await k.PrealertaAsync(suc.Id, unidad, null, "Mujer joven, chaqueta roja");
        var b = await k.PrealertaAsync(suc.Id, unidad);

        Assert.True(a.Episodio.EsNn);
        Assert.Equal("NN", a.TipoDocumento);
        Assert.Matches(@"^NN-\d{4}-00001$", a.NumeroDocumento!);
        Assert.Equal(a.NumeroDocumento, a.Episodio.NnTemporalId);
        Assert.Equal("NN Mujer joven, chaqueta roja", a.PacienteNombre);
        Assert.Matches(@"^NN-\d{4}-00002$", b.NumeroDocumento!);
        Assert.NotEqual(a.PacienteId, b.PacienteId);
        Assert.Equal(2, k.Auditorias("urgencias.nn.crear_provisional"));
    }

    [Fact]
    public async Task Unidad_invalida_se_rechaza_sin_crear_nada()
    {
        var k = NuevoKit();
        var (cali, popayan) = (k.Sucursal(), k.Sucursal("POP", "POPAYAN"));
        var (urgCali, boxesCali) = await k.UnidadAsync(cali);
        var (hosCali, _) = await k.UnidadAsync(cali, "HOS", LocationServicio.Hospitalizacion);
        var pac = k.Paciente();

        var otraSede = await Assert.ThrowsAsync<InvalidOperationException>(() => k.PrealertaAsync(popayan.Id, urgCali, pac.Id));
        Assert.Contains("no pertenece a la sede", otraSede.Message);
        var noUrg = await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(cali.Id, hosCali, pac.Id));
        Assert.Contains("no es una unidad de urgencias", noUrg.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(cali.Id, boxesCali[0], pac.Id));   // un box no es unidad
        using var db = k.Nuevo();
        Assert.Equal(0, await db.Episodios.CountAsync());
    }

    [Fact]
    public async Task Llegada_de_prealerta_pasa_a_Arrived_y_conserva_datos_de_la_prealerta()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var pac = k.Paciente();
        var adm = k.Profesional();
        var pre = await k.PrealertaAsync(suc.Id, unidad, pac.Id);

        k.Clock.Now = Kit.Ahora.AddMinutes(20);
        var antes = await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, pac.Id, pre.Episodio.Id, Kit.Ahora.AddMinutes(-5)));
        Assert.Contains("anterior a la prealerta", antes.Message);
        var futura = await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, pac.Id, pre.Episodio.Id, Kit.Ahora.AddHours(2)));
        Assert.Contains("futura", futura.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, pac.Id, pre.Episodio.Id, motivo: "x"));

        var d = await k.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(pre.Episodio.Id, suc.Id, unidad, pac.Id, false, null, "Trauma de craneo",
            MecanismoLlegada.AmbulanciaMedicalizada, Kit.Ahora.AddMinutes(18), null, null, null, true, false, adm.Id));

        Assert.Equal(pre.Episodio.Id, d.Episodio.Id);
        Assert.Equal(EpisodioEstado.Arrived, d.Episodio.Estado);
        Assert.Equal(Kit.Ahora.AddMinutes(18), d.Ingreso.LlegadaEn);   // P3: hora declarada
        Assert.Equal(Kit.Ahora, d.Episodio.FechaInicio);                // P3: FechaInicio como 8.1 (hora de la prealerta)
        Assert.Equal(Kit.Ahora, d.Ingreso.PrealertaEn);
        Assert.Equal("ABC123", d.Ingreso.AmbulanciaPlaca);              // se conserva de la prealerta
        Assert.Equal("Trauma de craneo", d.Ingreso.MotivoConsulta);
        Assert.True(d.Ingreso.MenorSinAcompanante);
        Assert.Single(await k.Episodios.ListarParticipantesAsync(d.Episodio.Id, true));
        Assert.Equal(1, k.Auditorias("urgencias.llegada", d.Episodio.Id));
        Assert.Equal(1, k.Auditorias("episodio.estado", d.Episodio.Id));
        // Ya no es prealerta.
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, pac.Id, pre.Episodio.Id));
    }

    [Fact]
    public async Task Prealerta_NN_que_llega_identificada_cambia_de_paciente_e_inactiva_el_provisional()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var real = k.Paciente("5555");
        var pre = await k.PrealertaAsync(suc.Id, unidad);
        var provisional = pre.PacienteId;

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, provisional, pre.Episodio.Id));   // el mismo NN
        var otroNn = k.Paciente("NN-X", "NN");
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, otroNn.Id, pre.Episodio.Id));

        var d = await k.LlegadaAsync(suc.Id, unidad, real.Id, pre.Episodio.Id);

        Assert.Equal(real.Id, d.PacienteId);
        Assert.False(d.Episodio.EsNn);
        Assert.Null(d.Episodio.NnTemporalId);
        Assert.Equal(EpisodioEstado.Arrived, d.Episodio.Estado);
        Assert.False(k.PacienteDb(provisional).Activo);
        Assert.True(k.PacienteDb(real.Id).Activo);
        Assert.Equal(1, k.Auditorias("urgencias.prealerta.identificar", d.Episodio.Id));
    }

    [Fact]
    public async Task Prealerta_identificada_no_cambia_de_paciente_al_llegar()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var (p1, p2) = (k.Paciente("1"), k.Paciente("2"));
        var pre = await k.PrealertaAsync(suc.Id, unidad, p1.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, p2.Id, pre.Episodio.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, null, pre.Episodio.Id, esNn: true));
        Assert.Equal(EpisodioEstado.Planned, k.Episodio(pre.Episodio.Id).Estado);
    }

    private const string MsgD49 = "El paciente ya tiene un episodio de urgencias abierto en esta sede.";

    [Fact]
    public async Task D49_un_solo_episodio_no_terminal_por_paciente_y_sede_en_todos_los_caminos()
    {
        var k = NuevoKit();
        var (cali, popayan) = (k.Sucursal(), k.Sucursal("POP", "POPAYAN"));
        var (unidad, _) = await k.UnidadAsync(cali);
        var (unidadPop, _) = await k.UnidadAsync(popayan);

        // Prealerta abierta (Planned) bloquea otra prealerta y la llegada directa.
        var p1 = k.Paciente("1");
        var pre = await k.PrealertaAsync(cali.Id, unidad, p1.Id);
        Assert.Equal(MsgD49, (await Assert.ThrowsAsync<InvalidOperationException>(() => k.PrealertaAsync(cali.Id, unidad, p1.Id))).Message);
        Assert.Equal(MsgD49, (await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(cali.Id, unidad, p1.Id))).Message);

        // Llegada directa abierta (Arrived) bloquea prealerta y otra llegada directa.
        var p2 = k.Paciente("2");
        await k.LlegadaAsync(cali.Id, unidad, p2.Id);
        Assert.Equal(MsgD49, (await Assert.ThrowsAsync<InvalidOperationException>(() => k.PrealertaAsync(cali.Id, unidad, p2.Id))).Message);
        Assert.Equal(MsgD49, (await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(cali.Id, unidad, p2.Id))).Message);

        // Identificacion de una prealerta NN: el paciente real con episodio abierto se rechaza (P1 + D49).
        var nn = await k.PrealertaAsync(cali.Id, unidad);
        Assert.Equal(MsgD49, (await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(cali.Id, unidad, p2.Id, nn.Episodio.Id))).Message);
        Assert.Equal(EpisodioEstado.Planned, k.Episodio(nn.Episodio.Id).Estado);

        // Otra sede si puede; un episodio terminal ya no cuenta; los NN provisionales no chocan entre si.
        await k.LlegadaAsync(popayan.Id, unidadPop, p1.Id);
        await k.Urgencias.CancelarAsync(pre.Episodio.Id, "Prealerta registrada dos veces");
        var reabre = await k.LlegadaAsync(cali.Id, unidad, p1.Id);
        Assert.Equal(EpisodioEstado.Arrived, reabre.Episodio.Estado);
        await k.LlegadaAsync(cali.Id, unidad, null, esNn: true);
        await k.LlegadaAsync(cali.Id, unidad, null, esNn: true);
    }

    [Fact]
    public async Task Llegada_directa_con_paciente_y_llegada_NN()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var pac = k.Paciente();

        var d = await k.LlegadaAsync(suc.Id, unidad, pac.Id, llegadaEn: Kit.Ahora.AddMinutes(-10));
        Assert.Equal(EpisodioEstado.Arrived, d.Episodio.Estado);
        Assert.Equal(Kit.Ahora.AddMinutes(-10), d.Ingreso.LlegadaEn);
        Assert.Null(d.Ingreso.PrealertaEn);
        Assert.Equal("MARIA PEREZ", d.Ingreso.AcompananteNombre);
        Assert.Equal(unidad, d.Episodio.UnidadActualId);
        // 8.1: un abierto por paciente, tipo y sede.
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, pac.Id));

        var nn = await k.LlegadaAsync(suc.Id, unidad, null, esNn: true);
        Assert.True(nn.Episodio.EsNn);
        Assert.Equal("NN Hombre de unos 40 anos", nn.PacienteNombre);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.LlegadaAsync(suc.Id, unidad, null));   // ni paciente ni NN
    }

    [Fact]
    public async Task Ubicar_ocupa_el_box_sin_cambiar_estado_y_mover_deja_el_origen_en_limpieza()
    {
        var k = NuevoKit();
        var (cali, popayan) = (k.Sucursal(), k.Sucursal("POP", "POPAYAN"));
        var (unidad, boxes) = await k.UnidadAsync(cali);
        var (_, boxesPop) = await k.UnidadAsync(popayan);
        var pre = await k.PrealertaAsync(cali.Id, unidad, k.Paciente("1").Id);
        var d = await k.LlegadaAsync(cali.Id, unidad, k.Paciente("2").Id);

        var planned = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.UbicarAsync(new UbicarCmd(pre.Episodio.Id, boxes[0], null)));
        Assert.Contains("Registra la llegada", planned.Message);
        var otraSede = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.UbicarAsync(new UbicarCmd(d.Episodio.Id, boxesPop[0], null)));
        Assert.Contains("otra sede", otraSede.Message);

        var u = await k.Urgencias.UbicarAsync(new UbicarCmd(d.Episodio.Id, boxes[0], "Box de trauma"));
        Assert.Equal(EpisodioEstado.Arrived, u.Episodio.Estado);   // P5
        Assert.Equal(boxes[0], u.BoxLocationId);
        Assert.NotNull(u.BoxCodigo);
        Assert.Equal(LocationEstado.Ocupada, k.Location(boxes[0]).Estado);

        var m = await k.Urgencias.MoverAsync(new MoverBoxCmd(d.Episodio.Id, boxes[1], UbicacionMotivo.Traslado, "Mas cerca de enfermeria"));
        Assert.Equal(boxes[1], m.BoxLocationId);
        Assert.Equal(LocationEstado.Limpieza, k.Location(boxes[0]).Estado);
        Assert.Equal(LocationEstado.Ocupada, k.Location(boxes[1]).Estado);
        Assert.Equal(unidad, m.Episodio.UnidadActualId);
        Assert.Equal(1, k.Auditorias("urgencias.ubicar", d.Episodio.Id));
        Assert.Equal(1, k.Auditorias("urgencias.mover", d.Episodio.Id));

        var sala = await k.Urgencias.LiberarASalaAsync(d.Episodio.Id, "Espera resultados");
        Assert.Null(sala.BoxLocationId);
        Assert.Null(sala.Episodio.UbicacionActualId);
        Assert.Equal(unidad, sala.Episodio.UnidadActualId);   // D5 + P2: sigue en la unidad
        Assert.Equal(LocationEstado.Limpieza, k.Location(boxes[1]).Estado);
        Assert.Equal(1, k.Auditorias("urgencias.liberar", d.Episodio.Id));
    }

    [Fact]
    public async Task Cancelar_prealerta_exige_motivo_y_inactiva_el_NN_provisional()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var pre = await k.PrealertaAsync(suc.Id, unidad);

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.CancelarAsync(pre.Episodio.Id, "no"));   // B3
        Assert.Equal(EpisodioEstado.Planned, k.Episodio(pre.Episodio.Id).Estado);

        var c = await k.Urgencias.CancelarAsync(pre.Episodio.Id, "La ambulancia fue desviada a otra IPS");
        Assert.Equal(EpisodioEstado.Cancelled, c.Episodio.Estado);
        Assert.Equal("La ambulancia fue desviada a otra IPS", k.Episodio(pre.Episodio.Id).MotivoCancelacion);
        Assert.False(k.PacienteDb(pre.PacienteId).Activo);
        Assert.Equal(1, k.Auditorias("episodio.cancelar", pre.Episodio.Id));
        Assert.Equal(1, k.Auditorias("urgencias.nn.inactivar_provisional", pre.PacienteId));

        // Un paciente identificado no se inactiva al cancelar.
        var pac = k.Paciente();
        var pre2 = await k.PrealertaAsync(suc.Id, unidad, pac.Id);
        await k.Urgencias.CancelarAsync(pre2.Episodio.Id, "Prealerta duplicada por error");
        Assert.True(k.PacienteDb(pac.Id).Activo);
    }

    [Fact]
    public async Task Datos_de_ingreso_exigen_nota_auditan_antes_y_despues_y_no_tocan_la_llegada()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var d = await k.LlegadaAsync(suc.Id, unidad, k.Paciente().Id);
        DatosIngresoCmd Cmd(string nota, string? acompanante = "JUAN PEREZ") => new(d.Episodio.Id, "Dolor toracico opresivo", MecanismoLlegada.Policia,
            null, null, "HOSPITAL X", "REM-1", acompanante, "Hermano", "3109998877", false, true, "INPEC", "Llega esposado", nota);

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.ActualizarDatosIngresoAsync(Cmd("ok")));
        var r = await k.Urgencias.ActualizarDatosIngresoAsync(Cmd("Correccion del acompanante"));
        Assert.Equal("JUAN PEREZ", r.Ingreso.AcompananteNombre);
        Assert.Equal("Dolor toracico opresivo", r.Ingreso.MotivoConsulta);
        Assert.True(r.Ingreso.PacientePrivadoLibertad);
        Assert.Equal("INPEC", r.Ingreso.CustodiaEntidad);
        Assert.Equal(d.Ingreso.LlegadaEn, r.Ingreso.LlegadaEn);
        Assert.Equal(1, k.Auditorias("urgencias.datos_ingreso"));
        await k.Urgencias.ActualizarDatosIngresoAsync(Cmd("Sin cambios reales"));   // igual: no audita
        Assert.Equal(1, k.Auditorias("urgencias.datos_ingreso"));
        using var db = k.Nuevo();
        var log = await db.SuperAdminAuditLogs.SingleAsync(a => a.ActionName == "urgencias.datos_ingreso");
        Assert.Contains("MARIA PEREZ", log.PreviousValue);
        Assert.Contains("JUAN PEREZ", log.NewValue);
    }

    [Fact]
    public async Task Reconciliacion_NN_en_dos_pasos_con_usuarios_distintos()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var real = k.Paciente("7777");
        var pre = await k.PrealertaAsync(suc.Id, unidad);

        // En Planned no aplica (P1 identifica al llegar).
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.SolicitarReconciliacionAsync(pre.Episodio.Id, real.Id, "Lo reconoce la familia", true));
        var d = await k.LlegadaAsync(suc.Id, unidad, null, pre.Episodio.Id);
        Assert.True(d.Episodio.EsNn);

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.SolicitarReconciliacionAsync(d.Episodio.Id, real.Id, "Lo reconoce la familia", false));
        k.Tenant.UserId = Kit.UsuarioA;
        var s = await k.Urgencias.SolicitarReconciliacionAsync(d.Episodio.Id, real.Id, "Lo reconoce la familia", true);
        Assert.NotNull(s.ReconciliacionPendiente);
        Assert.Equal(real.Id, s.ReconciliacionPendiente!.PacienteRealId);
        Assert.Equal(Kit.UsuarioA, s.ReconciliacionPendiente.SolicitadoPorUsuarioId);
        Assert.Equal("PACIENTE 7777", s.ReconciliacionPendiente.PacienteRealNombre);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.SolicitarReconciliacionAsync(d.Episodio.Id, real.Id, "Otra vez la familia", true));

        // A no puede confirmar su propia solicitud; B sin permiso tampoco.
        var propia = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.ConfirmarReconciliacionAsync(d.Episodio.Id, true));
        Assert.Contains("segundo usuario", propia.Message);
        k.Tenant.UserId = Kit.UsuarioB;
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.ConfirmarReconciliacionAsync(d.Episodio.Id, false));

        var c = await k.Urgencias.ConfirmarReconciliacionAsync(d.Episodio.Id, true);
        Assert.Equal(real.Id, c.PacienteId);
        Assert.Null(c.ReconciliacionPendiente);
        var e = k.Episodio(d.Episodio.Id);
        Assert.NotNull(e.NnReconciliadoEn);
        Assert.Equal(Kit.UsuarioB, e.NnReconciliadoPorUsuarioId);
        Assert.DoesNotContain(UrgenciasEpisodioService.ClaveReconciliacion, e.DatosExtraJson);
        Assert.False(k.PacienteDb(pre.PacienteId).Activo);
        Assert.Equal(1, k.Auditorias("urgencias.nn.solicitar_reconciliacion", d.Episodio.Id));
        Assert.Equal(1, k.Auditorias("urgencias.nn.confirmar_reconciliacion", d.Episodio.Id));
        Assert.Equal(1, k.Auditorias("episodio.reconciliar_nn", d.Episodio.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.SolicitarReconciliacionAsync(d.Episodio.Id, real.Id, "Ya reconciliado", true));
    }

    [Fact]
    public async Task Solicitud_de_reconciliacion_se_puede_cancelar_con_motivo()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var real = k.Paciente("8888");
        var d = await k.LlegadaAsync(suc.Id, unidad, null, esNn: true);
        await k.Urgencias.SolicitarReconciliacionAsync(d.Episodio.Id, real.Id, "Coincide la cedula encontrada", true);

        k.Tenant.UserId = Kit.UsuarioB;
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.CancelarSolicitudReconciliacionAsync(d.Episodio.Id, "no", true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.CancelarSolicitudReconciliacionAsync(d.Episodio.Id, "La familia se equivoco", false));
        var r = await k.Urgencias.CancelarSolicitudReconciliacionAsync(d.Episodio.Id, "La familia se equivoco", true);
        Assert.Null(r.ReconciliacionPendiente);
        Assert.True(r.Episodio.EsNn);
        Assert.Equal(1, k.Auditorias("urgencias.nn.cancelar_reconciliacion", d.Episodio.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Urgencias.ConfirmarReconciliacionAsync(d.Episodio.Id, true));
    }

    /// <summary>H-C2-2 (cierre Ola 8): el DTO del episodio y la tarjeta del tablero exponen NnReconciliadoEn; EsNn queda como marca
    /// historica y la UI deja de ofrecer la reconciliacion y muestra "NN reconciliado".</summary>
    [Fact]
    public async Task H_C2_2_episodio_y_tarjeta_exponen_NnReconciliadoEn()
    {
        var k = NuevoKit();
        var suc = k.Sucursal();
        var (unidad, _) = await k.UnidadAsync(suc);
        var real = k.Paciente("6666");
        var d = await k.LlegadaAsync(suc.Id, unidad, null, esNn: true);
        Assert.Null(d.NnReconciliadoEn);
        Assert.Null(Assert.Single((await k.Tablero.GetTableroAsync(unidad)).PendientesTriaje).NnReconciliadoEn);

        k.Tenant.UserId = Kit.UsuarioA;
        await k.Urgencias.SolicitarReconciliacionAsync(d.Episodio.Id, real.Id, "Lo reconoce la familia", true);
        Assert.Null((await k.Urgencias.GetAsync(d.Episodio.Id))!.NnReconciliadoEn);
        k.Tenant.UserId = Kit.UsuarioB;
        var c = await k.Urgencias.ConfirmarReconciliacionAsync(d.Episodio.Id, true);

        var e = k.Episodio(d.Episodio.Id);
        Assert.NotNull(e.NnReconciliadoEn);
        Assert.True(c.Episodio.EsNn);
        Assert.Equal(e.NnReconciliadoEn, c.NnReconciliadoEn);
        Assert.Equal(e.NnReconciliadoEn, (await k.Urgencias.GetAsync(d.Episodio.Id))!.NnReconciliadoEn);
        var card = Assert.Single((await k.Tablero.GetTableroAsync(unidad)).PendientesTriaje);
        Assert.Equal((d.Episodio.Id, true, e.NnReconciliadoEn), (card.EpisodioId, card.EsNn, card.NnReconciliadoEn));
    }

    [Fact]
    public async Task Listar_filtra_pagina_y_aisla_por_tenant()
    {
        var nombre = Guid.NewGuid().ToString();
        var a = new Kit(Kit.TenantA, nombre);
        var b = new Kit(Kit.TenantB, nombre);
        var sucA = a.Sucursal();
        var (uniA, _) = await a.UnidadAsync(sucA);
        var (uniA2, _) = await a.UnidadAsync(sucA, "URG2");
        var sucB = b.Sucursal();
        var (uniB, _) = await b.UnidadAsync(sucB);
        var p1 = await a.LlegadaAsync(sucA.Id, uniA, a.Paciente("111").Id);
        var p2 = await a.PrealertaAsync(sucA.Id, uniA2, a.Paciente("222").Id);
        var p3 = await a.LlegadaAsync(sucA.Id, uniA, a.Paciente("333").Id);
        await a.Urgencias.CancelarAsync(p3.Episodio.Id, "Se fue antes del triaje");
        var pb = await b.LlegadaAsync(sucB.Id, uniB, b.Paciente("111").Id);

        var todos = await a.Urgencias.ListarAsync(new UrgenciasFiltro(null, null, null, null, null, null, null, null, SoloAbiertos: false));
        Assert.Equal(3, todos.Total);
        Assert.DoesNotContain(todos.Items, x => x.Episodio.Id == pb.Episodio.Id);   // B1
        var abiertos = await a.Urgencias.ListarAsync(new UrgenciasFiltro(null, null, null, null, null, null, null, null));
        Assert.Equal(2, abiertos.Total);
        var porUnidad = await a.Urgencias.ListarAsync(new UrgenciasFiltro(null, uniA2, null, null, null, null, null, null));
        Assert.Equal(p2.Episodio.Id, Assert.Single(porUnidad.Items).Episodio.Id);
        var porTexto = await a.Urgencias.ListarAsync(new UrgenciasFiltro(null, null, null, null, null, null, null, "paciente 111", SoloAbiertos: false));
        Assert.Equal(p1.Episodio.Id, Assert.Single(porTexto.Items).Episodio.Id);
        var porNumero = await a.Urgencias.ListarAsync(new UrgenciasFiltro(null, null, null, null, null, null, null, p2.Episodio.Numero.ToLowerInvariant()));
        Assert.Single(porNumero.Items);
        var pagina = await a.Urgencias.ListarAsync(new UrgenciasFiltro(null, null, null, null, null, null, null, null, false, 2, 2));
        Assert.Equal(3, pagina.Total);
        Assert.Single(pagina.Items);
        var estados = await a.Urgencias.ListarAsync(new UrgenciasFiltro(null, null, [EpisodioEstado.Planned], null, null, null, null, null));
        Assert.Equal(p2.Episodio.Id, Assert.Single(estados.Items).Episodio.Id);

        Assert.Null(await b.Urgencias.GetAsync(p1.Episodio.Id));                          // B1
        Assert.NotNull(await a.Urgencias.GetAsync(p1.Episodio.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Urgencias.UbicarAsync(new UbicarCmd(p1.Episodio.Id, uniB, null)));
    }
}
