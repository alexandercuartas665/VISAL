using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Tenancy.WhatsApp;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8D (alcance aprobado por nivel4 con P1-P12): tiempo maximo de la reserva de un codigo (U8), rol destino de
/// las alertas de Trabajo Social / Psiquiatria / Calidad (U9), WhatsApp real de codigos con destinatarios por sede
/// (U14) y checklist de saturacion por nivel (U15). InMemory: la FK Restrict de los roles, la reserva en Postgres y el
/// sembrado del tenant nuevo van en UrgenciasOla8DPgTests.
/// </summary>
public sealed class Ola8DServicioTests
{
    // Telefonos de prueba sin dueno (prefijo 57 + ceros); nunca numeros reales.
    private const string Tel1 = "570000001111";
    private const string Tel2 = "570000002222";

    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Enfermera, Guid Medico, Guid Prot);

    private static async Task<Montaje> MontarAsync(string? dbName = null, Guid? tenantId = null)
    {
        var k = new Kit(tenantId ?? Kit.TenantA, dbName ?? Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s, boxes: 3);
        return new Montaje(k, s, u, b, k.Profesional("ENFERMERA").Id, k.Profesional("MEDICO URGENCIAS").Id, k.Protocolo(s.Id));
    }

    private static void Tipos(Kit k, params string[] codigos)
    {
        using var db = k.Nuevo();
        foreach (var c in codigos)
            db.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = k.Tenant.TenantId!.Value, Codigo = c, Nombre = "CODIGO " + c.ToUpperInvariant(), RequiereEpisodio = c != "Desastre", Activo = true,
            });
        db.SaveChanges();
    }

    private static Guid Rol(Kit k, string nombre, bool activo = true, Guid? tenantId = null)
    {
        using var db = k.Nuevo();
        var r = new Rol { TenantId = tenantId ?? k.Tenant.TenantId!.Value, Nombre = nombre, Activo = activo };
        db.Roles.Add(r);
        db.SaveChanges();
        return r.Id;
    }

    private static string Destinatarios(params (string Nombre, string Telefono, string[] Tipos)[] d) =>
        System.Text.Json.JsonSerializer.Serialize(d.Select(x => new { nombre = x.Nombre, telefono = x.Telefono, tipos = x.Tipos }));

    private static string? NuevoValor(Kit k, string accion, Guid entidad)
    {
        using var db = k.Nuevo();
        return db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion && a.EntityId == entidad)
            .Select(a => a.NewValue).FirstOrDefault();
    }

    private static UrgenciasPolicy PoliticaDb(Kit k, Guid? sucursalId)
    {
        using var db = k.Nuevo();
        return db.UrgenciasPolicies.AsNoTracking().Single(p => p.SucursalId == sucursalId);
    }

    // ---------- P4 / P6 / Q-8D-2: validador de dominio ----------

    [Fact]
    public void Validador_reserva_entre_5_y_240_minutos_y_null_valido()
    {
        Assert.Null(UrgenciasPolicyValidator.ValidarReservaTraumaMin(null));
        Assert.Null(UrgenciasPolicyValidator.ValidarReservaTraumaMin(5));
        Assert.Null(UrgenciasPolicyValidator.ValidarReservaTraumaMin(240));
        Assert.Equal("El tiempo maximo de un box reservado debe estar entre 5 y 240 minutos.", UrgenciasPolicyValidator.ValidarReservaTraumaMin(4));
        Assert.NotNull(UrgenciasPolicyValidator.ValidarReservaTraumaMin(241));
    }

    [Fact]
    public void Validador_destinatarios_tope_nombre_telefono_y_repetidos()
    {
        Assert.Empty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(null));
        Assert.Empty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp("[]"));
        Assert.Empty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios(("Coordinador", Tel1, []), ("Jefe", "570000000000123", ["Trauma"]))));

        Assert.Contains(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios(("Coordinador", "+" + Tel1, []))),
            e => e.Contains("sin + ni espacios"));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios(("Coordinador", "570000001", []))));         // 9 digitos
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios(("Coordinador", "5700000011112222", []))));  // 16 digitos
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios(("Coordinador", "57000 0001111", []))));
        Assert.Contains("Hay telefonos de WhatsApp repetidos.", UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(
            Destinatarios(("Uno", Tel1, []), ("Dos", Tel1, []))));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios((new string('N', 81), Tel1, []))));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios((" ", Tel1, []))));
        var once = Enumerable.Range(0, 11).Select(i => ($"P{i}", "5700000010" + i.ToString("00"), Array.Empty<string>())).ToArray();
        Assert.Contains(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp(Destinatarios(once)), e => e.Contains("maximo 10"));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarDestinatariosWhatsApp("{\"nombre\":\"x\"}"));
    }

    [Fact]
    public void Validador_checklist_niveles_tope_largo_vacios_y_repetidos()
    {
        Assert.Empty(UrgenciasPolicyValidator.ValidarSaturacionChecklist(null));
        Assert.Empty(UrgenciasPolicyValidator.ValidarSaturacionChecklist("{\"Roja\":[\"Suspender electivos\"],\"negra\":[\"Desviar\"]}"));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarSaturacionChecklist("{\"Morada\":[\"x\"]}"));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarSaturacionChecklist("[\"x\"]"));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarSaturacionChecklist("{\"Roja\":[\"\"]}"));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarSaturacionChecklist("{\"Roja\":[\"Uno\",\"uno\"]}"));
        Assert.NotEmpty(UrgenciasPolicyValidator.ValidarSaturacionChecklist("{\"Roja\":[\"" + new string('a', 151) + "\"]}"));
        var once = System.Text.Json.JsonSerializer.Serialize(new { Roja = Enumerable.Range(0, 11).Select(i => "Accion " + i) });
        Assert.Contains(UrgenciasPolicyValidator.ValidarSaturacionChecklist(once), e => e.Contains("maximo 10"));
    }

    // ---------- P3 / P4 / P8 / Q-8D-8: guardado de la politica ----------

    [Fact]
    public async Task Guardar_valida_rol_destino_existente_del_tenant_y_activo()
    {
        var m = await MontarAsync();
        var activo = Rol(m.K, "TRABAJO SOCIAL");
        var inactivo = Rol(m.K, "PSIQUIATRIA VIEJO", activo: false);
        var otroTenant = Rol(m.K, "CALIDAD OTRA IPS", tenantId: Kit.TenantB);

        Assert.Equal("El rol elegido para Psiquiatria no existe o esta inactivo.", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.PoliticaAsync(m.Suc.Id, p => p with { RolPsiquiatriaId = inactivo }))).Message);
        Assert.Equal(UrgenciasPolicyService.MsgRolDestino("Calidad"), (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.PoliticaAsync(m.Suc.Id, p => p with { RolCalidadId = otroTenant }))).Message);
        Assert.Equal(UrgenciasPolicyService.MsgRolDestino("Trabajo Social"), (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.PoliticaAsync(m.Suc.Id, p => p with { RolTrabajoSocialId = Guid.NewGuid() }))).Message);

        var ok = await m.K.PoliticaAsync(m.Suc.Id, p => p with { RolTrabajoSocialId = activo });
        Assert.Equal(activo, ok.RolTrabajoSocialId);
        Assert.Equal(activo, ok.RolDestino(UrgenciasAlertaPara.TrabajoSocial));
        Assert.Null(ok.RolDestino(UrgenciasAlertaPara.Psiquiatria));
    }

    [Fact]
    public async Task Guardar_valida_codigos_contra_el_catalogo_y_audita_telefonos_enmascarados()
    {
        var m = await MontarAsync();
        Tipos(m.K, "Trauma", "Ictus");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.PoliticaAsync(m.Suc.Id, p => p with
        {
            CodigosWhatsAppDestinatariosJson = Destinatarios(("Coordinador", Tel1, ["Trauma", "Fantasma"])),
        }));
        Assert.Equal("Codigos que no estan en el catalogo: Fantasma.", ex.Message);

        var dto = await m.K.PoliticaAsync(m.Suc.Id, p => p with
        {
            CodigosWhatsAppDestinatariosJson = Destinatarios(("  Coordinador urgencias ", " " + Tel1 + " ", ["trauma"]), ("Jefe de turno", Tel2, [])),
        });
        // Normalizado (recortado) y completo en la fila; en la auditoria solo los ultimos 4 digitos.
        var leidos = UrgenciasPolicyValidator.LeerDestinatariosWhatsApp(dto.CodigosWhatsAppDestinatariosJson)!;
        Assert.Equal(new[] { "Coordinador urgencias", "Jefe de turno" }, leidos.Select(d => d.Nombre));
        Assert.Equal(Tel1, leidos[0].Telefono);
        var audit = NuevoValor(m.K, "urgencias.policy.guardar", dto.Id)!;
        Assert.DoesNotContain(Tel1, audit);
        Assert.DoesNotContain(Tel2, audit);
        Assert.Contains("********1111", audit);
        Assert.Equal("********2222", UrgenciasPolicyService.Enmascarar(Tel2));
        Assert.Equal("***", UrgenciasPolicyService.Enmascarar("123"));

        // Lista vacia = null.
        Assert.Null((await m.K.PoliticaAsync(m.Suc.Id, p => p with { CodigosWhatsAppDestinatariosJson = "[]" })).CodigosWhatsAppDestinatariosJson);
    }

    [Fact]
    public async Task Q4_y_Borrador_aplican_a_los_seis_campos_nuevos_incluido_solo_cambiar_un_telefono()
    {
        var m = await MontarAsync();
        Tipos(m.K, "Trauma");
        var rol = Rol(m.K, "CALIDAD");
        UrgenciasPolicyDto Base(UrgenciasPolicyDto p) => p with
        {
            ReservaTraumaMin = 30, RolCalidadId = rol, CodigosWhatsAppDestinatariosJson = Destinatarios(("Coordinador", Tel1, [])),
            SaturacionChecklistJson = "{\"Roja\":[\"Suspender electivos\"]}",
        };
        var dto = await m.K.PoliticaAsync(m.Suc.Id, Base);

        // Los 6 campos quedan en la fila (Copiar).
        var fila = PoliticaDb(m.K, m.Suc.Id);
        Assert.Equal((30, (Guid?)rol, (Guid?)null, (Guid?)null), (fila.ReservaTraumaMin, fila.RolCalidadId, fila.RolTrabajoSocialId, fila.RolPsiquiatriaId));
        Assert.Contains(Tel1, fila.CodigosWhatsAppDestinatariosJson);
        Assert.Equal("{\"Roja\":[\"Suspender electivos\"]}", fila.SaturacionChecklistJson);

        // Aprobada: guardar igual no cambia nada; cambiar solo el telefono la devuelve a Borrador.
        using (var db = m.K.Nuevo()) { db.UrgenciasPolicies.Single(p => p.Id == dto.Id).Estado = ProtocoloEstado.Aprobado; db.SaveChanges(); }
        await m.K.PoliticaAsync(m.Suc.Id, Base);
        Assert.Equal(ProtocoloEstado.Aprobado, PoliticaDb(m.K, m.Suc.Id).Estado);
        await m.K.PoliticaAsync(m.Suc.Id, p => Base(p) with { CodigosWhatsAppDestinatariosJson = Destinatarios(("Coordinador", Tel2, [])) });
        Assert.Equal(ProtocoloEstado.Borrador, PoliticaDb(m.K, m.Suc.Id).Estado);

        // En produccion (Q4) no se cambia ninguno de los campos nuevos.
        using (var db = m.K.Nuevo()) { db.UrgenciasPolicies.Single(p => p.Id == dto.Id).HabilitadoProduccion = true; db.SaveChanges(); }
        foreach (Func<UrgenciasPolicyDto, UrgenciasPolicyDto> cambio in new Func<UrgenciasPolicyDto, UrgenciasPolicyDto>[]
        {
            p => Base(p) with { CodigosWhatsAppDestinatariosJson = Destinatarios(("Coordinador", Tel2, [])), ReservaTraumaMin = 45 },
            p => Base(p) with { CodigosWhatsAppDestinatariosJson = Destinatarios(("Coordinador", Tel1, [])) },
            p => Base(p) with { CodigosWhatsAppDestinatariosJson = Destinatarios(("Coordinador", Tel2, [])), SaturacionChecklistJson = null },
        })
        {
            Assert.Equal(UrgenciasPolicyService.MsgHabilitadaEnProduccion,
                (await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.PoliticaAsync(m.Suc.Id, cambio))).Message);
        }
    }

    // ---------- P2 / U8: tiempo maximo de la reserva ----------

    [Fact]
    public async Task U8_la_reserva_vence_por_su_tiempo_antes_que_la_prealerta_y_es_idempotente()
    {
        var m = await MontarAsync();
        Tipos(m.K, "Trauma");
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { ReservaTraumaMin = 20 });
        var pre = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("8101").Id);   // ETA 15 + 60 por defecto
        await m.K.Codigos.ActivarAsync(new ActivarCodigoCmd(pre.Episodio.Id, "Trauma", m.Boxes[0], AlertaModulo.Urgencias,
            UrgenciasAlertaTipos.CodigoActivado, null), true);
        Assert.Equal(LocationEstado.Reservada, m.K.Location(m.Boxes[0]).Estado);

        m.K.Clock.Now = Kit.Ahora.AddMinutes(19);
        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).ReservasVencidas);
        Assert.Equal(LocationEstado.Reservada, m.K.Location(m.Boxes[0]).Estado);

        m.K.Clock.Now = Kit.Ahora.AddMinutes(21);
        var r = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal((1, 0, 0), (r.ReservasVencidas, r.PrealertasSinLlegada, r.PasosConError));
        Assert.Equal(LocationEstado.Disponible, m.K.Location(m.Boxes[0]).Estado);
        Assert.Equal(EpisodioEstado.Planned, m.K.Episodio(pre.Episodio.Id).Estado);   // la prealerta sigue viva
        Assert.Equal(1, m.K.Auditorias("urgencias.reserva_trauma_vencida", pre.Episodio.Id));
        var alerta = Assert.Single(m.K.AlertasDb(pre.Episodio.Id), a => a.Tipo == UrgenciasAlertaTipos.PrealertaSinLlegada);
        Assert.Contains("\"reservaLiberada\":true", alerta.PayloadJson);
        Assert.Contains("\"reservaTraumaMin\":20", alerta.PayloadJson);
        using (var db = m.K.Nuevo())
        {
            Assert.Contains(db.EpisodioUbicaciones.AsNoTracking().Where(u => u.EpisodioId == pre.Episodio.Id).AsEnumerable(),
                u => u.EsReserva && u.Hasta != null);
        }

        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).ReservasVencidas);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(15 + 60 + 1);   // vence la prealerta: la alerta ya existe, nada se duplica
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Single(m.K.AlertasDb(pre.Episodio.Id), a => a.Tipo == UrgenciasAlertaTipos.PrealertaSinLlegada);
        Assert.Equal(1, m.K.Auditorias("urgencias.reserva_trauma_vencida", pre.Episodio.Id));
    }

    [Fact]
    public async Task U8_con_el_campo_configurado_el_paso_5_no_libera_y_la_reserva_la_libera_su_tiempo()
    {
        var m = await MontarAsync();
        Tipos(m.K, "Trauma");
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { ReservaTraumaMin = 120 });
        var pre = await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("8102").Id);
        await m.K.Codigos.ActivarAsync(new ActivarCodigoCmd(pre.Episodio.Id, "Trauma", m.Boxes[1], AlertaModulo.Urgencias,
            UrgenciasAlertaTipos.CodigoActivado, null), true);

        m.K.Clock.Now = Kit.Ahora.AddMinutes(15 + 60 + 1);
        var r = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal((1, 0), (r.PrealertasSinLlegada, r.ReservasVencidas));
        Assert.Equal(LocationEstado.Reservada, m.K.Location(m.Boxes[1]).Estado);
        var alerta = Assert.Single(m.K.AlertasDb(pre.Episodio.Id), a => a.Tipo == UrgenciasAlertaTipos.PrealertaSinLlegada);
        Assert.DoesNotContain("reservaLiberada", alerta.PayloadJson);
        Assert.Equal(0, m.K.Auditorias("urgencias.reserva_trauma_vencida", pre.Episodio.Id));

        m.K.Clock.Now = Kit.Ahora.AddMinutes(121);
        Assert.Equal(1, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).ReservasVencidas);
        Assert.Equal(LocationEstado.Disponible, m.K.Location(m.Boxes[1]).Estado);
        alerta = Assert.Single(m.K.AlertasDb(pre.Episodio.Id), a => a.Tipo == UrgenciasAlertaTipos.PrealertaSinLlegada);
        Assert.Contains("\"reservaLiberada\":true", alerta.PayloadJson);   // payload actualizado sobre la misma alerta
        Assert.Equal(1, m.K.Auditorias("urgencias.reserva_trauma_vencida", pre.Episodio.Id));
    }

    // ---------- P3 / U9: rol destino de las alertas de egreso ----------

    private static async Task<Guid> SuicidaEnAtencionAsync(Montaje m, string doc, int box = 0)
    {
        var p = m.K.Paciente(doc);
        var ep = (await m.K.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, m.Suc.Id, m.Unidad, p.Id, false, null, "Ideacion",
            MecanismoLlegada.Espontaneo, null, "MARIA PEREZ", "Hija", "3000000000", false, false, null,
            ConductaSuicida: true, PermisoCasosSensibles: true))).Episodio.Id;
        await m.K.TriarAsync(ep, m.Prot, m.Enfermera);
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[box], null));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        return ep;
    }

    [Fact]
    public async Task U9_alertas_de_egreso_van_al_rol_configurado_y_sin_rol_quedan_de_la_unidad()
    {
        var m = await MontarAsync();
        var ts = Rol(m.K, "TRABAJO SOCIAL");
        var psi = Rol(m.K, "PSIQUIATRIA");
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { RolTrabajoSocialId = ts, RolPsiquiatriaId = psi });

        var ep = await SuicidaEnAtencionAsync(m, "8201");
        await m.K.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.Fuga, null, null, null, false, null, null), true, false, false);

        var sm = Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasEgresoAlertaTipos.SaludMental && a.Estado != AlertaEstado.Cerrada);
        var tsAlerta = Assert.Single(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasEgresoAlertaTipos.TrabajoSocial && a.Estado != AlertaEstado.Cerrada);
        Assert.Equal("PSIQUIATRIA", sm.DestinatarioRol);
        Assert.Equal("TRABAJO SOCIAL", tsAlerta.DestinatarioRol);
        Assert.Contains($"\"rolId\":\"{psi}\"", sm.PayloadJson);
        Assert.Contains(UrgenciasAlertaPara.Psiquiatria, sm.PayloadJson);   // el "para" de la Ola 6A se conserva

        // Rol inactivado despues de guardar: la alerta se le asigna igual (decision P3, log con el id).
        using (var db = m.K.Nuevo()) { db.Roles.Single(r => r.Id == psi).Activo = false; db.SaveChanges(); }
        var ep2 = await SuicidaEnAtencionAsync(m, "8202", box: 1);
        await m.K.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep2, EpisodioTipoEgreso.Fuga, null, null, null, false, null, null), true, false, false);
        Assert.Equal("PSIQUIATRIA", Assert.Single(m.K.AlertasDb(ep2), a => a.Tipo == UrgenciasEgresoAlertaTipos.SaludMental).DestinatarioRol);

        // Otra sede sin roles: alerta de la unidad (sin destinatario), como antes.
        var otra = await MontarAsync();
        var ep3 = await SuicidaEnAtencionAsync(otra, "8203");
        await otra.K.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep3, EpisodioTipoEgreso.Fuga, null, null, null, false, null, null), true, false, false);
        Assert.All(otra.K.AlertasDb(ep3).Where(a => a.Tipo is UrgenciasEgresoAlertaTipos.SaludMental or UrgenciasEgresoAlertaTipos.TrabajoSocial),
            a => Assert.Null(a.DestinatarioRol));
    }

    // ---------- P5 / U14: notificador WhatsApp ----------

    private sealed class LogCaptura<T> : ILogger<T>
    {
        public List<string> Mensajes { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Mensajes) Mensajes.Add(formatter(state, exception) + (exception is null ? "" : " " + exception));
        }
    }

    private sealed class ProveedorFalso : IWhatsAppProvider, IWhatsAppProviderResolver
    {
        public List<(string Telefono, string Texto)> Enviados { get; } = [];
        public HashSet<string> Fallan { get; } = [];
        public bool Colgar { get; set; }
        public WhatsAppProvider Kind => WhatsAppProvider.Evolution;
        public IWhatsAppProvider ForLine(WhatsAppLine line) => this;

        public async Task<ProviderSendResult> SendTextAsync(WhatsAppLine line, string phone, string text, CancellationToken ct)
        {
            if (Colgar) await Task.Delay(Timeout.Infinite, ct);
            if (Fallan.Contains(phone)) throw new HttpRequestException("proveedor caido");
            lock (Enviados) Enviados.Add((phone, text));
            return new ProviderSendResult(true, null, "ext-1");
        }

        public Task<ProviderSendResult> SendMediaAsync(WhatsAppLine line, string phone, MessageMediaType mediaType, MediaPayload media, string? caption,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<ProviderSendResult> SendLocationAsync(WhatsAppLine line, string phone, double latitude, double longitude, string? name,
            string? address, CancellationToken ct) => throw new NotSupportedException();
    }

    private static (CodigoActivacionNotifierWhatsApp Notifier, LogCaptura<CodigoActivacionNotifierWhatsApp> Log) Notificador(Kit k, ProveedorFalso p,
        TimeSpan? tope = null)
    {
        var sc = new ServiceCollection();
        sc.AddSingleton<IUrgenciasPolicyService>(k.Politicas);
        sc.AddSingleton(k.Factory);
        sc.AddSingleton<IWhatsAppProviderResolver>(p);
        sc.AddSingleton<IAuditWriter>(new AuditWriter(k.Db));
        sc.AddSingleton<ITenantContext>(k.Tenant);
        var log = new LogCaptura<CodigoActivacionNotifierWhatsApp>();
        var n = new CodigoActivacionNotifierWhatsApp(sc.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), log)
        {
            TopeEnvio = tope ?? CodigoActivacionNotifierWhatsApp.Tope,
        };
        return (n, log);
    }

    private static void Linea(Kit k, WhatsAppLineStatus estado)
    {
        using var db = k.Nuevo();
        db.WhatsAppLines.Add(new WhatsAppLine { TenantId = k.Tenant.TenantId!.Value, InstanceName = "urg-" + estado, Status = estado });
        db.SaveChanges();
    }

    private static CodigoActivacionNotificacion Aviso(Montaje m, string tipo = "Trauma") =>
        new(m.K.Tenant.TenantId!.Value, m.Suc.Id, Guid.NewGuid(), tipo, "CODIGO " + tipo.ToUpperInvariant(), m.Unidad, null, Kit.Ahora);

    private static async Task<Montaje> MontarNotificacionAsync(bool conLinea = true)
    {
        var m = await MontarAsync();
        Tipos(m.K, "Trauma", "Ictus");
        if (conLinea) { Linea(m.K, WhatsAppLineStatus.Disconnected); Linea(m.K, WhatsAppLineStatus.Connected); }
        await m.K.PoliticaAsync(m.Suc.Id, p => p with
        {
            NotificarCodigosWhatsApp = true,
            CodigosWhatsAppDestinatariosJson = Destinatarios(("Coordinador urgencias", Tel1, ["Trauma"]), ("Jefe de turno", Tel2, []),
                ("Neurologia", "570000003333", ["Ictus"])),
        });
        return m;
    }

    [Fact]
    public void P5_texto_exacto_sin_datos_del_paciente_en_hora_de_Colombia()
    {
        Assert.Equal("VISAL - Codigo Trauma activado en Unidad URG (SANTIAGO DE CALI) a las 10:00.",
            CodigoActivacionNotifierWhatsApp.Texto("Trauma", "Unidad URG", "SANTIAGO DE CALI", Kit.Ahora));   // 15:00 UTC
        Assert.Equal("VISAL - Codigo Ictus activado en U (S) a las 19:05.",
            CodigoActivacionNotifierWhatsApp.Texto("Ictus", "U", "S", new DateTimeOffset(2026, 12, 6, 0, 5, 0, TimeSpan.Zero)));
    }

    [Fact]
    public async Task P5_filtra_por_tipo_usa_la_linea_conectada_audita_conteos_y_el_log_no_lleva_telefonos()
    {
        var m = await MontarNotificacionAsync();
        var p = new ProveedorFalso();
        var (n, log) = Notificador(m.K, p);
        var aviso = Aviso(m);

        var r = await n.EnviarAsync(aviso, CancellationToken.None);

        Assert.Equal(new CodigoNotificacionResultado(2, 2, 0, false), r);   // Trauma + "todos"; Neurologia (Ictus) no
        Assert.Equal(new[] { Tel1, Tel2 }, p.Enviados.Select(e => e.Telefono).Order());
        Assert.All(p.Enviados, e => Assert.Equal("VISAL - Codigo Trauma activado en Unidad URG (SANTIAGO DE CALI) a las 10:00.", e.Texto));
        var audit = NuevoValor(m.K, "urgencias.codigo_notificado", aviso.CodigoId)!;
        Assert.Contains("\"enviados\":2", audit);
        Assert.Contains("\"sinLinea\":false", audit);
        Assert.DoesNotContain(Tel1, audit);
        Assert.NotEmpty(log.Mensajes);
        Assert.All(log.Mensajes, l =>
        {
            Assert.DoesNotContain(Tel1, l);
            Assert.DoesNotContain(Tel2, l);
            Assert.DoesNotContain("Coordinador", l);
            Assert.DoesNotContain("VISAL - Codigo", l);
        });
    }

    [Fact]
    public async Task P5_sin_linea_conectada_no_envia_y_lo_deja_en_el_log_y_la_auditoria()
    {
        var m = await MontarNotificacionAsync(conLinea: false);
        Linea(m.K, WhatsAppLineStatus.Disconnected);
        var p = new ProveedorFalso();
        var (n, log) = Notificador(m.K, p);
        var aviso = Aviso(m);

        Assert.Equal(new CodigoNotificacionResultado(2, 0, 0, true), await n.EnviarAsync(aviso, CancellationToken.None));
        Assert.Empty(p.Enviados);
        Assert.Contains(log.Mensajes, l => l.Contains("sin linea WA conectada"));
        Assert.Contains("\"sinLinea\":true", NuevoValor(m.K, "urgencias.codigo_notificado", aviso.CodigoId));
    }

    [Fact]
    public async Task P5_sin_destinatarios_o_sin_la_bandera_no_envia_nada()
    {
        var m = await MontarNotificacionAsync();
        var p = new ProveedorFalso();
        var (n, log) = Notificador(m.K, p);

        await m.K.PoliticaAsync(m.Suc.Id, x => x with
        {
            NotificarCodigosWhatsApp = true, CodigosWhatsAppDestinatariosJson = Destinatarios(("Neurologia", "570000003333", ["Ictus"])),
        });
        Assert.Equal(new CodigoNotificacionResultado(0, 0, 0, false), await n.EnviarAsync(Aviso(m), CancellationToken.None));   // nadie pidio Trauma
        Assert.Contains(log.Mensajes, l => l.Contains("no tiene destinatarios"));
        await m.K.PoliticaAsync(m.Suc.Id, x => x with { NotificarCodigosWhatsApp = false });
        Assert.Equal(new CodigoNotificacionResultado(0, 0, 0, false), await n.EnviarAsync(Aviso(m), CancellationToken.None));
        Assert.Empty(p.Enviados);
    }

    [Fact]
    public async Task P5_un_destinatario_que_falla_no_detiene_a_los_demas()
    {
        var m = await MontarNotificacionAsync();
        var p = new ProveedorFalso();
        p.Fallan.Add(Tel1);
        var (n, log) = Notificador(m.K, p);

        Assert.Equal(new CodigoNotificacionResultado(2, 1, 1, false), await n.EnviarAsync(Aviso(m), CancellationToken.None));
        Assert.Equal(Tel2, Assert.Single(p.Enviados).Telefono);
        Assert.All(log.Mensajes, l => Assert.DoesNotContain(Tel1, l));
    }

    [Fact]
    public async Task P5_la_activacion_no_espera_y_el_tope_corta_el_envio_en_segundo_plano()
    {
        var m = await MontarNotificacionAsync();
        var p = new ProveedorFalso { Colgar = true };
        var (n, log) = Notificador(m.K, p, TimeSpan.FromMilliseconds(300));

        var t = n.NotificarActivacionAsync(Aviso(m));
        Assert.True(t.IsCompletedSuccessfully);   // la activacion sigue sin esperar el envio
        await n.UltimoEnvio!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(log.Mensajes, l => l.Contains("supero el tope"));
        Assert.Empty(p.Enviados);
    }

    [Fact]
    public async Task P5_el_segundo_plano_envia_con_su_propio_scope()
    {
        var m = await MontarNotificacionAsync();
        var p = new ProveedorFalso();
        var (n, _) = Notificador(m.K, p);

        await n.NotificarActivacionAsync(Aviso(m));
        await n.UltimoEnvio!.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(2, p.Enviados.Count);
    }

    // ---------- P6 / U15: checklist de saturacion ----------

    [Fact]
    public async Task U15_lo_marcado_se_guarda_con_el_texto_de_la_politica_y_cuenta_en_la_auditoria()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with
        {
            SaturacionChecklistJson = "{\"Amarilla\":[\"Alertar al coordinador de urgencias\",\"Revisar altas pendientes\"],\"Roja\":[\"Suspender electivos\"]}",
        });
        Assert.Equal(new[] { "Alertar al coordinador de urgencias", "Revisar altas pendientes" },
            await m.K.Saturacion.ChecklistAsync(m.Unidad, SaturacionNivel.Amarilla));
        Assert.Empty(await m.K.Saturacion.ChecklistAsync(m.Unidad, SaturacionNivel.Negra));

        var usuario = m.K.Tenant.UserId!.Value;
        Assert.Equal(SaturacionService.MsgChecklistFuera(SaturacionNivel.Amarilla), (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Amarilla, "Ocupacion alta", null, usuario, true,
                checklistMarcados: ["Suspender electivos"]))).Message);

        var ev = await m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Amarilla, "Ocupacion alta", ["Se llamo al medico de disponibilidad"],
            usuario, true, checklistMarcados: ["  alertar al COORDINADOR de urgencias "]);
        Assert.Equal(new[] { "Alertar al coordinador de urgencias", "Se llamo al medico de disponibilidad" }, ev.Acciones);
        Assert.Contains("\"checklistMarcados\":1", NuevoValor(m.K, "urgencias.saturacion_declarar", ev.Id));
    }

    [Fact]
    public async Task U15_el_tope_de_20_acciones_incluye_lo_marcado()
    {
        var m = await MontarAsync();
        var items = Enumerable.Range(1, 10).Select(i => "Accion institucional " + i).ToList();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { SaturacionChecklistJson = System.Text.Json.JsonSerializer.Serialize(new { Roja = items }) });
        var libres = Enumerable.Range(1, 11).Select(i => "Accion libre " + i).ToList();

        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "Colapso parcial", libres,
            m.K.Tenant.UserId!.Value, true, checklistMarcados: items));
        var ev = await m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "Colapso parcial", libres.Take(10).ToList(),
            m.K.Tenant.UserId!.Value, true, checklistMarcados: items);
        Assert.Equal(20, ev.Acciones.Count);
    }
}
