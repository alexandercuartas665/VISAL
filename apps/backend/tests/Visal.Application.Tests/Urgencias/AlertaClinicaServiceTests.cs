using Visal.Application.AlertasClinicas;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 4A: servicio COMPARTIDO de alertas clinicas (C15: tests propios de idempotencia, acuse, escalamiento,
/// cierre y aislamiento) y las alertas por evento de urgencias (Q9, C9).
/// </summary>
public sealed class AlertaClinicaServiceTests
{
    private static CrearAlertaCmd Cmd(Guid? episodio, string tipo = "lab.valor_critico", Guid? referencia = null,
        AlertaSeveridad sev = AlertaSeveridad.Advertencia, Guid? unidad = null, AlertaModulo modulo = AlertaModulo.Laboratorio) =>
        new(modulo, tipo, sev, "Titulo", "Detalle", episodio, null, unidad, referencia, null, null, null, null);

    private static async Task<(Kit K, Guid Ep)> EpisodioAsync(string? db = null, Guid? tenant = null)
    {
        var k = new Kit(tenant ?? Kit.TenantA, db ?? Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s);
        return (k, await k.LlegadoAsync(s.Id, u));
    }

    [Fact]
    public async Task Crear_es_idempotente_por_modulo_tipo_episodio_y_referencia()
    {
        var (k, ep) = await EpisodioAsync();
        var r1 = Guid.NewGuid();

        var a = await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, referencia: r1));
        Assert.NotNull(a);
        Assert.Null(await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, referencia: r1)));                         // misma clave viva
        Assert.NotNull(await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, referencia: Guid.NewGuid())));          // otra referencia
        Assert.NotNull(await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, referencia: r1, modulo: AlertaModulo.Uci)));   // otro modulo
        await k.Alertas.AcusarAsync(a!.Id, Kit.UsuarioA, null);
        Assert.Null(await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, referencia: r1)));                         // acusada sigue viva
        await k.Alertas.CerrarAsync(a.Id, "Resuelta");
        Assert.NotNull(await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, referencia: r1)));                      // cerrada: puede volver
        Assert.Equal((3, 1), (k.AlertasDb(ep).Count(x => x.Modulo == AlertaModulo.Laboratorio), k.AlertasDb(ep).Count(x => x.Modulo == AlertaModulo.Uci)));
    }

    [Fact]
    public async Task Alerta_de_unidad_sin_episodio_es_idempotente_por_unidad()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        Guid u1 = Guid.NewGuid(), u2 = Guid.NewGuid();
        Assert.NotNull(await k.Alertas.CrearSiNoExisteAsync(Cmd(null, "urg.saturacion_cambio", unidad: u1)));
        Assert.Null(await k.Alertas.CrearSiNoExisteAsync(Cmd(null, "urg.saturacion_cambio", unidad: u1)));
        Assert.NotNull(await k.Alertas.CrearSiNoExisteAsync(Cmd(null, "urg.saturacion_cambio", unidad: u2)));
    }

    [Fact]
    public async Task Acusar_escalar_y_cerrar_siguen_su_ciclo_y_auditan_por_modulo()
    {
        var (k, ep) = await EpisodioAsync();
        var a = (await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, "urg.x", modulo: AlertaModulo.Urgencias)))!;
        var b = (await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, "urg.y", modulo: AlertaModulo.Urgencias)))!;

        var esc = await k.Alertas.EscalarAsync(b.Id, "Coordinacion de enfermeria");
        Assert.Equal((AlertaEstado.Escalada, "Coordinacion de enfermeria", Kit.Ahora), (esc.Estado, esc.EscaladaA, esc.EscaladaEn!.Value));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Alertas.EscalarAsync(b.Id, "Otro"));   // ya escalada

        var ac = await k.Alertas.AcusarAsync(a.Id, Kit.UsuarioB, "Visto, en camino");
        Assert.Equal((AlertaEstado.Acusada, Kit.UsuarioB, "Visto, en camino"), (ac.Estado, ac.AcusadaPorUsuarioId!.Value, ac.AcuseNota));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Alertas.AcusarAsync(a.Id, Kit.UsuarioB, null));
        Assert.Equal(1, await k.Alertas.AcusarVariosAsync([a.Id, b.Id], Kit.UsuarioA, null));   // solo la escalada faltaba
        Assert.Equal(1, k.Auditorias("urgencias.alerta.acusar", a.Id));
        Assert.Equal(1, k.Auditorias("urgencias.alerta.escalar", b.Id));

        await k.Alertas.CerrarPorEpisodioAsync(ep, AlertaModulo.Urgencias, "urg.x");
        Assert.Equal(AlertaEstado.Cerrada, k.AlertasDb(ep).Single(x => x.Id == a.Id).Estado);
        Assert.Equal(AlertaEstado.Acusada, k.AlertasDb(ep).Single(x => x.Id == b.Id).Estado);
        Assert.Equal(1, k.Auditorias("urgencias.alerta.cerrar", a.Id));
    }

    [Fact]
    public async Task Listar_abiertas_trae_pendientes_de_acuse_criticas_primero()
    {
        var (k, ep) = await EpisodioAsync();
        var adv = (await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, "a")))!;
        k.Clock.Now = Kit.Ahora.AddMinutes(1);
        var cri = (await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, "b", sev: AlertaSeveridad.Critica)))!;
        var acu = (await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, "c")))!;
        await k.Alertas.AcusarAsync(acu.Id, Kit.UsuarioA, null);

        var abiertas = await k.Alertas.ListarAbiertasAsync(AlertaModulo.Laboratorio, null, ep);
        Assert.Equal(new[] { cri.Id, adv.Id }, abiertas.Select(x => x.Id).ToArray());
        Assert.Equal(3, (await k.Alertas.ListarPorEpisodioAsync(ep)).Count);
        k.Clock.Now = Kit.Ahora.AddMinutes(10);
        Assert.Equal(2, (await k.Alertas.ListarSinAcuseAsync(TimeSpan.FromMinutes(9))).Count);
        Assert.Single(await k.Alertas.ListarSinAcuseAsync(TimeSpan.FromMinutes(9.5)));
    }

    [Fact]
    public async Task Aislamiento_por_tenant()
    {
        var db = Guid.NewGuid().ToString();
        var (a, ep) = await EpisodioAsync(db, Kit.TenantA);
        var alerta = (await a.Alertas.CrearSiNoExisteAsync(Cmd(ep)))!;
        var b = new Kit(Kit.TenantB, db);

        Assert.Empty(await b.Alertas.ListarAbiertasAsync(null, null, null));
        Assert.Empty(await b.Alertas.ListarPorEpisodioAsync(ep));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Alertas.AcusarAsync(alerta.Id, Kit.UsuarioB, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Alertas.CerrarAsync(alerta.Id, null));
        // El tenant B crea su propia alerta con la misma clave: no colisiona con la de A.
        Assert.NotNull(await b.Alertas.CrearSiNoExisteAsync(Cmd(ep)));
        Assert.Equal(AlertaEstado.Abierta, Assert.Single(await a.Alertas.ListarAbiertasAsync(null, null, null)).Estado);
    }

    /// <summary>
    /// IMP-94 (Capa 8 Ola 8A, O2 de la 6A): dos cierres compuestos en la misma unidad de trabajo, sin guardar en medio, no
    /// vuelven a cerrar lo ya cerrado en memoria: se conserva el primer motivo y hay una sola auditoria por alerta.
    /// </summary>
    [Fact]
    public async Task IMP94_cierres_compuestos_sin_guardar_no_pisan_el_primer_motivo()
    {
        var (k, ep) = await EpisodioAsync();
        var r = Guid.NewGuid();
        var x = (await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, "urg.x", referencia: r, modulo: AlertaModulo.Urgencias)))!;
        var y = (await k.Alertas.CrearSiNoExisteAsync(Cmd(ep, "urg.y", modulo: AlertaModulo.Urgencias)))!;

        using (var db = k.Nuevo())
        {
            Assert.Equal(1, await k.Alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Urgencias, [r], "Primero"));
            Assert.Equal(1, await k.Alertas.CerrarPorEpisodioAsync(db, ep, AlertaModulo.Urgencias, null, "Segundo"));
            Assert.Equal(0, await k.Alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Urgencias, [r], "Tercero"));
            await db.SaveChangesAsync();
        }

        var por = k.AlertasDb(ep).ToDictionary(a => a.Id);
        Assert.Equal((AlertaEstado.Cerrada, "Primero"), (por[x.Id].Estado, por[x.Id].CerradaMotivo));
        Assert.Equal((AlertaEstado.Cerrada, "Segundo"), (por[y.Id].Estado, por[y.Id].CerradaMotivo));
        Assert.Equal(1, k.Auditorias("urgencias.alerta.cerrar", x.Id));
        Assert.Equal(1, k.Auditorias("urgencias.alerta.cerrar", y.Id));
    }

    // ---------- alertas por evento de urgencias (Q9, C9) ----------

    [Fact]
    public async Task Menor_sin_acompanante_abre_con_la_llegada_y_cierra_al_registrar_acompanante()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s);
        var e = await k.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, s.Id, u, k.Paciente("1000").Id, false, null, "Caida de bicicleta",
            MecanismoLlegada.Espontaneo, null, null, null, null, true, false, null));

        var a = Assert.Single(k.AlertasDb(e.Episodio.Id));
        Assert.Equal((UrgenciasAlertaTipos.MenorSinAcompanante, AlertaEstado.Abierta, u), (a.Tipo, a.Estado, a.UnidadLocationId!.Value));

        await k.Urgencias.ActualizarDatosIngresoAsync(Datos(e.Episodio.Id, menor: false, acompanante: "TIA MATERNA"));

        a = Assert.Single(k.AlertasDb(e.Episodio.Id));
        Assert.Equal((AlertaEstado.Cerrada, "Acompanante registrado"), (a.Estado, a.CerradaMotivo));
    }

    [Fact]
    public async Task Notificacion_obligatoria_tiene_titulo_neutro_y_la_causa_solo_en_el_payload_C9()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s);
        var ep = await k.LlegadoAsync(s.Id, u);
        using (var db = k.Nuevo())
        {
            var i = db.UrgenciasIngresos.Single(x => x.EpisodioId == ep);
            i.SospechaViolencia = true;
            i.ConductaSuicida = true;
            await db.SaveChangesAsync();
        }

        await k.Urgencias.ActualizarDatosIngresoAsync(Datos(ep, menor: false, acompanante: "VECINO"));

        var a = Assert.Single(k.AlertasDb(ep), x => x.Tipo == UrgenciasAlertaTipos.NotificacionObligatoria);
        Assert.Equal("Notificacion obligatoria pendiente", a.Titulo);
        Assert.Equal("Notificacion obligatoria pendiente", a.Detalle);
        Assert.DoesNotContain("violencia", a.Titulo + a.Detalle, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("suicid", a.Titulo + a.Detalle, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("conducta_suicida", a.PayloadJson);
        // No se cierra al triar ni al ubicar: sigue hasta el egreso (Ola 6) o la cancelacion.
        var t = await k.UbicarYVerAsync(ep, u);
        Assert.Equal(AlertaEstado.Abierta, k.AlertasDb(ep).Single(x => x.Id == a.Id).Estado);
    }

    [Fact]
    public async Task Ubicar_cierra_critico_sin_ubicacion_y_tiempo_objetivo_pero_no_las_demas()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, boxes) = await k.UnidadAsync(s);
        var ep = await k.LlegadoAsync(s.Id, u);
        var e = k.Episodio(ep);
        using (var db = k.Nuevo())
        {
            foreach (var tipo in new[] { UrgenciasAlertaTipos.CriticoSinUbicacion, UrgenciasAlertaTipos.TiempoObjetivoExcedido, UrgenciasAlertaTipos.ReevaluacionVencida })
                db.AlertasClinicas.Add(new AlertaClinica { TenantId = Kit.TenantA, Modulo = AlertaModulo.Urgencias, Tipo = tipo, Titulo = tipo, EpisodioId = ep, CreadaEn = Kit.Ahora });
            await db.SaveChangesAsync();
        }

        await k.Urgencias.UbicarAsync(new UbicarCmd(ep, boxes[0], null));

        var por = k.AlertasDb(ep).ToDictionary(a => a.Tipo);
        Assert.Equal(AlertaEstado.Cerrada, por[UrgenciasAlertaTipos.CriticoSinUbicacion].Estado);
        Assert.Equal(AlertaEstado.Cerrada, por[UrgenciasAlertaTipos.TiempoObjetivoExcedido].Estado);
        Assert.Equal(AlertaEstado.Abierta, por[UrgenciasAlertaTipos.ReevaluacionVencida].Estado);
        Assert.Equal(e.Id, ep);
    }

    private static DatosIngresoCmd Datos(Guid ep, bool menor, string? acompanante) =>
        new(ep, null, MecanismoLlegada.Espontaneo, null, null, null, null, acompanante, "Familiar", "3000000000", menor, false, null, null,
            "Correccion del ingreso");
}

internal static class AlertasKitExtensiones
{
    /// <summary>Ubica en el primer box libre de la unidad y devuelve el episodio.</summary>
    public static async Task<UrgenciasEpisodioDto> UbicarYVerAsync(this Kit k, Guid ep, Guid unidad)
    {
        var box = (await k.Locations.ListarOcupablesDisponiblesAsync(unidad, null, null)).First().Id;
        return await k.Urgencias.UbicarAsync(new UbicarCmd(ep, box, null));
    }
}
