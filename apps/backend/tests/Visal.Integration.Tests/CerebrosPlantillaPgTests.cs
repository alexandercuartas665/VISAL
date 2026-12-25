using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Cerebros;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;

namespace Visal.Integration.Tests;

/// <summary>
/// Cerebros plantilla de PLATAFORMA (portado de ECOREX BrainTemplatesTests, ADR-0200 ola 3) contra Postgres REAL:
/// siembra por agencia y por plan vigente, sembrado BLOQUEADO (solo lectura + "Duplicar como propio"), re-publicar
/// sincroniza la copia bloqueada (crea, actualiza y archiva notas y recalcula enlaces), la copia libre y la archivada se
/// omiten, aislamiento entre agencias y un fallo en una agencia no detiene a las demas. El servicio corre SIN tenant
/// (como el Super Admin): todo va con TenantId explicito.
/// </summary>
public sealed class CerebrosPlantillaPgTests(CerebrosPgFixture fx) : IClassFixture<CerebrosPgFixture>, IAsyncLifetime
{
    // Agencias y usuarios NUEVOS por prueba: el contenedor se comparte en la clase.
    private readonly Guid _a = Guid.CreateVersion7();
    private readonly Guid _b = Guid.CreateVersion7();
    private readonly Guid _c = Guid.CreateVersion7();
    private readonly Guid _superAdmin = Guid.CreateVersion7();
    private readonly string _sufijo = Guid.CreateVersion7().ToString("N")[^8..];

    private CerebroActor AdminDe(Guid tenantId) => new(tenantId, Guid.CreateVersion7(), "Admin", PuedeEditar: true, EsAdmin: true);

