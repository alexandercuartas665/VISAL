using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Visal.Application.Cerebros;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;

namespace Visal.Integration.Tests;

/// <summary>
/// Cerebros (portado de ECOREX) contra Postgres REAL (Testcontainers + migraciones): aislamiento entre tenants,
/// renombrar reescribe enlaces, archivar/restaurar (papelera), candado de los sembrados bloqueados, ida y vuelta del
/// vault (notas + adjuntos), duplicar, categorias y vinculo agente IA - cerebro.
/// </summary>
public sealed class CerebrosPgTests(CerebrosPgFixture fx) : IClassFixture<CerebrosPgFixture>, IAsyncLifetime
{
    // Tenants y usuarios NUEVOS por prueba: el contenedor (y las migraciones) se comparten en la clase.
    private readonly Guid _tenantA = Guid.CreateVersion7();
    private readonly Guid _tenantB = Guid.CreateVersion7();
    private readonly Guid _usuarioAdminA = Guid.CreateVersion7();
    private readonly Guid _usuarioEditorA = Guid.CreateVersion7();
    private readonly Guid _usuarioAdminB = Guid.CreateVersion7();

    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };

    private CerebroActor AdminA => new(_tenantA, _usuarioAdminA, "Admin A", PuedeEditar: true, EsAdmin: true);
    private CerebroActor EditorA => new(_tenantA, _usuarioEditorA, "Editor A", PuedeEditar: true, EsAdmin: false);
    private CerebroActor LectorA => new(_tenantA, Guid.CreateVersion7(), "Lector A", PuedeEditar: false, EsAdmin: false);
    private CerebroActor AdminB => new(_tenantB, _usuarioAdminB, "Admin B", PuedeEditar: true, EsAdmin: true);

    public async Task InitializeAsync()
    {
        await using var seed = CreateContext(null);
        seed.Tenants.Add(new Tenant { Id = _tenantA, Name = "Agencia A " + _tenantA.ToString("N")[..8] });
        seed.Tenants.Add(new Tenant { Id = _tenantB, Name = "Agencia B " + _tenantB.ToString("N")[..8] });
        await seed.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ------------------------------------------------------------------ aislamiento

    [Fact]
    public async Task Tenant_B_no_ve_ni_edita_el_cerebro_ni_las_notas_del_tenant_A()
    {
        var (cerebrosA, notasA) = Servicios(_tenantA);
        var creado = await cerebrosA.CrearAsync("Criterios de auditoria", "Reglas del auditor", null, AdminA);
        Assert.True(creado.EsOk, creado.Mensaje);
        var slug = creado.Valor!.Slug;
        var nota = await notasA.GuardarNotaAsync(slug, null, "Regla 1", "Ver [[Regla 2]] #auditoria", null, AdminA);
        Assert.True(nota.EsOk, nota.Mensaje);

        var (cerebrosB, notasB) = Servicios(_tenantB);
        Assert.Empty(await cerebrosB.ListarAsync());
        Assert.Null(await cerebrosB.ObtenerAsync(slug));
        Assert.Empty(await notasB.ListarNotasAsync(slug));
        Assert.Null(await notasB.ObtenerNotaAsync(slug, nota.Valor!.Id));
        Assert.Null(await notasB.ObtenerGrafoAsync(slug));
        Assert.Equal(CerebroEstado.NotFound, (await notasB.GuardarNotaAsync(slug, nota.Valor.Id, "Hackeada", "x", null, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await notasB.ArchivarNotaAsync(slug, nota.Valor.Id, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await cerebrosB.EditarAsync(creado.Valor.Id, "Hackeado", null, null, 0, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await cerebrosB.ArchivarAsync(creado.Valor.Id, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await cerebrosB.DuplicarAsync(slug, null, AdminB)).Estado);

        // Un actor de A sobre la sesion de B se rechaza (defensa: las filas nuevas llevan el TenantId del actor).
        Assert.Equal(CerebroEstado.Forbidden, (await cerebrosB.CrearAsync("Intruso", null, null, AdminA)).Estado);

        // El mismo slug es valido en otro tenant (unico por tenant).
        var enB = await cerebrosB.CrearAsync("Criterios de auditoria", null, null, AdminB);
        Assert.True(enB.EsOk, enB.Mensaje);
        Assert.Equal(slug, enB.Valor!.Slug);

        // A sigue intacto.
        var deA = await notasA.ObtenerNotaAsync(slug, null, "regla 1");
        Assert.NotNull(deA);
        Assert.Equal("Ver [[Regla 2]] #auditoria", deA!.Cuerpo);
        await using var raw = CreateContext(null);
        var cerebroIdA = creado.Valor.Id;
        Assert.Equal(_tenantA, (await raw.CerebroNotas.IgnoreQueryFilters().SingleAsync(n => n.CerebroId == cerebroIdA)).TenantId);
        var enlaces = await raw.CerebroNotaEnlaces.IgnoreQueryFilters().Where(l => l.CerebroId == cerebroIdA).ToListAsync();
        Assert.Equal(2, enlaces.Count);
        Assert.All(enlaces, l => Assert.Equal(_tenantA, l.TenantId));
    }

    // ------------------------------------------------------------------ notas

    [Fact]
    public async Task Guardar_con_renombre_reescribe_los_enlaces_de_las_demas_notas()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Glosario", null, null, AdminA)).Valor!.Slug;
        var vieja = (await notas.GuardarNotaAsync(slug, null, "Glosa", "Definicion", null, EditorA)).Valor!;
        var otra = (await notas.GuardarNotaAsync(slug, null, "Indice", "Ver [[Glosa]] y [[glosa#Uso|aqui]] y `[[Glosa]]`", null, EditorA)).Valor!;
        Assert.Single(otra.Enlaces, e => e.Clave == "glosa" && e.Existe);
        Assert.Single((await notas.ObtenerNotaAsync(slug, vieja.Id))!.Referencias);

        // Version vieja = conflicto.
        var conflicto = await notas.GuardarNotaAsync(slug, vieja.Id, "Glosa medica", "Definicion", vieja.Version + 7, EditorA);
        Assert.Equal(CerebroEstado.Conflict, conflicto.Estado);

        var renombrada = await notas.GuardarNotaAsync(slug, vieja.Id, "Glosa medica", "Definicion", vieja.Version, EditorA);
        Assert.True(renombrada.EsOk, renombrada.Mensaje);
        Assert.Equal(vieja.Version + 1, renombrada.Valor!.Version);
        Assert.Single(renombrada.Valor.Referencias, r => r.Id == otra.Id);

        var indice = (await notas.ObtenerNotaAsync(slug, otra.Id))!;
        Assert.Equal("Ver [[Glosa medica]] y [[Glosa medica#Uso|aqui]] y `[[Glosa]]`", indice.Cuerpo);
        Assert.Equal(otra.Version + 1, indice.Version);
        Assert.Contains(indice.Enlaces, e => e.Clave == "glosa medica" && e.Existe);

        // Titulo repetido = conflicto; lector sin permiso = prohibido.
        Assert.Equal(CerebroEstado.Conflict, (await notas.GuardarNotaAsync(slug, null, "glosa  MEDICA", "x", null, EditorA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.GuardarNotaAsync(slug, null, "Nueva", "x", null, LectorA)).Estado);

        var grafo = (await notas.ObtenerGrafoAsync(slug))!;
        Assert.Equal(2, grafo.Nodos.Count(n => n.Tipo == "note"));
        Assert.Single(grafo.Aristas);
        var lista = await notas.ListarNotasAsync(slug, "medica");
        Assert.Contains(lista, n => n.Id == vieja.Id && n.EnlacesEntrantes == 1);
    }

    [Fact]
    public async Task Archivar_y_restaurar_nota_respeta_autor_y_titulo_ocupado()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Papelera", null, null, AdminA)).Valor!.Slug;
        var nota = (await notas.GuardarNotaAsync(slug, null, "Idea", "Ver [[Otra]]", null, AdminA)).Valor!;

        // Un editor que no es el autor no archiva; el autor/admin si.
        Assert.Equal(CerebroEstado.Forbidden, (await notas.ArchivarNotaAsync(slug, nota.Id, EditorA)).Estado);
        Assert.True((await notas.ArchivarNotaAsync(slug, nota.Id, AdminA)).EsOk);
        Assert.Empty(await notas.ListarNotasAsync(slug));
        Assert.Null(await notas.ObtenerNotaAsync(slug, nota.Id));

        // Otra nota toma el titulo; al restaurar vuelve como "Idea (restaurada)".
        Assert.True((await notas.GuardarNotaAsync(slug, null, "Idea", "nueva", null, EditorA)).EsOk);
        var papelera = await notas.ListarArchivadasAsync(slug, AdminA);
        var enPapelera = Assert.Single(papelera);
        Assert.True(enPapelera.TituloOcupado);
        Assert.True(enPapelera.PuedeRestaurar);
        Assert.False(Assert.Single(await notas.ListarArchivadasAsync(slug, EditorA)).PuedeRestaurar);

        var restaurada = await notas.RestaurarNotaAsync(slug, nota.Id, AdminA);
        Assert.True(restaurada.EsOk, restaurada.Mensaje);
        Assert.Equal("Idea (restaurada)", restaurada.Valor!.Titulo);
        Assert.Single(restaurada.Valor.Enlaces, e => e.Clave == "otra");
        Assert.Equal(2, (await notas.ListarNotasAsync(slug)).Count);
        Assert.Empty(await notas.ListarArchivadasAsync(slug, AdminA));
    }

    // ------------------------------------------------------------------ candado

    [Fact]
    public async Task Cerebro_bloqueado_es_solo_lectura_pero_se_puede_duplicar()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var creado = (await cerebros.CrearAsync("Sembrado", null, null, AdminA)).Valor!;
        var nota = (await notas.GuardarNotaAsync(creado.Slug, null, "Norma", "Ver [[Anexo]]", null, AdminA)).Valor!;
        Assert.True((await notas.SubirAdjuntoAsync(creado.Slug, "foto.png", Png, AdminA)).EsOk);
        await using (var ctx = CreateContext(_tenantA))
        {
            var c = await ctx.Cerebros.SingleAsync(x => x.Id == creado.Id);
            c.Bloqueado = true;
            await ctx.SaveChangesAsync();
        }

        Assert.Equal(CerebroEstado.Forbidden, (await notas.GuardarNotaAsync(creado.Slug, null, "Nueva", "x", null, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.GuardarNotaAsync(creado.Slug, nota.Id, "Norma", "cambio", nota.Version, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.ArchivarNotaAsync(creado.Slug, nota.Id, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.ImportarVaultAsync(creado.Slug, Zip(("v/A.md", "x")), true, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.SubirAdjuntoAsync(creado.Slug, "otra.png", Png, AdminA)).Estado);
        var adjunto = Assert.Single(await notas.ListarAdjuntosAsync(creado.Slug));
        Assert.Equal(CerebroEstado.Forbidden, (await notas.BorrarAdjuntoAsync(creado.Slug, adjunto.Id, AdminA)).Estado);
        var detalle = (await cerebros.ObtenerAsync(creado.Slug))!;
        Assert.True(detalle.Bloqueado);
        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.EditarAsync(creado.Id, "Otro", null, null, detalle.Version, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.ArchivarAsync(creado.Id, AdminA)).Estado);

        // Lectura y exportacion siguen.
        Assert.Equal("Ver [[Anexo]]", (await notas.ObtenerNotaAsync(creado.Slug, nota.Id))!.Cuerpo);
        Assert.True((await notas.ExportarVaultAsync(creado.Slug, LectorA)).EsOk);

        // Duplicar como propio: copia editable con notas y enlaces, sin adjuntos ni candado.
        var copia = await cerebros.DuplicarAsync(creado.Slug, null, EditorA);
        Assert.True(copia.EsOk, copia.Mensaje);
        Assert.False(copia.Valor!.Bloqueado);
        Assert.Null(copia.Valor.PlantillaOrigenId);
        Assert.Equal("Copia de Sembrado", copia.Valor.Nombre);
        Assert.NotEqual(creado.Slug, copia.Valor.Slug);
        var notaCopia = (await notas.ObtenerNotaAsync(copia.Valor.Slug, null, "Norma"))!;
        Assert.Equal("Ver [[Anexo]]", notaCopia.Cuerpo);
        Assert.Single(notaCopia.Enlaces, e => e.Clave == "anexo" && !e.Existe);
        Assert.Empty(await notas.ListarAdjuntosAsync(copia.Valor.Slug));
        Assert.Equal(1, await EnlacesGuardadosAsync(copia.Valor.Id));
        Assert.True((await notas.GuardarNotaAsync(copia.Valor.Slug, notaCopia.Id, "Norma", "editable", notaCopia.Version, EditorA)).EsOk);
        Assert.Equal(0, await EnlacesGuardadosAsync(copia.Valor.Id));
    }

    // ------------------------------------------------------------------ vault

    [Fact]
    public async Task Importar_y_exportar_vault_ida_y_vuelta_con_adjuntos()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var origen = (await cerebros.CrearAsync("Vault origen", null, null, AdminA)).Valor!.Slug;
        var zip = ZipBytes(
            ("Vault/Inicio.md", Encoding.UTF8.GetBytes("Hola [[Ideas]] #tema\n![[foto.png|200]]")),
            ("Vault/Sub/Ideas.md", Encoding.UTF8.GetBytes("- [[Inicio]]")),
            ("Vault/img/foto.png", Png),
            ("Vault/.obsidian/app.json", Encoding.UTF8.GetBytes("{}")));

        var imp = await notas.ImportarVaultAsync(origen, zip, sobrescribir: false, EditorA);
        Assert.True(imp.EsOk, imp.Mensaje);
        Assert.Equal(2, imp.Valor!.Creadas);
        Assert.Equal(1, imp.Valor.AdjuntosCreados);
        Assert.Equal(3, imp.Valor.Enlaces);

        // Reimportar sin sobrescribir omite; con sobrescribir actualiza notas y reemplaza el adjunto.
        var otraVez = (await notas.ImportarVaultAsync(origen, zip, sobrescribir: false, EditorA)).Valor!;
        Assert.Equal((0, 2, 1), (otraVez.Creadas, otraVez.Omitidas, otraVez.AdjuntosOmitidos));
        var pisando = (await notas.ImportarVaultAsync(origen, zip, sobrescribir: true, EditorA)).Valor!;
        Assert.Equal((2, 1), (pisando.Actualizadas, pisando.AdjuntosReemplazados));

        var adjuntos = await notas.ListarAdjuntosAsync(origen, conUso: true);
        var foto = Assert.Single(adjuntos);
        Assert.Equal(new[] { "Inicio" }, foto.UsadoEn);
        var bin = await notas.LeerAdjuntoAsync(origen, foto.Id);
        Assert.Equal(Png, bin!.Contenido);
        Assert.Equal("image/png", bin.TipoMime);

        var exp = await notas.ExportarVaultAsync(origen, AdminA);
        Assert.True(exp.EsOk, exp.Mensaje);
        Assert.Equal((2, 1), (exp.Valor!.Notas, exp.Valor.Adjuntos));

        var destino = (await cerebros.CrearAsync("Vault destino", null, null, AdminA)).Valor!.Slug;
        var vuelta = await notas.ImportarVaultAsync(destino, exp.Valor.Zip, sobrescribir: false, AdminA);
        Assert.True(vuelta.EsOk, vuelta.Mensaje);
        Assert.Equal((2, 1), (vuelta.Valor!.Creadas, vuelta.Valor.AdjuntosCreados));
        var a = (await notas.ListarNotasAsync(origen)).Select(n => n.Titulo).OrderBy(t => t);
        var b = (await notas.ListarNotasAsync(destino)).Select(n => n.Titulo).OrderBy(t => t);
        Assert.Equal(a, b);
        Assert.Equal("Hola [[Ideas]] #tema\n![[foto.png|200]]", (await notas.ObtenerNotaAsync(destino, null, "Inicio"))!.Cuerpo);
        Assert.Equal(Png, (await notas.LeerAdjuntoAsync(destino, Assert.Single(await notas.ListarAdjuntosAsync(destino)).Id))!.Contenido);

        // Solo el admin borra adjuntos.
        Assert.Equal(CerebroEstado.Forbidden, (await notas.BorrarAdjuntoAsync(origen, foto.Id, EditorA)).Estado);
        Assert.True((await notas.BorrarAdjuntoAsync(origen, foto.Id, AdminA)).EsOk);
        Assert.Empty(await notas.ListarAdjuntosAsync(origen));
    }

    [Fact]
    public async Task Subir_adjunto_valida_tipo_firma_y_numera_repetidos()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Adjuntos", null, null, AdminA)).Valor!.Slug;

        Assert.Equal(CerebroEstado.Invalid, (await notas.SubirAdjuntoAsync(slug, "logo.svg", Encoding.UTF8.GetBytes("<svg/>"), EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await notas.SubirAdjuntoAsync(slug, "falso.png", Encoding.UTF8.GetBytes("<html>x</html>"), EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await notas.SubirAdjuntoAsync(slug, "grande.png", new byte[CerebroAdjuntos.MaxBytes + 1], EditorA)).Estado);
        Assert.Equal("foto.png", (await notas.SubirAdjuntoAsync(slug, "foto.png", Png, EditorA)).Valor!.Nombre);
        Assert.Equal("FOTO (2).png", (await notas.SubirAdjuntoAsync(slug, "FOTO.png", Png, EditorA)).Valor!.Nombre);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.SubirAdjuntoAsync(slug, "x.png", Png, LectorA)).Estado);
    }

    // ------------------------------------------------------------------ catalogo

    [Fact]
    public async Task Categorias_archivar_deja_los_cerebros_sin_categoria_y_restaurar_cerebro_libera_slug()
    {
        var (cerebros, _) = Servicios(_tenantA);
        var cat = await cerebros.GuardarCategoriaAsync(null, "Auditoria", "#1A2B3C", EditorA);
        Assert.True(cat.EsOk, cat.Mensaje);
        Assert.Equal(CerebroEstado.Conflict, (await cerebros.GuardarCategoriaAsync(null, "auditoria", null, EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await cerebros.GuardarCategoriaAsync(null, "Otra", "rojo", EditorA)).Estado);
        var cerebro = (await cerebros.CrearAsync("Manual del auditor", null, cat.Valor!.Id, EditorA)).Valor!;
        Assert.Equal("Auditoria", cerebro.CategoriaNombre);
        Assert.Equal(1, Assert.Single(await cerebros.ListarCategoriasAsync()).Cerebros);

        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.ArchivarCategoriaAsync(cat.Valor.Id, EditorA)).Estado);
        Assert.True((await cerebros.ArchivarCategoriaAsync(cat.Valor.Id, AdminA)).EsOk);
        Assert.Empty(await cerebros.ListarCategoriasAsync());
        var sinCategoria = (await cerebros.ObtenerAsync(cerebro.Slug))!;
        Assert.Null(sinCategoria.CategoriaId);
        Assert.Equal(cerebro.Version + 1, sinCategoria.Version);

        // Editar con version vieja = conflicto; con la vigente pasa.
        Assert.Equal(CerebroEstado.Conflict, (await cerebros.EditarAsync(cerebro.Id, "X", null, null, cerebro.Version, EditorA)).Estado);
        var editado = await cerebros.EditarAsync(cerebro.Id, "Manual del auditor v2", "desc", null, sinCategoria.Version, EditorA);
        Assert.True(editado.EsOk, editado.Mensaje);

        // Archivar (solo admin) libera el slug; restaurar con el slug tomado asigna otro.
        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.ArchivarAsync(cerebro.Id, EditorA)).Estado);
        Assert.True((await cerebros.ArchivarAsync(cerebro.Id, AdminA)).EsOk);
        Assert.Empty(await cerebros.ListarAsync());
        Assert.Single(await cerebros.ListarArchivadosAsync());
        var mismoSlug = (await cerebros.CrearAsync("Manual del auditor", null, null, EditorA)).Valor!;
        Assert.Equal(cerebro.Slug, mismoSlug.Slug);
        var restaurado = await cerebros.RestaurarAsync(cerebro.Id, AdminA);
        Assert.True(restaurado.EsOk, restaurado.Mensaje);
        Assert.Equal(cerebro.Slug + "-2", restaurado.Valor!.Slug);
        Assert.Equal(2, (await cerebros.ListarAsync()).Count);
    }

    [Fact]
    public async Task Vinculo_agente_cerebro_es_unico_y_tenant_scoped()
    {
        var (cerebros, _) = Servicios(_tenantA);
        var cerebro = (await cerebros.CrearAsync("Para el auditor", null, null, AdminA)).Valor!;
        await using (var ctx = CreateContext(_tenantA))
        {
            var agente = new AiAgent { Name = "Auditor IA" };
            ctx.AiAgents.Add(agente);
            await ctx.SaveChangesAsync();
            ctx.AiAgentCerebros.Add(new AiAgentCerebro { AgentId = agente.Id, CerebroId = cerebro.Id });
            await ctx.SaveChangesAsync();
            var vinculo = await ctx.AiAgentCerebros.AsNoTracking().SingleAsync();
            Assert.Equal((AiAgentCerebroModos.Contexto, 6000, _tenantA), (vinculo.Modo, vinculo.MaxTokensContexto, vinculo.TenantId));

            ctx.ChangeTracker.Clear();
            ctx.AiAgentCerebros.Add(new AiAgentCerebro { AgentId = agente.Id, CerebroId = cerebro.Id });
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        }
        await using (var ctxB = CreateContext(_tenantB))
        {
            Assert.Empty(await ctxB.AiAgentCerebros.ToListAsync());
        }
    }

    // ------------------------------------------------------------------ infraestructura del test

    private (ICerebroService Cerebros, ICerebroNotasService Notas) Servicios(Guid tenantId)
    {
        var factory = new Factory(this, tenantId);
        var tenant = new FixedTenantContext(tenantId);
        // El AuditWriter escribe en el contexto que recibe por parametro (overload con db).
        var audit = new AuditWriter(CreateContext(tenantId));
        return (new CerebroService(factory, tenant, audit), new CerebroNotasService(factory, tenant, audit));
    }

    private async Task<int> EnlacesGuardadosAsync(Guid cerebroId)
    {
        await using var ctx = CreateContext(null);
        return await ctx.CerebroNotaEnlaces.IgnoreQueryFilters().CountAsync(l => l.CerebroId == cerebroId);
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

    private sealed class Factory(CerebrosPgTests owner, Guid tenantId) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.CreateContext(tenantId);
    }

    private static byte[] Zip(params (string Ruta, string Contenido)[] entradas)
        => ZipBytes(entradas.Select(e => (e.Ruta, Encoding.UTF8.GetBytes(e.Contenido))).ToArray());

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

/// <summary>Un Postgres (Testcontainers) migrado para toda la clase <see cref="CerebrosPgTests"/>.</summary>
public sealed class CerebrosPgFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public string ConnectionString => _db.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var ctx = new VisalDbContext(options, new SinTenant());
        await ctx.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private sealed class SinTenant : ITenantContext
    {
        public Guid? TenantId => null;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }
}
