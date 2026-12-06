using System.Globalization;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 7B (K1, K2): parametros del endpoint <c>GET /urgencias/export.csv</c>. A proposito NO hay texto de busqueda:
/// nombre o documento en la querystring quedarian en logs del servidor, proxies e historial del navegador (K2). Fechas
/// = dias de Colombia como la Lista (desde 00:00 a hasta 23:59:59).
/// </summary>
public sealed record UrgenciasExportConsulta(Guid? SucursalId, Guid? UnidadId, string? Estado, int? NivelMin, int? NivelMax,
    DateOnly? Desde, DateOnly? Hasta, bool SoloAbiertos,
    // Ola 8B-2 (N8, opcional al final): solo llegadas vinculadas a un codigo Desastre.
    bool SoloDesastre = false);

public enum UrgenciasExportResultado { Ok = 0, Prohibido = 403, Invalido = 400 }

/// <summary>Decision del endpoint: con <see cref="UrgenciasExportResultado.Ok"/> trae el filtro y si ve casos sensibles.</summary>
public sealed record UrgenciasExportPlan(UrgenciasExportResultado Resultado, string? Mensaje, UrgenciasFiltro? Filtro, bool TieneSensibles);

/// <summary>
/// Logica del endpoint sin ASP.NET (los tests de Application no levantan el host de SuperAdmin): gate fail-closed con Ver
/// ANTES de llamar al servicio (K1), alcance y rango con la regla unica del servicio (<see cref="UrgenciasKpiService.ValidarExport"/>).
/// </summary>
public static class UrgenciasExportHttp
{
    public const string Ruta = "/urgencias/export.csv";
    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    public static UrgenciasExportPlan Preparar(UrgenciasPermisos permisos, UrgenciasExportConsulta q, DateTimeOffset ahora)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        ArgumentNullException.ThrowIfNull(q);
        if (!permisos.Ver) return new(UrgenciasExportResultado.Prohibido, UrgenciasKpiService.MsgSinPermisoVer, null, false);
        EpisodioEstado[]? estados = Enum.TryParse<EpisodioEstado>(q.Estado, ignoreCase: false, out var e) && Enum.IsDefined(e) ? [e] : null;
        var filtro = new UrgenciasFiltro(q.SucursalId, q.UnidadId, estados, q.NivelMin, q.NivelMax,
            q.Desde is DateOnly d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), Bogota) : null,
            q.Hasta is DateOnly h ? new DateTimeOffset(h.ToDateTime(TimeOnly.MaxValue), Bogota) : null,
            Texto: null, SoloAbiertos: q.SoloAbiertos, SoloDesastre: q.SoloDesastre);
        if (UrgenciasKpiService.ValidarExport(filtro, true, ahora) is { } error) return new(UrgenciasExportResultado.Invalido, error, null, false);
        return new(UrgenciasExportResultado.Ok, null, filtro, permisos.VerCasosSensibles);
    }

    /// <summary>Nombre del archivo: alcance (codigo de unidad o sede) + rango + hora de generacion en Colombia.</summary>
    public static string NombreArchivo(string etiqueta, UrgenciasExportConsulta q, DateTimeOffset ahora)
    {
        var local = ahora.ToOffset(Bogota);
        var hasta = q.Hasta ?? DateOnly.FromDateTime(local.DateTime);
        var desde = q.Desde ?? DateOnly.FromDateTime(local.AddDays(-UrgenciasKpiService.ExportDiasPorDefecto).DateTime);
        return string.Create(CultureInfo.InvariantCulture,
            $"urgencias-{(q.UnidadId is null ? "sede" : "unidad")}-{etiqueta}-{desde:yyyyMMdd}-{hasta:yyyyMMdd}-{local:HHmmss}.csv");
    }
}
