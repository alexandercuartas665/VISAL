using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 R-fix (alcance aprobado por nivel4 2026-12-07 con C-RF-1..9; Q-RF-1 y Q-RF-4 del USUARIO): hallazgos H-R del
/// recorrido URG-R01..R22, comunicacion a la familia (R07.5) y D50 (box ocupado hasta la entrega del cuerpo, IMP-100).
/// InMemory no tiene transacciones: la composicion real va en Visal.Integration.Tests.
/// </summary>
public sealed class RFixServicioTests
{
    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Enfermera, Guid Medico, Guid Prot);

    private static async Task<Montaje> MontarAsync(bool certificantes = true)
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s, boxes: 3);
        var m = new Montaje(k, s, u, b, k.Profesional("ENFERMERA").Id, k.Profesional("MEDICO URGENCIAS").Id, k.Protocolo(s.Id));
        if (certificantes) await k.CertificantesAsync(s.Id, m.Medico);
        return m;
    }

    private static readonly UrgenciasPermisos SinSensibles = new(false, false, false, false, Ver: true, Atender: true);
    private static readonly UrgenciasPermisos ConSensibles = SinSensibles with { VerCasosSensibles = true };
    private static readonly UrgenciasPermisos SoloVer = new(false, false, false, false, Ver: true);

    private static async Task<Guid> LlegarAsync(Montaje m, string doc = "1000", bool menor = false)
    {
        var p = m.K.Paciente(doc);
        var dto = await m.K.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, m.Suc.Id, m.Unidad, p.Id, false, null, "Dolor abdominal",
            MecanismoLlegada.Espontaneo, null, menor ? null : "MARIA PEREZ", menor ? null : "Hija", menor ? null : "3001234567", menor, false, null));
        return dto.Episodio.Id;
    }

    private static async Task<Guid> EnAtencionAsync(Montaje m, Guid ep, int box = 0)
    {
        await m.K.TriarAsync(ep, m.Prot, m.Enfermera);
        if (box >= 0) await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[box], null));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        return ep;
    }

    private static CerrarUrgenciasCmd Cmd(Guid ep, EpisodioTipoEgreso tipo) => new(ep, tipo, null, null, null, false, null, null);

    private static CerrarUrgenciasCmd Fallece(Guid ep, Guid certificante, bool sospechosa = false) => Cmd(ep, EpisodioTipoEgreso.Fallecimiento) with
    {
        CausaMuerteCodigo = "BA41", CausaMuerteNombre = "Infarto agudo de miocardio", MedicoCertificanteProfesionalId = certificante,
        CausaSospechosa = sospechosa,
    };

    private static Task<UrgenciasEpisodioDto> CerrarAsync(Montaje m, CerrarUrgenciasCmd cmd) => m.K.Urgencias.CerrarAsync(cmd, true, false, false);

    private static void Usuario(Kit k, Guid id, string nombre)
    {
        using var db = k.Nuevo();
        db.PlatformUsers.Add(new PlatformUser { Id = id, Email = id.ToString("N")[..8] + "@visal.test", DisplayName = nombre });
        db.SaveChanges();
    }

    private static string? NuevoValor(Kit k, string accion, Guid entidad)
    {
        using var db = k.Nuevo();
        return db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion && a.EntityId == entidad)
            .OrderByDescending(a => a.CreatedAt).Select(a => a.NewValue).FirstOrDefault();
    }

    private static List<EpisodioUbicacion> Abiertas(Kit k, Guid ep)
    {
        using var db = k.Nuevo();
        return db.EpisodioUbicaciones.AsNoTracking().Where(u => u.EpisodioId == ep && u.Hasta == null && !u.EsReserva).ToList();
    }

    private static void TipoSepsis(Kit k)
    {
        using var db = k.Nuevo();
        db.CodigoActivacionTipos.Add(new CodigoActivacionTipo
        {
            TenantId = k.Tenant.TenantId!.Value, Codigo = "Sepsis", Nombre = "CODIGO SEPSIS", RequiereEpisodio = true, Activo = true,
        });
        db.SaveChanges();
    }

    private static Task<CodigoActivacionDto> ActivarAsync(Montaje m, Guid ep) =>
        m.K.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, "Sepsis", null, AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true);

    // ---------- H-R-6 ----------

    [Fact]
    public async Task RF_H_R_6_editar_ingreso_con_aviso_de_menor_no_reabre_la_alerta()
    {
        var m = await MontarAsync();
        var ep = await LlegarAsync(m, menor: true);
        Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.MenorSinAcompanante && a.Estado != AlertaEstado.Cerrada);
        await m.K.Urgencias.RegistrarAvisoAutoridadAsync(new RegistrarAvisoAutoridadCmd(ep, AvisoAutoridadMotivo.MenorSinAcompanante, "Llamada ICBF",
            "RAD-1", m.K.Clock.Now, null), true);
        Assert.DoesNotContain(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.MenorSinAcompanante && a.Estado != AlertaEstado.Cerrada);

        // Otro dato del ingreso cambia y el menor sigue sin acompanante: la alerta no se reabre ni se crea otra.
        await m.K.Urgencias.ActualizarDatosIngresoAsync(new DatosIngresoCmd(ep, "Dolor abdominal intenso", MecanismoLlegada.Espontaneo, null, null,
            null, null, null, null, null, true, false, null, "Llego con la policia", "Correccion de datos"));

        Assert.DoesNotContain(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.MenorSinAcompanante && a.Estado != AlertaEstado.Cerrada);
        Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.MenorSinAcompanante);
    }

    // ---------- S1-fix H-S1-1 ----------

    private static async Task<Guid> LlegarConViolenciaAsync(Montaje m, string doc) =>
        (await m.K.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, m.Suc.Id, m.Unidad, m.K.Paciente(doc).Id, false, null, "Trauma facial",
            MecanismoLlegada.Espontaneo, null, "ANA", "Madre", "3000000000", false, false, null, SospechaViolencia: true,
            PermisoCasosSensibles: true))).Episodio.Id;

    private static DatosIngresoCmd Casillas(Guid ep, bool violencia, bool suicida, string nota) => new(ep, null, MecanismoLlegada.Espontaneo,
        null, null, null, null, "ANA", "Madre", "3000000000", false, false, null, null, nota, SospechaViolencia: violencia, ConductaSuicida: suicida,
        PermisoCasosSensibles: true);

    private static bool NotificacionAbierta(Kit k, Guid ep) =>
        k.AlertasDb(ep).Any(a => a.Tipo == UrgenciasAlertaTipos.NotificacionObligatoria && a.Estado != AlertaEstado.Cerrada);

    [Fact]
    public async Task S1F_H_S1_1_guardar_casillas_tras_el_aviso_de_violencia_no_reabre_la_notificacion()
    {
        var m = await MontarAsync();
        var ep = await LlegarConViolenciaAsync(m, "1300");
        Assert.True(NotificacionAbierta(m.K, ep));
        await m.K.Urgencias.RegistrarAvisoAutoridadAsync(new RegistrarAvisoAutoridadCmd(ep, AvisoAutoridadMotivo.Violencia, "SIVIGILA", "SIV-1",
            m.K.Clock.Now, null), true);
        Assert.False(NotificacionAbierta(m.K, ep));

        // "Guardar casillas" y "Editar datos administrativos" pasan por ActualizarDatosIngresoAsync: ninguno reabre ni crea otra.
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Casillas(ep, true, false, "Guardar casillas"));
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Casillas(ep, true, true, "Se agrega conducta suicida"));
        Assert.False(NotificacionAbierta(m.K, ep));

        // Desmarcar ambas sigue dejando la notificacion cerrada (no hay nada que reabrir ni cerrar).
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Casillas(ep, false, false, "Captura erronea"));
        Assert.False(NotificacionAbierta(m.K, ep));
        Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.NotificacionObligatoria);
    }

    [Fact]
    public async Task S1F_H_S1_1_sin_aviso_la_notificacion_sigue_creandose_actualizandose_y_cerrandose()
    {
        var m = await MontarAsync();
        var ep = await LlegarConViolenciaAsync(m, "1301");
        Assert.True(NotificacionAbierta(m.K, ep));

        await m.K.Urgencias.ActualizarDatosIngresoAsync(Casillas(ep, true, true, "Se agrega conducta suicida"));
        var abierta = Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.NotificacionObligatoria);
        Assert.Contains("conducta_suicida", abierta.PayloadJson, StringComparison.Ordinal);

        await m.K.Urgencias.ActualizarDatosIngresoAsync(Casillas(ep, false, false, "Captura erronea"));
        Assert.False(NotificacionAbierta(m.K, ep));

        // Volver a marcar sin aviso crea una notificacion nueva (comportamiento previo, sin cambio).
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Casillas(ep, false, true, "Conducta suicida confirmada"));
        Assert.True(NotificacionAbierta(m.K, ep));
    }

    // ---------- H-R-11 ----------

    [Fact]
    public async Task RF_H_R_11_cancelar_lleva_el_motivo_del_usuario_a_codigos_reevaluaciones_y_alertas()
    {
        var m = await MontarAsync();
        TipoSepsis(m.K);
        var ep = await LlegarAsync(m);
        var codigo = await ActivarAsync(m, ep);
        using (var db = m.K.Nuevo())
        {
            db.ReevaluacionesProgramadas.Add(new ReevaluacionProgramada { TenantId = Kit.TenantA, EpisodioId = ep, TriajeOrigenId = Guid.NewGuid(),
                VenceEn = Kit.Ahora.AddMinutes(30) });
            await db.SaveChangesAsync();
        }

        await m.K.Urgencias.CancelarAsync(ep, "Registro duplicado por error");

        const string esperado = "Episodio cancelado: Registro duplicado por error";
        Assert.Equal(esperado, (await m.K.Codigos.ListarPorEpisodioAsync(ep)).Single(c => c.Id == codigo.Id).MotivoCancelacion);
        var r = Assert.Single(m.K.ReevaluacionesDb(ep));
        Assert.Equal((ReevaluacionEstado.Cancelada, esperado), (r.Estado, r.CanceladaMotivo));
        Assert.NotEmpty(m.K.AlertasDb(ep));
        Assert.All(m.K.AlertasDb(ep), a => Assert.Equal((AlertaEstado.Cerrada, esperado), (a.Estado, a.CerradaMotivo)));
        Assert.Equal("Episodio cancelado: " + new string('x', 980), UrgenciasEpisodioService.MotivoEpisodioCancelado(new string('x', 1500)));
    }

    // ---------- H-R-7 (Q-RF-1, C-RF-1) ----------

    [Fact]
    public async Task RF_H_R_7_certificante_solo_perfil_permitido_y_de_la_sede()
    {
        var m = await MontarAsync(certificantes: false);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));

        // Sin tipos configurados: la lista viene vacia y el cierre se rechaza (fail-closed, misma regla).
        Assert.Empty(await m.K.Urgencias.ListarCertificantesAsync(ep));
        Assert.Equal(UrgenciasEpisodioService.MsgSinTiposCertificantes, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Fallece(ep, m.Medico)))).Message);

        // La politica no acepta tipos que no existan en el catalogo ni una lista mal formada.
        Assert.Equal(UrgenciasPolicyService.MsgCertificantesTiposCatalogo, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.PoliticaAsync(m.Suc.Id, d => d with { CertificantesTiposJson = JsonSerializer.Serialize(new[] { Guid.NewGuid() }) }))).Message);
        await Assert.ThrowsAnyAsync<Exception>(() => m.K.PoliticaAsync(m.Suc.Id, d => d with { CertificantesTiposJson = "{\"x\":1}" }));

        var tipo = await m.K.CertificantesAsync(m.Suc.Id, m.Medico);
        using (var db = m.K.Nuevo())   // la auditoria de la politica lleva la lista (C-RF-1)
            Assert.Contains(db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == "urgencias.policy.guardar").Select(a => a.NewValue).ToList(),
                v => v != null && v.Contains(tipo.ToString()));
        var lista = (await m.K.Urgencias.ListarCertificantesAsync(ep)).Select(p => p.Id).ToList();
        Assert.Equal([m.Medico], lista);   // la enfermera de la sede no tiene el tipo permitido

        Assert.Equal(UrgenciasEpisodioService.MsgCertificanteTipoNoPermitido, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Fallece(ep, m.Enfermera)))).Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);

        var dto = await CerrarAsync(m, Fallece(ep, m.Medico));
        Assert.Equal("MEDICO URGENCIAS", dto.Egreso!.Fallecimiento!.CertificanteNombre);
    }

    // ---------- H-R-12 ----------

    [Fact]
    public async Task RF_H_R_12_tipo_de_violencia_exige_sospecha_y_permiso_se_audita_y_se_limpia_al_desmarcar()
    {
        var m = await MontarAsync();
        var p = m.K.Paciente("1200");
        LlegadaCmd Llegada(bool? sospecha, ViolenciaTipo? tipo, bool permiso) => new(null, m.Suc.Id, m.Unidad, p.Id, false, null, "Trauma facial",
            MecanismoLlegada.Espontaneo, null, "ANA", "Madre", "3000000000", false, false, null, SospechaViolencia: sospecha, PermisoCasosSensibles: permiso,
            ViolenciaTipo: tipo);

        Assert.Contains("ver_casos_sensibles", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarLlegadaAsync(Llegada(true, ViolenciaTipo.Sexual, false)))).Message);
        Assert.Equal(UrgenciasEpisodioService.MsgViolenciaTipoSinSospecha, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarLlegadaAsync(Llegada(null, ViolenciaTipo.Sexual, true)))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.RegistrarLlegadaAsync(Llegada(true, (ViolenciaTipo)42, true)));

        var ep = (await m.K.Urgencias.RegistrarLlegadaAsync(Llegada(true, ViolenciaTipo.Intrafamiliar, true))).Episodio.Id;
        Assert.Equal(ViolenciaTipo.Intrafamiliar, (await m.K.Urgencias.GetAsync(ep, ConSensibles))!.Ingreso.ViolenciaTipo);
        Assert.Null((await m.K.Urgencias.GetAsync(ep, SinSensibles))!.Ingreso.ViolenciaTipo);   // C-RF-5

        await m.K.Urgencias.ActualizarDatosIngresoAsync(new DatosIngresoCmd(ep, null, MecanismoLlegada.Espontaneo, null, null, null, null, "ANA",
            "Madre", "3000000000", false, false, null, null, "Cambio de tipo", SospechaViolencia: true, PermisoCasosSensibles: true,
            ViolenciaTipo: ViolenciaTipo.Sexual));
        using (var db = m.K.Nuevo())
        {
            var ingreso = IngresoId(m.K, ep);
            Assert.Contains(db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == "urgencias.casos_sensibles" && a.EntityId == ingreso)
                .Select(a => a.NewValue).ToList(), v => v != null && v.Contains("Sexual") && v.Contains("ViolenciaTipo", StringComparison.OrdinalIgnoreCase));
        }

        await m.K.Urgencias.ActualizarDatosIngresoAsync(new DatosIngresoCmd(ep, null, MecanismoLlegada.Espontaneo, null, null, null, null, "ANA",
            "Madre", "3000000000", false, false, null, null, "Captura erronea", SospechaViolencia: false, PermisoCasosSensibles: true));
        var i = (await m.K.Urgencias.GetAsync(ep, ConSensibles))!.Ingreso;
        Assert.False(i.SospechaViolencia);
        Assert.Null(i.ViolenciaTipo);
    }

    private static Guid IngresoId(Kit k, Guid ep)
    {
        using var db = k.Nuevo();
        return db.UrgenciasIngresos.AsNoTracking().Where(i => i.EpisodioId == ep).Select(i => i.Id).First();
    }

    // ---------- H-R-2 ----------

    [Fact]
    public async Task RF_H_R_2_episodio_cerrado_muestra_el_ultimo_medico_tratante()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        Assert.Equal("MEDICO URGENCIAS", (await m.K.Urgencias.GetAsync(ep))!.MedicoTratanteNombre);

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));

        Assert.Equal("MEDICO URGENCIAS", (await m.K.Urgencias.GetAsync(ep))!.MedicoTratanteNombre);
    }

    // ---------- H-R-5 ----------

    [Fact]
    public async Task RF_H_R_5_bitacora_del_codigo_trae_quien_activo_marco_cerro_y_cancelo()
    {
        var m = await MontarAsync();
        TipoSepsis(m.K);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with
        {
            CodigosChecklistJson = """{"Sepsis":[{"hito":"toma_lactato","objetivoMin":60,"obligatorio":false}]}""",
        });
        Usuario(m.K, Kit.UsuarioA, "ENFERMERA JEFE");
        Usuario(m.K, Kit.UsuarioB, "MEDICO DE TURNO");
        var ep = await LlegarAsync(m);
        var ep2 = await LlegarAsync(m, "1001");
        var c = await ActivarAsync(m, ep);
        var c2 = await ActivarAsync(m, ep2);

        m.K.Tenant.UserId = Kit.UsuarioB;
        await m.K.Codigos.RegistrarHitoAsync(c.Id, "toma_lactato", Kit.Ahora, Kit.UsuarioB, true);
        await m.K.Codigos.CerrarAsync(c.Id, "Resuelto", null, Kit.UsuarioB, true);
        await m.K.Codigos.CancelarAsync(c2.Id, "Activado por error", Kit.UsuarioB, true);

        var cerrado = (await m.K.Codigos.ListarPorEpisodioAsync(ep)).Single();
        Assert.Equal("ENFERMERA JEFE", cerrado.Nombre(cerrado.ActivadoPorUsuarioId));
        Assert.Equal(Kit.UsuarioB, cerrado.CerradoPorUsuarioId);
        Assert.Equal("MEDICO DE TURNO", cerrado.Nombre(cerrado.CerradoPorUsuarioId));
        var item = Assert.Single(cerrado.Checklist);
        Assert.Equal(Kit.UsuarioB, item.MarcadoPor);
        Assert.Equal("MEDICO DE TURNO", cerrado.Nombre(item.MarcadoPor));

        var cancelado = (await m.K.Codigos.ListarPorEpisodioAsync(ep2)).Single();
        Assert.Equal(Kit.UsuarioB, cancelado.CanceladoPorUsuarioId);
        Assert.Null(cancelado.CerradoPorUsuarioId);
        Assert.Equal("MEDICO DE TURNO", cancelado.Nombre(cancelado.CanceladoPorUsuarioId));
    }

    // ---------- H-R-13 y O-R-8 ----------

    [Fact]
    public async Task S1F_resumen_de_reconsulta_marca_el_codigo_cancelado()
    {
        var m = await MontarAsync();
        TipoSepsis(m.K);
        using (var db = m.K.Nuevo())
        {
            db.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = Kit.TenantA, Codigo = "Azul", Nombre = "CODIGO AZUL", RequiereEpisodio = true, Activo = true });
            db.SaveChanges();
        }
        var primero = await EnAtencionAsync(m, await LlegarAsync(m, "5100"));
        var azul = await m.K.Codigos.ActivarAsync(new ActivarCodigoCmd(primero, "Azul", null, AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true);
        await m.K.Codigos.CancelarAsync(azul.Id, "Activado por error", Kit.UsuarioA, true);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(5);
        var sepsis = await ActivarAsync(m, primero);
        await m.K.Codigos.CerrarAsync(sepsis.Id, "Manejo completo", null, Kit.UsuarioA, true);
        await CerrarAsync(m, Cmd(primero, EpisodioTipoEgreso.AltaMedica));

        m.K.Clock.Now = Kit.Ahora.AddHours(30);
        var segundo = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, m.K.Episodio(primero).PacienteId)).Episodio.Id;

        Assert.Equal(["CODIGO AZUL" + UrgenciasEpisodioService.SufijoCodigoCancelado, "CODIGO SEPSIS"],
            (await m.K.Urgencias.GetAsync(segundo))!.ReconsultaDe!.Resumen!.CodigosActivados);
    }

    [Fact]
    public async Task RF_H_R_13_reconsulta_trae_el_resumen_del_episodio_anterior()
    {
        var m = await MontarAsync();
        Usuario(m.K, Kit.UsuarioA, "MEDICO QUE MARCA");
        var primero = await EnAtencionAsync(m, await LlegarAsync(m, "5000"));
        await CerrarAsync(m, Cmd(primero, EpisodioTipoEgreso.AltaMedica));

        m.K.Clock.Now = Kit.Ahora.AddHours(30);
        var pac = m.K.Episodio(primero).PacienteId;
        var segundo = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac)).Episodio.Id;

        var r = (await m.K.Urgencias.GetAsync(segundo))!.ReconsultaDe!.Resumen!;
        Assert.Equal("Dolor abdominal", r.MotivoConsulta);
        Assert.Equal(EpisodioTipoEgreso.AltaMedica, r.TipoEgreso);
        Assert.Equal("MEDICO URGENCIAS", r.MedicoTratanteAlEgreso);
        Assert.NotNull(r.NivelFinal);
        Assert.NotNull(r.LlegadaEn);
        Assert.Equal(m.K.Episodio(primero).FechaFin, r.EgresoEn);
        Assert.Equal("SANTIAGO DE CALI", r.SedeNombre);

        await m.K.Urgencias.MarcarReconsultaMismaCausaAsync(segundo, true, "Mismo dolor abdominal", true);
        var rc = (await m.K.Urgencias.GetAsync(segundo))!.ReconsultaDe!;
        Assert.Equal(("Mismo dolor abdominal", Kit.UsuarioA, "MEDICO QUE MARCA"), (rc.MismaCausaNota, rc.MismaCausaPor, rc.MismaCausaPorNombre));
        Assert.Equal(m.K.Clock.Now, rc.MismaCausaEn);
    }

    // ---------- H-R-4 ----------

    [Fact]
    public async Task RF_H_R_4_tarjeta_trae_la_hora_de_activacion_de_los_codigos_activos()
    {
        var m = await MontarAsync();
        TipoSepsis(m.K);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        m.K.Clock.Now = Kit.Ahora.AddMinutes(5);
        var c = await ActivarAsync(m, ep);

        var t = await m.K.Tablero.GetTableroAsync(m.Unidad);
        var card = t.Boxes.Select(b => b.Ocupante).Single(o => o?.EpisodioId == ep)!;
        Assert.Equal(card.CodigosActivos.Count, card.CodigosActivosDesde!.Count);
        Assert.Equal(c.ActivadoEn, Assert.Single(card.CodigosActivosDesde));
    }

    // ---------- R07.5 comunicacion a la familia ----------

    [Fact]
    public async Task RF_R07_5_comunicacion_familia_solo_fallecimiento_hora_valida_receptor_obligatorio_y_auditada()
    {
        var m = await MontarAsync();
        var alta = await EnAtencionAsync(m, await LlegarAsync(m, "7000"), box: 1);
        await CerrarAsync(m, Cmd(alta, EpisodioTipoEgreso.AltaMedica));
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        m.K.Clock.Now = Kit.Ahora.AddMinutes(30);
        await CerrarAsync(m, Fallece(ep, m.Medico));
        var fallecidoEn = m.K.Episodio(ep).FechaFin!.Value;
        m.K.Clock.Now = Kit.Ahora.AddMinutes(60);
        RegistrarComunicacionFamiliaCmd Com(Guid id, DateTimeOffset hora, string receptor = "LUISA GOMEZ", Guid? por = null) =>
            new(id, hora, receptor, "Hija", por ?? m.Medico, "Se explico la causa");

        Assert.Contains("urgencias.atender", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(ep, m.K.Clock.Now), false))).Message);
        Assert.Equal(UrgenciasEpisodioService.MsgSoloFallecimiento, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(alta, m.K.Clock.Now), true))).Message);
        Assert.Contains("futura", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(ep, m.K.Clock.Now.AddMinutes(10)), true))).Message);
        Assert.Contains("anterior", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(ep, fallecidoEn.AddMinutes(-1)), true))).Message);
        Assert.Contains("quien recibe", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(ep, m.K.Clock.Now, receptor: "  "), true))).Message);
        var pasto = m.K.Profesional("MEDICO PASTO", "PASTO");
        Assert.Contains("vinculado a la sede", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(ep, m.K.Clock.Now, por: pasto.Id), true))).Message);
        Assert.Equal(0, m.K.Auditorias("urgencias.comunicacion_familia", ep));

        await m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(ep, fallecidoEn.AddMinutes(10)), true);
        var conAtender = (await m.K.Urgencias.GetAsync(ep, SinSensibles))!.Egreso!.Fallecimiento!.ComunicacionFamilia!;
        Assert.Equal(("LUISA GOMEZ", "Hija"), (conAtender.ReceptorNombre, conAtender.ReceptorParentesco));
        Assert.Null((await m.K.Urgencias.GetAsync(ep, SoloVer))!.Egreso!.Fallecimiento!.ComunicacionFamilia!.ReceptorNombre);
        var audit = NuevoValor(m.K, "urgencias.comunicacion_familia", ep)!;
        Assert.DoesNotContain("LUISA", audit);
        Assert.DoesNotContain("Se explico", audit);

        // Correccion: reemplaza el registro; la auditoria marca la correccion, sin el nombre anterior ni el nuevo.
        await m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(ep, fallecidoEn.AddMinutes(15), receptor: "PEDRO GOMEZ"), true);
        Assert.Equal("PEDRO GOMEZ", (await m.K.Urgencias.GetAsync(ep, SinSensibles))!.Egreso!.Fallecimiento!.ComunicacionFamilia!.ReceptorNombre);
        Assert.Equal(2, m.K.Auditorias("urgencias.comunicacion_familia", ep));
        using var db = m.K.Nuevo();
        Assert.All(db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == "urgencias.comunicacion_familia" && a.EntityId == ep).ToList(),
            a => Assert.DoesNotContain("GOMEZ", (a.PreviousValue ?? "") + a.NewValue));
    }

    // ---------- D50 (IMP-100) ----------

    [Fact]
    public async Task RF_D50_fallecimiento_en_box_deja_el_box_ocupado_y_cuenta_en_saturacion()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        var antes = await m.K.Saturacion.CalcularAsync(m.Unidad);

        await CerrarAsync(m, Fallece(ep, m.Medico));

        Assert.Equal(EpisodioEstado.Finished, m.K.Episodio(ep).Estado);
        Assert.Equal(m.Boxes[0], Assert.Single(Abiertas(m.K, ep)).LocationId);
        Assert.Equal(LocationEstado.Ocupada, m.K.Location(m.Boxes[0]).Estado);
        Assert.Contains("onservaUbicacion\":true", NuevoValor(m.K, "episodio.cerrar", ep)!);
        var despues = await m.K.Saturacion.CalcularAsync(m.Unidad);
        Assert.Equal(antes.BoxesOcupados, despues.BoxesOcupados);
        Assert.Equal(1, despues.BoxesOcupados);
        Assert.Equal(1, (await m.K.Tablero.GetTableroAsync(m.Unidad)).Contadores.EnBox);
    }

    [Fact]
    public async Task S1F_O_S1_4_comunicacion_y_entrega_se_comparan_al_minuto_del_fallecimiento()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        m.K.Clock.Now = Kit.Ahora.AddMinutes(30).AddSeconds(16);   // fallece a hh:mm:16
        await CerrarAsync(m, Fallece(ep, m.Medico));
        var fallecidoEn = m.K.Episodio(ep).FechaFin!.Value;
        var mismoMinuto = fallecidoEn.AddSeconds(-fallecidoEn.Second).AddMilliseconds(-fallecidoEn.Millisecond);   // hh:mm:00 (lo que manda la caja)
        Assert.True(mismoMinuto < fallecidoEn);
        m.K.Clock.Now = fallecidoEn.AddMinutes(20);
        RegistrarComunicacionFamiliaCmd Com(DateTimeOffset hora) => new(ep, hora, "LUISA GOMEZ", "Hija", m.Medico, null);
        RegistrarEntregaCuerpoCmd Entrega(DateTimeOffset hora) => new(ep, hora, "FUNERARIA LA PAZ", "900123", EntregaCuerpoCalidad.Funeraria, null, null);

        // Minuto anterior: rechazado (comunicacion y entrega comparten la validacion).
        Assert.Contains("anterior", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(mismoMinuto.AddMinutes(-1)), true))).Message);
        Assert.Contains("anterior", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarEntregaCuerpoAsync(Entrega(mismoMinuto.AddMinutes(-1)), true))).Message);

        // Mismo minuto: aceptado y guardado con la hora del fallecimiento (no segundos antes).
        await m.K.Urgencias.RegistrarComunicacionFamiliaAsync(Com(mismoMinuto), true);
        Assert.Equal(fallecidoEn, (await m.K.Urgencias.GetAsync(ep, SinSensibles))!.Egreso!.Fallecimiento!.ComunicacionFamilia!.Hora);

        // Posterior: aceptado con su hora.
        await m.K.Urgencias.RegistrarEntregaCuerpoAsync(Entrega(fallecidoEn.AddMinutes(5)), true);
        Assert.Equal(fallecidoEn.AddMinutes(5), (await m.K.Urgencias.GetAsync(ep, SinSensibles))!.Egreso!.Fallecimiento!.EntregaCuerpo!.Hora);
    }

    [Fact]
    public async Task RF_D50_entrega_libera_el_box_a_limpieza_y_exige_autorizacion_judicial_si_la_causa_es_sospechosa()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        await CerrarAsync(m, Fallece(ep, m.Medico, sospechosa: true));
        m.K.Clock.Now = Kit.Ahora.AddMinutes(90);
        RegistrarEntregaCuerpoCmd Entrega(string? autorizacion) => new(ep, m.K.Clock.Now, "FUNERARIA LA PAZ", "900123", EntregaCuerpoCalidad.Funeraria,
            autorizacion, null);

        Assert.Equal(UrgenciasEpisodioService.MsgEntregaSinAutorizacion, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarEntregaCuerpoAsync(Entrega(null), true))).Message);
        Assert.Single(Abiertas(m.K, ep));

        await m.K.Urgencias.RegistrarEntregaCuerpoAsync(Entrega("OFICIO 123-2026"), true);

        Assert.Empty(Abiertas(m.K, ep));
        Assert.Equal(LocationEstado.Limpieza, m.K.Location(m.Boxes[0]).Estado);
        var alerta = Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasEgresoAlertaTipos.CausaSospechosa);
        Assert.Equal((AlertaEstado.Cerrada, UrgenciasEpisodioService.MotivoCuerpoEntregado), (alerta.Estado, alerta.CerradaMotivo));
        var audit = NuevoValor(m.K, "urgencias.entrega_cuerpo", ep)!;
        Assert.DoesNotContain("FUNERARIA", audit);
        Assert.DoesNotContain("900123", audit);
        var e = (await m.K.Urgencias.GetAsync(ep, SinSensibles))!.Egreso!.Fallecimiento!.EntregaCuerpo!;
        Assert.Equal(("FUNERARIA LA PAZ", EntregaCuerpoCalidad.Funeraria), (e.RecibeNombre, e.RecibeCalidad));
        Assert.Null((await m.K.Urgencias.GetAsync(ep, SoloVer))!.Egreso!.Fallecimiento!.EntregaCuerpo!.RecibeNombre);
        Assert.Equal(UrgenciasEpisodioService.MsgEntregaYaRegistrada, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarEntregaCuerpoAsync(Entrega("OFICIO 123-2026"), true))).Message);
    }

    [Fact]
    public async Task RF_D50_tablero_muestra_el_box_con_cuerpo_pendiente_de_entrega()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        await CerrarAsync(m, Fallece(ep, m.Medico));
        // Otra sede del mismo tenant con su propio cuerpo pendiente (C-RF-3: no aparece en esta unidad).
        var pasto = m.K.Sucursal("PST", "PASTO");
        var (uPasto, bPasto) = await m.K.UnidadAsync(pasto, boxes: 1);
        var medPasto = m.K.Profesional("MEDICO PASTO", "PASTO");
        await m.K.CertificantesAsync(pasto.Id, medPasto.Id);
        var pacPasto = m.K.Paciente("8000");
        var epPasto = (await m.K.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, pasto.Id, uPasto, pacPasto.Id, false, null, "Paro",
            MecanismoLlegada.Espontaneo, null, "X", "Hijo", "300", false, false, null))).Episodio.Id;
        await m.K.TriarAsync(epPasto, m.K.Protocolo(pasto.Id), m.Enfermera);
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(epPasto, bPasto[0], null));
        await m.K.Urgencias.IniciarAtencionAsync(epPasto, medPasto.Id, true);
        await CerrarAsync(m, Fallece(epPasto, medPasto.Id));

        var t = await m.K.Tablero.GetTableroAsync(m.Unidad);

        var box = Assert.Single(t.Boxes, b => b.CuerpoPendiente is not null);
        Assert.Equal(m.Boxes[0], box.LocationId);
        Assert.Null(box.Ocupante);
        Assert.Equal(ep, box.CuerpoPendiente!.EpisodioId);
        Assert.False(box.CuerpoPendiente.CausaSospechosa);
        Assert.DoesNotContain(t.Boxes, b => b.LocationId == bPasto[0]);
        Assert.DoesNotContain(t.CuerposPendientesObservacion ?? [], c => c.EpisodioId == epPasto);
        Assert.Equal(1, t.Contadores.EnBox);
    }

    [Fact]
    public async Task RF_D50_otros_egresos_siguen_liberando_el_box()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));

        Assert.Empty(Abiertas(m.K, ep));
        Assert.Equal(LocationEstado.Limpieza, m.K.Location(m.Boxes[0]).Estado);
        Assert.DoesNotContain((await m.K.Tablero.GetTableroAsync(m.Unidad)).Boxes, b => b.CuerpoPendiente is not null);
        Assert.Equal(UrgenciasEpisodioService.MsgSoloFallecimiento, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarEntregaCuerpoAsync(new RegistrarEntregaCuerpoCmd(ep, m.K.Clock.Now, "X", null, EntregaCuerpoCalidad.Familiar, null, null),
                true))).Message);
    }
}
