using Visal.Application.Tenancy;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>IMP-79: Dias Estancia = Egreso PAD - Ingreso PAD + 1; sin egreso cuenta hasta hoy (hora Colombia).</summary>
public class DiasEstanciaTests
{
    [Fact]
    public void Cuenta_ambos_dias()
    {
        Assert.Equal(3, PacienteService.CalcularDiasEstancia(new DateOnly(2026, 9, 3), new DateOnly(2026, 9, 5)));
        Assert.Equal(1, PacienteService.CalcularDiasEstancia(new DateOnly(2026, 9, 3), new DateOnly(2026, 9, 3)));
    }

    [Fact]
    public void Sin_egreso_cuenta_hasta_hoy_en_hora_colombia()
    {
        // 2026-12-02 03:00 UTC = 2026-12-01 22:00 en Bogota -> hoy es 01/12.
        var utc = new DateTime(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc);
        Assert.Equal(90, PacienteService.CalcularDiasEstancia(new DateOnly(2026, 9, 3), null, utc));
    }

    [Fact]
    public void Sin_ingreso_o_egreso_anterior_devuelve_null()
    {
        Assert.Null(PacienteService.CalcularDiasEstancia(null, new DateOnly(2026, 9, 5)));
        Assert.Null(PacienteService.CalcularDiasEstancia(new DateOnly(2026, 9, 5), new DateOnly(2026, 9, 3)));
    }
}
