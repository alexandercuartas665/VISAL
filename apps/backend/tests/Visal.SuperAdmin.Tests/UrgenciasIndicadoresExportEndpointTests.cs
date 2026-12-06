using System.Net;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// Capa 8 Ola 8E (U13, R7, R8): el endpoint GET /urgencias/indicadores.csv sobre el host real. Sin urgencias.kpis responde 403
/// y no escribe auditoria (urgencias.kappa no basta); sin unidad responde 400; con permiso responde 200 con BOM, el
/// encabezado fijo y la fila de Exportacion de la Capa 20 sin paciente.
/// </summary>
public sealed class UrgenciasIndicadoresExportEndpointTests(SuperAdminFactory fx) : IClassFixture<SuperAdminFactory>
{
    private static string Ruta(Guid? unidad) =>
        UrgenciasKpiExportHttp.Ruta + (unidad is Guid u ? "?unidadId=" + u + "&desde=2026-12-01&hasta=2026-12-06" : "");

    private async Task<List<AuditLecturaHc>> AuditoriaAsync(Guid tenantId)
    {
        await using var c = fx.NewContext();
        return await c.AuditLecturasHc.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == tenantId).ToListAsync();
    }

    private async Task<Guid> UnidadAsync(Guid tenantId, Guid sucursalId)
    {
        await using var c = fx.NewContext();
        var sede = new Location { TenantId = tenantId, Nivel = LocationNivel.Sede, Nombre = "SEDE 8E", Codigo = "S8E", SucursalId = sucursalId };
        var unidad = new Location
        {
            TenantId = tenantId, ParentId = sede.Id, Nivel = LocationNivel.Unidad, Nombre = "URGENCIAS 8E", Codigo = "URG8E", Servicio = LocationServicio.Urgencias,
        };
        c.Locations.AddRange(sede, unidad);
        await c.SaveChangesAsync();
        return unidad.Id;
    }

    [Fact]
    public async Task Sin_urgencias_kpis_403_y_sin_auditoria()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var unidad = await UnidadAsync(tenantId, suc);

        var r = await fx.Cliente(tenantId, suc, "urgencias,urgencias.kappa").GetAsync(Ruta(unidad));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(UrgenciasKpiService.MsgSinPermisoKpis, await r.Content.ReadAsStringAsync());
        Assert.Empty(await AuditoriaAsync(tenantId));
    }

    [Fact]
    public async Task Sin_unidad_400()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.Cliente(tenantId, suc, "urgencias.kpis").GetAsync(Ruta(null));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(UrgenciasKpiExportHttp.MsgSinUnidad, await r.Content.ReadAsStringAsync());
        Assert.Empty(await AuditoriaAsync(tenantId));
    }

    [Fact]
    public async Task Con_permiso_200_con_bom_encabezado_y_fila_de_exportacion_sin_paciente()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var unidad = await UnidadAsync(tenantId, suc);
        var usuario = Guid.CreateVersion7();

        var r = await fx.Cliente(tenantId, suc, "urgencias.kpis", usuario).GetAsync(Ruta(unidad));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/csv", r.Content.Headers.ContentType!.MediaType);
        Assert.Contains("urgencias-indicadores-URG8E-20261201-20261206-", r.Content.Headers.ContentDisposition!.ToString(), StringComparison.Ordinal);
        var bytes = await r.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "El CSV debe empezar con BOM UTF-8.");
        var texto = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.StartsWith(UrgenciasKpiCsv.Encabezado, texto, StringComparison.Ordinal);
        Assert.Contains("15.3;Aviso de uso etico;", texto, StringComparison.Ordinal);
        Assert.DoesNotContain(unidad.ToString(), texto, StringComparison.OrdinalIgnoreCase);

        List<AuditLecturaHc> filas = [];
        for (var i = 0; i < 20 && filas.Count == 0; i++)
        {
            filas = await AuditoriaAsync(tenantId);
            if (filas.Count == 0) await Task.Delay(100);
        }
        var a = Assert.Single(filas);
        Assert.Equal((AccesoClinicoAccion.Exportacion, UrgenciasKpiExportHttp.Pantalla, usuario, Guid.Empty),   // sin paciente
            (a.Accion, a.Pantalla, a.UsuarioId, a.PacienteId));
        Assert.True(a.FilasExportadas > 0);
    }
}
