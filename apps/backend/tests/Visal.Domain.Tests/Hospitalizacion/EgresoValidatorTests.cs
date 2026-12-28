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
        TieneDestino: true, TieneCausaMuerte: true, TieneCertificante: true, TieneAltaVoluntariaFirmada: true,
        Capacidad: CapacidadDecidir.Conservada, TieneMedicoCapacidad: true, Firmante: AltaVoluntariaFirmante.Paciente);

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

    private static EgresoContexto Voluntaria() => Completo(EpisodioTipoEgreso.AltaVoluntaria);

    [Fact]
    public void D35_la_capacidad_de_decidir_y_quien_la_valoro_son_obligatorias()
    {
        Assert.Single(EgresoValidator.ValidarAltaMedica(Voluntaria() with { Capacidad = null }));
        Assert.Single(EgresoValidator.ValidarAltaMedica(Voluntaria() with { TieneMedicoCapacidad = false }));
        Assert.Empty(EgresoValidator.ValidarAltaMedica(Completo() with { Capacidad = null, Firmante = null }));   // solo alta voluntaria
    }

    [Theory]
    [InlineData(CapacidadDecidir.Conservada, AltaVoluntariaFirmante.Paciente, false, true)]
    [InlineData(CapacidadDecidir.Conservada, AltaVoluntariaFirmante.Representante, true, false)]
    [InlineData(CapacidadDecidir.NoConservada, AltaVoluntariaFirmante.Representante, true, true)]
    [InlineData(CapacidadDecidir.NoConservada, AltaVoluntariaFirmante.Representante, false, false)]
    [InlineData(CapacidadDecidir.NoConservada, AltaVoluntariaFirmante.Paciente, true, false)]
    public void D35_quien_puede_firmar_por_un_adulto(CapacidadDecidir capacidad, AltaVoluntariaFirmante firmante, bool soporte, bool valido) =>
        Assert.Equal(valido, EgresoValidator.ValidarAltaMedica(Voluntaria() with
            { Capacidad = capacidad, Firmante = firmante, TieneSoporteIncapacidad = soporte }).Count == 0);

    [Fact]
    public void D35_por_un_menor_firma_el_representante()
    {
        var menor = Voluntaria() with { EsMenor = true, TieneAcudiente = true, Capacidad = null, TieneMedicoCapacidad = false };
        Assert.Single(EgresoValidator.ValidarAltaMedica(menor));
        Assert.Empty(EgresoValidator.ValidarAltaMedica(menor with { Firmante = AltaVoluntariaFirmante.Representante }));
    }

    [Fact]
    public void D36_salud_mental_sin_capacidad_no_sale_aunque_firme_el_representante()
    {
        var ctx = Voluntaria() with { EsSaludMental = true, Capacidad = CapacidadDecidir.NoConservada, Firmante = AltaVoluntariaFirmante.Representante, TieneSoporteIncapacidad = true };
        Assert.Contains("bloqueada", Assert.Single(EgresoValidator.ValidarSalidaFisica(ctx, Exige)));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(Voluntaria() with { EsSaludMental = true }, Exige));
    }

    [Theory]
    [InlineData(EpisodioTipoEgreso.AltaMedica, false)]
    [InlineData(EpisodioTipoEgreso.Remision, false)]
    [InlineData(EpisodioTipoEgreso.Fallecimiento, true)]
    public void D29_un_menor_sale_con_acudiente_o_con_autorizacion(EpisodioTipoEgreso tipo, bool sinNadie)
    {
        var menor = Completo(tipo) with { EsMenor = true };
        Assert.Equal(sinNadie, EgresoValidator.ValidarSalidaFisica(menor, Exige).Count == 0);
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(menor with { TieneAcudiente = true }, Exige));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(menor with { TieneAutorizacionMenor = true }, Exige));
    }

    [Fact]
    public void IMP152_la_sede_puede_exigir_ademas_el_documento_firmado_del_menor()
    {
        var exige = Exige with { DocumentoMenor = true };
        var menor = Completo() with { EsMenor = true };
        Assert.Equal(2, EgresoValidator.ValidarSalidaFisica(menor, exige).Count);
        Assert.Equal(EgresoValidator.MsgDocumentoMenor, Assert.Single(EgresoValidator.ValidarSalidaFisica(menor with { TieneAutorizacionMenor = true }, exige)));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(menor with { TieneAutorizacionMenor = true, TieneDocumentoMenor = true }, exige));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(menor with { TieneAcudiente = true }, exige));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(Completo(EpisodioTipoEgreso.Fallecimiento) with { EsMenor = true }, exige));
        Assert.True(EgresoExigencias.Desde(new HospitalizacionPolicy { EgresoMenorExigeDocumento = true }).DocumentoMenor);
        Assert.False(EgresoExigencias.Desde(new HospitalizacionPolicy()).DocumentoMenor);
    }

    [Fact]
    public void D40_el_fallecimiento_registrado_tarde_exige_motivo()
    {
        var ctx = Completo(EpisodioTipoEgreso.Fallecimiento) with { FallecimientoTardio = true };
        Assert.Single(EgresoValidator.ValidarSalidaFisica(ctx, Exige));
        Assert.Empty(EgresoValidator.ValidarSalidaFisica(ctx with { TieneMotivoTardio = true }, Exige));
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
