using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class CatalogoTipoServicioService(IApplicationDbContextFactory dbFactory, ITenantContext tenant)
    : ICatalogoTipoServicioService
{
    private static string NormalizarCodigo(string? c)
    {
        if (string.IsNullOrWhiteSpace(c)) { throw new InvalidOperationException("Codigo es obligatorio."); }
        return c.Trim().ToUpperInvariant();
    }

    public async Task<IReadOnlyList<CatalogoTipoServicioDto>> ListarAsync(bool incluirInactivos = false, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.CatalogosTipoServicio.AsNoTracking();
        if (!incluirInactivos) { q = q.Where(x => x.Activo); }
        var rows = await q.ToListAsync(ct);
        return rows
            .OrderBy(r => r.Orden).ThenBy(r => r.Codigo, StringComparer.OrdinalIgnoreCase)
            .Select(r => new CatalogoTipoServicioDto(r.Id, r.Codigo, r.Nombre, r.Orden, r.Activo, r.TipoArchivoRips,
                r.LimiteDiasPrimeraSesion, r.LimiteHorasSesionesSiguientes, r.PatronCierre, r.HorasLimiteCierre, r.PermiteDescartarHc))
            .ToList();
    }

    public async Task<CatalogoTipoServicioDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var r = await db.CatalogosTipoServicio.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return r is null ? null : new CatalogoTipoServicioDto(r.Id, r.Codigo, r.Nombre, r.Orden, r.Activo, r.TipoArchivoRips,
            r.LimiteDiasPrimeraSesion, r.LimiteHorasSesionesSiguientes, r.PatronCierre, r.HorasLimiteCierre, r.PermiteDescartarHc);
    }

    public async Task<CatalogoTipoServicioDto> GuardarAsync(GuardarTipoServicioRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        var codigo = NormalizarCodigo(req.Codigo);
        var nombre = (req.Nombre ?? "").Trim();
        if (nombre.Length == 0) { throw new InvalidOperationException("Nombre es obligatorio."); }

        CatalogoTipoServicio? entity;
        if (req.Id is Guid gid)
        {
            entity = await db.CatalogosTipoServicio.FirstOrDefaultAsync(x => x.Id == gid, ct);
            if (entity is null) { throw new InvalidOperationException("Tipo de servicio no encontrado."); }
        }
        else
        {
            var duplicado = await db.CatalogosTipoServicio.AsNoTracking()
                .AnyAsync(x => x.Codigo == codigo, ct);
            if (duplicado) { throw new InvalidOperationException($"Ya existe un tipo con codigo '{codigo}'."); }
            entity = new CatalogoTipoServicio { TenantId = tid };
            db.CatalogosTipoServicio.Add(entity);
        }
        entity.Codigo = codigo;
        entity.Nombre = nombre;
        entity.Orden = req.Orden;
        entity.Activo = req.Activo;
        entity.TipoArchivoRips = string.IsNullOrWhiteSpace(req.TipoArchivoRips) ? null : req.TipoArchivoRips.Trim().ToUpperInvariant();
        // Limites de tiempo: un valor <= 0 equivale a "sin limite" (null), para no confundir
        // "0 dias" con control estricto accidental.
        entity.LimiteDiasPrimeraSesion = req.LimiteDiasPrimeraSesion is int d && d > 0 ? d : null;
        entity.LimiteHorasSesionesSiguientes = req.LimiteHorasSesionesSiguientes is int h && h > 0 ? h : null;
        // Patron de cierre: solo valores conocidos (null = comportamiento historico).
        var patron = (req.PatronCierre ?? "").Trim().ToUpperInvariant();
        entity.PatronCierre = PatronCierreHc.Todos.Contains(patron) ? patron : null;
        entity.HorasLimiteCierre = req.HorasLimiteCierre is int hc && hc > 0 ? hc : null;
        if (entity.PatronCierre == PatronCierreHc.HorasAtencion && entity.HorasLimiteCierre is null)
        {
            throw new InvalidOperationException("El patron 'Horas desde la atencion' requiere las horas maximas.");
        }
        entity.PermiteDescartarHc = req.PermiteDescartarHc; // IMP-110
        await db.SaveChangesAsync(ct);
        return new CatalogoTipoServicioDto(entity.Id, entity.Codigo, entity.Nombre, entity.Orden, entity.Activo, entity.TipoArchivoRips,
            entity.LimiteDiasPrimeraSesion, entity.LimiteHorasSesionesSiguientes, entity.PatronCierre, entity.HorasLimiteCierre, entity.PermiteDescartarHc);
    }

    public async Task<bool> EliminarAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.CatalogosTipoServicio.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) { return false; }
        // Verificar que no este referenciado en servicios_contrato ni asignaciones.
        var usado = await db.ServiciosContrato.AnyAsync(s => s.Modulo == e.Codigo, ct)
                 || await db.Asignaciones.AnyAsync(a => a.Modulo == e.Codigo || a.TipoServicio == e.Codigo, ct);
        if (usado)
        { throw new InvalidOperationException("No se puede borrar: hay servicios o asignaciones que usan este tipo. Desactivalo en su lugar."); }
        db.CatalogosTipoServicio.Remove(e);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
