using System.Security.Claims;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 7: plan de los endpoints CSV (permiso y validacion antes de escribir) y permiso hospitalizacion.kpis.</summary>
public sealed class HospitalizacionExportHttpTests
{
    private static readonly Guid Sede = Guid.NewGuid();
    private static readonly DateTimeOffset Ahora = new(2026, 12, 18, 15, 0, 0, TimeSpan.Zero);   // 10:00 de Colombia

    [Fact]
    public void La_lista_pide_permiso_sede_estado_y_rango_validos()
    {
        var q = new HospitalizacionExportConsulta(Sede, null, null, null, null, null, true);
        Assert.Equal(UrgenciasExportResultado.Prohibido, HospitalizacionExportHttp.PrepararLista(H.Todo with { Ver = false }, q).Resultado);
        Assert.Equal(HospitalizacionKpiService.MsgSinSede, HospitalizacionExportHttp.PrepararLista(H.Todo, q with { SucursalId = null }).Mensaje);
        Assert.Equal(HospitalizacionExportHttp.MsgEstado, HospitalizacionExportHttp.PrepararLista(H.Todo, q with { Estado = "Volando" }).Mensaje);
        Assert.Equal(HospitalizacionKpiService.MsgRango, HospitalizacionExportHttp.PrepararLista(H.Todo,
            q with { Desde = new DateOnly(2026, 1, 1), Hasta = new DateOnly(2026, 12, 1) }).Mensaje);

        var ok = HospitalizacionExportHttp.PrepararLista(H.Todo, q with { Estado = "Finished", Servicio = " Pediatria ", Desde = new DateOnly(2026, 12, 1),
            Hasta = new DateOnly(2026, 12, 18), SoloAbiertos = false });
        Assert.Equal(UrgenciasExportResultado.Ok, ok.Resultado);
        var f = ok.Filtro!;
        Assert.Equal([EpisodioEstado.Finished], f.Estados!);
        Assert.Equal(("Pediatria", false, (string?)null), (f.ServicioTratante!, f.SoloAbiertos, f.Texto));
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 5, 0, 0, TimeSpan.Zero), f.Desde!.Value.ToUniversalTime());
    }

    [Fact]
    public void La_limpieza_pide_su_permiso_y_por_defecto_son_los_ultimos_30_dias()
    {
        Assert.Equal(UrgenciasExportResultado.Prohibido, HospitalizacionExportHttp.PrepararLimpieza(
            H.Todo with { Limpieza = false, Ingresar = false, OperarUbicaciones = false }, Sede, null, null, null, Ahora).Resultado);
        var p = HospitalizacionExportHttp.PrepararLimpieza(H.Todo with { Limpieza = true }, Sede, Guid.Empty, null, null, Ahora);
        Assert.Equal((UrgenciasExportResultado.Ok, (Guid?)null, new DateOnly(2026, 11, 19), new DateOnly(2026, 12, 18)), (p.Resultado, p.UnidadId, p.Desde, p.Hasta));
        Assert.Equal("hospitalizacion-limpieza-20261218-100000.csv", HospitalizacionExportHttp.NombreArchivo("limpieza", Ahora));
    }

    [Fact]
    public void Los_indicadores_salen_del_permiso_hospitalizacion_kpis()
    {
        static ClaimsPrincipal Con(string perms) => new(new ClaimsIdentity([new Claim("perms", perms)], "test"));
        Assert.True(HospitalizacionPermisos.Desde(Con("hospitalizacion,hospitalizacion.kpis")).Kpis);
        Assert.False(HospitalizacionPermisos.Desde(Con("hospitalizacion")).Kpis);
    }
}
