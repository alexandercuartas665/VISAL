using Visal.SuperAdmin.Components.Urgencias;

namespace Visal.SuperAdmin.Tests;

/// <summary>Capa 8 S1-fix (menores): precarga del motivo en la reevaluacion y contador del NN al tope.</summary>
public sealed class UrgenciasUiS1FixTests
{
    private const string Campo = "motivo_consulta";

    [Fact]
    public void Reevaluacion_precarga_el_motivo_del_triaje_vigente_y_si_no_el_de_la_llegada()
    {
        Assert.Equal("Dolor toracico", UrgenciasUi.MotivoParaTriaje("{\"motivo_consulta\":\"Dolor toracico\",\"fc\":\"110\"}", "Dolor", Campo));
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje("{\"fc\":\"110\"}", "Dolor", Campo));          // el vigente no lo trae
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje("{\"motivo_consulta\":\"  \"}", "Dolor", Campo));
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje("no es json", "Dolor", Campo));
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje(null, "Dolor", Campo));                      // triaje inicial
        Assert.Null(UrgenciasUi.MotivoParaTriaje(null, " ", Campo));
    }

    [Fact]
    public void Contador_del_NN_cambia_de_color_y_avisa_al_tope()
    {
        var tope = new string('x', UrgenciasUi.NnDescripcionMax);
        Assert.Equal("text-muted", UrgenciasUi.ClaseContadorNn("abc"));
        Assert.Equal("text-muted", UrgenciasUi.ClaseContadorNn(null));
        Assert.Contains("text-warning", UrgenciasUi.ClaseContadorNn(tope));
        Assert.StartsWith("3 / 76 - Maximo", UrgenciasUi.ContadorNn("abc"));
        Assert.StartsWith("76 / 76 - Se alcanzo el maximo.", UrgenciasUi.ContadorNn(tope));
    }
}
