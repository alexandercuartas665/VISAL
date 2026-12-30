using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// IMP-159 (USUARIO 2026-12-30): el motivo de consulta de un episodio con violencia o conducta suicida solo viaja a quien
/// tiene ver_casos_sensibles o atiende (triaje o atencion). Ficha, Lista, historial y resumen de la reconsulta.
/// </summary>
public sealed class MotivoReservadoTests
{
    private const string Motivo = "Texto que revela el caso";

    private static readonly UrgenciasPermisos SoloVer = new(false, false, false, false, Ver: true);
    private static readonly UrgenciasPermisos Admite = SoloVer with { Admitir = true };

    public static TheoryData<string, bool> Permisos => new()
    {
        { "ver", false }, { "admitir", false }, { "sensibles", true }, { "triaje", true }, { "atender", true },
    };

    private static UrgenciasPermisos De(string clave) => clave switch
    {
        "admitir" => Admite,
        "sensibles" => SoloVer with { VerCasosSensibles = true },
        "triaje" => SoloVer with { Triaje = true },
        "atender" => SoloVer with { Atender = true },
        _ => SoloVer,
    };

    private static async Task<(Kit K, Sucursal Suc, Guid Unidad, Guid Ep)> MontarAsync(bool violencia, bool suicida)
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s);
        var d = await k.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, s.Id, u, k.Paciente().Id, false, null, Motivo,
            MecanismoLlegada.Espontaneo, null, "MARIA PEREZ", "Hija", "3001234567", false, false, null,
            SospechaViolencia: violencia, ConductaSuicida: suicida, PermisoCasosSensibles: true));
        return (k, s, u, d.Episodio.Id);
    }

    private static async Task<UrgenciasEpisodioDto> EnListaAsync(Kit k, Sucursal s, UrgenciasPermisos? p) =>
        Assert.Single((await k.Urgencias.ListarAsync(new UrgenciasFiltro(s.Id, null, null, null, null, null, null, null, false, 1, 50), p)).Items);

    private static void Comprobar(UrgenciasEpisodioDto d, bool ve)
    {
        Assert.Equal(ve ? Motivo : null, d.Ingreso.MotivoConsulta);
        Assert.Equal(ve ? Motivo : null, d.Episodio.MotivoConsulta);
        Assert.Equal(!ve, d.Ingreso.MotivoReservado);
    }

    [Theory]
    [MemberData(nameof(Permisos))]
    public async Task Caso_sensible_el_motivo_solo_viaja_a_quien_atiende_o_tiene_el_permiso(string clave, bool ve)
    {
        foreach (var (violencia, suicida) in new[] { (true, false), (false, true) })
        {
            var (k, s, _, ep) = await MontarAsync(violencia, suicida);
            var p = De(clave);
            Assert.Equal(ve, p.VerMotivoReservado);
            Comprobar((await k.Urgencias.GetAsync(ep, p))!, ve);
            Comprobar(await EnListaAsync(k, s, p), ve);
            Assert.Equal(ve ? Motivo : EpisodioService.MotivoReservado,
                (await k.Episodios.GetTimelineAsync(ep, p.VerMotivoReservado)).Single(t => t.Titulo.StartsWith("Inicio del episodio", StringComparison.Ordinal)).Detalle);
        }
    }

    [Fact]
    public async Task Sin_permisos_en_la_llamada_el_motivo_sensible_no_viaja()
    {
        var (k, s, _, ep) = await MontarAsync(true, false);
        Comprobar((await k.Urgencias.GetAsync(ep))!, false);
        Comprobar(await EnListaAsync(k, s, null), false);
        Assert.DoesNotContain(await k.Episodios.GetTimelineAsync(ep), t => t.Detalle == Motivo);
    }

    [Fact]
    public async Task Sin_marcas_el_motivo_se_ve_como_siempre()
    {
        var (k, s, _, ep) = await MontarAsync(false, false);
        Comprobar((await k.Urgencias.GetAsync(ep, SoloVer))!, true);
        Comprobar(await EnListaAsync(k, s, SoloVer), true);
        Assert.Contains(await k.Episodios.GetTimelineAsync(ep), t => t.Detalle == Motivo);
    }

    [Fact]
    public async Task Corregir_datos_sin_ver_el_motivo_no_lo_borra()
    {
        var (k, _, _, ep) = await MontarAsync(true, false);
        var i = (await k.Urgencias.GetAsync(ep, Admite))!.Ingreso;
        await k.Urgencias.ActualizarDatosIngresoAsync(new DatosIngresoCmd(ep, i.MotivoConsulta, i.MecanismoLlegada, null, null, null, null,
            "OTRO ACOMPANANTE", "Hermano", "3009999999", false, false, null, null, "Corrige el acompanante"));
        Assert.Equal(Motivo, k.Episodio(ep).MotivoConsulta);
        Assert.Equal("OTRO ACOMPANANTE", (await k.Urgencias.GetAsync(ep, Admite))!.Ingreso.AcompananteNombre);
    }

    [Theory]
    [MemberData(nameof(Permisos))]
    public async Task Reconsulta_el_resumen_del_anterior_tambien_reserva_el_motivo(string clave, bool ve)
    {
        var (k, s, u, primero) = await MontarAsync(false, true);
        var medico = k.Profesional("MEDICO URGENCIAS").Id;
        await k.TriarAsync(primero, k.Protocolo(s.Id), k.Profesional("ENFERMERA").Id);
        await k.Urgencias.IniciarAtencionAsync(primero, medico, true);
        await k.Urgencias.RegistrarEvaluacionPsiquiatricaAsync(primero, null, "Valorado por psiquiatria", true, true);
        await k.Urgencias.CerrarAsync(new(primero, EpisodioTipoEgreso.AltaMedica, null, null, null, false, null, null), true, false, false);
        k.Clock.Now = Kit.Ahora.AddHours(30);
        var segundo = (await k.LlegadaAsync(s.Id, u, k.Episodio(primero).PacienteId)).Episodio.Id;

        var d = (await k.Urgencias.GetAsync(segundo, De(clave)))!;
        Assert.Equal(ve ? Motivo : null, d.ReconsultaDe!.Resumen!.MotivoConsulta);
        Assert.Equal(!ve, d.ReconsultaDe.Resumen.MotivoReservado);
        Assert.Equal("Dolor toracico", d.Ingreso.MotivoConsulta);   // el episodio nuevo no esta marcado
    }
}
