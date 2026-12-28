using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 ola 5 (doc 3 seccion 8, doc 4 seccion 5.8, D13, D31): conteo fisico de camas por turno.</summary>
public sealed class ConteoFisicoServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static readonly HospitalizacionPermisos Conteo = new(true, false, false, false, false, false, false, false, false, false, false, false, false,
        false, false, false, false, false, false, false, false, ConteoFisico: true);

    /// <summary>Marca todas las camas como dice el sistema, salvo las indicadas.</summary>
    private static async Task<ConteoFisicoDto> MarcarAsync(H h, ConteoFisicoDto c, Dictionary<string, ConteoFisicoMarca>? distinto = null)
    {
        foreach (var i in c.Items)
        {
            var marca = distinto?.GetValueOrDefault(i.Codigo) is { } d && distinto.ContainsKey(i.Codigo) ? d
                : i.EpisodioId is null ? ConteoFisicoMarca.Vacia : ConteoFisicoMarca.Ocupada;
            c = await h.Conteo.RegistrarItemAsync(c.Id, i.LocationId, marca, null, Conteo);
        }
        return c;
    }

    [Fact]
    public async Task El_conteo_precarga_lo_que_dice_el_sistema_con_iniciales_y_sin_discrepancias_cierra_resuelto()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("9001", "101A");
        // 10:00 en Bogota: turno de la manana.
        var resumen = await h.Conteo.ResumenAsync(h.Unidad, Conteo);
        Assert.Equal(("Manana", 3), (resumen.TurnoActual, resumen.Turnos.Count));

        var c = await h.Conteo.IniciarAsync(h.Unidad, "Manana", Conteo);
        Assert.Equal(c.Id, (await h.Conteo.IniciarAsync(h.Unidad, "Manana", Conteo)).Id);
        Assert.Equal(6, c.TotalCamas);
        var a = c.Items.Single(i => i.Codigo == "101A");
        Assert.Equal((ep, h.K.Episodio(ep).Numero), (a.EpisodioId!.Value, a.EpisodioNumero));
        Assert.DoesNotContain("PACIENTE", a.Paciente!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Elige un turno", await ErrorAsync(() => h.Conteo.IniciarAsync(h.Unidad, "Madrugada", Conteo)));
        Assert.Contains("Falta marcar", await ErrorAsync(() => h.Conteo.CerrarAsync(c.Id, Conteo)));

        c = await h.Conteo.CerrarAsync((await MarcarAsync(h, c)).Id, Conteo);

        Assert.Equal((0, true), (c.Discrepancias, c.Resuelto));
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.DiscrepanciaFisica));
        Assert.Equal("El conteo ya se cerro.", await ErrorAsync(() => h.Conteo.RegistrarItemAsync(c.Id, a.LocationId, ConteoFisicoMarca.Vacia, null, Conteo)));
    }

    [Fact]
    public async Task Una_cama_vacia_que_el_sistema_da_ocupada_se_justifica_y_deja_pendiente_la_salida_fisica()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("9002", "101A");
        var c = await h.Conteo.IniciarAsync(h.Unidad, "Manana", Conteo);
        c = await h.Conteo.CerrarAsync((await MarcarAsync(h, c, new() { ["101A"] = ConteoFisicoMarca.Vacia })).Id, Conteo);

        Assert.Equal((1, false), (c.Discrepancias, c.Resuelto));
        Assert.True(c.Items.Single(i => i.Codigo == "101A").Discrepancia);
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.DiscrepanciaFisica));
        var cama = h.Camas["101A"];
        Assert.Contains("sigue igual", await ErrorAsync(() => h.Conteo.ResolverDiscrepanciaAsync(new(c.Id, cama, ConteoFisicoAccion.Correccion, null), Conteo)));
        Assert.Equal("Escribe la justificacion.", await ErrorAsync(() => h.Conteo.ResolverDiscrepanciaAsync(new(c.Id, cama, ConteoFisicoAccion.Justificar, " "), Conteo)));
        Assert.Contains("no tiene discrepancia", await ErrorAsync(() => h.Conteo.ResolverDiscrepanciaAsync(new(c.Id, h.Camas["103"], ConteoFisicoAccion.Justificar, "x"), Conteo)));

        c = await h.Conteo.ResolverDiscrepanciaAsync(new(c.Id, cama, ConteoFisicoAccion.Justificar, "Estaba en rayos X"), Conteo);

        Assert.True(c.Resuelto);
        // Se cierra el aviso del conteo y queda el pendiente critico del episodio (D31); la ocupacion no cambia.
        var pendiente = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.DiscrepanciaFisica));
        Assert.Equal((AlertaSeveridad.Critica, (Guid?)ep), (pendiente.Severidad, pendiente.EpisodioId));
        Assert.Equal(LocationEstado.Ocupada, h.Estado("101A"));
        Assert.Contains("ya se resolvio", await ErrorAsync(() => h.Conteo.ResolverDiscrepanciaAsync(new(c.Id, cama, ConteoFisicoAccion.Justificar, "otra"), Conteo)));
    }

    [Fact]
    public async Task La_correccion_se_acepta_cuando_el_sistema_ya_coincide()
    {
        var h = await H.CrearAsync();
        var c = await h.Conteo.IniciarAsync(h.Unidad, "Manana", Conteo);
        c = await h.Conteo.CerrarAsync((await MarcarAsync(h, c, new() { ["101B"] = ConteoFisicoMarca.Ocupada })).Id, Conteo);
        Assert.Equal(1, c.Discrepancias);

        // Habia alguien en 101B que el sistema no tenia: se registra su ingreso y el sistema coincide.
        await h.IngresadoAsync("9003", "101B");
        c = await h.Conteo.ResolverDiscrepanciaAsync(new(c.Id, h.Camas["101B"], ConteoFisicoAccion.Correccion, null), Conteo);

        Assert.True(c.Resuelto);
        Assert.Equal("Corregida en la ficha del episodio", c.Items.Single(i => i.Codigo == "101B").Resolucion);
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.DiscrepanciaFisica));
    }

    [Fact]
    public async Task Sin_conteo_del_turno_el_trabajador_avisa_y_al_iniciarlo_se_cierra()
    {
        var h = await H.CrearAsync();
        Assert.Contains("hospitalizacion.conteo_fisico", await ErrorAsync(() => h.Conteo.ResumenAsync(h.Unidad, H.Todo with { ConteoFisico = false })));

        // 10:00: la manana empezo a las 07:00 y el plazo es de 60 minutos.
        await h.VencerAsync();
        var a = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.ConteoFisicoPendiente));
        Assert.Equal((AlertaSeveridad.Info, (Guid?)null), (a.Severidad, a.EpisodioId));
        Assert.Equal(0, (await h.VencerAsync()).AlertasCreadas);

        await h.Conteo.IniciarAsync(h.Unidad, "Manana", Conteo);

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.ConteoFisicoPendiente));
        Assert.Equal(0, (await h.VencerAsync()).AlertasCreadas);
    }

    [Fact]
    public async Task O4_un_ingreso_despues_de_iniciar_el_conteo_no_da_discrepancia_falsa()
    {
        var h = await H.CrearAsync();
        var c = await h.Conteo.IniciarAsync(h.Unidad, "Manana", Conteo);
        Assert.Null(c.Items.Single(i => i.Codigo == "102A").EpisodioId);

        var ep = await h.IngresadoAsync("9002", "102A");
        var marcas = new Dictionary<string, ConteoFisicoMarca> { ["102A"] = ConteoFisicoMarca.Ocupada };
        c = await h.Conteo.CerrarAsync((await MarcarAsync(h, c, marcas)).Id, Conteo);

        Assert.Equal((0, true), (c.Discrepancias, c.Resuelto));
        Assert.Equal(ep, c.Items.Single(i => i.Codigo == "102A").EpisodioId);
    }

    [Fact]
    public async Task O2_a_las_0030_el_conteo_de_la_noche_es_del_dia_en_que_empezo_y_cierra_su_aviso()
    {
        var h = await H.CrearAsync();
        // 10:00 del 5 -> 00:30 del 6 (hora local): sigue la noche que empezo el 5 a las 19:00.
        h.Avanzar(TimeSpan.FromMinutes(14 * 60 + 30));
        var r = await h.Conteo.ResumenAsync(h.Unidad, Conteo);
        Assert.Equal(("Noche", new DateOnly(2026, 12, 5)), (r.TurnoActual, r.Hoy));

        await h.VencerAsync();
        var a = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.ConteoFisicoPendiente));
        Assert.Contains("Noche del 05/12", a.Detalle);

        var c = await h.Conteo.IniciarAsync(h.Unidad, "Noche", Conteo);

        Assert.Equal(new DateOnly(2026, 12, 5), c.Fecha);
        Assert.Equal(c.Id, (await h.Conteo.IniciarAsync(h.Unidad, "Noche", Conteo)).Id);
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.ConteoFisicoPendiente));
        Assert.Equal(0, (await h.VencerAsync()).AlertasCreadas);
        Assert.Contains((await h.Conteo.ResumenAsync(h.Unidad, Conteo)).Recientes, x => x.Id == c.Id && x.Fecha == r.Hoy);
    }

    [Fact]
    public async Task Sin_conteo_por_turno_en_la_politica_no_hay_aviso()
    {
        var h = await H.CrearAsync(p => p.ConteoFisicoPorTurno = false);
        await h.VencerAsync();
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.ConteoFisicoPendiente));
    }

    [Fact]
    public async Task IMP152_la_salida_fisica_registrada_en_el_egreso_resuelve_la_cama_que_se_vio_vacia()
    {
        var h = await H.CrearAsync(p => p.ExigirEpicrisisParaSalida = false);
        var ep = await h.IngresadoAsync("8120", "101A");
        var c = await h.Conteo.IniciarAsync(h.Unidad, "Manana", Conteo);
        c = await h.Conteo.CerrarAsync((await MarcarAsync(h, c, new() { ["101A"] = ConteoFisicoMarca.Vacia })).Id, Conteo);
        Assert.Equal(ep, c.Items.Single(i => i.Codigo == "101A").EpisodioId);   // con esto la pantalla abre su egreso

        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        await h.Egresos.RegistrarSalidaFisicaAsync(new SalidaFisicaCmd(ep), H.Todo);
        c = await h.Conteo.ResolverDiscrepanciaAsync(new(c.Id, h.Camas["101A"], ConteoFisicoAccion.Correccion, null), Conteo);

        Assert.True(c.Resuelto);
    }
}
