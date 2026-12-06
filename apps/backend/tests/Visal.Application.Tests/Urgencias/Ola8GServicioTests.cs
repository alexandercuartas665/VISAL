using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Episodios;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 cierre de la Ola 8, 8G (D39 parcial; Q-C-5 a, Q-C-6, Q-8G-1..5 a, V1-V7): triaje abreviado por colores durante el
/// Desastre. El color manda en la UI; el nivel mapeado solo ordena la cola; el negro no tiene tiempo objetivo (decidido por
/// el color, nunca por TiempoObjetivoMin = 0).
/// </summary>
public sealed class Ola8GServicioTests
{
    private static readonly DateOnly Dia = new(2026, 12, 5);

    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Enfermera, Guid Medico, Guid Prot);

    private static async Task<Montaje> MontarAsync(string? definicion = null, Guid? tenant = null, string? dbName = null)
    {
        var k = new Kit(tenant ?? Kit.TenantA, dbName ?? Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s, boxes: 2);
        using (var db = k.Nuevo())
        {
            db.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = k.Tenant.TenantId!.Value, Codigo = UrgenciasEpisodioService.CodigoDesastre, Nombre = "DESASTRE", RequiereEpisodio = false, Activo = true,
            });
            db.SaveChanges();
        }
        return new Montaje(k, s, u, b, k.Profesional("ENFERMERA").Id, k.Profesional("MEDICO URGENCIAS").Id,
            k.Protocolo(s.Id, definicion: definicion ?? Kit.Definicion));
    }

    private static Task<CodigoActivacionDto> DesastreAsync(Montaje m) =>
        m.K.Codigos.ActivarUnidadAsync(m.Unidad, UrgenciasEpisodioService.CodigoDesastre, AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado,
            "Bus accidentado en la via", true);

    private static Task<TriajeDto> AbreviadoAsync(Montaje m, Guid ep, ColorAbreviado color, string? nota = null) =>
        m.K.Triaje.RegistrarAbreviadoAsync(new RegistrarAbreviadoCmd(ep, m.Prot, color, nota, m.Enfermera, null), true);

    private static string Mensaje(Exception ex) => ex.Message;

    // ---------- registrar ----------

    [Fact]
    public async Task Sin_Desastre_activo_no_se_ofrece_ni_se_registra()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        Assert.False(await m.K.Triaje.AbreviadoDisponibleAsync(ep));
        Assert.Equal(TriajeService.MsgAbreviadoSinDesastre,
            Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m, ep, ColorAbreviado.Amarillo))));
        Assert.Equal(EpisodioEstado.Arrived, m.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Con_Desastre_registra_amarillo_nivel_3_objetivo_30_reevaluacion_30_y_audita_sin_la_nota()
    {
        var m = await MontarAsync();
        var codigo = await DesastreAsync(m);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        Assert.True(await m.K.Triaje.AbreviadoDisponibleAsync(ep));

        var t = await AbreviadoAsync(m, ep, ColorAbreviado.Amarillo, "  herida en antebrazo  ");

        Assert.Equal(TriajeTipo.Abreviado, t.Tipo);
        Assert.Equal(3, t.NivelFinal);
        Assert.Equal(3, t.NivelCalculado);
        Assert.Equal(30, t.TiempoObjetivoMin);
        Assert.Empty(t.ReglasDisparadas);
        Assert.Equal(ColorAbreviado.Amarillo, TriajeAbreviado.Leer(t.Tipo, t.RespuestasJson));
        Assert.Contains(codigo.Id.ToString(), t.RespuestasJson);
        Assert.Contains("\"nota\":\"herida en antebrazo\"", t.RespuestasJson);
        Assert.Equal(EpisodioEstado.Triaged, m.K.Episodio(ep).Estado);
        var r = Assert.Single(m.K.ReevaluacionesDb(ep));
        Assert.Equal(Kit.Ahora.AddMinutes(30), r.VenceEn);
        using (var c = m.K.Nuevo())
        {
            Assert.True(c.EpisodioParticipantes.Any(p => p.EpisodioId == ep && p.Rol == ParticipanteRol.Triador && p.ProfesionalId == m.Enfermera));
            var a = c.SuperAdminAuditLogs.AsNoTracking().Single(x => x.ActionName == "urgencias.triaje.abreviado" && x.EntityId == t.Id);
            Assert.Contains("amarillo", a.NewValue);
            Assert.DoesNotContain("antebrazo", a.NewValue);   // V6
            Assert.DoesNotContain("PACIENTE", a.NewValue);
        }
        Assert.False(await m.K.Triaje.AbreviadoDisponibleAsync(ep));
    }

    [Theory]
    [InlineData(ColorAbreviado.Rojo, 1, 0, 0)]
    [InlineData(ColorAbreviado.Verde, 4, 60, 60)]
    [InlineData(ColorAbreviado.Negro, 5, 0, 0)]
    public async Task Nivel_objetivo_y_reevaluacion_por_color(ColorAbreviado color, int nivel, int objetivo, int reevaluacionMin)
    {
        var m = await MontarAsync();
        await DesastreAsync(m);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        var t = await AbreviadoAsync(m, ep, color);

        Assert.Equal(nivel, t.NivelFinal);
        Assert.Equal(objetivo, t.TiempoObjetivoMin);
        var rs = m.K.ReevaluacionesDb(ep);
        if (reevaluacionMin == 0) Assert.Empty(rs);   // rojo (cadencia 0) y negro (Q-8G-2 a) no programan
        else Assert.Equal(Kit.Ahora.AddMinutes(reevaluacionMin), Assert.Single(rs).VenceEn);
    }

    [Fact]
    public async Task Solo_como_primer_triaje_y_tambien_en_atencion_sin_triaje()
    {
        var m = await MontarAsync();
        await DesastreAsync(m);
        var dos = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "2001");
        await AbreviadoAsync(m, dos, ColorAbreviado.Verde);
        Assert.Equal(TriajeService.MsgAbreviadoSoloInicial,
            Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m, dos, ColorAbreviado.Rojo))));

        var conInicial = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "2002");
        await m.K.TriarAsync(conInicial, m.Prot, m.Enfermera);
        Assert.Equal(TriajeService.MsgAbreviadoSoloInicial,
            Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m, conInicial, ColorAbreviado.Rojo))));

        // F9: el critico atendido sin triaje registra su primer triaje despues (tambien abreviado).
        var critico = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "2003");
        await m.K.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(critico, EpisodioEstado.InProgress, "Atendido sin triaje"));
        Assert.True(await m.K.Triaje.AbreviadoDisponibleAsync(critico));
        var t = await AbreviadoAsync(m, critico, ColorAbreviado.Rojo);
        Assert.Equal(1, t.NivelFinal);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(critico).Estado);
    }

    [Fact]
    public async Task Validaciones_nota_tipo_por_registrar_comun_y_permiso()
    {
        var m = await MontarAsync();
        await DesastreAsync(m);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m, ep, ColorAbreviado.Rojo, new string('x', TriajeAbreviado.NotaMax + 1)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarAbreviadoAsync(new RegistrarAbreviadoCmd(ep, m.Prot, ColorAbreviado.Rojo, null, m.Enfermera, null), false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m, ep, (ColorAbreviado)9));
        Assert.Equal(TriajeService.MsgAbreviadoPorRegistrar, Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.TriarAsync(ep, m.Prot, m.Enfermera, "{}", TriajeTipo.Abreviado))));
        // V2: profesional y hora como el inicial
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarAbreviadoAsync(new RegistrarAbreviadoCmd(ep, m.Prot, ColorAbreviado.Rojo, null, Guid.NewGuid(), null), true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.RegistrarAbreviadoAsync(new RegistrarAbreviadoCmd(ep, m.Prot, ColorAbreviado.Rojo, null, m.Enfermera, Kit.Ahora.AddHours(1)), true));
        Assert.Equal(EpisodioEstado.Arrived, m.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Q_8G_1_rechaza_politica_descendente_y_protocolo_sin_nivel_3()
    {
        var m = await MontarAsync();
        await DesastreAsync(m);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { OrdenNivelesAscendente = false });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        Assert.Equal(TriajeService.MsgAbreviadoProtocolo,
            Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m, ep, ColorAbreviado.Amarillo))));

        var sinTres = Kit.Definicion.Replace(
            "{\"nivel\":3,\"nombre\":\"Urgencia\",\"color\":\"#ca8a04\",\"tiempoObjetivoMin\":30,\"reevaluacionCadaMin\":30,\"circuito\":\"Consulta\"},", ""); // sin el salto: independiente del fin de linea (O-8G-0)
        Assert.NotEqual(Kit.Definicion, sinTres);
        var m2 = await MontarAsync(sinTres.Replace("\"nivel\":3,\"cuando\"", "\"nivel\":2,\"cuando\""));
        await DesastreAsync(m2);
        var ep2 = await m2.K.LlegadoAsync(m2.Suc.Id, m2.Unidad);
        Assert.Equal(TriajeService.MsgAbreviadoProtocolo,
            Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m2, ep2, ColorAbreviado.Verde))));
    }

    [Fact]
    public async Task V2_el_Desastre_de_otro_tenant_no_habilita_el_abreviado()
    {
        var db = Guid.NewGuid().ToString();
        var m = await MontarAsync(dbName: db);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        var b = new Kit(Kit.TenantB, db);
        using (var c = b.Nuevo())
        {
            // Codigo Desastre del tenant B apuntando (forzado) a la unidad del tenant A: el query filter lo oculta.
            c.CodigosActivacion.Add(new CodigoActivacion
            {
                TenantId = Kit.TenantB, Tipo = UrgenciasEpisodioService.CodigoDesastre, UnidadLocationId = m.Unidad, Modulo = AlertaModulo.Urgencias,
                ActivadoEn = Kit.Ahora, ActivadoPorUsuarioId = Kit.UsuarioB,
            });
            c.SaveChanges();
        }

        Assert.False(await m.K.Triaje.AbreviadoDisponibleAsync(ep));
        Assert.Equal(TriajeService.MsgAbreviadoSinDesastre,
            Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() => AbreviadoAsync(m, ep, ColorAbreviado.Rojo))));
    }

    // ---------- triaje completo y override ----------

    [Fact]
    public async Task El_triaje_completo_es_una_reevaluacion_que_cumple_la_pendiente_y_el_override_sobre_abreviado_se_rechaza()
    {
        var m = await MontarAsync();
        await DesastreAsync(m);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await AbreviadoAsync(m, ep, ColorAbreviado.Amarillo);

        Assert.Equal(TriajeService.MsgAbreviadoOverride, Mensaje(await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.K.Triaje.OverrideAsync(new OverrideTriajeCmd(ep, 2, "Reclasificado por el medico tratante", m.Enfermera, null), true))));

        var completo = await m.K.TriarAsync(ep, m.Prot, m.Enfermera, Kit.Respuestas(spo2: 85), TriajeTipo.Reevaluacion);

        Assert.Equal(TriajeTipo.Reevaluacion, completo.Tipo);
        Assert.Equal(2, completo.NivelFinal);
        Assert.Null(TriajeAbreviado.Leer(completo.Tipo, completo.RespuestasJson));
        Assert.Contains(m.K.ReevaluacionesDb(ep), r => r.Estado == ReevaluacionEstado.Cumplida);
        // ya no es abreviado: el override vuelve a estar disponible
        await m.K.Triaje.OverrideAsync(new OverrideTriajeCmd(ep, 3, "Reclasificado por el medico tratante", m.Enfermera, null), true);
    }

    [Fact]
    public async Task En_atencion_el_triaje_completo_del_abreviado_se_admite_aunque_la_politica_no_siga_reevaluando()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { SeguirReevaluandoEnAtencion = false });
        await DesastreAsync(m);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await AbreviadoAsync(m, ep, ColorAbreviado.Verde);
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[0], null));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);

        var completo = await m.K.TriarAsync(ep, m.Prot, m.Enfermera, Kit.Respuestas(), TriajeTipo.Reevaluacion);

        Assert.Equal(TriajeTipo.Reevaluacion, completo.Tipo);
        // y con un vigente que ya no es abreviado, la regla de la politica vuelve a aplicar
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.TriarAsync(ep, m.Prot, m.Enfermera, Kit.Respuestas(), TriajeTipo.Reevaluacion));
    }

    // ---------- fin del Desastre (Q-C-6, Q-8G-5 a, V5) ----------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cerrar_o_cancelar_el_Desastre_alerta_solo_a_los_abreviados_vigentes_no_terminales(bool cerrar)
    {
        var m = await MontarAsync();
        var codigo = await DesastreAsync(m);
        var pendiente = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "3001");
        await AbreviadoAsync(m, pendiente, ColorAbreviado.Amarillo);
        var completo = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "3002");
        await AbreviadoAsync(m, completo, ColorAbreviado.Verde);
        await m.K.TriarAsync(completo, m.Prot, m.Enfermera, Kit.Respuestas(), TriajeTipo.Reevaluacion);
        var normal = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "3003");
        await m.K.TriarAsync(normal, m.Prot, m.Enfermera);
        var terminal = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "3004");
        await AbreviadoAsync(m, terminal, ColorAbreviado.Negro);
        using (var c = m.K.Nuevo())
        {
            var e = c.Episodios.First(x => x.Id == terminal);
            e.Estado = EpisodioEstado.Finished;   // terminal: no recibe la alerta
            c.SaveChanges();
        }

        if (cerrar) await m.K.Codigos.CerrarAsync(codigo.Id, "Evento controlado", null, Kit.UsuarioA, true);
        else await m.K.Codigos.CancelarAsync(codigo.Id, "Activado por error", Kit.UsuarioA, true);

        var alertas = m.K.AlertasDb().Where(a => a.Tipo == UrgenciasAlertaTipos.TriajeCompletoPendiente).ToList();
        var a = Assert.Single(alertas);
        Assert.Equal(pendiente, a.EpisodioId);
        Assert.Equal(AlertaEstado.Abierta, a.Estado);
        Assert.Equal(AlertaSeveridad.Advertencia, a.Severidad);
        Assert.Equal($"Triaje completo pendiente - {m.K.Episodio(pendiente).Numero} (abreviado AMARILLO)", a.Titulo);
        Assert.DoesNotContain("PACIENTE", a.Titulo + a.Detalle + a.PayloadJson);
        // nada se convierte: el vigente sigue abreviado y sin cambio de nivel
        Assert.Equal(TriajeTipo.Abreviado, (await m.K.Triaje.GetVigenteAsync(pendiente))!.Tipo);
        Assert.Contains("\"triajeCompletoPendiente\":1", AuditoriaCodigo(m, codigo.Id, cerrar ? "urgencias.codigo_cerrar" : "urgencias.codigo_cancelar"));

        // V5: se cierra sola con el triaje completo
        await m.K.TriarAsync(pendiente, m.Prot, m.Enfermera, Kit.Respuestas(), TriajeTipo.Reevaluacion);
        Assert.Equal(AlertaEstado.Cerrada, m.K.AlertasDb(pendiente).Single(x => x.Tipo == UrgenciasAlertaTipos.TriajeCompletoPendiente).Estado);
    }

    [Fact]
    public async Task Cerrar_otro_codigo_de_unidad_no_alerta_y_el_egreso_cierra_la_alerta()
    {
        var m = await MontarAsync();
        using (var c = m.K.Nuevo())
        {
            c.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = m.K.Tenant.TenantId!.Value, Codigo = "Evacuacion", Nombre = "EVACUACION", RequiereEpisodio = false, Activo = true,
            });
            c.SaveChanges();
        }
        var codigo = await DesastreAsync(m);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await AbreviadoAsync(m, ep, ColorAbreviado.Rojo);
        var otro = await m.K.Codigos.ActivarUnidadAsync(m.Unidad, "Evacuacion", AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null, true);
        await m.K.Codigos.CerrarAsync(otro.Id, "Fin", null, Kit.UsuarioA, true);
        Assert.DoesNotContain(m.K.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.TriajeCompletoPendiente);

        await m.K.Codigos.CerrarAsync(codigo.Id, "Evento controlado", null, Kit.UsuarioA, true);
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[0], null));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        await m.K.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.AltaMedica, null, null, null, false, null, null), true, false, false);

        Assert.Equal(AlertaEstado.Cerrada, m.K.AlertasDb(ep).Single(a => a.Tipo == UrgenciasAlertaTipos.TriajeCompletoPendiente).Estado);
    }

    private static string AuditoriaCodigo(Montaje m, Guid codigoId, string accion)
    {
        using var c = m.K.Nuevo();
        return c.SuperAdminAuditLogs.AsNoTracking().Single(a => a.ActionName == accion && a.EntityId == codigoId).NewValue ?? "";
    }

    // ---------- tablero y vencimientos (V1, V3) ----------

    [Fact]
    public async Task Tablero_muestra_el_color_en_el_grupo_del_nivel_y_V1_negro_sin_excede_rojo_con_objetivo_0_si()
    {
        var m = await MontarAsync();
        await DesastreAsync(m);
        var amarillo = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "4001");
        await AbreviadoAsync(m, amarillo, ColorAbreviado.Amarillo);
        var negro = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "4002");
        await AbreviadoAsync(m, negro, ColorAbreviado.Negro);
        var rojo = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "4003");
        await AbreviadoAsync(m, rojo, ColorAbreviado.Rojo);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(10);

        var t = await m.K.Tablero.GetTableroAsync(m.Unidad);

        var g3 = t.EnEspera.Single(g => g.Nivel == 3);
        var cA = Assert.Single(g3.Episodios);
        Assert.Equal(ColorAbreviado.Amarillo, cA.Abreviado);
        Assert.Equal("Urgencia", g3.Nombre);   // el grupo sigue siendo el nivel del protocolo (la cola)
        var cN = t.EnEspera.Single(g => g.Nivel == 5).Episodios.Single();
        Assert.Equal(ColorAbreviado.Negro, cN.Abreviado);
        Assert.Equal(0, cN.TiempoObjetivoMin);
        Assert.False(cN.ExcedeTiempoObjetivo);   // V1: por el color
        var cR = t.EnEspera.Single(g => g.Nivel == 1).Episodios.Single();
        Assert.Equal(0, cR.TiempoObjetivoMin);
        Assert.True(cR.ExcedeTiempoObjetivo);    // V1: el rojo con objetivo 0 SI se evalua

        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Contains(m.K.AlertasDb(rojo), a => a.Tipo == UrgenciasAlertaTipos.TiempoObjetivoExcedido);
        Assert.DoesNotContain(m.K.AlertasDb(negro), a => a.Tipo == UrgenciasAlertaTipos.TiempoObjetivoExcedido);

        var lista = (await m.K.Urgencias.ListarAsync(new UrgenciasFiltro(null, m.Unidad, null, null, null, null, null, null))).Items;
        Assert.Equal(ColorAbreviado.Negro, lista.Single(x => x.Episodio.Id == negro).Nivel!.Abreviado);
    }

    // ---------- KPIs (T3, V4) ----------

    private sealed class AuditorFalso : IClinicalReadAuditor
    {
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static UrgenciasKpiService Kpi(Montaje m) =>
        new(m.K.Factory, m.K.Tenant, m.K.Clock, new MemoryCache(new MemoryCacheOptions()), m.K.Politicas, m.K.Urgencias, new AuditorFalso());

    /// <summary>Episodio sembrado: primer triaje (abreviado o inicial), medico a los 20 min, opcional reevaluacion completa.</summary>
    private static Guid Sembrar(Montaje m, Guid paciente, TriajeTipo tipo, int nivel, ColorAbreviado? color, bool conCompleto = false,
        EpisodioEstado estado = EpisodioEstado.Finished, bool overrideFinal = false)
    {
        using var db = m.K.Nuevo();
        var tenantId = m.K.Tenant.TenantId!.Value;
        var llegada = Kit.Ahora.AddHours(-3);
        var e = new Episodio
        {
            TenantId = tenantId, PacienteId = paciente, Tipo = EpisodioTipo.Urgencias, Estado = estado, SucursalId = m.Suc.Id, UnidadActualId = m.Unidad,
            FechaInicio = llegada, FechaFin = estado == EpisodioEstado.Finished ? llegada.AddMinutes(30) : null,
            TipoEgreso = estado == EpisodioEstado.Finished ? EpisodioTipoEgreso.AltaMedica : null,
            Numero = "URG-8G-" + Guid.NewGuid().ToString("N")[..6], DatosExtraJson = "{}",
        };
        db.Episodios.Add(e);
        db.UrgenciasIngresos.Add(new UrgenciasIngreso { TenantId = tenantId, EpisodioId = e.Id, MecanismoLlegada = MecanismoLlegada.Espontaneo, LlegadaEn = llegada });
        var t1 = new Triaje
        {
            TenantId = tenantId, EpisodioId = e.Id, ProtocoloVersionId = m.Prot, Secuencia = 1, Tipo = tipo,
            RespuestasJson = color is ColorAbreviado c ? TriajeAbreviado.Respuestas(c, Guid.NewGuid(), null) : Kit.Respuestas(),
            NivelCalculado = nivel, NivelFinal = nivel, ProfesionalId = m.Enfermera, OcurridoEn = llegada.AddMinutes(5), TiempoObjetivoMin = 30,
        };
        db.Triajes.Add(t1);
        if (conCompleto || overrideFinal)
            db.Triajes.Add(new Triaje
            {
                TenantId = tenantId, EpisodioId = e.Id, ProtocoloVersionId = m.Prot, Secuencia = 2, TriajePrevioId = t1.Id,
                Tipo = overrideFinal ? TriajeTipo.Override : TriajeTipo.Reevaluacion, EsOverride = overrideFinal, RespuestasJson = Kit.Respuestas(),
                NivelCalculado = nivel, NivelFinal = nivel, ProfesionalId = m.Enfermera, OcurridoEn = llegada.AddMinutes(10), TiempoObjetivoMin = 30,
            });
        db.EpisodioParticipantes.Add(new EpisodioParticipante
        {
            TenantId = tenantId, EpisodioId = e.Id, ProfesionalId = m.Medico, Rol = ParticipanteRol.MedicoTratante, Desde = llegada.AddMinutes(25),
        });
        db.SaveChanges();
        return e.Id;
    }

    [Fact]
    public async Task KPIs_por_nivel_excluyen_el_abreviado_llegada_a_triaje_lo_incluye_y_se_cuenta_por_color()
    {
        var m = await MontarAsync();
        var p = m.K.Paciente("5001").Id;
        Sembrar(m, p, TriajeTipo.Inicial, 3, null);
        Sembrar(m, p, TriajeTipo.Abreviado, 3, ColorAbreviado.Amarillo, conCompleto: true);
        Sembrar(m, p, TriajeTipo.Abreviado, 1, ColorAbreviado.Rojo);
        Sembrar(m, p, TriajeTipo.Abreviado, 5, ColorAbreviado.Negro);

        var r = await Kpi(m).GetResumenAsync(m.Unidad, Dia, Dia, true, true);

        Assert.Equal(4, r.LlegadaTriaje.N);                       // el abreviado SI cuenta
        var n3 = Assert.Single(r.TriajeMedico.Niveles);           // por nivel: solo el inicial
        Assert.Equal(3, n3.Nivel);
        Assert.Equal(1, n3.N);
        Assert.Equal(0, r.TriajeMedico.AtendidosSinTriaje);
        var ab = r.TriajeMedico.Abreviados!;
        Assert.Equal(3, ab.Total);
        Assert.Equal(new[] { 1, 1, 0, 1 }, ab.PorColor.Select(x => x.N).ToArray());   // rojo, amarillo, verde, negro
        Assert.Equal("ROJO", ab.PorColor[0].Etiqueta);
    }

    [Fact]
    public async Task Overrides_por_profesional_y_sobretriaje_excluyen_el_abreviado()
    {
        var m = await MontarAsync();
        var p = m.K.Paciente("5002").Id;
        Sembrar(m, p, TriajeTipo.Inicial, 3, null, overrideFinal: true);
        Sembrar(m, p, TriajeTipo.Abreviado, 3, ColorAbreviado.Amarillo);
        Sembrar(m, p, TriajeTipo.Abreviado, 4, ColorAbreviado.Verde);

        var r = await Kpi(m).GetResumenAsync(m.Unidad, Dia, Dia, true, true);

        var prof = Assert.Single(r.Calidad.Overrides);
        Assert.Equal(2, prof.Triajes);     // inicial + override; los dos abreviados no entran (Q-8G-4 a)
        Assert.Equal(1, prof.Overrides);
    }

    [Fact]
    public async Task Sobretriaje_no_cuenta_un_rojo_abreviado_como_critico()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with
        {
            KpiUmbralesJson = "{\"sobretriajePct\":{\"objetivo\":10,\"alerta\":20,\"tiposDocumento\":[\"EVOLUCION\"]}}",
        });
        var p = m.K.Paciente("5003").Id;
        Sembrar(m, p, TriajeTipo.Abreviado, 1, ColorAbreviado.Rojo);
        Sembrar(m, p, TriajeTipo.Inicial, 1, null);

        var r = await Kpi(m).GetResumenAsync(m.Unidad, Dia, Dia, true, true);

        Assert.True(r.Calidad.Sobretriaje.Configurado);
        Assert.Equal(1, r.Calidad.Sobretriaje.Criticos);   // solo el inicial critico
    }

    [Fact]
    public async Task Export_de_indicadores_trae_las_filas_de_abreviados_total_y_por_color()
    {
        var m = await MontarAsync();
        var p = m.K.Paciente("5004").Id;
        Sembrar(m, p, TriajeTipo.Abreviado, 3, ColorAbreviado.Amarillo);

        var lineas = new List<string>();
        await foreach (var l in Kpi(m).ExportarIndicadoresCsvAsync(m.Unidad, Dia, Dia, true)) lineas.Add(l);

        Assert.Contains(lineas, l => l.Contains("Triajes abreviados (Desastre)") && l.Contains("Total") && l.Contains(";1;"));
        Assert.Contains(lineas, l => l.Contains("Triajes abreviados (Desastre)") && l.Contains("AMARILLO;1;"));
        Assert.Equal(5, lineas.Count(l => l.Contains("Triajes abreviados (Desastre)")));
    }

    [Fact]
    public async Task V4_la_concordancia_no_muestrea_abreviados_ni_episodios_abreviado_mas_completo()
    {
        var m = await MontarAsync();
        var p = m.K.Paciente("5005").Id;
        var inicial = Sembrar(m, p, TriajeTipo.Inicial, 3, null);
        Sembrar(m, p, TriajeTipo.Abreviado, 3, ColorAbreviado.Amarillo);
        Sembrar(m, p, TriajeTipo.Abreviado, 4, ColorAbreviado.Verde, conCompleto: true);
        var svc = new TriajeConcordanciaService(m.K.Factory, m.K.Tenant, new Visal.Application.Common.AuditWriter(m.K.Db), m.K.Clock, new AuditorFalso());

        await svc.GenerarMuestraAsync(m.Unidad, Dia, Dia, 10, true);

        using var c = m.K.Nuevo();
        Assert.Equal(inicial, Assert.Single(c.TriajeMuestrasConcordancia.AsNoTracking()).EpisodioId);
    }
}
