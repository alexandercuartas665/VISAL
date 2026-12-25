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
/// IMP-150: el auditor (REVISOR CLINICO IA) con cerebros. Sin cerebros vinculados el system prompt, las llamadas, los
/// tokens, el log y el reuso (IMP-73) quedan EXACTAMENTE igual que antes; con cerebros en modo contexto el bloque
/// "Conocimiento de referencia (cerebros)" se anexa al system prompt, las notas usadas quedan en el ToolsJson del log
/// y un cambio en las notas invalida el reuso. Proveedor de IA FALSO: nunca se llama a uno real.
/// </summary>
public sealed class PreRevisionIaCerebrosTests
{
    private static readonly Guid Tenant = Guid.Parse("ab150150-0000-0000-0000-000000000150");
    private static readonly Guid Actor = Guid.Parse("cd150150-0000-0000-0000-000000000150");
    private const string Veredicto = "{\"resultado\":\"Aprobado\",\"confianza\":0.9,\"nota\":\"Completa\",\"hallazgos\":[]}";

    private sealed class Entorno
    {
        public required DbContextOptions<VisalDbContext> Opts { get; init; }
        public required FakeTenantContext Tc { get; init; }
        public required Guid HcId { get; init; }
        public required Guid AgenteId { get; init; }
        public required Guid RevisionId { get; init; }
        public VisalDbContext Db() => new(Opts, Tc);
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

    /// <summary>Servicio del auditor sobre el MISMO store. <paramref name="conCerebros"/> = false es el de antes de IMP-150.</summary>
    private static (PreRevisionIaService Svc, FakeAiClient Ai) Servicio(Entorno e, bool conCerebros)
    {
        var f = new Factory(e.Opts, e.Tc);
        var ai = new FakeAiClient(new AiChatResult(true, Veredicto, null, 100, 30));
        var policy = new RevisionPolicyService(f, e.Tc, new MemoryCache(new MemoryCacheOptions()));
        var svc = new PreRevisionIaService(f, ai, new AiUsageService(f, e.Tc), new FakeSecretProtector(), new RevisionMcpToolsService(f),
            new RevisionClinicaService(f, e.Tc, TimeProvider.System), policy, audit: null,
            cerebros: conCerebros ? new CerebroConsultaService(f) : null);
        return (svc, ai);
    }

    private static async Task<Cerebro> SembrarCerebroAsync(Entorno e, string modo, params (string Titulo, string Cuerpo)[] notas)
    {
        await using var db = e.Db();
        var cerebro = new Cerebro { TenantId = Tenant, Slug = "criterios-" + Guid.NewGuid().ToString("N")[..6], Nombre = "Criterios del auditor" };
        db.Cerebros.Add(cerebro);
        foreach (var (titulo, cuerpo) in notas)
        {
            db.CerebroNotas.Add(new CerebroNota { TenantId = Tenant, CerebroId = cerebro.Id, Titulo = titulo, TituloClave = CerebroEnlaces.NormalizarTitulo(titulo), Cuerpo = cuerpo });
        }
        db.AiAgentCerebros.Add(new AiAgentCerebro { TenantId = Tenant, AgentId = e.AgenteId, CerebroId = cerebro.Id, Modo = modo, MaxTokensContexto = 6000 });
        await db.SaveChangesAsync();
        return cerebro;
    }