    public async Task InitializeAsync()
    {
        await using var seed = CreateContext(null);
        seed.Tenants.Add(new Tenant { Id = _a, Name = "A " + _sufijo, Status = TenantStatus.Active });
        seed.Tenants.Add(new Tenant { Id = _b, Name = "B " + _sufijo, Status = TenantStatus.Active });
        seed.Tenants.Add(new Tenant { Id = _c, Name = "C " + _sufijo, Status = TenantStatus.Trial });
        await seed.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ------------------------------------------------------------------ siembra

    [Fact]
    public async Task Sembrar_por_agencia_crea_el_cerebro_bloqueado_con_categoria_enlaces_y_auditoria()
    {
        var svc = Plataforma();
        var id = await CrearPlantillaAsync(svc, bloqueado: true, CerebroPlantillaDestinos.Agencias, new[] { _a },
            ("Triaje", "Ver [[Escalas]] #urgencias"), ("Escalas", "Glasgow"));

        var pub = await svc.PublicarAsync(id, _superAdmin);

        Assert.True(pub.EsOk, pub.Mensaje);
        Assert.Equal(1, pub.Valor!.Version);
        var fila = Assert.Single(pub.Valor.Agencias);
        Assert.Equal((_a, CerebroSiembraResultados.Sembrado, 2, 0, 0), (fila.TenantId, fila.Resultado, fila.NotasCreadas, fila.NotasActualizadas, fila.NotasArchivadas));

        await using var raw = CreateContext(null);
        var cerebro = await raw.Cerebros.IgnoreQueryFilters().Include(b => b.Categoria).SingleAsync(b => b.PlantillaOrigenId == id);
        Assert.Equal(_a, cerebro.TenantId);
        Assert.True(cerebro.Bloqueado);
        Assert.Equal(1, cerebro.VersionPlantilla);
        Assert.Equal(fila.CerebroSlug, cerebro.Slug);
        Assert.Equal("Plataforma", cerebro.CreadoPorNombre);
        Assert.Equal(("Auditoria " + _sufijo, "#123abc"), (cerebro.Categoria!.Nombre, cerebro.Categoria.Color));
        Assert.Equal(_a, cerebro.Categoria.TenantId);
        var notas = await raw.CerebroNotas.IgnoreQueryFilters().Where(n => n.CerebroId == cerebro.Id).ToListAsync();
        Assert.Equal(2, notas.Count);
        Assert.All(notas, n => Assert.Equal((_a, "plantilla"), (n.TenantId, n.ImportadoDe)));
        var enlaces = await raw.CerebroNotaEnlaces.IgnoreQueryFilters().Where(l => l.CerebroId == cerebro.Id).ToListAsync();
        Assert.Equal(2, enlaces.Count); // [[Escalas]] + #urgencias
        Assert.All(enlaces, l => Assert.Equal(_a, l.TenantId));
        Assert.False(await raw.Cerebros.IgnoreQueryFilters().AnyAsync(b => b.TenantId == _b));

        // Auditoria: publicar (plataforma) + sembrar (con el tenant), sin el cuerpo de las notas.
        var auditoria = await raw.SuperAdminAuditLogs.AsNoTracking()
            .Where(x => x.ActorUserId == _superAdmin && x.ActionName.StartsWith("cerebro.plantilla."))
            .ToListAsync();
        Assert.Contains(auditoria, x => x.ActionName == "cerebro.plantilla.publicar" && x.TenantId == null);
        Assert.Contains(auditoria, x => x.ActionName == "cerebro.plantilla.sembrar" && x.TenantId == _a);
        Assert.DoesNotContain(auditoria, x => (x.NewValue ?? "").Contains("Glasgow") || (x.NewValue ?? "").Contains("[[Escalas]]"));

        // Tenant: solo lectura incluso para el admin; "Duplicar como propio" da una copia libre sin plantilla.
        var (cerebrosA, notasA) = Tenant(_a);
        var admin = AdminDe(_a);
        Assert.Equal(CerebroEstado.Forbidden, (await notasA.GuardarNotaAsync(cerebro.Slug, null, "Nueva", "x", null, admin)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await cerebrosA.ArchivarAsync(cerebro.Id, admin)).Estado);
        var detalle = await cerebrosA.ObtenerAsync(cerebro.Slug);
        Assert.True(detalle!.Bloqueado);
        Assert.Equal(id, detalle.PlantillaOrigenId);
        var copia = await cerebrosA.DuplicarAsync(cerebro.Slug, null, admin);
        Assert.True(copia.EsOk, copia.Mensaje);
        Assert.False(copia.Valor!.Bloqueado);
        Assert.Null(copia.Valor.PlantillaOrigenId);
        Assert.True((await notasA.GuardarNotaAsync(copia.Valor.Slug, null, "Propia", "editable", null, admin)).EsOk);
    }

    [Fact]
    public async Task Republicar_sincroniza_la_copia_bloqueada_y_no_toca_el_duplicado()
    {
        var svc = Plataforma();
        var id = await CrearPlantillaAsync(svc, bloqueado: true, CerebroPlantillaDestinos.Agencias, new[] { _a },
            ("Triaje", "v1 ver [[Escalas]]"), ("Escalas", "Glasgow"));
        var v1 = (await svc.PublicarAsync(id, _superAdmin)).Valor!;
        var slug = Assert.Single(v1.Agencias).CerebroSlug!;
        var (cerebrosA, notasA) = Tenant(_a);
        var duplicado = (await cerebrosA.DuplicarAsync(slug, "Mi copia", AdminDe(_a))).Valor!;

        // v2: cambia Triaje (ahora enlaza a Codigo azul), quita Escalas, agrega Codigo azul.
        var detalle = (await svc.ObtenerAsync(id))!;
        var triaje = detalle.Notas.Single(n => n.Titulo == "Triaje");
        Assert.True((await svc.GuardarNotaAsync(id, triaje.Id, "Triaje", "v2 ver [[Codigo azul]]", _superAdmin)).EsOk);
        Assert.True((await svc.QuitarNotaAsync(id, detalle.Notas.Single(n => n.Titulo == "Escalas").Id, _superAdmin)).EsOk);
        Assert.True((await svc.GuardarNotaAsync(id, null, "Codigo azul", "Reanimacion", _superAdmin)).EsOk);

        var v2 = await svc.PublicarAsync(id, _superAdmin);

        Assert.True(v2.EsOk, v2.Mensaje);
        Assert.Equal(2, v2.Valor!.Version);
        var fila = Assert.Single(v2.Valor.Agencias);
        Assert.Equal((CerebroSiembraResultados.Sincronizado, slug, 1, 1, 1),
            (fila.Resultado, fila.CerebroSlug, fila.NotasCreadas, fila.NotasActualizadas, fila.NotasArchivadas));

        var activas = await notasA.ListarNotasAsync(slug);
        Assert.Equal(new[] { "Codigo azul", "Triaje" }, activas.Select(n => n.Titulo).OrderBy(t => t));
        var triajeA = (await notasA.ObtenerNotaAsync(slug, null, "triaje"))!;
        Assert.Equal("v2 ver [[Codigo azul]]", triajeA.Cuerpo);
        Assert.Single(triajeA.Enlaces, e => e.Clave == "codigo azul" && e.Existe);
        Assert.DoesNotContain(triajeA.Enlaces, e => e.Clave == "escalas");
        var sincronizado = (await cerebrosA.ObtenerAsync(slug))!;
        Assert.True(sincronizado.Bloqueado);
        Assert.Equal(2, (await LeerCerebroAsync(sincronizado.Id)).VersionPlantilla);

        await using (var raw = CreateContext(null))
        {
            var escalas = await raw.CerebroNotas.IgnoreQueryFilters().SingleAsync(n => n.TenantId == _a && n.TituloClave == "escalas"
                && n.Cerebro!.Slug == slug);
            Assert.NotNull(escalas.ArchivadoEn);
            Assert.False(await raw.CerebroNotaEnlaces.IgnoreQueryFilters().AnyAsync(l => l.NotaOrigenId == escalas.Id));
        }

        // El duplicado (libre, sin plantilla) quedo como estaba.
        var notasCopia = await notasA.ListarNotasAsync(duplicado.Slug);
        Assert.Equal(new[] { "Escalas", "Triaje" }, notasCopia.Select(n => n.Titulo).OrderBy(t => t));
        Assert.Equal("v1 ver [[Escalas]]", (await notasA.ObtenerNotaAsync(duplicado.Slug, null, "triaje"))!.Cuerpo);

        // v3 sin cambios: sincroniza sin tocar notas.
        var v3 = Assert.Single((await svc.PublicarAsync(id, _superAdmin)).Valor!.Agencias);
        Assert.Equal((CerebroSiembraResultados.Sincronizado, 0, 0, 0), (v3.Resultado, v3.NotasCreadas, v3.NotasActualizadas, v3.NotasArchivadas));
    }

    [Fact]
    public async Task Copia_libre_y_copia_archivada_se_omiten_al_republicar()
    {
        var svc = Plataforma();
        var id = await CrearPlantillaAsync(svc, bloqueado: false, CerebroPlantillaDestinos.Agencias, new[] { _a, _b },
            ("Guia", "original"));
        var v1 = (await svc.PublicarAsync(id, _superAdmin)).Valor!;
        Assert.All(v1.Agencias, r => Assert.Equal(CerebroSiembraResultados.Sembrado, r.Resultado));
        var slugA = v1.Agencias.Single(r => r.TenantId == _a).CerebroSlug!;
        var slugB = v1.Agencias.Single(r => r.TenantId == _b).CerebroSlug!;

        // A edita su copia libre; B la archiva.
        var (_, notasA) = Tenant(_a);
        var guia = (await notasA.ObtenerNotaAsync(slugA, null, "guia"))!;
        Assert.True((await notasA.GuardarNotaAsync(slugA, guia.Id, "Guia", "editada por A", guia.Version, AdminDe(_a))).EsOk);
        var (cerebrosB, _) = Tenant(_b);
        var cerebroB = (await cerebrosB.ObtenerAsync(slugB))!;
        Assert.False(cerebroB.Bloqueado);
        Assert.True((await cerebrosB.ArchivarAsync(cerebroB.Id, AdminDe(_b))).EsOk);

        var detalle = (await svc.ObtenerAsync(id))!;
        Assert.True((await svc.GuardarNotaAsync(id, detalle.Notas[0].Id, "Guia", "v2 de la plataforma", _superAdmin)).EsOk);
        var v2 = (await svc.PublicarAsync(id, _superAdmin)).Valor!;

        var filaA = v2.Agencias.Single(r => r.TenantId == _a);
        var filaB = v2.Agencias.Single(r => r.TenantId == _b);
        Assert.Equal((CerebroSiembraResultados.Omitido, CerebroPlantillaService.MotivoCopiaLibre), (filaA.Resultado, filaA.Motivo));
        Assert.Equal((CerebroSiembraResultados.Omitido, CerebroPlantillaService.MotivoArchivada), (filaB.Resultado, filaB.Motivo));
        Assert.Equal("editada por A", (await notasA.ObtenerNotaAsync(slugA, null, "guia"))!.Cuerpo);
        Assert.Empty(await cerebrosB.ListarAsync());
        await using var raw = CreateContext(null);
        Assert.Equal(1, await raw.Cerebros.IgnoreQueryFilters().CountAsync(b => b.TenantId == _b && b.PlantillaOrigenId == id));
    }

    // ------------------------------------------------------------------ destinos

    [Fact]
    public async Task Destino_por_plan_usa_el_plan_vigente_y_omite_la_agencia_suspendida()
    {
        var d = Guid.CreateVersion7();
        var p1 = new SaasPlan { Name = "Plan 1 " + _sufijo };
        var p2 = new SaasPlan { Name = "Plan 2 " + _sufijo };
        var hoy = DateTimeOffset.UtcNow;
        await using (var seed = CreateContext(null))
        {
            seed.SaasPlans.AddRange(p1, p2);
            seed.Tenants.Add(new Tenant { Id = d, Name = "D " + _sufijo, Status = TenantStatus.Suspended });
            seed.TenantSubscriptions.AddRange(
                Suscripcion(_a, p1.Id, SubscriptionStatus.Active, hoy.AddDays(-10)),
                Suscripcion(_b, p2.Id, SubscriptionStatus.Active, hoy.AddDays(-10)),
                Suscripcion(_c, p1.Id, SubscriptionStatus.Active, hoy.AddDays(-90)),   // C se cambio a P2
                Suscripcion(_c, p2.Id, SubscriptionStatus.Trialing, hoy.AddDays(-2)),
                Suscripcion(d, p1.Id, SubscriptionStatus.Suspended, hoy.AddDays(-5)));
            await seed.SaveChangesAsync();
        }
        var svc = Plataforma();
        Assert.Contains(await svc.ListarPlanesAsync(), o => o.Id == p1.Id);
        Assert.DoesNotContain(await svc.ListarAgenciasAsync(), o => o.Id == d);
        var id = await CrearPlantillaAsync(svc, bloqueado: true, CerebroPlantillaDestinos.Planes, new[] { p1.Id }, ("Nota", "x"));

        var pub = (await svc.PublicarAsync(id, _superAdmin)).Valor!;

        Assert.Equal(2, pub.Agencias.Count);
        Assert.Equal(CerebroSiembraResultados.Sembrado, pub.Agencias.Single(r => r.TenantId == _a).Resultado);
        var omitida = pub.Agencias.Single(r => r.TenantId == d);
        Assert.Equal(CerebroSiembraResultados.Omitido, omitida.Resultado);
        Assert.Contains("suspendida", omitida.Motivo);
        await using var raw = CreateContext(null);
        Assert.Equal(new[] { _a }, await raw.Cerebros.IgnoreQueryFilters().Where(b => b.PlantillaOrigenId == id).Select(b => b.TenantId).ToListAsync());
    }

    [Fact]
    public async Task Aislamiento_republicar_solo_en_B_no_toca_la_copia_de_A()
    {
        var svc = Plataforma();
        var id = await CrearPlantillaAsync(svc, bloqueado: true, CerebroPlantillaDestinos.Agencias, new[] { _a, _b }, ("Regla", "v1 #tag"));
        var v1 = (await svc.PublicarAsync(id, _superAdmin)).Valor!;
        Assert.Equal(2, v1.Contar(CerebroSiembraResultados.Sembrado));
        // Mismo slug en ambas: es unico POR agencia.
        Assert.Single(v1.Agencias.Select(r => r.CerebroSlug).Distinct());

        var plantilla = (await svc.ObtenerAsync(id))!;
        Assert.True((await svc.GuardarAsync(id, Entrada(plantilla.Plantilla.Nombre, true, CerebroPlantillaDestinos.Agencias, new[] { _b }), _superAdmin)).EsOk);
        Assert.True((await svc.GuardarNotaAsync(id, plantilla.Notas[0].Id, "Regla", "v2 solo B", _superAdmin)).EsOk);
        var v2 = (await svc.PublicarAsync(id, _superAdmin)).Valor!;

        var fila = Assert.Single(v2.Agencias);
        Assert.Equal((_b, CerebroSiembraResultados.Sincronizado), (fila.TenantId, fila.Resultado));
        await using var raw = CreateContext(null);
        var copias = await raw.Cerebros.IgnoreQueryFilters().Where(b => b.PlantillaOrigenId == id).ToListAsync();
        Assert.Equal(1, copias.Single(b => b.TenantId == _a).VersionPlantilla);
        Assert.Equal(2, copias.Single(b => b.TenantId == _b).VersionPlantilla);
        var idsCopias = copias.Select(c => c.Id).ToList();
        var notas = await raw.CerebroNotas.IgnoreQueryFilters().Where(n => idsCopias.Contains(n.CerebroId)).ToListAsync();
        Assert.Equal("v1 #tag", notas.Single(n => n.TenantId == _a).Cuerpo);
        Assert.Equal("v2 solo B", notas.Single(n => n.TenantId == _b).Cuerpo);
        Assert.All(notas, n => Assert.Equal(copias.Single(c => c.Id == n.CerebroId).TenantId, n.TenantId));
        // El enlace de A (#tag) sigue; el de B se recalculo (sin etiqueta).
        var copiaA = copias.Single(c => c.TenantId == _a).Id;
        var copiaB = copias.Single(c => c.TenantId == _b).Id;
        Assert.Equal(1, await raw.CerebroNotaEnlaces.IgnoreQueryFilters().CountAsync(l => l.TenantId == _a && l.CerebroId == copiaA));
        Assert.Equal(0, await raw.CerebroNotaEnlaces.IgnoreQueryFilters().CountAsync(l => l.TenantId == _b && l.CerebroId == copiaB));
        // B no ve el cerebro de A desde su sesion ni al reves (filtro de tenant).
        var (cerebrosA, _) = Tenant(_a);
        Assert.Single(await cerebrosA.ListarAsync());
    }

    [Fact]
    public async Task Fallo_en_una_agencia_no_detiene_a_las_demas()
    {
        var falla = new AuditoriaQueFallaEn(_b, CreateContext(null));
        var svc = Plataforma(falla);
        var id = await CrearPlantillaAsync(svc, bloqueado: true, CerebroPlantillaDestinos.Agencias, new[] { _a, _b, _c }, ("Nota", "x"));

        var pub = await svc.PublicarAsync(id, _superAdmin);

        Assert.True(pub.EsOk, pub.Mensaje);
        Assert.Equal(CerebroSiembraResultados.Error, pub.Valor!.Agencias.Single(r => r.TenantId == _b).Resultado);
        Assert.Equal(CerebroSiembraResultados.Sembrado, pub.Valor.Agencias.Single(r => r.TenantId == _a).Resultado);
        Assert.Equal(CerebroSiembraResultados.Sembrado, pub.Valor.Agencias.Single(r => r.TenantId == _c).Resultado);
        await using var raw = CreateContext(null);
        Assert.False(await raw.Cerebros.IgnoreQueryFilters().AnyAsync(b => b.TenantId == _b));
        Assert.False(await raw.CerebroCategorias.IgnoreQueryFilters().AnyAsync(c => c.TenantId == _b));
        Assert.True(await raw.SuperAdminAuditLogs.AnyAsync(x => x.ActionName == "cerebro.plantilla.error" && x.TenantId == _b && x.EntityId == id));

        // Re-publicar con la auditoria sana: B se siembra y A/C se sincronizan.
        var otra = await Plataforma().PublicarAsync(id, _superAdmin);
        Assert.Equal(CerebroSiembraResultados.Sembrado, otra.Valor!.Agencias.Single(r => r.TenantId == _b).Resultado);
        Assert.Equal(2, otra.Valor.Contar(CerebroSiembraResultados.Sincronizado));
    }

    // ------------------------------------------------------------------ plantilla, notas y vault

    [Fact]
    public async Task Plantilla_valida_entrada_importa_vault_sin_adjuntos_y_archivada_no_se_publica()
    {
        var svc = Plataforma();
        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarAsync(null, Entrada(" ", true, CerebroPlantillaDestinos.Todas, null), _superAdmin)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarAsync(null, Entrada("X", true, CerebroPlantillaDestinos.Planes, null), _superAdmin)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarAsync(null, Entrada("X", true, "otro", null), _superAdmin)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarAsync(null,
            new CerebroPlantillaEntrada("X", null, null, "rojo", true, CerebroPlantillaDestinos.Todas, null), _superAdmin)).Estado);

