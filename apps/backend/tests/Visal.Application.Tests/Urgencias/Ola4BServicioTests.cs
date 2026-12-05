using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 4B, ajustes de servicio aprobados por nivel4 (E1-E7): O1 previsualizar por la sede de la unidad, O2
/// override en atencion sin reprogramar, niveles en el orden de la politica, O3 casos sensibles (null = no cambia,
/// permiso fail-closed, E2 causa actualizada, Q2 cierre al desmarcar ambos) y O4 banda solo con episodios abiertos.
/// </summary>
public sealed class Ola4BServicioTests
{
    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Profesional);

    private static async Task<Montaje> MontarAsync()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s);
        return new Montaje(k, s, u, b, k.Profesional("ENFERMERA").Id);
    }

    private static DatosIngresoCmd Datos(Guid ep, bool? violencia, bool? suicida, bool permiso) =>
        new(ep, null, MecanismoLlegada.Espontaneo, null, null, null, null, "MARIA PEREZ", "Hija", "3001234567", false, false, null, null,
            "Correccion del ingreso", violencia, suicida, permiso);

    private static AlertaClinica Notificacion(Kit k, Guid ep) =>
        Assert.Single(k.AlertasDb(ep), a => a.Tipo == UrgenciasAlertaTipos.NotificacionObligatoria);

    [Fact]
    public async Task O1_previsualizar_por_episodio_usa_la_politica_de_la_sede_de_la_unidad()
    {
        var m = await MontarAsync();
        var prot = m.K.Protocolo(null);   // version del TENANT: su politica (por defecto) es ascendente
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { OrdenNivelesAscendente = false, NivelCriticoMax = 5 });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        var resp = Kit.Respuestas(spo2: 85, eva: 8);   // disparan N2 y N3

        var porVersion = await m.K.Triaje.PrevisualizarAsync(prot, resp, true);
        var porEpisodio = await m.K.Triaje.PrevisualizarAsync(ep, prot, resp, true);
        var guardado = await m.K.TriarAsync(ep, prot, m.Profesional, resp);

        Assert.Equal(guardado.NivelCalculado, porEpisodio.Nivel);
        Assert.NotEqual(porVersion.Nivel, porEpisodio.Nivel);
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Triaje.PrevisualizarAsync(ep, prot, resp, false));
    }

    [Fact]
    public async Task Niveles_en_el_orden_de_la_politica_de_la_sede()
    {
        var m = await MontarAsync();
        var prot = m.K.Protocolo(m.Suc.Id);
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, (await m.K.Triaje.NivelesAsync(ep, prot)).Select(n => n.Nivel).ToArray());

        await m.K.PoliticaAsync(m.Suc.Id, p => p with { OrdenNivelesAscendente = false, NivelCriticoMax = 5 });
        var niveles = await m.K.Triaje.NivelesAsync(ep, prot);
        Assert.Equal(new[] { 5, 4, 3, 2, 1 }, niveles.Select(n => n.Nivel).ToArray());
        Assert.Equal(("Emergencia", 15), (niveles[3].Nombre, niveles[3].TiempoObjetivoMin));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task O2_override_en_atencion_reprograma_solo_si_la_politica_sigue_reevaluando(bool seguir, int pendientesEsperadas)
    {
        var m = await MontarAsync();
        var prot = m.K.Protocolo(m.Suc.Id);
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { SeguirReevaluandoEnAtencion = seguir });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, prot, m.Profesional, Kit.Respuestas(eva: 8));
        await m.K.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(ep, EpisodioEstado.InProgress, "Inicia atencion"));

        await m.K.Triaje.OverrideAsync(new OverrideTriajeCmd(ep, 2, "Reclasificado por el medico tratante", m.Profesional, null), true);

        var rs = m.K.ReevaluacionesDb(ep);
        Assert.Equal(pendientesEsperadas, rs.Count(r => r.Estado == ReevaluacionEstado.Pendiente));
        Assert.Single(rs, r => r.Estado == ReevaluacionEstado.Cancelada);
    }

    [Fact]
    public async Task O3_llegada_marca_casos_sensibles_solo_con_permiso()
    {
        var m = await MontarAsync();
        var p1 = m.K.Paciente("2001").Id;
        LlegadaCmd Cmd(Guid pac, bool permiso) => new(null, m.Suc.Id, m.Unidad, pac, false, null, "Herida en antebrazo", MecanismoLlegada.Espontaneo,
            null, null, null, null, false, false, null, SospechaViolencia: true, PermisoCasosSensibles: permiso);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.RegistrarLlegadaAsync(Cmd(p1, false)));
        Assert.Contains("ver_casos_sensibles", ex.Message);
        Assert.Empty(m.K.AlertasDb());

        var ep = (await m.K.Urgencias.RegistrarLlegadaAsync(Cmd(p1, true))).Episodio.Id;
        var a = Notificacion(m.K, ep);
        Assert.Contains("\"causa\":\"violencia\"", a.PayloadJson);
        Assert.Equal(1, m.K.Auditorias("urgencias.casos_sensibles"));
    }

    [Fact]
    public async Task O3_datos_de_ingreso_null_no_cambia_E2_actualiza_causa_Q2_cierra_al_desmarcar_ambos()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);

        await m.K.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, true, true, permiso: true));
        var a = Notificacion(m.K, ep);
        Assert.Contains("violencia,conducta_suicida", a.PayloadJson);

        // Quien no ve casos sensibles edita otros datos y manda null: los flags y la alerta no cambian.
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, null, null, permiso: false) with { AcompananteNombre = "JUAN PEREZ" });
        using (var db = m.K.Nuevo())
        {
            var i = await db.UrgenciasIngresos.AsNoTracking().SingleAsync(x => x.EpisodioId == ep);
            Assert.Equal((true, true, "JUAN PEREZ"), (i.SospechaViolencia, i.ConductaSuicida, i.AcompananteNombre));
        }
        // Sin permiso no se puede desmarcar.
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, false, null, permiso: false)));

        // E2: se apaga uno -> sigue abierta y la causa pasa al que queda.
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, false, null, permiso: true));
        a = Notificacion(m.K, ep);
        Assert.Equal(AlertaEstado.Abierta, a.Estado);
        Assert.Contains("\"causa\":\"conducta_suicida\"", a.PayloadJson);
        Assert.Equal(1, m.K.Auditorias("urgencias.alerta.actualizar", a.Id));

        // Q2: se apagan ambos -> se cierra con su motivo, auditado.
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, null, false, permiso: true));
        a = Notificacion(m.K, ep);
        Assert.Equal((AlertaEstado.Cerrada, "Desmarcado en datos de ingreso"), (a.Estado, a.CerradaMotivo));
        Assert.Equal(1, m.K.Auditorias("urgencias.alerta.cerrar", a.Id));
        Assert.Equal(3, m.K.Auditorias("urgencias.casos_sensibles"));
    }

    [Fact]
    public async Task Actualizar_payload_conserva_las_otras_claves()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, true, false, permiso: true));
        var a = Notificacion(m.K, ep);
        using (var db = m.K.Nuevo())
        {
            Assert.True(await m.K.Alertas.EscalarAsync(db, a.Id, "Jefe de urgencias", Guid.NewGuid()));
            await db.SaveChangesAsync();
        }
        await m.K.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, false, true, permiso: true));
        a = Notificacion(m.K, ep);
        Assert.Contains("escaladaARolId", a.PayloadJson);
        Assert.Contains("\"causa\":\"conducta_suicida\"", a.PayloadJson);
    }

    [Fact]
    public async Task O4_el_tablero_solo_trae_alertas_de_episodios_abiertos()
    {
        var m = await MontarAsync();
        var abierto = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "3001");
        var cancelado = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "3002");
        await m.K.Urgencias.CancelarAsync(cancelado, "Registrado por error");
        CrearAlertaCmd Cmd(Guid? ep, string tipo) => new(AlertaModulo.Urgencias, tipo, AlertaSeveridad.Advertencia, tipo, null, ep, null, m.Unidad,
            null, null, null, null, null);
        await m.K.Alertas.CrearSiNoExisteAsync(Cmd(abierto, "urg.prueba_abierto"));
        await m.K.Alertas.CrearSiNoExisteAsync(Cmd(cancelado, "urg.prueba_cancelado"));   // viva pero de un episodio cancelado
        await m.K.Alertas.CrearSiNoExisteAsync(Cmd(null, "urg.prueba_unidad"));

        var t = await m.K.Tablero.GetTableroAsync(m.Unidad);

        Assert.Equal(new[] { "urg.prueba_abierto", "urg.prueba_unidad" }, t.AlertasAbiertas!.Select(a => a.Tipo).OrderBy(x => x).ToArray());
        Assert.Equal(2, t.Contadores.AlertasAbiertas);
    }
}