    [Fact]
    public async Task Sin_cerebros_el_prompt_los_tokens_y_el_log_son_identicos_a_los_de_antes()
    {
        var e = await NuevoAsync();
        var (antes, aiAntes) = Servicio(e, conCerebros: false);
        var (ahora, aiAhora) = Servicio(e, conCerebros: true);

        var r0 = await antes.AuditarHcAsync(e.HcId);
        var r1 = await ahora.AuditarHcAsync(e.HcId);

        Assert.True(r0.Ok, r0.Error);
        Assert.True(r1.Ok, r1.Error);
        Assert.NotNull(aiAntes.LastSystemPrompt);
        Assert.Equal(aiAntes.LastSystemPrompt, aiAhora.LastSystemPrompt);
        Assert.Equal(aiAntes.LastUserMessage, aiAhora.LastUserMessage);
        Assert.Equal((1, 1), (aiAntes.CantidadLlamadas, aiAhora.CantidadLlamadas));
        Assert.Equal((r0.InputTokens, r0.OutputTokens), (r1.InputTokens, r1.OutputTokens));
        Assert.Empty(r1.Traza!.CerebrosUsados);
        Assert.DoesNotContain(CerebroConsultaService.TituloBloque, aiAhora.LastSystemPrompt);

        // Log persistido: sin la entrada de cerebros en el ToolsJson.
        Assert.True((await ahora.EjecutarAsync(e.RevisionId)).Ok);
        await using var db = e.Db();
        var log = await db.RevisionAgenteLogs.AsNoTracking().OrderByDescending(l => l.CreatedAt).FirstAsync();
        Assert.Equal(aiAntes.LastSystemPrompt, log.SystemPrompt);
        Assert.DoesNotContain(PreRevisionIaService.ToolTrazaCerebros, log.ToolsJson ?? string.Empty);
    }

    [Fact]
    public async Task Cerebro_solo_de_herramientas_no_cambia_el_prompt()
    {
        var e = await NuevoAsync();
        await SembrarCerebroAsync(e, AiAgentCerebroModos.Herramientas, ("Criterios de terapia fisica", "Exigir escala de dolor."));
        var (antes, aiAntes) = Servicio(e, conCerebros: false);
        var (ahora, aiAhora) = Servicio(e, conCerebros: true);
        await antes.AuditarHcAsync(e.HcId);
        await ahora.AuditarHcAsync(e.HcId);
        Assert.Equal(aiAntes.LastSystemPrompt, aiAhora.LastSystemPrompt);
    }

    [Fact]
    public async Task Con_cerebro_de_contexto_se_anexa_el_bloque_y_queda_en_la_traza_del_log()
    {
        var e = await NuevoAsync();
        await SembrarCerebroAsync(e, AiAgentCerebroModos.Contexto,
            ("Criterios de terapia fisica", "Exigir escala de dolor y objetivos medibles."),
            ("Nutricion enteral", "Sin relacion con esta historia."));
        var (antes, aiAntes) = Servicio(e, conCerebros: false);
        var (ahora, aiAhora) = Servicio(e, conCerebros: true);

        await antes.AuditarHcAsync(e.HcId);
        var r = await ahora.AuditarHcAsync(e.HcId);

        Assert.True(r.Ok, r.Error);
        var usada = Assert.Single(r.Traza!.CerebrosUsados);
        Assert.Equal("Criterios de terapia fisica", usada.Titulo);
        Assert.StartsWith(aiAntes.LastSystemPrompt!, aiAhora.LastSystemPrompt);
        var anexo = aiAhora.LastSystemPrompt![aiAntes.LastSystemPrompt!.Length..];
        Assert.Contains("## " + CerebroConsultaService.TituloBloque, anexo);
        Assert.Contains("### Criterios del auditor / Criterios de terapia fisica", anexo);
        Assert.Contains("Exigir escala de dolor", anexo);
        Assert.DoesNotContain("Nutricion enteral", anexo);
        // El mensaje de usuario (contexto de la HC) no cambia.
        Assert.Equal(aiAntes.LastUserMessage, aiAhora.LastUserMessage);

        Assert.True((await ahora.EjecutarAsync(e.RevisionId)).Ok);
        await using var db = e.Db();
        var log = await db.RevisionAgenteLogs.AsNoTracking().OrderByDescending(l => l.CreatedAt).FirstAsync();
        Assert.Contains(CerebroConsultaService.TituloBloque, log.SystemPrompt);
        Assert.Contains(PreRevisionIaService.ToolTrazaCerebros, log.ToolsJson);
        Assert.Contains("Criterios de terapia fisica", log.ToolsJson);
        Assert.DoesNotContain("objetivos medibles", log.ToolsJson);
    }

