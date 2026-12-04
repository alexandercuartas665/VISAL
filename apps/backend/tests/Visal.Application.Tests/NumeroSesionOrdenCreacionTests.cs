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
/// IMP-86: el numero de sesion de los turnos creados en un mismo guardado sigue el orden
/// en que se crearon (filas del carrito de Coordinacion = bloques por profesional), no el
/// orden del Id (UUID v7, aleatorio dentro del mismo milisegundo).
/// </summary>
public sealed class NumeroSesionOrdenCreacionTests
{
    private static readonly Guid Tenant = Guid.Parse("86868686-8686-8686-8686-868686868686");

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

    private static VisalDbContext NewCtx()
    {
        var tc = new FakeTenantContext { TenantId = Tenant };
        return new(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .AddInterceptors(new AuditableTenantInterceptor(tc, TimeProvider.System))
                .Options,
            tc);
    }

    private static async Task<(Asignacion asig, Profesional[] profs)> Sembrar(VisalDbContext ctx, int cantidad)
    {
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "111", NombreCompleto = "PACIENTE" };
        var profs = new[]
        {
            new Profesional { TenantId = Tenant, NumeroDocumento = "1", NombreCompleto = "PROF A" },
            new Profesional { TenantId = Tenant, NumeroDocumento = "2", NombreCompleto = "PROF B" },
            new Profesional { TenantId = Tenant, NumeroDocumento = "3", NombreCompleto = "PROF C" },
        };
        ctx.AddRange(pac);
        ctx.AddRange(profs);
        var asig = new Asignacion
        {
            TenantId = Tenant, LoteId = Guid.NewGuid(), PacienteId = pac.Id,
            Sucursal = "CALI", ServicioId = "SV1", NombreServicio = "ENFERMERIA",
            TipoServicio = "ENFERMERIA", Cantidad = cantidad, ContratoCodigo = "C1",
            AnioServicio = 2026, MesVigencia = 12, FechaInicio = new DateOnly(2026, 12, 1),
            Estado = AsignacionEstado.Pendiente,
        };
        ctx.Asignaciones.Add(asig);
        await ctx.SaveChangesAsync();
        return (asig, profs);
    }

    [Fact]
    public async Task Ids_en_orden_inverso_no_alteran_la_numeracion()
    {
        await using var ctx = NewCtx();
        var (asig, profs) = await Sembrar(ctx, 6);

        // Ids decrecientes a proposito: ordenar por Id daria la secuencia al reves.
        var turnos = Enumerable.Range(0, 6).Select(i => new AsignacionTurno
        {
            Id = Guid.Parse($"0000000{9 - i}-0000-7000-8000-000000000000"),
            TenantId = Tenant, AsignacionId = asig.Id, ProfesionalId = profs[i / 2].Id, Cantidad = 1,
        }).ToList();
        foreach (var t in turnos) { ctx.AsignacionTurnos.Add(t); }
        await ctx.SaveChangesAsync();

        Assert.Equal(new int?[] { 1, 2, 3, 4, 5, 6 }, turnos.Select(t => t.NumeroSesion).ToArray());
    }

    [Fact]
    public async Task Carrito_con_tres_profesionales_numera_en_bloques_por_fila()
    {
        await using var ctx = NewCtx();
        var (asig, profs) = await Sembrar(ctx, 60);
        var tc = new FakeTenantContext { TenantId = Tenant };
        var svc = new AsignacionService(tc, new NoopAudit(), new TestDbContextFactory(ctx, tc));

        await svc.AsignarServicioAsync(new AsignarServicioRequest(asig.Id, new[]
        {
            new TurnoCoordinadoRequest(profs[0].Id, 21, null, new DateOnly(2026, 12, 1), 12),
            new TurnoCoordinadoRequest(profs[1].Id, 20, null, new DateOnly(2026, 12, 1), 12),
            new TurnoCoordinadoRequest(profs[2].Id, 19, null, new DateOnly(2026, 12, 1), 12),
        }), Guid.NewGuid());

        await using var lectura = (VisalDbContext)new TestDbContextFactory(ctx, tc).Create();
        var porProf = await lectura.AsignacionTurnos.AsNoTracking()
            .Where(t => t.AsignacionId == asig.Id)
            .GroupBy(t => t.ProfesionalId)
            .Select(g => new { g.Key, Min = g.Min(t => t.NumeroSesion), Max = g.Max(t => t.NumeroSesion), N = g.Count() })
            .ToListAsync();

        var a = porProf.Single(x => x.Key == profs[0].Id);
        var b = porProf.Single(x => x.Key == profs[1].Id);
        var c = porProf.Single(x => x.Key == profs[2].Id);
        Assert.Equal((1, 21, 21), (a.Min!.Value, a.Max!.Value, a.N));
        Assert.Equal((22, 41, 20), (b.Min!.Value, b.Max!.Value, b.N));
        Assert.Equal((42, 60, 19), (c.Min!.Value, c.Max!.Value, c.N));
    }

    [Fact]
    public async Task Segundo_guardado_continua_desde_el_maximo()
    {
        await using var ctx = NewCtx();
        var (asig, profs) = await Sembrar(ctx, 5);
        ctx.AsignacionTurnos.Add(new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, ProfesionalId = profs[0].Id, Cantidad = 1 });
        ctx.AsignacionTurnos.Add(new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, ProfesionalId = profs[0].Id, Cantidad = 1 });
        await ctx.SaveChangesAsync();

        var t3 = new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, ProfesionalId = profs[1].Id, Cantidad = 1 };
        ctx.AsignacionTurnos.Add(t3);
        await ctx.SaveChangesAsync();

        Assert.Equal(3, t3.NumeroSesion);
    }
}
