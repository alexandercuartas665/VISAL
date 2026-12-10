using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Forms;
using Visal.SuperAdmin.Components.Forms;
using Xunit;

namespace Visal.SuperAdmin.Tests;

/// <summary>IMP-115: campos bloqueados que siempre toman el valor de la ficha de admision.</summary>
public sealed class PacientePrefillBloqueadoTests
{
    private static PacienteAsignacionDto Paciente(string? sexo) =>
        new(Guid.NewGuid(), "1", "CC", "PRUEBA", null, null, Array.Empty<ContratoMiniDto>(), Sexo: sexo);

    // El sexo va dentro de una seccion, como en las notas reales.
    private static FormSchema Esquema(bool bloqueado) => FormSchema.FromJson(
        "{\"children\":[{\"id\":\"s\",\"type\":\"section\",\"children\":[{\"id\":\"f\",\"type\":\"field\",\"fieldType\":\"select\",\"name\":\"sexo\",\"bloqueadoConPrefill\":"
        + (bloqueado ? "true" : "false") + "}]}]}");

    private static readonly PrefillRouteSet Rutas = PrefillRouteSet.FromJson(
        "{\"routes\":[{\"id\":\"r\",\"name\":\"Paciente\",\"sourceModule\":\"paciente\",\"mappings\":["
        + "{\"source\":\"sexo\",\"target\":\"sexo\"},{\"source\":\"nombreCompleto\",\"target\":\"nombre\"}]}]}");

    private static Dictionary<string, string?> Refrescar(string? ficha, bool bloqueado, string? nota)
    {
        var v = new Dictionary<string, string?> { ["nombre"] = "ESCRITO A MANO" };
        if (nota is not null) { v["sexo"] = nota; }
        PacientePrefillHelper.RefrescarBloqueados(v, Paciente(ficha), Esquema(bloqueado), Rutas);
        return v;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("MASCULINO")]
    public void Bloqueado_toma_el_sexo_de_la_ficha(string? nota)
    {
        var v = Refrescar("FEMENINO", true, nota);
        Assert.Equal("FEMENINO", v["sexo"]);
        Assert.Equal("ESCRITO A MANO", v["nombre"]); // los demas campos no se tocan
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void Ficha_sin_sexo_no_borra_lo_escrito(string? ficha) =>
        Assert.Equal("MASCULINO", Refrescar(ficha, true, "MASCULINO")["sexo"]);

    [Fact]
    public void Sin_la_marca_no_cambia_nada()
    {
        Assert.Equal("MASCULINO", Refrescar("FEMENINO", false, "MASCULINO")["sexo"]);
        Assert.False(Refrescar("FEMENINO", false, null).ContainsKey("sexo"));
    }

    [Fact]
    public void Formato_viejo_sin_la_propiedad_queda_sin_bloqueo() =>
        Assert.False(FormSchema.FromJson("{\"children\":[{\"id\":\"f\",\"type\":\"field\",\"name\":\"sexo\"}]}").Children[0].BloqueadoConPrefill);
}
