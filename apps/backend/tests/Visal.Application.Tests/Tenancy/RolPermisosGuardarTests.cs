using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Tenancy;
using Visal.Application.Tests.Plataforma;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;

namespace Visal.Application.Tests.Tenancy;

/// <summary>
/// IMP-99 (H-C2-1): RolService.SavePermisosAsync exige el permiso (fail-closed, D-4A-1). Sin permiso rechaza y no guarda ni
/// audita; con permiso guarda, pone created_by en las filas y escribe UNA fila de auditoria cfg-roles.permisos.guardar con
/// los modulos antes/despues.
/// </summary>
public sealed class RolPermisosGuardarTests
{
    private static async Task<(PlataformaTestKit Kit, Rol Rol)> RolConPacientesAsync()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var rol = new Rol { TenantId = kit.TenantId, Nombre = "Facturador" };
        kit.Db.Roles.Add(rol);
        kit.Db.RolPermisos.Add(new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "pacientes", Ver = true });
        await kit.Db.SaveChangesAsync();
        kit.Db.ChangeTracker.Clear();
        return (kit, rol);
    }

    [Fact]
    public async Task Sin_permiso_rechaza_y_no_guarda_ni_audita()
    {
        var (kit, rol) = await RolConPacientesAsync();
        var svc = new RolService(kit.Factory, kit.Tenant, new UrgenciasFeature(true));

        var ex = await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.SavePermisosAsync(rol.Id,
            [new PermisoDto("cfg-roles", true, true, true, true)], Guid.NewGuid(), puedeGestionar: false));

        Assert.Equal(RolService.MsgSinPermisoGestionar, ex.Message);
        kit.Db.ChangeTracker.Clear();
        Assert.Equal(["pacientes"], await kit.Db.RolPermisos.AsNoTracking().Where(p => p.RolId == rol.Id).Select(p => p.Modulo).ToListAsync());
        Assert.Empty(await kit.Db.SuperAdminAuditLogs.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Con_permiso_guarda_con_created_by_y_audita_una_fila_con_antes_y_despues()
    {
        var (kit, rol) = await RolConPacientesAsync();
        var actor = Guid.NewGuid();
        var svc = new RolService(kit.Factory, kit.Tenant, new UrgenciasFeature(true));

        await svc.SavePermisosAsync(rol.Id, [
            new PermisoDto("pacientes", true, true, false, false),
            new PermisoDto("ordenes", true, false, false, false),
            new PermisoDto("metricas", false, false, false, false), // sin casillas: no se guarda
        ], actor, puedeGestionar: true);

        kit.Db.ChangeTracker.Clear();
        var filas = await kit.Db.RolPermisos.AsNoTracking().Where(p => p.RolId == rol.Id).ToListAsync();
        Assert.Equal(["ordenes", "pacientes"], filas.Select(f => f.Modulo).Order());
        Assert.All(filas, f => Assert.Equal(actor, f.CreatedBy));

        var audit = Assert.Single(await kit.Db.SuperAdminAuditLogs.AsNoTracking().ToListAsync());
        Assert.Equal(RolService.AccionGuardarPermisos, audit.ActionName);
        Assert.Equal("cfg-roles.permisos.guardar", audit.ActionName);
        Assert.Equal("Rol", audit.EntityName);
        Assert.Equal(rol.Id, audit.EntityId);
        Assert.Equal(kit.TenantId, audit.TenantId);
        Assert.Equal(actor, audit.ActorUserId);
        Assert.Equal(["pacientes"], Modulos(audit.PreviousValue));
        Assert.Equal(["ordenes", "pacientes"], Modulos(audit.NewValue));
        using var nuevo = JsonDocument.Parse(audit.NewValue!);
        Assert.Equal("Facturador", nuevo.RootElement.GetProperty("rol").GetString());
        var pacientes = nuevo.RootElement.GetProperty("modulos").EnumerateArray().Single(m => m.GetProperty("Modulo").GetString() == "pacientes");
        Assert.True(pacientes.GetProperty("Crear").GetBoolean());
    }

    private static List<string> Modulos(string? json)
    {
        using var doc = JsonDocument.Parse(json!);
        return doc.RootElement.GetProperty("modulos").EnumerateArray().Select(m => m.GetProperty("Modulo").GetString()!).ToList();
    }
}
