using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Cerebros;

/// <summary>
/// Catalogo de CEREBROS del tenant (portado de ECOREX BrainService, sin maquetas ni plantillas): galeria con
/// categorias, alta/edicion (concurrencia optimista)/archivo/restauracion y "Duplicar como propio". Las NOTAS las
/// maneja <see cref="ICerebroNotasService"/> (por slug del cerebro).
/// Todos en el tenant leen; <see cref="CerebroActor.PuedeEditar"/> crea, edita, duplica y administra categorias;
/// archivar/restaurar un cerebro o archivar una categoria es solo de <see cref="CerebroActor.EsAdmin"/>. Un cerebro
/// bloqueado (sembrado por la plataforma) no se edita ni se archiva.
/// </summary>
public interface ICerebroService
{
    /// <summary>Cerebros NO archivados del tenant, ordenados por categoria y nombre, con su numero de notas.</summary>
    Task<IReadOnlyList<CerebroTarjetaDto>> ListarAsync(string? busqueda = null, Guid? categoriaId = null, CancellationToken ct = default);

    /// <summary>Cerebros archivados del tenant (para restaurarlos), el mas reciente primero.</summary>
    Task<IReadOnlyList<CerebroTarjetaDto>> ListarArchivadosAsync(CancellationToken ct = default);

    Task<CerebroDetalleDto?> ObtenerAsync(string slug, CancellationToken ct = default);

    Task<CerebroResultado<CerebroDetalleDto>> CrearAsync(string nombre, string? descripcion, Guid? categoriaId, CerebroActor actor,
        CancellationToken ct = default);

    Task<CerebroResultado<CerebroDetalleDto>> EditarAsync(Guid id, string nombre, string? descripcion, Guid? categoriaId, long versionEsperada,
        CerebroActor actor, CancellationToken ct = default);

    /// <summary>Archiva el cerebro (sus notas quedan intactas). Solo admin.</summary>
    Task<CerebroResultado<bool>> ArchivarAsync(Guid id, CerebroActor actor, CancellationToken ct = default);

    /// <summary>Restaura un cerebro archivado. Si su slug ya lo usa otro activo, recibe uno nuevo. Solo admin.</summary>
    Task<CerebroResultado<CerebroDetalleDto>> RestaurarAsync(Guid id, CerebroActor actor, CancellationToken ct = default);

    /// <summary>
    /// "Duplicar como propio": copia editable del cerebro (notas activas y sus enlaces; los adjuntos NO se copian),
    /// sin plantilla ni candado, en la misma categoria.
    /// </summary>
    Task<CerebroResultado<CerebroDetalleDto>> DuplicarAsync(string slug, string? nuevoNombre, CerebroActor actor, CancellationToken ct = default);

    Task<IReadOnlyList<CerebroCategoriaDto>> ListarCategoriasAsync(CancellationToken ct = default);

    /// <summary>Crea (<paramref name="id"/> null) o renombra/recolorea una categoria.</summary>
    Task<CerebroResultado<CerebroCategoriaDto>> GuardarCategoriaAsync(Guid? id, string nombre, string? color, CerebroActor actor,
        CancellationToken ct = default);

    /// <summary>Archiva la categoria; sus cerebros quedan "sin categoria" en el mismo SaveChanges. Solo admin.</summary>
    Task<CerebroResultado<bool>> ArchivarCategoriaAsync(Guid id, CerebroActor actor, CancellationToken ct = default);
}

public sealed partial class CerebroService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit) : ICerebroService
{
    public const int MaxNombreLength = 150;
    public const int MaxDescripcionLength = 600;
    public const int MaxCategoriaNombreLength = 80;

    private const string MensajeConflicto = "Otra persona modifico el cerebro. Recarga e intenta de nuevo.";

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex PatronColor();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacios();

    // ------------------------------------------------------------------ cerebros

