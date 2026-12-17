using Visal.Application.Hospitalizacion;
using Visal.Application.Tenancy.Forms;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 4 (D6): el plan de cuidados no se edita; cada valoracion reemplaza a la anterior.</summary>
public sealed class PlanCuidadoServiceTests
{
    private const string Completo = """{"riesgo_caidas":"Si","riesgo_ulceras":"No","cuidados":"Barandas arriba"}""";

    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static Guid Formato(H h, string tipo = HospitalizacionFormatos.PlanCuidado, bool activo = true)
    {
        var f = new FormDefinition { TenantId = h.K.Tenant.TenantId!.Value, Codigo = Guid.NewGuid().ToString("N")[..8], Nombre = "Plan", Tipo = tipo, SchemaJson = H.SchemaPlan, Activo = activo };
        h.Editar(db => db.FormDefinitions.Add(f));
        return f.Id;
    }

    [Fact]
    public async Task El_plan_de_ingreso_permite_recibir_y_marca_los_riesgos_en_el_mapa()
    {
        var h = await H.CrearAsync(p => p.ExigirPlanCuidadoParaRecibir = true);
        var ep = await h.IngresadoAsync("5001", "101A", recibido: false);
        await h.Servicio.VerificarBrazaleteAsync(ep, H.Todo);

        var plan = await h.Planes.RegistrarAsync(new(ep, Formato(h), Completo, "Riesgo de caidas: barandas", h.Enfermera), H.Todo);

        Assert.Equal((1, true, true, false), (plan.Secuencia, plan.Vigente, plan.RiesgoCaidas, plan.RiesgoUlceras));
        Assert.NotNull(plan.Turno);
        var r = await h.Servicio.RecibirAsync(new RecibirCmd(ep, h.Enfermera), H.Todo);
        Assert.Equal((true, "Riesgo de caidas: barandas", false), (r.Ingreso!.RiesgoCaidas, r.Plan!.Resumen, r.Plan.Vencido));
        var oculto = await h.Servicio.GetAsync(ep, H.Todo with { VerNombre = false });
        Assert.Null(oculto!.Plan!.Resumen);
        // La auditoria no lleva lo que escribio la enfermera.
        Assert.DoesNotContain("arandas", h.Leer(db => db.SuperAdminAuditLogs.Single(a => a.ActionName == "hospitalizacion.plan_cuidado").NewValue));
    }

    [Fact]
    public async Task Uno_nuevo_reemplaza_al_vigente_y_anularlo_devuelve_el_anterior()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("5001", "101A");
        var f = Formato(h);
        var uno = await h.Planes.RegistrarAsync(new(ep, f, Completo, null, h.Enfermera), H.Todo);
        h.Avanzar(TimeSpan.FromHours(8));
        var dos = await h.Planes.RegistrarAsync(new(ep, f, Completo.Replace("\"Si\"", "\"No\""), null, h.Enfermera), H.Todo);

        Assert.Equal(2, dos.Secuencia);
        Assert.False((await h.Servicio.GetAsync(ep, H.Todo))!.Ingreso!.RiesgoCaidas);
        Assert.Contains("vigente", await ErrorAsync(() => h.Planes.AnularAsync(uno.Id, "Equivocado", H.Todo)));
        Assert.Contains("mas reciente", await ErrorAsync(() => h.Planes.RegistrarAsync(new(ep, f, Completo, null, h.Enfermera, h.K.Clock.GetUtcNow().AddHours(-2)), H.Todo)));

        await h.Planes.AnularAsync(dos.Id, "Era de otro paciente", H.Todo);

        var lista = await h.Planes.ListarPorEpisodioAsync(ep, H.Todo);
        Assert.Equal([(2, false, true), (1, true, false)], lista.Select(p => (p.Secuencia, p.Vigente, p.Anulado)));
        Assert.True((await h.Servicio.GetAsync(ep, H.Todo))!.Ingreso!.RiesgoCaidas);
        // El siguiente no reutiliza el numero del anulado.
        Assert.Equal(3, (await h.Planes.RegistrarAsync(new(ep, f, Completo, null, h.Enfermera), H.Todo)).Secuencia);
    }

    [Fact]
    public async Task Valida_campos_formato_hora_y_permiso()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("5001", "101A");
        var f = Formato(h);
        Task Registrar(string json, Guid? form = null, DateTimeOffset? hora = null, HospitalizacionPermisos? p = null) =>
            h.Planes.RegistrarAsync(new(ep, form ?? f, json, null, h.Enfermera, hora), p ?? H.Todo);

        Assert.Equal("Completa los campos obligatorios: Riesgo de caidas, Cuidados.", await ErrorAsync(() => Registrar("{}")));
        Assert.Contains("no son validos", await ErrorAsync(() => Registrar("no es json")));
        Assert.Contains("plan de cuidados activo", await ErrorAsync(() => Registrar(Completo, Formato(h, "TRIAJE"))));
        Assert.Contains("plan de cuidados activo", await ErrorAsync(() => Registrar(Completo, Formato(h, activo: false))));
        Assert.Contains("futura", await ErrorAsync(() => Registrar(Completo, hora: h.K.Clock.GetUtcNow().AddHours(1))));
        Assert.Contains("anterior al ingreso", await ErrorAsync(() => Registrar(Completo, hora: h.K.Clock.GetUtcNow().AddHours(-1))));
        Assert.Contains(HospitalizacionPermisos.PermPlanCuidado, await ErrorAsync(() => Registrar(Completo, p: H.Todo with { PlanCuidado = false })));
        Assert.Contains("datos clinicos", await ErrorAsync(() => h.Planes.ListarPorEpisodioAsync(ep, H.Todo with { VerNombre = false })));
    }

    [Fact]
    public async Task Los_formatos_dicen_cual_aprobo_la_sede()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("5001", "101A");
        var (otro, aprobado) = (Formato(h), Formato(h));
        h.CambiarPolitica(p => p.FormatosAprobadosJson = HospitalizacionFormatos.Escribir(new Dictionary<string, FormatoAprobado>
        {
            [HospitalizacionFormatos.PlanCuidado] = new(aprobado, "X", null, FormSchemaHuella.De(H.SchemaPlan), Guid.NewGuid(), h.K.Clock.GetUtcNow(), null),
        }));

        var lista = await h.Planes.ListarFormatosAsync(ep);

        Assert.Equal([(aprobado, true), (otro, false)], lista.Select(x => (x.Id, x.Aprobado)));
    }

    [Fact]
    public void Los_campos_ocultos_y_las_tablas_vacias_siguen_la_regla_del_visor()
    {
        const string schema = """
            {"children":[
              {"id":"a","type":"field","name":"tiene","label":"Tiene","fieldType":"select"},
              {"id":"b","type":"field","name":"cual","label":"Cual","fieldType":"text","required":true,"visibleWhen":{"field":"tiene","operator":"equals","value":"Si"}},
              {"id":"t","type":"field","name":"tabla","label":"Tabla","fieldType":"table","isTable":true,"required":true}]}
            """;
        Assert.Equal(["Tabla"], FormSchemaObligatorios.Faltantes(schema, """{"tiene":"No"}"""));
        Assert.Equal(["Cual", "Tabla"], FormSchemaObligatorios.Faltantes(schema, """{"tiene":"Si"}"""));
        Assert.Empty(FormSchemaObligatorios.Faltantes(schema, """{"tiene":"Si","cual":"X","tbl:t:_rows":"1","tbl:t:0:c1":"dato"}"""));
    }
}
