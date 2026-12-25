using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Visal.Application.Cerebros;
using Visal.Application.Common;
using Visal.Application.Facturacion;
using Visal.Application.Mcp;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;
using Xunit;

namespace Visal.Application.Tests.Mcp;

/// <summary>
/// IMP-146: servidor MCP de VISAL. Tokens personales (emitir, resolver, revocar, vencer, permiso conectar-ia),
/// permisos por herramienta, aislamiento entre entidades, version automatica de formularios (sin borrar) y
/// reglas de snapshots (solo Vigente, filas agregadas y quitadas con traza, celdas numericas siguen numericas).
/// </summary>
public sealed class McpVisalTests
{
    private static readonly Guid TenantA = Guid.Parse("14614614-6146-4146-8146-146146146146");
    private static readonly Guid TenantB = Guid.Parse("24624624-6246-4246-8246-246246246246");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class ListaAudit : IAuditWriter
    {
        public List<string> Acciones { get; } = new();
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Acciones.Add(actionName);
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Acciones.Add(actionName);
    }

    private sealed class FakeColumnaConfig : ISnapshotColumnaConfigService
    {
        public Task<IReadOnlyList<ColumnaConfigItemDto>> ListarAsync(TipoSnapshot tipo, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ColumnaConfigItemDto>>(Array.Empty<ColumnaConfigItemDto>());
        public Task GuardarAsync(TipoSnapshot tipo, IReadOnlyList<ColumnaConfigItemDto> items, Guid actorUserId, CancellationToken ct = default) => Task.CompletedTask;
        public Task ResetAsync(TipoSnapshot tipo, Guid actorUserId, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<ColumnaExportInfo>> ObtenerParaExportAsync(TipoSnapshot tipo, IReadOnlyList<string> columnasCanonicas, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ColumnaExportInfo>>(columnasCanonicas.Select(c => new ColumnaExportInfo(c, c)).ToArray());
        public Task<IReadOnlyList<string>> ObtenerOrdenAsync(TipoSnapshot tipo, IReadOnlyList<string> columnasCanonicas, CancellationToken ct = default)
            => Task.FromResult(columnasCanonicas);
    }

    /// <summary>Builder que devuelve una fila por cada HC pedida en "historiaClinicaIds" (y guarda los filtros recibidos).</summary>
    private sealed class BuilderPorHc(Func<Guid, string> codigoHc) : ISnapshotBuilder
    {
        public string? UltimosFiltros { get; private set; }
        public TipoSnapshot TipoAplicable => TipoSnapshot.RelacionFacturas;
        public IReadOnlyList<string> Columnas { get; } = new[] { "HC N\u00b0", "C\u00f3d. Asignaci\u00f3n", "Valor Total", "Archivo json" };
        public async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> ConstruirAsync(string filtrosJson, [EnumeratorCancellation] CancellationToken ct = default)
        {
            UltimosFiltros = filtrosJson;
            using var doc = JsonDocument.Parse(filtrosJson);
            if (!doc.RootElement.TryGetProperty("historiaClinicaIds", out var ids)) { yield break; }
            foreach (var e in ids.EnumerateArray())
            {
                await Task.Yield();
                var id = Guid.Parse(e.GetString()!);
                yield return new Dictionary<string, object?> { ["HC N\u00b0"] = codigoHc(id), ["C\u00f3d. Asignaci\u00f3n"] = "AS-000001", ["Valor Total"] = 1000m, ["Archivo json"] = "AP" };
            }
        }
    }

    private sealed class Entorno
    {
        public required VisalDbContext Ctx { get; init; }
        public required FakeTenantContext Tc { get; init; }
        public required ListaAudit Audit { get; init; }
        public required McpTokenService Tokens { get; init; }
        public required FacturacionSnapshotService Snapshots { get; init; }
        public required VisalMcpToolset Toolset { get; init; }
        public required BuilderPorHc Builder { get; init; }
    }

    private static Entorno Nuevo(Guid tenant, string? bd = null)
    {
        var tc = new FakeTenantContext { TenantId = tenant };
        var ctx = new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(bd ?? Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .AddInterceptors(new AuditableTenantInterceptor(tc, TimeProvider.System))
                .Options,
            tc);
        var audit = new ListaAudit();
        var factory = new TestDbContextFactory(ctx, tc);
        var builder = new BuilderPorHc(id => ctx.HistoriasClinicas.IgnoreQueryFilters().AsNoTracking()
            .Where(h => h.Id == id).Select(h => "HC-" + h.Consecutivo.ToString("D6")).First());
        var snaps = new FacturacionSnapshotService(factory, tc, new ISnapshotBuilder[] { builder }, new FakeColumnaConfig(),
            new Visal.Application.Facturacion.Rips.RipsJsonBuilder());
        var forms = new FormDefinitionService(factory, tc, audit);
        var versiones = new FormDefinitionVersionService(factory, tc, audit);
        return new Entorno
        {
            Ctx = ctx, Tc = tc, Audit = audit, Builder = builder, Snapshots = snaps,
            Tokens = new McpTokenService(factory, tc, audit),
            Toolset = new VisalMcpToolset(factory, forms, versiones, snaps, new CerebroService(factory, tc, audit),
                new CerebroNotasService(factory, tc, audit), new CerebroConsultaService(factory))
        };
    }

    /// <summary>Usuario activo de la entidad con un rol que tiene los permisos indicados.</summary>
    private static async Task<(Guid PlatformUserId, Guid TenantUserId)> SembrarUsuario(
        Entorno e, Guid tenant, TenantRole tenantRole, params string[] permisos)
    {
        if (!await e.Ctx.Tenants.AnyAsync(t => t.Id == tenant))
        {
            e.Ctx.Tenants.Add(new Tenant { Id = tenant, Name = "IPS " + tenant.ToString()[..4], Status = TenantStatus.Active });
        }
        var pu = new PlatformUser { Email = Guid.NewGuid().ToString("N")[..8] + "@visal.test", DisplayName = "Usuario Prueba", Status = PlatformUserStatus.Active };
        var rol = new Rol { TenantId = tenant, Nombre = "Facturador" };
        e.Ctx.PlatformUsers.Add(pu);
        e.Ctx.Roles.Add(rol);
        foreach (var p in permisos) { e.Ctx.RolPermisos.Add(new RolPermiso { TenantId = tenant, RolId = rol.Id, Modulo = p, Ver = true }); }
        var tu = new TenantUser { TenantId = tenant, PlatformUserId = pu.Id, Email = pu.Email, TenantRole = tenantRole, Status = PlatformUserStatus.Active, RolId = rol.Id };
        e.Ctx.TenantUsers.Add(tu);
        await e.Ctx.SaveChangesAsync();
        return (pu.Id, tu.Id);
    }

    private static McpActor Actor(Guid tenant, Guid platformUserId, bool admin, params string[] permisos)
        => new(Guid.NewGuid(), tenant, Guid.NewGuid(), platformUserId, "Usuario Prueba", admin,
            new HashSet<string>(permisos, StringComparer.OrdinalIgnoreCase), null);

    private static JsonElement Json(McpToolResult r) => JsonDocument.Parse(r.Json).RootElement;

    // ------------------------------------------------------------------ tokens

    [Fact]
    public async Task Token_se_emite_se_guarda_solo_el_hash_y_resuelve_al_usuario_con_sus_permisos()
    {
        var e = Nuevo(TenantA);
        var (pu, tu) = await SembrarUsuario(e, TenantA, TenantRole.Advisor, "conectar-ia", "formularios");

        var em = await e.Tokens.EmitirAsync(pu, "Claude de mi PC", 90);

        Assert.StartsWith("vmcp_", em.Token);
        var guardado = await e.Ctx.McpTokensPersonales.SingleAsync();
        Assert.NotEqual(em.Token, guardado.TokenHash);
        Assert.Equal(McpTokenService.Hash(em.Token), guardado.TokenHash);
        Assert.Equal(em.Token[..13], guardado.Prefijo);
        Assert.Contains("mcp.token.emitir", e.Audit.Acciones);

        var actor = await e.Tokens.ResolverAsync(em.Token);
        Assert.NotNull(actor);
        Assert.Equal(TenantA, actor!.TenantId);
        Assert.Equal(tu, actor.TenantUserId);
        Assert.Equal(pu, actor.PlatformUserId);
        Assert.False(actor.EsAdmin);
        Assert.True(actor.Puede("formularios"));
        Assert.False(actor.Puede("facturacion.snapshots"));
    }

    [Fact]
    public async Task Token_revocado_vencido_o_sin_permiso_conectar_ia_no_resuelve()
    {
        var e = Nuevo(TenantA);
        var (pu, _) = await SembrarUsuario(e, TenantA, TenantRole.Advisor, "conectar-ia");
        var revocado = await e.Tokens.EmitirAsync(pu, "revocado", null);
        Assert.True(await e.Tokens.RevocarAsync(pu, revocado.Info.Id));
        Assert.Null(await e.Tokens.ResolverAsync(revocado.Token));

        var vencido = await e.Tokens.EmitirAsync(pu, "vencido", 30);
        var t = await e.Ctx.McpTokensPersonales.SingleAsync(x => x.Id == vencido.Info.Id);
        t.ExpiraEn = DateTimeOffset.UtcNow.AddMinutes(-1);
        await e.Ctx.SaveChangesAsync();
        Assert.Null(await e.Tokens.ResolverAsync(vencido.Token));

        var (sinPermiso, _) = await SembrarUsuario(e, TenantA, TenantRole.Advisor, "formularios");
        var otro = await e.Tokens.EmitirAsync(sinPermiso, "sin permiso", null);
        Assert.Null(await e.Tokens.ResolverAsync(otro.Token));

        Assert.Null(await e.Tokens.ResolverAsync("vmcp_inventado"));
        Assert.Null(await e.Tokens.ResolverAsync("otro-formato"));
    }

    [Fact]
    public async Task Admin_de_la_entidad_resuelve_sin_permiso_explicito_y_usuario_inactivo_no()
    {
        var e = Nuevo(TenantA);
        var (admin, _) = await SembrarUsuario(e, TenantA, TenantRole.Admin);
        var tokAdmin = await e.Tokens.EmitirAsync(admin, "admin", null);
        var actor = await e.Tokens.ResolverAsync(tokAdmin.Token);
        Assert.NotNull(actor);
        Assert.True(actor!.EsAdmin);
        Assert.True(actor.Puede("facturacion.snapshots"));

        var (pu, tu) = await SembrarUsuario(e, TenantA, TenantRole.Advisor, "conectar-ia");
        var tok = await e.Tokens.EmitirAsync(pu, "inactivo", null);
        var user = await e.Ctx.TenantUsers.SingleAsync(x => x.Id == tu);
        user.Status = PlatformUserStatus.Blocked;
        await e.Ctx.SaveChangesAsync();
        Assert.Null(await e.Tokens.ResolverAsync(tok.Token));
    }

    [Fact]
    public async Task Tope_de_diez_tokens_activos_y_revocar_solo_los_propios()
    {
        var e = Nuevo(TenantA);
        var (pu, _) = await SembrarUsuario(e, TenantA, TenantRole.Advisor, "conectar-ia");
        var (otro, _) = await SembrarUsuario(e, TenantA, TenantRole.Advisor, "conectar-ia");
        McpTokenEmitido? primero = null;
        for (var i = 0; i < McpTokenService.MaxActivosPorUsuario; i++) { primero ??= await e.Tokens.EmitirAsync(pu, $"token {i}", null); if (i > 0) { await e.Tokens.EmitirAsync(pu, $"token {i}", null); } }
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Tokens.EmitirAsync(pu, "once", null));
        Assert.False(await e.Tokens.RevocarAsync(otro, primero!.Info.Id));
        Assert.True(await e.Tokens.RevocarAsync(pu, primero.Info.Id));
        await e.Tokens.EmitirAsync(pu, "reemplazo", null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Tokens.EmitirAsync(pu, "x", 7));
    }

    // ------------------------------------------------------------------ permisos y aislamiento

    [Fact]
    public async Task Herramientas_se_filtran_por_permiso_y_no_existe_borrar_formulario()
    {
        var e = Nuevo(TenantA);
        var soloForms = Actor(TenantA, Guid.NewGuid(), false, "formularios");
        var nombres = e.Toolset.GetSpecs(soloForms).Select(s => s.Name).ToList();
        Assert.Contains("crear_formulario", nombres);
        Assert.DoesNotContain("editar_celda", nombres);
        Assert.DoesNotContain(nombres, n => n.Contains("borrar") || n.Contains("eliminar"));

        var r = await e.Toolset.ExecuteAsync("listar_snapshots", "{}", soloForms, default);
        Assert.True(r.IsError);
        Assert.Contains("facturacion.snapshots", Json(r).GetProperty("error").GetString());

        var admin = Actor(TenantA, Guid.NewGuid(), true);
        Assert.Contains("agregar_filas", e.Toolset.GetSpecs(admin).Select(s => s.Name));
        Assert.All(e.Toolset.GetSpecs(admin), s => JsonDocument.Parse(s.InputSchemaJson));
    }

    [Fact]
    public async Task Formularios_de_otra_entidad_no_se_ven()
    {
        var bd = Guid.NewGuid().ToString();
        var a = Nuevo(TenantA, bd);
        var b = Nuevo(TenantB, bd);
        var actorA = Actor(TenantA, Guid.NewGuid(), true);
        var actorB = Actor(TenantB, Guid.NewGuid(), true);
        Assert.False((await a.Toolset.ExecuteAsync("crear_formulario", """{"codigo":"FO-A","nombre":"Solo A","motivo":"prueba de aislamiento"}""", actorA, default)).IsError);

        var lista = Json(await b.Toolset.ExecuteAsync("listar_formularios", "{}", actorB, default));
        Assert.Equal(0, lista.GetProperty("total").GetInt32());
        var ver = await b.Toolset.ExecuteAsync("ver_formulario", """{"formulario":"FO-A"}""", actorB, default);
        Assert.True(ver.IsError);
    }

    // ------------------------------------------------------------------ formularios

    [Theory]
    [InlineData(null, "1.0")]
    [InlineData("1.3", "1.4")]
    [InlineData("1.9", "1.10")]
    [InlineData("v2", "v3")]
    [InlineData("07", "08")]
    [InlineData("beta", "beta.1")]
    public void Siguiente_version(string? actual, string esperada) => Assert.Equal(esperada, VisalMcpToolset.SiguienteVersion(actual));

    [Fact]
    public async Task Crear_y_editar_campos_sube_la_version_y_conserva_propiedades()
    {
        var e = Nuevo(TenantA);
        var actor = Actor(TenantA, Guid.NewGuid(), false, "formularios");
        var schema = """{"children":[{"id":"s1","type":"section","label":"Datos","children":[{"id":"c1","type":"field","fieldType":"text","name":"motivo_consulta","label":"Motivo"}]}]}""";
        var crear = await e.Toolset.ExecuteAsync("crear_formulario",
            JsonSerializer.Serialize(new { codigo = "FO-MCP", nombre = "Formato MCP", schema_json = schema, motivo = "formato nuevo de prueba" }), actor, default);
        Assert.False(crear.IsError, crear.Json);
        var f = await e.Ctx.FormDefinitions.SingleAsync();
        Assert.Equal("1.0", f.Version);
        Assert.False(f.Activo);

        var editar = await e.Toolset.ExecuteAsync("editar_campo",
            """{"formulario":"FO-MCP","campo":"motivo_consulta","propiedades":{"required":true,"permiteFechaFutura":true,"placeholder":null},"motivo":"campo obligatorio"}""", actor, default);
        Assert.False(editar.IsError, editar.Json);
        Assert.Equal("1.1", Json(editar).GetProperty("version_nueva").GetString());

        var agregar = await e.Toolset.ExecuteAsync("agregar_campo",
            """{"formulario":"FO-MCP","padre":"s1","posicion":0,"nodo":{"type":"field","fieldType":"date","name":"fecha_control","label":"Fecha de control"},"motivo":"nueva fecha"}""", actor, default);
        Assert.False(agregar.IsError, agregar.Json);

        f = await e.Ctx.FormDefinitions.AsNoTracking().SingleAsync();
        Assert.Equal("1.2", f.Version);
        var raiz = JsonDocument.Parse(f.SchemaJson).RootElement;
        var hijos = raiz.GetProperty("children")[0].GetProperty("children");
        Assert.Equal("fecha_control", hijos[0].GetProperty("name").GetString());
        Assert.True(hijos[1].GetProperty("required").GetBoolean());
        Assert.True(hijos[1].GetProperty("permiteFechaFutura").GetBoolean());

        var activar = await e.Toolset.ExecuteAsync("editar_propiedades_formulario", """{"formulario":"FO-MCP","activo":true,"motivo":"listo para usar"}""", actor, default);
        Assert.False(activar.IsError, activar.Json);
        Assert.True((await e.Ctx.FormDefinitions.AsNoTracking().SingleAsync()).Activo);
        Assert.Contains("form-definition.update", e.Audit.Acciones);
    }

    [Fact]
    public async Task Esquema_invalido_o_prefill_con_fuente_inexistente_se_rechaza_sin_guardar()
    {
        var e = Nuevo(TenantA);
        var actor = Actor(TenantA, Guid.NewGuid(), false, "formularios");
        await e.Toolset.ExecuteAsync("crear_formulario", """{"codigo":"FO-1","nombre":"Uno","motivo":"base de la prueba"}""", actor, default);

        var dup = await e.Toolset.ExecuteAsync("reemplazar_esquema",
            """{"formulario":"FO-1","schema_json":"{\"children\":[{\"id\":\"x\",\"type\":\"field\",\"name\":\"a\"},{\"id\":\"x\",\"type\":\"field\",\"name\":\"b\"}]}","motivo":"ids repetidos"}""", actor, default);
        Assert.True(dup.IsError);
        Assert.Contains("repetido", Json(dup).GetProperty("error").GetString());

        var pre = await e.Toolset.ExecuteAsync("actualizar_prefill",
            """{"formulario":"FO-1","prefill_routes_json":"{\"routes\":[{\"name\":\"x\",\"sourceModule\":\"noexiste\",\"mappings\":[]}]}","motivo":"fuente mala"}""", actor, default);
        Assert.True(pre.IsError);

        var sinMotivo = await e.Toolset.ExecuteAsync("editar_propiedades_formulario", """{"formulario":"FO-1","nombre":"Otro"}""", actor, default);
        Assert.True(sinMotivo.IsError);
        Assert.Equal("1.0", (await e.Ctx.FormDefinitions.AsNoTracking().SingleAsync()).Version);
    }

    // ------------------------------------------------------------------ snapshots

    private static async Task<(Guid SnapId, Guid FilaId)> SembrarSnapshot(Entorno e, EstadoSnapshot estado)
    {
        var snap = new FacturacionSnapshot
        {
            TenantId = TenantA, Nombre = "ASMET Diciembre", Tipo = TipoSnapshot.RelacionFacturas, Estado = estado,
            FiltrosJson = "{\"aseguradoraId\":\"" + Guid.NewGuid() + "\",\"fechaInicio\":\"2026-12-01\",\"sucursalIds\":[\"" + Guid.NewGuid() + "\"]}",
            FechaEjecucionInicio = DateTimeOffset.UtcNow, TotalFilas = 1
        };
        var fila = new FacturacionSnapshotFila
        {
            TenantId = TenantA, SnapshotId = snap.Id, NumeroFila = 1,
            DatosJson = "{\"HC N\u00b0\":\"HC-000001\",\"C\u00f3d. Asignaci\u00f3n\":\"AS-000001\",\"Valor Total\":2526374.00,\"Archivo json\":\"AP\"}"
        };
        e.Ctx.FacturacionSnapshots.Add(snap);
        e.Ctx.FacturacionSnapshotFilas.Add(fila);
        await e.Ctx.SaveChangesAsync();
        return (snap.Id, fila.Id);
    }

    private static async Task<HistoriaClinica> SembrarHc(Entorno e, long consecutivo)
    {
        var hc = new HistoriaClinica { TenantId = TenantA, Consecutivo = consecutivo, PacienteId = Guid.NewGuid(), FormDefinitionId = Guid.NewGuid(), Estado = HistoriaClinicaEstado.Cerrada, FechaCierre = DateTimeOffset.UtcNow };
        e.Ctx.HistoriasClinicas.Add(hc);
        await e.Ctx.SaveChangesAsync();
        return hc;
    }

    [Fact]
    public async Task Editar_celda_numerica_sigue_numerica_y_archivado_no_se_toca()
    {
        var e = Nuevo(TenantA);
        var actor = Actor(TenantA, Guid.NewGuid(), false, "facturacion.snapshots");
        var (snap, fila) = await SembrarSnapshot(e, EstadoSnapshot.Vigente);

        var r = await e.Toolset.ExecuteAsync("editar_celda",
            JsonSerializer.Serialize(new { snapshot = snap, fila_id = fila, columna = "Valor Total", valor = "2600000.50", motivo = "ajuste de tarifa pactada" }), actor, default);
        Assert.False(r.IsError, r.Json);
        var datos = JsonDocument.Parse((await e.Ctx.FacturacionSnapshotFilas.AsNoTracking().SingleAsync()).DatosJson).RootElement;
        Assert.Equal(JsonValueKind.Number, datos.GetProperty("Valor Total").ValueKind);
        Assert.Equal(2600000.50m, datos.GetProperty("Valor Total").GetDecimal());
        var cambio = await e.Ctx.FacturacionSnapshotFilaCambios.SingleAsync();
        Assert.Equal("ajuste de tarifa pactada", cambio.Motivo);
        Assert.Equal(actor.PlatformUserId, cambio.ActorUserId);

        var mala = await e.Toolset.ExecuteAsync("editar_celda",
            JsonSerializer.Serialize(new { snapshot = snap, fila_id = fila, columna = "Valor total", valor = "1", motivo = "columna mal escrita" }), actor, default);
        Assert.True(mala.IsError);
        Assert.Contains("Valor Total", Json(mala).GetProperty("error").GetString());

        var s = await e.Ctx.FacturacionSnapshots.SingleAsync();
        s.Estado = EstadoSnapshot.Archivado;
        await e.Ctx.SaveChangesAsync();
        var archivado = await e.Toolset.ExecuteAsync("editar_celda",
            JsonSerializer.Serialize(new { snapshot = snap, fila_id = fila, columna = "Archivo json", valor = "AC", motivo = "no debe pasar" }), actor, default);
        Assert.True(archivado.IsError);
        Assert.Contains("Vigentes", Json(archivado).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Agregar_filas_desde_hc_usa_solo_la_eps_omite_duplicadas_y_deja_traza()
    {
        var e = Nuevo(TenantA);
        var (snap, _) = await SembrarSnapshot(e, EstadoSnapshot.Vigente);
        var ya = await SembrarHc(e, 1);
        var nueva = await SembrarHc(e, 2);
        var actor = Actor(TenantA, Guid.NewGuid(), false, "facturacion.snapshots");

        var r = await e.Toolset.ExecuteAsync("agregar_filas",
            JsonSerializer.Serialize(new { snapshot = snap, historias = new[] { "HC-000001", "HC-000002", "HC-999999" }, motivo = "faltaban en el corte" }), actor, default);
        Assert.False(r.IsError, r.Json);
        var j = Json(r);
        Assert.Equal(1, j.GetProperty("agregadas").GetArrayLength());
        var omitidas = j.GetProperty("omitidas").EnumerateArray().Select(x => x.GetString()).ToList();
        Assert.Contains(omitidas, o => o!.StartsWith("HC-999999"));
        Assert.Contains(omitidas, o => o!.StartsWith("HC-000001") && o.Contains("ya tiene fila"));

        // Filtros enviados al builder: solo la EPS + las HC (sin periodo ni sedes).
        using var f = JsonDocument.Parse(e.Builder.UltimosFiltros!);
        Assert.True(f.RootElement.TryGetProperty("aseguradoraId", out _));
        Assert.False(f.RootElement.TryGetProperty("fechaInicio", out _));
        Assert.False(f.RootElement.TryGetProperty("sucursalIds", out _));

        var s = await e.Ctx.FacturacionSnapshots.AsNoTracking().SingleAsync();
        Assert.Equal(2, s.TotalFilas);
        var nuevaFila = await e.Ctx.FacturacionSnapshotFilas.AsNoTracking().SingleAsync(x => x.NumeroFila == 2);
        Assert.Contains("HC-000002", nuevaFila.DatosJson);
        Assert.Single(await e.Ctx.FacturacionSnapshotFilaCambios.Where(c => c.ColumnaOriginal == FacturacionSnapshotService.ColumnaFilaAgregada).ToListAsync());
        Assert.NotEqual(Guid.Empty, nueva.Id);
        Assert.NotEqual(Guid.Empty, ya.Id);
    }

    [Fact]
    public async Task Quitar_fila_exige_motivo_y_guarda_la_fila_en_la_traza()
    {
        var e = Nuevo(TenantA);
        var (snap, fila) = await SembrarSnapshot(e, EstadoSnapshot.Vigente);
        var actor = Actor(TenantA, Guid.NewGuid(), false, "facturacion.snapshots");

        var corto = await e.Toolset.ExecuteAsync("quitar_fila", JsonSerializer.Serialize(new { snapshot = snap, fila_id = fila, motivo = "corto" }), actor, default);
        Assert.True(corto.IsError);

        var r = await e.Toolset.ExecuteAsync("quitar_fila",
            JsonSerializer.Serialize(new { snapshot = snap, fila_id = fila, motivo = "historia duplicada de otro corte" }), actor, default);
        Assert.False(r.IsError, r.Json);
        Assert.Empty(await e.Ctx.FacturacionSnapshotFilas.ToListAsync());
        Assert.Equal(0, (await e.Ctx.FacturacionSnapshots.AsNoTracking().SingleAsync()).TotalFilas);
        var cambio = await e.Ctx.FacturacionSnapshotFilaCambios.SingleAsync();
        Assert.Equal(FacturacionSnapshotService.ColumnaFilaQuitada, cambio.ColumnaOriginal);
        Assert.Contains("HC-000001", cambio.ValorAntes);
        Assert.NotNull(r.AuditBefore);
    }

    [Fact]
    public async Task Columna_en_lote_exige_confirmar_el_total_de_filas()
    {
        var e = Nuevo(TenantA);
        var (snap, _) = await SembrarSnapshot(e, EstadoSnapshot.Vigente);
        var actor = Actor(TenantA, Guid.NewGuid(), true);
        var mal = await e.Toolset.ExecuteAsync("editar_columna_en_lote",
            JsonSerializer.Serialize(new { snapshot = snap, columna = "Archivo json", valor = "AC", confirmar_total_filas = 5, motivo = "cambio masivo" }), actor, default);
        Assert.True(mal.IsError);
        var bien = await e.Toolset.ExecuteAsync("editar_columna_en_lote",
            JsonSerializer.Serialize(new { snapshot = snap, columna = "Archivo json", valor = "AC", confirmar_total_filas = 1, motivo = "cambio masivo" }), actor, default);
        Assert.False(bien.IsError, bien.Json);
        Assert.Equal(1, Json(bien).GetProperty("filas_cambiadas").GetInt32());
    }

    // ------------------------------------------------------------------ IMP-149 OAuth

    [Theory]
    [InlineData("https://chatgpt.com/connector_platform_oauth_redirect", "ChatGPT")]
    [InlineData("https://chat.openai.com/aip/x/oauth/callback", "ChatGPT")]
    [InlineData("https://claude.ai/api/mcp/auth_callback", "Claude")]
    [InlineData("https://claude.com/api/mcp/auth_callback", "Claude")]
    [InlineData("http://chatgpt.com/cb", null)]
    [InlineData("https://chatgpt.com.evil.com/cb", null)]
    [InlineData("https://evil.com/chatgpt.com", null)]
    [InlineData("https://user@claude.ai/cb", null)]
    [InlineData("https://claude.ai:8443/cb", null)]
    [InlineData("http://localhost:3000/cb", null)]
    [InlineData("", null)]
    public void Imp149_solo_retornos_https_de_ChatGPT_y_Claude(string uri, string? esperado)
        => Assert.Equal(esperado, McpOAuth.ClientePorRedirect(uri));

    [Fact]
    public void Imp149_pkce_s256()
    {
        // Ejemplo del RFC 7636 (apendice B).
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        Assert.True(McpOAuth.VerificarPkce(verifier, challenge));
        Assert.False(McpOAuth.VerificarPkce(verifier + "x", challenge));
        Assert.False(McpOAuth.VerificarPkce("corto", challenge));
        Assert.False(McpOAuth.VerificarPkce(null, challenge));
    }

    [Fact]
    public async Task Imp149_token_oauth_dura_90_dias_y_reemplaza_el_anterior_del_mismo_cliente()
    {
        var e = Nuevo(TenantA);
        var (pu, _) = await SembrarUsuario(e, TenantA, TenantRole.Advisor, "conectar-ia", "formularios");
        var manual = await e.Tokens.EmitirAsync(pu, "Claude de mi PC", null);

        var primero = await e.Tokens.EmitirOAuthAsync(pu, McpOAuth.NombreToken("ChatGPT"));
        var segundo = await e.Tokens.EmitirOAuthAsync(pu, McpOAuth.NombreToken("ChatGPT"));

        Assert.Equal("ChatGPT (OAuth)", segundo.Info.Nombre);
        Assert.NotNull(segundo.Info.ExpiraEn);
        Assert.InRange((segundo.Info.ExpiraEn!.Value - DateTimeOffset.UtcNow).TotalDays, 89.9, 90.1);
        Assert.Null(await e.Tokens.ResolverAsync(primero.Token));
        Assert.NotNull(await e.Tokens.ResolverAsync(segundo.Token));
        Assert.NotNull(await e.Tokens.ResolverAsync(manual.Token));
    }
}
