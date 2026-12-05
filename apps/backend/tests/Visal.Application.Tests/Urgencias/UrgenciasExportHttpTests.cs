using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 7B (K1, K2, K8): decision del endpoint GET /urgencias/export.csv (403 sin Ver antes de tocar el servicio,
/// 400 sin unidad ni sede o con rango invalido, filtro en dias de Colombia sin texto de busqueda) y la tuberia completa
/// del 200 (BOM + encabezado + fila de Exportacion). Ningun proyecto de tests levanta el host de SuperAdmin: el endpoint
/// es solo el pegamento HTTP de estas piezas (D-7B-1) y el smoke lo cubre en vivo.
/// </summary>
public sealed class UrgenciasExportHttpTests
{
    private static readonly DateTimeOffset Ahora = Kit.Ahora;   // 2026-12-05 10:00 Colombia

    private static UrgenciasPermisos Permisos(params string[] perms) =>
        UrgenciasPermisos.Desde(new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim("tenant_role", "Advisor"), new Claim("perms", string.Join(",", perms)) }, "test")));

    private static UrgenciasExportConsulta Consulta(Guid? sucursal = null, Guid? unidad = null, DateOnly? desde = null, DateOnly? hasta = null,
        string? estado = null) => new(sucursal, unidad, estado, null, null, desde, hasta, false);

    [Fact]
    public void Sin_ver_es_403_y_no_arma_filtro()
    {
        var plan = UrgenciasExportHttp.Preparar(Permisos("pacientes", "urgencias.kpis"), Consulta(Guid.NewGuid(), Guid.NewGuid()), Ahora);
        Assert.Equal(UrgenciasExportResultado.Prohibido, plan.Resultado);
        Assert.Equal(403, (int)plan.Resultado);
        Assert.Null(plan.Filtro);
        Assert.Equal(UrgenciasKpiService.MsgSinPermisoVer, plan.Mensaje);
    }

    [Fact]
    public void Sin_unidad_ni_sede_o_rango_invalido_es_400()
    {
        var ver = Permisos("urgencias");
        var sinAlcance = UrgenciasExportHttp.Preparar(ver, Consulta(), Ahora);
        Assert.Equal((UrgenciasExportResultado.Invalido, UrgenciasKpiService.MsgExportSinAlcance), (sinAlcance.Resultado, sinAlcance.Mensaje));
        Assert.Equal(400, (int)sinAlcance.Resultado);
        var largo = UrgenciasExportHttp.Preparar(ver, Consulta(Guid.NewGuid(), desde: new DateOnly(2026, 9, 1), hasta: new DateOnly(2026, 12, 5)), Ahora);
        Assert.Equal((UrgenciasExportResultado.Invalido, UrgenciasKpiService.MsgRango), (largo.Resultado, largo.Mensaje));
        var invertido = UrgenciasExportHttp.Preparar(ver, Consulta(Guid.NewGuid(), desde: new DateOnly(2026, 12, 5), hasta: new DateOnly(2026, 12, 4)), Ahora);
        Assert.Equal(UrgenciasExportResultado.Invalido, invertido.Resultado);
        // 93 dias de calendario (como la Lista: 90 hacia atras) pasa.
        var lista = UrgenciasExportHttp.Preparar(ver, Consulta(Guid.NewGuid(), desde: new DateOnly(2026, 9, 6), hasta: new DateOnly(2026, 12, 5)), Ahora);
        Assert.Equal(UrgenciasExportResultado.Ok, lista.Resultado);
    }

    [Fact]
    public void Filtro_en_dias_de_Colombia_sin_texto_y_sensibles_del_permiso()
    {
        var suc = Guid.NewGuid();
        var uni = Guid.NewGuid();
        var plan = UrgenciasExportHttp.Preparar(Permisos("urgencias"),
            new UrgenciasExportConsulta(suc, uni, "Finished", 2, 4, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5), true), Ahora);
        Assert.Equal(UrgenciasExportResultado.Ok, plan.Resultado);
        var f = plan.Filtro!;
        Assert.Equal((suc, uni, 2, 4, true), (f.SucursalId, f.UnidadLocationId, f.NivelMin, f.NivelMax, f.SoloAbiertos));
        Assert.Equal([EpisodioEstado.Finished], f.Estados!);
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero), f.Desde!.Value.ToUniversalTime());
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 5, 0, 0, TimeSpan.Zero), f.Hasta!.Value.ToUniversalTime().AddTicks(1));
        Assert.Null(f.Texto);
        Assert.False(plan.TieneSensibles);
        Assert.True(UrgenciasExportHttp.Preparar(Permisos("urgencias", "urgencias.ver_casos_sensibles"), Consulta(suc), Ahora).TieneSensibles);
        // Estado desconocido = sin filtro de estado (no rompe ni filtra todo).
        Assert.Null(UrgenciasExportHttp.Preparar(Permisos("urgencias"), Consulta(suc, estado: "Borrado"), Ahora).Filtro!.Estados);
    }

    [Fact]
    public void Nombre_de_archivo_con_alcance_y_rango_en_hora_de_Colombia()
    {
        Assert.Equal("urgencias-unidad-URG-SCL-20261201-20261205-100000.csv",
            UrgenciasExportHttp.NombreArchivo("URG-SCL", Consulta(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 5)), Ahora));
        Assert.Equal("urgencias-sede-SCL-20261128-20261205-100000.csv", UrgenciasExportHttp.NombreArchivo("SCL", Consulta(Guid.NewGuid()), Ahora));
    }

    [Fact]
    public async Task Tuberia_200_con_bom_encabezado_fila_y_exportacion_auditada()
    {
        var (k, suc, unidad, kpi, auditor) = await MontarAsync();
        var p = k.Paciente("3000");
        await k.LlegadaAsync(suc.Id, unidad, p.Id);
        var consulta = Consulta(suc.Id, unidad);
        var plan = UrgenciasExportHttp.Preparar(Permisos("urgencias"), consulta, k.Clock.Now);
        Assert.Equal(UrgenciasExportResultado.Ok, plan.Resultado);
        Assert.Equal("URG-SCL", await kpi.EtiquetaExportAsync(plan.Filtro!));
        Assert.Equal("SCL", await kpi.EtiquetaExportAsync(plan.Filtro! with { UnidadLocationId = null }));

        using var ms = new MemoryStream();
        await UrgenciasKpiService.EscribirCsvAsync(ms, kpi.ExportarEpisodiosCsvAsync(plan.Filtro!, true, plan.TieneSensibles));
        var bytes = ms.ToArray();
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
        var lineas = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(UrgenciasKpiService.Encabezado, lineas[0]);
        Assert.Equal(2, lineas.Length);
        Assert.StartsWith("URG-SCL-", lineas[1], StringComparison.Ordinal);
        var ex = Assert.Single(auditor.Exportaciones);
        Assert.Equal((UrgenciasKpiService.PantallaExport, 1, ObjetoClinicoTipo.Exportacion), (ex.Pantalla, ex.FilasExportadas, ex.ObjetoTipo));
        Assert.Contains("\"texto\":false", ex.FiltrosJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cliente_que_corta_igual_deja_la_fila_de_exportacion()
    {
        var (k, suc, unidad, kpi, auditor) = await MontarAsync();
        await k.LlegadaAsync(suc.Id, unidad, k.Paciente("3001").Id);
        var plan = UrgenciasExportHttp.Preparar(Permisos("urgencias"), Consulta(suc.Id, unidad), k.Clock.Now);
        await foreach (var _ in kpi.ExportarEpisodiosCsvAsync(plan.Filtro!, true, false)) { break; }   // solo el encabezado
        var ex = Assert.Single(auditor.Exportaciones);
        Assert.Equal(0, ex.FilasExportadas);
    }

    private static async Task<(Kit, Sucursal, Guid, UrgenciasKpiService, AuditorFalso)> MontarAsync()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s);
        var auditor = new AuditorFalso();
        return (k, s, u, new UrgenciasKpiService(k.Factory, k.Tenant, k.Clock, new MemoryCache(new MemoryCacheOptions()), k.Politicas, k.Urgencias, auditor),
            auditor);
    }

    private sealed class AuditorFalso : IClinicalReadAuditor
    {
        public List<ExportacionClinicaCmd> Exportaciones { get; } = [];
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default)
        {
            Exportaciones.Add(cmd);
            return Task.CompletedTask;
        }
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
