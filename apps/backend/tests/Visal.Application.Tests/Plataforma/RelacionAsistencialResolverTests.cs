using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Plataforma;

/// <summary>Capa 20 Ola 1 (D4): fuentes de la relacion asistencial en orden, cache y aislamiento.</summary>
public sealed class RelacionAsistencialResolverTests
{
    private static PlataformaTestKit Kit(string? db = null, Guid? tenant = null) =>
        new(tenant ?? PlataformaTestKit.TenantA, db ?? Guid.NewGuid().ToString());

    [Fact]
    public async Task Turno_de_asignacion_sin_cierre_da_relacion()
    {
        var kit = Kit();
        var prof = kit.Profesional();
        var u = kit.PlatformUser();
        kit.Miembro(u.Id, profesionalId: prof.Id);
        var pac = kit.Paciente("111");
        var turno = kit.Turno(pac.Id, prof.Id);

        var r = await kit.Resolver.ResolverAsync(u.Id, pac.Id);
        Assert.True(r.TieneRelacion);
        Assert.Equal($"asignacion_turno:{turno.Id}", r.Fuente);
    }

    [Fact]
    public async Task Turno_con_cierre_de_periodo_no_cuenta()
    {
        var kit = Kit();
        var prof = kit.Profesional();
        var u = kit.PlatformUser();
        kit.Miembro(u.Id, profesionalId: prof.Id);
        var pac = kit.Paciente("112");
        kit.Turno(pac.Id, prof.Id, cierrePeriodoId: Guid.NewGuid());
        // Turno activo de OTRO paciente tampoco cuenta.
        kit.Turno(kit.Paciente("113").Id, prof.Id);

        var r = await kit.Resolver.ResolverAsync(u.Id, pac.Id);
        Assert.False(r.TieneRelacion);
        Assert.Null(r.Fuente);
    }

    [Fact]
    public async Task Participante_activo_de_episodio_da_relacion_y_el_cerrado_no()
    {
        var kit = Kit();
        var prof = kit.Profesional();
        var u = kit.PlatformUser();
        kit.Miembro(u.Id, profesionalId: prof.Id);
        var pac = kit.Paciente("114");
        var pac2 = kit.Paciente("115");
        var activo = kit.Participante(pac.Id, prof.Id);
        kit.Participante(pac2.Id, prof.Id, hasta: DateTimeOffset.UtcNow);

        Assert.Equal($"episodio_participante:{activo.Id}", (await kit.Resolver.ResolverAsync(u.Id, pac.Id)).Fuente);
        Assert.False((await kit.Resolver.ResolverAsync(u.Id, pac2.Id)).TieneRelacion);
    }

    [Fact]
    public async Task Owner_admin_permiso_revisar_y_superadmin()
    {
        var kit = Kit();
        var pac = kit.Paciente("116");
        var owner = kit.PlatformUser(); kit.Miembro(owner.Id, TenantRole.Owner);
        var admin = kit.PlatformUser(); kit.Miembro(admin.Id, TenantRole.Admin);
        var rol = new Rol { TenantId = kit.TenantId, Nombre = "Auditor" };
        kit.Db.Roles.Add(rol);
        kit.Db.RolPermisos.Add(new RolPermiso { TenantId = kit.TenantId, RolId = rol.Id, Modulo = "historias.revisar", Ver = true });
        kit.Db.SaveChanges();
        var auditor = kit.PlatformUser(); kit.Miembro(auditor.Id, rolId: rol.Id);
        var asesor = kit.PlatformUser(); kit.Miembro(asesor.Id);
        var superAdmin = kit.PlatformUser(rol: PlatformRole.SuperAdmin); // sin membresia en el tenant
        var extrano = kit.PlatformUser();                                // ni membresia ni rol de plataforma

        Assert.Equal("rol:Owner", (await kit.Resolver.ResolverAsync(owner.Id, pac.Id)).Fuente);
        Assert.Equal("rol:Admin", (await kit.Resolver.ResolverAsync(admin.Id, pac.Id)).Fuente);
        Assert.Equal("permiso:historias.revisar", (await kit.Resolver.ResolverAsync(auditor.Id, pac.Id)).Fuente);
        Assert.False((await kit.Resolver.ResolverAsync(asesor.Id, pac.Id)).TieneRelacion);
        Assert.Equal("rol:SuperAdmin", (await kit.Resolver.ResolverAsync(superAdmin.Id, pac.Id)).Fuente);
        Assert.False((await kit.Resolver.ResolverAsync(extrano.Id, pac.Id)).TieneRelacion);
    }

    [Fact]
    public async Task Cache_60s_por_usuario_y_paciente()
    {
        var kit = Kit();
        var prof = kit.Profesional();
        var u = kit.PlatformUser();
        kit.Miembro(u.Id, profesionalId: prof.Id);
        var pac = kit.Paciente("117");
        Assert.False((await kit.Resolver.ResolverAsync(u.Id, pac.Id)).TieneRelacion);
        kit.Turno(pac.Id, prof.Id);
        Assert.False((await kit.Resolver.ResolverAsync(u.Id, pac.Id)).TieneRelacion); // sigue cacheado
        Assert.True((await new RelacionAsistencialResolver(kit.Factory, kit.Tenant, new Microsoft.Extensions.Caching.Memory.MemoryCache(
            new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions())).ResolverAsync(u.Id, pac.Id)).TieneRelacion);
    }

    [Fact]
    public async Task Aislamiento_un_turno_de_otro_tenant_no_da_relacion()
    {
        var db = Guid.NewGuid().ToString();
        var a = Kit(db, PlataformaTestKit.TenantA);
        var b = Kit(db, PlataformaTestKit.TenantB);
        var u = a.PlatformUser();
        var profA = a.Profesional();
        a.Miembro(u.Id, profesionalId: profA.Id);
        // El mismo usuario y profesional existen tambien en B (membresia B, turno del paciente de B).
        b.Miembro(u.Id, profesionalId: profA.Id);
        var pacB = b.Paciente("900");
        b.Turno(pacB.Id, profA.Id);

        Assert.True((await b.Resolver.ResolverAsync(u.Id, pacB.Id)).TieneRelacion);
        Assert.False((await a.Resolver.ResolverAsync(u.Id, pacB.Id)).TieneRelacion);
    }
}
