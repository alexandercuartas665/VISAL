using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Common.Auth;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;

namespace Visal.Application.Tests.Plataforma;

/// <summary>
/// IMP-88 (Capa 20 Ola 2 recortada, hallazgo H1): el seeder de desarrollo no concede el permiso de acceso de
/// emergencia (break-the-glass) ni al rol Administrador ni al Coordinador demo; sigue concediendo el resto.
/// </summary>
public sealed class DatabaseSeederPermisosTests
{
    private const string Permiso = "historias.acceso_emergencia";

    private static (VisalDbContext Db, DatabaseSeeder Seeder) Montar()
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new VisalDbContext(opts, new SinTenant());
        db.Tenants.Add(new Tenant { Id = Guid.NewGuid(), Name = "Demo", Kind = TenantKind.Demo });
        db.SaveChanges();
        return (db, new DatabaseSeeder(db, new HasherFalso(), NullLogger<DatabaseSeeder>.Instance));
    }

    private static async Task<List<string>> PermisosDeAsync(VisalDbContext db, string rol)
    {
        var id = await db.Roles.IgnoreQueryFilters().Where(r => r.Nombre == rol).Select(r => r.Id).SingleAsync();
        return await db.RolPermisos.IgnoreQueryFilters().Where(p => p.RolId == id).Select(p => p.Modulo).ToListAsync();
    }

    [Fact]
    public async Task Administrador_no_recibe_el_acceso_de_emergencia_ni_saltar_orden()
    {
        var (db, seeder) = Montar();
        await seeder.EnsureAdministradorRolAsync();
        var permisos = await PermisosDeAsync(db, "Administrador");
        Assert.DoesNotContain(Permiso, permisos);
        Assert.DoesNotContain("atencion.saltar-orden", permisos);
        Assert.Contains("plataforma.accesos_emergencia.revisar", permisos);
        Assert.Equal(ModuloCatalogo.Todos.Count - 2, permisos.Count);
    }

    [Fact]
    public async Task Coordinador_demo_no_recibe_el_acceso_de_emergencia()
    {
        var (db, seeder) = Montar();
        await seeder.EnsureVisalRealUsersAsync();
        var permisos = await PermisosDeAsync(db, "Coordinador");
        Assert.DoesNotContain(Permiso, permisos);
        Assert.Equal(ModuloCatalogo.Todos.Count - 1, permisos.Count);
    }

    private sealed class SinTenant : ITenantContext
    {
        public Guid? TenantId => null;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }

    private sealed class HasherFalso : IPasswordHasher
    {
        public string Hash(string password) => "x";
        public bool Verify(string hash, string password) => false;
    }
}
