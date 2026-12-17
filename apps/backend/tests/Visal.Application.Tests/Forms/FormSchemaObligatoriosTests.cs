using Visal.Application.Tenancy.Forms;
using Xunit;

namespace Visal.Application.Tests.Forms;

public class FormSchemaObligatoriosTests
{
    private const string Schema = """
        {"children":[{"id":"t1","name":"dx","type":"field","label":"Diagnosticos","fieldType":"table","isTable":true,"required":true,
          "columns":[{"id":"c1","name":"d","label":"D","fieldType":"text"}]}]}
        """;

    [Theory]
    [InlineData("{}", true)]
    [InlineData("""{"tbl:t1:0:c1":"Dolor"}""", false)]                        // primera fila del visor: sin marcador _rows
    [InlineData("""{"tbl:t1:0:c1":"  "}""", true)]
    [InlineData("""{"tbl:t1:_rows":"2"}""", true)]
    [InlineData("""{"tbl:t1:_rows":"2","tbl:t1:1:c1":"Dolor"}""", false)]
    [InlineData("""{"tbl:t10:0:c1":"Dolor"}""", true)]                       // otra tabla
    public void Tabla_obligatoria(string valores, bool falta) =>
        Assert.Equal(falta ? 1 : 0, FormSchemaObligatorios.Faltantes(Schema, valores).Count);
}
