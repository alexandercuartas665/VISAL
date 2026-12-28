using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Application.Tenancy;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 6A (alcance aprobado por nivel4 2026-12-05 con G1-G18): cierre con destino (G1-G9), aviso a la autoridad
/// (D25/D37), evaluacion psiquiatrica (D26), reconsulta (G11), observacion sin episodio hijo (G10), excepciones de cierre
/// de alertas (G12), paso 9 del worker y aislamiento. InMemory no tiene transacciones: la composicion real va en
/// Visal.Integration.Tests.
/// </summary>
public sealed class Ola6AServicioTests
{
    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Enfermera, Guid Medico, Guid Prot);

    private static async Task<Montaje> MontarAsync(string? dbName = null, Guid? tenantId = null, IEnumerable<IUrgenciasEgresoListener>? listeners = null,
        bool conAutorizaciones = false)
    {
        var k = new Kit(tenantId ?? Kit.TenantA, dbName ?? Guid.NewGuid().ToString(), egresoListeners: listeners, conAutorizaciones: conAutorizaciones);
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s, boxes: 3);
        return new Montaje(k, s, u, b, k.Profesional("ENFERMERA").Id, k.Profesional("MEDICO URGENCIAS").Id, k.Protocolo(s.Id));
    }

    /// <summary>Llegada identificada con las marcas sensibles (con permiso de casos sensibles).</summary>
    private static async Task<Guid> LlegarAsync(Montaje m, string doc = "1000", bool menor = false, bool violencia = false, bool suicida = false,
        DateTimeOffset? llegadaEn = null)
    {
        var p = m.K.Paciente(doc);
        var dto = await m.K.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, m.Suc.Id, m.Unidad, p.Id, false, null, "Dolor abdominal",
            MecanismoLlegada.Espontaneo, llegadaEn, menor ? null : "MARIA PEREZ", menor ? null : "Hija", menor ? null : "3001234567", menor, false, null,
            SospechaViolencia: violencia ? true : null, ConductaSuicida: suicida ? true : null, PermisoCasosSensibles: true));
        return dto.Episodio.Id;
    }

    /// <summary>Triaje + box (opcional) + inicio de atencion: el episodio queda InProgress.</summary>
    private static async Task<Guid> EnAtencionAsync(Montaje m, Guid ep, int box = 0)
    {
        await m.K.TriarAsync(ep, m.Prot, m.Enfermera);
        if (box >= 0) await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[box], null));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        return ep;
    }

    private static CerrarUrgenciasCmd Cmd(Guid ep, EpisodioTipoEgreso tipo, string? destino = null, DateTimeOffset? fin = null, string? nota = null) =>
        new(ep, tipo, destino, fin, nota, false, null, null);

    private static Task<UrgenciasEpisodioDto> CerrarAsync(Montaje m, CerrarUrgenciasCmd cmd, bool permisoCerrar = true, bool permisoSaltar = false,
        bool permisoMenor = false) => m.K.Urgencias.CerrarAsync(cmd, permisoCerrar, permisoSaltar, permisoMenor);

    private static Task<UrgenciasEpisodioDto> AvisoAsync(Montaje m, Guid ep, AvisoAutoridadMotivo motivo, bool permiso = true, DateTimeOffset? hora = null,
        string canal = "Llamada ICBF", string radicado = "RAD-778899") =>
        m.K.Urgencias.RegistrarAvisoAutoridadAsync(new RegistrarAvisoAutoridadCmd(ep, motivo, canal, radicado, hora ?? m.K.Clock.Now, "Nota reservada"), permiso);

    /// <summary>HC del paciente (con o sin episodio) y, opcional, un documento del tipo y estado dados. Devuelve (hc, documento).</summary>
    private static (Guid Hc, Guid Documento) Hc(Kit k, Guid pacienteId, Guid? episodioId = null, HistoriaClinicaEstado estadoHc = HistoriaClinicaEstado.Cerrada,
        string tipoDoc = "CONSENTIMIENTO", HistoriaClinicaEstado estadoDoc = HistoriaClinicaEstado.Cerrada)
    {
        using var db = k.Nuevo();
        var tenantId = k.Tenant.TenantId!.Value;
        var f = new FormDefinition { TenantId = tenantId, Codigo = "HC-" + Guid.NewGuid().ToString("N")[..6], Nombre = "HC", Tipo = "HISTORIA CLINICA" };
        db.FormDefinitions.Add(f);
        var hc = new HistoriaClinica { TenantId = tenantId, PacienteId = pacienteId, EpisodioId = episodioId, FormDefinitionId = f.Id, Estado = estadoHc };
        db.HistoriasClinicas.Add(hc);
        var d = new HistoriaClinicaDocumento
        {
            TenantId = tenantId, HistoriaClinicaId = hc.Id, FormDefinitionId = f.Id, Tipo = tipoDoc, Estado = estadoDoc, FechaApertura = Kit.Ahora,
        };
        db.HistoriaClinicaDocumentos.Add(d);
        db.SaveChanges();
        return (hc.Id, d.Id);
    }

    private static Guid PacienteDe(Kit k, Guid ep) => k.Episodio(ep).PacienteId;

    private static string? NuevoValor(Kit k, string accion, Guid entidad)
    {
        using var db = k.Nuevo();
        return db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion && a.EntityId == entidad).Select(a => a.NewValue).FirstOrDefault();
    }

    private static List<AlertaClinica> Vivas(Kit k, Guid ep, string tipo) =>
        k.AlertasDb(ep).Where(a => a.Tipo == tipo && a.Estado != AlertaEstado.Cerrada).ToList();

    private static void TiposCodigo(Kit k)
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

    // ---------- G1: permisos y episodio hijo ----------

    [Fact]
    public async Task G1_permisos_antes_de_la_transaccion_y_el_episodio_sigue_abierto()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));

        Assert.Contains("urgencias.cerrar", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica), permisoCerrar: false))).Message);
        Assert.Contains("saltar_limpieza", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica) with { SaltarLimpieza = true }))).Message);
        Assert.Contains("egreso_menor_autorizar", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica) with { AutorizacionMenorDocumentoId = Guid.NewGuid() }))).Message);

        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);
        Assert.Equal(0, m.K.Auditorias("urgencias.cerrar", ep));
    }

    [Fact]
    public async Task G1_abrir_episodio_hijo_se_rechaza_y_queda_auditado()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m,
            new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.Traslado, "Hospitalizacion", null, null, true, EpisodioTipo.Hospitalizacion, null)));

        Assert.Equal(UrgenciasEpisodioService.MsgHijoNoDisponible, ex.Message);
        Assert.Equal(1, m.K.Auditorias("urgencias.cerrar_hijo_rechazado", ep));
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);
    }

    // ---------- G3 / G4: hora y transiciones de la 8.1 ----------

    [Fact]
    public async Task G3_hora_de_egreso_no_futura_ni_anterior_a_la_llegada_con_margen_de_un_minuto()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, llegadaEn: Kit.Ahora.AddMinutes(-60)));

        Assert.Contains("futura", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica, fin: Kit.Ahora.AddMinutes(5))))).Message);
        Assert.Contains("anterior a la llegada", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica, fin: Kit.Ahora.AddMinutes(-90))))).Message);

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica, fin: Kit.Ahora.AddSeconds(30), nota: "Sale estable"));
        Assert.Equal(EpisodioEstado.Finished, dto.Episodio.Estado);
        Assert.Equal(Kit.Ahora.AddSeconds(30), dto.Egreso!.FechaFin);
        Assert.Equal("Sale estable", dto.Egreso.Nota);
        Assert.DoesNotContain("Sale estable", NuevoValor(m.K, "urgencias.cerrar", ep)!);   // G16: la nota no va a la auditoria
    }

    [Fact]
    public async Task G4_traslado_exige_destino_triaged_solo_abandono_prealerta_y_ya_cerrado_se_rechazan()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Traslado)));
        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Traslado, "Hospital Universitario del Valle"));
        Assert.Equal("Hospital Universitario del Valle", dto.Episodio.DestinoEgreso);
        Assert.Contains("ya esta cerrado", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica)))).Message);

        var tri = await LlegarAsync(m, "2000");
        await m.K.TriarAsync(tri, m.Prot, m.Enfermera);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m, Cmd(tri, EpisodioTipoEgreso.AltaMedica)));
        Assert.Equal(EpisodioEstado.Finished, (await CerrarAsync(m, Cmd(tri, EpisodioTipoEgreso.Abandono))).Episodio.Estado);

        var pre = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("3000").Id);
        Assert.Contains("prealerta", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(pre.Episodio.Id, EpisodioTipoEgreso.Abandono)))).Message);
    }

    // ---------- G5: fallecimiento ----------

    [Fact]
    public async Task G5_fallecimiento_exige_causa_cie11_y_certificante_y_audita_sin_phi()
    {
        var m = await MontarAsync();
        await m.K.CertificantesAsync(m.Suc.Id, m.Medico);   // R-fix H-R-7
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        var baseCmd = Cmd(ep, EpisodioTipoEgreso.Fallecimiento);

        Assert.Contains("CIE-11", (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m, baseCmd))).Message);
        Assert.Contains("certificante", (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m,
            baseCmd with { CausaMuerteCodigo = "BA41", CausaMuerteNombre = "Infarto agudo de miocardio", MedicoCertificanteProfesionalId = Guid.NewGuid() }))).Message);
        Assert.Contains("40", (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m,
            baseCmd with { CausaMuerteCodigo = "BA41", CausaMuerteNombre = "Infarto agudo de miocardio", MedicoCertificanteProfesionalId = m.Medico,
                CertificadoDane = new string('9', 41) }))).Message);
        Assert.Contains("solo aplica al fallecimiento", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica) with { CausaSospechosa = true }))).Message);

        var dto = await CerrarAsync(m, baseCmd with
        {
            CausaMuerteCodigo = "BA41", CausaMuerteNombre = "Infarto agudo de miocardio", MedicoCertificanteProfesionalId = m.Medico, CertificadoDane = "80012345",
        });

        var f = dto.Egreso!.Fallecimiento!;
        Assert.Equal("BA41", f.CausaCodigo);
        Assert.Equal("MEDICO URGENCIAS", f.CertificanteNombre);
        Assert.Equal("80012345", f.CertificadoDane);
        Assert.False(f.FallecidoAlLlegar);
        Assert.False(f.CausaSospechosa);
        var audit = NuevoValor(m.K, "urgencias.cerrar_fallecimiento", ep)!;
        Assert.Contains("BA41", audit);
        Assert.DoesNotContain("Infarto", audit);
        Assert.DoesNotContain("80012345", audit);
        Assert.Empty(m.K.AlertasDb(ep).Where(a => a.Tipo == UrgenciasEgresoAlertaTipos.CausaSospechosa));
    }

    [Fact]
    public async Task G5_arrived_solo_admite_fallecimiento_y_marca_fallecido_al_llegar()
    {
        var m = await MontarAsync();
        await m.K.CertificantesAsync(m.Suc.Id, m.Medico);   // R-fix H-R-7
        var ep = await LlegarAsync(m);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica)));

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Fallecimiento) with
        {
            CausaMuerteCodigo = "PB00", CausaMuerteNombre = "Causa externa", MedicoCertificanteProfesionalId = m.Medico,
        });

        Assert.True(dto.Egreso!.Fallecimiento!.FallecidoAlLlegar);
        Assert.Null(dto.Egreso.Fallecimiento.CertificadoDane);   // Q5: opcional
    }

    [Fact]
    public async Task G12_causa_sospechosa_crea_alerta_critica_neutra_para_calidad_que_sobrevive_al_cierre_y_al_worker()
    {
        var m = await MontarAsync();
        await m.K.CertificantesAsync(m.Suc.Id, m.Medico);   // R-fix H-R-7
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Fallecimiento) with
        {
            CausaMuerteCodigo = "PD00", CausaMuerteNombre = "Herida por arma", MedicoCertificanteProfesionalId = m.Medico, CausaSospechosa = true,
        });
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);

        var a = Assert.Single(Vivas(m.K, ep, UrgenciasEgresoAlertaTipos.CausaSospechosa));
        Assert.Equal(AlertaSeveridad.Critica, a.Severidad);
        Assert.StartsWith("No liberar el cuerpo sin autorizacion judicial", a.Titulo);
        Assert.DoesNotContain("arma", a.Titulo + a.Detalle + a.PayloadJson);
        Assert.Contains(UrgenciasAlertaPara.Calidad, a.PayloadJson);
    }

    // ---------- Q3: codigos activos ----------

    [Fact]
    public async Task Q3_codigo_activo_bloquea_el_alta_con_su_nombre()
    {
        var m = await MontarAsync();
        TiposCodigo(m.K);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        await ActivarAsync(m, ep);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica)));
        Assert.Contains("CODIGO SEPSIS", ex.Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Q3_fuga_cancela_los_codigos_activos_y_sus_alertas_en_el_mismo_cierre()
    {
        var m = await MontarAsync();
        TiposCodigo(m.K);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        var c = await ActivarAsync(m, ep);

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Fuga));

        using var db = m.K.Nuevo();
        var cod = db.CodigosActivacion.AsNoTracking().Single(x => x.Id == c.Id);
        Assert.NotNull(cod.CanceladoEn);
        Assert.Equal(UrgenciasEpisodioService.MotivoFugaAbandono, cod.MotivoCancelacion);
        Assert.Contains("\"porEgreso\":true", NuevoValor(m.K, "urgencias.codigo_cancelar", c.Id)!);
        Assert.All(m.K.AlertasDb(ep).Where(a => a.Tipo == UrgenciasAlertaTipos.CodigoActivado), a =>
        {
            Assert.Equal(AlertaEstado.Cerrada, a.Estado);
            Assert.Equal(UrgenciasEpisodioService.MotivoFugaAbandono, a.CerradaMotivo);
        });
        Assert.Contains("\"codigosCancelados\":1", NuevoValor(m.K, "urgencias.cerrar", ep)!);
    }

    // ---------- Q4 / Q6: HC abierta y documentos ----------

    [Fact]
    public async Task Q4_solo_el_alta_medica_exige_la_hc_cerrada_y_la_voluntaria_deja_pendientes()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        Hc(m.K, PacienteDe(m.K, ep), ep, HistoriaClinicaEstado.Abierta, "EVOLUCION", HistoriaClinicaEstado.Abierta);

        Assert.Contains("historia clinica abierta", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica)))).Message);
        var abierto = (await m.K.Urgencias.GetAsync(ep))!;
        Assert.Contains("hcAbierta", abierto.Egreso!.Pendientes);

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaVoluntaria));
        Assert.Equal(EpisodioEstado.Finished, dto.Episodio.Estado);
        Assert.Contains("hcAbierta", dto.Egreso!.Pendientes);
        Assert.Contains("documentoResponsabilidad", dto.Egreso.Pendientes);
        Assert.Contains("\"hcAbierta\":true", NuevoValor(m.K, "urgencias.cerrar", ep)!);
    }

    [Fact]
    public async Task Q6_documento_de_responsabilidad_debe_ser_consentimiento_cerrado_del_mismo_paciente()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        var pac = PacienteDe(m.K, ep);
        var otro = m.K.Paciente("9000");
        var (_, ajeno) = Hc(m.K, otro.Id);
        var (_, evolucion) = Hc(m.K, pac, tipoDoc: "EVOLUCION");
        var (_, abierto) = Hc(m.K, pac, estadoDoc: HistoriaClinicaEstado.Abierta);
        var (_, valido) = Hc(m.K, pac);

        foreach (var doc in new[] { ajeno, evolucion, abierto, Guid.NewGuid() })
            Assert.Contains("consentimiento cerrado", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaVoluntaria) with { DocumentoResponsabilidadId = doc }))).Message);

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaVoluntaria) with { DocumentoResponsabilidadId = valido });
        Assert.Equal(valido, dto.Egreso!.DocumentoResponsabilidadId);
        Assert.DoesNotContain("documentoResponsabilidad", dto.Egreso.Pendientes);
    }

    // ---------- G6: menor sin acompanante ----------

    [Fact]
    public async Task G6_alta_de_menor_exige_documento_permiso_y_aviso_y_el_mensaje_dice_que_falta()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, menor: true));
        var (_, doc) = Hc(m.K, PacienteDe(m.K, ep));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica)));
        Assert.Contains("documento de autorizacion", ex.Message);
        Assert.Contains("urgencias.egreso_menor_autorizar", ex.Message);
        Assert.Contains("aviso a la autoridad", ex.Message);
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Remision, "Hospital Infantil") with { AutorizacionMenorDocumentoId = doc }, permisoMenor: true));
        Assert.DoesNotContain("documento de autorizacion", ex.Message);
        Assert.Contains("aviso a la autoridad", ex.Message);

        await AvisoAsync(m, ep, AvisoAutoridadMotivo.MenorSinAcompanante);
        Assert.Empty(Vivas(m.K, ep, UrgenciasAlertaTipos.MenorSinAcompanante));
        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica) with { AutorizacionMenorDocumentoId = doc }, permisoMenor: true);

        Assert.Equal(doc, dto.Egreso!.AutorizacionMenorDocumentoId);
        Assert.Empty(dto.Egreso.Pendientes);
        Assert.Equal(1, m.K.Auditorias("urgencias.egreso_menor_autorizar", ep));
    }

    // ---------- IMP-152 (D29): codigo de segunda persona, configurable por sede ----------

    [Fact]
    public async Task IMP152_con_la_politica_el_egreso_del_menor_exige_el_codigo_de_otra_persona()
    {
        var m = await MontarAsync(conAutorizaciones: true);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { EgresoMenorExigeCodigo = true });
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, menor: true));
        var (_, doc) = Hc(m.K, PacienteDe(m.K, ep));
        await AvisoAsync(m, ep, AvisoAutoridadMotivo.MenorSinAcompanante);
        var cmd = Cmd(ep, EpisodioTipoEgreso.AltaMedica) with { AutorizacionMenorDocumentoId = doc };
        Task<string> CodigoAsync(Guid quien, string operacion) => m.K.Autorizaciones!.GenerarAsync("Aval de prueba", "COORDINADOR", quien, operacion, true);
        async Task<string> ErrorAsync(string? codigo) => (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, cmd with { CodigoAutorizacionMenor = codigo }, permisoMenor: true))).Message;

        Assert.Contains("codigo de autorizacion generado por otra persona", await ErrorAsync(null));
        Assert.Contains("no encontrado", await ErrorAsync("NOEXISTE"));
        Assert.Equal(AutorizacionTokenService.MsgMismoUsuario, await ErrorAsync(await CodigoAsync(Kit.UsuarioA, AutorizacionOperaciones.UrgenciasEgresoMenor)));
        Assert.Equal(AutorizacionTokenService.MsgOtraOperacion, await ErrorAsync(await CodigoAsync(Kit.UsuarioB, AutorizacionOperaciones.UrgenciasOverrideTriaje)));
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);

        var codigo = await CodigoAsync(Kit.UsuarioB, AutorizacionOperaciones.UrgenciasEgresoMenor);
        var dto = await CerrarAsync(m, cmd with { CodigoAutorizacionMenor = codigo }, permisoMenor: true);

        Assert.Equal(EpisodioEstado.Finished, dto.Episodio.Estado);
        using var db = m.K.Nuevo();
        var token = db.AutorizacionTokens.AsNoTracking().Single(t => t.Codigo == codigo);
        Assert.Equal((AutorizacionTokenEstado.Usado, (Guid?)ep, (Guid?)Kit.UsuarioA), (token.Estado, token.OperacionRef, token.UsadoPorUserId));
        var auditoria = NuevoValor(m.K, "urgencias.egreso_menor_autorizar", ep)!;
        Assert.Contains(token.Id.ToString(), auditoria);
        Assert.Contains(Kit.UsuarioB.ToString(), auditoria);
        Assert.DoesNotContain(codigo, auditoria);
    }

    [Fact]
    public async Task IMP152_con_la_politica_y_sin_el_servicio_de_codigos_no_se_cierra_y_la_fuga_no_pide_codigo()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { EgresoMenorExigeCodigo = true });
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, menor: true));
        var (_, doc) = Hc(m.K, PacienteDe(m.K, ep));
        await AvisoAsync(m, ep, AvisoAutoridadMotivo.MenorSinAcompanante);

        Assert.Contains("codigo de autorizacion", (await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m,
            Cmd(ep, EpisodioTipoEgreso.AltaMedica) with { AutorizacionMenorDocumentoId = doc, CodigoAutorizacionMenor = "ABC123" }, permisoMenor: true))).Message);
        Assert.Equal(EpisodioEstado.Finished, (await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Fuga))).Episodio.Estado);
    }

    [Fact]
    public async Task G12_menor_que_se_fuga_deja_la_alerta_viva_y_el_aviso_posterior_la_cierra()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, menor: true));

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Fuga));
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);   // el barrido respeta el pendiente

        Assert.Contains("avisoAutoridadMenor", dto.Egreso!.Pendientes);
        var a = Assert.Single(Vivas(m.K, ep, UrgenciasAlertaTipos.MenorSinAcompanante));
        Assert.Contains(UrgenciasAlertaPara.TrabajoSocial, a.PayloadJson);
        Assert.Contains("\"pendienteAvisoMenor\":true", NuevoValor(m.K, "urgencias.cerrar", ep)!);

        m.K.Clock.Now = Kit.Ahora.AddMinutes(30);
        var despues = await AvisoAsync(m, ep, AvisoAutoridadMotivo.MenorSinAcompanante);

        Assert.Empty(Vivas(m.K, ep, UrgenciasAlertaTipos.MenorSinAcompanante));
        Assert.DoesNotContain("avisoAutoridadMenor", despues.Egreso!.Pendientes);
        var aviso = Assert.Single(despues.Egreso.AvisosAutoridad);
        Assert.Equal("RAD-778899", aviso.Radicado);
        var audit = NuevoValor(m.K, "urgencias.aviso_autoridad", ep)!;
        Assert.DoesNotContain("RAD-778899", audit);   // Q8 / G16
        Assert.DoesNotContain("Nota reservada", audit);
        Assert.Contains("\"episodioCerrado\":true", audit);
    }

    // ---------- G8: violencia ----------

    [Fact]
    public async Task G12_violencia_no_bloquea_la_notificacion_sobrevive_y_el_reporte_la_cierra()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, violencia: true));

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);

        Assert.Contains("reporteViolencia", dto.Egreso!.Pendientes);
        var a = Assert.Single(Vivas(m.K, ep, UrgenciasAlertaTipos.NotificacionObligatoria));
        Assert.Contains("reportePendiente", a.PayloadJson);
        Assert.Contains(UrgenciasAlertaPara.Calidad, a.PayloadJson);

        var despues = await AvisoAsync(m, ep, AvisoAutoridadMotivo.Violencia, canal: "SIVIGILA", radicado: "SIV-1");
        Assert.Empty(Vivas(m.K, ep, UrgenciasAlertaTipos.NotificacionObligatoria));
        Assert.DoesNotContain("reporteViolencia", despues.Egreso!.Pendientes);
    }

    [Fact]
    public async Task Q8_aviso_a_la_autoridad_valida_permiso_campos_hora_y_marca()
    {
        var m = await MontarAsync();
        var ep = await LlegarAsync(m, violencia: true, suicida: true, llegadaEn: Kit.Ahora.AddMinutes(-30));

        Assert.Contains("ver_casos_sensibles", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AvisoAsync(m, ep, AvisoAutoridadMotivo.Violencia, permiso: false))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AvisoAsync(m, ep, AvisoAutoridadMotivo.Violencia, canal: " "));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AvisoAsync(m, ep, AvisoAutoridadMotivo.Violencia, radicado: ""));
        Assert.Contains("futura", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AvisoAsync(m, ep, AvisoAutoridadMotivo.Violencia, hora: Kit.Ahora.AddMinutes(10)))).Message);
        Assert.Contains("anterior a la llegada", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AvisoAsync(m, ep, AvisoAutoridadMotivo.Violencia, hora: Kit.Ahora.AddMinutes(-45)))).Message);
        Assert.Contains("menor sin acompanante", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AvisoAsync(m, ep, AvisoAutoridadMotivo.MenorSinAcompanante))).Message);

        // Abierto y con conducta suicida: la notificacion sigue por esa causa hasta el egreso.
        await AvisoAsync(m, ep, AvisoAutoridadMotivo.Violencia);
        Assert.Single(Vivas(m.K, ep, UrgenciasAlertaTipos.NotificacionObligatoria));
        Assert.DoesNotContain("reporteViolencia", (await m.K.Urgencias.GetAsync(ep))!.Egreso!.Pendientes);
    }

    // ---------- G7 / D26: conducta suicida ----------

    [Fact]
    public async Task G7_suicida_que_se_fuga_crea_alertas_criticas_neutras_que_sobreviven()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, suicida: true));

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Fuga));
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);

        var sm = Assert.Single(Vivas(m.K, ep, UrgenciasEgresoAlertaTipos.SaludMental));
        var ts = Assert.Single(Vivas(m.K, ep, UrgenciasEgresoAlertaTipos.TrabajoSocial));
        Assert.All(new[] { sm, ts }, a =>
        {
            Assert.Equal(AlertaSeveridad.Critica, a.Severidad);
            Assert.StartsWith("Seguimiento inmediato tras salida no prevista", a.Titulo);
            Assert.DoesNotContain("suicid", a.Titulo, StringComparison.OrdinalIgnoreCase);
        });
        Assert.Contains(UrgenciasAlertaPara.Psiquiatria, sm.PayloadJson);
        Assert.Contains(UrgenciasAlertaPara.TrabajoSocial, ts.PayloadJson);
        Assert.Empty(Vivas(m.K, ep, UrgenciasAlertaTipos.NotificacionObligatoria));   // sin violencia pendiente se cierra
    }

    [Fact]
    public async Task D26_alta_suicida_exige_evaluacion_psiquiatrica_y_traslado_la_deja_pendiente()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m, suicida: true));
        var sinMarca = await EnAtencionAsync(m, await LlegarAsync(m, "2000"), box: 1);
        var (hcAjena, _) = Hc(m.K, m.K.Paciente("9100").Id);

        Assert.Contains("evaluacion psiquiatrica", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica)))).Message);
        Assert.Contains("urgencias.atender", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarEvaluacionPsiquiatricaAsync(ep, null, null, true, false))).Message);
        Assert.Contains("conducta suicida", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarEvaluacionPsiquiatricaAsync(sinMarca, null, null, true, true))).Message);
        Assert.Contains("no es del paciente", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.RegistrarEvaluacionPsiquiatricaAsync(ep, hcAjena, null, true, true))).Message);

        var conEval = await m.K.Urgencias.RegistrarEvaluacionPsiquiatricaAsync(ep, null, "Valorado por psiquiatria", true, true);
        Assert.NotNull(conEval.Egreso!.EvaluacionPsiquiatrica);
        Assert.DoesNotContain("Valorado", NuevoValor(m.K, "urgencias.evaluacion_psiquiatrica", ep)!);
        Assert.Equal(EpisodioEstado.Finished, (await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica))).Episodio.Estado);

        var traslado = await EnAtencionAsync(m, await LlegarAsync(m, "3000", suicida: true), box: 2);
        var dto = await CerrarAsync(m, Cmd(traslado, EpisodioTipoEgreso.Traslado, "Clinica de salud mental"));
        Assert.Contains("evaluacionPsiquiatrica", dto.Egreso!.Pendientes);
        Assert.Empty(Vivas(m.K, traslado, UrgenciasEgresoAlertaTipos.SaludMental));   // traslado no es salida no prevista
    }

    // ---------- G9: NN ----------

    [Fact]
    public async Task G9_nn_sin_identificar_cierra_con_motivo_propio_y_puede_salir_de_alta()
    {
        var m = await MontarAsync();
        var ep = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true)).Episodio.Id;
        await EnAtencionAsync(m, ep);
        using (var db = m.K.Nuevo())
        {
            db.AlertasClinicas.Add(new AlertaClinica
            {
                TenantId = Kit.TenantA, Modulo = AlertaModulo.Urgencias, Tipo = UrgenciasAlertaTipos.NnProlongado, EpisodioId = ep,
                Severidad = AlertaSeveridad.Advertencia, Titulo = "NN sin identificar", CreadaEn = Kit.Ahora,
            });
            db.SaveChanges();
        }

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));

        Assert.Equal(EpisodioEstado.Finished, dto.Episodio.Estado);
        var nn = Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.NnProlongado);
        Assert.Equal(AlertaEstado.Cerrada, nn.Estado);
        Assert.Equal(UrgenciasEpisodioService.MotivoNnSinIdentificar, nn.CerradaMotivo);
        Assert.True(m.K.PacienteDb(dto.Episodio.PacienteId).Activo);   // el provisional no se toca (P8 = USUARIO)
        Assert.Contains("\"esNn\":true", NuevoValor(m.K, "urgencias.cerrar", ep)!);
    }

    // ---------- G2: box, reevaluaciones, alertas y listeners ----------

    [Fact]
    public async Task G2_box_a_limpieza_o_disponible_con_permiso_y_reevaluaciones_y_alertas_cerradas()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { SeguirReevaluandoEnAtencion = true });
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        Assert.Contains(m.K.ReevaluacionesDb(ep), r => r.Estado == ReevaluacionEstado.Pendiente);
        var otro = await EnAtencionAsync(m, await LlegarAsync(m, "2000"), box: 1);

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));
        await CerrarAsync(m, Cmd(otro, EpisodioTipoEgreso.AltaMedica) with { SaltarLimpieza = true }, permisoSaltar: true);

        Assert.Equal(LocationEstado.Limpieza, m.K.Location(m.Boxes[0]).Estado);
        Assert.Equal(LocationEstado.Disponible, m.K.Location(m.Boxes[1]).Estado);
        Assert.All(m.K.ReevaluacionesDb(ep), r => Assert.NotEqual(ReevaluacionEstado.Pendiente, r.Estado));
        Assert.Contains(m.K.ReevaluacionesDb(ep), r => r.CanceladaMotivo == UrgenciasEpisodioService.MotivoCerrado);
        Assert.Empty(m.K.AlertasDb(ep).Where(a => a.Estado != AlertaEstado.Cerrada));
        using var db = m.K.Nuevo();   // G13: ni box ni reserva abiertos tras el cierre
        Assert.False(db.EpisodioUbicaciones.Any(u => (u.EpisodioId == ep || u.EpisodioId == otro) && u.Hasta == null));
    }

    [Fact]
    public async Task G2_listeners_despues_del_commit_en_orden_y_uno_que_lanza_no_frena_ni_revierte()
    {
        var registro = new List<string>();
        var m = await MontarAsync(listeners: [new ListenerQueLanza(registro), new ListenerQueAnota(registro)]);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));

        await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.Traslado)));
        Assert.Empty(registro);   // un cierre rechazado no llama a nadie

        var dto = await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));

        Assert.Equal(new[] { "lanza", $"anota:{ep}:Finished:hijo=" }, registro.ToArray());
        Assert.Equal(EpisodioEstado.Finished, dto.Episodio.Estado);
        Assert.Equal(EpisodioEstado.Finished, m.K.Episodio(ep).Estado);
    }

    private sealed class ListenerQueLanza(List<string> registro) : IUrgenciasEgresoListener
    {
        public Task OnEgresoAsync(UrgenciasEpisodioDto episodio, CerrarUrgenciasCmd cmd, Guid? episodioHijoId, CancellationToken ct)
        {
            registro.Add("lanza");
            throw new InvalidOperationException("Capa 9 no disponible");
        }
    }

    private sealed class ListenerQueAnota(List<string> registro) : IUrgenciasEgresoListener
    {
        public Task OnEgresoAsync(UrgenciasEpisodioDto episodio, CerrarUrgenciasCmd cmd, Guid? episodioHijoId, CancellationToken ct)
        {
            registro.Add($"anota:{episodio.Episodio.Id}:{episodio.Episodio.Estado}:hijo={episodioHijoId}");
            return Task.CompletedTask;
        }
    }

    // ---------- G11: reconsulta ----------

    [Fact]
    public async Task G11_reconsulta_en_72h_marca_el_episodio_y_alerta_al_medico_que_cerro_si_sigue_activo()
    {
        var m = await MontarAsync();
        using (var db = m.K.Nuevo())
        {
            db.TenantUsers.Add(new TenantUser { TenantId = Kit.TenantA, PlatformUserId = Kit.UsuarioA, Email = "medico@visal.test", Status = PlatformUserStatus.Active });
            db.SaveChanges();
        }
        var primero = await EnAtencionAsync(m, await LlegarAsync(m, "5000"));
        await CerrarAsync(m, Cmd(primero, EpisodioTipoEgreso.AltaMedica));

        m.K.Clock.Now = Kit.Ahora.AddHours(30);
        var pac = PacienteDe(m.K, primero);
        var segundo = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac)).Episodio.Id;

        var dto = (await m.K.Urgencias.GetAsync(segundo))!;
        Assert.Equal(primero, dto.ReconsultaDe!.EpisodioId);
        Assert.Null(dto.ReconsultaDe.MismaCausa);
        var a = Assert.Single(m.K.AlertasDb(segundo), x => x.Tipo == UrgenciasEgresoAlertaTipos.Reconsulta);
        Assert.Equal(AlertaSeveridad.Info, a.Severidad);
        Assert.Equal(Kit.UsuarioA, a.DestinatarioUsuarioId);
        Assert.Equal(1, m.K.Auditorias("urgencias.reconsulta_detectada", segundo));

        Assert.Contains("marcar la reconsulta", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.MarcarReconsultaMismaCausaAsync(segundo, true, "", true))).Message);
        Assert.Contains("urgencias.atender", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.MarcarReconsultaMismaCausaAsync(segundo, true, "Mismo dolor abdominal", false))).Message);
        var marcado = await m.K.Urgencias.MarcarReconsultaMismaCausaAsync(segundo, true, "Mismo dolor abdominal", true);
        Assert.True(marcado.ReconsultaDe!.MismaCausa);
        Assert.Contains("\"mismaCausa\":true", NuevoValor(m.K, "urgencias.reconsulta_misma_causa", segundo)!);
        Assert.DoesNotContain("abdominal", NuevoValor(m.K, "urgencias.reconsulta_misma_causa", segundo)!);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.MarcarReconsultaMismaCausaAsync(primero, true, "No aplica aqui", true));
    }

    [Fact]
    public async Task G11_fuera_de_72h_cancelado_o_sin_medico_activo_no_marca_o_alerta_a_la_unidad()
    {
        var m = await MontarAsync();
        var viejo = await EnAtencionAsync(m, await LlegarAsync(m, "5000"));
        await CerrarAsync(m, Cmd(viejo, EpisodioTipoEgreso.AltaMedica));
        var pac = PacienteDe(m.K, viejo);

        m.K.Clock.Now = Kit.Ahora.AddHours(73);
        var tarde = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac)).Episodio.Id;
        Assert.Null((await m.K.Urgencias.GetAsync(tarde))!.ReconsultaDe);
        Assert.DoesNotContain(m.K.AlertasDb(tarde), a => a.Tipo == UrgenciasEgresoAlertaTipos.Reconsulta);

        // El cancelado no cuenta; el ultimo cierre valido (sin TenantUser activo) alerta a la unidad sin destinatario.
        await m.K.Urgencias.CancelarAsync(tarde, "Registro duplicado por error");
        m.K.Clock.Now = Kit.Ahora.AddHours(74);
        var otra = await EnAtencionAsync(m, (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac)).Episodio.Id, box: 1);
        Assert.Null((await m.K.Urgencias.GetAsync(otra))!.ReconsultaDe);
        await CerrarAsync(m, Cmd(otra, EpisodioTipoEgreso.AltaMedica));
        m.K.Clock.Now = Kit.Ahora.AddHours(80);
        var nueva = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac)).Episodio.Id;
        Assert.Equal(otra, (await m.K.Urgencias.GetAsync(nueva))!.ReconsultaDe!.EpisodioId);
        Assert.Null(Assert.Single(m.K.AlertasDb(nueva), a => a.Tipo == UrgenciasEgresoAlertaTipos.Reconsulta).DestinatarioUsuarioId);

        // NN: no hay paciente con quien cruzar.
        var nn = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true)).Episodio.Id;
        Assert.Null((await m.K.Urgencias.GetAsync(nn))!.ReconsultaDe);
    }

    // ---------- Ola 8A: O4 de la 6A (NN reconciliado) y O6 de la 6A (unidades del worker) ----------

    [Fact]
    public async Task O8A_nn_reconciliado_cruza_reconsulta_contra_su_hora_de_llegada()
    {
        var m = await MontarAsync();
        var previo = await EnAtencionAsync(m, await LlegarAsync(m, "5000"));
        await CerrarAsync(m, Cmd(previo, EpisodioTipoEgreso.AltaMedica));
        var real = PacienteDe(m.K, previo);

        // Llega NN 10 h despues: sin paciente no cruza; al confirmar la reconciliacion (otro dia) cruza con la llegada.
        m.K.Clock.Now = Kit.Ahora.AddHours(10);
        var nn = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true)).Episodio.Id;
        Assert.Null((await m.K.Urgencias.GetAsync(nn))!.ReconsultaDe);
        m.K.Clock.Now = Kit.Ahora.AddHours(90);
        m.K.Tenant.UserId = Kit.UsuarioA;
        await m.K.Urgencias.SolicitarReconciliacionAsync(nn, real, "Familiar trae documento", true);
        m.K.Tenant.UserId = Kit.UsuarioB;
        var c = await m.K.Urgencias.ConfirmarReconciliacionAsync(nn, true);
        Assert.Equal(previo, c.ReconsultaDe!.EpisodioId);
        Assert.Single(m.K.AlertasDb(nn), a => a.Tipo == UrgenciasEgresoAlertaTipos.Reconsulta);
        Assert.Equal(1, m.K.Auditorias("urgencias.reconsulta_detectada", nn));

        // NN que llego a las 80 h del cierre: reconciliado, no cruza.
        m.K.Clock.Now = Kit.Ahora.AddHours(80);
        var tarde = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true)).Episodio.Id;
        m.K.Clock.Now = Kit.Ahora.AddHours(91);
        m.K.Tenant.UserId = Kit.UsuarioA;
        var otro = m.K.Paciente("5001").Id;
        await m.K.Urgencias.SolicitarReconciliacionAsync(tarde, otro, "Familiar trae documento", true);
        m.K.Tenant.UserId = Kit.UsuarioB;
        Assert.Null((await m.K.Urgencias.ConfirmarReconciliacionAsync(tarde, true)).ReconsultaDe);
        Assert.DoesNotContain(m.K.AlertasDb(tarde), a => a.Tipo == UrgenciasEgresoAlertaTipos.Reconsulta);
    }

    [Fact]
    public async Task O8A_worker_lista_observacion_solo_en_sedes_con_urgencias()
    {
        var m = await MontarAsync();
        var (obs, _) = await m.K.UnidadAsync(m.Suc, "OBS", LocationServicio.Observacion, boxes: 1);
        var sinUrgencias = m.K.Sucursal("SUR");
        var (obsSola, _) = await m.K.UnidadAsync(sinUrgencias, "OBX", LocationServicio.Observacion, boxes: 1);

        var unidades = await m.K.Vencimientos.ListarUnidadesAsync();
        Assert.Contains(m.Unidad, unidades);
        Assert.Contains(obs, unidades);
        Assert.DoesNotContain(obsSola, unidades);
    }

    [Fact]
    public async Task O8A_certificante_solo_de_la_sede_del_episodio()
    {
        var m = await MontarAsync();
        var pasto = m.K.Profesional("MEDICO PASTO", "PASTO");
        var sinSede = m.K.Profesional("MEDICO SIN SEDE", null);
        var caliMinusculas = m.K.Profesional("MEDICO CALI DOS", "  santiago de cali ");
        // R-fix H-R-7: todos con el tipo permitido; la sede sigue filtrando por si sola.
        await m.K.CertificantesAsync(m.Suc.Id, m.Medico, pasto.Id, sinSede.Id, caliMinusculas.Id);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));

        var lista = (await m.K.Urgencias.ListarCertificantesAsync(ep)).Select(p => p.Id).ToList();
        Assert.Contains(m.Medico, lista);
        Assert.Contains(caliMinusculas.Id, lista);
        Assert.DoesNotContain(pasto.Id, lista);
        Assert.DoesNotContain(sinSede.Id, lista);

        var baseCmd = Cmd(ep, EpisodioTipoEgreso.Fallecimiento) with { CausaMuerteCodigo = "BA41", CausaMuerteNombre = "Infarto agudo de miocardio" };
        foreach (var otro in new[] { pasto.Id, sinSede.Id })
            Assert.Equal(UrgenciasEpisodioService.MsgCertificanteOtraSede, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CerrarAsync(m, baseCmd with { MedicoCertificanteProfesionalId = otro }))).Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);

        var dto = await CerrarAsync(m, baseCmd with { MedicoCertificanteProfesionalId = caliMinusculas.Id });
        Assert.Equal("MEDICO CALI DOS", dto.Egreso!.Fallecimiento!.CertificanteNombre);
    }

    // ---------- G10: observacion sin episodio hijo ----------

    [Fact]
    public async Task G10_pasar_a_observacion_aparece_en_su_columna_y_el_cierre_libera_el_box_de_observacion()
    {
        var m = await MontarAsync();
        var (obs, obsBoxes) = await m.K.UnidadAsync(m.Suc, "OBS", LocationServicio.Observacion, boxes: 2);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        var triado = await LlegarAsync(m, "2000");
        await m.K.TriarAsync(triado, m.Prot, m.Enfermera);

        Assert.Contains("urgencias.ubicar", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.PasarAObservacionAsync(ep, obsBoxes[0], null, false))).Message);
        Assert.Contains("atencion medica", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.PasarAObservacionAsync(triado, obsBoxes[0], null, true))).Message);
        Assert.Contains("unidad de observacion", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.PasarAObservacionAsync(ep, m.Boxes[2], null, true))).Message);

        var dto = await m.K.Urgencias.PasarAObservacionAsync(ep, obsBoxes[0], "Observacion 6 h", true);

        Assert.True(dto.EnObservacion);
        Assert.Equal(EpisodioEstado.InProgress, dto.Episodio.Estado);
        Assert.Equal(obs, m.K.Episodio(ep).UnidadActualId);
        Assert.Equal(LocationEstado.Limpieza, m.K.Location(m.Boxes[0]).Estado);
        Assert.Equal(1, m.K.Auditorias("urgencias.observacion_pasar", ep));
        var tablero = await m.K.Tablero.GetTableroAsync(m.Unidad);
        Assert.Equal(ep, Assert.Single(tablero.Observacion).EpisodioId);
        Assert.Equal(1, tablero.Contadores.EnObservacion);
        Assert.Equal(2, tablero.Contadores.ObservacionCapacidad);
        Assert.DoesNotContain(tablero.Boxes, b => b.Ocupante?.EpisodioId == ep);

        var otro = await EnAtencionAsync(m, await LlegarAsync(m, "3000"), box: 1);
        Assert.Contains("no esta disponible", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.PasarAObservacionAsync(otro, obsBoxes[0], null, true))).Message);

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));
        Assert.Equal(LocationEstado.Limpieza, m.K.Location(obsBoxes[0]).Estado);
        Assert.Empty((await m.K.Tablero.GetTableroAsync(m.Unidad)).Observacion);
    }

    [Fact]
    public async Task G10_volver_de_observacion_a_un_box_de_urgencias_es_el_mover_normal()
    {
        var m = await MontarAsync();
        var (_, obsBoxes) = await m.K.UnidadAsync(m.Suc, "OBS", LocationServicio.Observacion, boxes: 1);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        await m.K.Urgencias.PasarAObservacionAsync(ep, obsBoxes[0], null, true);

        var dto = await m.K.Urgencias.MoverAsync(new MoverBoxCmd(ep, m.Boxes[1], UbicacionMotivo.Traslado, "Vuelve a urgencias"));

        Assert.False(dto.EnObservacion);
        Assert.Equal(m.Unidad, m.K.Episodio(ep).UnidadActualId);
        Assert.Equal(LocationEstado.Limpieza, m.K.Location(obsBoxes[0]).Estado);
        var t = await m.K.Tablero.GetTableroAsync(m.Unidad);
        Assert.Empty(t.Observacion);
        Assert.Equal(ep, t.Boxes.Single(b => b.LocationId == m.Boxes[1]).Ocupante!.EpisodioId);
    }

    [Fact]
    public async Task G10_sin_box_pasa_directo_a_observacion_y_otra_sede_se_rechaza()
    {
        var m = await MontarAsync();
        var (_, obsBoxes) = await m.K.UnidadAsync(m.Suc, "OBS", LocationServicio.Observacion, boxes: 1);
        var otraSede = m.K.Sucursal("SPS", "PASTO");
        var (_, obsAjenos) = await m.K.UnidadAsync(otraSede, "OBS", LocationServicio.Observacion, boxes: 1);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m), box: -1);

        Assert.Contains("otra sede", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.PasarAObservacionAsync(ep, obsAjenos[0], null, true))).Message);
        var dto = await m.K.Urgencias.PasarAObservacionAsync(ep, obsBoxes[0], null, true);

        Assert.True(dto.EnObservacion);
        Assert.Equal(LocationEstado.Ocupada, m.K.Location(obsBoxes[0]).Estado);
    }

    // ---------- Ola 6B: consultas para la UI ----------

    [Fact]
    public async Task Ola6B_documentos_firmados_con_el_criterio_de_Q6_y_boxes_de_observacion_de_la_sede()
    {
        var m = await MontarAsync();
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        var pac = PacienteDe(m.K, ep);
        var (_, delEpisodio) = Hc(m.K, pac, ep);
        var (_, otraHc) = Hc(m.K, pac);
        Hc(m.K, pac, tipoDoc: "EVOLUCION");
        Hc(m.K, pac, estadoDoc: HistoriaClinicaEstado.Abierta);
        Hc(m.K, m.K.Paciente("9000").Id);

        var docs = await m.K.Urgencias.ListarDocumentosFirmadosAsync(ep);
        Assert.Equal(new[] { delEpisodio, otraHc }.OrderBy(x => x), docs.Select(d => d.Id).OrderBy(x => x));
        Assert.True(docs.Single(d => d.Id == delEpisodio).DelEpisodio);
        Assert.False(docs.Single(d => d.Id == otraHc).DelEpisodio);

        Assert.Empty(await m.K.Urgencias.ListarBoxesObservacionAsync(ep));   // sin unidad de observacion no se ofrece (G10)
        var (_, obsBoxes) = await m.K.UnidadAsync(m.Suc, "OBS", LocationServicio.Observacion, boxes: 2);
        var otraSede = m.K.Sucursal("SPS", "PASTO");
        await m.K.UnidadAsync(otraSede, "OBS", LocationServicio.Observacion, boxes: 1);
        await m.K.Urgencias.PasarAObservacionAsync(ep, obsBoxes[0], null, true);

        var boxes = await m.K.Urgencias.ListarBoxesObservacionAsync(ep);
        Assert.Equal(obsBoxes.OrderBy(x => x), boxes.Select(b => b.BoxId).OrderBy(x => x));
        Assert.Equal(LocationEstado.Ocupada, boxes.Single(b => b.BoxId == obsBoxes[0]).Estado);
        Assert.Equal(LocationEstado.Disponible, boxes.Single(b => b.BoxId == obsBoxes[1]).Estado);
    }

    [Fact]
    public async Task Ola6B_la_lista_de_la_unidad_incluye_observacion_de_su_sede_abierto_y_cerrado()
    {
        var m = await MontarAsync();
        var (_, obsBoxes) = await m.K.UnidadAsync(m.Suc, "OBS", LocationServicio.Observacion, boxes: 1);
        var otraSede = m.K.Sucursal("SPS", "PASTO");
        await m.K.UnidadAsync(otraSede, "OBS", LocationServicio.Observacion, boxes: 1);
        var ep = await EnAtencionAsync(m, await LlegarAsync(m));
        var enUnidad = await LlegarAsync(m, "2000");
        await m.K.Urgencias.PasarAObservacionAsync(ep, obsBoxes[0], null, true);

        var abiertos = await m.K.Urgencias.ListarAsync(new UrgenciasFiltro(null, m.Unidad, null, null, null, null, null, null));
        Assert.Equal(new[] { ep, enUnidad }.OrderBy(x => x), abiertos.Items.Select(x => x.Episodio.Id).OrderBy(x => x));

        await CerrarAsync(m, Cmd(ep, EpisodioTipoEgreso.AltaMedica));
        var todos = await m.K.Urgencias.ListarAsync(new UrgenciasFiltro(null, m.Unidad, null, null, null, null, null, null, SoloAbiertos: false));
        Assert.Contains(todos.Items, x => x.Episodio.Id == ep);
        Assert.Equal(2, todos.Total);
    }

    // ---------- paso 9 del worker ----------

    [Fact]
    public async Task Paso9_barre_episodios_cerrados_por_fuera_de_urgencias_una_sola_vez()
    {
        var m = await MontarAsync();
        TiposCodigo(m.K);
        var ep = await LlegarAsync(m);
        await m.K.TriarAsync(ep, m.Prot, m.Enfermera);
        var c = await ActivarAsync(m, ep);
        Assert.Contains(m.K.ReevaluacionesDb(ep), r => r.Estado == ReevaluacionEstado.Pendiente);
        await m.K.Episodios.CerrarAsync(new CerrarEpisodioCmd(ep, EpisodioTipoEgreso.Abandono, null, null, null, false), false);   // 8.1 directo

        var r1 = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        var r2 = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);

        Assert.True(r1.TerminalesBarridos >= 2);
        Assert.Equal(0, r2.TerminalesBarridos);
        Assert.All(m.K.ReevaluacionesDb(ep), r => Assert.NotEqual(ReevaluacionEstado.Pendiente, r.Estado));
        using var db = m.K.Nuevo();
        Assert.NotNull(db.CodigosActivacion.AsNoTracking().Single(x => x.Id == c.Id).CanceladoEn);
        Assert.Contains("\"porBarrido\":true", NuevoValor(m.K, "urgencias.codigo_cancelar", c.Id)!);
        Assert.Empty(m.K.AlertasDb(ep).Where(a => a.Estado != AlertaEstado.Cerrada));
    }

    // ---------- aislamiento ----------

    [Fact]
    public async Task Aislamiento_otro_tenant_no_cierra_ni_registra_sobre_el_episodio()
    {
        var nombre = Guid.NewGuid().ToString();
        var a = await MontarAsync(nombre);
        var ep = await EnAtencionAsync(a, await LlegarAsync(a, menor: true, suicida: true));
        var b = await MontarAsync(nombre, Kit.TenantB);

        await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarAsync(b, Cmd(ep, EpisodioTipoEgreso.AltaVoluntaria)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AvisoAsync(b, ep, AvisoAutoridadMotivo.MenorSinAcompanante));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.K.Urgencias.RegistrarEvaluacionPsiquiatricaAsync(ep, null, null, true, true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.K.Urgencias.MarcarReconsultaMismaCausaAsync(ep, true, "Intento ajeno", true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.K.Urgencias.PasarAObservacionAsync(ep, a.Boxes[1], null, true));

        Assert.Equal(EpisodioEstado.InProgress, a.K.Episodio(ep).Estado);
        Assert.DoesNotContain("avisosAutoridad", a.K.Episodio(ep).DatosExtraJson ?? "");
    }
}
