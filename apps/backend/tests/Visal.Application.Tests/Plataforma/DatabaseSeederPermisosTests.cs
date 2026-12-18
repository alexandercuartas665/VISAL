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
/// IMP-89 (Capa 20 Ola 2 recortada, hallazgo H1): el seeder de desarrollo no concede el permiso de acceso de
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

    // U4 (Capa 8 Ola 8): cuenta e2e solo en la base de desarrollo de urgencias, rol minimo sin permisos de Urgencias.
    private static async Task<(VisalDbContext Db, DatabaseSeeder Seeder, Sucursal Scl)> MontarConSedeAsync()
    {
        var (db, seeder) = Montar();
        var tenant = await db.Tenants.SingleAsync();
        var scl = new Sucursal { TenantId = tenant.Id, Codigo = DatabaseSeeder.E2ESede, Nombre = "SANTIAGO DE CALI", Ciudad = "CALI", Activo = true };
        db.Sucursales.Add(scl);
        await db.SaveChangesAsync();
        return (db, seeder, scl);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("visal_dev")]
    [InlineData("visal")]
    [InlineData("VISAL_URG_DEV")]
    public async Task Cuenta_e2e_no_se_crea_fuera_de_la_base_de_desarrollo_de_urgencias(string? baseDatos)
    {
        var (db, seeder, _) = await MontarConSedeAsync();
        await seeder.EnsureCuentaE2EAsync(baseDatos);
        Assert.False(await db.PlatformUsers.IgnoreQueryFilters().AnyAsync(p => p.Email == DatabaseSeeder.E2EEmail));
        Assert.False(await db.Roles.IgnoreQueryFilters().AnyAsync(r => r.Nombre.StartsWith("E2E") || r.Nombre == DatabaseSeeder.RolMedicoHospitalario || r.Nombre == DatabaseSeeder.RolEnfermeriaHospitalaria));
        Assert.False(await db.PlatformUsers.IgnoreQueryFilters().AnyAsync(p => p.Email.StartsWith("e2e")));
    }

    /// <summary>Capa 9, decision 19: una cuenta por rol de hospitalizacion, sin repetirlas al reiniciar.</summary>
    [Fact]
    public async Task Cuentas_e2e_de_hospitalizacion_con_los_permisos_de_su_rol()
    {
        var (db, seeder, scl) = await MontarConSedeAsync();
        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);
        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);

        Assert.Equal(5, DatabaseSeeder.CuentasHospitalizacion.Length);
        var catalogo = ModuloCatalogo.Todos.Select(m => m.Key).ToHashSet();
        foreach (var c in DatabaseSeeder.CuentasHospitalizacion)
        {
            var tu = await db.TenantUsers.IgnoreQueryFilters().SingleAsync(t => t.Email == c.Email);
            Assert.Equal(TenantRole.Advisor, tu.TenantRole);
            Assert.Equal([scl.Id], await db.TenantUserSucursales.IgnoreQueryFilters().Where(x => x.TenantUserId == tu.Id).Select(x => x.SucursalId).ToListAsync());
            Assert.Equal(c.Permisos.Order(), (await PermisosDeAsync(db, c.Rol)).Order());
            Assert.All(c.Permisos, p => Assert.Contains(p, catalogo));
            Assert.DoesNotContain("hospitalizacion.policy_aprobar", c.Permisos);
        }
        Assert.Equal(["hospitalizacion.limpieza"], await PermisosDeAsync(db, "E2E Servicios Generales"));
    }

    /// <summary>Roles aparte (USUARIO 2026-12-17): conservan lo del rol Atencion y no traen permisos de configurar, aprobar ni autorizar.</summary>
    [Theory]
    [InlineData(DatabaseSeeder.RolMedicoHospitalario, "hospitalizacion.alta_medica", "hospitalizacion.plan_cuidado")]
    [InlineData(DatabaseSeeder.RolEnfermeriaHospitalaria, "hospitalizacion.plan_cuidado", "hospitalizacion.alta_medica")]
    public async Task Roles_aparte_de_urgencias_y_hospitalizacion_solo_con_la_operacion_diaria(string nombre, string propio, string ajeno)
    {
        var (db, seeder, _) = await MontarConSedeAsync();
        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);
        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);

        var rol = await db.Roles.IgnoreQueryFilters().SingleAsync(r => r.Nombre == nombre);
        Assert.False(await db.TenantUsers.IgnoreQueryFilters().AnyAsync(u => u.RolId == rol.Id));
        var permisos = await PermisosDeAsync(db, nombre);
        var catalogo = ModuloCatalogo.Todos.Select(m => m.Key).ToHashSet();
        Assert.All(permisos, p => Assert.Contains(p, catalogo));
        Assert.Superset(new HashSet<string> { "profesionales", "urgencias", "hospitalizacion", propio }, permisos.ToHashSet());
        Assert.DoesNotContain(ajeno, permisos);
        Assert.DoesNotContain(permisos, p => p.StartsWith("cfg-") || p.Contains("aprobar") || p.Contains("autorizar") || p.Contains("sensibles")
            || p.Contains("habilitar") || p.Contains("kpis") || p.Contains("override"));
    }

    /// <summary>USUARIO 2026-12-17 (veredicto ola 6): el no retorno por fuga o abandono lo registran medico y coordinacion, no enfermeria.</summary>
    [Fact]
    public async Task El_no_retorno_lo_registra_el_medico_y_no_enfermeria()
    {
        var (db, seeder, _) = await MontarConSedeAsync();
        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);

        Assert.Contains("hospitalizacion.egreso_no_retorno", await PermisosDeAsync(db, DatabaseSeeder.RolMedicoHospitalario));
        Assert.DoesNotContain("hospitalizacion.egreso_no_retorno", await PermisosDeAsync(db, DatabaseSeeder.RolEnfermeriaHospitalaria));
        Assert.Contains("hospitalizacion.egreso_no_retorno", DatabaseSeeder.CuentasHospitalizacion.Single(c => c.Email.StartsWith("e2e.medico")).Permisos);
        Assert.Contains("hospitalizacion.egreso_no_retorno", DatabaseSeeder.CuentasHospitalizacion.Single(c => c.Email.StartsWith("e2e.coordinacion")).Permisos);
    }

    [Fact]
    public async Task Cuenta_e2e_con_rol_minimo_sin_urgencias_y_solo_la_sede_de_cali()
    {
        var (db, seeder, scl) = await MontarConSedeAsync();
        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);

        var pu = await db.PlatformUsers.IgnoreQueryFilters().SingleAsync(p => p.Email == DatabaseSeeder.E2EEmail);
        Assert.Null(pu.PlatformRole);
        Assert.False(pu.EsGlobal);
        Assert.Equal(PlatformUserStatus.Active, pu.Status);
        var tu = await db.TenantUsers.IgnoreQueryFilters().SingleAsync(t => t.PlatformUserId == pu.Id);
        Assert.Equal(TenantRole.Advisor, tu.TenantRole);
        Assert.Equal([scl.Id], await db.TenantUserSucursales.IgnoreQueryFilters().Where(x => x.TenantUserId == tu.Id).Select(x => x.SucursalId).ToListAsync());
        var rol = await db.Roles.IgnoreQueryFilters().SingleAsync(r => r.Id == tu.RolId);
        Assert.Equal(DatabaseSeeder.E2ERol, rol.Nombre);
        var permisos = await PermisosDeAsync(db, DatabaseSeeder.E2ERol);
        Assert.Equal([DatabaseSeeder.E2EPermiso], permisos);
        Assert.DoesNotContain(permisos, p => p.StartsWith("urgencias", StringComparison.Ordinal) || p.StartsWith("cfg-", StringComparison.Ordinal));

        // El rol Administrador no se lo pisa (tiene rol y no es Owner).
        await seeder.EnsureAdministradorRolAsync();
        Assert.Equal(rol.Id, (await db.TenantUsers.IgnoreQueryFilters().SingleAsync(t => t.PlatformUserId == pu.Id)).RolId);
    }

    [Fact]
    public async Task Cuenta_e2e_idempotente_y_no_revierte_un_rol_ampliado()
    {
        var (db, seeder, _) = await MontarConSedeAsync();
        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);
        var rolId = await db.Roles.IgnoreQueryFilters().Where(r => r.Nombre == DatabaseSeeder.E2ERol).Select(r => r.Id).SingleAsync();
        db.RolPermisos.Add(new RolPermiso { TenantId = (await db.Tenants.SingleAsync()).Id, RolId = rolId, Modulo = "urgencias", Ver = true });
        await db.SaveChangesAsync();

        await seeder.EnsureCuentaE2EAsync(DatabaseSeeder.E2EBaseDatos);
        Assert.Equal(1, await db.PlatformUsers.IgnoreQueryFilters().CountAsync(p => p.Email == DatabaseSeeder.E2EEmail));
        Assert.Equal(1, await db.Roles.IgnoreQueryFilters().CountAsync(r => r.Nombre == DatabaseSeeder.E2ERol));
        Assert.Equal(2, (await PermisosDeAsync(db, DatabaseSeeder.E2ERol)).Count);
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
