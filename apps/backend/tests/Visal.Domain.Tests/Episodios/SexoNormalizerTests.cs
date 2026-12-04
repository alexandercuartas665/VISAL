using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Domain.Tests.Episodios;

public class SexoNormalizerTests
{
    [Theory]
    [InlineData("FEMENINO", "F")]
    [InlineData(" femenino ", "F")]
    [InlineData("F", "F")]
    [InlineData("Mujer", "F")]
    [InlineData("MASCULINO", "M")]
    [InlineData("m", "M")]
    [InlineData("HOMBRE", "M")]
    [InlineData("PASTO", null)]
    [InlineData("TOLIMA", null)]
    [InlineData("0", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Normaliza_texto_libre(string? crudo, string? esperado)
    {
        Assert.Equal(esperado, SexoNormalizer.Normalizar(crudo));
    }

    [Theory]
    [InlineData(LocationSexoCohorte.F, "FEMENINO", true)]
    [InlineData(LocationSexoCohorte.F, "MASCULINO", false)]
    [InlineData(LocationSexoCohorte.M, "MASCULINO", true)]
    [InlineData(LocationSexoCohorte.M, "F", false)]
    [InlineData(LocationSexoCohorte.Mixto, "MASCULINO", true)]
    [InlineData(null, "FEMENINO", true)]
    [InlineData(LocationSexoCohorte.F, "PASTO", true)]   // desconocido no restringe
    [InlineData(LocationSexoCohorte.M, null, true)]
    public void Cohorte(LocationSexoCohorte? cohorte, string? sexo, bool esperado)
    {
        Assert.Equal(esperado, SexoNormalizer.CumpleCohorte(cohorte, sexo));
    }
}
