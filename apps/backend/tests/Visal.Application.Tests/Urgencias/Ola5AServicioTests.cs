using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Application.Tests.Common;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 5A (alcance aprobado por nivel4 con F1-F13): inicio de atencion (F1, D46/F9), HC con EpisodioId (IMP-05, F2),
/// codigos (F3 D24, F4 D29, F5 notificador, F11), saturacion (F6, F10), pasos 5/7/8 del worker y aislamiento (F12).
/// InMemory no tiene transacciones: el indice unico real y la composicion en Postgres van en Visal.Integration.Tests.
/// </summary>
public sealed class Ola5AServicioTests
{
    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Profesional, Guid Medico);

    private static async Task<Montaje> MontarAsync(string? dbName = null, Guid? tenantId = null, int boxes = 3)
    {
        var k = new Kit(tenantId ?? Kit.TenantA, dbName ?? Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s, boxes: boxes);
        return new Montaje(k, s, u, b, k.Profesional("ENFERMERA").Id, k.Profesional("MEDICO URGENCIAS").Id);
    }

    private const string Checklist = """{"Sepsis":[{"hito":"toma_lactato","objetivoMin":60,"obligatorio":true},{"hito":"antibiotico","objetivoMin":60,"obligatorio":false}]}""";

    /// <summary>Protocolo del kit con regla codigosSugeridos para Sepsis (fc &gt; 120).</summary>
    private static readonly string DefinicionConSepsis = Kit.Definicion.Replace("\"modoResolucion\"",
        "\"codigosSugeridos\":[{\"codigo\":\"Sepsis\",\"cuando\":{\"campo\":\"fc\",\"op\":\">\",\"valor\":120}}],\"modoResolucion\"");

    private static void Tipos(Kit k, params (string Codigo, bool RequiereEpisodio, bool Activo)[] tipos)
    {
        using var db = k.Nuevo();
        foreach (var t in tipos)
            db.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = k.Tenant.TenantId!.Value, Codigo = t.Codigo, Nombre = t.Codigo.ToUpperInvariant(), RequiereEpisodio = t.RequiereEpisodio, Activo = t.Activo,
            });
        db.SaveChanges();
    }

    private static void TiposBase(Kit k) => Tipos(k, ("Sepsis", true, true), ("Trauma", true, true), ("Desastre", false, true), ("Viejo", true, false));

    private static Task<CodigoActivacionDto> ActivarAsync(Montaje m, Guid ep, string tipo = "Sepsis", string? obs = null, Guid? location = null,
        AlertaModulo modulo = AlertaModulo.Urgencias, string alertaTipo = UrgenciasAlertaTipos.CodigoActivado, bool permiso = true) =>
        m.K.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, tipo, location, modulo, alertaTipo, obs), permiso);

    private static string? NuevoValor(Kit k, string accion, Guid entidad)
    {
        using var db = k.Nuevo();
        return db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion && a.EntityId == entidad).Select(a => a.NewValue).FirstOrDefault();
    }

    private static void EstadoBox(Kit k, Guid box, LocationEstado estado)
    {
        using var db = k.Nuevo();
        db.Locations.First(l => l.Id == box).Estado = estado;
        db.SaveChanges();
    }

    // ---------- F1 / F9: iniciar atencion ----------

    [Fact]
    public async Task F1_iniciar_atencion_desde_triaged_cancela_reevaluaciones_y_cierra_alertas_de_espera()
    {
        var m = await MontarAsync();
        var prot = m.K.Protocolo(m.Suc.Id);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, prot, m.Profesional, Kit.Respuestas(glasgow: 7));   // N1 critico, objetivo 0
        m.K.Clock.Now = Kit.Ahora.AddMinutes(10);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Contains(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.CriticoSinUbicacion && a.Estado != AlertaEstado.Cerrada);

        var dto = await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);

        Assert.Equal(EpisodioEstado.InProgress, dto.Episodio.Estado);
        Assert.Equal("MEDICO URGENCIAS", dto.MedicoTratanteNombre);
        Assert.All(m.K.ReevaluacionesDb(ep), r => Assert.NotEqual(ReevaluacionEstado.Pendiente, r.Estado));
        Assert.All(m.K.AlertasDb(ep).Where(a => a.Tipo is UrgenciasAlertaTipos.CriticoSinUbicacion or UrgenciasAlertaTipos.TiempoObjetivoExcedido),
            a => Assert.Equal(AlertaEstado.Cerrada, a.Estado));
        var audit = NuevoValor(m.K, "urgencias.atencion_iniciar", ep)!;
        Assert.Contains("\"conBox\":false", audit);
        Assert.Contains("\"sinTriaje\":false", audit);
    }

    [Fact]
    public async Task F1_con_seguir_reevaluando_no_cancela_y_las_reglas_de_estado_y_permiso()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { SeguirReevaluandoEnAtencion = true });
        var prot = m.K.Protocolo(m.Suc.Id);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, prot, m.Profesional, Kit.Respuestas(spo2: 85));
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[0], null));

        var sinPermiso = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, false));
        Assert.Contains("urgencias.atender", sinPermiso.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.IniciarAtencionAsync(ep, Guid.Empty, true));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);

        Assert.Single(m.K.ReevaluacionesDb(ep), r => r.Estado == ReevaluacionEstado.Pendiente);
        Assert.Contains("\"conBox\":true", NuevoValor(m.K, "urgencias.atencion_iniciar", ep)!);
        var otraVez = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true));
        Assert.Contains("ya esta en atencion", otraVez.Message);
        var pre = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("2000").Id);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.IniciarAtencionAsync(pre.Episodio.Id, m.Medico, true));
    }

    [Fact]
    public async Task F9_critico_sin_triaje_arrived_a_inprogress_y_triaje_inicial_despues_sin_cambiar_estado()
    {
        var m = await MontarAsync();
        var prot = m.K.Protocolo(m.Suc.Id);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        Assert.Contains("\"sinTriaje\":true", NuevoValor(m.K, "urgencias.atencion_iniciar", ep)!);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(3);
        var t = await m.K.TriarAsync(ep, prot, m.Profesional, Kit.Respuestas(glasgow: 6));

        Assert.Equal(1, t.NivelFinal);
        var dto = (await m.K.Urgencias.GetAsync(ep))!;
        Assert.Equal(EpisodioEstado.InProgress, dto.Episodio.Estado);
        Assert.Equal(1, dto.Nivel!.NivelFinal);
        Assert.Equal("MEDICO URGENCIAS", dto.MedicoTratanteNombre);
        Assert.Empty(m.K.ReevaluacionesDb(ep));   // politica por defecto: no sigue reevaluando en atencion
        // Una segunda "inicial" sigue rechazada: ya hay triaje.
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.TriarAsync(ep, prot, m.Profesional));
    }

    [Fact]
    public async Task O1_nota_de_la_transicion_lleva_la_hora_del_triaje()
    {
        var m = await MontarAsync();
        var prot = m.K.Protocolo(m.Suc.Id);
        var ep = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, m.K.Paciente().Id, llegadaEn: Kit.Ahora.AddMinutes(-30))).Episodio.Id;
        await m.K.TriarAsync(ep, prot, m.Profesional, ocurrido: Kit.Ahora.AddMinutes(-20));   // 14:40 UTC = 09:40 Colombia
        using var db = m.K.Nuevo();
        var motivos = db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == "episodio.estado" && a.EntityId == ep).Select(a => a.Reason).ToList();
        Assert.Contains("Triaje inicial (hora del triaje 09:40)", motivos);
    }

    // ---------- F2 / IMP-05: HC con EpisodioId ----------

    private static HistoriaClinicaService Hc(Kit k) =>
        new(k.Tenant, new AuditWriter(k.Db), null!, null!, null!, null!, null!, null!, k.Factory, k.Clock);

    private static Guid Formato(Kit k)
    {
        using var db = k.Nuevo();
        var f = new FormDefinition { TenantId = k.Tenant.TenantId!.Value, Codigo = "HC-URG-" + Guid.NewGuid().ToString("N")[..6], Nombre = "HC urgencias", Tipo = "HC" };
        db.FormDefinitions.Add(f);
        db.SaveChanges();
        return f.Id;
    }

    private static CrearHistoriaRequest Req(Guid paciente, Guid formato, Guid? episodio) =>
        new(paciente, formato, "{}", "MEDICO URGENCIAS", null, "01", "URGENCIAS", "10", "NO APLICA", "13", "ENFERMEDAD GENERAL", EpisodioId: episodio);

    [Fact]
    public async Task F2_hc_con_episodio_del_mismo_paciente_se_vincula_y_sin_episodio_queda_igual()
    {
        var m = await MontarAsync();
        var pac = m.K.Paciente("3000");
        var ep = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac.Id)).Episodio.Id;
        var f = Formato(m.K);
        var hc = Hc(m.K);

        var conEpisodio = await hc.CrearAsync(Req(pac.Id, f, ep), Kit.UsuarioA);
        var sinEpisodio = await hc.CrearAsync(Req(pac.Id, f, null), Kit.UsuarioA);

        using var db = m.K.Nuevo();
        Assert.Equal(ep, db.HistoriasClinicas.AsNoTracking().Single(h => h.Id == conEpisodio.Id).EpisodioId);
        Assert.Null(db.HistoriasClinicas.AsNoTracking().Single(h => h.Id == sinEpisodio.Id).EpisodioId);   // regresion: flujo de siempre
        Assert.NotNull((await m.K.Urgencias.GetAsync(ep))!.HistoriaAbiertaId);
    }

    [Fact]
    public async Task F2_hc_rechaza_otro_paciente_nn_sin_reconciliar_prealerta_y_otro_tenant()
    {
        var nombre = Guid.NewGuid().ToString();
        var m = await MontarAsync(nombre);
        var pac = m.K.Paciente("3100");
        var otro = m.K.Paciente("3101");
        var ep = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac.Id)).Episodio.Id;
        var nn = await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true);
        var pre = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, otro.Id);
        var f = Formato(m.K);
        var hc = Hc(m.K);

        Assert.Contains("otro paciente", (await Assert.ThrowsAsync<InvalidOperationException>(() => hc.CrearAsync(Req(otro.Id, f, ep), Kit.UsuarioA))).Message);
        Assert.Contains("NN", (await Assert.ThrowsAsync<InvalidOperationException>(() => hc.CrearAsync(Req(nn.PacienteId, f, nn.Episodio.Id), Kit.UsuarioA))).Message);
        Assert.Contains("no esta abierto", (await Assert.ThrowsAsync<InvalidOperationException>(() => hc.CrearAsync(Req(otro.Id, f, pre.Episodio.Id), Kit.UsuarioA))).Message);

        // F12: el episodio de otro tenant no existe para este.
        var b = await MontarAsync(nombre, Kit.TenantB);
        var pacB = b.K.Paciente("3100");
        var fB = Formato(b.K);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Hc(b.K).CrearAsync(Req(pacB.Id, fB, ep), Kit.UsuarioA));
        Assert.Contains("no existe", ex.Message);
    }

    // ---------- F11 / F3: codigos ----------

    [Fact]
    public async Task F11_activar_unico_por_tipo_checklist_foto_y_alerta_critica_con_modulo_del_comando()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { CodigosChecklistJson = Checklist });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        var c = await ActivarAsync(m, ep, modulo: AlertaModulo.Hospitalizacion, alertaTipo: "hos.codigo_activado");
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { CodigosChecklistJson = null });   // la foto no cambia

        Assert.True(c.Activo);
        Assert.Equal(m.Unidad, c.UnidadLocationId);
        Assert.Equal(new[] { "toma_lactato", "antibiotico" }, (await m.K.Codigos.ListarPorEpisodioAsync(ep)).Single().Checklist.Select(i => i.Hito).ToArray());
        var alerta = Assert.Single(m.K.AlertasDb(ep), a => a.ReferenciaId == c.Id);
        Assert.Equal((AlertaModulo.Hospitalizacion, "hos.codigo_activado", AlertaSeveridad.Critica), (alerta.Modulo, alerta.Tipo, alerta.Severidad));
        var dup = await Assert.ThrowsAsync<InvalidOperationException>(() => ActivarAsync(m, ep));
        Assert.Equal(CodigoActivacionService.MsgYaActivo("SEPSIS"), dup.Message);
        Assert.Equal(1, m.K.Auditorias("urgencias.codigo_activar", c.Id));
    }

    [Fact]
    public async Task F11_tipo_inexistente_inactivo_requiere_episodio_y_permiso()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        Assert.Contains("no existe", (await Assert.ThrowsAsync<InvalidOperationException>(() => ActivarAsync(m, ep, "Fantasma"))).Message);
        Assert.Contains("inactivo", (await Assert.ThrowsAsync<InvalidOperationException>(() => ActivarAsync(m, ep, "Viejo"))).Message);
        Assert.Contains("de unidad", (await Assert.ThrowsAsync<InvalidOperationException>(() => ActivarAsync(m, ep, "Desastre"))).Message);
        Assert.Contains("urgencias.codigos", (await Assert.ThrowsAsync<InvalidOperationException>(() => ActivarAsync(m, ep, permiso: false))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Codigos.ActivarUnidadAsync(m.Unidad, "Sepsis", AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null, true));

        var d = await m.K.Codigos.ActivarUnidadAsync(m.Unidad, "Desastre", AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, "Bus accidentado", true);
        Assert.Null(d.EpisodioId);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Codigos.ActivarUnidadAsync(m.Unidad, "Desastre", AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null, true));
        Assert.Single(m.K.AlertasDb(), a => a.ReferenciaId == d.Id && a.EpisodioId == null && a.UnidadLocationId == m.Unidad);
        Assert.Equal(d.Id, Assert.Single(await m.K.Codigos.ListarDelDiaAsync(m.Unidad)).Id);
    }

    [Fact]
    public async Task F11_hitos_validan_hora_se_ordenan_y_cierran_su_alerta_vencida()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { CodigosChecklistJson = Checklist });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        var c = await ActivarAsync(m, ep);

        Assert.Contains("futura", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Codigos.RegistrarHitoAsync(c.Id, "antibiotico", Kit.Ahora.AddMinutes(2), m.K.Tenant.UserId!.Value, true))).Message);
        Assert.Contains("anterior", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Codigos.RegistrarHitoAsync(c.Id, "antibiotico", Kit.Ahora.AddMinutes(-1), m.K.Tenant.UserId!.Value, true))).Message);

        // Paso 8: a los 61 min los dos hitos estan vencidos -> dos alertas; repetir no duplica.
        m.K.Clock.Now = Kit.Ahora.AddMinutes(61);
        var r = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal((2, 0), (r.HitosVencidos, r.PasosConError));
        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).HitosVencidos);
        var vencidas = m.K.AlertasDb(ep).Where(a => a.Tipo == UrgenciasAlertaTipos.CodigoActivado && a.PayloadJson!.Contains("hitoVencido")).ToList();
        Assert.Equal(2, vencidas.Count);
        Assert.Contains(vencidas, a => a.Severidad == AlertaSeveridad.Critica && a.ReferenciaId == CodigoActivacionService.ReferenciaHito(c.Id, "toma_lactato"));

        await m.K.Codigos.RegistrarHitoAsync(c.Id, "TOMA_LACTATO", Kit.Ahora.AddMinutes(50), m.K.Tenant.UserId!.Value, true);
        var dto = await m.K.Codigos.RegistrarHitoAsync(c.Id, "llamada_uci", Kit.Ahora.AddMinutes(20), m.K.Tenant.UserId!.Value, true);
        Assert.Equal(new[] { "llamada_uci", "toma_lactato" }, dto.Hitos.Select(h => h.Hito).ToArray());   // ordenados por hora, grafia del checklist
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Codigos.RegistrarHitoAsync(c.Id, "toma_lactato", null, m.K.Tenant.UserId!.Value, true));
        Assert.Equal(AlertaEstado.Cerrada, m.K.AlertasDb(ep).Single(a => a.ReferenciaId == CodigoActivacionService.ReferenciaHito(c.Id, "toma_lactato")).Estado);
        Assert.True(dto.Checklist.Single(i => i.Hito == "antibiotico").Vencido);
    }

    [Fact]
    public async Task D23_cerrar_con_hito_obligatorio_sin_marcar_exige_resultado_y_motivo_y_cancelar_exige_motivo()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { CodigosChecklistJson = Checklist });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        var c = await ActivarAsync(m, ep);
        var usuario = m.K.Tenant.UserId!.Value;

        var sinMotivo = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Codigos.CerrarAsync(c.Id, "sin trombolisis", null, usuario, true));
        Assert.Contains("toma_lactato", sinMotivo.Message);
        var cerrado = await m.K.Codigos.CerrarAsync(c.Id, "sin lactato", "Paciente trasladado antes de la toma", usuario, true);
        Assert.False(cerrado.Activo);
        Assert.Equal("sin lactato - Paciente trasladado antes de la toma", cerrado.Resultado);
        Assert.All(m.K.AlertasDb(ep).Where(a => a.ReferenciaId == c.Id), a => Assert.Equal(AlertaEstado.Cerrada, a.Estado));
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Codigos.CancelarAsync(c.Id, "Error de captura", usuario, true));

        var c2 = await ActivarAsync(m, ep);   // cerrado el anterior, se puede volver a activar
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Codigos.CancelarAsync(c2.Id, " ", usuario, true));
        var cancelado = await m.K.Codigos.CancelarAsync(c2.Id, "Activado por error", usuario, true);
        Assert.NotNull(cancelado.CanceladoEn);
        Assert.Empty(await m.K.Codigos.ListarActivosAsync(m.Unidad));
    }

    [Fact]
    public async Task F3_D24_sin_triaje_no_exige_motivo_con_regla_incumplida_exige_motivo_y_sin_regla_nada()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        var protConRegla = m.K.Protocolo(m.Suc.Id, definicion: DefinicionConSepsis);

        // 1) Sin triaje (Arrived): no exige motivo; auditoria sinTriaje.
        var a = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "4001");
        var ca = await ActivarAsync(m, a);
        Assert.Contains("\"sinTriaje\":true", NuevoValor(m.K, "urgencias.codigo_activar", ca.Id)!);

        // 2) Triaje con regla para Sepsis que NO se cumple (fc 80): exige motivo; con motivo pasa como criterio clinico.
        var b = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "4002");
        await m.K.TriarAsync(b, protConRegla, m.Profesional, Kit.Respuestas(fc: 80));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => ActivarAsync(m, b, obs: "corto"));
        Assert.Contains("criterio clinico", ex.Message);
        var cb = await ActivarAsync(m, b, obs: "Hipotension refractaria con foco urinario");
        Assert.Contains("\"criterioClinico\":true", NuevoValor(m.K, "urgencias.codigo_activar", cb.Id)!);

        // Regla cumplida (fc 130): sin motivo.
        var b2 = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "4003");
        await m.K.TriarAsync(b2, protConRegla, m.Profesional, Kit.Respuestas(fc: 130));
        Assert.Contains("\"criterioClinico\":false", NuevoValor(m.K, "urgencias.codigo_activar", (await ActivarAsync(m, b2)).Id)!);

        // 3) Protocolo sin regla para Trauma: sin motivo ni marca.
        var ct3 = await ActivarAsync(m, b2, "Trauma");
        var v = NuevoValor(m.K, "urgencias.codigo_activar", ct3.Id)!;
        Assert.Contains("\"criterioClinico\":false", v);
        Assert.Contains("\"sinTriaje\":false", v);
    }

    // ---------- F4 / D29: reserva del box ----------

    [Fact]
    public async Task F4_D29_trauma_en_prealerta_reserva_la_llegada_ocupa_y_cancelar_libera()
    {
        var m = await MontarAsync(boxes: 4);
        TiposBase(m.K);
        var usuario = m.K.Tenant.UserId!.Value;

        // Reserva -> llegada ocupa la misma fila.
        var p1 = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("5001").Id);
        await ActivarAsync(m, p1.Episodio.Id, "Trauma", location: m.Boxes[0]);
        Assert.Equal(LocationEstado.Reservada, m.K.Location(m.Boxes[0]).Estado);
        var llegado = await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, p1.Episodio.Id);
        Assert.Equal(LocationEstado.Ocupada, m.K.Location(m.Boxes[0]).Estado);
        Assert.Equal(m.Boxes[0], llegado.BoxLocationId);

        // Cancelar la prealerta libera (8.1) y queda en la bitacora de urgencias.
        var p2 = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("5002").Id);
        await ActivarAsync(m, p2.Episodio.Id, "Trauma", location: m.Boxes[1]);
        await m.K.Urgencias.CancelarAsync(p2.Episodio.Id, "No llego, desviado");
        Assert.Equal(LocationEstado.Disponible, m.K.Location(m.Boxes[1]).Estado);
        Assert.Empty((await m.K.Codigos.ListarPorEpisodioAsync(p2.Episodio.Id)).Where(c => c.Activo));
        Assert.Equal(1, m.K.Auditorias("urgencias.reserva_liberada", p2.Episodio.Id));

        // Cancelar el codigo (unico activo de la prealerta) libera.
        var p3 = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("5003").Id);
        var c3 = await ActivarAsync(m, p3.Episodio.Id, "Trauma", location: m.Boxes[2]);
        await m.K.Codigos.CancelarAsync(c3.Id, "Trauma descartado por el regulador", usuario, true);
        Assert.Equal(LocationEstado.Disponible, m.K.Location(m.Boxes[2]).Estado);
        Assert.Equal(1, m.K.Auditorias("urgencias.reserva_liberada", p3.Episodio.Id));
    }

    [Fact]
    public async Task F4_worker_vence_la_prealerta_y_libera_la_reserva_con_auditoria_y_payload()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        var p = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("5100").Id);   // ETA 15 min
        await ActivarAsync(m, p.Episodio.Id, "Trauma", location: m.Boxes[0]);

        m.K.Clock.Now = Kit.Ahora.AddMinutes(15 + 60 + 1);   // + PrealertaSinLlegadaMin por defecto
        var r = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);

        Assert.Equal((1, 0), (r.PrealertasSinLlegada, r.PasosConError));
        Assert.Equal(LocationEstado.Disponible, m.K.Location(m.Boxes[0]).Estado);
        Assert.Equal(1, m.K.Auditorias("urgencias.reserva_trauma_vencida", p.Episodio.Id));
        var alerta = Assert.Single(m.K.AlertasDb(p.Episodio.Id), a => a.Tipo == UrgenciasAlertaTipos.PrealertaSinLlegada);
        Assert.Contains("\"reservaLiberada\":true", alerta.PayloadJson);
        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).PrealertasSinLlegada);
        Assert.Equal(1, m.K.Auditorias("urgencias.reserva_trauma_vencida", p.Episodio.Id));
    }

    // ---------- F5: notificador best-effort ----------

    [Fact]
    public async Task F5_notificador_que_falla_no_aborta_y_sin_la_politica_no_se_llama()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await ActivarAsync(m, ep);
        Assert.Empty(m.K.Notifier.Enviadas);   // NotificarCodigosWhatsApp = false por defecto

        await m.K.PoliticaAsync(m.Suc.Id, p => p with { NotificarCodigosWhatsApp = true });
        m.K.Notifier.Lanzar = true;
        var c = await ActivarAsync(m, ep, "Trauma");

        Assert.True(c.Activo);
        var n = Assert.Single(m.K.Notifier.Enviadas);
        Assert.Equal((c.Id, "Trauma", m.Suc.Id), (n.CodigoId, n.Tipo, n.SucursalId));
    }

    // ---------- F6 / F10: saturacion ----------

    private static async Task UbicarAsync(Montaje m, string doc, Guid box)
    {
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, doc);
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, box, null));
    }

    [Fact]
    public async Task F10_calculo_excluye_bloqueados_y_mantenimiento_y_cuenta_en_espera()
    {
        var m = await MontarAsync(boxes: 4);
        var prot = m.K.Protocolo(m.Suc.Id);
        EstadoBox(m.K, m.Boxes[3], LocationEstado.Mantenimiento);
        EstadoBox(m.K, m.Boxes[2], LocationEstado.Bloqueada);
        await UbicarAsync(m, "6001", m.Boxes[0]);
        var espera = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "6002");
        await m.K.TriarAsync(espera, prot, m.Profesional);
        await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "6003");   // Arrived: no cuenta en espera

        var c = await m.K.Saturacion.CalcularAsync(m.Unidad);

        Assert.Equal((2, 1, 50m, 1), (c.BoxesActivos, c.BoxesOcupados, c.OcupacionPct, c.PacientesEnEspera));
        Assert.Equal(SaturacionNivel.Verde, c.NivelSugerido);   // 50 < 70 por defecto
        Assert.Null(await m.K.Saturacion.GetVigenteAsync(m.Unidad));   // Verde implicito
    }

    [Fact]
    public async Task F10_declaracion_manual_D40_sube_saltando_D28_baja_de_a_uno_y_F6_rechaza_negra()
    {
        var m = await MontarAsync();
        var usuario = m.K.Tenant.UserId!.Value;
        var sat = m.K.Saturacion;

        Assert.Equal(SaturacionService.MsgNegra, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sat.DeclararAsync(m.Unidad, SaturacionNivel.Negra, "Colapso total", null, usuario, true))).Message);
        Assert.Contains("urgencias.saturacion", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sat.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "Llegada masiva", null, usuario, false))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sat.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "", null, usuario, true));

        var roja = await sat.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "Llegada masiva", ["Abrir consultorio 2", " ", "Llamar turno de apoyo"], usuario, true);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(30);
        Assert.Equal(new[] { "Abrir consultorio 2", "Llamar turno de apoyo" }, roja.Acciones);
        Assert.Contains("escalon", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sat.DeclararAsync(m.Unidad, SaturacionNivel.Verde, "Ya bajo", null, usuario, true))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sat.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "Otra vez", null, usuario, true));
        var amarilla = await sat.DeclararAsync(m.Unidad, SaturacionNivel.Amarilla, "Bajo la demanda", null, usuario, true);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(60);
        await sat.DeclararAsync(m.Unidad, SaturacionNivel.Verde, "Normalidad", null, usuario, true);

        var dia = await sat.ListarDelDiaAsync(m.Unidad);
        Assert.Equal(new[] { SaturacionNivel.Verde, SaturacionNivel.Amarilla, SaturacionNivel.Roja }, dia.Select(e => e.Nivel).ToArray());
        Assert.Single(dia, e => e.Fin is null);
        Assert.Equal(roja.Id, dia.Single(e => e.Nivel == SaturacionNivel.Roja).Id);
        Assert.Equal(AlertaEstado.Cerrada, m.K.AlertasDb().Single(a => a.ReferenciaId == amarilla.Id).Estado);   // la de un nivel ya cerrado
        Assert.Equal(3, m.K.Auditorias("urgencias.saturacion_declarar"));
    }

    [Fact]
    public async Task F10_worker_sube_hasta_roja_baja_de_a_uno_y_negra_solo_sugiere()
    {
        var m = await MontarAsync(boxes: 4);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with
        {
            SaturacionAutomatica = true, SaturacionAmarillaPct = 25, SaturacionRojaPct = 50, SaturacionNegraPct = 100,
        });
        for (var i = 0; i < 4; i++) await UbicarAsync(m, "70" + i, m.Boxes[i]);   // 100% -> sugiere Negra

        var r = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal((1, 0), (r.SaturacionDeclarada, r.PasosConError));
        var vig = (await m.K.Saturacion.GetVigenteAsync(m.Unidad))!;
        Assert.Equal((SaturacionNivel.Roja, true), (vig.Nivel, vig.Automatico));   // nunca Negra (F6)
        Assert.Single(m.K.AlertasDb(), a => a.Tipo == UrgenciasAlertaTipos.SaturacionCambio && a.PayloadJson!.Contains("\"sugerido\":\"Negra\""));
        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).SaturacionDeclarada);   // idempotente
        Assert.Single(m.K.AlertasDb(), a => a.Tipo == UrgenciasAlertaTipos.SaturacionCambio && a.PayloadJson!.Contains("\"sugerido\":\"Negra\""));

        // Se liberan todos los boxes: baja de a un escalon por corrida (D28 en automatico).
        foreach (var e in m.K.Db.Episodios.AsNoTracking().Where(x => x.UbicacionActualId != null).Select(x => x.Id).ToList())
            await m.K.Urgencias.LiberarASalaAsync(e, null);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal(SaturacionNivel.Amarilla, (await m.K.Saturacion.GetVigenteAsync(m.Unidad))!.Nivel);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal(SaturacionNivel.Verde, (await m.K.Saturacion.GetVigenteAsync(m.Unidad))!.Nivel);
        Assert.All(m.K.AlertasDb().Where(a => a.PayloadJson!.Contains("\"sugerido\":\"Negra\"")), a => Assert.Equal(AlertaEstado.Cerrada, a.Estado));
    }

    // ---------- tablero e aislamiento ----------

    [Fact]
    public async Task Tablero_muestra_medico_hc_codigos_y_saturacion()
    {
        var m = await MontarAsync();
        TiposBase(m.K);
        var pac = m.K.Paciente("8001");
        var ep = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac.Id)).Episodio.Id;
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[0], null));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        await Hc(m.K).CrearAsync(Req(pac.Id, Formato(m.K), ep), Kit.UsuarioA);
        await ActivarAsync(m, ep);
        await m.K.Codigos.ActivarUnidadAsync(m.Unidad, "Desastre", AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null, true);
        await m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Amarilla, "Demanda alta", null, m.K.Tenant.UserId!.Value, true);

        var t = await m.K.Tablero.GetTableroAsync(m.Unidad);

        var card = t.Boxes.Single(b => b.LocationId == m.Boxes[0]).Ocupante!;
        Assert.Equal(("MEDICO URGENCIAS", true), (card.MedicoTratanteNombre, card.HcAbierta));
        Assert.Equal(new[] { "Sepsis" }, card.CodigosActivos);
        Assert.Equal(2, t.Contadores.CodigosActivos);
        Assert.Equal(SaturacionNivel.Amarilla, t.SaturacionVigente!.Nivel);
        Assert.Equal(33.33m, t.SaturacionCalculo!.OcupacionPct);
    }

    /// <summary>Ola 5B: un critico atendido sin box (D46) sale en EnAtencionSinBox y en ninguna otra columna; ubicado, pasa al box.</summary>
    [Fact]
    public async Task Ola5B_tablero_lista_en_atencion_sin_box_y_al_ubicarlo_pasa_al_box()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);

        var t = await m.K.Tablero.GetTableroAsync(m.Unidad);
        var card = Assert.Single(t.EnAtencionSinBox!);
        Assert.Equal((ep, "MEDICO URGENCIAS", (int?)null), (card.EpisodioId, card.MedicoTratanteNombre, card.NivelFinal));
        Assert.Empty(t.PendientesTriaje);
        Assert.Empty(t.EnEspera);
        Assert.All(t.Boxes, b => Assert.Null(b.Ocupante));

        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[1], null));
        t = await m.K.Tablero.GetTableroAsync(m.Unidad);
        Assert.Empty(t.EnAtencionSinBox!);
        Assert.Equal(ep, t.Boxes.Single(b => b.LocationId == m.Boxes[1]).Ocupante!.EpisodioId);
    }

    /// <summary>Ola 5B (hallazgo del smoke): el titulo de la alerta no repite "Codigo" cuando el catalogo ya lo trae.</summary>
    [Theory]
    [InlineData("Codigo desastre (multiples victimas)", "Codigo desastre (multiples victimas)")]
    [InlineData("SEPSIS", "Codigo SEPSIS")]
    public void Ola5B_titulo_del_codigo_sin_palabra_repetida(string nombre, string esperado) =>
        Assert.Equal(esperado, CodigoActivacionService.TituloCodigo(nombre));

    [Fact]
    public async Task F12_aislamiento_por_tenant_en_codigos_y_saturacion()
    {
        var nombre = Guid.NewGuid().ToString();
        var a = await MontarAsync(nombre);
        TiposBase(a.K);
        var ep = await a.K.LlegadoAsync(a.Suc.Id, a.Unidad);
        var c = await ActivarAsync(a, ep);
        await a.K.Saturacion.DeclararAsync(a.Unidad, SaturacionNivel.Amarilla, "Demanda alta", null, a.K.Tenant.UserId!.Value, true);

        var b = await MontarAsync(nombre, Kit.TenantB);
        TiposBase(b.K);
        Assert.Empty(await b.K.Codigos.ListarActivosAsync(a.Unidad));
        Assert.Empty(await b.K.Codigos.ListarPorEpisodioAsync(ep));
        Assert.Null(await b.K.Saturacion.GetVigenteAsync(a.Unidad));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ActivarAsync(b, ep));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.K.Codigos.CancelarAsync(c.Id, "Intento ajeno", b.K.Tenant.UserId!.Value, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            b.K.Saturacion.DeclararAsync(a.Unidad, SaturacionNivel.Roja, "Intento ajeno", null, b.K.Tenant.UserId!.Value, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.K.Urgencias.IniciarAtencionAsync(ep, b.Medico, true));
    }
}
