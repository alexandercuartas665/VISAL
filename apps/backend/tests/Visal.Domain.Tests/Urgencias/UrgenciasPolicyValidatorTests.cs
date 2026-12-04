using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;

namespace Visal.Domain.Tests.Urgencias;

/// <summary>Capa 8 Ola 1 (doc 3 seccion 9): combinaciones prohibidas de la politica y KpiUmbralesJson.</summary>
public sealed class UrgenciasPolicyValidatorTests
{
    [Fact]
    public void Defaults_son_validos()
    {
        Assert.Empty(UrgenciasPolicyValidator.Validar(new UrgenciasPolicy()));
    }

    [Fact]
    public void Permitir_no_aprobado_con_produccion_se_rechaza()
    {
        var e = UrgenciasPolicyValidator.Validar(new UrgenciasPolicy
        {
            Estado = ProtocoloEstado.Aprobado, HabilitadoProduccion = true, PermitirProtocoloNoAprobado = true,
        });
        Assert.Contains(e, x => x.Contains("no aprobados"));
    }

    [Theory]
    [InlineData(ProtocoloEstado.Borrador, false)]
    [InlineData(ProtocoloEstado.Aprobado, true)]
    [InlineData(ProtocoloEstado.Activo, true)]
    public void Produccion_exige_politica_aprobada(ProtocoloEstado estado, bool valida)
    {
        var e = UrgenciasPolicyValidator.Validar(new UrgenciasPolicy { Estado = estado, HabilitadoProduccion = true });
        Assert.Equal(valida, e.Count == 0);
    }

    [Fact]
    public void Permitir_no_aprobado_sin_produccion_es_valido_en_dev()
    {
        Assert.Empty(UrgenciasPolicyValidator.Validar(new UrgenciasPolicy { PermitirProtocoloNoAprobado = true }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("""{"llegadaTriajeP75Min":{"objetivo":10,"alerta":15},"azulPrimeraDescargaMin":{"objetivo":2,"alerta":4.5}}""")]
    public void Kpi_umbrales_validos(string json)
    {
        Assert.Empty(UrgenciasPolicyValidator.Validar(new UrgenciasPolicy { KpiUmbralesJson = json }));
    }

    [Theory]
    [InlineData("{ roto", "JSON valido")]
    [InlineData("[]", "deben ser un objeto")]
    [InlineData("""{"x":5}""", "\"x\"")]
    [InlineData("""{"x":{"objetivo":10}}""", "\"x\"")]
    [InlineData("""{"x":{"objetivo":"10","alerta":15}}""", "\"x\"")]
    public void Kpi_umbrales_invalidos(string json, string mensaje)
    {
        var e = UrgenciasPolicyValidator.Validar(new UrgenciasPolicy { KpiUmbralesJson = json });
        Assert.Contains(e, x => x.Contains(mensaje));
    }
}
