using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Admin;
using Visal.Application.Cerebros;
using Visal.Application.Common;
using Visal.Application.Revision;
using Visal.Application.Revision.Ia;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Revision;

/// <summary>
/// IMP-150 Ola 3B: tool-calling de cerebros en el auditor (REVISOR CLINICO IA) y en AiInferenceService. Con cerebros en
/// modo herramientas/ambos se usa CompleteWithToolsAsync con buscar_notas_cerebro / ver_nota_cerebro (alcance del
/// agente), el log guarda una entrada "cerebros_herramienta" por llamada (sin el cuerpo de las notas) y el consumo suma
/// todas las rondas. Sin vinculos (o solo de contexto) el camino es EXACTAMENTE el de antes (CompleteAsync). Proveedor de
/// IA FALSO: nunca se llama a uno real.
/// </summary>
public sealed class PreRevisionIaHerramientasTests
{
    private static readonly Guid Tenant = Guid.Parse("ab150150-0000-0000-0000-0000000003b0");
    private static readonly Guid Actor = Guid.Parse("cd150150-0000-0000-0000-0000000003b0");
    private const string Veredicto = "{\"resultado\":\"Aprobado\",\"confianza\":0.9,\"nota\":\"Completa\",\"hallazgos\":[]}";
    private const string CuerpoNota = "Exigir escala de dolor y objetivos medibles en cada sesion.";

    private sealed class Entorno
    {
        public required DbContextOptions<VisalDbContext> Opts { get; init; }
        public required FakeTenantContext Tc { get; init; }
        public required Guid HcId { get; init; }
        public required Guid AgenteId { get; init; }
        public required Guid RevisionId { get; init; }
        public VisalDbContext Db() => new(Opts, Tc);
        public Factory F() => new(Opts, Tc);
    }

