using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Tests.Imp139;

/// <summary>IMP-139: cuentas e2e solo en la base de urgencias o en las bases de VISAL_E2E_BASES.</summary>
public class Imp139E2EBasesTests
{
    [Theory]
    [InlineData("visal_urg_dev", null, true)]
    [InlineData("visal_dev", null, false)]
    [InlineData("visal_dev", "visal_dev", true)]
    [InlineData("visal_dev", " otra , visal_dev ", true)]
    [InlineData("visal_prod", "visal_dev", false)]
    [InlineData("Visal_Dev", "visal_dev", false)]
    [InlineData(null, "visal_dev", false)]
    public void Solo_la_base_de_urgencias_o_las_listadas(string? baseDatos, string? extra, bool esperado)
        => Assert.Equal(esperado, DatabaseSeeder.EsBaseE2E(baseDatos, extra));
}
