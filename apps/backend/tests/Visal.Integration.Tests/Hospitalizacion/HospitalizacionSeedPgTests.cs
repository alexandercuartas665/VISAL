using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Application.Tenancy.Forms;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Hospitalizacion;
using Visal.Infrastructure.Persistence.Etl;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 2 sobre Postgres: siembra por tenant (sin duplicar ni pisar, nada aprobado ni activo), Down solo sobre lo no
/// tocado, jsonb que no cuenta como cambio y activacion de la lista contra el UNIQUE parcial.
/// </summary>
public sealed class HospitalizacionSeedPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static string Sql(string sql) => SeedProtocolosTriaje.ParaSqlRaw(sql);

    private async Task SembrarAsync(Guid t)
    {
        await using var db = fx.NewContext(null);
        await db.Database.ExecuteSqlRawAsync(Sql(SeedHospitalizacion.ScriptPara(t)));
    }

    private HospitalizacionPolicyService Servicio(Guid t)
    {
        var s = fx.Para(t);
        var tenant = new Tenant(t);
        var audit = new AuditWriter(fx.NewContext(t));
        var usuario = new UsuarioTenantActual(s.Factory, tenant);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, usuario, new AmbitoAprobacionRegistry([]), audit, TimeProvider.System);
        return new HospitalizacionPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, TimeProvider.System, aprobacion, usuario);
    }

    private sealed class Tenant(Guid id) : ITenantContext
    {
        public Guid? TenantId { get; } = id;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    [Fact]
    public async Task La_siembra_deja_todo_en_borrador_con_los_valores_por_defecto_y_no_duplica()
    {
        var t = await fx.NuevoTenantAsync();
        await SembrarAsync(t);
        await using (var db = fx.NewContext(null))
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync(Sql(SeedHospitalizacion.ScriptPara(t))));

        await using var c = fx.NewContext(t);
        var p = await c.HospitalizacionPolicies.AsNoTracking().SingleAsync();
        Assert.Equal((true, false, ProtocoloEstado.Borrador, null), (p.EsSeed, p.HabilitadoProduccion, p.Estado, p.SucursalId));
        Assert.Empty(HospitalizacionPolicyValidator.Validar(p, false, false));
        // El SQL repite los valores de la entidad: si uno cambia, cambian los dos.
        var defaults = HospitalizacionPolicyDto.Defaults() with { KpiUmbralesJson = SeedHospitalizacion.KpiUmbrales };
        Assert.True(HospitalizacionPolicyDto.MismosValores(defaults, HospitalizacionPolicyDto.Desde(p, null, HospitalizacionPolicyOrigen.Tenant)));
        Assert.All(HospitalizacionKpis.Todos, k => Assert.NotEqual("", HospitalizacionKpis.Texto(p.KpiUmbralesJson, k.Clave, "objetivo")));

        var lista = await c.EgresoChecklistVersiones.AsNoTracking().SingleAsync();
        Assert.Equal((1, ProtocoloEstado.Borrador, true), (lista.Version, lista.Estado, lista.EsSeed));
        Assert.Empty(ChecklistItems.ValidarEgreso(lista.ItemsJson));
        Assert.Equal(11, ChecklistItems.Leer(lista.ItemsJson)!.Count);

        var forms = await c.FormDefinitions.AsNoTracking().Where(f => f.Tipo == "PLAN_CUIDADO" || f.Tipo == "EPICRISIS").ToListAsync();
        Assert.Equal(2, forms.Count);
        Assert.All(forms, f => Assert.False(f.Activo));
        Assert.Equal(["aislamiento", "cuidados_especiales", "diagnosticos_enfermeria", "dieta", "dispositivos", "educacion", "movilidad", "riesgo_caidas", "riesgo_ulceras"],
            Campos(forms.Single(f => f.Codigo == SeedHospitalizacion.FormPlanCuidado)));
        Assert.Equal(["citas_control", "condicion_egreso", "diagnosticos_egreso", "medicamentos_egreso", "motivo_ingreso", "pendientes", "plan_manejo", "procedimientos",
            "recomendaciones", "resumen_evolucion"], Campos(forms.Single(f => f.Codigo == SeedHospitalizacion.FormEpicrisis)));
    }

    [Fact]
    public async Task La_siembra_no_toca_lo_que_la_empresa_ya_tenia()
    {
        var t = await fx.NuevoTenantAsync();
        await using (var c = fx.NewContext(t))
        {
            c.FormDefinitions.Add(new FormDefinition { TenantId = t, Codigo = SeedHospitalizacion.FormEpicrisis, Nombre = "Epicrisis propia", Tipo = "EPICRISIS", SchemaJson = "{\"propio\":1}", Activo = true });
            c.HospitalizacionPolicies.Add(new HospitalizacionPolicy { TenantId = t, HorasEpicrisisVencida = 7 });
            c.EgresoChecklistVersiones.Add(new EgresoChecklistVersion { TenantId = t, Version = 4, Nombre = "Lista propia", ItemsJson = "[]" });
            await c.SaveChangesAsync();
        }
        await SembrarAsync(t);

        await using var v = fx.NewContext(t);
        var f = await v.FormDefinitions.AsNoTracking().SingleAsync(x => x.Tipo == "EPICRISIS");
        Assert.Equal(("Epicrisis propia", true), (f.Nombre, f.Activo));
        Assert.Contains("propio", f.SchemaJson);
        Assert.Equal(7, (await v.HospitalizacionPolicies.AsNoTracking().SingleAsync()).HorasEpicrisisVencida);
        Assert.Equal(("Lista propia", 4), await v.EgresoChecklistVersiones.AsNoTracking().Select(x => new ValueTuple<string, int>(x.Nombre, x.Version)).SingleAsync());
    }

    private static string[] Campos(FormDefinition f) =>
        FormSchema.FromJson(f.SchemaJson).Children.SelectMany(s => s.Children!).Select(n => n.Name!).Order(StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Down_borra_solo_lo_sembrado_que_nadie_toco()
    {
        var (intacto, tocado) = (await fx.NuevoTenantAsync(), await fx.NuevoTenantAsync());
        await SembrarAsync(intacto);
        await SembrarAsync(tocado);
        await using (var c = fx.NewContext(tocado))
        {
            (await c.HospitalizacionPolicies.SingleAsync()).HorasEpicrisisVencida = 12;
            (await c.EgresoChecklistVersiones.SingleAsync()).Nombre = "Lista propia";
            (await c.FormDefinitions.SingleAsync(f => f.Tipo == "EPICRISIS")).Activo = true;
            await c.SaveChangesAsync();
        }
        await using (var db = fx.NewContext(null))
            await db.Database.ExecuteSqlRawAsync(SeedHospitalizacion.ScriptDown);

        async Task<(int, int, int)> ContarAsync(Guid t)
        {
            await using var c = fx.NewContext(t);
            return (await c.HospitalizacionPolicies.CountAsync(), await c.EgresoChecklistVersiones.CountAsync(),
                await c.FormDefinitions.CountAsync(f => f.Tipo == "PLAN_CUIDADO" || f.Tipo == "EPICRISIS"));
        }
        Assert.Equal((0, 0, 0), await ContarAsync(intacto));
        Assert.Equal((1, 1, 1), await ContarAsync(tocado));
    }

    [Fact]
    public async Task Guardar_lo_que_devuelve_postgres_no_es_un_cambio()
    {
        var t = await fx.NuevoTenantAsync();
        await SembrarAsync(t);
        await using (var c = fx.NewContext(t))
        {
            (await c.HospitalizacionPolicies.SingleAsync()).Estado = ProtocoloEstado.Aprobado;
            await c.SaveChangesAsync();
        }
        var svc = Servicio(t);
        var d = await svc.GetDelTenantAsync();
        var igual = d with { KpiUmbralesJson = SeedHospitalizacion.KpiUmbrales, TurnosJson = new HospitalizacionPolicy().TurnosJson };
        Assert.Equal(ProtocoloEstado.Aprobado, (await svc.SaveAsync(igual)).Estado);
        Assert.Equal(ProtocoloEstado.Borrador, (await svc.SaveAsync(igual with { CaidaRecienteHoras = 12 })).Estado);
    }

    [Fact]
    public async Task Activar_otra_lista_retira_la_anterior_sin_chocar_con_el_indice()
    {
        var t = await fx.NuevoTenantAsync();
        await SembrarAsync(t);
        var svc = Servicio(t);
        var v1 = Assert.Single(await svc.ListarChecklistVersionesAsync(null));
        await svc.ActivarChecklistAsync(v1.Id);
        var v2 = await svc.CrearChecklistVersionAsync(new(v1.Id, null, null, "Lista v2", null, null));
        Assert.Equal(2, v2.Version);

        Assert.Equal(ProtocoloEstado.Activo, (await svc.ActivarChecklistAsync(v2.Id)).Estado);

        var lista = await svc.ListarChecklistVersionesAsync(null);
        Assert.Equal(ProtocoloEstado.Retirado, lista.Single(v => v.Id == v1.Id).Estado);
        Assert.Empty(await svc.ListarFormatosAsync(Guid.Empty == v1.Id ? v1.Id : (await svc.GetDelTenantAsync()).Id) is { Count: 2 } f ? f.Where(x => x.Vigente) : throw new InvalidOperationException());
    }
}