    [Fact]
    public async Task Reuso_sin_cerebros_sigue_igual_y_con_cerebros_se_invalida_al_cambiar_la_nota()
    {
        // Sin cerebros: la segunda auditoria al cerrar reutiliza la primera (como antes).
        var e = await NuevoAsync();
        var (svc, ai) = Servicio(e, conCerebros: true);
        Assert.True((await svc.EjecutarAsync(e.RevisionId)).Ok);
        var reuso = await svc.AuditarHcAsync(e.HcId, opciones: OpcionesAuditoriaIa.Cierre);
        Assert.NotNull(reuso.ReutilizadaDe);
        Assert.Equal(1, ai.CantidadLlamadas);

        // Con cerebros: mismas notas = mismo prompt = reuso; nota editada = prompt distinto = nueva llamada.
        var e2 = await NuevoAsync();
        var cerebro = await SembrarCerebroAsync(e2, AiAgentCerebroModos.Ambos, ("Criterios de terapia fisica", "Exigir escala de dolor."));
        var (svc2, ai2) = Servicio(e2, conCerebros: true);
        Assert.True((await svc2.EjecutarAsync(e2.RevisionId)).Ok);
        Assert.NotNull((await svc2.AuditarHcAsync(e2.HcId, opciones: OpcionesAuditoriaIa.Cierre)).ReutilizadaDe);
        Assert.Equal(1, ai2.CantidadLlamadas);

        await using (var db = e2.Db())
        {
            var nota = await db.CerebroNotas.SingleAsync(n => n.CerebroId == cerebro.Id);
            nota.Cuerpo = "Exigir escala de dolor y frecuencia de sesiones.";
            await db.SaveChangesAsync();
        }
        var nueva = await svc2.AuditarHcAsync(e2.HcId, opciones: OpcionesAuditoriaIa.Cierre);
        Assert.Null(nueva.ReutilizadaDe);
        Assert.Equal(2, ai2.CantidadLlamadas);
        Assert.Contains("frecuencia de sesiones", ai2.LastSystemPrompt);
    }

    [Fact]
    public void Anexar_sin_notas_devuelve_el_mismo_texto_y_la_traza_vacia_no_toca_el_tools_json()
    {
        const string prompt = "prompt\r\nbase\n";
        Assert.Same(prompt, PreRevisionIaService.AnexarCerebros(prompt, CerebroContextoResultado.Vacio));
        Assert.Null(PreRevisionIaService.AgregarTrazaCerebros(null, Array.Empty<CerebroNotaUsada>()));
        const string tools = "[{\"tool\":\"x\",\"ok\":true}]";
        Assert.Same(tools, PreRevisionIaService.AgregarTrazaCerebros(tools, null));
        var con = PreRevisionIaService.AgregarTrazaCerebros(tools, new[] { new CerebroNotaUsada("c", "C", "T", 10, false) });
        Assert.Contains("\"tool\":\"x\"", con);
        Assert.Contains(PreRevisionIaService.ToolTrazaCerebros, con);
    }

    // ------------------------------------------------------------------ fakes

    private sealed class Factory(DbContextOptions<VisalDbContext> opts, ITenantContext tenant) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => new VisalDbContext(opts, tenant);
    }

    private sealed class FakeAiClient(AiChatResult respuesta) : IAiProviderClient
    {
        public int CantidadLlamadas { get; private set; }
        public string? LastSystemPrompt { get; private set; }
        public string? LastUserMessage { get; private set; }

        public Task<AiChatResult> CompleteAsync(AiProvider provider, string apiKey, string? baseUrl, string model, string systemPrompt,
            IReadOnlyList<AiChatTurn> turns, CancellationToken cancellationToken = default)
        {
            CantidadLlamadas++;
            LastSystemPrompt = systemPrompt;
            LastUserMessage = turns.LastOrDefault()?.Text;
            return Task.FromResult(respuesta);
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
