using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Microsoft.EntityFrameworkCore;

namespace Visal.Application.Tenancy;

public sealed class RolService : IRolService
{
    // Ola 4c estabilizacion (P0): contexto CORTO por operacion (using var db = _dbFactory.Create();)
    // en vez del IApplicationDbContext scoped. Roles/permisos se leen en el login y en cada render
    // de menu, puntos donde se solapaba con otras lecturas -> "second operation".
    private readonly IApplicationDbContextFactory _dbFactory;
    private readonly ITenantContext _tenant;
    private readonly IUrgenciasFeature _urgencias;
    private readonly IHospitalizacionFeature? _hospitalizacion;

    public RolService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IUrgenciasFeature urgencias,
        IHospitalizacionFeature? hospitalizacion = null)
    {
        _dbFactory = dbFactory;
        _tenant = tenant;
        _urgencias = urgencias;
        _hospitalizacion = hospitalizacion;
    }

    public async Task<IReadOnlyList<RolDto>> ListAsync(CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        return await db.Roles.AsNoTracking().OrderBy(r => r.Nombre)
            .Select(r => new RolDto(r.Id, r.Nombre, r.Descripcion, r.Activo)).ToListAsync(ct);
    }

    public async Task<RolDetailDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var r = await db.Roles.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) { return null; }
        var permisos = await db.RolPermisos.AsNoTracking().Where(p => p.RolId == id)
            .Select(p => new PermisoDto(p.Modulo, p.Ver, p.Crear, p.Editar, p.Eliminar)).ToListAsync(ct);
        return new RolDetailDto(r.Id, r.Nombre, r.Descripcion, r.Activo, permisos);
    }

    public async Task<RolDto?> SaveAsync(Guid? id, string nombre, string? descripcion, bool activo, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        nombre = (nombre ?? "").Trim();
        if (nombre.Length == 0) { throw new InvalidOperationException("El nombre del rol es obligatorio."); }
        Rol e;
        if (id is Guid gid)
        {
            e = await db.Roles.FirstOrDefaultAsync(x => x.Id == gid, ct) ?? throw new InvalidOperationException("Rol no encontrado.");
            if (await db.Roles.AnyAsync(x => x.Nombre == nombre && x.Id != gid, ct)) { throw new InvalidOperationException($"Ya existe el rol '{nombre}'."); }
        }
        else
        {
            if (_tenant.TenantId is not Guid tid) { return null; }
            if (await db.Roles.AnyAsync(x => x.Nombre == nombre, ct)) { throw new InvalidOperationException($"Ya existe el rol '{nombre}'."); }
            e = new Rol { TenantId = tid };
            db.Roles.Add(e);
        }
        e.Nombre = nombre; e.Descripcion = descripcion?.Trim(); e.Activo = activo;
        await db.SaveChangesAsync(ct);
        return new RolDto(e.Id, e.Nombre, e.Descripcion, e.Activo);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var e = await db.Roles.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (e is null) { return false; }
        db.Roles.Remove(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>IMP-99: accion de auditoria del guardado de permisos de un rol.</summary>
    public const string AccionGuardarPermisos = "cfg-roles.permisos.guardar";

    /// <summary>IMP-99: texto del rechazo sin permiso (mismo formato del gate de pagina).</summary>
    public const string MsgSinPermisoGestionar = "No tienes el permiso \"Roles y Permisos\" (cfg-roles). Pidelo al administrador de la entidad.";

    public async Task SavePermisosAsync(Guid rolId, IReadOnlyList<PermisoDto> permisos, Guid actor, bool puedeGestionar, CancellationToken ct = default)
    {
        // IMP-99 (H-C2-1, D-4A-1): fail-closed. Sin permiso no se lee ni se escribe nada.
        if (!puedeGestionar) { throw new UnauthorizedAccessException(MsgSinPermisoGestionar); }
        using var db = _dbFactory.Create();
        var rol = await db.Roles.FirstOrDefaultAsync(x => x.Id == rolId, ct);
        if (rol is null) { return; }
        var tenant = rol.TenantId;
        var existing = await db.RolPermisos.Where(p => p.RolId == rolId).ToListAsync(ct);
        var antes = Foto(existing);
        // IMP-106: con Urgencias apagado la pantalla no muestra sus casillas; las filas urgencias.* / ubicaciones.* que el
        // rol ya tenia se CONSERVAN tal cual (no se borran ni se reescriben) y lo que llegue con esas claves se ignora.
        // Capa 9: igual para las claves de Hospitalizacion con su propio interruptor.
        List<RolPermiso> ocultas = existing.Where(p => !ModulosHospitalarios.Muestra(_urgencias, _hospitalizacion, p.Modulo)).ToList();
        // D-C23-2: se mantiene "borrar y recrear" las filas visibles del rol.
        db.RolPermisos.RemoveRange(existing.Except(ocultas));
        var nuevas = new List<RolPermiso>();
        foreach (var p in permisos.Where(p => (p.Ver || p.Crear || p.Editar || p.Eliminar) && ModulosHospitalarios.Muestra(_urgencias, _hospitalizacion, p.Modulo)))
        {
            var fila = new RolPermiso
            {
                TenantId = tenant, RolId = rolId, Modulo = p.Modulo,
                Ver = p.Ver, Crear = p.Crear, Editar = p.Editar, Eliminar = p.Eliminar,
                CreatedBy = actor == Guid.Empty ? null : actor,
            };
            nuevas.Add(fila);
            db.RolPermisos.Add(fila);
        }
        // B2: la auditoria entra en el MISMO SaveChanges (una transaccion): si falla, no se guarda nada.
        db.SuperAdminAuditLogs.Add(new SuperAdminAuditLog
        {
            ActorUserId = actor,
            ActorType = Visal.Domain.Enums.AuditActorType.Human,
            ActionName = AccionGuardarPermisos,
            EntityName = "Rol",
            EntityId = rolId,
            TenantId = tenant,
            PreviousValue = System.Text.Json.JsonSerializer.Serialize(new { rol = rol.Nombre, modulos = antes }),
            NewValue = System.Text.Json.JsonSerializer.Serialize(new { rol = rol.Nombre, modulos = Foto(ocultas.Concat(nuevas)) }),
        });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Modulos del rol ordenados con sus cuatro casillas, para el antes/despues de la auditoria.</summary>
    private static List<PermisoDto> Foto(IEnumerable<RolPermiso> filas) => filas
        .OrderBy(p => p.Modulo, StringComparer.Ordinal)
        .Select(p => new PermisoDto(p.Modulo, p.Ver, p.Crear, p.Editar, p.Eliminar))
        .ToList();
}
