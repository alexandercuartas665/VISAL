using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 4: ciclo de una interconsulta.</summary>
public sealed class InterconsultaServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static async Task<(H Kit, Guid Episodio, InterconsultaDto Interconsulta, Guid Cardiologo)> PedidaAsync(
        InterconsultaPrioridad prioridad = InterconsultaPrioridad.Prioritaria, Action<HospitalizacionPolicy>? politica = null)
    {
        var h = await H.CrearAsync(politica);
        var ep = await h.IngresadoAsync("6001", "101A");
        var i = await h.Interconsultas.SolicitarAsync(Cmd(h, ep, prioridad), H.Todo);
        return (h, ep, i, h.K.Profesional("CARDIOLOGO").Id);
    }

    private static SolicitarInterconsultaCmd Cmd(H h, Guid ep, InterconsultaPrioridad prioridad = InterconsultaPrioridad.Normal) =>
        new(ep, "CAR", "Cardiologia", prioridad, "Dolor toracico atipico", null, h.Medico);

    private static bool Participa(H h, Guid ep, Guid profesional) =>
        h.Leer(db => db.EpisodioParticipantes.Any(p => p.EpisodioId == ep && p.ProfesionalId == profesional && p.Rol == ParticipanteRol.MedicoInterconsultor && p.Hasta == null));

    [Theory]
    [InlineData(InterconsultaPrioridad.Normal, 24)]
    [InlineData(InterconsultaPrioridad.Prioritaria, 6)]
    [InlineData(InterconsultaPrioridad.Urgente, 1)]
    public async Task El_plazo_sale_de_la_politica_segun_la_prioridad(InterconsultaPrioridad prioridad, int horas)
    {
        var (h, _, i, _) = await PedidaAsync(prioridad);
        Assert.Equal((InterconsultaEstado.Solicitada, h.K.Clock.GetUtcNow().AddHours(horas)), (i.Estado, i.VenceEn));
    }

    [Fact]
    public async Task Se_acepta_se_responde_con_una_historia_del_episodio_y_se_cierra()
    {
        var (h, ep, i, car) = await PedidaAsync();
        var deAntes = h.Historia(ep);
        h.Avanzar(TimeSpan.FromMinutes(1));
        Assert.Equal(1, (await h.Servicio.GetAsync(ep, H.Todo))!.InterconsultasAbiertas);
        Assert.Contains("Acepta", await ErrorAsync(() => h.Interconsultas.ResponderAsync(new(i.Id, deAntes, null, "Ok"), H.Todo)));

        i = await h.Interconsultas.AceptarAsync(i.Id, car, H.Todo);
        Assert.Equal((InterconsultaEstado.Aceptada, "CARDIOLOGO"), (i.Estado, i.InterconsultorNombre));
        Assert.True(Participa(h, ep, car));

        var otra = await h.IngresadoAsync("6002", "102A");
        Assert.Contains("Elige la historia", await ErrorAsync(() => h.Interconsultas.ResponderAsync(new(i.Id, null, null, "Sin soporte"), H.Todo)));
        foreach (var hc in new[] { h.Historia(otra), h.Historia(ep, cerrada: false) })
            Assert.Contains("debe ser de este episodio", await ErrorAsync(() => h.Interconsultas.ResponderAsync(new(i.Id, hc, null, "Respuesta"), H.Todo)));
        var buena = h.Historia(ep);
        Assert.Contains(await h.Interconsultas.ListarRespuestasAsync(i.Id, H.Todo), r => r.Id == buena && !r.EsDocumento);
        i = await h.Interconsultas.ResponderAsync(new(i.Id, buena, null, "Sin isquemia"), H.Todo);

        Assert.Equal((InterconsultaEstado.Respondida, "Sin isquemia"), (i.Estado, i.RespuestaResumen));
        Assert.StartsWith("Historia", i.RespuestaDocumento);
        Assert.False(Participa(h, ep, car));
        i = await h.Interconsultas.CerrarAsync(i.Id, null, H.Todo);
        Assert.Equal(InterconsultaEstado.Cerrada, i.Estado);
        Assert.Contains("no puede pasar", await ErrorAsync(() => h.Interconsultas.CancelarAsync(i.Id, "Ya no hace falta", H.Todo)));
        Assert.Equal(4, h.K.Auditorias("hospitalizacion.interconsulta", i.Id));
    }

    [Fact]
    public async Task Una_historia_anterior_a_la_interconsulta_no_la_responde()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("6001", "101A");
        var vieja = h.Historia(ep);
        h.Avanzar(TimeSpan.FromHours(1));
        var i = await h.Interconsultas.SolicitarAsync(Cmd(h, ep), H.Todo);
        await h.Interconsultas.AceptarAsync(i.Id, h.Medico, H.Todo);

        Assert.Contains("posterior", await ErrorAsync(() => h.Interconsultas.ResponderAsync(new(i.Id, vieja, null, "Respuesta"), H.Todo)));
        Assert.Empty(await h.Interconsultas.ListarRespuestasAsync(i.Id, H.Todo));
    }

    [Fact]
    public async Task Tambien_se_responde_con_una_evolucion_o_con_texto_si_la_sede_lo_permite()
    {
        var (h, ep, i, car) = await PedidaAsync(politica: p => p.InterconsultaPermiteRespuestaTexto = true);
        await h.Interconsultas.AceptarAsync(i.Id, car, H.Todo);
        var consentimiento = h.Historia(ep, "CONSENTIMIENTO");
        Assert.Contains("debe ser de este episodio", await ErrorAsync(() => h.Interconsultas.ResponderAsync(new(i.Id, null, consentimiento, "x"), H.Todo)));
        var evolucion = h.Historia(ep, "EVOLUCION");
        Assert.Contains("no con las dos", await ErrorAsync(() => h.Interconsultas.ResponderAsync(new(i.Id, evolucion, evolucion, "x"), H.Todo)));
        Assert.StartsWith("Evolucion", (await h.Interconsultas.ResponderAsync(new(i.Id, null, evolucion, "Sin isquemia"), H.Todo)).RespuestaDocumento);

        var dos = await h.Interconsultas.SolicitarAsync(Cmd(h, ep), H.Todo);
        await h.Interconsultas.AceptarAsync(dos.Id, car, H.Todo);
        Assert.Null((await h.Interconsultas.ResponderAsync(new(dos.Id, null, null, "Por telefono"), H.Todo)).RespuestaDocumento);
    }

    [Fact]
    public async Task Con_otra_aceptada_el_interconsultor_sigue_participando()
    {
        var (h, ep, i, car) = await PedidaAsync(politica: p => p.InterconsultaPermiteRespuestaTexto = true);
        var dos = await h.Interconsultas.SolicitarAsync(Cmd(h, ep), H.Todo);
        await h.Interconsultas.AceptarAsync(i.Id, car, H.Todo);
        await h.Interconsultas.AceptarAsync(dos.Id, car, H.Todo);

        await h.Interconsultas.ResponderAsync(new(i.Id, null, null, "Lista"), H.Todo);
        Assert.True(Participa(h, ep, car));
        await h.Interconsultas.CancelarAsync(dos.Id, "Ya no hace falta", H.Todo);
        Assert.False(Participa(h, ep, car));
    }

    [Fact]
    public async Task La_bandeja_muestra_las_sin_aceptar_y_las_propias()
    {
        var (h, ep, i, car) = await PedidaAsync();
        var urgente = await h.Interconsultas.SolicitarAsync(Cmd(h, ep, InterconsultaPrioridad.Urgente), H.Todo);
        await h.Interconsultas.AceptarAsync(i.Id, h.Medico, H.Todo);

        Assert.Equal([urgente.Id], (await h.Interconsultas.ListarBandejaAsync(h.Suc.Id, car, H.Todo)).Select(x => x.Id));
        Assert.Equal([urgente.Id, i.Id], (await h.Interconsultas.ListarBandejaAsync(h.Suc.Id, h.Medico, H.Todo)).Select(x => x.Id));
        await h.Interconsultas.RechazarAsync(urgente.Id, "No es de mi especialidad", H.Todo);
        Assert.Equal([i.Id], (await h.Interconsultas.ListarBandejaAsync(h.Suc.Id, null, H.Todo)).Select(x => x.Id));
        Assert.Contains(HospitalizacionPermisos.PermResponderInterconsulta,
            await ErrorAsync(() => h.Interconsultas.ListarBandejaAsync(h.Suc.Id, null, H.Todo with { ResponderInterconsulta = false })));
    }

    [Fact]
    public async Task Antes_de_recibir_al_paciente_no_se_pide()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("6001", "101A", recibido: false);

        Assert.Contains("no ha recibido", await ErrorAsync(() => h.Interconsultas.SolicitarAsync(Cmd(h, ep), H.Todo)));
    }

    [Fact]
    public void Solo_pasa_por_los_estados_permitidos()
    {
        Assert.Null(InterconsultaTransicionValidator.Validar(InterconsultaEstado.Respondida, InterconsultaEstado.Cerrada));
        Assert.NotNull(InterconsultaTransicionValidator.Validar(InterconsultaEstado.Aceptada, InterconsultaEstado.Rechazada));
        Assert.NotNull(InterconsultaTransicionValidator.Validar(InterconsultaEstado.Cerrada, InterconsultaEstado.Solicitada));
        Assert.True(InterconsultaTransicionValidator.EsperaRespuesta(InterconsultaEstado.Aceptada));
        Assert.False(InterconsultaTransicionValidator.EsperaRespuesta(InterconsultaEstado.Respondida));
    }
}
