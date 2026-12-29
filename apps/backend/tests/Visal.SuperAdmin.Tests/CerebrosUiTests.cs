using System.Net;
using Visal.Domain.Entities;
using Visal.SuperAdmin.Cerebros;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// Modulo Cerebros (Ola 1B, portado de ECOREX). Sobre el host real: gate de las paginas con la clave "cerebros"; el
/// endpoint de adjuntos exige el permiso (403), aisla por tenant (404) y solo sirve inline las imagenes rasterizadas
/// (el PDF va como descarga, siempre con nosniff); el export del vault entrega el ZIP. Puro: el markdown del cerebro no
/// deja pasar HTML ni esquemas peligrosos.
/// </summary>
public sealed class CerebrosUiTests(SuperAdminFactory fx) : IClassFixture<SuperAdminFactory>
{
    private const string Aviso = "data-testid=\"sin-permiso-modulo\"";

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
    private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34, 0x0A];

    private async Task<(Guid TenantId, Guid Suc, Cerebro Cerebro, CerebroAdjunto Imagen, CerebroAdjunto Documento)> SembrarAsync()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var cerebro = new Cerebro { TenantId = tenantId, Slug = "base-" + Guid.NewGuid().ToString("N")[..8], Nombre = "Base clinica" };
        var imagen = new CerebroAdjunto { TenantId = tenantId, CerebroId = cerebro.Id, Nombre = "foto.png", TipoMime = "image/png", Tamano = Png.Length, Contenido = Png };
        var documento = new CerebroAdjunto { TenantId = tenantId, CerebroId = cerebro.Id, Nombre = "guia.pdf", TipoMime = "application/pdf", Tamano = Pdf.Length, Contenido = Pdf };
        await using var c = fx.NewContext();
        c.Cerebros.Add(cerebro);
        c.CerebroNotas.Add(new CerebroNota { TenantId = tenantId, CerebroId = cerebro.Id, Titulo = "Inicio", TituloClave = "inicio", Cuerpo = "Hola ![[foto.png]]" });
        c.CerebroAdjuntos.AddRange(imagen, documento);
        await c.SaveChangesAsync();
        return (tenantId, suc, cerebro, imagen, documento);
    }

    [Fact]
    public async Task Paginas_gateadas_con_la_clave_cerebros()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var sinGaleria = await (await fx.Cliente(tenantId, suc, "pacientes").GetAsync("/cerebros")).Content.ReadAsStringAsync();
        var sinDetalle = await (await fx.Cliente(tenantId, suc, "pacientes").GetAsync("/cerebros/no-existe")).Content.ReadAsStringAsync();
        var conGaleria = await (await fx.Cliente(tenantId, suc, "cerebros").GetAsync("/cerebros")).Content.ReadAsStringAsync();
        var conDetalle = await (await fx.Cliente(tenantId, suc, "cerebros").GetAsync("/cerebros/no-existe")).Content.ReadAsStringAsync();
        var owner = await (await fx.Cliente(tenantId, suc, "pacientes", tenantRole: "Owner").GetAsync("/cerebros")).Content.ReadAsStringAsync();

        Assert.Contains(Aviso, sinGaleria, StringComparison.Ordinal);
        Assert.Contains("(cerebros)", sinGaleria, StringComparison.Ordinal);
        Assert.Contains(Aviso, sinDetalle, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, conGaleria, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, conDetalle, StringComparison.Ordinal);
        Assert.DoesNotContain(Aviso, owner, StringComparison.Ordinal);
        Assert.Contains("href=\"cerebros\"", conGaleria, StringComparison.Ordinal);
    }

    [Fact]
    public void Cerebros_plantilla_es_opcion_solo_de_plataforma_en_el_menu()
    {
        // Ola 2: la pagina /admin/cerebros-plantilla tiene gate propio (claim platform_role); en el menu solo la ve la plataforma.
        var item = Assert.Single(Visal.Application.Tenancy.Menu.NavMenuCatalog.Items, i => i.Href == "admin/cerebros-plantilla");
        Assert.Equal(Visal.Application.Tenancy.Menu.NavGate.Platform, item.Gate);
        Assert.Null(item.Permission);
        var pagina = typeof(Program).Assembly.GetTypes().Single(t => t.Name == "AdminCerebrosPlantilla");
        Assert.Contains(pagina.GetCustomAttributes(typeof(Microsoft.AspNetCore.Components.RouteAttribute), false)
            .Cast<Microsoft.AspNetCore.Components.RouteAttribute>(), r => r.Template == "/admin/cerebros-plantilla");
    }

    [Fact]
    public async Task Adjunto_imagen_inline_con_nosniff()
    {
        var s = await SembrarAsync();

        var r = await fx.Cliente(s.TenantId, s.Suc, "cerebros").GetAsync(CerebroEndpoints.UrlAdjunto(s.Cerebro.Slug, s.Imagen.Id));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("image/png", r.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(r.Headers.GetValues("X-Content-Type-Options")));
        Assert.Null(r.Content.Headers.ContentDisposition);
        Assert.Equal(Png, await r.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Adjunto_no_imagen_se_fuerza_como_descarga()
    {
        var s = await SembrarAsync();

        var r = await fx.Cliente(s.TenantId, s.Suc, "cerebros").GetAsync(CerebroEndpoints.UrlAdjunto(s.Cerebro.Slug, s.Documento.Id));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("attachment", r.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Equal("nosniff", Assert.Single(r.Headers.GetValues("X-Content-Type-Options")));
    }

    [Fact]
    public async Task Adjunto_sin_permiso_403_y_de_otra_entidad_404()
    {
        var s = await SembrarAsync();
        var (otroTenant, otraSuc) = await fx.NuevoTenantAsync();
        var url = CerebroEndpoints.UrlAdjunto(s.Cerebro.Slug, s.Imagen.Id);

        var sinPermiso = await fx.Cliente(s.TenantId, s.Suc, "pacientes").GetAsync(url);
        var otraEntidad = await fx.Cliente(otroTenant, otraSuc, "cerebros").GetAsync(url);
        var sinSesion = await fx.SinSesion().GetAsync(url);

        Assert.Equal(HttpStatusCode.Forbidden, sinPermiso.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otraEntidad.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, sinSesion.StatusCode);
    }

    [Fact]
    public async Task Exportar_entrega_el_zip_del_vault()
    {
        var s = await SembrarAsync();

        var r = await fx.Cliente(s.TenantId, s.Suc, "cerebros").GetAsync(CerebroEndpoints.UrlExportar(s.Cerebro.Slug));
        var sinPermiso = await fx.Cliente(s.TenantId, s.Suc, "pacientes").GetAsync(CerebroEndpoints.UrlExportar(s.Cerebro.Slug));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/zip", r.Content.Headers.ContentType?.MediaType);
        var zip = await r.Content.ReadAsByteArrayAsync();
        Assert.True(zip.Length > 4 && zip[0] == 0x50 && zip[1] == 0x4B);
        Assert.Equal(HttpStatusCode.Forbidden, sinPermiso.StatusCode);
    }

    [Fact]
    public async Task Mapa_por_partes_con_permiso_y_aislado_por_entidad()
    {
        var s = await SembrarAsync();
        var (otroTenant, otraSuc) = await fx.NuevoTenantAsync();
        var url = CerebroEndpoints.UrlMapa(s.Cerebro.Slug);

        var r = await fx.Cliente(s.TenantId, s.Suc, "cerebros").GetAsync(url);
        var sinPermiso = await fx.Cliente(s.TenantId, s.Suc, "pacientes").GetAsync(url);
        var otraEntidad = await fx.Cliente(otroTenant, otraSuc, "cerebros").GetAsync(url);
        var pedido = new HttpRequestMessage(HttpMethod.Get, url);
        pedido.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip");
        var comprimido = await fx.Cliente(s.TenantId, s.Suc, "cerebros").SendAsync(pedido);

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/x-ndjson", r.Content.Headers.ContentType?.MediaType);
        var texto = await r.Content.ReadAsStringAsync();
        var lineas = texto.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("\"t\":\"meta\"", lineas[0], StringComparison.Ordinal);
        Assert.Contains("Inicio", texto, StringComparison.Ordinal);
        Assert.DoesNotContain("Hola", texto, StringComparison.Ordinal); // el cuerpo de las notas no viaja
        Assert.Equal("{\"t\":\"fin\"}", lineas[^1]);
        Assert.Equal(HttpStatusCode.Forbidden, sinPermiso.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, otraEntidad.StatusCode);

        Assert.Equal("gzip", Assert.Single(comprimido.Content.Headers.ContentEncoding));
        await using var gz = new System.IO.Compression.GZipStream(await comprimido.Content.ReadAsStreamAsync(), System.IO.Compression.CompressionMode.Decompress);
        Assert.Equal(texto, await new StreamReader(gz).ReadToEndAsync());
    }

    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("[clic](javascript:alert(1))")]
    [InlineData("![x](javascript:alert(1))")]
    [InlineData("[[\"><script>alert(1)</script>]]")]
    [InlineData("> <svg onload=alert(1)>")]
    [InlineData("| a | b |\n|---|---|\n| <b onmouseover=x> | `<i>` |")]
    public void Markdown_no_deja_pasar_html_ni_esquemas_peligrosos(string md)
    {
        var html = CerebroMarkdown.AHtml(md, _ => true, _ => null);

        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img src=x", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<svg", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<b ", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("href=\"javascript", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("src=\"javascript", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Markdown_enlaces_etiquetas_y_adjuntos()
    {
        string? Url(string referencia) => referencia == "foto.png" ? "/cerebros/base/adjuntos/" + Guid.Empty : referencia == "malo.png" ? "javascript:alert(1)" : null;

        var html = CerebroMarkdown.AHtml("Ver [[Plan de cuidado]] y [[Nueva]] #urgencias\n\n![[foto.png|200]]\n\n![[malo.png]]\n\n![[falta.png]]",
            clave => clave == "plan de cuidado", Url);

        Assert.Contains("class=\"ce-wl\" data-kind=\"note\" data-key=\"Plan de cuidado\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"ce-wl missing\" data-kind=\"note\" data-key=\"Nueva\"", html, StringComparison.Ordinal);
        Assert.Contains("class=\"ce-tag\" data-kind=\"tag\" data-key=\"urgencias\"", html, StringComparison.Ordinal);
        Assert.Contains("<img class=\"ce-img\" src=\"/cerebros/base/adjuntos/" + Guid.Empty + "\" alt=\"foto.png\" loading=\"lazy\" width=\"200\">", html, StringComparison.Ordinal);
        Assert.DoesNotContain("javascript", html, StringComparison.Ordinal);
        Assert.Contains("ce-embed missing", html, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("image/png", true)]
    [InlineData("image/jpeg", true)]
    [InlineData("application/pdf", false)]
    [InlineData("image/svg+xml", false)]
    [InlineData("text/html", false)]
    [InlineData(null, false)]
    public void Solo_las_imagenes_rasterizadas_se_sirven_inline(string? tipo, bool inline)
        => Assert.Equal(inline, CerebroEndpoints.SeSirveInline(tipo));
}
