using Visal.Application.Tenancy;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>IMP-145: cantidad por servicio en el registro-paquete de la orden.</summary>
public class PaqueteOrdenTextoTests
{
    [Fact]
    public void Con_y_sin_cantidad()
    {
        var texto = PaqueteOrdenTexto.Incluye([("FISIOTERAPIA", 12), ("ENFERMERIA", null), ("MEDICINA GENERAL", 1)]);
        Assert.Equal("Incluye: FISIOTERAPIA (12), ENFERMERIA, MEDICINA GENERAL (1)", texto);
    }

    [Fact]
    public void Sin_cantidades_queda_igual_que_antes()
        => Assert.Equal("Incluye: A, B", PaqueteOrdenTexto.Incluye([("A", null), ("B", null)]));
}
