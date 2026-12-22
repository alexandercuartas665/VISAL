using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy.Reportes;

/// <summary>
/// Persistencia de una plantilla del constructor con el tenant EXPLICITO. La usa el constructor del
/// tenant (tenant del contexto) y el Super Admin al plantar plantillas de plataforma en una agencia
/// (IMP-103). Las busquedas van por TenantId explicito (IgnoreQueryFilters), asi el resultado no
/// depende del tenant del contexto de quien llama.
/// </summary>
public static class ReportePlantillaWriter
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static async Task<Guid> GuardarAsync(
        IApplicationDbContext db, Guid tenantId, Guid? id, GuardarPlantillaRequest req, CancellationToken ct = default, bool guardar = true)
    {
        if (string.IsNullOrWhiteSpace(req.Nombre))
        {
            throw new InvalidOperationException("El reporte necesita un nombre.");
        }

        ReportePlantilla plantilla;
        if (id is Guid pid)
        {
            plantilla = await db.ReportePlantillas.IgnoreQueryFilters()
                .FirstOrDefaultAsync(x => x.Id == pid && x.TenantId == tenantId, ct)
                ?? throw new InvalidOperationException("Reporte no encontrado.");
            // Reemplaza las hojas existentes (upsert simple del pack completo).
            var viejas = await db.ReporteHojas.IgnoreQueryFilters()
                .Where(h => h.ReportePlantillaId == pid && h.TenantId == tenantId)
                .ToListAsync(ct);
            db.ReporteHojas.RemoveRange(viejas);
        }
        else
        {
            plantilla = new ReportePlantilla { TenantId = tenantId };
            db.ReportePlantillas.Add(plantilla);
        }

        plantilla.Nombre = req.Nombre.Trim();
        plantilla.Descripcion = Limpio(req.Descripcion);
        plantilla.Categoria = Limpio(req.Categoria);
        plantilla.Orden = req.Orden;
        plantilla.Activo = req.Activo;
        plantilla.MostrarEncabezado = req.MostrarEncabezado;
        plantilla.Codigo = Limpio(req.Codigo);
        plantilla.Version = Limpio(req.Version);
        plantilla.Subtitulo = Limpio(req.Subtitulo);
        plantilla.ParametrosJson = (req.Parametros is { Count: > 0 })
            ? JsonSerializer.Serialize(req.Parametros, Json)
            : null;

        var orden = 0;
        foreach (var hoja in req.Hojas)
        {
            db.ReporteHojas.Add(new ReporteHoja
            {
                TenantId = tenantId,
                ReportePlantillaId = plantilla.Id,
                Orden = orden++,
                Nombre = string.IsNullOrWhiteSpace(hoja.Nombre) ? $"Hoja {orden}" : hoja.Nombre.Trim(),
                EntidadKey = hoja.EntidadKey,
                Modo = hoja.Modo.ToString(),
                DefinicionJson = JsonSerializer.Serialize(hoja, Json),
            });
        }

        // guardar=false: el llamador persiste junto con su auditoria (un solo SaveChanges atomico).
        if (guardar) { await db.SaveChangesAsync(ct); }
        return plantilla.Id;
    }

    private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>
/// IMP-103: plantilla de plataforma "Atenciones - HC cerradas": todas las columnas del conjunto
/// Atenciones (columnas del Snapshot), con parametros de rango de fechas de atencion y sede.
/// </summary>
public static class AtencionesBlueprint
{
    public const string Nombre = "Atenciones - HC cerradas";

    public static GuardarPlantillaRequest Crear()
    {
        var columnas = ReporteAtenciones.Campos
            .Where(c => c.Key != ReporteAtenciones.CampoFechaAtencion && c.Key != ReporteAtenciones.CampoSedeId)
            .Select(c => new ReporteColumnaDef(c.Key))
            .ToList();
        var hoja = ReporteHojaDef.Detalle("Atenciones", ReporteAtenciones.EntidadKey, columnas,
            [
                new ReporteFiltroDef(ReporteAtenciones.CampoFechaAtencion, ReporteFiltroOp.Between, ParamClave: "rango_fecha"),
                new ReporteFiltroDef(ReporteAtenciones.CampoSedeId, ReporteFiltroOp.Eq, ParamClave: "sede"),
            ],
            [new ReporteOrdenDef(ReporteAtenciones.Slug("Fecha suministro de tecnologia"))]);
        return new GuardarPlantillaRequest(
            Nombre,
            Descripcion: "Todas las atenciones con historia clinica cerrada, de cualquier EPS (columnas del Snapshot).",
            Categoria: "Atenciones",
            Orden: 1,
            Activo: true,
            Hojas: [hoja],
            Parametros:
            [
                new ReporteParametroDef("rango_fecha", "Rango de fechas de atencion", ReporteParametroTipo.RangoFecha),
                new ReporteParametroDef("sede", "Sede", ReporteParametroTipo.Lista, ReporteParametroFuente.Sedes),
            ]);
    }
}

/// <summary>Plantilla de plataforma disponible para plantar en las agencias.</summary>
public sealed record PlantillaPlataformaDto(string Clave, string Nombre, string? Descripcion, int Hojas);

/// <summary>Estado de una plantilla de plataforma en una agencia: fecha en que se planto (null = no la tiene).</summary>
public sealed record PlantillaEnAgenciaDto(string Clave, DateTimeOffset? PlantadaEn);

