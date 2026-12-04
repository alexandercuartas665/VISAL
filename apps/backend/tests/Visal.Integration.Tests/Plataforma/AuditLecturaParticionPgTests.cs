using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Testcontainers.PostgreSql;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;

namespace Visal.Integration.Tests.Plataforma;

/// <summary>
/// Capa 20 Ola 1 (doc 3 seccion 1, D6) sobre Postgres 16 real con todas las migraciones: la migracion
/// AddPlataformaAuditoriaLectura crea audit_lecturas_hc particionada por mes (padre + DEFAULT + mes actual y
/// siguiente), PK compuesta (id, ocurrido_en) y los 4 indices; los inserts por EF (con el interceptor de
/// auditoria) van al padre y Postgres los enruta; la consulta respeta el filtro de tenant; la politica es una por tenant.
/// </summary>
public sealed class AuditLecturaParticionPgTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private static readonly Guid Usuario = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaa20");

    public async Task InitializeAsync()
    {
        await _pg.StartAsync();
        await using var ctx = NewContext(null);
        await ctx.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _pg.DisposeAsync();

    private VisalDbContext NewContext(Guid? tenantId)
    {
        var tenant = new FixedTenant(tenantId);
        var options = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(_pg.GetConnectionString())
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new AuditableTenantInterceptor(tenant, TimeProvider.System))
            .Options;
        return new VisalDbContext(options, tenant);
    }

    private async Task<Guid> NuevoTenantAsync()
    {
        var id = Guid.CreateVersion7();
        await using var ctx = NewContext(null);
        ctx.Tenants.Add(new Tenant { Id = id, Name = "Tenant " + id.ToString("N")[..8] });
        await ctx.SaveChangesAsync();
        return id;
    }

    private (ClinicalReadAuditor Auditor, AuditLecturaConsultaService Consulta, PoliticaAccesoClinicoService Politicas) Servicios(Guid tenantId)
    {
        var tenant = new FixedTenant(tenantId);
        var factory = new Factory(this, tenantId);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var politicas = new PoliticaAccesoClinicoService(factory, tenant, cache, new AuditWriter(factory.Create()));
        var resolver = new RelacionAsistencialResolver(factory, tenant, cache);
        var auditor = new ClinicalReadAuditor(factory, tenant, politicas, resolver, new NullClinicalAccessOrigen(), NullLogger<ClinicalReadAuditor>.Instance);
        return (auditor, new AuditLecturaConsultaService(factory, tenant), politicas);
    }

    private async Task<List<string>> ScalarsAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_pg.GetConnectionString());
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        var r = new List<string>();
        await using var rd = await cmd.ExecuteReaderAsync();
        while (await rd.ReadAsync()) r.Add(rd.GetValue(0)?.ToString() ?? "");
        return r;
    }

    private static string Mes(DateTime utc) => "audit_lecturas_hc_" + utc.ToString("yyyy_MM");

    [Fact]
    public async Task Migracion_crea_padre_particionado_default_mes_actual_y_siguiente_pk_compuesta_e_indices()
    {
        Assert.Single(await ScalarsAsync("SELECT relname FROM pg_class c JOIN pg_partitioned_table p ON p.partrelid = c.oid WHERE relname = 'audit_lecturas_hc'"));

        var hijas = await ScalarsAsync("SELECT c.relname FROM pg_inherits i JOIN pg_class c ON c.oid = i.inhrelid JOIN pg_class p ON p.oid = i.inhparent WHERE p.relname = 'audit_lecturas_hc' ORDER BY 1");
        var hoy = DateTime.UtcNow;
        Assert.Contains("audit_lecturas_hc_default", hijas);
        Assert.Contains(Mes(hoy), hijas);
        Assert.Contains(Mes(new DateTime(hoy.Year, hoy.Month, 1).AddMonths(1)), hijas);
        Assert.Equal(3, hijas.Count);

        var pk = await ScalarsAsync("SELECT a.attname FROM pg_index i JOIN pg_class c ON c.oid = i.indrelid JOIN pg_attribute a ON a.attrelid = c.oid AND a.attnum = ANY(i.indkey) WHERE c.relname = 'audit_lecturas_hc' AND i.indisprimary ORDER BY 1");
        Assert.Equal(new[] { "id", "ocurrido_en" }, pk);

        var indices = await ScalarsAsync("SELECT indexname FROM pg_indexes WHERE tablename = 'audit_lecturas_hc' ORDER BY 1");
        Assert.Contains("ix_audit_lecturas_hc_tenant_paciente", indices);
        Assert.Contains("ix_audit_lecturas_hc_tenant_usuario", indices);
        Assert.Contains("ix_audit_lecturas_hc_sin_relacion", indices);
        Assert.Contains("ix_audit_lecturas_hc_acceso_emergencia", indices);
        // Heredados por cada particion (ej. la del mes actual).
        Assert.Equal(5, (await ScalarsAsync($"SELECT indexname FROM pg_indexes WHERE tablename = '{Mes(hoy)}'")).Count); // 4 + pk
    }

    [Fact]
    public async Task Insert_del_auditor_va_a_la_particion_del_mes_y_fechas_fuera_van_a_default()
    {
        var t = await NuevoTenantAsync();
        var (auditor, _, _) = Servicios(t);
        var pac = Guid.NewGuid();
        await auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(pac, ObjetoClinicoTipo.HistoriaClinica, Guid.NewGuid(), "HC-PG-1", "/atencion",
            AccesoClinicoFinalidad.AtencionDirecta, null, null, "{\"tab\":\"x\"}"));

        // Fila fuera de las particiones creadas (anio 2031) por EF directo.
        await using (var ctx = NewContext(t))
        {
            ctx.AuditLecturasHc.Add(new AuditLecturaHc
            {
                TenantId = t, UsuarioId = Usuario, PacienteId = pac, ObjetoTipo = ObjetoClinicoTipo.Episodio, ObjetoId = Guid.NewGuid(),
                ObjetoNumero = "HC-PG-2031", Accion = AccesoClinicoAccion.Lectura, Finalidad = AccesoClinicoFinalidad.Auditoria, Pantalla = "/x",
                OcurridoEn = new DateTimeOffset(2031, 1, 15, 0, 0, 0, TimeSpan.Zero),
            });
            await ctx.SaveChangesAsync();
        }

        var destino = await ScalarsAsync($"SELECT tableoid::regclass::text || '|' || objeto_numero || '|' || (created_at IS NOT NULL) FROM audit_lecturas_hc WHERE tenant_id = '{t}' ORDER BY ocurrido_en");
        Assert.Equal(new[] { $"{Mes(DateTime.UtcNow)}|HC-PG-1|true", "audit_lecturas_hc_default|HC-PG-2031|true" }, destino);
        Assert.Equal("{\"tab\": \"x\"}", Assert.Single(await ScalarsAsync($"SELECT detalle_json::text FROM audit_lecturas_hc WHERE tenant_id = '{t}' AND objeto_numero = 'HC-PG-1'")));
    }

    [Fact]
    public async Task Consulta_y_resumen_respetan_el_tenant_en_postgres()
    {
        var a = await NuevoTenantAsync();
        var b = await NuevoTenantAsync();
        var sa = Servicios(a);
        var sb = Servicios(b);
        await sa.Auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(Guid.NewGuid(), ObjetoClinicoTipo.NotaMedica, Guid.NewGuid(), "NM-1", "/atencion",
            AccesoClinicoFinalidad.AtencionDirecta, null, null, null));
        await sa.Auditor.RegistrarExportacionAsync(new ExportacionClinicaCmd(null, ObjetoClinicoTipo.Exportacion, "GET /x.csv", 7, "{\"a\":1}"));

        var ahora = DateTimeOffset.UtcNow;
        var filtro = new AuditLecturaFiltro(null, null, null, null, null, false, false, null, null, AuditLecturaFuente.AuditLectura, null, null, ahora.AddHours(-1), ahora.AddHours(1));
        var pa = await sa.Consulta.ListarAsync(filtro, 1, 50);
        Assert.Equal(2, pa.Total);
        Assert.Equal(0, (await sb.Consulta.ListarAsync(filtro, 1, 50)).Total);

        var r = Assert.Single(await sa.Consulta.ResumenPorUsuarioAsync(ahora.AddHours(-1), ahora.AddHours(1)));
        Assert.Equal(1, r.Lecturas);
        Assert.Equal(1, r.Exportaciones);
        Assert.Equal(1, r.SinRelacion);        // la lectura sin relacion; la exportacion sin paciente no cuenta
        Assert.Equal(1, r.PacientesDistintos);
        Assert.Empty(await sb.Consulta.ResumenPorUsuarioAsync(ahora.AddHours(-1), ahora.AddHours(1)));

        var lineas = new List<string>();
        await foreach (var l in sa.Consulta.ExportarCsvAsync(filtro)) lineas.Add(l);
        Assert.Equal(3, lineas.Count);
    }

    [Fact]
    public async Task Politica_es_una_por_tenant()
    {
        var t = await NuevoTenantAsync();
        var (_, _, politicas) = Servicios(t);
        await politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { AuditarBusquedasPaciente = true });
        await politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { AuditarBusquedasPaciente = false });
        await using (var ctx = NewContext(t))
        {
            Assert.Equal(1, await ctx.PoliticasAccesoClinico.CountAsync());
            ctx.PoliticasAccesoClinico.Add(new PoliticaAccesoClinico { TenantId = t });
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        }
    }

    private sealed class Factory(AuditLecturaParticionPgTests owner, Guid tenantId) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.NewContext(tenantId);
    }

    private sealed class FixedTenant(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => Usuario;
        public Guid? SucursalId => null;
    }
}
