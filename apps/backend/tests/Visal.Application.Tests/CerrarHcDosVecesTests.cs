using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-116: un segundo "Guardar definitivamente" (doble clic) llegaba con el formulario vacio
/// y guardaba "{}" encima de la nota ya cerrada.
/// </summary>
public sealed class CerrarHcDosVecesTests
{
    private static readonly Guid Tenant = Guid.Parse("cececece-cece-cece-cece-cececececece");
    private const string Nota = "{\"nota\":\"paciente estable\",\"sexo\":\"FEMENINO\"}";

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

    private static VisalDbContext NewCtx() =>
        new(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FakeTenantContext { TenantId = Tenant });

    private static HistoriaClinicaService Svc(VisalDbContext ctx) =>
        new(new FakeTenantContext { TenantId = Tenant }, new NoopAudit(),
            null!, null!, null!, null!, null!, null!, new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }), TimeProvider.System);

    private static async Task<Guid> SembrarAsync(VisalDbContext ctx)
    {
        var hc = new HistoriaClinica
        {
            TenantId = Tenant, PacienteId = Guid.NewGuid(), FormDefinitionId = Guid.NewGuid(),
            FechaApertura = DateTimeOffset.UtcNow, Estado = HistoriaClinicaEstado.Abierta,
        };
        ctx.HistoriasClinicas.Add(hc);
        await ctx.SaveChangesAsync();
        return hc.Id;
    }

    private static Task<HistoriaClinica> LeerAsync(VisalDbContext ctx, Guid id) =>
        ctx.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == id);

    [Theory]
    [InlineData("{}")]
    [InlineData("")]
    [InlineData("{\"nota\":\"otra pestana vieja\"}")]
    public async Task Segundo_cierre_no_toca_la_nota(string segundo)
    {
        await using var ctx = NewCtx();
        var id = await SembrarAsync(ctx);
        var svc = Svc(ctx);

        Assert.True(await svc.CerrarAsync(id, Nota, Guid.Empty));
        var antes = await LeerAsync(ctx, id);
        Assert.Equal(HistoriaClinicaEstado.Cerrada, antes.Estado);
        Assert.Equal(Nota, antes.ValoresJson);

        Assert.True(await svc.CerrarAsync(id, segundo, Guid.Empty));
        var despues = await LeerAsync(ctx, id);
        Assert.Equal(Nota, despues.ValoresJson);
        Assert.Equal(antes.FechaCierre, despues.FechaCierre);
    }

    [Fact]
    public async Task Tras_reabrir_se_puede_volver_a_cerrar_con_cambios()
    {
        await using var ctx = NewCtx();
        var id = await SembrarAsync(ctx);
        var svc = Svc(ctx);
        await svc.CerrarAsync(id, Nota, Guid.Empty);

        Assert.True(await svc.ReabrirAsync(id, Guid.Empty));
        Assert.True(await svc.CerrarAsync(id, "{\"nota\":\"corregida\"}", Guid.Empty));

        var hc = await LeerAsync(ctx, id);
        Assert.Equal(HistoriaClinicaEstado.Cerrada, hc.Estado);
        Assert.Equal("{\"nota\":\"corregida\"}", hc.ValoresJson);
    }
}