/// <summary>Agencia con el estado de cada plantilla de plataforma.</summary>
public sealed record AgenciaPlantillasDto(Guid TenantId, string Nombre, string Estado, IReadOnlyList<PlantillaEnAgenciaDto> Plantillas);

/// <summary>Resultado de plantar: por agencia, si se creo o se reemplazo.</summary>
public sealed record PlantarResultadoDto(int Creadas, int Reemplazadas);

/// <summary>
/// IMP-103: plantillas del Constructor de Reportes que administra la PLATAFORMA (Super Admin) y se
/// plantan en las agencias (CENSO 2026, Atenciones - HC cerradas). El tenant ya no las crea desde su
/// constructor. Toda accion queda en la auditoria de Super Admin.
/// </summary>
public interface IReportePlantillaPlataformaService
{
    IReadOnlyList<PlantillaPlataformaDto> Catalogo();

    /// <summary>Agencias (todas) con el estado de cada plantilla de plataforma.</summary>
    Task<IReadOnlyList<AgenciaPlantillasDto>> AgenciasAsync(CancellationToken ct = default);

    /// <summary>
    /// Planta la plantilla <paramref name="clave"/> en las agencias indicadas. Upsert por nombre: si la
    /// agencia ya tiene un reporte ACTIVO con ese nombre, reemplaza sus hojas; si no, lo crea.
    /// </summary>
    Task<PlantarResultadoDto> PlantarAsync(string clave, IReadOnlyList<Guid> tenantIds, Guid actorUserId, CancellationToken ct = default);
}

public sealed class ReportePlantillaPlataformaService(
    IApplicationDbContextFactory dbFactory,
    IAuditWriter audit) : IReportePlantillaPlataformaService
{
    private static readonly (string Clave, Func<GuardarPlantillaRequest> Crear)[] Plantillas =
    [
        ("censo-2026", CensoBlueprint.Crear),
        ("atenciones-hc-cerradas", AtencionesBlueprint.Crear),
        ("indice-morbilidad", MorbilidadBlueprint.Crear),
        ("servicios-prestados-historia", ServiciosPrestadosBlueprint.Crear),
    ];

    public IReadOnlyList<PlantillaPlataformaDto> Catalogo() =>
        Plantillas.Select(p =>
        {
            var req = p.Crear();
            return new PlantillaPlataformaDto(p.Clave, req.Nombre, req.Descripcion, req.Hojas.Count);
        }).ToList();

    public async Task<IReadOnlyList<AgenciaPlantillasDto>> AgenciasAsync(CancellationToken ct = default)
    {
        var catalogo = Catalogo();
        var nombres = catalogo.Select(c => c.Nombre).ToList();
        using var db = dbFactory.Create();
        var tenants = await db.Tenants.AsNoTracking().IgnoreQueryFilters()
            .OrderBy(t => t.Name)
            .Select(t => new { t.Id, t.Name, t.Status })
            .ToListAsync(ct);
        var existentes = await db.ReportePlantillas.AsNoTracking().IgnoreQueryFilters()
            .Where(p => p.ArchivadoEn == null && nombres.Contains(p.Nombre))
            .Select(p => new { p.TenantId, p.Nombre, Fecha = p.UpdatedAt ?? p.CreatedAt })
            .ToListAsync(ct);
        return tenants.Select(t => new AgenciaPlantillasDto(
            t.Id, t.Name, t.Status.ToString(),
            catalogo.Select(c => new PlantillaEnAgenciaDto(
                c.Clave,
                existentes.Where(e => e.TenantId == t.Id && e.Nombre == c.Nombre)
                    .Select(e => (DateTimeOffset?)e.Fecha).Max())).ToList())).ToList();
    }

    public async Task<PlantarResultadoDto> PlantarAsync(string clave, IReadOnlyList<Guid> tenantIds, Guid actorUserId, CancellationToken ct = default)
    {
        var plantilla = Plantillas.FirstOrDefault(p => p.Clave == clave);
        if (plantilla.Crear is null)
        {
            throw new InvalidOperationException("Plantilla de plataforma no reconocida.");
        }
        if (tenantIds.Count == 0)
        {
            throw new InvalidOperationException("Selecciona al menos una agencia.");
        }

        var creadas = 0;
        var reemplazadas = 0;
        foreach (var tid in tenantIds.Distinct())
        {
            using var db = dbFactory.Create();
            if (!await db.Tenants.AsNoTracking().IgnoreQueryFilters().AnyAsync(t => t.Id == tid, ct))
            {
                throw new InvalidOperationException("Agencia no encontrada.");
            }
            var req = plantilla.Crear();
            var existente = await db.ReportePlantillas.AsNoTracking().IgnoreQueryFilters()
                .Where(p => p.TenantId == tid && p.Nombre == req.Nombre && p.ArchivadoEn == null)
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync(ct);
            var id = await ReportePlantillaWriter.GuardarAsync(db, tid, existente, req, ct, guardar: false);
            if (existente is null) { creadas++; } else { reemplazadas++; }

            audit.Write(db, actorUserId, "reporte-plantilla.plantar", nameof(ReportePlantilla), id,
                null, new { Plantilla = clave, req.Nombre, Hojas = req.Hojas.Count, Reemplazada = existente is not null },
                tenantId: tid);
            await db.SaveChangesAsync(ct);
        }
        return new PlantarResultadoDto(creadas, reemplazadas);
    }
}
