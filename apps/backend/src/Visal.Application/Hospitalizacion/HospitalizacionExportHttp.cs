using System.Globalization;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;

namespace Visal.Application.Hospitalizacion;

/// <summary>Parametros de <c>GET /hospitalizacion/export.csv</c>. Sin texto de busqueda: nombre o documento en la URL = PHI en logs.</summary>
public sealed record HospitalizacionExportConsulta(Guid? SucursalId, Guid? UnidadId, string? Estado, string? Servicio, DateOnly? Desde, DateOnly? Hasta,
    bool SoloAbiertos);

/// <summary>Decision del endpoint de la Lista: con Ok trae el filtro listo.</summary>
public sealed record HospitalizacionExportPlan(UrgenciasExportResultado Resultado, string? Mensaje, HospitalizacionFiltro? Filtro);

/// <summary>Decision del endpoint de Limpieza: con Ok trae sede, unidad y rango efectivo.</summary>
public sealed record HospitalizacionLimpiezaExportPlan(UrgenciasExportResultado Resultado, string? Mensaje, Guid SucursalId, Guid? UnidadId,
    DateOnly Desde, DateOnly Hasta);

/// <summary>
/// Capa 9 Ola 7: plan puro de los dos CSV (sin ASP.NET). Permiso, sede y rango se validan ANTES de escribir: 403 sin
/// permiso, 400 con el mensaje fijo. Rango en dias de Colombia; la Lista sin rango exporta lo que filtra (por defecto los
/// abiertos), Limpieza sin rango = los ultimos 30 dias.
/// </summary>
public static class HospitalizacionExportHttp
{
    public const string RutaLista = "/hospitalizacion/export.csv";
    public const string RutaLimpieza = "/hospitalizacion/limpieza/export.csv";
    public const string MsgSinPermisoLista = "Exportar la lista requiere el permiso hospitalizacion.";
    public const string MsgEstado = "El estado no es valido.";
    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    public static HospitalizacionExportPlan PrepararLista(HospitalizacionPermisos permisos, HospitalizacionExportConsulta q)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        ArgumentNullException.ThrowIfNull(q);
        if (!permisos.Ver) return new(UrgenciasExportResultado.Prohibido, MsgSinPermisoLista, null);
        if (q.SucursalId is not Guid sede || sede == Guid.Empty) return new(UrgenciasExportResultado.Invalido, HospitalizacionKpiService.MsgSinSede, null);
        EpisodioEstado? estado = null;
        if (!string.IsNullOrWhiteSpace(q.Estado))
        {
            if (!Enum.TryParse<EpisodioEstado>(q.Estado, out var e) || !Enum.IsDefined(e)) return new(UrgenciasExportResultado.Invalido, MsgEstado, null);
            estado = e;
        }
        if (q.Desde is DateOnly d && q.Hasta is DateOnly h && (h < d || h.DayNumber - d.DayNumber + 1 > HospitalizacionKpiService.MaxDias))
            return new(UrgenciasExportResultado.Invalido, HospitalizacionKpiService.MsgRango, null);
        var filtro = new HospitalizacionFiltro(sede, q.UnidadId is Guid u && u != Guid.Empty ? u : null, estado is EpisodioEstado x ? [x] : null,
            string.IsNullOrWhiteSpace(q.Servicio) ? null : q.Servicio.Trim(), null,
            q.Desde is DateOnly dd ? new DateTimeOffset(dd.ToDateTime(TimeOnly.MinValue), Bogota) : null,
            q.Hasta is DateOnly hh ? new DateTimeOffset(hh.ToDateTime(TimeOnly.MaxValue), Bogota) : null, null, q.SoloAbiertos);
        return new(UrgenciasExportResultado.Ok, null, filtro);
    }

    public static HospitalizacionLimpiezaExportPlan PrepararLimpieza(HospitalizacionPermisos permisos, Guid? sucursalId, Guid? unidadId, DateOnly? desde,
        DateOnly? hasta, DateTimeOffset ahora)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        if (!permisos.Limpieza && !permisos.VerificarLimpieza)
            return new(UrgenciasExportResultado.Prohibido, HospitalizacionKpiService.MsgSinPermisoLimpieza, Guid.Empty, null, default, default);
        if (sucursalId is not Guid sede || sede == Guid.Empty)
            return new(UrgenciasExportResultado.Invalido, HospitalizacionKpiService.MsgSinSede, Guid.Empty, null, default, default);
        var h = hasta ?? DateOnly.FromDateTime(ahora.ToOffset(Bogota).DateTime);
        var d = desde ?? h.AddDays(-29);
        if (h < d || h.DayNumber - d.DayNumber + 1 > HospitalizacionKpiService.MaxDias)
            return new(UrgenciasExportResultado.Invalido, HospitalizacionKpiService.MsgRango, Guid.Empty, null, default, default);
        return new(UrgenciasExportResultado.Ok, null, sede, unidadId is Guid u && u != Guid.Empty ? u : null, d, h);
    }

    /// <summary>hospitalizacion-lista-&lt;yyyyMMdd-HHmmss&gt;.csv o hospitalizacion-limpieza-... (hora de Colombia; sin PHI).</summary>
    public static string NombreArchivo(string que, DateTimeOffset ahora) =>
        string.Create(CultureInfo.InvariantCulture, $"hospitalizacion-{que}-{ahora.ToOffset(Bogota):yyyyMMdd-HHmmss}.csv");
}
