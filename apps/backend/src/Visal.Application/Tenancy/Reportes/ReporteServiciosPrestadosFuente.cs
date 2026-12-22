using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy.Reportes;

/// <summary>Servicios prestados (HC cerradas) de un tipo de historia en un mes (yyyyMM).</summary>
public sealed record ServiciosPrestadosHecho(int Mes, string Historia, int Cantidad);

/// <summary>
/// Conjunto virtual "Servicios prestados por tipo de historia y mes": una fila por formato de historia
/// clinica (historias, evoluciones y notas), una columna por mes y el total. Cada HC CERRADA cuenta como
/// un servicio prestado en el mes de su fecha de atencion.
///
/// La sede es la de la ASIGNACION con que se presto el servicio, no la de la ficha.
/// </summary>
public static class ReporteServiciosPrestados
{
    public const string EntidadKey = "servicios_prestados_mensual";
    public const string EntidadLabel = "Servicios prestados por tipo de historia y mes";

    public const string CampoHistoria = "tipo_historia";
    public const string CampoTotal = "total_servicios";
    public const string CampoFechaAtencion = ReporteMorbilidad.CampoFechaAtencion;
    public const string CampoSedeId = ReporteMorbilidad.CampoSedeId;

    public const string FilaTotal = "Total";

    public static IReadOnlyList<CampoAtencion> Campos { get; } =
    [
        new(CampoHistoria, "Tipo de historia", CampoHistoria, ReportFieldKind.Text),
        new(CampoTotal, "Total", CampoTotal, ReportFieldKind.Integer),
        new(CampoFechaAtencion, "Fecha de atencion (periodo)", CampoFechaAtencion, ReportFieldKind.Date),
        new(CampoSedeId, "Sede (ID, para parametro de sedes)", CampoSedeId, ReportFieldKind.Guid),
    ];

    public static bool Es(string? entidadKey) =>
        string.Equals(entidadKey, EntidadKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>Arma la tabla: historias de mayor a menor total, un mes por columna y la fila de totales.</summary>
    public static ReporteHojaResultado Armar(
        ReporteHojaDef hoja, IReadOnlyCollection<ServiciosPrestadosHecho> hechos, DateOnly ini, DateOnly fin, bool explicito)
    {
        var meses = ReporteMorbilidad.MesesDe(ini, fin, explicito, hechos.Select(h => h.Mes).ToHashSet());
        string[] columnas =
        [
            Titulo(hoja, CampoHistoria),
            .. meses.Select(ReporteMorbilidad.NombreMes),
            Titulo(hoja, CampoTotal),
        ];

        object?[] Fila(string nombre, IEnumerable<ServiciosPrestadosHecho> datos)
        {
            var porMes = datos.GroupBy(h => h.Mes).ToDictionary(g => g.Key, g => g.Sum(x => x.Cantidad));
            return [nombre, .. meses.Select(m => (object?)porMes.GetValueOrDefault(m)), porMes.Values.Sum()];
        }

        var filas = hechos
            .GroupBy(h => h.Historia, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Sum(x => x.Cantidad))
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => Fila(g.Key, g))
            .Append(Fila(FilaTotal, hechos))
            .ToList();

        return new ReporteHojaResultado(hoja.Nombre, columnas, filas,
            Formatos: [null, .. Enumerable.Repeat("#,##0", columnas.Length - 1)], ConFilaTotal: true);
    }

    private static string Titulo(ReporteHojaDef hoja, string campo)
    {
        var t = hoja.Columnas.FirstOrDefault(c => string.Equals(c.CampoRef, campo, StringComparison.OrdinalIgnoreCase))?.Titulo;
        return string.IsNullOrWhiteSpace(t) ? Campos.First(c => c.Key == campo).Label : t.Trim();
    }
}

/// <summary>Ejecuta una hoja del conjunto "Servicios prestados por tipo de historia y mes".</summary>
public interface IReporteServiciosPrestadosFuente
{
    Task<ReporteHojaResultado> EjecutarAsync(ReporteHojaDef hoja, CancellationToken ct = default);
}

public sealed class ReporteServiciosPrestadosFuente(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant) : IReporteServiciosPrestadosFuente
{
    private static readonly TimeSpan OffsetLocal = TimeSpan.FromHours(-5);

    public async Task<ReporteHojaResultado> EjecutarAsync(ReporteHojaDef hoja, CancellationToken ct = default)
    {
        if (tenant.TenantId is null) { throw new InvalidOperationException("Sin tenant activo."); }

        ReporteMorbilidad.ValidarFiltros(hoja.Filtros, "El reporte de servicios prestados",
            ReporteServiciosPrestados.CampoFechaAtencion, ReporteServiciosPrestados.CampoSedeId);
        var hoy = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(OffsetLocal).DateTime);
        var (ini, fin, explicito) = ReporteMorbilidad.RangoDe(hoja.Filtros, hoy);
        var sedes = ReporteMorbilidad.IdsDe(hoja.Filtros, ReporteServiciosPrestados.CampoSedeId);

