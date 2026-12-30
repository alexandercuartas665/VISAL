using System.Security.Claims;
using Visal.Application.Episodios;
using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Xunit;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>
/// IMP-159 (USUARIO 2026-12-30): el motivo de la hospitalizacion que viene de un caso sensible de urgencias solo viaja a quien
/// tiene hospitalizacion.ver_casos_sensibles o atiende. Cola, episodio, lista, episodios sin solicitud e historial.
/// </summary>
public sealed class HospitalizacionMotivoReservadoTests
{
    // Identifica al paciente y opera camas, pero no atiende.
    private static readonly HospitalizacionPermisos SoloCamas = new(false, false, false, Ver: true, VerNombre: true, AsignarCama: true, Ingresar: true, Solicitar: true);

    [Theory]
    [InlineData("hospitalizacion,historias,hospitalizacion.ingresar,hospitalizacion.asignar_cama,hospitalizacion.solicitar", false)]
    [InlineData("hospitalizacion,urgencias.ver_casos_sensibles", false)]
    [InlineData("hospitalizacion,hospitalizacion.ver_casos_sensibles", true)]
    [InlineData("hospitalizacion,hospitalizacion.plan_cuidado", true)]
    [InlineData("hospitalizacion,hospitalizacion.interconsulta", true)]
    [InlineData("hospitalizacion,hospitalizacion.interconsulta.responder", true)]
    [InlineData("hospitalizacion,hospitalizacion.alta_medica", true)]
    [InlineData("hospitalizacion,urgencias.atender", true)]
    public void Quien_ve_el_motivo_segun_sus_permisos(string perms, bool ve) =>
        Assert.Equal(ve, HospitalizacionPermisos.Desde(new ClaimsPrincipal(new ClaimsIdentity([new Claim("perms", perms)], "prueba"))).VerMotivoReservado);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task El_motivo_que_viene_de_un_caso_sensible_se_reserva_en_todas_las_lecturas(bool violencia, bool suicida)
    {
        var h = await H.CrearAsync();
        var (origen, _, s) = await h.DesdeUrgenciasAsync();
        h.Editar(db =>
        {
            var i = db.UrgenciasIngresos.Single(x => x.EpisodioId == origen);
            (i.SospechaViolencia, i.ConductaSuicida) = (violencia, suicida);
        });
        var sensible = violencia || suicida;

        foreach (var (p, ve) in new[] { (SoloCamas, !sensible), (SoloCamas with { VerCasosSensibles = true }, true), (SoloCamas with { PlanCuidado = true }, true) })
        {
            var esperado = ve ? "Neumonia" : null;
            Assert.Equal(esperado, Assert.Single(await h.Solicitudes.ListarColaAsync(h.Suc.Id, h.Unidad, false, p)).MotivoIngreso);
            Assert.Equal(esperado, (await h.Servicio.GetAsync(s.EpisodioId, p))!.Episodio.MotivoConsulta);
            Assert.Equal(ve ? "Neumonia" : EpisodioService.MotivoReservado, (await h.K.Episodios.GetTimelineAsync(s.EpisodioId, p.VerMotivoReservado))
                .Single(t => t.Titulo.StartsWith("Inicio del episodio", StringComparison.Ordinal)).Detalle);
        }

        // Episodio de hospitalizacion sin solicitud: su motivo se copia al crearla.
        h.Editar(db => db.SolicitudesIngreso.RemoveRange(db.SolicitudesIngreso));
        Assert.Equal(sensible ? null : "Neumonia", Assert.Single(await h.Solicitudes.ListarHuerfanosAsync(new HuerfanosFiltro(h.Suc.Id), SoloCamas)).MotivoConsulta);
        Assert.Equal("Neumonia", Assert.Single(await h.Solicitudes.ListarHuerfanosAsync(new HuerfanosFiltro(h.Suc.Id), H.Todo)).MotivoConsulta);
        Assert.Equal("Neumonia", h.K.Episodio(s.EpisodioId).MotivoConsulta);   // lo guardado no cambia
    }

    [Fact]
    public async Task Una_hospitalizacion_programada_no_se_reserva()
    {
        var h = await H.CrearAsync();
        var s = await h.PedirAsync("3001");
        Assert.Equal("Neumonia", Assert.Single(await h.Solicitudes.ListarColaAsync(h.Suc.Id, h.Unidad, false, SoloCamas)).MotivoIngreso);
        Assert.Equal("Neumonia", (await h.Servicio.GetAsync(s.EpisodioId, SoloCamas))!.Episodio.MotivoConsulta);
    }
}
