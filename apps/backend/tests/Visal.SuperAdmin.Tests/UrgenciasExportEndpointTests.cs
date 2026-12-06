using System.Net;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// Capa 8 Ola 8A (U16, Q9): el endpoint GET /urgencias/export.csv sobre el host real. Sin sesion redirige al login; sin
/// el permiso urgencias responde 403 y no escribe auditoria; sin alcance (unidad o sede) responde 400; con permiso responde
/// 200 con BOM y el encabezado fijo, y escribe la fila de Exportacion de la Capa 20.
/// </summary>
public sealed class UrgenciasExportEndpointTests(SuperAdminFactory fx) : IClassFixture<SuperAdminFactory>
{
    private static string Ruta(Guid? sucursalId) =>
        UrgenciasExportHttp.Ruta + (sucursalId is Guid s ? "?sucursalId=" + s : "");

    private async Task<List<AuditLecturaHc>> AuditoriaAsync(Guid tenantId)
    {
        await using var c = fx.NewContext();
        return await c.AuditLecturasHc.IgnoreQueryFilters().AsNoTracking().Where(a => a.TenantId == tenantId).ToListAsync();
    }

    [Fact]
    public async Task Sin_sesion_redirige_al_login()
    {
        var r = await fx.SinSesion().GetAsync(Ruta(Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.Redirect, r.StatusCode);
        Assert.Contains("/login", r.Headers.Location!.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sin_permiso_urgencias_403_y_sin_auditoria()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.Cliente(tenantId, suc, "capacitaciones").GetAsync(Ruta(suc));

        Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
        Assert.Equal(UrgenciasKpiService.MsgSinPermisoVer, await r.Content.ReadAsStringAsync());
        Assert.Empty(await AuditoriaAsync(tenantId));
    }

    [Fact]
    public async Task Sin_alcance_400()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();

        var r = await fx.Cliente(tenantId, suc, "urgencias").GetAsync(Ruta(null));

        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal(UrgenciasKpiService.MsgExportSinAlcance, await r.Content.ReadAsStringAsync());
        Assert.Empty(await AuditoriaAsync(tenantId));
    }

    [Fact]
    public async Task Con_permiso_200_con_bom_y_fila_de_exportacion()
    {
        var (tenantId, suc) = await fx.NuevoTenantAsync();
        var usuario = Guid.CreateVersion7();

        var r = await fx.Cliente(tenantId, suc, "urgencias", usuario).GetAsync(Ruta(suc));

        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("text/csv", r.Content.Headers.ContentType!.MediaType);
        var bytes = await r.Content.ReadAsByteArrayAsync();
        Assert.True(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "El CSV debe empezar con BOM UTF-8.");
        Assert.StartsWith(UrgenciasKpiService.Encabezado, System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), StringComparison.Ordinal);

        // La fila la escribe el servicio al terminar el stream: se espera un momento por si el cierre va detras del cuerpo.
        List<AuditLecturaHc> filas = [];
        for (var i = 0; i < 20 && filas.Count == 0; i++)
        {
            filas = await AuditoriaAsync(tenantId);
            if (filas.Count == 0) await Task.Delay(100);
        }
        var a = Assert.Single(filas);
        Assert.Equal(AccesoClinicoAccion.Exportacion, a.Accion);
        Assert.Equal(UrgenciasKpiService.PantallaExport, a.Pantalla);
        Assert.Equal(usuario, a.UsuarioId);
        Assert.Equal(0, a.FilasExportadas);
    }
}
