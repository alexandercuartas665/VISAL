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
/// IMP-144: eliminar una asignacion o una coordinacion debe dejar GUARDADO quien lo hizo.
/// Usa el AuditWriter real (con otro contexto, como en produccion): el registro se perdia
/// porque se escribia en un contexto distinto al que hace SaveChanges.
/// </summary>
public sealed class AuditoriaEliminacionAsignacionTests
{
    private static readonly Guid Tenant = Guid.Parse("14414414-1441-4414-8144-144144144144");
    private static readonly Guid Actor = Guid.Parse("14414414-0000-4414-8144-144144144144");
    private static readonly Guid Profesional = Guid.Parse("14414414-1111-4414-8144-144144144144");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; } = Tenant;
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private static async Task<(VisalDbContext ctx, AsignacionService svc, Guid asigId)> Sembrar(bool conTurno)
    {
        var tc = new FakeTenantContext();
        var opciones = new DbContextOptionsBuilder<VisalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .AddInterceptors(new AuditableTenantInterceptor(tc, TimeProvider.System))
            .Options;
        var ctx = new VisalDbContext(opciones, tc);
        var svc = new AsignacionService(tc, new AuditWriter(new VisalDbContext(opciones, tc)), new TestDbContextFactory(ctx, tc));

        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "144", NombreCompleto = "PACIENTE AUDITORIA" };
        ctx.Add(pac);
        await ctx.SaveChangesAsync();
        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[]
        {
            new AsignacionItemRequest(Guid.NewGuid().ToString(), "CONSULTA", "CONSULTA", "CONSULTA", 1, "AUT-1",
                2026, 12, 12, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), null, null,
                RipsViaIngresoCodigo: "02", RipsViaIngresoNombre: "Derivado de consulta externa")
        }), Actor);
        var asig = await ctx.Asignaciones.SingleAsync();
        if (conTurno)
        {
            ctx.Add(new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, ProfesionalId = Profesional, Cantidad = 1 });
            asig.Estado = AsignacionEstado.Asignado;
            await ctx.SaveChangesAsync();
        }
        return (ctx, svc, asig.Id);
    }

    private static async Task Verificar(VisalDbContext ctx, string accion, Guid asigId)
    {
        var log = await ctx.SuperAdminAuditLogs.AsNoTracking().SingleAsync(x => x.ActionName == accion);
        Assert.Equal(Actor, log.ActorUserId);
        Assert.Equal(asigId, log.EntityId);
        Assert.Equal(Tenant, log.TenantId);
        Assert.Contains("PACIENTE AUDITORIA", log.PreviousValue);
        Assert.Empty(await ctx.Asignaciones.AsNoTracking().ToListAsync());
    }

    [Fact]
    public async Task Eliminar_asignacion_guarda_la_auditoria()
    {
        var (ctx, svc, id) = await Sembrar(conTurno: false);
        Assert.True(await svc.EliminarAsignacionAsync(id, Actor));
        await Verificar(ctx, "Asignacion.Eliminada", id);
    }

    [Fact]
    public async Task Eliminar_coordinacion_guarda_la_auditoria()
    {
        var (ctx, svc, id) = await Sembrar(conTurno: true);
        Assert.True(await svc.EliminarCoordinacionAsync(id, Actor));
        await Verificar(ctx, "coordinacion.delete", id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Eliminar_profesional_de_coordinacion_guarda_la_auditoria(bool enLote)
    {
        var (ctx, svc, id) = await Sembrar(conTurno: true);
        Assert.True(enLote
            ? await svc.EliminarProfesionalesDeCoordinacionAsync(id, new[] { Profesional }, Actor)
            : await svc.EliminarProfesionalDeCoordinacionAsync(id, Profesional, Actor));
        await Verificar(ctx, "coordinacion.delete-profesional", id);
    }
}
