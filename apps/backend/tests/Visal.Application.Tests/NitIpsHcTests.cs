using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-78: NIT de la IPS bajo el logo de la historia. Sale de la SEDE de la asignacion de la HC
/// (Configuracion de Empresa > Sucursales > NIT); sin asignacion, de la sede del paciente.
/// </summary>
public sealed class NitIpsHcTests
{
    private static readonly Guid Tenant = Guid.Parse("cdcdcdcd-cdcd-cdcd-cdcd-cdcdcdcdcdcd");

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

    private static HistoriaClinicaService Svc(VisalDbContext ctx) =>
        new(new FakeTenantContext { TenantId = Tenant }, null!, null!, null!, null!, null!, null!, null!,
            new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }), TimeProvider.System);

    private static Sucursal Sede(string nombre, string? nit) =>
        new() { TenantId = Tenant, Codigo = nombre[..3], Nombre = nombre, Nit = nit };

    private static Guid HcConAsignacion(VisalDbContext ctx, Guid pacienteId, string sucursal)
    {
        var asig = new Asignacion
        {
            TenantId = Tenant, PacienteId = pacienteId, TipoServicio = "TERAPIA", NombreServicio = "T",
            FormatoHistoria = "F", ContratoCodigo = "C", ServicioId = "S", Sucursal = sucursal,
        };
        var turno = new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, Cantidad = 1 };
        var sesion = new AsignacionTurnoSesion { TenantId = Tenant, AsignacionTurnoId = turno.Id, SessionNo = 1 };
        var hc = new HistoriaClinica { TenantId = Tenant, PacienteId = pacienteId, FormDefinitionId = Guid.NewGuid(), FechaApertura = DateTimeOffset.UtcNow };
        ctx.Asignaciones.Add(asig);
        ctx.AsignacionTurnos.Add(turno);
        ctx.AsignacionTurnoSesiones.Add(sesion);
        ctx.HistoriasClinicas.Add(hc);
        ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = Tenant, SesionId = sesion.Id, HistoriaClinicaId = hc.Id });
        return hc.Id;
    }

    [Fact]
    public async Task Usa_la_sede_de_la_asignacion_aunque_el_paciente_tenga_otra()
    {
        await using var ctx = NewCtx();
        var pasto = Sede("PASTO", " 901210787 ");
        var cali = Sede("SANTIAGO DE CALI", "999");
        ctx.Sucursales.AddRange(pasto, cali);
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "1", NombreCompleto = "P", SedeAtencionId = cali.Id };
        ctx.Pacientes.Add(pac);
        var hc = HcConAsignacion(ctx, pac.Id, "Pasto");
        await ctx.SaveChangesAsync();

        Assert.Equal("901210787", await Svc(ctx).GetNitIpsAsync(hc));
    }

    [Fact]
    public async Task Sede_de_la_asignacion_sin_nit_no_imprime_linea()
    {
        await using var ctx = NewCtx();
        ctx.Sucursales.Add(Sede("IBAGUE", null));
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "1", NombreCompleto = "P" };
        ctx.Pacientes.Add(pac);
        var hc = HcConAsignacion(ctx, pac.Id, "IBAGUE");
        await ctx.SaveChangesAsync();

        Assert.Null(await Svc(ctx).GetNitIpsAsync(hc));
    }

    [Fact]
    public async Task Hc_sin_asignacion_usa_la_sede_del_paciente()
    {
        await using var ctx = NewCtx();
        var popayan = Sede("POPAYAN", "800");
        ctx.Sucursales.Add(popayan);
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "1", NombreCompleto = "P", SedeAtencionId = popayan.Id };
        ctx.Pacientes.Add(pac);
        var hc = new HistoriaClinica { TenantId = Tenant, PacienteId = pac.Id, FormDefinitionId = Guid.NewGuid(), FechaApertura = DateTimeOffset.UtcNow };
        ctx.HistoriasClinicas.Add(hc);
        await ctx.SaveChangesAsync();

        Assert.Equal("800", await Svc(ctx).GetNitIpsAsync(hc.Id));
    }
}
