using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-83: tab Coordinaciones de Coordinacion filtra por el profesional de cualquiera de los
/// turnos, por nombre (contiene, sin distinguir mayusculas) o por numero de identificacion.
/// </summary>
public sealed class CoordinacionFiltroProfesionalTests
{
    private static readonly Guid Tenant = Guid.Parse("cdcdcdcd-cdcd-cdcd-cdcd-cdcdcdcdcdcd");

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

    private static AsignacionService Svc(VisalDbContext ctx) =>
        new(new FakeTenantContext { TenantId = Tenant }, new NoopAudit(),
            new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }));

    private static readonly string[] Modulos = { "TERAPIAS" };

    private static async Task<(Guid asigAna, Guid asigLuis)> Sembrar(VisalDbContext ctx)
    {
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "111", NombreCompleto = "PACIENTE" };
        var ana = new Profesional { TenantId = Tenant, NumeroDocumento = "52123456", NombreCompleto = "ANA MARIA LOPEZ" };
        var luis = new Profesional { TenantId = Tenant, NumeroDocumento = "79888777", NombreCompleto = "LUIS PEREZ" };
        ctx.AddRange(pac, ana, luis);
        Asignacion Asig() => new()
        {
            TenantId = Tenant, LoteId = Guid.NewGuid(), PacienteId = pac.Id,
            Sucursal = "CALI", ServicioId = "SV1", NombreServicio = "TERAPIA FISICA",
            TipoServicio = "TERAPIAS", Cantidad = 4, ContratoCodigo = "C1",
            AnioServicio = 2026, MesVigencia = 12, FechaInicio = new DateOnly(2026, 12, 1),
            Estado = AsignacionEstado.Asignado,
        };
        var a1 = Asig();
        var a2 = Asig();
        ctx.Asignaciones.AddRange(a1, a2);
        ctx.AsignacionTurnos.AddRange(
            new AsignacionTurno { TenantId = Tenant, AsignacionId = a1.Id, ProfesionalId = ana.Id, Cantidad = 4 },
            new AsignacionTurno { TenantId = Tenant, AsignacionId = a2.Id, ProfesionalId = luis.Id, Cantidad = 2 });
        await ctx.SaveChangesAsync();
        return (a1.Id, a2.Id);
    }

    [Theory]
    [InlineData("ana maria")]
    [InlineData("lopez")]
    [InlineData("52123456")]
    [InlineData("  5212  ")]
    public async Task Filtra_por_nombre_o_identificacion_del_profesional(string filtro)
    {
        await using var ctx = NewCtx();
        var (asigAna, _) = await Sembrar(ctx);

        var lista = await Svc(ctx).ListarCoordinacionesEliminablesAsync(Modulos, anio: 2026, profesional: filtro);

        Assert.Single(lista);
        Assert.Equal(asigAna, lista[0].AsignacionId);
    }

    [Fact]
    public async Task Sin_filtro_trae_todas_y_profesional_inexistente_ninguna()
    {
        await using var ctx = NewCtx();
        await Sembrar(ctx);
        var svc = Svc(ctx);

        Assert.Equal(2, (await svc.ListarCoordinacionesEliminablesAsync(Modulos, anio: 2026)).Count);
        Assert.Empty(await svc.ListarCoordinacionesEliminablesAsync(Modulos, anio: 2026, profesional: "NADIE"));
    }
}
