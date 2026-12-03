using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-84: reactivar una historia descartada no puede dejar dos historias vivas en la misma
/// sesion (caso AS-007167: la enfermera descarto y rehizo la sesion; luego alguien reactivo las
/// descartadas y Ordenes Clinicas mostro la sesion repetida).
/// </summary>
public sealed class ReactivarHcSesionTests
{
    private static readonly Guid Tenant = Guid.Parse("8a8a8a8a-8a8a-8a8a-8a8a-8a8a8a8a8a8a");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private static VisalDbContext NewCtx() =>
        new(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FakeTenantContext { TenantId = Tenant });

    private static HistoriaClinica Hc(long consecutivo, HistoriaClinicaEstado estado) => new()
    {
        TenantId = Tenant, PacienteId = Guid.NewGuid(), FormDefinitionId = Guid.NewGuid(),
        Consecutivo = consecutivo, Estado = estado,
    };

    private static void Ligar(VisalDbContext ctx, Guid sesionId, HistoriaClinica hc) =>
        ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = Tenant, SesionId = sesionId, HistoriaClinicaId = hc.Id });

    [Fact]
    public async Task Detecta_la_otra_historia_viva_de_la_sesion()
    {
        await using var ctx = NewCtx();
        var sesion = Guid.NewGuid();
        var descartada1 = Hc(29881, HistoriaClinicaEstado.Inactiva);
        var descartada2 = Hc(29897, HistoriaClinicaEstado.Inactiva);
        var cerrada = Hc(29898, HistoriaClinicaEstado.Cerrada);
        ctx.HistoriasClinicas.AddRange(descartada1, descartada2, cerrada);
        Ligar(ctx, sesion, descartada1); Ligar(ctx, sesion, descartada2); Ligar(ctx, sesion, cerrada);
        // Otra sesion con una historia viva no debe contar.
        var ajena = Hc(30000, HistoriaClinicaEstado.Abierta);
        ctx.HistoriasClinicas.Add(ajena);
        Ligar(ctx, Guid.NewGuid(), ajena);
        await ctx.SaveChangesAsync();

        Assert.Equal(29898, await HistoriaClinicaService.OtraHistoriaVivaEnSesionAsync(ctx, descartada1.Id, default));
        Assert.Equal(29898, await HistoriaClinicaService.OtraHistoriaVivaEnSesionAsync(ctx, descartada2.Id, default));
    }

    [Fact]
    public async Task Sin_otra_viva_o_sin_sesion_permite_reactivar()
    {
        await using var ctx = NewCtx();
        var sesion = Guid.NewGuid();
        var descartada = Hc(1, HistoriaClinicaEstado.Inactiva);
        var otraDescartada = Hc(2, HistoriaClinicaEstado.Inactiva);
        var sinSesion = Hc(3, HistoriaClinicaEstado.Inactiva);
        ctx.HistoriasClinicas.AddRange(descartada, otraDescartada, sinSesion);
        Ligar(ctx, sesion, descartada); Ligar(ctx, sesion, otraDescartada);
        await ctx.SaveChangesAsync();

        Assert.Null(await HistoriaClinicaService.OtraHistoriaVivaEnSesionAsync(ctx, descartada.Id, default));
        Assert.Null(await HistoriaClinicaService.OtraHistoriaVivaEnSesionAsync(ctx, sinSesion.Id, default));
    }
}
