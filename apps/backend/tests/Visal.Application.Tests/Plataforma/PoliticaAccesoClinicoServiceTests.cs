using Microsoft.EntityFrameworkCore;
using Visal.Application.Plataforma.Acceso;

namespace Visal.Application.Tests.Plataforma;

/// <summary>Capa 20 Ola 1: singleton por tenant de la politica de acceso clinico (patron RevisionPolicy).</summary>
public sealed class PoliticaAccesoClinicoServiceTests
{
    [Fact]
    public async Task Sin_fila_devuelve_los_defaults_sin_crearla()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var p = await kit.Politicas.GetAsync();

        Assert.False(p.HabilitadoProduccion);
        Assert.True(p.AuditarLecturaHabilitada);
        Assert.False(p.AuditarBusquedasPaciente);
        Assert.Equal(240, p.RetencionAuditLecturaMeses);
        Assert.Equal(20, p.AlertarLecturasNoAsignadasPorUsuarioDia);
        Assert.True(p.BreakTheGlassHabilitado);
        Assert.Equal(240, p.BreakTheGlassDuracionMin);
        Assert.Equal(8, p.SesionMaxHoras);
        Assert.Equal("", p.MfaObligatoriaPermisosCsv);
        using var c = kit.Nuevo();
        Assert.Equal(0, await c.PoliticasAccesoClinico.CountAsync());
    }

    [Fact]
    public async Task Guardar_hace_upsert_audita_e_invalida_cache()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        await kit.Politicas.GetAsync(); // llena el cache con los defaults

        var dto = PoliticaAccesoClinicoDto.Defaults with { AuditarBusquedasPaciente = true, MfaObligatoriaPermisosCsv = " cfg-roles, Plataforma ,cfg-roles" };
        var guardada = await kit.Politicas.SaveAsync(dto);
        Assert.Equal("cfg-roles,plataforma", guardada.MfaObligatoriaPermisosCsv);
        Assert.True((await kit.Politicas.GetAsync()).AuditarBusquedasPaciente); // cache invalidado

        await kit.Politicas.SaveAsync(guardada with { RetencionAuditLecturaMeses = 120 });
        using var c = kit.Nuevo();
        var fila = await c.PoliticasAccesoClinico.SingleAsync(); // sigue siendo una sola fila
        Assert.Equal(120, fila.RetencionAuditLecturaMeses);
        Assert.Equal(2, await c.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "plataforma.politica_acceso_clinico.guardar"));
    }

    [Fact]
    public async Task Retencion_menor_a_60_meses_se_rechaza()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            kit.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { RetencionAuditLecturaMeses = 59 }));
        Assert.Contains("60", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            kit.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { SesionMaxHoras = 0 }));
    }

    [Fact]
    public async Task Aislamiento_la_politica_de_un_tenant_no_la_ve_otro()
    {
        var db = Guid.NewGuid().ToString();
        var a = new PlataformaTestKit(PlataformaTestKit.TenantA, db);
        var b = new PlataformaTestKit(PlataformaTestKit.TenantB, db);
        await a.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { HabilitadoProduccion = true });

        Assert.True((await a.Politicas.GetAsync()).HabilitadoProduccion);
        Assert.False((await b.Politicas.GetAsync()).HabilitadoProduccion);
        await b.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { LoginIntentosMax = 9 });
        using var c = a.Nuevo();
        Assert.Equal(2, await c.PoliticasAccesoClinico.IgnoreQueryFilters().CountAsync());
        Assert.Equal(5, (await a.Politicas.GetAsync()).LoginIntentosMax);
    }
}
