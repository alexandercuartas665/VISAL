using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Revision.Ia;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Revision;

/// <summary>IMP-153: el auditor IA no recibe lo que el prellenado dejo en campos que el formato ya no tiene.</summary>
public sealed class ValoresParaAgenteTests
{
    private const string Schema = """
        {"header":{"campos":[{"id":"h1","label":"Ciudad y Fecha","tipo":"texto"}]},
         "children":[{"type":"section","label":"Datos","isSection":true,"children":[
            {"type":"field","name":"hora_atencion","label":"Fecha Hora atencion","fieldType":"datetime","isFechaAtencion":true},
            {"type":"field","name":"observaciones_cierre","label":"Observaciones","fieldType":"textarea"}]}]}
        """;
    private const string Prefill = """
        {"routes":[{"id":"r1","name":"Sistema","sourceModule":"sistema","mappings":[
            {"source":"fechaActual","target":"fecha_atencin"},{"source":"fechaHoraActual","target":"hora_atencion"}]}]}
        """;
    private const string Valores = """{"hdr:h1":"Cali 12/12/2026","fecha_atencin":"2026-12-27","hora_atencion":"2026-12-12T08:00:00","observaciones_cierre":"Marcha asistida, dolor 3/10 \u00f1","tbl:t1:0:c1":"x","__hm:observaciones_cierre":"y","campo_version_anterior":"z"}""";

    [Fact]
    public void Quita_solo_lo_que_el_prellenado_dejo_en_un_campo_que_ya_no_existe()
    {
        var limpio = JsonSerializer.Deserialize<Dictionary<string, string>>(ValoresParaAgente.Limpiar(Valores, Schema, Prefill)!)!;
        var esperado = JsonSerializer.Deserialize<Dictionary<string, string>>(Valores)!;
        esperado.Remove("fecha_atencin");
        Assert.Equal(esperado, limpio);
    }

    [Theory]
    [InlineData(Valores, Schema, null)]              // sin prellenado
    [InlineData(Valores, null, Prefill)]             // formato sin esquema: no se sabe que sobra
    [InlineData(Valores, "no es json", Prefill)]
    [InlineData("no es json", Schema, Prefill)]
    [InlineData("""{"hora_atencion": "2026-12-12T08:00:00"}""", Schema, Prefill)]
    [InlineData("", Schema, Prefill)]
    [InlineData(null, Schema, Prefill)]
    public void Sin_nada_que_quitar_devuelve_el_mismo_texto(string? valores, string? schema, string? prefill) =>
        Assert.Equal(valores, ValoresParaAgente.Limpiar(valores, schema, prefill));

    [Fact]
    public async Task El_agente_no_recibe_la_clave_ni_en_la_historia_ni_en_sus_documentos_y_escalas()
    {
        var tenant = new Tenant { TenantId = Guid.NewGuid() };
        var t = tenant.TenantId!.Value;
        var db = new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tenant);
        var form = new FormDefinition { TenantId = t, Codigo = "PP-FO-85_F", Nombre = "Evolucion", Tipo = "EVOLUCION", SchemaJson = Schema, PrefillRoutesJson = Prefill };
        var pac = new Paciente { TenantId = t, NombreCompleto = "PAC", TipoDocumento = "CC", NumeroDocumento = "1" };
        var hc = new HistoriaClinica { TenantId = t, PacienteId = pac.Id, FormDefinitionId = form.Id, Estado = HistoriaClinicaEstado.Abierta, FechaApertura = DateTimeOffset.UtcNow, ValoresJson = Valores };
        db.AddRange(form, pac, hc,
            new HistoriaClinicaDocumento { TenantId = t, HistoriaClinicaId = hc.Id, FormDefinitionId = form.Id, Tipo = "EVOLUCION", ValoresJson = Valores },
            new HistoriaClinicaDocumento { TenantId = t, HistoriaClinicaId = hc.Id, FormDefinitionId = form.Id, Tipo = "CONSENTIMIENTO", ValoresJson = Valores },
            new HistoriaClinicaEscala { TenantId = t, HistoriaClinicaId = hc.Id, FormDefinitionId = form.Id, ValoresJson = Valores });
        await db.SaveChangesAsync();
        var svc = new RevisionMcpToolsService(new TestDbContextFactory(db, tenant));

        foreach (var tool in RevisionMcpToolNames.Todas)
        {
            var r = await svc.EjecutarToolAsync(tool, hc.Id, RevisionMcpToolNames.Todas, 30);
            Assert.True(r.Ok, tool);
            Assert.DoesNotContain("fecha_atencin", r.JsonPayload ?? "");
        }
        foreach (var tool in new[] { RevisionMcpToolNames.GetHistoriaClinica, RevisionMcpToolNames.ListEvolucionesHc, RevisionMcpToolNames.ListConsentimientosHc, RevisionMcpToolNames.ListEscalasHc })
        {
            var json = (await svc.EjecutarToolAsync(tool, hc.Id, RevisionMcpToolNames.Todas, 30)).JsonPayload!;
            Assert.Contains("2026-12-12T08:00:00", json);
            Assert.Contains("Cali 12/12/2026", json);
        }
        Assert.Equal(Valores, (await db.HistoriasClinicas.AsNoTracking().SingleAsync()).ValoresJson);   // lo guardado no cambia
    }

    private sealed class Tenant : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }
}
