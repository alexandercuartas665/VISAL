using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.GobiernoClinico;

/// <summary>
/// Doc 4 secciones 3.1 y 5.10: aprobadores clinicos por ambito y sede. Trabaja con <c>TenantUser.Id</c> directo (el
/// buscador lista usuarios del tenant), sin traduccion. Nunca DELETE: se inactiva con motivo. Auditado.
/// </summary>
public sealed class AprobadorClinicoService(
    IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAmbitoAprobacionRegistry ambitos, IAuditWriter audit) : IAprobadorClinicoService
{
    public const int AmbitoMaxLength = 100;
    public const int CargoMaxLength = 200;

    public async Task<IReadOnlyList<AprobadorClinicoDto>> ListarAsync(string? ambito, Guid? sucursalId, bool incluirInactivos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.AprobadoresClinicos.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(ambito)) { q = q.Where(a => a.Ambito == ambito.Trim()); }
        if (sucursalId is Guid s) { q = q.Where(a => a.SucursalId == s || a.SucursalId == null); }
        if (!incluirInactivos) { q = q.Where(a => a.Activo); }
        var filas = await q.Select(a => new
        {
            a.Id, a.SucursalId, SucursalNombre = a.Sucursal != null ? a.Sucursal.Nombre : null, a.UsuarioId,
            Nombre = a.Usuario != null && a.Usuario.PlatformUser != null ? a.Usuario.PlatformUser.DisplayName : null,
            Email = a.Usuario != null ? a.Usuario.Email : null, a.Ambito, a.Cargo, a.Activo,
        }).ToListAsync(ct);
        return filas
            .Select(f => new AprobadorClinicoDto(f.Id, f.SucursalId, f.SucursalNombre, f.UsuarioId, NombreDe(f.Nombre, f.Email), f.Ambito, f.Cargo, f.Activo))
            .OrderBy(a => a.Ambito, StringComparer.Ordinal).ThenBy(a => a.SucursalNombre ?? "").ThenBy(a => a.UsuarioNombre, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<AprobadorClinicoDto> GuardarAsync(AprobadorClinicoDto dto, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para guardar el aprobador."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException("Sin usuario activo para guardar el aprobador."); }
        var ambito = (dto.Ambito ?? "").Trim().ToLowerInvariant();
        if (ambito.Length == 0) { throw new InvalidOperationException("Indica el ambito que aprueba."); }
        if (ambito.Length > AmbitoMaxLength) { throw new InvalidOperationException($"El ambito admite maximo {AmbitoMaxLength} caracteres."); }
        var cargo = string.IsNullOrWhiteSpace(dto.Cargo) ? null : dto.Cargo.Trim();
        if (cargo?.Length > CargoMaxLength) { throw new InvalidOperationException($"El cargo admite maximo {CargoMaxLength} caracteres."); }

        using var db = dbFactory.Create();
        if (!await db.TenantUsers.AnyAsync(t => t.Id == dto.UsuarioId && t.Status == PlatformUserStatus.Active, ct))
        {
            throw new InvalidOperationException("El usuario no existe o no esta activo en esta empresa.");
        }
        if (dto.SucursalId is Guid suc && !await db.Sucursales.AnyAsync(s => s.Id == suc, ct))
        {
            throw new InvalidOperationException("La sede no existe en esta empresa.");
        }
        if (await db.AprobadoresClinicos.AnyAsync(a => a.Id != dto.Id && a.UsuarioId == dto.UsuarioId && a.Ambito == ambito && a.SucursalId == dto.SucursalId, ct))
        {
            throw new InvalidOperationException("Ese usuario ya es aprobador de ese ambito en esa sede (si esta inactivo, editalo y activalo).");
        }

        AprobadorClinico fila;
        object? antes = null;
        if (dto.Id == Guid.Empty)
        {
            fila = new AprobadorClinico { TenantId = tid };
            db.AprobadoresClinicos.Add(fila);
        }
        else
        {
            fila = await db.AprobadoresClinicos.FirstOrDefaultAsync(a => a.Id == dto.Id, ct)
                ?? throw new InvalidOperationException("El aprobador no existe.");
            antes = Foto(fila);
        }
        fila.UsuarioId = dto.UsuarioId;
        fila.SucursalId = dto.SucursalId;
        fila.Ambito = ambito;
        fila.Cargo = cargo;
        fila.Activo = dto.Activo;
        audit.Write(db, actor, "gobierno_clinico.aprobador_guardar", nameof(AprobadorClinico), fila.Id, antes, Foto(fila), tenantId: tid);
        await db.SaveChangesAsync(ct);
        return (await ListarAsync(null, null, true, ct)).First(a => a.Id == fila.Id);
    }

    public async Task InactivarAsync(Guid id, string motivo, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para inactivar el aprobador."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException("Sin usuario activo para inactivar el aprobador."); }
        if (string.IsNullOrWhiteSpace(motivo)) { throw new InvalidOperationException("Indica el motivo para inactivar al aprobador."); }
        using var db = dbFactory.Create();
        var fila = await db.AprobadoresClinicos.FirstOrDefaultAsync(a => a.Id == id, ct) ?? throw new InvalidOperationException("El aprobador no existe.");
        if (!fila.Activo) { return; }
        var antes = Foto(fila);
        fila.Activo = false;
        audit.Write(db, actor, "gobierno_clinico.aprobador_inactivar", nameof(AprobadorClinico), fila.Id, antes, Foto(fila), tenantId: tid, reason: motivo.Trim());
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<string>> ListarAmbitosAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var usados = await db.AprobadoresClinicos.AsNoTracking().Select(a => a.Ambito).Distinct().ToListAsync(ct);
        return ambitos.Ambitos.Concat(usados).Distinct(StringComparer.Ordinal).OrderBy(a => a, StringComparer.Ordinal).ToList();
    }

    public async Task<IReadOnlyList<UsuarioTenantOpcion>> ListarUsuariosAsync(string? texto, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.TenantUsers.AsNoTracking().Where(t => t.Status == PlatformUserStatus.Active);
        if (!string.IsNullOrWhiteSpace(texto))
        {
            var t = texto.Trim().ToLower();
            q = q.Where(u => u.Email.ToLower().Contains(t) || (u.PlatformUser != null && u.PlatformUser.DisplayName != null && u.PlatformUser.DisplayName.ToLower().Contains(t)));
        }
        var filas = await q.Select(u => new { u.Id, Nombre = u.PlatformUser != null ? u.PlatformUser.DisplayName : null, u.Email }).Take(50).ToListAsync(ct);
        return filas.Select(f => new UsuarioTenantOpcion(f.Id, NombreDe(f.Nombre, f.Email), f.Email))
            .OrderBy(u => u.Nombre, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string NombreDe(string? nombre, string? email) => string.IsNullOrWhiteSpace(nombre) ? email ?? "(sin nombre)" : nombre.Trim();

    private static object Foto(AprobadorClinico a) => new { a.UsuarioId, a.SucursalId, a.Ambito, a.Cargo, a.Activo };
}