    public async Task<IReadOnlyList<CerebroTarjetaDto>> ListarAsync(string? busqueda = null, Guid? categoriaId = null, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var query = db.Cerebros.AsNoTracking().Where(b => b.ArchivadoEn == null);
        if (categoriaId is { } cat) { query = query.Where(b => b.CategoriaId == cat); }
        var termino = (busqueda ?? string.Empty).Trim().ToLowerInvariant();
        if (termino.Length > 0)
        {
            query = query.Where(b => b.Nombre.ToLower().Contains(termino) || (b.Descripcion != null && b.Descripcion.ToLower().Contains(termino)));
        }
        var tarjetas = await TarjetasAsync(db, query, ct);
        return tarjetas
            .OrderBy(r => r.CategoriaNombre is null)
            .ThenBy(r => r.CategoriaNombre, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Nombre, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<CerebroTarjetaDto>> ListarArchivadosAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var tarjetas = await TarjetasAsync(db, db.Cerebros.AsNoTracking().Where(b => b.ArchivadoEn != null), ct);
        return tarjetas.OrderByDescending(t => t.ArchivadoEn).ToList();
    }

    public async Task<CerebroDetalleDto?> ObtenerAsync(string slug, CancellationToken ct = default)
    {
        var limpio = CerebroSlug.Limpiar(slug);
        if (limpio is null) { return null; }
        using var db = dbFactory.Create();
        return await DetalleAsync(db, b => b.Slug == limpio && b.ArchivadoEn == null, ct);
    }

    public async Task<CerebroResultado<CerebroDetalleDto>> CrearAsync(string nombre, string? descripcion, Guid? categoriaId, CerebroActor actor,
        CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeSinPermiso); }
        var (nombreLimpio, desc, error) = LimpiarNombreYDescripcion(nombre, descripcion);
        if (error is not null) { return CerebroResultado<CerebroDetalleDto>.Invalid(error); }

        using var db = dbFactory.Create();
        if (categoriaId is { } cat && !await CategoriaActivaAsync(db, cat, ct))
        {
            return CerebroResultado<CerebroDetalleDto>.Invalid("La categoria no existe.");
        }

