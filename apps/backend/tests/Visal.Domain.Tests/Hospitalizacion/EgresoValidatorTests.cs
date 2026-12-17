using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 doc 3 seccion 7, HOS-RN-04 y HOS-RN-08: alta medica y salida fisica.</summary>
public class EgresoValidatorTests
{
    private static readonly EgresoExigencias Exige = new(Epicrisis: true, CierreHc: true, Conciliacion: true);

    private static EgresoContexto Completo(EpisodioTipoEgreso tipo = EpisodioTipoEgreso.AltaMedica) => new(
        TipoEgreso: tipo, AltaMedicaRegistrada: true, TieneDiagnosticoEgreso: true, TieneMedicoAlta: true, EpicrisisCerrada: true,
        HcIngresoCerrada: true, ConciliacionConfirmada: true, ChecklistObligatorioCompleto: true,
        TieneDestino: true, TieneCausaMuerte: true, TieneCertificante: true, TieneAltaVoluntariaFirmada: true);

    private static EgresoContexto NoRetorno(EpisodioTipoEgreso tipo) =>
        new(TipoEgreso: tipo, EsNoRetorno: true, TienePermisoNoRetorno: true, TieneMotivoNoRetorno: true);

    [Theory]
    [InlineData(EpisodioTipoEgreso.AltaMedica)]
    [InlineData(EpisodioTipoEgreso.AltaVoluntaria)]
    [InlineData(EpisodioTipoEgreso.Traslado)]
    [InlineData(EpisodioTipoEgreso.Remision)]
    [InlineData(EpisodioTipoEgreso.Fallecimiento)]
    public void Con_todo_completo_pasan_el_alta_y_la_salida(EpisodioTipoEgreso tipo)
    {
        Assert.Empty(EgresoValidator.ValidarAltaMedica(Completo(tipo)));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(Completo(tipo), Exige));
    }

    [Theory]
    [InlineData(EpisodioTipoEgreso.Hospitalizacion)]
    [InlineData(EpisodioTipoEgreso.CierreContractual)]
    [InlineData(EpisodioTipoEgreso.Fuga)]
    [InlineData(EpisodioTipoEgreso.Abandono)]
    public void Tipos_que_no_llevan_alta_medica(EpisodioTipoEgreso tipo) =>
        Assert.Single(EgresoValidator.ValidarAltaMedica(Completo(tipo)));

    [Fact]
    public void Alta_exige_tipo_diagnostico_y_medico()
    {
        Assert.Single(EgresoValidator.ValidarAltaMedica(Completo() with { TipoEgreso = null }));
        Assert.Single(EgresoValidator.ValidarAltaMedica(Completo() with { TieneDiagnosticoEgreso = false }));
        Assert.Single(EgresoValidator.ValidarAltaMedica(Completo() with { TieneMedicoAlta = false }));
        Assert.Equal(3, EgresoValidator.ValidarAltaMedica(new EgresoContexto()).Count);
    }

    [Fact]
    public void Fallecimiento_exige_causa_y_certificante()
    {
        var ctx = Completo(EpisodioTipoEgreso.Fallecimiento);
        Assert.Single(EgresoValidator.ValidarAltaMedica(ctx with { TieneCausaMuerte = false }));
        Assert.Single(EgresoValidator.ValidarAltaMedica(ctx with { TieneCertificante = false }));
        Assert.Empty(EgresoValidator.ValidarAltaMedica(Completo() with { TieneCausaMuerte = false, TieneCertificante = false }));
    }

    [Theory]
    [InlineData(EpisodioTipoEgreso.Traslado)]
    [InlineData(EpisodioTipoEgreso.Remision)]
    public void Traslado_y_remision_exigen_destino(EpisodioTipoEgreso tipo) =>
        Assert.Single(EgresoValidator.ValidarAltaMedica(Completo(tipo) with { TieneDestino = false }));

    [Fact]
    public void Alta_voluntaria_exige_documento_firmado()
    {
        var ctx = Completo(EpisodioTipoEgreso.AltaVoluntaria) with { TieneAltaVoluntariaFirmada = false };
        Assert.Single(EgresoValidator.ValidarAltaMedica(ctx));
        Assert.Single(EgresoValidator.ValidarSalidaFisica(ctx, Exige));
    }

    [Fact]
    public void Salida_exige_alta_medica() =>
        Assert.Single(EgresoValidator.ValidarSalidaFisica(Completo() with { AltaMedicaRegistrada = false }, Exige));

    [Theory]
    [InlineData(EpisodioTipoEgreso.AltaMedica, false)]
    [InlineData(EpisodioTipoEgreso.AltaVoluntaria, false)]   // HOS-PA-08: la voluntaria exige epicrisis
    [InlineData(EpisodioTipoEgreso.Traslado, false)]
    [InlineData(EpisodioTipoEgreso.Fallecimiento, true)]
    public void Solo_el_fallecimiento_sale_con_alta_y_epicrisis_pendiente(EpisodioTipoEgreso tipo, bool sale)
    {
        Assert.Equal(sale, EgresoValidator.ValidarSalidaFisica(Completo(tipo) with { EpicrisisCerrada = false }, Exige).Count == 0);
        Assert.Equal(sale, EgresoValidator.AdmiteEpicrisisPendiente(tipo));
    }

    [Fact]
    public void Las_exigencias_de_la_sede_se_pueden_apagar()
    {
        var ctx = Completo() with { EpicrisisCerrada = false, HcIngresoCerrada = false, ConciliacionConfirmada = false };
        Assert.Equal(3, EgresoValidator.ValidarSalidaFisica(ctx, Exige).Count);
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(ctx, new EgresoExigencias(false, false, false)));
    }

    [Fact]
    public void Exigencias_por_defecto_de_la_politica()
    {
        Assert.Equal(new EgresoExigencias(true, false, false), EgresoExigencias.Desde(new HospitalizacionPolicy()));
    }

    [Fact]
    public void Salida_rechaza_checklist_incompleto_hijo_abierto_y_permiso_abierto()
    {
        Assert.Single(EgresoValidator.ValidarSalidaFisica(Completo() with { ChecklistObligatorioCompleto = false }, Exige));
        Assert.Single(EgresoValidator.ValidarSalidaFisica(Completo() with { TieneHijosAbiertos = true }, Exige));
        Assert.Single(EgresoValidator.ValidarSalidaFisica(Completo() with { TienePermisoSalidaVigente = true }, Exige));
    }

    [Theory]
    [InlineData(EpisodioTipoEgreso.Fuga)]
    [InlineData(EpisodioTipoEgreso.Abandono)]
    public void Fuga_y_abandono_salen_sin_alta_epicrisis_ni_checklist(EpisodioTipoEgreso tipo)
    {
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(NoRetorno(tipo), Exige));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(NoRetorno(tipo) with { TienePermisoSalidaVigente = true }, Exige));
    }

    [Fact]
    public void Fuga_exige_permiso_motivo_y_ningun_hijo_abierto()
    {
        var ctx = NoRetorno(EpisodioTipoEgreso.Fuga);
        Assert.Single(EgresoValidator.ValidarSalidaFisica(ctx with { TienePermisoNoRetorno = false }, Exige));
        Assert.Single(EgresoValidator.ValidarSalidaFisica(ctx with { TieneMotivoNoRetorno = false }, Exige));
        Assert.Single(EgresoValidator.ValidarSalidaFisica(ctx with { TieneHijosAbiertos = true }, Exige));
    }

    [Fact]
    public void No_retorno_con_otro_tipo_de_egreso_se_rechaza() =>
        Assert.Single(EgresoValidator.ValidarSalidaFisica(Completo() with { EsNoRetorno = true }, Exige));

    [Theory]
    [InlineData(6, false)]
    [InlineData(7, true)]
    [InlineData(0, false)]
    public void Fallecimiento_tardio(int horas, bool esperado)
    {
        var real = new DateTimeOffset(2026, 12, 16, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal(esperado, HospitalizacionPlazos.FallecimientoEsTardio(real, real.AddHours(horas)));
    }
}
