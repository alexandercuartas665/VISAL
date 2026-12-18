using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 ola 6: lista de egreso congelada al alta (doc 3 seccion 10.2).</summary>
public class EgresoChecklistTests
{
    private static List<ChecklistEgresoItem> Lista() => EgresoChecklist.Congelar(
    [
        new ChecklistItem("epi", "Epicrisis", true, "EpicrisisDocumentoId"),
        new ChecklistItem("educ", "Educacion", true, "EducacionPacienteRegistrada"),
        new ChecklistItem("taxi", "Transporte", false),
        new ChecklistItem("docs", "Documentos", true, "DocumentosEntregadosJson"),
    ]);

    [Fact]
    public void Congelar_copia_los_items_sin_cumplir_y_se_lee_de_vuelta()
    {
        var json = EgresoChecklist.Escribir(Lista());
        var leida = EgresoChecklist.Leer(json);

        Assert.Equal(["epi", "educ", "taxi", "docs"], leida.Select(i => i.Clave));
        Assert.All(leida, i => Assert.False(i.Cumplido));
        Assert.Empty(EgresoChecklist.Leer("no es json"));
        Assert.Empty(EgresoChecklist.Leer(null));
    }

    [Fact]
    public void Los_automaticos_se_cumplen_con_el_hecho_y_los_manuales_con_la_marca()
    {
        var items = Lista();
        items[2] = items[2] with { Cumplido = true };

        var nada = EgresoChecklist.Evaluar(items, new EgresoHechos());
        Assert.Equal(["Epicrisis", "Educacion", "Documentos"], EgresoChecklist.Faltantes(nada));

        var todo = EgresoChecklist.Evaluar(items, new EgresoHechos(Epicrisis: true, Educacion: true, Documentos: true));
        Assert.Empty(EgresoChecklist.Faltantes(todo));
    }

    [Fact]
    public void Solo_se_marcan_a_mano_los_items_sin_registro_propio()
    {
        var items = Lista();
        Assert.False(EgresoChecklist.SeMarcaAMano(items[0]));
        Assert.True(EgresoChecklist.SeMarcaAMano(items[1]));
        Assert.True(EgresoChecklist.SeMarcaAMano(items[2]));
        Assert.False(EgresoChecklist.SeMarcaAMano(items[3]));
    }
}
