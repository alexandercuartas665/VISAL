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
    [InlineData(70, 85, 95)]
    [InlineData(1, 2, 100)]
    [InlineData(0.5, 50.25, 99.99)]
    public void Umbrales_de_saturacion_en_orden_son_validos(decimal amarilla, decimal roja, decimal negra)
    {
        Assert.Empty(UrgenciasPolicyValidator.Validar(new UrgenciasPolicy
        {
            SaturacionAmarillaPct = amarilla, SaturacionRojaPct = roja, SaturacionNegraPct = negra,
        }));
    }

    [Theory]
    [InlineData(0, 85, 95)]      // amarilla no positiva
    [InlineData(-5, 85, 95)]
    [InlineData(85, 85, 95)]     // amarilla = roja
    [InlineData(90, 85, 95)]     // amarilla > roja
    [InlineData(70, 95, 95)]     // roja = negra
    [InlineData(70, 96, 95)]     // roja > negra
    [InlineData(70, 85, 100.01)] // negra > 100
    [InlineData(95, 85, 70)]     // invertidos
    public void Umbrales_de_saturacion_fuera_de_orden_se_rechazan(decimal amarilla, decimal roja, decimal negra)
    {
        var e = UrgenciasPolicyValidator.Validar(new UrgenciasPolicy
        {
            SaturacionAmarillaPct = amarilla, SaturacionRojaPct = roja, SaturacionNegraPct = negra,
        });
        Assert.Contains(e, x => x.Contains("umbrales de saturacion"));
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

    // ---------- R-fix H-R-7 (Q-RF-1): tipos de profesional certificantes ----------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("[\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"7c9e6679-7425-40de-944b-e07fc1f90ae7\"]")]
    public void RF_H_R_7_certificantes_tipos_validos(string? json)
    {
        Assert.Empty(UrgenciasPolicyValidator.Validar(new UrgenciasPolicy { CertificantesTiposJson = json }));
    }

    [Theory]
    [InlineData("{\"x\":1}", "lista de tipos")]
    [InlineData("[\"no-es-un-id\"]", "lista de tipos")]
    [InlineData("[\"0f8fad5b-d9cb-469f-a165-70867728950e\",\"0f8fad5b-d9cb-469f-a165-70867728950e\"]", "repetidos")]
    public void RF_H_R_7_certificantes_tipos_invalidos(string json, string mensaje)
    {
        Assert.Contains(UrgenciasPolicyValidator.Validar(new UrgenciasPolicy { CertificantesTiposJson = json }), x => x.Contains(mensaje));
    }

    [Fact]
    public void RF_H_R_7_certificantes_tipos_maximo_20()
    {
        var json = System.Text.Json.JsonSerializer.Serialize(Enumerable.Range(0, 21).Select(_ => Guid.NewGuid()));
        Assert.Contains(UrgenciasPolicyValidator.Validar(new UrgenciasPolicy { CertificantesTiposJson = json }), x => x.Contains("maximo 20"));
    }
}
