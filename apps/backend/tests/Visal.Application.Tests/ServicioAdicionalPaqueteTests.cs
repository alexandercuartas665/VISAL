using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-121: en Asignacion se puede sumar al lote de un paquete un servicio que NO esta en
/// la definicion del paquete. Comparte instancia/codigo del paquete, queda marcado como
/// adicional y nunca lleva el valor pactado.
/// </summary>
public sealed class ServicioAdicionalPaqueteTests
{
    private static readonly Guid Tenant = Guid.Parse("12112112-1211-2112-1121-121121121121");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class NoopAudit : IAuditWriter
    {
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
    }

    private static (VisalDbContext ctx, AsignacionService svc) Nuevo()
    {
        var tc = new FakeTenantContext { TenantId = Tenant };
        var ctx = new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(new AuditableTenantInterceptor(tc, TimeProvider.System))
                .Options,
            tc);
        return (ctx, new AsignacionService(tc, new NoopAudit(), new TestDbContextFactory(ctx, tc)));
    }

    private static AsignacionItemRequest Item(string nombre, Guid? instancia, string? paquete,
        decimal? valor = null, bool adicional = false) =>
        new(Guid.NewGuid().ToString(), nombre, "TERAPIA", "TERAPIA", 4, "AUT-1",
            2026, 12, 12, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), null, null,
            instancia, paquete, valor, "02", "Derivado de consulta externa",
            EsAdicionalPaquete: adicional);

    private static async Task<Paciente> SembrarPaciente(VisalDbContext ctx)
    {
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "121", NombreCompleto = "PACIENTE PAQUETE" };
        ctx.Add(pac);
        await ctx.SaveChangesAsync();
        return pac;
    }

    [Fact]
    public async Task Adicional_entra_al_lote_del_paquete_marcado_y_sin_valor()
    {
        var (ctx, svc) = Nuevo();
        var pac = await SembrarPaciente(ctx);
        var inst = Guid.NewGuid();

        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[]
        {
            Item("TERAPIA FISICA", inst, "PQ-01", valor: 900000m),
            // Aunque un cliente mande valor en el adicional, no debe guardarse.
            Item("VALORACION EXTRA", inst, "PQ-01", valor: 50000m, adicional: true),
        }), Guid.NewGuid());

        var filas = await ctx.Asignaciones.AsNoTracking().ToListAsync();
        Assert.Equal(2, filas.Count);
        Assert.Single(filas.Select(f => f.LoteId).Distinct());
        Assert.All(filas, f => Assert.Equal(inst, f.PaqueteInstanciaId));
        Assert.All(filas, f => Assert.Equal("PQ-01", f.PaqueteCodigo));

        var adic = filas.Single(f => f.NombreServicio == "VALORACION EXTRA");
        Assert.True(adic.EsAdicionalPaquete);
        Assert.Null(adic.PaqueteValorPactado);

        var base_ = filas.Single(f => f.NombreServicio == "TERAPIA FISICA");
        Assert.False(base_.EsAdicionalPaquete);
        Assert.Equal(900000m, base_.PaqueteValorPactado);
    }

    [Fact]
    public async Task Adicional_primero_en_el_lote_no_se_lleva_el_valor_del_paquete()
    {
        var (ctx, svc) = Nuevo();
        var pac = await SembrarPaciente(ctx);
        var inst = Guid.NewGuid();

        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[]
        {
            Item("VALORACION EXTRA", inst, "PQ-01", adicional: true),
            Item("TERAPIA FISICA", inst, "PQ-01", valor: 900000m),
        }), Guid.NewGuid());

        var filas = await ctx.Asignaciones.AsNoTracking().ToListAsync();
        Assert.Equal(900000m, filas.Single(f => !f.EsAdicionalPaquete).PaqueteValorPactado);
        Assert.Null(filas.Single(f => f.EsAdicionalPaquete).PaqueteValorPactado);
    }

    [Fact]
    public async Task Adicional_sin_paquete_se_rechaza()
    {
        var (ctx, svc) = Nuevo();
        var pac = await SembrarPaciente(ctx);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[]
            {
                Item("VALORACION EXTRA", null, null, adicional: true),
            }), Guid.NewGuid()));
        Assert.Contains("lote de un paquete", ex.Message);
        Assert.Empty(await ctx.Asignaciones.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Servicio_normal_queda_no_adicional()
    {
        var (ctx, svc) = Nuevo();
        var pac = await SembrarPaciente(ctx);

        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[]
        {
            Item("CONSULTA", null, null),
        }), Guid.NewGuid());

        var fila = await ctx.Asignaciones.AsNoTracking().SingleAsync();
        Assert.False(fila.EsAdicionalPaquete);
        Assert.Null(fila.PaqueteInstanciaId);
    }
}
