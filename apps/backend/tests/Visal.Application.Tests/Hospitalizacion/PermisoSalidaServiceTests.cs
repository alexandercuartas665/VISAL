using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 4 (D32): permiso de salida con regreso esperado.</summary>
public sealed class PermisoSalidaServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static RegistrarPermisoCmd Cmd(H h, Guid ep, double horas = 4, Guid? consentimiento = null) =>
        new(ep, null, h.K.Clock.GetUtcNow().AddHours(horas), "Diligencia familiar", h.Medico, null, null, null, consentimiento);

    [Fact]
    public async Task Sale_con_consentimiento_conserva_la_cama_y_regresa()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("7001", "101A");
        Assert.Contains("consentimiento", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep), H.Todo)));
        Assert.Contains("consentimiento cerrado", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep, consentimiento: h.Historia(ep, "EVOLUCION")), H.Todo)));

        var p = await h.Permisos.RegistrarSalidaAsync(Cmd(h, ep, consentimiento: h.Historia(ep, "CONSENTIMIENTO")), H.Todo);

        var dto = (await h.Servicio.GetAsync(ep, H.Todo))!;
        Assert.Equal((EpisodioEstado.OnLeave, "101A", p.Id), (dto.Episodio.Estado, dto.CamaCodigo, dto.Permiso!.Id));
        Assert.Contains("ya esta de permiso", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep), H.Todo)));
        Assert.Contains("registra su regreso", await ErrorAsync(() => h.Estancia.TrasladarAsync(new(ep, h.Camas["102A"], UbicacionMotivo.CambioCama, "Cambio de cama"), H.Todo)));
        h.Avanzar(TimeSpan.FromHours(2));
        Assert.Contains("ya salio", await ErrorAsync(() => h.Permisos.CancelarAsync(p.Id, "No salio", H.Todo)));
        Assert.Contains("anterior a la salida", await ErrorAsync(() => h.Permisos.RegistrarRetornoAsync(new(p.Id, p.SalidaEn.AddHours(-1)), H.Todo)));

        p = await h.Permisos.RegistrarRetornoAsync(new(p.Id), H.Todo);

        Assert.Equal((PermisoSalidaEstado.Retornado, h.K.Clock.GetUtcNow()), (p.Estado, p.RetornoRealEn!.Value));
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
        Assert.Contains("ya se cerro", await ErrorAsync(() => h.Permisos.RegistrarRetornoAsync(new(p.Id), H.Todo)));
    }

    [Fact]
    public async Task Respeta_el_maximo_de_horas_el_riesgo_de_fuga_y_el_traslado_abierto()
    {
        var h = await H.CrearAsync(p => p.PermisoSalidaExigeConsentimiento = false);
        var ep = await h.IngresadoAsync("7001", "101A");

        Assert.Contains("maximo 12 horas", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep, 13), H.Todo)));
        Assert.Contains("posterior", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep, -1), H.Todo)));
        Assert.Contains("se conserva", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep) with { LiberarCama = true }, H.Todo)));
        await h.Estancia.TrasladarAsync(new(ep, h.Camas["102A"], UbicacionMotivo.CambioCama, "Cambio de cama"), H.Todo);
        Assert.Equal(HospitalizacionEstanciaService.MsgTrasladoAbierto, await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep), H.Todo)));
        await h.Estancia.CancelarTrasladoAsync(ep, "Ya no se mueve", H.Todo);
        h.Editar(db => db.HospitalizacionIngresos.Single(i => i.EpisodioId == ep).RiesgoFuga = true);
        Assert.Contains("acompanado", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep), H.Todo)));
        Assert.True((await h.Permisos.GetRequisitosAsync(ep, H.Todo)).ExigeAcompanante);

        await h.Permisos.RegistrarSalidaAsync(Cmd(h, ep) with { AcompananteNombre = "ANA", AcompananteDocumento = "1", AcompananteParentesco = "Hija" }, H.Todo);
        Assert.Equal(EpisodioEstado.OnLeave, h.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Con_marca_de_conducta_suicida_exige_evaluacion_acompanante_y_aval()
    {
        var h = await H.CrearAsync(p => p.PermisoSalidaExigeConsentimiento = false);
        var (urg, _, s) = await h.DesdeUrgenciasAsync();
        var ep = await h.Solicitudes.IngresarAsync(h.CmdIngreso(s.Id, "101A"), H.Todo);
        await h.Servicio.VerificarBrazaleteAsync(ep, H.Todo);
        await h.Servicio.RecibirAsync(new RecibirCmd(ep, h.Enfermera), H.Todo);
        h.Editar(db => db.UrgenciasIngresos.Single(i => i.EpisodioId == urg).ConductaSuicida = true);

        Assert.Equal(PermisoSalidaService.MsgEvaluacionPendiente, (await h.Permisos.GetRequisitosAsync(ep, H.Todo)).Bloqueo);
        Assert.Equal(PermisoSalidaService.MsgEvaluacionPendiente, await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep), H.Todo)));
        h.Editar(db =>
        {
            var e = db.Episodios.Single(x => x.Id == urg);
            e.DatosExtraJson = "{\"evaluacionPsiquiatrica\":{\"en\":\"" + h.K.Clock.GetUtcNow().ToString("O") + "\"}}";
        });
        var requisitos = await h.Permisos.GetRequisitosAsync(ep, H.Todo);
        Assert.Equal((null, true, true), (requisitos.Bloqueo, requisitos.ExigeAcompanante, requisitos.ExigeAvalPsiquiatria));
        var error = await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(h, ep), H.Todo));
        Assert.Contains("acompanante", error);
        Assert.Contains("aval", error);

        var p = await h.Permisos.RegistrarSalidaAsync(Cmd(h, ep) with
        {
            AcompananteNombre = "ANA", AcompananteDocumento = "1", AcompananteParentesco = "Hija", AvalPsiquiatriaProfesionalId = h.Medico,
        }, H.Todo);
        Assert.Equal("MEDICO TRATANTE", p.AvalPsiquiatriaPorNombre);
    }

    [Fact]
    public async Task Si_la_sede_libera_la_cama_el_regreso_exige_una()
    {
        var h = await H.CrearAsync(p => (p.PermisoSalidaExigeConsentimiento, p.PermisoSalidaLiberaCama) = (false, true));
        h.DeContacto("101A", "102A");
        var ep = await h.IngresadoAsync("7001", "101A", LocationAislamiento.Contacto);

        var p = await h.Permisos.RegistrarSalidaAsync(Cmd(h, ep) with { LiberarCama = true }, H.Todo);
        Assert.Equal((LocationEstado.Limpieza, LocationEstado.Limpieza), (h.Estado("101A"), h.Estado("101B")));
        Assert.Null((await h.Servicio.GetAsync(ep, H.Todo))!.CamaCodigo);
        Assert.Contains("elige la cama", await ErrorAsync(() => h.Permisos.RegistrarRetornoAsync(new(p.Id), H.Todo)));
        Assert.Contains(await h.Estancia.ProponerCamasAsync(ep, null, H.Todo with { Trasladar = false }), c => c.Compatible);

        await h.Permisos.RegistrarRetornoAsync(new(p.Id, CamaLocationId: h.Camas["102A"]), H.Todo);

        Assert.Equal((LocationEstado.Aislamiento, LocationEstado.Bloqueada), (h.Estado("102A"), h.Estado("102B")));
        Assert.Equal(UbicacionMotivo.Retorno, h.Leer(db => db.EpisodioUbicaciones.Single(u => u.EpisodioId == ep && u.Hasta == null).Motivo));
    }

    [Fact]
    public async Task Antes_de_salir_se_puede_cancelar()
    {
        var h = await H.CrearAsync(p => p.PermisoSalidaExigeConsentimiento = false);
        var ep = await h.IngresadoAsync("7001", "101A");
        var p = await h.Permisos.RegistrarSalidaAsync(Cmd(h, ep) with { SalidaEn = h.K.Clock.GetUtcNow().AddMinutes(10) }, H.Todo);

        Assert.Contains("todavia no ha salido", await ErrorAsync(() => h.Permisos.RegistrarRetornoAsync(new(p.Id), H.Todo)));
        Assert.Equal(PermisoSalidaEstado.Cancelado, (await h.Permisos.CancelarAsync(p.Id, "Ya no va a salir", H.Todo)).Estado);
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
        // Puede pedir otro.
        await h.Permisos.RegistrarSalidaAsync(Cmd(h, ep), H.Todo);
    }
}
