using Visal.Application.Tenancy.Forms;
using Visal.Infrastructure.Persistence.Etl;
using Xunit;

namespace Visal.Application.Tests.Forms;

public class FormSchemaHuellaTests
{
    public static TheoryData<string> Sembrados => [SeedHospitalizacion.SchemaPlanCuidado, SeedHospitalizacion.SchemaEpicrisis];

    [Theory]
    [MemberData(nameof(Sembrados))]
    public void Guardar_en_el_disenador_sin_cambiar_nada_conserva_la_huella(string sembrado)
    {
        var guardado = FormSchema.FromJson(sembrado).ToJson();
        Assert.NotEqual(sembrado, guardado);   // el disenador escribe los valores por defecto
        Assert.Equal(FormSchemaHuella.De(sembrado), FormSchemaHuella.De(guardado));
    }

    [Fact]
    public void Cualquier_cambio_del_contenido_cambia_la_huella()
    {
        var antes = FormSchemaHuella.De(SeedHospitalizacion.SchemaEpicrisis);
        Action<FormNode>[] cambios =
        [
            s => s.Label = "Otro titulo",
            s => s.Children![0].Required = false,
            s => s.Children![0].ShowCode = false,
            s => s.Children![0].NoImprimir = true,
            s => s.Children!.Reverse(),
            s => s.Children!.RemoveAt(0),
            s => s.Children!.Add(new FormNode { Type = "paragraph", Content = "x" }),
        ];
        foreach (var cambiar in cambios)
        {
            var f = FormSchema.FromJson(SeedHospitalizacion.SchemaEpicrisis);
            cambiar(f.Children[0]);
            Assert.NotEqual(antes, FormSchemaHuella.De(f.ToJson()));
        }
    }

    [Fact]
    public void Un_campo_sin_id_da_siempre_la_misma_huella() =>
        Assert.Equal(FormSchemaHuella.De("{\"children\":[{}]}"), FormSchemaHuella.De("{\"children\":[{}]}"));

    [Fact]
    public void Dos_contenidos_ilegibles_distintos_no_comparten_huella() =>
        Assert.NotEqual(FormSchemaHuella.De("{mal"), FormSchemaHuella.De("{peor"));
}