        var cerebro = new Cerebro
        {
            TenantId = actor.TenantId,
            Slug = await CerebroComun.SlugUnicoAsync(db, nombreLimpio!, ct),
            Nombre = nombreLimpio!,
            Descripcion = desc,
            CategoriaId = categoriaId,
            CreadoPorNombre = CerebroComun.Recortar(actor.Nombre, 150)
        };
        db.Cerebros.Add(cerebro);
        audit.Write(db, actor.UsuarioId, "cerebro.crear", nameof(Cerebro), cerebro.Id, previousValue: null,
            newValue: new { cerebro.Slug, cerebro.Nombre, cerebro.CategoriaId }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroDetalleDto>.Conflict("Otra persona creo un cerebro con el mismo identificador. Intenta de nuevo.");
        }
        return CerebroResultado<CerebroDetalleDto>.Ok((await DetalleAsync(db, b => b.Id == cerebro.Id, ct))!);
    }

    public async Task<CerebroResultado<CerebroDetalleDto>> EditarAsync(Guid id, string nombre, string? descripcion, Guid? categoriaId,
        long versionEsperada, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeSinPermiso); }
        var (nombreLimpio, desc, error) = LimpiarNombreYDescripcion(nombre, descripcion);
        if (error is not null) { return CerebroResultado<CerebroDetalleDto>.Invalid(error); }

        using var db = dbFactory.Create();
        var cerebro = await db.Cerebros.FirstOrDefaultAsync(b => b.Id == id && b.ArchivadoEn == null, ct);
        if (cerebro is null) { return CerebroResultado<CerebroDetalleDto>.NotFound("El cerebro no existe o fue archivado."); }
        if (cerebro.Bloqueado) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeBloqueado); }
        if (cerebro.Version != versionEsperada) { return CerebroResultado<CerebroDetalleDto>.Conflict(MensajeConflicto); }
        if (categoriaId is { } cat && !await CategoriaActivaAsync(db, cat, ct))
        {
            return CerebroResultado<CerebroDetalleDto>.Invalid("La categoria no existe.");
        }

        var antes = new { cerebro.Nombre, cerebro.Descripcion, cerebro.CategoriaId };
        cerebro.Nombre = nombreLimpio!;
        cerebro.Descripcion = desc;
        cerebro.CategoriaId = categoriaId;
        cerebro.Version++;
        audit.Write(db, actor.UsuarioId, "cerebro.editar", nameof(Cerebro), cerebro.Id, previousValue: antes,
            newValue: new { cerebro.Nombre, cerebro.Descripcion, cerebro.CategoriaId }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<CerebroDetalleDto>.Conflict(MensajeConflicto);
        }
        return CerebroResultado<CerebroDetalleDto>.Ok((await DetalleAsync(db, b => b.Id == cerebro.Id, ct))!);
    }

    public async Task<CerebroResultado<bool>> ArchivarAsync(Guid id, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<bool>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.EsAdmin) { return CerebroResultado<bool>.Forbidden("Solo el administrador de la agencia archiva cerebros."); }
        using var db = dbFactory.Create();
        var cerebro = await db.Cerebros.FirstOrDefaultAsync(b => b.Id == id && b.ArchivadoEn == null, ct);
        if (cerebro is null) { return CerebroResultado<bool>.NotFound("El cerebro no existe o ya fue archivado."); }
        if (cerebro.Bloqueado) { return CerebroResultado<bool>.Forbidden(CerebroComun.MensajeBloqueado); }
        cerebro.ArchivadoEn = DateTimeOffset.UtcNow;
        cerebro.ArchivadoPor = actor.UsuarioId;
        cerebro.Version++;
        audit.Write(db, actor.UsuarioId, "cerebro.archivar", nameof(Cerebro), cerebro.Id, previousValue: null,
            newValue: new { cerebro.Slug, cerebro.Nombre }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<bool>.Conflict(MensajeConflicto);
        }
        return CerebroResultado<bool>.Ok(true);
    }

    public async Task<CerebroResultado<CerebroDetalleDto>> RestaurarAsync(Guid id, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.EsAdmin) { return CerebroResultado<CerebroDetalleDto>.Forbidden("Solo el administrador de la agencia restaura cerebros."); }
        using var db = dbFactory.Create();
        var cerebro = await db.Cerebros.FirstOrDefaultAsync(b => b.Id == id && b.ArchivadoEn != null, ct);
        if (cerebro is null) { return CerebroResultado<CerebroDetalleDto>.NotFound("El cerebro no esta archivado (quizas ya lo restauraron)."); }

        var slugAnterior = cerebro.Slug;
        if (await db.Cerebros.AnyAsync(b => b.ArchivadoEn == null && b.Slug == cerebro.Slug, ct))
        {
            cerebro.Slug = await CerebroComun.SlugUnicoAsync(db, cerebro.Slug, ct);
        }
        if (cerebro.CategoriaId is { } cat && !await CategoriaActivaAsync(db, cat, ct)) { cerebro.CategoriaId = null; }
        cerebro.ArchivadoEn = null;
        cerebro.ArchivadoPor = null;
        cerebro.Version++;
        audit.Write(db, actor.UsuarioId, "cerebro.restaurar", nameof(Cerebro), cerebro.Id, previousValue: new { slug = slugAnterior },
            newValue: new { cerebro.Slug, cerebro.Nombre }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<CerebroDetalleDto>.Conflict(MensajeConflicto);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroDetalleDto>.Conflict("Otra persona tomo el identificador del cerebro. Intenta de nuevo.");
        }
        return CerebroResultado<CerebroDetalleDto>.Ok((await DetalleAsync(db, b => b.Id == cerebro.Id, ct))!);
    }

    public async Task<CerebroResultado<CerebroDetalleDto>> DuplicarAsync(string slug, string? nuevoNombre, CerebroActor actor,
        CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<CerebroDetalleDto>.Forbidden(CerebroComun.MensajeSinPermiso); }
        var limpio = CerebroSlug.Limpiar(slug);
        using var db = dbFactory.Create();
        var origen = limpio is null
            ? null
            : await db.Cerebros.AsNoTracking().FirstOrDefaultAsync(b => b.Slug == limpio && b.ArchivadoEn == null, ct);
        if (origen is null) { return CerebroResultado<CerebroDetalleDto>.NotFound($"No existe el cerebro '{slug}'."); }
        var (nombreLimpio, _, error) = LimpiarNombreYDescripcion(
            string.IsNullOrWhiteSpace(nuevoNombre) ? CerebroComun.Recortar("Copia de " + origen.Nombre, MaxNombreLength) : nuevoNombre, null);
        if (error is not null) { return CerebroResultado<CerebroDetalleDto>.Invalid(error); }

        var categoriaId = origen.CategoriaId is { } cat && await CategoriaActivaAsync(db, cat, ct) ? origen.CategoriaId : null;
        var copia = new Cerebro
        {
            TenantId = actor.TenantId,
            Slug = await CerebroComun.SlugUnicoAsync(db, nombreLimpio!, ct),
            Nombre = nombreLimpio!,
            Descripcion = origen.Descripcion,
            CategoriaId = categoriaId,
            CreadoPorNombre = CerebroComun.Recortar(actor.Nombre, 150)
        };
        db.Cerebros.Add(copia);
        var notas = await db.CerebroNotas.AsNoTracking().Where(n => n.CerebroId == origen.Id && n.ArchivadoEn == null).ToListAsync(ct);
        var usuario = CerebroComun.Recortar(actor.Nombre, 150);
        foreach (var n in notas)
        {
            var nota = new CerebroNota
            {
                TenantId = actor.TenantId,
                CerebroId = copia.Id,
                Titulo = n.Titulo,
                TituloClave = n.TituloClave,
                Cuerpo = n.Cuerpo,
                AutorUsuarioId = actor.UsuarioId,
                AutorNombre = usuario,
                ActualizadoPorNombre = usuario,
                ImportadoDe = n.ImportadoDe,
                Carpeta = n.Carpeta
            };
            db.CerebroNotas.Add(nota);
            CerebroComun.AgregarEnlaces(db, nota);
        }
        audit.Write(db, actor.UsuarioId, "cerebro.duplicar", nameof(Cerebro), copia.Id, previousValue: null,
            newValue: new { origen = origen.Slug, copia.Slug, notas = notas.Count }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            // Un solo SaveChanges = una transaccion (cerebro + notas + enlaces + auditoria).
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroDetalleDto>.Conflict("Otra persona creo un cerebro con el mismo identificador. Intenta de nuevo.");
        }
        return CerebroResultado<CerebroDetalleDto>.Ok((await DetalleAsync(db, b => b.Id == copia.Id, ct))!);
    }

    // ------------------------------------------------------------------ categorias

    public async Task<IReadOnlyList<CerebroCategoriaDto>> ListarCategoriasAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var conteos = await db.Cerebros.AsNoTracking()
            .Where(b => b.ArchivadoEn == null && b.CategoriaId != null)
            .GroupBy(b => b.CategoriaId!.Value)
            .Select(g => new { Id = g.Key, Total = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Total, ct);
        var filas = await db.CerebroCategorias.AsNoTracking()
            .Where(c => c.ArchivadoEn == null)
            .OrderBy(c => c.Orden).ThenBy(c => c.Nombre)
            .ToListAsync(ct);
        return filas.Select(c => new CerebroCategoriaDto(c.Id, c.Nombre, c.Color, c.Orden, conteos.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task<CerebroResultado<CerebroCategoriaDto>> GuardarCategoriaAsync(Guid? id, string nombre, string? color, CerebroActor actor,
        CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroCategoriaDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<CerebroCategoriaDto>.Forbidden(CerebroComun.MensajeSinPermiso); }
        var limpio = Espacios().Replace((nombre ?? string.Empty).Trim(), " ");
        if (limpio.Length == 0) { return CerebroResultado<CerebroCategoriaDto>.Invalid("El nombre de la categoria es obligatorio."); }
        if (limpio.Length > MaxCategoriaNombreLength)
        {
            return CerebroResultado<CerebroCategoriaDto>.Invalid($"La categoria admite maximo {MaxCategoriaNombreLength} caracteres.");
        }
        var colorLimpio = string.IsNullOrWhiteSpace(color) ? null : color.Trim();
        if (colorLimpio is not null && !PatronColor().IsMatch(colorLimpio))
        {
            return CerebroResultado<CerebroCategoriaDto>.Invalid("El color debe tener la forma #RRGGBB.");
        }

        using var db = dbFactory.Create();
        var minusculas = limpio.ToLowerInvariant();
        if (await db.CerebroCategorias.AnyAsync(c => c.ArchivadoEn == null && c.Nombre.ToLower() == minusculas && c.Id != (id ?? Guid.Empty), ct))
        {
            return CerebroResultado<CerebroCategoriaDto>.Conflict($"Ya existe la categoria '{limpio}'.");
        }

        CerebroCategoria categoria;
        object? antes = null;
        if (id is { } catId)
        {
            var encontrada = await db.CerebroCategorias.FirstOrDefaultAsync(c => c.Id == catId && c.ArchivadoEn == null, ct);
            if (encontrada is null) { return CerebroResultado<CerebroCategoriaDto>.NotFound("La categoria no existe."); }
            categoria = encontrada;
            antes = new { categoria.Nombre, categoria.Color };
            categoria.Nombre = limpio;
            categoria.Color = colorLimpio;
        }
        else
        {
            var max = await db.CerebroCategorias.Where(c => c.ArchivadoEn == null).Select(c => (int?)c.Orden).MaxAsync(ct) ?? 0;
            categoria = new CerebroCategoria { TenantId = actor.TenantId, Nombre = limpio, Color = colorLimpio, Orden = max + 1 };
            db.CerebroCategorias.Add(categoria);
        }
        audit.Write(db, actor.UsuarioId, id is null ? "cerebro.categoria.crear" : "cerebro.categoria.editar", nameof(CerebroCategoria), categoria.Id,
            previousValue: antes, newValue: new { categoria.Nombre, categoria.Color }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroCategoriaDto>.Conflict($"Ya existe la categoria '{limpio}'.");
        }
        var cerebros = await db.Cerebros.CountAsync(b => b.ArchivadoEn == null && b.CategoriaId == categoria.Id, ct);
        return CerebroResultado<CerebroCategoriaDto>.Ok(new CerebroCategoriaDto(categoria.Id, categoria.Nombre, categoria.Color, categoria.Orden, cerebros));
    }

    public async Task<CerebroResultado<bool>> ArchivarCategoriaAsync(Guid id, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<bool>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.EsAdmin) { return CerebroResultado<bool>.Forbidden("Solo el administrador de la agencia archiva categorias."); }
        using var db = dbFactory.Create();
        var categoria = await db.CerebroCategorias.FirstOrDefaultAsync(c => c.Id == id && c.ArchivadoEn == null, ct);
        if (categoria is null) { return CerebroResultado<bool>.NotFound("La categoria no existe."); }
        categoria.ArchivadoEn = DateTimeOffset.UtcNow;
        categoria.ArchivadoPor = actor.UsuarioId;
        // Incluye los cerebros archivados: si se restauran no deben apuntar a una categoria archivada.
        var cerebros = await db.Cerebros.Where(b => b.CategoriaId == id).ToListAsync(ct);
        foreach (var b in cerebros)
        {
            b.CategoriaId = null;
            b.Version++;
        }
        audit.Write(db, actor.UsuarioId, "cerebro.categoria.archivar", nameof(CerebroCategoria), categoria.Id, previousValue: null,
            newValue: new { categoria.Nombre, cerebrosSinCategoria = cerebros.Count }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            // Un solo SaveChanges = una transaccion.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<bool>.Conflict("Otra persona modifico un cerebro de la categoria. Intenta de nuevo.");
        }
        return CerebroResultado<bool>.Ok(true);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<List<CerebroTarjetaDto>> TarjetasAsync(IApplicationDbContext db, IQueryable<Cerebro> query, CancellationToken ct)
    {
        var filas = await query
            .Select(b => new
            {
                b.Id,
                b.Slug,
                b.Nombre,
                b.Descripcion,
                b.CategoriaId,
                CategoriaNombre = b.Categoria != null && b.Categoria.ArchivadoEn == null ? b.Categoria.Nombre : null,
                CategoriaColor = b.Categoria != null && b.Categoria.ArchivadoEn == null ? b.Categoria.Color : null,
                Actualizado = b.UpdatedAt ?? b.CreatedAt,
                b.Bloqueado,
                b.ArchivadoEn
            })
            .ToListAsync(ct);
        if (filas.Count == 0) { return new List<CerebroTarjetaDto>(); }

        var ids = filas.Select(r => r.Id).ToList();
        var notas = await db.CerebroNotas.AsNoTracking()
            .Where(n => ids.Contains(n.CerebroId) && n.ArchivadoEn == null)
            .GroupBy(n => n.CerebroId)
            .Select(g => new { CerebroId = g.Key, Total = g.Count() })
            .ToDictionaryAsync(x => x.CerebroId, x => x.Total, ct);
        return filas
            .Select(r => new CerebroTarjetaDto(r.Id, r.Slug, r.Nombre, r.Descripcion, r.CategoriaNombre is null ? null : r.CategoriaId,
                r.CategoriaNombre, r.CategoriaColor, notas.GetValueOrDefault(r.Id), r.Actualizado, r.Bloqueado, r.ArchivadoEn))
            .ToList();
    }

    private static async Task<CerebroDetalleDto?> DetalleAsync(IApplicationDbContext db, System.Linq.Expressions.Expression<Func<Cerebro, bool>> filtro,
        CancellationToken ct)
    {
        var b = await db.Cerebros.AsNoTracking().Include(x => x.Categoria).FirstOrDefaultAsync(filtro, ct);
        if (b is null) { return null; }
        var categoria = b.Categoria is { ArchivadoEn: null } c ? c : null;
        return new CerebroDetalleDto(b.Id, b.Slug, b.Nombre, b.Descripcion, categoria?.Id, categoria?.Nombre, categoria?.Color, b.Version,
            b.Bloqueado, b.PlantillaOrigenId, b.CreadoPorNombre);
    }

    private static Task<bool> CategoriaActivaAsync(IApplicationDbContext db, Guid id, CancellationToken ct)
        => db.CerebroCategorias.AnyAsync(c => c.Id == id && c.ArchivadoEn == null, ct);

    private static (string? Nombre, string? Descripcion, string? Error) LimpiarNombreYDescripcion(string? nombre, string? descripcion)
    {
        var nombreLimpio = Espacios().Replace((nombre ?? string.Empty).Trim(), " ");
        if (nombreLimpio.Length == 0) { return (null, null, "El nombre es obligatorio."); }
        if (nombreLimpio.Length > MaxNombreLength) { return (null, null, $"El nombre admite maximo {MaxNombreLength} caracteres."); }
        var desc = string.IsNullOrWhiteSpace(descripcion) ? null : descripcion.Trim();
        if (desc is { Length: > MaxDescripcionLength }) { return (null, null, $"La descripcion admite maximo {MaxDescripcionLength} caracteres."); }
        return (nombreLimpio, desc, null);
    }
}
