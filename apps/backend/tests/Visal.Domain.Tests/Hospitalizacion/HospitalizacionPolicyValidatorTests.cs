using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 doc 3 seccion 10: combinaciones de la politica de hospitalizacion.</summary>
public class HospitalizacionPolicyValidatorTests
{
    private static IReadOnlyList<string> Validar(HospitalizacionPolicy p, bool checklist = true, bool formatos = true, bool rol = true) =>
        HospitalizacionPolicyValidator.Validar(p, checklist, formatos, rol);

    [Fact]
    public void La_politica_por_defecto_es_valida_y_nace_apagada()
    {
        var p = new HospitalizacionPolicy();
        Assert.Empty(Validar(p, checklist: false, formatos: false));
        Assert.False(p.HabilitadoProduccion);
        Assert.Equal(ProtocoloEstado.Borrador, p.Estado);
    }

    [Theory]
    [InlineData(ProtocoloEstado.Borrador, false)]
    [InlineData(ProtocoloEstado.Aprobado, true)]
    [InlineData(ProtocoloEstado.Activo, true)]
    [InlineData(ProtocoloEstado.Retirado, false)]
    public void Habilitar_la_sede_exige_politica_aprobada(ProtocoloEstado estado, bool valida) =>
        Assert.Equal(valida, Validar(new HospitalizacionPolicy { HabilitadoProduccion = true, Estado = estado }).Count == 0);

    [Fact]
    public void Habilitar_la_sede_exige_lista_de_egreso_y_formatos_aprobados()
    {
        var p = new HospitalizacionPolicy { HabilitadoProduccion = true, Estado = ProtocoloEstado.Aprobado };
        Assert.Single(Validar(p, checklist: false));
        Assert.Single(Validar(p, formatos: false));
    }

    [Fact]
    public void El_rol_de_escalamiento_debe_existir()
    {
        Assert.Single(Validar(new HospitalizacionPolicy { EscalarAlertaARolId = Guid.NewGuid() }, rol: false));
        Assert.Empty(Validar(new HospitalizacionPolicy(), rol: false));
    }

    [Fact]
    public void Plazos_en_cero_o_invertidos_se_rechazan()
    {
        Assert.Single(Validar(new HospitalizacionPolicy { WorkerIntervaloSeg = 0 }));
        Assert.Single(Validar(new HospitalizacionPolicy { PermisoSalidaMaxHoras = -1 }));
        Assert.Single(Validar(new HospitalizacionPolicy { MaxContingenciaPorUnidad = -1 }));
        Assert.Empty(Validar(new HospitalizacionPolicy { MaxContingenciaPorUnidad = 0 }));
        Assert.Single(Validar(new HospitalizacionPolicy { EstanciaCriticaDias = 5 }));
        Assert.Single(Validar(new HospitalizacionPolicy { LimpiezaAlertaMin = 30 }));
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("{\"limpiezaP75Min\":{\"objetivo\":60,\"alerta\":120}}", true)]
    [InlineData("{\"ocupacionP75Pct\":{\"objetivoMin\":75,\"objetivoMax\":90,\"alertaMax\":95,\"alertaMin\":50}}", true)]
    [InlineData("{\"x\":{\"objetivo\":60}}", false)]
    [InlineData("{\"x\":{\"objetivo\":\"60\",\"alerta\":120}}", false)]
    [InlineData("{\"x\":5}", false)]
    [InlineData("[]", false)]
    [InlineData("roto", false)]
    [InlineData("", false)]
    public void Umbrales_de_indicadores(string json, bool valido) =>
        Assert.Equal(valido, HospitalizacionPolicyValidator.ValidarKpiUmbrales(json).Count == 0);

    [Theory]
    [InlineData("[{\"nombre\":\"Dia\",\"inicio\":\"07:00\"},{\"nombre\":\"Noche\",\"inicio\":\"19:00\"}]", true)]
    [InlineData("[]", false)]
    [InlineData("[{\"nombre\":\"Dia\",\"inicio\":\"25:00\"}]", false)]
    [InlineData("[{\"nombre\":\"\",\"inicio\":\"07:00\"}]", false)]
    [InlineData("[{\"inicio\":\"07:00\"}]", false)]
    [InlineData("[{\"nombre\":\"Dia\",\"inicio\":\"07:00\"},{\"nombre\":\"dia\",\"inicio\":\"19:00\"}]", false)]
    [InlineData("[{\"nombre\":\"Dia\",\"inicio\":\"07:00\"},{\"nombre\":\"Noche\",\"inicio\":\"07:00\"}]", false)]
    [InlineData("{}", false)]
    public void Turnos(string json, bool valido) =>
        Assert.Equal(valido, HospitalizacionPolicyValidator.ValidarTurnos(json).Count == 0);

    [Theory]
    [InlineData("{\"Normal\":24,\"Prioritaria\":6,\"Urgente\":1}", 0)]
    [InlineData("{\"Normal\":24,\"Prioritaria\":6}", 1)]
    [InlineData("{\"Normal\":24,\"Prioritaria\":0,\"Urgente\":\"1\"}", 2)]
    [InlineData("[]", 1)]
    public void Objetivos_de_interconsulta(string json, int errores) =>
        Assert.Equal(errores, HospitalizacionPolicyValidator.ValidarObjetivosInterconsulta(json).Count);

    [Theory]
    [InlineData("[\"Mejorado\"]", true)]
    [InlineData("[]", false)]
    [InlineData("[\"\"]", false)]
    [InlineData("[1]", false)]
    public void Condiciones_de_egreso(string json, bool valido) =>
        Assert.Equal(valido, HospitalizacionPolicyValidator.ValidarCondicionesEgreso(json).Count == 0);
}