        var id = await CrearPlantillaAsync(svc, bloqueado: true, CerebroPlantillaDestinos.Agencias, new[] { _a }, ("Indice", "viejo"));
        Assert.Equal(CerebroEstado.Conflict, (await svc.GuardarNotaAsync(id, null, "  INDICE ", "dup", _superAdmin)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarNotaAsync(id, null, "Mal|titulo", "x", _superAdmin)).Estado);

        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };
        var zip = ZipBytes(
            ("vault/Indice.md", Encoding.UTF8.GetBytes("nuevo [[Anexo]]")),
            ("vault/sub/Anexo.md", Encoding.UTF8.GetBytes("anexo")),
            ("vault/adjuntos/foto.png", png));
        var imp = await svc.ImportarVaultAsync(id, zip, _superAdmin);
        Assert.True(imp.EsOk, imp.Mensaje);
        Assert.Equal((1, 1, 1), (imp.Valor!.Creadas, imp.Valor.Actualizadas, imp.Valor.AdjuntosOmitidos));
        var detalle = (await svc.ObtenerAsync(id))!;
        Assert.Equal(2, detalle.Plantilla.Notas);
        Assert.Equal("nuevo [[Anexo]]", detalle.Notas.Single(n => n.Titulo == "Indice").Cuerpo);
        Assert.Equal(CerebroEstado.Invalid, (await svc.ImportarVaultAsync(id, Encoding.UTF8.GetBytes("no zip"), _superAdmin)).Estado);

        Assert.True((await svc.ArchivarAsync(id, _superAdmin)).EsOk);
        Assert.DoesNotContain(await svc.ListarAsync(), t => t.Id == id);
        Assert.Equal(CerebroEstado.NotFound, (await svc.PublicarAsync(id, _superAdmin)).Estado);
        await using var raw = CreateContext(null);
        Assert.True(await raw.SuperAdminAuditLogs.AnyAsync(x => x.ActionName == "cerebro.plantilla.importar" && x.EntityId == id));
        Assert.True(await raw.SuperAdminAuditLogs.AnyAsync(x => x.ActionName == "cerebro.plantilla.archivar" && x.EntityId == id));
    }

    // ------------------------------------------------------------------ infraestructura del test

    private async Task<Guid> CrearPlantillaAsync(ICerebroPlantillaService svc, bool bloqueado, string modo, IReadOnlyList<Guid>? destinos,
        params (string Titulo, string Cuerpo)[] notas)
    {
        var res = await svc.GuardarAsync(null, Entrada("Criterios " + _sufijo, bloqueado, modo, destinos), _superAdmin);
        Assert.True(res.EsOk, res.Mensaje);
        foreach (var (titulo, cuerpo) in notas)
        {
            var n = await svc.GuardarNotaAsync(res.Valor, null, titulo, cuerpo, _superAdmin);
            Assert.True(n.EsOk, n.Mensaje);
        }
        return res.Valor;
    }

    private CerebroPlantillaEntrada Entrada(string nombre, bool bloqueado, string modo, IReadOnlyList<Guid>? destinos)
        => new(nombre, "Descripcion", "Auditoria " + _sufijo, "#123abc", bloqueado, modo, destinos);

    private static TenantSubscription Suscripcion(Guid tenantId, Guid planId, SubscriptionStatus estado, DateTimeOffset inicio)
        => new() { TenantId = tenantId, PlanId = planId, Status = estado, StartsAt = inicio, CurrentPeriodEndsAt = inicio.AddMonths(1) };

    private async Task<Cerebro> LeerCerebroAsync(Guid id)
    {
        await using var raw = CreateContext(null);
        return await raw.Cerebros.IgnoreQueryFilters().AsNoTracking().SingleAsync(b => b.Id == id);
    }

    /// <summary>Servicio de plataforma SIN tenant (como el Super Admin).</summary>
    private ICerebroPlantillaService Plataforma(IAuditWriter? audit = null)
        => new CerebroPlantillaService(new Factory(this, null), audit ?? new AuditWriter(CreateContext(null)),
            NullLogger<CerebroPlantillaService>.Instance);

    private (ICerebroService Cerebros, ICerebroNotasService Notas) Tenant(Guid tenantId)
    {
        var factory = new Factory(this, tenantId);
        var tenant = new FixedTenantContext(tenantId);
        var audit = new AuditWriter(CreateContext(tenantId));
        return (new CerebroService(factory, tenant, audit), new CerebroNotasService(factory, tenant, audit));
    }

    private VisalDbContext CreateContext(Guid? tenantId)
    {
        var tenantContext = new FixedTenantContext(tenantId);
        var options = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(fx.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new AuditableTenantInterceptor(tenantContext, TimeProvider.System))
            .Options;
        return new VisalDbContext(options, tenantContext);
    }

    private sealed class FixedTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }

    private sealed class Factory(CerebrosPlantillaPgTests owner, Guid? tenantId) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.CreateContext(tenantId);
    }

    /// <summary>Auditoria que FALLA al sembrar/sincronizar en una agencia: simula un error a mitad de su transaccion.</summary>
    private sealed class AuditoriaQueFallaEn(Guid tenantQueFalla, IApplicationDbContext scoped) : IAuditWriter
    {
        private readonly AuditWriter _real = new(scoped);

        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId, object? previousValue, object? newValue,
            Guid? tenantId = null, string? reason = null, AuditActorType actorType = AuditActorType.Human)
            => _real.Write(actorUserId, actionName, entityName, entityId, previousValue, newValue, tenantId, reason, actorType);

        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId, object? previousValue,
            object? newValue, Guid? tenantId = null, string? reason = null, AuditActorType actorType = AuditActorType.Human)
        {
            if (tenantId == tenantQueFalla && actionName is "cerebro.plantilla.sembrar" or "cerebro.plantilla.sincronizar")
            {
                throw new InvalidOperationException("Fallo simulado en la agencia.");
            }
            _real.Write(db, actorUserId, actionName, entityName, entityId, previousValue, newValue, tenantId, reason, actorType);
        }
    }

    private static byte[] ZipBytes(params (string Ruta, byte[] Contenido)[] entradas)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (ruta, contenido) in entradas)
            {
                using var s = archive.CreateEntry(ruta).Open();
                s.Write(contenido);
            }
        }
        return ms.ToArray();
    }
}
