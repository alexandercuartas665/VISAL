using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Urgencias;
using Visal.SuperAdmin.Components.Shared;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// IMP-106: interruptor de Urgencias por entorno sobre el host real. Apagado, los CSV de Urgencias responden 404 (aun con
/// permiso) sin escribir auditoria y las rutas del modulo muestran "Modulo no habilitado en este entorno"; las paginas
/// marcadas con [ModuloUrgencias] son exactamente las de Urgencias y Hospitalizacion.
/// </summary>
public sealed class UrgenciasInterruptorTests(SuperAdminFactory fx) : IClassFixture<SuperAdminFactory>
{
    private static readonly string[] RutasMarcadas = ["/urgencias", "/config/urgencias", "/config/ubicaciones", "/config/aprobadores-clinicos", "/config/hospitalizacion", "/hospitalizacion",
        "/hospitalizacion/limpieza"];

    private async Task<int> AuditoriasAsync(Guid tenantId)
    {
        await using var c = fx.NewContext();
        return await c.AuditLecturasHc.IgnoreQueryFilters().AsNoTracking().CountAsync(a => a.TenantId == tenantId);
    }

    [Fact]
    public async Task Apagado_export_csv_404_aun_con_permiso_y_sin_auditoria()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.ClienteUrgenciasApagado(tenantId, suc, "urgencias").GetAsync(UrgenciasExportHttp.Ruta + "?sucursalId=" + suc);

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(0, await AuditoriasAsync(tenantId));
    }

    [Fact]
    public async Task Apagado_indicadores_csv_404_aun_con_permiso_y_sin_auditoria()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.ClienteUrgenciasApagado(tenantId, suc, "urgencias,urgencias.kpis")
            .GetAsync(UrgenciasKpiExportHttp.Ruta + "?unidadId=" + Guid.NewGuid() + "&desde=2026-12-01&hasta=2026-12-06");

        Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
        Assert.Equal(0, await AuditoriasAsync(tenantId));
    }

    [Fact]
    public async Task Encendido_export_csv_no_es_404()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.Cliente(tenantId, suc, "capacitaciones").GetAsync(UrgenciasExportHttp.Ruta + "?sucursalId=" + suc);

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
    }

    [Theory]
    [InlineData("/urgencias")]
    [InlineData("/config/urgencias")]
    [InlineData("/config/ubicaciones")]
    [InlineData("/config/aprobadores-clinicos")]
    [InlineData("/config/hospitalizacion")]
    [InlineData("/hospitalizacion")]
    public async Task Apagado_la_ruta_muestra_modulo_no_habilitado(string ruta)
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.ClienteUrgenciasApagado(tenantId, suc, "urgencias,cfg-urgencias,cfg-ubicaciones,cfg-aprobadores-clinicos").GetAsync(ruta);
        var html = await r.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Contains("data-testid=\"modulo-no-habilitado\"", html, StringComparison.Ordinal);
        Assert.Contains(UrgenciasFeature.MensajeNoHabilitado, html, StringComparison.Ordinal);
    }

    /// <summary>Capa 9: con solo Hospitalizacion encendida abren las paginas compartidas y siguen cerradas las de Urgencias.</summary>
    [Theory]
    [InlineData("/urgencias", false)]
    [InlineData("/config/urgencias", false)]
    [InlineData("/config/ubicaciones", true)]
    [InlineData("/config/aprobadores-clinicos", true)]
    [InlineData("/config/hospitalizacion", true)]
    [InlineData("/hospitalizacion", true)]
    public async Task Solo_hospitalizacion_abre_las_paginas_compartidas(string ruta, bool abre)
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.ClienteSoloHospitalizacion(tenantId, suc, "urgencias,cfg-urgencias,cfg-ubicaciones,cfg-aprobadores-clinicos").GetAsync(ruta);
        var html = await r.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(!abre, html.Contains("data-testid=\"modulo-no-habilitado\"", StringComparison.Ordinal));
    }

    /// <summary>Capa 9: Urgencias encendida no abre la configuracion de Hospitalizacion (PROD de hoy).</summary>
    [Theory]
    [InlineData(typeof(Visal.SuperAdmin.Components.Pages.CfgHospitalizacion))]
    [InlineData(typeof(Visal.SuperAdmin.Components.Pages.Hospitalizacion))]
    [InlineData(typeof(Visal.SuperAdmin.Components.Pages.HospitalizacionLimpieza))]
    public void Con_urgencias_encendida_hospitalizacion_sigue_cerrada(Type pagina)
    {
        Assert.True(ModuloUrgenciasAttribute.Apagada(pagina, urgencias: true, hospitalizacion: false));
        Assert.False(ModuloUrgenciasAttribute.Apagada(pagina, urgencias: false, hospitalizacion: true));
    }

    [Fact]
    public void Las_paginas_marcadas_son_exactamente_las_esperadas()
    {
        var marcadas = typeof(Program).Assembly.GetTypes()
            .Where(ModuloUrgenciasAttribute.Marca)
            .SelectMany(t => t.GetCustomAttributes<RouteAttribute>().Select(a => a.Template))
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(RutasMarcadas.OrderBy(x => x, StringComparer.Ordinal).ToArray(), marcadas);
    }
}
