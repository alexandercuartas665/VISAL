using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.GobiernoClinico;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Tenancy;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;
using CfgKit = Visal.Application.Tests.Urgencias.UrgenciasConfigTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8B-2 (alcance aprobado por nivel4 con N5-N10, Q3, Q4): usos de IMP-34 en Urgencias (override con politica y
/// saturacion Negra), habilitar produccion aparte del guardado (U5), lista de hospitales y desvio de prealertas (N7) y
/// vinculo de llegadas con un codigo Desastre (D39 parcial, N8). InMemory: el rollback real de override y Negra y el filtro
/// jsonb traducido a SQL estan en UrgenciasOla8B2PgTests.
/// </summary>
public sealed class Ola8B2ServicioTests
{
    private const string Override = AutorizacionOperaciones.UrgenciasOverrideTriaje;
    private const string Negra = AutorizacionOperaciones.UrgenciasSaturacionNegra;
    private const string Hospitales = "[\"HOSPITAL SAN JUAN\",\"CLINICA NORTE\"]";
    private const string MotivoNegra = "Colapso total del servicio de urgencias";
    private static readonly DateOnly Dia = new(2026, 12, 5);   // Kit.Ahora = 2026-12-05 10:00 hora Colombia

    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, Guid Protocolo, Guid Profesional, string DbName);

    private static async Task<Montaje> MontarAsync()
    {
        var dbName = Guid.NewGuid().ToString();
        var k = new Kit(Kit.TenantA, dbName, conAutorizaciones: true);
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s);
        return new Montaje(k, s, u, k.Protocolo(s.Id), k.Profesional("ENFERMERA TRIAJE").Id, dbName);
    }

    /// <summary>Codigo generado por la Direccion Medica (por defecto UsuarioB; el contexto del kit es UsuarioA, quien consume).</summary>
    private static Task<string> CodigoAsync(Montaje m, string operacion, Guid? generador = null) =>
        m.K.Autorizaciones!.GenerarAsync("Aval de prueba", "DIRECCION MEDICA", generador ?? Kit.UsuarioB, operacion, tienePermisoOperacion: true);

    private static AutorizacionToken Token(Montaje m, string codigo)
    {
        using var db = m.K.Nuevo();
        return db.AutorizacionTokens.AsNoTracking().Single(t => t.Codigo == codigo);
    }

    private static string? NuevoValor(Kit k, string accion, Guid entidad)
    {
        using var db = k.Nuevo();
        return db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion && a.EntityId == entidad).Select(a => a.NewValue).FirstOrDefault();
    }

    private static async Task<Guid> TriadoAsync(Montaje m, bool conPolitica)
    {
        if (conPolitica) await m.K.PoliticaAsync(m.Suc.Id, p => p with { OverrideRequiereSegundoUsuario = true });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));   // N3
        return ep;
    }

    private static OverrideTriajeCmd Cmd(Montaje m, Guid ep, string? codigo, Guid? autorizadoPor = null) =>
        new(ep, 2, "Dolor toracico tipico, sospecha de sindrome coronario", m.Profesional, autorizadoPor, codigo);

    // ---------- N5: override con la politica ----------

    [Fact]
    public async Task Override_con_politica_consume_el_codigo_de_otro_usuario_y_el_autorizante_es_su_generador()
    {
        var m = await MontarAsync();
        var ep = await TriadoAsync(m, conPolitica: true);
        var codigo = await CodigoAsync(m, Override);

        // El codigo se normaliza (espacios y minusculas); AutorizadoPorUsuarioId del comando se ignora.
        var o = await m.K.Triaje.OverrideAsync(Cmd(m, ep, "  " + codigo.ToLowerInvariant() + " ", autorizadoPor: Guid.NewGuid()), true);

        Assert.Equal(2, o.NivelFinal);
        Assert.Equal(Kit.UsuarioB, o.OverrideAutorizadoPorUsuarioId);
        var t = Token(m, codigo);
        Assert.Equal(AutorizacionTokenEstado.Usado, t.Estado);
        Assert.Equal(o.Id, t.OperacionRef);
        Assert.Equal(Kit.UsuarioA, t.UsadoPorUserId);
        Assert.Contains("N3 a N2", t.MotivoUso);
        var log = NuevoValor(m.K, "urgencias.triaje.override", o.Id);
        Assert.Contains(Kit.UsuarioB.ToString(), log);
        Assert.Contains("\"conCodigo\":true", log, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Override_con_politica_rechaza_sin_codigo_del_mismo_usuario_o_de_otra_operacion_y_no_guarda()
    {
        var m = await MontarAsync();
        var ep = await TriadoAsync(m, conPolitica: true);
        var propio = await CodigoAsync(m, Override, generador: Kit.UsuarioA);
        var deNegra = await CodigoAsync(m, Negra);

        Assert.Equal(TriajeService.MsgOverrideSegundoUsuario,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.OverrideAsync(Cmd(m, ep, "  "), true))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.OverrideAsync(Cmd(m, ep, propio), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.OverrideAsync(Cmd(m, ep, deNegra), true));

        // Sin el servicio de Autorizaciones (kit sin conAutorizaciones) la politica queda fail-closed aun con codigo.
        var sinServicio = new Kit(Kit.TenantA, m.DbName);
        var otro = await CodigoAsync(m, Override);
        Assert.Equal(TriajeService.MsgOverrideSegundoUsuario,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => sinServicio.Triaje.OverrideAsync(Cmd(m, ep, otro), true))).Message);

        Assert.Single(await m.K.Triaje.ListarPorEpisodioAsync(ep));
        foreach (var c in new[] { propio, deNegra, otro })
        {
            var t = Token(m, c);
            Assert.Equal(AutorizacionTokenEstado.Activo, t.Estado);
            Assert.Null(t.OperacionRef);
        }
    }

    [Fact]
    public async Task Override_sin_politica_es_de_un_paso_ignora_el_codigo_y_no_lo_consume()
    {
        var m = await MontarAsync();
        var ep = await TriadoAsync(m, conPolitica: false);
        var codigo = await CodigoAsync(m, Override);
        var autorizador = Guid.NewGuid();

        var o = await m.K.Triaje.OverrideAsync(Cmd(m, ep, codigo, autorizadoPor: autorizador), true);

        Assert.Equal(autorizador, o.OverrideAutorizadoPorUsuarioId);
        var t = Token(m, codigo);
        Assert.Equal(AutorizacionTokenEstado.Activo, t.Estado);
        Assert.Null(t.OperacionRef);
    }

    // ---------- N6 y Q3: saturacion Negra ----------

    [Fact]
    public async Task Negra_con_codigo_de_Direccion_Medica_se_declara_y_el_codigo_queda_usado_con_el_evento()
    {
        var m = await MontarAsync();
        var codigo = await CodigoAsync(m, Negra);

        var ev = await m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Negra, MotivoNegra, null, Kit.UsuarioA, true, codigo);

        Assert.Equal(SaturacionNivel.Negra, ev.Nivel);
        var t = Token(m, codigo);
        Assert.Equal(AutorizacionTokenEstado.Usado, t.Estado);
        Assert.Equal(ev.Id, t.OperacionRef);
        Assert.Equal(Kit.UsuarioA, t.UsadoPorUserId);
        Assert.Contains(Kit.UsuarioB.ToString(), NuevoValor(m.K, "urgencias.saturacion_declarar", ev.Id));
    }

    [Fact]
    public async Task Negra_sin_codigo_con_codigo_de_override_o_propio_se_rechaza_y_el_codigo_queda_activo()
    {
        var m = await MontarAsync();
        var deOverride = await CodigoAsync(m, Override);
        var propio = await CodigoAsync(m, Negra, generador: Kit.UsuarioA);

        Assert.Equal(SaturacionService.MsgNegra, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Negra, MotivoNegra, null, Kit.UsuarioA, true))).Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Negra, MotivoNegra, null, Kit.UsuarioA, true, deOverride));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Negra, MotivoNegra, null, Kit.UsuarioA, true, propio));

        Assert.Null(await m.K.Saturacion.GetVigenteAsync(m.Unidad));
        Assert.All(new[] { deOverride, propio }, c => Assert.Equal(AutorizacionTokenEstado.Activo, Token(m, c).Estado));
    }

    [Fact]
    public async Task Bajar_de_Negra_exige_el_permiso_de_autorizar_la_Negra_Q3()
    {
        var m = await MontarAsync();
        await m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Negra, MotivoNegra, null, Kit.UsuarioA, true, await CodigoAsync(m, Negra));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "Baja la demanda del servicio", null, Kit.UsuarioA, true));
        Assert.Equal(SaturacionService.MsgLevantarNegra, ex.Message);
        Assert.Equal(SaturacionNivel.Negra, (await m.K.Saturacion.GetVigenteAsync(m.Unidad))!.Nivel);

        var roja = await m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Roja, "Baja la demanda del servicio", null, Kit.UsuarioA, true,
            tienePermisoAutorizarNegra: true);
        Assert.Equal(SaturacionNivel.Roja, roja.Nivel);
        Assert.Contains("\"levantaNegra\":true", NuevoValor(m.K, "urgencias.saturacion_declarar", roja.Id), StringComparison.OrdinalIgnoreCase);
    }

    // ---------- U5 / N9 y Q4: produccion aparte del guardado ----------

    [Fact]
    public async Task Habilitar_produccion_exige_permiso_aprobacion_y_protocolo_es_idempotente_y_se_audita()
    {
        var k = new CfgKit(CfgKit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var tu = k.TenantUser();
        k.Aprobador(tu, AmbitosAprobacion.UrgenciasPolicy, null);
        var s1 = k.Sucursal("S1");
        var form = k.FormTriaje();
        var p = await k.PoliticaAsync(s1);

        Assert.Contains("urgencias.habilitar_produccion", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.HabilitarProduccionAsync(p.Id, true, false))).Message);
        Assert.Contains("debe estar aprobada", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.HabilitarProduccionAsync(p.Id, true, true))).Message);
        await k.Politicas.AprobarAsync(p.Id, "/uploads/acta-politica.pdf");
        Assert.Equal(UrgenciasPolicyService.ErrorProduccionSinProtocolo, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.HabilitarProduccionAsync(p.Id, true, true))).Message);
        Assert.Equal(0, k.Auditorias("urgencias.policy.habilitar_produccion"));

        k.Version(form, s1, ProtocoloEstado.Activo, aprobado: true);
        Assert.False((await k.Politicas.GetAsync(s1)).HabilitadoProduccion);   // queda en cache
        var on = await k.Politicas.HabilitarProduccionAsync(p.Id, true, true);
        Assert.True(on.HabilitadoProduccion);
        Assert.Equal(ProtocoloEstado.Aprobado, on.Estado);
        Assert.True((await k.Politicas.GetAsync(s1)).HabilitadoProduccion);    // la cache se invalido
        await k.Politicas.HabilitarProduccionAsync(p.Id, true, true);          // idempotente: sin otra auditoria
        Assert.Equal(1, k.Auditorias("urgencias.policy.habilitar_produccion", p.Id));

        // Q4: en produccion no se guarda ningun cambio; guardar sin cambios no falla.
        Assert.Equal(UrgenciasPolicyService.MsgHabilitadaEnProduccion, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.SaveAsync(on with { NivelCriticoMax = 3 }))).Message);
        Assert.True((await k.Politicas.SaveAsync(on)).HabilitadoProduccion);

        var off = await k.Politicas.HabilitarProduccionAsync(p.Id, false, true);
        Assert.False(off.HabilitadoProduccion);
        Assert.Equal(1, k.Auditorias("urgencias.policy.deshabilitar_produccion", p.Id));
        var cambio = await k.Politicas.SaveAsync(off with { NivelCriticoMax = 3 });
        Assert.Equal((ProtocoloEstado.Borrador, 3), (cambio.Estado, cambio.NivelCriticoMax));
    }

    [Fact]
    public async Task Guardar_no_cambia_produccion_y_permitir_no_aprobados_impide_habilitarla()
    {
        var k = new CfgKit(CfgKit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var s1 = k.Sucursal("S1");
        k.Version(k.FormTriaje(), s1, ProtocoloEstado.Activo, aprobado: true);

        var p = await k.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults(s1) with { HabilitadoProduccion = true, PermitirProtocoloNoAprobado = true });
        Assert.False(p.HabilitadoProduccion);
        k.Aprobada(p.Id);
        Assert.Contains("no aprobados", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.HabilitarProduccionAsync(p.Id, true, true))).Message);
        using var db = k.Nuevo();
        Assert.False((await db.UrgenciasPolicies.SingleAsync()).HabilitadoProduccion);
    }

    // ---------- N7: hospitales de desvio ----------

    [Theory]
    [InlineData(null, null)]
    [InlineData("[]", null)]
    [InlineData("[\"HOSPITAL SAN JUAN\",\"CLINICA NORTE\"]", null)]
    [InlineData("[\"A\",\"B\",\"C\",\"D\",\"E\",\"F\",\"G\",\"H\",\"I\",\"J\",\"K\"]", "maximo 10")]
    [InlineData("[\"HOSPITAL SAN JUAN\",\" \"]", "vacios")]
    [InlineData("[\"Clinica Norte\",\"CLINICA NORTE\"]", "repetidos")]
    [InlineData("[\"HOSPITAL SAN JUAN 3001234567\"]", "telefonos")]
    [InlineData("{\"hospital\":\"X\"}", "lista de nombres")]
    public void Validador_de_hospitales_de_desvio(string? json, string? error)
    {
        var errores = UrgenciasPolicyValidator.ValidarHospitalesDesvio(json);
        if (error is null) Assert.Empty(errores);
        else Assert.Contains(errores, e => e.Contains(error, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Hospital_de_mas_de_150_caracteres_no_se_guarda_y_la_lista_se_guarda_recortada()
    {
        var k = new CfgKit(CfgKit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());
        var largo = new string('H', UrgenciasPolicyValidator.HospitalDesvioMaxLength + 1);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults() with { HospitalesDesvioJson = $"[\"{largo}\"]" }));
        Assert.Contains("150", ex.Message);

        var p = await k.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults() with { HospitalesDesvioJson = "[\" HOSPITAL SAN JUAN \",\"CLINICA NORTE\"]" });
        Assert.Equal(new[] { "HOSPITAL SAN JUAN", "CLINICA NORTE" }, p.HospitalesDesvio);
        Assert.Null((await k.Politicas.SaveAsync(p with { HospitalesDesvioJson = "[]" })).HospitalesDesvioJson);
    }

    private static async Task NegraVigenteAsync(Montaje m) =>
        await m.K.Saturacion.DeclararAsync(m.Unidad, SaturacionNivel.Negra, MotivoNegra, null, Kit.UsuarioA, true, await CodigoAsync(m, Negra));

    [Fact]
    public async Task Desvio_sin_permiso_sin_Negra_o_a_un_hospital_fuera_de_la_lista_se_rechaza_y_la_prealerta_sigue()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { HospitalesDesvioJson = Hospitales });
        var pre = (await m.K.PrealertaAsync(m.Suc.Id, m.Unidad)).Episodio.Id;

        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.DesviarPrealertaAsync(pre, "HOSPITAL SAN JUAN", false));
        Assert.Equal(UrgenciasEpisodioService.MsgDesvioSinNegra, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.DesviarPrealertaAsync(pre, "HOSPITAL SAN JUAN", true))).Message);
        await NegraVigenteAsync(m);
        Assert.Contains("lista de desvio", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Urgencias.DesviarPrealertaAsync(pre, "HOSPITAL QUE NO ESTA", true))).Message);

        Assert.Equal(EpisodioEstado.Planned, m.K.Episodio(pre).Estado);
        Assert.Equal(0, m.K.Auditorias("urgencias.prealerta.desviar"));
    }

    [Fact]
    public async Task Desvio_con_Negra_cancela_guarda_la_clave_y_sale_en_la_lista_el_csv_y_el_indicador()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { HospitalesDesvioJson = Hospitales });
        var desviada = (await m.K.PrealertaAsync(m.Suc.Id, m.Unidad)).Episodio.Id;
        await m.K.PrealertaAsync(m.Suc.Id, m.Unidad);   // otra prealerta que si llega
        await NegraVigenteAsync(m);

        var d = await m.K.Urgencias.DesviarPrealertaAsync(desviada, "hospital san juan", true);

        Assert.Equal(EpisodioEstado.Cancelled, d.Episodio.Estado);
        Assert.Equal("HOSPITAL SAN JUAN", d.DesviadaA);   // el nombre de la lista, no el tecleado
        var desvio = JsonNode.Parse(m.K.Episodio(desviada).DatosExtraJson!)!["desvio"]!;
        Assert.Equal("HOSPITAL SAN JUAN", (string?)desvio["hospital"]);
        Assert.Equal(Kit.UsuarioA.ToString(), (string?)desvio["porUsuarioId"]);
        Assert.Equal(1, m.K.Auditorias("urgencias.prealerta.desviar", desviada));

        var filtro = new UrgenciasFiltro(null, m.Unidad, null, null, null, null, null, null, SoloAbiertos: false);
        var lista = await m.K.Urgencias.ListarAsync(filtro);
        Assert.Equal("HOSPITAL SAN JUAN", lista.Items.Single(x => x.Episodio.Id == desviada).DesviadaA);
        Assert.Single(lista.Items, x => x.DesviadaA is not null);

        var kpi = new UrgenciasKpiService(m.K.Factory, m.K.Tenant, m.K.Clock, new MemoryCache(new MemoryCacheOptions()), m.K.Politicas, m.K.Urgencias,
            new AuditorFalso());
        var lineas = new List<string>();
        await foreach (var l in kpi.ExportarEpisodiosCsvAsync(filtro, true, false)) lineas.Add(l);
        Assert.Single(lineas, l => l.Contains(";Desviada a HOSPITAL SAN JUAN;", StringComparison.Ordinal));
        var resumen = await kpi.GetResumenAsync(m.Unidad, Dia, Dia, true);
        Assert.Equal(new UrgenciasKpiDesvioDto(2, 1), resumen.Desvio);
    }

    // ---------- N8: D39 parcial ----------

    [Fact]
    public async Task Llegada_con_Desastre_activo_queda_vinculada_y_el_filtro_solo_desastre_la_encuentra()
    {
        var m = await MontarAsync();
        using (var db = m.K.Nuevo())
        {
            db.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = m.K.Tenant.TenantId!.Value, Codigo = UrgenciasEpisodioService.CodigoDesastre, Nombre = "DESASTRE", RequiereEpisodio = false, Activo = true,
            });
            db.SaveChanges();
        }
        var antes = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "1001");
        var codigo = await m.K.Codigos.ActivarUnidadAsync(m.Unidad, UrgenciasEpisodioService.CodigoDesastre, AlertaModulo.Urgencias,
            UrgenciasAlertaTipos.CodigoActivado, "Bus accidentado en la via", true);
        var dentro = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, m.K.Paciente("1002").Id)).Episodio.Id;

        var filtro = new UrgenciasFiltro(null, m.Unidad, null, null, null, null, null, null, SoloAbiertos: false);
        var todos = (await m.K.Urgencias.ListarAsync(filtro)).Items;
        Assert.Null(todos.Single(x => x.Episodio.Id == antes).DesastreCodigoId);
        Assert.Equal(codigo.Id, todos.Single(x => x.Episodio.Id == dentro).DesastreCodigoId);
        var solo = await m.K.Urgencias.ListarAsync(filtro with { SoloDesastre = true });
        Assert.Equal(dentro, Assert.Single(solo.Items).Episodio.Id);
        Assert.Contains(codigo.Id.ToString(), NuevoValor(m.K, "urgencias.llegada", dentro));
    }

    private sealed class AuditorFalso : IClinicalReadAuditor
    {
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
