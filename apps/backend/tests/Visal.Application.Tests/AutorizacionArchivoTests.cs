using Visal.Application.Tenancy;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>IMP-112: fecha de carga del PDF de autorizacion a partir del nombre del archivo.</summary>
public sealed class AutorizacionArchivoTests
{
    [Theory]
    [InlineData("/uploads/autorizaciones/20261209-114743-AUT_TF.pdf", "Archivo cargado el 09/12/2026 11:47")]
    [InlineData("/uploads/autorizaciones/20261111-093151-VESICAL.pdf", "Archivo cargado el 11/11/2026 09:31")]
    [InlineData("20261111-093151-a-b.pdf", "Archivo cargado el 11/11/2026 09:31")]
    public void Lee_la_fecha_del_nombre(string url, string esperado) =>
        Assert.Equal(esperado, AutorizacionArchivo.TextoCarga(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/uploads/autorizaciones/documento.pdf")]
    [InlineData("/uploads/autorizaciones/20261399-114743-x.pdf")]
    [InlineData("/uploads/20261209-114743-x/otro.pdf")]
    public void Sin_fecha_valida_en_el_nombre_no_muestra_nada(string? url) =>
        Assert.Null(AutorizacionArchivo.TextoCarga(url));
}