    private static async Task<Entorno> NuevoAsync()
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var tc = new FakeTenantContext { TenantId = Tenant, UserId = Actor };
        await using var db = new VisalDbContext(opts, tc);
        var paciente = new Paciente { TenantId = Tenant, NombreCompleto = "PACIENTE X", TipoDocumento = "CC", NumeroDocumento = "1000" };
        var form = new FormDefinition { TenantId = Tenant, Nombre = "Valoracion terapia fisica", Codigo = "TF-01" };
        var hc = new HistoriaClinica
        {
            TenantId = Tenant, PacienteId = paciente.Id, FormDefinitionId = form.Id, Estado = HistoriaClinicaEstado.Cerrada,
            FechaApertura = DateTimeOffset.UtcNow.AddDays(-1), FechaCierre = DateTimeOffset.UtcNow
        };
        var agente = new AiAgent { TenantId = Tenant, Name = IPreRevisionIaService.AgenteNombre, Provider = AiProvider.Claude, IsActive = true, SystemPrompt = "Eres el revisor." };
        db.AddRange(paciente, form, hc, agente);
        db.AiProviderConfigs.Add(new AiProviderConfig { Provider = AiProvider.Claude, IsEnabled = true, ApiKeyEncrypted = "k", Model = "claude-test-model" });
        await db.SaveChangesAsync();
        var revision = new RevisionClinicaService(new Factory(opts, tc), tc, TimeProvider.System);
        var revId = (await revision.SolicitarAsync(new SolicitarRevisionCmd(hc.Id, Actor, null))).Id;
        return new Entorno { Opts = opts, Tc = tc, HcId = hc.Id, AgenteId = agente.Id, RevisionId = revId };
    }

    private static (PreRevisionIaService Svc, FakeAiClient Ai) Auditor(Entorno e, bool conCerebros)
    {
        var f = e.F();
        var ai = new FakeAiClient(Veredicto);
        var policy = new RevisionPolicyService(f, e.Tc, new MemoryCache(new MemoryCacheOptions()));
        var svc = new PreRevisionIaService(f, ai, new AiUsageService(f, e.Tc), new FakeSecretProtector(), new RevisionMcpToolsService(f),
            new RevisionClinicaService(f, e.Tc, TimeProvider.System), policy, audit: null,
            cerebros: conCerebros ? new CerebroConsultaService(f) : null);
        return (svc, ai);
    }

    private static (AiInferenceService Svc, FakeAiClient Ai) Inferencia(Entorno e, bool conCerebros)
    {
        var f = e.F();
        var ai = new FakeAiClient("Respuesta del agente");
        return (new AiInferenceService(f, new FakeSecretProtector(), ai, new AiUsageService(f, e.Tc), conCerebros ? new CerebroConsultaService(f) : null), ai);
    }

    private static async Task<Cerebro> SembrarCerebroAsync(Entorno e, string modo)
    {
        await using var db = e.Db();
        var cerebro = new Cerebro { TenantId = Tenant, Slug = "criterios-" + Guid.NewGuid().ToString("N")[..6], Nombre = "Criterios del auditor" };
        db.Cerebros.Add(cerebro);
        db.CerebroNotas.Add(new CerebroNota
        {
            TenantId = Tenant, CerebroId = cerebro.Id, Titulo = "Criterios de terapia fisica",
            TituloClave = CerebroEnlaces.NormalizarTitulo("Criterios de terapia fisica"), Cuerpo = CuerpoNota
        });
        db.AiAgentCerebros.Add(new AiAgentCerebro { TenantId = Tenant, AgentId = e.AgenteId, CerebroId = cerebro.Id, Modo = modo, MaxTokensContexto = 6000 });
        await db.SaveChangesAsync();
        return cerebro;
    }

    // ------------------------------------------------------------------ auditor

    [Fact]
    public async Task Con_cerebro_de_herramientas_el_auditor_usa_tool_calling_y_traza_cada_llamada_sin_el_cuerpo()
    {
        var e = await NuevoAsync();
        var cerebro = await SembrarCerebroAsync(e, AiAgentCerebroModos.Herramientas);
        var (antes, aiAntes) = Auditor(e, conCerebros: false);
        var (svc, ai) = Auditor(e, conCerebros: true);
        ai.PedirHerramientas = new[]
        {
            (CerebroHerramientasIa.ToolBuscar, """{"consulta":"terapia fisica"}"""),
            (CerebroHerramientasIa.ToolVer, "{\"cerebro\":\"" + cerebro.Slug + "\",\"titulo\":\"criterios de terapia\"}"),
        };

        await antes.AuditarHcAsync(e.HcId);
        var r = await svc.AuditarHcAsync(e.HcId);

        Assert.True(r.Ok, r.Error);
        Assert.Equal((0, 1), (ai.LlamadasSinHerramientas, ai.LlamadasConHerramientas));
        Assert.Equal(new[] { CerebroHerramientasIa.ToolBuscar, CerebroHerramientasIa.ToolVer }, ai.UltimasTools!.Select(t => t.Name));
        Assert.Contains(cerebro.Slug, ai.UltimasTools![0].Description);
        // El system prompt y el mensaje NO cambian (las herramientas van aparte).
        Assert.Equal(aiAntes.LastSystemPrompt, ai.LastSystemPrompt);
        Assert.Equal(aiAntes.LastUserMessage, ai.LastUserMessage);
        // El modelo recibio el cuerpo de la nota por la herramienta.
        Assert.Contains("Criterios de terapia fisica", ai.ResultadosHerramientas[0]);
        Assert.Contains(CuerpoNota, ai.ResultadosHerramientas[1]);
        // Tokens: suma de las rondas (el fake reporta 3 llamadas de 100/30).
        Assert.Equal((300, 90), (r.InputTokens, r.OutputTokens));
        Assert.Equal(2, r.Traza!.HerramientasCerebros.Count);
        Assert.Empty(r.Traza.CerebrosUsados);

        Assert.True((await svc.EjecutarAsync(e.RevisionId)).Ok);
        await using var db = e.Db();
        var log = await db.RevisionAgenteLogs.AsNoTracking().OrderByDescending(l => l.CreatedAt).FirstAsync();
        var entradas = JsonDocument.Parse(log.ToolsJson!).RootElement.EnumerateArray()
            .Where(x => x.GetProperty("tool").GetString() == PreRevisionIaService.ToolTrazaHerramienta).ToList();
        Assert.Equal(2, entradas.Count);
        Assert.All(entradas, x => Assert.True(x.GetProperty("ok").GetBoolean()));
        var payload = JsonDocument.Parse(entradas[1].GetProperty("payload").GetString()!).RootElement;
        Assert.Equal(CerebroHerramientasIa.ToolVer, payload.GetProperty("herramienta").GetString());
        Assert.Contains("criterios de terapia", payload.GetProperty("args").GetString());
        Assert.True(payload.GetProperty("caracteres").GetInt32() > CuerpoNota.Length);
        Assert.DoesNotContain(CuerpoNota, log.ToolsJson);
        Assert.DoesNotContain(PreRevisionIaService.ToolTrazaCerebros, log.ToolsJson);

        // Consumo: cada corrida queda con los tokens sumados de todas sus rondas.
        var usos = await db.AiUsageLogs.AsNoTracking().Where(u => u.Source == "revision" && u.AgentId == e.AgenteId).ToListAsync();
        Assert.Contains(usos, u => u.InputTokens == 300 && u.OutputTokens == 90 && u.TotalTokens == 390);
    }

    [Fact]
    public async Task Sin_vinculos_o_solo_de_contexto_el_auditor_no_usa_herramientas_y_queda_igual_que_antes()
    {
        var e = await NuevoAsync();
        var (antes, aiAntes) = Auditor(e, conCerebros: false);
        var (ahora, aiAhora) = Auditor(e, conCerebros: true);
        var r0 = await antes.AuditarHcAsync(e.HcId);
        var r1 = await ahora.AuditarHcAsync(e.HcId);
        Assert.Equal((1, 0), (aiAhora.LlamadasSinHerramientas, aiAhora.LlamadasConHerramientas));
        Assert.Equal(aiAntes.LastSystemPrompt, aiAhora.LastSystemPrompt);
        Assert.Equal((r0.InputTokens, r0.OutputTokens), (r1.InputTokens, r1.OutputTokens));
        Assert.Empty(r1.Traza!.HerramientasCerebros);

        await SembrarCerebroAsync(e, AiAgentCerebroModos.Contexto);
        var (ctx, aiCtx) = Auditor(e, conCerebros: true);
        Assert.True((await ctx.EjecutarAsync(e.RevisionId)).Ok);
        Assert.Equal((1, 0), (aiCtx.LlamadasSinHerramientas, aiCtx.LlamadasConHerramientas));
        await using var db = e.Db();
        var log = await db.RevisionAgenteLogs.AsNoTracking().OrderByDescending(l => l.CreatedAt).FirstAsync();
        Assert.Contains(PreRevisionIaService.ToolTrazaCerebros, log.ToolsJson);
        Assert.DoesNotContain(PreRevisionIaService.ToolTrazaHerramienta, log.ToolsJson);
    }

    [Fact]
    public async Task Modo_ambos_anexa_el_contexto_y_ademas_usa_herramientas()
    {
        var e = await NuevoAsync();
        await SembrarCerebroAsync(e, AiAgentCerebroModos.Ambos);
        var (svc, ai) = Auditor(e, conCerebros: true);
        ai.PedirHerramientas = new[] { (CerebroHerramientasIa.ToolBuscar, """{"consulta":"dolor"}""") };

        var r = await svc.AuditarHcAsync(e.HcId);

        Assert.True(r.Ok, r.Error);
        Assert.Equal(1, ai.LlamadasConHerramientas);
        Assert.Contains(CerebroConsultaService.TituloBloque, ai.LastSystemPrompt);
        Assert.Single(r.Traza!.CerebrosUsados);
        Assert.Single(r.Traza.HerramientasCerebros);
    }

    [Fact]
    public async Task Reuso_de_una_corrida_con_herramientas_sigue_la_regla_de_prompt_y_documento()
    {
        var e = await NuevoAsync();
        await SembrarCerebroAsync(e, AiAgentCerebroModos.Herramientas);
        var (svc, ai) = Auditor(e, conCerebros: true);
        ai.PedirHerramientas = new[] { (CerebroHerramientasIa.ToolBuscar, """{"consulta":"terapia"}""") };
        Assert.True((await svc.EjecutarAsync(e.RevisionId)).Ok);

        var reuso = await svc.AuditarHcAsync(e.HcId, opciones: OpcionesAuditoriaIa.Cierre);

        Assert.NotNull(reuso.ReutilizadaDe);
        Assert.Equal(1, ai.LlamadasConHerramientas);
    }

    [Fact]
    public async Task Reproceso_con_herramientas_suma_tokens_y_devuelve_las_llamadas()
    {
        var e = await NuevoAsync();
        var (svc, ai) = Auditor(e, conCerebros: true);
        Assert.True((await svc.EjecutarAsync(e.RevisionId)).Ok); // sin cerebros todavia: corrida normal
        Guid corridaId;
        await using (var db = e.Db())
        {
            corridaId = (await db.RevisionAgenteLogs.AsNoTracking().FirstAsync()).Id;
        }
        await SembrarCerebroAsync(e, AiAgentCerebroModos.Herramientas);
        ai.PedirHerramientas = new[] { (CerebroHerramientasIa.ToolBuscar, """{"consulta":"terapia"}""") };

        var r = await svc.ReprocesarCorridaAsync(corridaId);

        Assert.True(r.Ok, r.Error);
        Assert.Equal((1, 1), (ai.LlamadasSinHerramientas, ai.LlamadasConHerramientas));
        Assert.Equal((200, 60), (r.InputTokens, r.OutputTokens));
        Assert.Single(r.HerramientasCerebros);
        await using var db2 = e.Db();
        Assert.True(await db2.AiUsageLogs.AnyAsync(u => u.Source == PreRevisionIaService.FuenteUsoReproceso && u.InputTokens == 200));
    }

    // ------------------------------------------------------------------ AiInferenceService

    [Fact]
    public async Task Inferencia_con_cerebro_de_herramientas_usa_tool_calling_y_sin_vinculos_queda_igual()
    {
        var e = await NuevoAsync();
        var turnos = new[] { new AiChatTurn("user", "Que criterios de terapia fisica aplican?") };

        var (antes, aiAntes) = Inferencia(e, conCerebros: false);
        var (sinVinculos, aiSin) = Inferencia(e, conCerebros: true);
        var r0 = await antes.TestChatAsync(e.AgenteId, turnos);
        var r1 = await sinVinculos.TestChatAsync(e.AgenteId, turnos);
        Assert.Equal((1, 0), (aiSin.LlamadasSinHerramientas, aiSin.LlamadasConHerramientas));
        Assert.Equal(aiAntes.LastSystemPrompt, aiSin.LastSystemPrompt);
        Assert.Equal((r0.Text, r0.InputTokens), (r1.Text, r1.InputTokens));
        Assert.Null(r1.ToolCalls);

        var cerebro = await SembrarCerebroAsync(e, AiAgentCerebroModos.Herramientas);
        var (svc, ai) = Inferencia(e, conCerebros: true);
        ai.PedirHerramientas = new[]
        {
            (CerebroHerramientasIa.ToolVer, "{\"cerebro\":\"" + cerebro.Slug + "\",\"titulo\":\"Criterios de terapia fisica\"}"),
            (CerebroHerramientasIa.ToolVer, "{\"cerebro\":\"" + cerebro.Slug + "\",\"titulo\":\"No existe\"}"),
        };
        var r = await svc.RunAgentAsync(e.AgenteId, turnos, null, "chat");

        Assert.True(r.Ok, r.Error);
        Assert.Equal((0, 1), (ai.LlamadasSinHerramientas, ai.LlamadasConHerramientas));
        Assert.Equal(aiAntes.LastSystemPrompt, ai.LastSystemPrompt);
        Assert.Contains(CuerpoNota, ai.ResultadosHerramientas[0]);
        Assert.StartsWith("ERROR:", ai.ResultadosHerramientas[1]);
        Assert.Equal(2, r.ToolCalls!.Count);
        Assert.False(r.ToolCalls[1].Ok);
        Assert.Equal((300, 90), (r.InputTokens, r.OutputTokens));
        await using var db = e.Db();
        Assert.True(await db.AiUsageLogs.AnyAsync(u => u.Source == "chat" && u.InputTokens == 300 && u.OutputTokens == 90 && u.Success));

        // Un cerebro solo de contexto no activa las herramientas.
        await using (var db2 = e.Db())
        {
            var v = await db2.AiAgentCerebros.SingleAsync(x => x.CerebroId == cerebro.Id);
            v.Modo = AiAgentCerebroModos.Contexto;
            await db2.SaveChangesAsync();
        }
        var (ctx, aiCtx) = Inferencia(e, conCerebros: true);
        await ctx.TestChatAsync(e.AgenteId, turnos);
        Assert.Equal((1, 0), (aiCtx.LlamadasSinHerramientas, aiCtx.LlamadasConHerramientas));
    }

    // ------------------------------------------------------------------ herramientas (sin proveedor)

    [Fact]
    public async Task Herramientas_validan_argumentos_alcance_y_recortan_la_nota()
    {
        var e = await NuevoAsync();
        var cerebro = await SembrarCerebroAsync(e, AiAgentCerebroModos.Herramientas);
        var consulta = new CerebroConsultaService(e.F());

        var hits = JsonDocument.Parse(await CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, CerebroHerramientasIa.ToolBuscar, """{"consulta":"terapia"}""")).RootElement;
        Assert.Equal(1, hits.GetProperty("total").GetInt32());
        Assert.Equal(cerebro.Slug, hits.GetProperty("notas")[0].GetProperty("cerebro").GetString());

        await Assert.ThrowsAsync<AiToolException>(() => CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, CerebroHerramientasIa.ToolBuscar, "{}"));
        await Assert.ThrowsAsync<AiToolException>(() => CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, CerebroHerramientasIa.ToolBuscar, "no json"));
        await Assert.ThrowsAsync<AiToolException>(() => CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, "otra_tool", "{}"));
        await Assert.ThrowsAsync<AiToolException>(() => CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, CerebroHerramientasIa.ToolVer,
            "{\"cerebro\":\"" + cerebro.Slug + "\",\"titulo\":\"inexistente\"}"));

        // Fuera del alcance del agente (otro agente sin vinculos): no ve la nota.
        await Assert.ThrowsAsync<AiToolException>(() => CerebroHerramientasIa.EjecutarAsync(consulta, Guid.NewGuid(), CerebroHerramientasIa.ToolVer,
            "{\"cerebro\":\"" + cerebro.Slug + "\",\"titulo\":\"Criterios de terapia fisica\"}"));

        await using (var db = e.Db())
        {
            var n = await db.CerebroNotas.SingleAsync();
            n.Cuerpo = new string('a', CerebroHerramientasIa.MaxCaracteresNota * 2);
            await db.SaveChangesAsync();
        }
        var larga = JsonDocument.Parse(await CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, CerebroHerramientasIa.ToolVer,
            "{\"cerebro\":\"" + cerebro.Slug + "\",\"titulo\":\"Criterios de terapia fisica\"}")).RootElement;
        Assert.True(larga.GetProperty("recortada").GetBoolean());
        Assert.True(larga.GetProperty("cuerpo").GetString()!.Length <= CerebroHerramientasIa.MaxCaracteresNota);
        // Con "sigue" se lee el resto, sin perder ni repetir texto; pasado el final avisa.
        var leido = larga.GetProperty("cuerpo").GetString()!.Count(ch => ch == 'a') - "nota recortada: supera el limite de lectura".Count(ch => ch == 'a');
        var sigue = larga.GetProperty("sigue").GetInt32();
        Assert.Equal(leido, sigue);
        var tituloLarga = larga.GetProperty("titulo").GetString();
        var resto = JsonDocument.Parse(await CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, CerebroHerramientasIa.ToolVer,
            JsonSerializer.Serialize(new { cerebro = larga.GetProperty("cerebro").GetString(), titulo = tituloLarga, desde = CerebroHerramientasIa.MaxCaracteresNota * 2 - 10 }))).RootElement;
        Assert.Equal(new string('a', 10), resto.GetProperty("cuerpo").GetString());
        Assert.False(resto.TryGetProperty("sigue", out _));
        await Assert.ThrowsAsync<AiToolException>(() => CerebroHerramientasIa.EjecutarAsync(consulta, e.AgenteId, CerebroHerramientasIa.ToolVer,
            JsonSerializer.Serialize(new { cerebro = larga.GetProperty("cerebro").GetString(), titulo = tituloLarga, desde = 999999 })));

        Assert.Equal("{\"consulta\":\"x\"}", CerebroHerramientasIa.ResumenArgs(" { \"consulta\" : \"x\" } "));
        Assert.EndsWith("...", CerebroHerramientasIa.ResumenArgs("{\"consulta\":\"" + new string('z', 500) + "\"}"));
    }

    [Fact]
    public void Traza_de_herramientas_vacia_no_toca_el_tools_json()
    {
        const string tools = "[{\"tool\":\"x\",\"ok\":true}]";
        Assert.Same(tools, PreRevisionIaService.AgregarTrazaHerramientas(tools, null));
        Assert.Same(tools, PreRevisionIaService.AgregarTrazaHerramientas(tools, Array.Empty<AiToolCallTrace>()));
        var con = PreRevisionIaService.AgregarTrazaHerramientas(null, new[] { new AiToolCallTrace("ver_nota_cerebro", "{\"titulo\":\"T\"}", false, 0, "No hay", 2) });
        var e = JsonDocument.Parse(con!).RootElement[0];
        Assert.Equal((PreRevisionIaService.ToolTrazaHerramienta, false, "No hay"), (e.GetProperty("tool").GetString(), e.GetProperty("ok").GetBoolean(), e.GetProperty("error").GetString()));
    }

    // ------------------------------------------------------------------ fakes

    private sealed class Factory(DbContextOptions<VisalDbContext> opts, ITenantContext tenant) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => new VisalDbContext(opts, tenant);
    }

    /// <summary>Proveedor FALSO. CompleteWithToolsAsync ejecuta las herramientas pedidas con el ejecutor REAL (como lo
    /// haria el cliente) y responde fijo; cada "ronda" reporta 100/30 tokens: una por herramienta + la final.</summary>
    private sealed class FakeAiClient(string respuesta) : IAiProviderClient
    {
        public int LlamadasSinHerramientas { get; private set; }
        public int LlamadasConHerramientas { get; private set; }
        public string? LastSystemPrompt { get; private set; }
        public string? LastUserMessage { get; private set; }
        public IReadOnlyList<AiToolDef>? UltimasTools { get; private set; }
        public List<string> ResultadosHerramientas { get; } = new();
        public (string Tool, string Args)[] PedirHerramientas { get; set; } = Array.Empty<(string, string)>();

        public Task<AiChatResult> CompleteAsync(AiProvider provider, string apiKey, string? baseUrl, string model, string systemPrompt,
            IReadOnlyList<AiChatTurn> turns, CancellationToken cancellationToken = default)
        {
            LlamadasSinHerramientas++;
            LastSystemPrompt = systemPrompt;
            LastUserMessage = turns.LastOrDefault()?.Text;
            return Task.FromResult(new AiChatResult(true, respuesta, null, 100, 30));
        }

        public async Task<AiToolChatResult> CompleteWithToolsAsync(AiProvider provider, string apiKey, string? baseUrl, string model,
            string systemPrompt, IReadOnlyList<AiChatTurn> turns, IReadOnlyList<AiToolDef> tools,
            Func<string, string, CancellationToken, Task<string>> executor, int maxRounds = AiToolCalling.DefaultMaxRounds,
            CancellationToken cancellationToken = default)
        {
            LlamadasConHerramientas++;
            LastSystemPrompt = systemPrompt;
            LastUserMessage = turns.LastOrDefault()?.Text;
            UltimasTools = tools;
            var calls = new List<AiToolCallTrace>();
            var ronda = 0;
            foreach (var (tool, args) in PedirHerramientas)
            {
                ronda++;
                try
                {
                    var r = await executor(tool, args, cancellationToken);
                    ResultadosHerramientas.Add(r);
                    calls.Add(new AiToolCallTrace(tool, args, true, r.Length, null, ronda));
                }
                catch (AiToolException ex)
                {
                    ResultadosHerramientas.Add("ERROR: " + ex.Message);
                    calls.Add(new AiToolCallTrace(tool, args, false, 0, ex.Message, ronda));
                }
            }
            var n = ronda + 1;
            return new AiToolChatResult(new AiChatResult(true, respuesta, null, 100 * n, 30 * n) { ToolCalls = calls }, calls, n);
        }

        public Task<AiModelsResult> ListModelsAsync(AiProvider provider, string apiKey, string? baseUrl, CancellationToken cancellationToken = default)
            => Task.FromResult(new AiModelsResult(true, Array.Empty<string>(), null));
    }

    private sealed class FakeSecretProtector : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
    }

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }
}
