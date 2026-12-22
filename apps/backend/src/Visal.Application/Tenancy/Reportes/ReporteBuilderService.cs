using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy.Reportes;

// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class ReporteBuilderService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IReportSemanticModel semantic,
    IReportePackService pack,
    IReporteCamposDinamicos dinamicos) : IReporteBuilderService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // Mismo contrato que Json pero legible: el JSON exportado lo abre/revisa un humano.
    private static readonly JsonSerializerOptions JsonExport = new()
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    // Marca del sobre portable (para rechazar archivos que no son una plantilla de reporte).
    private const string FormatoExport = "visal.reporte.plantilla";

    // ==================== modelo semantico ====================

    private const string EntidadPaciente = "paciente";

    public async Task<IReadOnlyList<EntidadReportableDto>> ListarEntidadesAsync(CancellationToken ct = default)
    {
        // Campos dinamicos del tenant: se ofrecen como columnas/filtros dentro de la entidad
        // paciente (y de cualquier cruce que apunte a paciente).
        var din = await dinamicos.CargarAsync(ct);
        var dinDtos = din.Select(f => new CampoReportableDto(f.Key, f.Label, f.Kind.ToString())).ToList();

        List<CampoReportableDto> CamposDe(ReportableEntityDef e)
        {
            var lista = e.Fields.Select(f => new CampoReportableDto(f.Key, f.Label, f.Kind.ToString())).ToList();
            if (string.Equals(e.Key, EntidadPaciente, StringComparison.OrdinalIgnoreCase)) { lista.AddRange(dinDtos); }
            return lista;
        }

        var entidades = semantic.Entities.Select(e => new EntidadReportableDto(
            e.Key,
            e.Label,
            CamposDe(e),
            e.Relations.Select(r =>
            {
                var target = semantic.Find(r.TargetEntityKey);
                var campos = target is null ? new List<CampoReportableDto>() : CamposDe(target);
                return new RelacionReportableDto(r.Key, r.Label, r.TargetEntityKey, target?.Label ?? r.TargetEntityKey, campos);
            }).ToList()
        )).ToList();

        // IMP-101: conjunto virtual de atenciones (motor del Snapshot, no SQL). Solo modo Detalle.
        entidades.Add(new EntidadReportableDto(
            ReporteAtenciones.EntidadKey,
            ReporteAtenciones.EntidadLabel,
            ReporteAtenciones.Campos.Select(c => new CampoReportableDto(c.Key, c.Label, c.Kind.ToString())).ToList(),
            []));
        entidades.Add(new EntidadReportableDto(
            ReporteMorbilidad.EntidadKey,
            ReporteMorbilidad.EntidadLabel,
            ReporteMorbilidad.Campos.Select(c => new CampoReportableDto(c.Key, c.Label, c.Kind.ToString())).ToList(),
            []));
        entidades.Add(new EntidadReportableDto(
            ReporteServiciosPrestados.EntidadKey,
            ReporteServiciosPrestados.EntidadLabel,
            ReporteServiciosPrestados.Campos.Select(c => new CampoReportableDto(c.Key, c.Label, c.Kind.ToString())).ToList(),
            []));
        return entidades;
    }

    // ==================== CRUD plantillas ====================

    public async Task<IReadOnlyList<ReportePlantillaDto>> ListarAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.ReportePlantillas.AsNoTracking()
            .Where(p => p.ArchivadoEn == null) // IMP-102: los archivados van en su propio tab
            .OrderBy(p => p.Orden).ThenBy(p => p.Nombre)
            .Select(p => new ReportePlantillaDto(
                p.Id, p.Nombre, p.Descripcion, p.Categoria, p.Orden, p.Activo,
                db.ReporteHojas.Count(h => h.ReportePlantillaId == p.Id)))
            .ToListAsync(ct);
    }

    public async Task<ReportePlantillaDetalleDto?> ObtenerAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var p = await db.ReportePlantillas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return null; }

        var hojas = await db.ReporteHojas.AsNoTracking()
            .Where(h => h.ReportePlantillaId == id)
            .OrderBy(h => h.Orden)
            .ToListAsync(ct);

        var defs = hojas.Select(DeserializarHoja).ToList();
        return new ReportePlantillaDetalleDto(
            p.Id, p.Nombre, p.Descripcion, p.Categoria, p.Orden, p.Activo, defs,
            p.MostrarEncabezado, p.Codigo, p.Version, p.Subtitulo, DeserializarParametros(p.ParametrosJson));
    }

    public async Task<Guid> GuardarAsync(Guid? id, GuardarPlantillaRequest req, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid)
        {
            throw new InvalidOperationException("Sin tenant activo.");
        }
        using var db = dbFactory.Create();
        return await ReportePlantillaWriter.GuardarAsync(db, tid, id, req, ct);
    }

    // IMP-102: "Eliminar" ARCHIVA (antes borraba en duro con las hojas en cascada, sin confirmar).
    public async Task<bool> ArchivarAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var p = await db.ReportePlantillas.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return false; }
        if (p.ArchivadoEn is null)
        {
            p.ArchivadoEn = DateTimeOffset.UtcNow;
            p.ArchivadoPor = await NombreUsuarioActualAsync(db, ct);
            await db.SaveChangesAsync(ct);
        }
        return true;
    }

    public async Task<IReadOnlyList<ReporteArchivadoDto>> ListarArchivadosAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.ReportePlantillas.AsNoTracking()
            .Where(p => p.ArchivadoEn != null)
            .OrderByDescending(p => p.ArchivadoEn)
            .Select(p => new ReporteArchivadoDto(
                p.Id, p.Nombre, p.Categoria,
                db.ReporteHojas.Count(h => h.ReportePlantillaId == p.Id),
                p.ArchivadoEn!.Value, p.ArchivadoPor))
            .ToListAsync(ct);
    }

    public async Task<bool> RecuperarAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var p = await db.ReportePlantillas.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return false; }
        p.ArchivadoEn = null;
        p.ArchivadoPor = null;
        await db.SaveChangesAsync(ct);
        return true;
    }

    // Nombre visible del usuario actual (platform_user, catalogo global): DisplayName -> nombres -> Username -> Email.
    private async Task<string?> NombreUsuarioActualAsync(IApplicationDbContext db, CancellationToken ct)
    {
        if (tenant.UserId is not Guid uid) { return null; }
        var u = await db.PlatformUsers.AsNoTracking().IgnoreQueryFilters()
            .Where(x => x.Id == uid)
            .Select(x => new { x.DisplayName, x.PrimerNombre, x.PrimerApellido, x.Username, x.Email })
            .FirstOrDefaultAsync(ct);
        if (u is null) { return null; }
        if (!string.IsNullOrWhiteSpace(u.DisplayName)) { return u.DisplayName.Trim(); }
        var full = string.Join(" ", new[] { u.PrimerNombre, u.PrimerApellido }.Where(x => !string.IsNullOrWhiteSpace(x)));
        if (!string.IsNullOrWhiteSpace(full)) { return full; }
        return !string.IsNullOrWhiteSpace(u.Username) ? u.Username : u.Email;
    }

    // ==================== preview / export ====================

    public async Task<ReporteHojaResultado> PreviewAsync(ReporteHojaDef hoja, int limite = 50, CancellationToken ct = default)
    {
        var acotada = hoja with { LimiteFilas = Math.Clamp(limite, 1, 500) };
        var res = await pack.EjecutarAsync(new ReportePackDef("preview", [acotada]), ct);
        return res.Hojas[0];
    }

    public async Task<byte[]> GenerarExcelAsync(
        Guid id,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? parametros = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var p = await db.ReportePlantillas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.ArchivadoEn == null, ct)
            ?? throw new InvalidOperationException("Reporte no encontrado (o esta archivado: recuperalo desde Archivados).");
        var hojas = await db.ReporteHojas.AsNoTracking()
            .Where(h => h.ReportePlantillaId == id)
            .OrderBy(h => h.Orden)
            .ToListAsync(ct);
        if (hojas.Count == 0)
        {
            throw new InvalidOperationException("El reporte no tiene hojas.");
        }

        var defs = hojas.Select(DeserializarHoja).ToList();
        // Resuelve los parametros de ejecucion (globales) antes de generar el SQL: los filtros
        // enlazados a un parametro toman el valor pedido al descargar; sin valor, se descartan.
        var packDef = ReporteParametros.Resolver(new ReportePackDef(p.Nombre, defs), parametros);
        var resultado = await pack.EjecutarAsync(packDef, ct);

        if (p.MostrarEncabezado)
        {
            var agencia = await db.Tenants.AsNoTracking()
                .Where(t => t.Id == p.TenantId)
                .Select(t => t.LegalName ?? t.Name)
                .FirstOrDefaultAsync(ct) ?? p.Nombre;
            var enc = new ReporteEncabezado(agencia, p.Nombre, p.Subtitulo, p.Codigo, p.Version, DateTime.Now);
            resultado = resultado with { Encabezado = enc };
        }

        return pack.ExportarExcel(resultado);
    }

    public async Task<IReadOnlyList<SedeOpcionDto>> ListarSedesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // El query filter de tenant limita las sucursales al tenant actual.
        return await db.Sucursales.AsNoTracking()
            .OrderBy(s => s.Nombre)
            .Select(s => new SedeOpcionDto(s.Id, s.Nombre))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<EpsOpcionDto>> ListarEpsAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.Aseguradoras.AsNoTracking()
            .OrderBy(a => a.Nombre)
            .Select(a => new EpsOpcionDto(a.Id, a.Nombre))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ContratoOpcionDto>> ListarContratosAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await (from c in db.ContratosAseguradora.AsNoTracking()
                      join a in db.Aseguradoras.AsNoTracking() on c.AseguradoraId equals a.Id
                      orderby a.Nombre, c.CodigoContrato
                      select new ContratoOpcionDto(c.Id, c.AseguradoraId, c.CodigoContrato, a.Nombre))
            .ToListAsync(ct);
    }

    // ==================== export / import de plantillas ====================

    public async Task<string> ExportarAsync(Guid id, CancellationToken ct = default)
    {
        var d = await ObtenerAsync(id, ct)
            ?? throw new InvalidOperationException("Reporte no encontrado.");
        var dto = new ReportePlantillaExportDto(
            FormatoExport, 1, DateTime.UtcNow,
            d.Nombre, d.Descripcion, d.Categoria, d.Orden, d.Activo, d.Hojas,
            d.MostrarEncabezado, d.Codigo, d.Version, d.Subtitulo, d.Parametros);
        return JsonSerializer.Serialize(dto, JsonExport);
    }

    public async Task<ImportarPlantillaResultado> ImportarAsync(string json, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new InvalidOperationException("El archivo esta vacio.");
        }

        ReportePlantillaExportDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ReportePlantillaExportDto>(json, Json);
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException("El archivo no es un JSON valido: " + ex.Message);
        }

        if (dto is null || string.IsNullOrWhiteSpace(dto.Nombre) || dto.Hojas is null)
        {
            throw new InvalidOperationException("El JSON no corresponde a una plantilla de reporte.");
        }
        if (!string.IsNullOrWhiteSpace(dto.Formato) &&
            !string.Equals(dto.Formato, FormatoExport, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Formato de archivo no reconocido ('{dto.Formato}').");
        }

        // Portabilidad: los campos dinamicos de paciente son datos POR TENANT; no viajan en el JSON.
        // Si una hoja referencia un campo dinamico que este entorno no tiene, el SQL se romperia al
        // generar, asi que lo bloqueamos aqui con un mensaje claro.
        var conocidas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in semantic.Entities)
        {
            foreach (var f in e.Fields) { conocidas.Add(f.Key); }
        }
        foreach (var f in await dinamicos.CargarAsync(ct)) { conocidas.Add(f.Key); }
        foreach (var c in ReporteAtenciones.Campos) { conocidas.Add(c.Key); }
        foreach (var c in ReporteMorbilidad.Campos) { conocidas.Add(c.Key); }
        foreach (var c in ReporteServiciosPrestados.Campos) { conocidas.Add(c.Key); }

        var faltantes = ReferenciasNoResueltas(dto.Hojas, conocidas);
        if (faltantes.Count > 0)
        {
            throw new InvalidOperationException(
                "No se puede importar: el reporte usa campos que no existen en este entorno: " +
                string.Join(", ", faltantes) +
                ". Si son campos dinamicos de la ficha del paciente, crealos en el gestor de campos y vuelve a importar.");
        }

        var req = new GuardarPlantillaRequest(
            dto.Nombre, dto.Descripcion, dto.Categoria, dto.Orden, dto.Activo, dto.Hojas,
            dto.MostrarEncabezado, dto.Codigo, dto.Version, dto.Subtitulo, dto.Parametros);

        // Upsert por nombre (el query filter de tenant limita la busqueda al tenant actual).
        var nombre = dto.Nombre.Trim();
        var existente = await db.ReportePlantillas.AsNoTracking()
            .Where(p => p.Nombre == nombre && p.ArchivadoEn == null)
            .Select(p => (Guid?)p.Id)
            .FirstOrDefaultAsync(ct);

        var id = await GuardarAsync(existente, req, ct);
        return new ImportarPlantillaResultado(id, nombre, existente is not null);
    }

    /// <summary>
    /// Devuelve las claves de campo (hoja a hoja) que NO estan en <paramref name="conocidas"/>
    /// (union de campos del modelo semantico + campos dinamicos del tenant). Una referencia es
    /// "rel.campo" o "campo"; se compara por la clave final. NO se validan las referencias de
    /// ORDEN porque pueden apuntar al titulo/alias de un agregado, no a un campo. Pura (sin BD):
    /// testeable en aislamiento.
    /// </summary>
    public static IReadOnlyList<string> ReferenciasNoResueltas(
        IReadOnlyList<ReporteHojaDef> hojas, ISet<string> conocidas)
    {
        var faltantes = new List<string>();
        var vistos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var bare in hojas.SelectMany(RefsDeHoja).Select(BareKey))
        {
            if (string.IsNullOrWhiteSpace(bare)) { continue; }
            if (conocidas.Contains(bare)) { continue; }
            if (vistos.Add(bare)) { faltantes.Add(bare); }
        }
        return faltantes;
    }

    private static IEnumerable<string> RefsDeHoja(ReporteHojaDef h)
    {
        foreach (var c in h.Columnas) { yield return c.CampoRef; }
        foreach (var g in h.GroupBy) { yield return g.CampoRef; }
        foreach (var a in h.Agregados)
        {
            if (!string.IsNullOrWhiteSpace(a.CampoRef)) { yield return a.CampoRef!; }
        }
        foreach (var f in h.Filtros) { yield return f.CampoRef; }
    }

    private static string BareKey(string campoRef)
    {
        if (string.IsNullOrEmpty(campoRef)) { return ""; }
        var i = campoRef.LastIndexOf('.');
        return (i >= 0 ? campoRef[(i + 1)..] : campoRef).Trim();
    }

    // ==================== helpers ====================

    private static IReadOnlyList<ReporteParametroDef> DeserializarParametros(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        try
        {
            return JsonSerializer.Deserialize<List<ReporteParametroDef>>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static ReporteHojaDef DeserializarHoja(ReporteHoja h)
    {
        var def = JsonSerializer.Deserialize<ReporteHojaDef>(h.DefinicionJson, Json);
        // Si el JSON viejo no trae algo, caemos a los campos columna. Nombre/entidad/modo
        // mandan desde la fila para no depender solo del blob.
        if (def is null)
        {
            return ReporteHojaDef.Detalle(h.Nombre, h.EntidadKey, []);
        }
        return def with
        {
            Nombre = h.Nombre,
            EntidadKey = h.EntidadKey,
        };
    }

}
