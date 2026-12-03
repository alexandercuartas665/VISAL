using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Revision.Ia;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-80: get_historia_clinica entrega al agente el servicio ASIGNADO a esa historia (CUPS sin
/// sufijo d/f, servicio, contrato, autorizacion, sesion) y el nombre del formulario.
/// </summary>
public sealed class AgenteServicioAsignadoTests
{
    private static readonly Guid Tenant = Guid.Parse("abababab-abab-abab-abab-abababababab");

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

    private static async Task<JsonElement> HcPayload(VisalDbContext ctx, Guid hcId)
    {
        var svc = new RevisionMcpToolsService(new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }));
        var r = await svc.EjecutarToolAsync(RevisionMcpToolNames.GetHistoriaClinica, hcId, RevisionMcpToolNames.Todas, null);
        Assert.True(r.Ok, r.Error);
        return JsonDocument.Parse(r.JsonPayload!).RootElement;
    }

    private static JsonElement Prop(JsonElement e, string name) =>
        e.EnumerateObject().First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    [Fact]
    public async Task Entrega_cups_servicio_y_formulario_de_la_asignacion_de_la_hc()
    {
        await using var ctx = NewCtx();
        var fd = new FormDefinition { TenantId = Tenant, Codigo = "PP-FO-87", Nombre = "TERAPIA FISICA", SchemaJson = "{}" };
        ctx.FormDefinitions.Add(fd);
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "1", NombreCompleto = "P" };
        ctx.Pacientes.Add(pac);
        var asig = new Asignacion
        {
            TenantId = Tenant, PacienteId = pac.Id, TipoServicio = "TERAPIA", NombreServicio = "TERAPIA FISICA DOMICILIARIA",
            FormatoHistoria = "PP-FO-87", ContratoCodigo = "C01", ServicioId = "S", Sucursal = "PASTO",
            CodigoRips = "931000", CodigoAutorizacion = "AUT-9",
        };
        var turno = new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, Cantidad = 3 };
        var sesion = new AsignacionTurnoSesion { TenantId = Tenant, AsignacionTurnoId = turno.Id, SessionNo = 2 };
        var hc = new HistoriaClinica { TenantId = Tenant, PacienteId = pac.Id, FormDefinitionId = fd.Id, FechaApertura = DateTimeOffset.UtcNow };
        ctx.Asignaciones.Add(asig);
        ctx.AsignacionTurnos.Add(turno);
        ctx.AsignacionTurnoSesiones.Add(sesion);
        ctx.HistoriasClinicas.Add(hc);
        ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = Tenant, SesionId = sesion.Id, HistoriaClinicaId = hc.Id });
        await ctx.SaveChangesAsync();

        var root = await HcPayload(ctx, hc.Id);
        var srv = Prop(root, "servicio_asignado");
        Assert.Equal("931000", Prop(srv, "cups").GetString());
        Assert.Equal("TERAPIA FISICA DOMICILIARIA", Prop(srv, "servicio").GetString());
        Assert.Equal("AUT-9", Prop(srv, "autorizacion").GetString());
        Assert.Equal(2, Prop(srv, "numero_sesion").GetInt32());
        Assert.Equal("TERAPIA FISICA", Prop(Prop(root, "formulario"), "nombre").GetString());
    }

    [Fact]
    public async Task Cups_legacy_sale_del_servicio_contrato_sin_sufijo()
    {
        await using var ctx = NewCtx();
        var sc = new ServicioContrato { TenantId = Tenant, CodigoServicio = "E891865d" };
        ctx.ServiciosContrato.Add(sc);
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "1", NombreCompleto = "P" };
        ctx.Pacientes.Add(pac);
        var asig = new Asignacion
        {
            TenantId = Tenant, PacienteId = pac.Id, TipoServicio = "CONSULTA", NombreServicio = "CONSULTA",
            FormatoHistoria = "F", ContratoCodigo = "C", ServicioId = sc.Id.ToString(), Sucursal = "PASTO",
        };
        var turno = new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, Cantidad = 1 };
        var sesion = new AsignacionTurnoSesion { TenantId = Tenant, AsignacionTurnoId = turno.Id, SessionNo = 1 };
        var hc = new HistoriaClinica { TenantId = Tenant, PacienteId = pac.Id, FormDefinitionId = Guid.NewGuid(), FechaApertura = DateTimeOffset.UtcNow };
        ctx.Asignaciones.Add(asig);
        ctx.AsignacionTurnos.Add(turno);
        ctx.AsignacionTurnoSesiones.Add(sesion);
        ctx.HistoriasClinicas.Add(hc);
        ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = Tenant, SesionId = sesion.Id, HistoriaClinicaId = hc.Id });
        await ctx.SaveChangesAsync();

        var srv = Prop(await HcPayload(ctx, hc.Id), "servicio_asignado");
        Assert.Equal("E891865", Prop(srv, "cups").GetString());
    }

    [Fact]
    public async Task Hc_libre_avisa_que_no_hay_servicio_asignado()
    {
        await using var ctx = NewCtx();
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "1", NombreCompleto = "P" };
        ctx.Pacientes.Add(pac);
        var hc = new HistoriaClinica { TenantId = Tenant, PacienteId = pac.Id, FormDefinitionId = Guid.NewGuid(), FechaApertura = DateTimeOffset.UtcNow };
        ctx.HistoriasClinicas.Add(hc);
        await ctx.SaveChangesAsync();

        var srv = Prop(await HcPayload(ctx, hc.Id), "servicio_asignado");
        Assert.Contains("sin asignacion", Prop(srv, "nota").GetString());
    }
}
