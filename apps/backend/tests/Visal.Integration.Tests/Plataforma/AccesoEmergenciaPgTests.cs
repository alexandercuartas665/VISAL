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
/// Capa 20 Ola 2 recortada (doc 3 seccion 2) sobre Postgres 16 con todas las migraciones: AddPlataformaAccesoEmergencia
/// crea los 3 indices parciales; el UNIQUE parcial impide dos activos por usuario-paciente pero no bloquea uno nuevo
/// tras un Vencido o Revocado; dos solicitudes simultaneas terminan en un solo acceso (la que pierde la carrera
/// devuelve el existente, no un error); el auditor suma LecturasRegistradas con UPDATE atomico.
/// </summary>
public sealed class AccesoEmergenciaPgTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _pg = new PostgreSqlBuilder("postgres:16-alpine").Build();
    private static readonly Guid Usuario = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaae20");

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

    private async Task<(Guid Tenant, Guid Paciente)> SembrarAsync()
    {
        var t = Guid.CreateVersion7();
        await using (var ctx = NewContext(null))
        {
            ctx.Tenants.Add(new Tenant { Id = t, Name = "Tenant " + t.ToString("N")[..8] });
            if (!await ctx.PlatformUsers.AnyAsync(u => u.Id == Usuario))
            {
                ctx.PlatformUsers.Add(new PlatformUser { Id = Usuario, Email = "btg@visal.test", DisplayName = "Medico BTG" });
            }
            await ctx.SaveChangesAsync();
        }
        var p = new Paciente { TenantId = t, TipoDocumento = "CC", NumeroDocumento = "77" + t.ToString("N")[..6], NombreCompleto = "PACIENTE PG" };
        await using (var ctx = NewContext(t))
        {
            ctx.Pacientes.Add(p);
            await ctx.SaveChangesAsync();
        }
        return (t, p.Id);
    }

    private (AccesoEmergenciaService Accesos, ClinicalReadAuditor Auditor) Servicios(Guid tenantId)
    {
        var tenant = new FixedTenant(tenantId);
        var factory = new Factory(this, tenantId);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var politicas = new PoliticaAccesoClinicoService(factory, tenant, cache, new AuditWriter(factory.Create()));
        var accesos = new AccesoEmergenciaService(factory, tenant, politicas, new AuditWriter(factory.Create()), new NullClinicalAccessOrigen(),
            new SinAviso(), NullLogger<AccesoEmergenciaService>.Instance);
        var auditor = new ClinicalReadAuditor(factory, tenant, politicas, new RelacionAsistencialResolver(factory, tenant, cache),
            new NullClinicalAccessOrigen(), NullLogger<ClinicalReadAuditor>.Instance);
        return (accesos, auditor);
    }

    private static SolicitarAccesoEmergenciaCmd Cmd(Guid pac) =>
        new(pac, null, AccesoEmergenciaMotivo.CodigoActivado, "Codigo azul activado en la sala, se requiere la historia");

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

    [Fact]
    public async Task Migracion_crea_los_3_indices_parciales()
    {
        var defs = await ScalarsAsync("SELECT indexname || ' | ' || indexdef FROM pg_indexes WHERE tablename = 'accesos_emergencia' ORDER BY 1");
        Assert.Contains(defs, d => d.StartsWith("ux_accesos_emergencia_activo") && d.Contains("UNIQUE") && d.Contains("(tenant_id, usuario_id, paciente_id)") && d.Contains("WHERE (estado = 0)"));
        Assert.Contains(defs, d => d.StartsWith("ix_accesos_emergencia_vencimiento") && d.Contains("(tenant_id, estado, vence_en)") && d.Contains("WHERE (estado = 0)"));
        Assert.Contains(defs, d => d.StartsWith("ix_accesos_emergencia_revision_pendiente") && d.Contains("(tenant_id, revision, revision_vence_en)") && d.Contains("WHERE (revision = 0)"));
        Assert.Contains(defs, d => d.StartsWith("pk_accesos_emergencia"));
    }

    [Fact]
    public async Task Unique_parcial_impide_dos_activos_pero_no_tras_vencido_o_revocado()
    {
        var (t, pac) = await SembrarAsync();
        AccesoEmergencia Nuevo(AccesoEmergenciaEstado e) => new()
        {
            TenantId = t, UsuarioId = Usuario, PacienteId = pac, Motivo = AccesoEmergenciaMotivo.Otro, Justificacion = "x",
            SolicitadoEn = DateTimeOffset.UtcNow, VenceEn = DateTimeOffset.UtcNow.AddHours(1), RevisionVenceEn = DateTimeOffset.UtcNow.AddHours(72), Estado = e,
        };
        await using (var ctx = NewContext(t))
        {
            ctx.AccesosEmergencia.AddRange(Nuevo(AccesoEmergenciaEstado.Vencido), Nuevo(AccesoEmergenciaEstado.Revocado), Nuevo(AccesoEmergenciaEstado.Activo));
            await ctx.SaveChangesAsync();
        }
        await using (var ctx = NewContext(t))
        {
            ctx.AccesosEmergencia.Add(Nuevo(AccesoEmergenciaEstado.Activo));
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
            Assert.Equal("23505", (ex.InnerException as PostgresException)?.SqlState);
        }
        Assert.Equal("3", Assert.Single(await ScalarsAsync($"SELECT count(*) FROM accesos_emergencia WHERE tenant_id = '{t}'")));
    }

    [Fact]
    public async Task Solicitar_libera_el_vencido_en_la_misma_transaccion_y_dos_solicitudes_simultaneas_dejan_un_solo_acceso()
    {
        var (t, pac) = await SembrarAsync();
        await using (var ctx = NewContext(t))
        {
            ctx.AccesosEmergencia.Add(new AccesoEmergencia
            {
                TenantId = t, UsuarioId = Usuario, PacienteId = pac, Motivo = AccesoEmergenciaMotivo.Otro, Justificacion = "vencido",
                SolicitadoEn = DateTimeOffset.UtcNow.AddHours(-5), VenceEn = DateTimeOffset.UtcNow.AddMinutes(-1), RevisionVenceEn = DateTimeOffset.UtcNow.AddHours(60),
            });
            await ctx.SaveChangesAsync();
        }

        var resultados = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => Servicios(t).Accesos.SolicitarAsync(Cmd(pac), true))));

        Assert.Single(resultados.Select(r => r.Id).Distinct());
        var estados = await ScalarsAsync($"SELECT estado::text FROM accesos_emergencia WHERE tenant_id = '{t}' ORDER BY solicitado_en");
        Assert.Equal(new[] { "1", "0" }, estados);   // el vencido quedo Vencido; un solo Activo
        Assert.Equal("1", Assert.Single(await ScalarsAsync($"SELECT count(*) FROM super_admin_audit_logs WHERE tenant_id = '{t}' AND action_name = 'plataforma.acceso_emergencia.solicitar'")));
    }

    [Fact]
    public async Task Auditor_suma_lecturas_registradas_con_update_atomico()
    {
        var (t, pac) = await SembrarAsync();
        var (accesos, auditor) = Servicios(t);
        var a = await accesos.SolicitarAsync(Cmd(pac), true);

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(pac,
            ObjetoClinicoTipo.HistoriaClinica, Guid.NewGuid(), "HC-BTG", "/e2e", AccesoClinicoFinalidad.Emergencia, null, a.Id, null)))));

        Assert.Equal("5", Assert.Single(await ScalarsAsync($"SELECT lecturas_registradas FROM accesos_emergencia WHERE id = '{a.Id}'")));
        Assert.Equal("5", Assert.Single(await ScalarsAsync($"SELECT count(*) FROM audit_lecturas_hc WHERE acceso_emergencia_id = '{a.Id}'")));
    }

    private sealed class SinAviso : IPlataformaAlertNotifier
    {
        public Task NotificarAsync(PlataformaAlerta alerta, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class Factory(AccesoEmergenciaPgTests owner, Guid tenantId) : IApplicationDbContextFactory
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