        var desde = new DateTimeOffset(ini.ToDateTime(TimeOnly.MinValue), OffsetLocal).ToUniversalTime();
        var hasta = new DateTimeOffset(fin.AddDays(1).ToDateTime(TimeOnly.MinValue), OffsetLocal).ToUniversalTime();

        // El query filter del contexto limita todas las tablas al tenant actual.
        using var db = dbFactory.Create();
        var hcs = await (
            from h in db.HistoriasClinicas.AsNoTracking()
            join p in db.Pacientes.AsNoTracking() on h.PacienteId equals p.Id
            where h.Estado == HistoriaClinicaEstado.Cerrada && !p.EsPrueba
                && (h.FechaAtencion ?? h.FechaCierre) >= desde
                && (h.FechaAtencion ?? h.FechaCierre) < hasta
            select new { h.Id, h.FormDefinitionId, Fecha = h.FechaAtencion ?? h.FechaCierre, p.SedeAtencionId })
            .ToListAsync(ct);

        if (sedes is not null)
        {
            // Sede de la asignacion por la cadena de sesiones; la HC sin sesion (p.ej. urgencias) usa la de la ficha.
            var sucursales = (await (
                from pv in db.AsignacionTurnoSesionHcs.AsNoTracking()
                join h in db.HistoriasClinicas.AsNoTracking() on pv.HistoriaClinicaId equals h.Id
                join se in db.AsignacionTurnoSesiones.AsNoTracking() on pv.SesionId equals se.Id
                join t in db.AsignacionTurnos.AsNoTracking() on se.AsignacionTurnoId equals t.Id
                join a in db.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
                where h.Estado == HistoriaClinicaEstado.Cerrada
                    && (h.FechaAtencion ?? h.FechaCierre) >= desde
                    && (h.FechaAtencion ?? h.FechaCierre) < hasta
                select new { HcId = h.Id, a.Sucursal })
                .Distinct().ToListAsync(ct)).ToLookup(x => x.HcId, x => x.Sucursal);
            var sedePorNombre = ReporteMorbilidadFuente.PorNombre((await db.Sucursales.AsNoTracking()
                .Select(s => new { s.Id, s.Nombre }).ToListAsync(ct)).Select(s => ((string?)s.Nombre, s.Id)));

            hcs = hcs.Where(h => sucursales[h.Id].DefaultIfEmpty("").Any(n =>
            {
                Guid? sede = sedePorNombre.TryGetValue(ReporteMorbilidadFuente.Norm(n), out var s) ? s : h.SedeAtencionId;
                return sede is Guid g && sedes.Contains(g);
            })).ToList();
        }

        var formatos = await db.FormDefinitions.AsNoTracking()
            .Select(f => new { f.Id, f.Codigo, f.Nombre }).ToDictionaryAsync(f => f.Id, ct);
        string Historia(Guid id) => !formatos.TryGetValue(id, out var f) ? "(formato eliminado)"
            : string.IsNullOrWhiteSpace(f.Nombre) ? f.Codigo : f.Nombre.Trim();

        var hechos = hcs
            .Select(h => (h.FormDefinitionId, Local: h.Fecha!.Value.ToOffset(OffsetLocal)))
            .GroupBy(h => (h.FormDefinitionId, Mes: (h.Local.Year * 100) + h.Local.Month))
            .Select(g => new ServiciosPrestadosHecho(g.Key.Mes, Historia(g.Key.FormDefinitionId), g.Count()))
            .ToList();
        return ReporteServiciosPrestados.Armar(hoja, hechos, ini, fin, explicito);
    }
}

/// <summary>Informe "Servicios prestados por historia", con sede y rango de fechas a elegir al descargar.</summary>
public static class ServiciosPrestadosBlueprint
{
    public const string Nombre = "Servicios prestados por historia";

    public static GuardarPlantillaRequest Crear() => new(
        Nombre,
        Descripcion: "Cantidad de servicios prestados (historias clinicas cerradas) por tipo de historia, un mes por columna. Se elige sede y rango de fechas.",
        Categoria: "Produccion",
        Orden: 3,
        Activo: true,
        Hojas:
        [
            ReporteHojaDef.Detalle("Servicios prestados", ReporteServiciosPrestados.EntidadKey,
                [
                    new ReporteColumnaDef(ReporteServiciosPrestados.CampoHistoria, "Tipo de historia"),
                    new ReporteColumnaDef(ReporteServiciosPrestados.CampoTotal, "Total"),
                ],
                [
                    new ReporteFiltroDef(ReporteServiciosPrestados.CampoSedeId, ReporteFiltroOp.Eq, ParamClave: "sede"),
                    new ReporteFiltroDef(ReporteServiciosPrestados.CampoFechaAtencion, ReporteFiltroOp.Between, ParamClave: "rango_fecha"),
                ]),
        ],
        Parametros:
        [
            new ReporteParametroDef("sede", "Sede", ReporteParametroTipo.Lista, ReporteParametroFuente.Sedes),
            new ReporteParametroDef("rango_fecha", "Rango de fechas de atencion (vacio = a\u00f1o en curso)", ReporteParametroTipo.RangoFecha),
        ]);
}
