using Visal.Application.AlertasClinicas;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 ola 5: codigo azul en piso y las observaciones del veredicto de la ola 4 (O1, O3, O4, O5, O6).</summary>
public sealed class HospitalizacionOla5Tests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static SolicitarInterconsultaCmd Interconsulta(H h, Guid ep, InterconsultaPrioridad prioridad = InterconsultaPrioridad.Normal) =>
        new(ep, "CAR", "Cardiologia", prioridad, "Dolor toracico atipico", null, h.Medico);

    // ---------- codigo azul ----------

    [Fact]
    public async Task El_codigo_azul_se_activa_en_la_cama_marca_el_mapa_y_al_cerrarlo_se_apaga()
    {
        var h = await H.CrearAsync();
        h.Editar(db => db.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = h.K.Tenant.TenantId!.Value, Codigo = "Azul", Nombre = "CODIGO AZUL", RequiereEpisodio = true, Activo = true }));
        var ep = await h.IngresadoAsync("7101", "103");

        var c = await h.K.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, "Azul", h.Camas["103"], AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.CodigoActivado,
            "Paro en la cama"), true);

        Assert.Equal((AlertaModulo.Hospitalizacion, h.Unidad), (c.Modulo, c.UnidadLocationId));
        var a = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.CodigoActivado));
        Assert.Equal((AlertaSeveridad.Critica, (Guid?)ep), (a.Severidad, a.EpisodioId));
        bool Marcada() => h.Tablero.GetMapaAsync(h.Unidad, H.Todo).Result.Habitaciones.SelectMany(x => x.Camas).Single(x => x.Cama.Codigo == "103").CodigoAzul;
        Assert.True(Marcada());

        await h.K.Codigos.RegistrarHitoAsync(c.Id, "Llegada del equipo", null, h.K.Tenant.UserId!.Value, true);
        await h.K.Codigos.CerrarAsync(c.Id, "Recupera circulacion", null, h.K.Tenant.UserId!.Value, true);

        Assert.False(Marcada());
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.CodigoActivado));
        Assert.Contains("hospitalizacion.codigos", await ErrorAsync(() => h.K.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, "Azul", h.Camas["103"], AlertaModulo.Hospitalizacion,
            HospitalizacionAlertaTipos.CodigoActivado, null), false)));
        // O7 (veredicto ola 5): la cama que manda una ficha vieja (el paciente ya no esta ahi) no se acepta.
        Assert.Contains("ya no esta en esa ubicacion", await ErrorAsync(() => h.K.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, "Azul", h.Camas["101A"],
            AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.CodigoActivado, null), true)));
    }

    // ---------- O1: el trabajador no procesa sedes en piloto ----------

    [Fact]
    public async Task El_trabajador_solo_lista_las_unidades_de_sedes_habilitadas_salvo_que_se_incluyan_las_piloto()
    {
        var h = await H.CrearAsync(p => p.HabilitadoProduccion = false);

        Assert.DoesNotContain(h.Unidad, await h.Vencimientos.ListarUnidadesAsync());
        Assert.Contains(h.Unidad, await h.Vencimientos.ListarUnidadesAsync(incluirSedesPiloto: true));
        h.CambiarPolitica(p => p.HabilitadoProduccion = true);
        Assert.Contains(h.Unidad, await h.Vencimientos.ListarUnidadesAsync());
    }

    // ---------- O3: el plan vencido se cierra cuando el paciente sale con permiso ----------

    [Fact]
    public async Task El_aviso_de_plan_vencido_se_cierra_si_el_paciente_sale_con_permiso()
    {
        var h = await H.CrearAsync(p => p.PermisoSalidaExigeConsentimiento = false);
        var ep = await h.IngresadoAsync("7102", "101A");
        var f = new FormDefinition { TenantId = h.K.Tenant.TenantId!.Value, Codigo = "P", Nombre = "Plan", Tipo = HospitalizacionFormatos.PlanCuidado, SchemaJson = """{"children":[]}""" };
        h.Editar(db => db.FormDefinitions.Add(f));
        await h.Planes.RegistrarAsync(new(ep, f.Id, "{}", null, h.Enfermera), H.Todo);
        h.Avanzar(TimeSpan.FromHours(49));
        await h.VencerAsync();
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.PlanCuidadoVencido));

        await h.Permisos.RegistrarSalidaAsync(new(ep, null, h.K.Clock.GetUtcNow().AddHours(4), "Diligencia familiar", h.Medico, null, null, null, null), H.Todo);
        await h.VencerAsync();

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.PlanCuidadoVencido));
    }

    // ---------- O4: aviso al pedir la interconsulta (decision del usuario 2026-12-17) ----------

    [Theory]
    [InlineData(InterconsultaPrioridad.Normal, AlertaSeveridad.Advertencia)]
    [InlineData(InterconsultaPrioridad.Urgente, AlertaSeveridad.Critica)]
    public async Task Pedir_una_interconsulta_avisa_con_la_especialidad_y_aceptarla_cierra_el_aviso(InterconsultaPrioridad prioridad, AlertaSeveridad severidad)
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("7103", "101A");

        var i = await h.Interconsultas.SolicitarAsync(Interconsulta(h, ep, prioridad), H.Todo);

        var a = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.InterconsultaSolicitada));
        Assert.Equal(severidad, a.Severidad);
        Assert.StartsWith("Interconsulta de Cardiologia - ", a.Titulo);
        Assert.DoesNotContain("PACIENTE", a.Titulo + a.Detalle, StringComparison.OrdinalIgnoreCase);

        await h.Interconsultas.AceptarAsync(i.Id, h.K.Profesional("CARDIOLOGO").Id, H.Todo);
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.InterconsultaSolicitada));
    }

    [Fact]
    public async Task Cancelar_la_interconsulta_cierra_su_aviso()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("7104", "101A");
        var i = await h.Interconsultas.SolicitarAsync(Interconsulta(h, ep), H.Todo);

        await h.Interconsultas.CancelarAsync(i.Id, "Ya no se necesita", H.Todo);

        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.InterconsultaSolicitada));
    }

    // ---------- O5: la bandeja sin VerNombre muestra iniciales ----------

    [Fact]
    public async Task La_bandeja_sin_ver_nombre_muestra_iniciales()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("7105", "101A");
        await h.Interconsultas.SolicitarAsync(Interconsulta(h, ep), H.Todo);
        var nombre = Assert.Single(await h.Interconsultas.ListarBandejaAsync(h.Suc.Id, null, H.Todo)).PacienteNombre;

        var sin = Assert.Single(await h.Interconsultas.ListarBandejaAsync(h.Suc.Id, null, H.Todo with { VerNombre = false })).PacienteNombre;

        Assert.NotEqual(nombre, sin);
        Assert.True(sin.Length <= 4, sin);
        Assert.Equal("101A", Assert.Single(await h.Interconsultas.ListarBandejaAsync(h.Suc.Id, null, H.Todo)).CamaCodigo);
    }

    // ---------- O6: el permiso se registra cuando el paciente va a salir ----------

    [Fact]
    public async Task El_permiso_no_se_registra_con_mas_de_15_minutos_de_anticipacion()
    {
        var h = await H.CrearAsync(p => p.PermisoSalidaExigeConsentimiento = false);
        var ep = await h.IngresadoAsync("7106", "101A");
        RegistrarPermisoCmd Cmd(int minutos) => new(ep, h.K.Clock.GetUtcNow().AddMinutes(minutos), h.K.Clock.GetUtcNow().AddHours(4), "Diligencia familiar", h.Medico,
            null, null, null, null);

        Assert.Contains("maximo 15 minutos antes", await ErrorAsync(() => h.Permisos.RegistrarSalidaAsync(Cmd(16), H.Todo)));
        await h.Permisos.RegistrarSalidaAsync(Cmd(15), H.Todo);
    }
}
