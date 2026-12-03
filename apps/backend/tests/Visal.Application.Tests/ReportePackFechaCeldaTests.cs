using ClosedXML.Excel;
using Visal.Application.Tenancy.Reportes;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-82: al exportar a Excel, las fechas con hora (timestamptz) se escriben en hora Colombia
/// (-05), igual que las columnas derivadas (hora 24H / minutos / mes).
/// </summary>
public sealed class ReportePackFechaCeldaTests
{
    [Fact]
    public void DateTime_utc_se_escribe_en_hora_colombia()
    {
        var c = ReportePackService.ToCell(new DateTime(2026, 11, 20, 15, 0, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 11, 20, 10, 0, 0), c.GetDateTime());
    }

    [Fact]
    public void Despues_de_las_7_pm_no_cae_al_dia_siguiente()
    {
        // 20/11 20:30 en Colombia = 21/11 01:30 UTC.
        var c = ReportePackService.ToCell(new DateTime(2026, 11, 21, 1, 30, 0, DateTimeKind.Utc));
        Assert.Equal(new DateTime(2026, 11, 20, 20, 30, 0), c.GetDateTime());
    }

    [Fact]
    public void DateTimeOffset_se_convierte_a_colombia_sin_importar_la_zona_del_servidor()
    {
        var c = ReportePackService.ToCell(new DateTimeOffset(2026, 11, 21, 14, 0, 0, TimeSpan.Zero));
        Assert.Equal(new DateTime(2026, 11, 21, 9, 0, 0), c.GetDateTime());
    }

    [Fact]
    public void Fecha_sin_zona_y_valores_por_defecto_se_respetan()
    {
        Assert.Equal(new DateTime(2026, 3, 1, 8, 0, 0),
            ReportePackService.ToCell(new DateTime(2026, 3, 1, 8, 0, 0, DateTimeKind.Unspecified)).GetDateTime());
        Assert.Equal(new DateTime(2026, 3, 1), ReportePackService.ToCell(new DateOnly(2026, 3, 1)).GetDateTime());
        Assert.True(ReportePackService.ToCell(DateTime.SpecifyKind(DateTime.MinValue, DateTimeKind.Utc)).IsBlank);
        Assert.True(ReportePackService.ToCell(default(DateTimeOffset)).IsBlank);
    }
}
