using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Admin;
using Visal.Application.Cerebros;
using Visal.Application.Common;
using Visal.Application.Facturacion;
using Visal.Application.Mcp;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;

namespace Visal.Integration.Tests;

/// <summary>
/// IMP-150 contra Postgres REAL (Testcontainers + migraciones): la consulta de cerebros por los agentes usa SOLO los
/// cerebros vinculados y en el modo correcto (contexto vs herramientas), excluye archivados, respeta el limite de tokens,
/// aisla tenants; el editor de vinculos valida; AiInferenceService deja el prompt IDENTICO sin vinculos y anexa el bloque
/// con vinculos (proveedor de IA FALSO); y las herramientas MCP de cerebros exigen sus permisos y respetan el candado.
/// </summary>
public sealed class CerebrosConsultaPgTests(CerebrosPgFixture fx) : IClassFixture<CerebrosPgFixture>, IAsyncLifetime
{
    private readonly Guid _tenantA = Guid.CreateVersion7();
    private readonly Guid _tenantB = Guid.CreateVersion7();
    private readonly Guid _usuarioA = Guid.CreateVersion7();

    public async Task InitializeAsync()
    {
        await using var seed = CreateContext(null);
        seed.Tenants.Add(new Tenant { Id = _tenantA, Name = "Agencia A " + _tenantA.ToString("N")[..8] });
        seed.Tenants.Add(new Tenant { Id = _tenantB, Name = "Agencia B " + _tenantB.ToString("N")[..8] });
        if (!await seed.AiProviderConfigs.AnyAsync(c => c.Provider == AiProvider.Claude))
        {
            seed.AiProviderConfigs.Add(new AiProviderConfig { Provider = AiProvider.Claude, IsEnabled = true, ApiKeyEncrypted = "k", Model = "claude-test" });
        }
        await seed.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ------------------------------------------------------------------ alcance y modos

    [Fact]
    public async Task Solo_se_usan_los_cerebros_vinculados_en_el_modo_correcto_y_no_archivados()
    {
        var agente = await AgenteAsync(_tenantA, "Auditor");
        var contexto = await CerebroAsync(_tenantA, "Solo contexto", ("Ulcera contexto", "Manejo de ulcera por presion."));
        var herramientas = await CerebroAsync(_tenantA, "Solo herramientas", ("Ulcera herramientas", "Curacion de ulcera."));
        var ambos = await CerebroAsync(_tenantA, "Ambos", ("Ulcera ambos", "Escala de Braden para ulcera."));
        var suelto = await CerebroAsync(_tenantA, "No vinculado", ("Ulcera suelta", "Texto de ulcera."));
        var archivado = await CerebroAsync(_tenantA, "Archivado", ("Ulcera archivada", "Texto de ulcera."));
        await VincularAsync(_tenantA, agente, (contexto, AiAgentCerebroModos.Contexto, 6000), (herramientas, AiAgentCerebroModos.Herramientas, 6000),
            (ambos, AiAgentCerebroModos.Ambos, 6000), (archivado, AiAgentCerebroModos.Ambos, 6000));
        await using (var db = CreateContext(_tenantA))
        {
            var c = await db.Cerebros.SingleAsync(x => x.Id == archivado.Id);
            c.ArchivadoEn = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
        }
        var svc = Consulta(_tenantA);

        Assert.True(await svc.TieneContextoAsync(agente));
        var ctx = await svc.BuscarRelevantesAsync(agente, "Paciente con ulceras");
        Assert.Equal(new[] { "Ulcera ambos", "Ulcera contexto" }, ctx.Notas.Select(n => n.Titulo).OrderBy(t => t));
        Assert.StartsWith("## " + CerebroConsultaService.TituloBloque, ctx.Bloque);
        Assert.DoesNotContain("Ulcera herramientas", ctx.Bloque);
        Assert.DoesNotContain("Ulcera suelta", ctx.Bloque);
        Assert.DoesNotContain("Ulcera archivada", ctx.Bloque);
        // Mismo texto = mismo bloque (el cache del auditor compara el prompt).
        Assert.Equal(ctx.Bloque, (await svc.BuscarRelevantesAsync(agente, "Paciente con ulceras")).Bloque);
        Assert.True((await svc.BuscarRelevantesAsync(agente, "de la y el")).EsVacio);

        // Ola 3B: alcance del tool-calling = herramientas + ambos, sin archivados.
        Assert.Equal(new[] { "Ambos", "Solo herramientas" }, (await svc.CerebrosHerramientasAsync(agente)).Select(c => c.Nombre).OrderBy(n => n));
        var herr = await svc.BuscarNotasAsync(agente, "ulcera");
        Assert.Equal(new[] { "Ulcera ambos", "Ulcera herramientas" }, herr.Select(n => n.Titulo).OrderBy(t => t));
        Assert.Null(await svc.VerNotaAsync(agente, contexto.Slug, "Ulcera contexto"));
        Assert.Equal("Curacion de ulcera.", (await svc.VerNotaAsync(agente, herramientas.Slug, "ulcera HERRAMIENTAS"))!.Cuerpo);
        Assert.Equal("Ulcera ambos", (await svc.VerNotaAsync(agente, ambos.Slug, "ambos"))!.Titulo);

        // Sin agente (servidor MCP): todos los cerebros vigentes del tenant.
        var todas = await svc.BuscarNotasAsync(null, "ulcera", 50);
        Assert.Equal(new[] { "Ulcera ambos", "Ulcera contexto", "Ulcera herramientas", "Ulcera suelta" }, todas.Select(n => n.Titulo).OrderBy(t => t));
        Assert.Single(await svc.BuscarNotasAsync(null, "ulcera", 50, suelto.Slug));
        Assert.NotNull(await svc.VerNotaAsync(null, contexto.Slug, "Ulcera contexto"));
        Assert.Null(await svc.VerNotaAsync(null, archivado.Slug, "Ulcera archivada"));

        // Un agente sin vinculos no tiene contexto.
        var otro = await AgenteAsync(_tenantA, "Sin cerebros");
        Assert.False(await svc.TieneContextoAsync(otro));
        Assert.Empty(await svc.CerebrosHerramientasAsync(otro));
        Assert.True((await svc.BuscarRelevantesAsync(otro, "ulcera")).EsVacio);
        Assert.Empty(await svc.BuscarNotasAsync(otro, "ulcera"));
    }

    [Fact]
    public async Task El_bloque_respeta_el_limite_de_tokens_del_vinculo_y_recorta_la_ultima_nota()
    {
        var agente = await AgenteAsync(_tenantA, "Recorte");
        var cuerpo = string.Join("\n", Enumerable.Range(1, 40).Select(i => $"Linea {i:D2} sobre sondas vesicales y su cuidado."));
        var cerebro = await CerebroAsync(_tenantA, "Grande", ("Sondas A", cuerpo), ("Sondas B", cuerpo), ("Sondas C", cuerpo));
        Assert.True(cuerpo.Length > 1500);
        const int limite = 600;
        await VincularAsync(_tenantA, agente, (cerebro, AiAgentCerebroModos.Contexto, limite));

        var ctx = await Consulta(_tenantA).BuscarRelevantesAsync(agente, "sondas");

        Assert.Equal(2, ctx.Notas.Count);
        Assert.False(ctx.Notas[0].Recortada);
        Assert.True(ctx.Notas[1].Recortada);
        Assert.True(ctx.TokensEstimados <= limite, $"{ctx.TokensEstimados} > {limite}");
        Assert.Contains("nota recortada", ctx.Bloque);
        // El bloque completo (con su encabezado) no se pasa mucho del presupuesto (chars/4).
        Assert.True(CerebroRelevancia.EstimarTokens(ctx.Bloque) <= limite + 80);
        Assert.DoesNotContain("### Grande / Sondas C", ctx.Bloque);
    }

    [Fact]
    public async Task Buscar_dentro_de_una_norma_recorre_todas_sus_partes()
    {
        var agente = await AgenteAsync(_tenantA, "Partes");
        var cerebro = await CerebroAsync(_tenantA, "Partes", ("Norma 3100", "Indice de la norma."),
            ("Norma 3100 - parte 01 de 02", "Reglas generales."), ("Norma 3100 - parte 02 de 02", "15.4. La encriptacion de la informacion."),
            ("Norma 31000 - parte 01 de 01", "Otra encriptacion."));
        await VincularAsync(_tenantA, agente, (cerebro, AiAgentCerebroModos.Herramientas, 6000));
        var svc = Consulta(_tenantA);

        Assert.Equal(new[] { "Norma 3100 - parte 01 de 02", "Norma 3100 - parte 02 de 02" },
            (await svc.PartesAsync(agente, cerebro.Slug, "norma 3100")).Select(p => p.Titulo));
        Assert.Empty(await svc.PartesAsync(await AgenteAsync(_tenantA, "Sin vinculo"), cerebro.Slug, "Norma 3100"));
        var json = await CerebroHerramientasIa.EjecutarAsync(svc, agente, CerebroHerramientasIa.ToolVer,
            $$"""{"cerebro":"{{cerebro.Slug}}","titulo":"Norma 3100","buscar":"encriptacion"}""");
        Assert.Contains("15.4. La encriptacion", json);
        Assert.Contains("\"titulo\":\"Norma 3100 - parte 02 de 02\"", json);
        Assert.DoesNotContain("Otra encriptacion", json);
        Assert.DoesNotContain("Reglas generales", json);
        Assert.Contains("Ningun pasaje", await CerebroHerramientasIa.EjecutarAsync(svc, agente, CerebroHerramientasIa.ToolVer,
            $$"""{"cerebro":"{{cerebro.Slug}}","titulo":"Norma 3100","buscar":"telemedicina"}"""));
    }

    [Fact]
    public async Task Una_nota_larga_no_se_queda_con_todo_el_cupo()
    {
        var agente = await AgenteAsync(_tenantA, "Reparto");
        var larga = "Sondas sondas sondas.\n" + string.Join("\n", Enumerable.Range(1, 2000).Select(i => $"Linea {i:D4} de una norma muy larga."));
        var cerebro = await CerebroAsync(_tenantA, "Reparto", ("Sondas larga", larga), ("Cuidado B", "Las sondas se cambian."), ("Cuidado C", "Las sondas se revisan."));
        await VincularAsync(_tenantA, agente, (cerebro, AiAgentCerebroModos.Contexto, 9000));

        var ctx = await Consulta(_tenantA).BuscarRelevantesAsync(agente, "sondas");

        Assert.Equal(new[] { "Sondas larga", "Cuidado B", "Cuidado C" }, ctx.Notas.Select(n => n.Titulo));
        Assert.True(ctx.Notas[0].Recortada && ctx.Notas[0].TokensEstimados <= 3000, $"{ctx.Notas[0].TokensEstimados}");
    }

    [Fact]
    public async Task Las_derogadas_llegan_marcadas_y_despues_de_las_vigentes()
    {
        var agente = await AgenteAsync(_tenantA, "Normas");
        var actor = new CerebroActor(_tenantA, _usuarioA, "Admin", PuedeEditar: true, EsAdmin: true);
        var cerebro = await CerebroAsync(_tenantA, "Normas salud", ("Afiliacion vigente", "Reglas de traslado."));
        var (_, notasSvc) = Servicios(_tenantA);
        // La derogada puntua mas alto (la palabra esta en el titulo y en el cuerpo) y aun asi va despues.
        Assert.True((await notasSvc.GuardarNotaAsync(cerebro.Slug, null, "Traslado traslado EPS", "Traslado, traslado y traslado.", null, actor, null, "Derogadas/1998")).EsOk);
        await VincularAsync(_tenantA, agente, (cerebro, AiAgentCerebroModos.Ambos, 6000));
        var svc = Consulta(_tenantA);

        var ctx = await svc.BuscarRelevantesAsync(agente, "traslado");
        Assert.Equal(new[] { "Afiliacion vigente", "Traslado traslado EPS" }, ctx.Notas.Select(n => n.Titulo));
        Assert.Contains("Traslado traslado EPS [" + CerebroConsultaService.MarcaDerogada + "]", ctx.Bloque);
        Assert.Contains(CerebroConsultaService.AvisoDerogadas, ctx.Bloque);

        var hits = await svc.BuscarNotasAsync(agente, "traslado");
        Assert.Equal(new[] { false, true }, hits.Select(h => h.Derogada));
        Assert.Equal("Derogadas/1998", hits[1].Carpeta);
        Assert.True((await svc.VerNotaAsync(agente, cerebro.Slug, "Traslado traslado EPS"))!.Derogada);

        // MCP: la busqueda y la nota avisan; crear_nota acepta la carpeta.
        var tools = Toolset(_tenantA);
        var editor = ActorMcp(_tenantA, admin: false, "cerebros", "cerebros.editar");
        var nota = Json(await tools.ExecuteAsync("ver_nota", $"{{\"cerebro\":\"{cerebro.Slug}\",\"titulo\":\"Traslado traslado EPS\"}}", editor, default));
        Assert.Equal(CerebroConsultaService.MarcaDerogada, nota.GetProperty("estado").GetString());
        var creada = await tools.ExecuteAsync("crear_nota", $"{{\"cerebro\":\"{cerebro.Slug}\",\"titulo\":\"Nueva\",\"cuerpo\":\"x\",\"carpeta\":\"Normas/2025\",\"motivo\":\"Prueba de MCP\"}}", editor, default);
        Assert.False(creada.IsError, creada.Json);
        Assert.Equal("Normas/2025", (await svc.VerNotaAsync(null, cerebro.Slug, "Nueva"))!.Carpeta);
    }

    [Fact]
    public async Task Sin_derogadas_el_bloque_no_lleva_el_aviso()
    {
        var agente = await AgenteAsync(_tenantA, "Sin derogadas");
        var cerebro = await CerebroAsync(_tenantA, "Vigentes", ("Traslados", "Reglas de traslado."));
        await VincularAsync(_tenantA, agente, (cerebro, AiAgentCerebroModos.Contexto, 6000));
        Assert.DoesNotContain("DEROGADA", (await Consulta(_tenantA).BuscarRelevantesAsync(agente, "traslado")).Bloque);
    }

    [Fact]
    public async Task Aislamiento_entre_tenants()
    {
        var agenteA = await AgenteAsync(_tenantA, "Auditor A");
        var cerebroA = await CerebroAsync(_tenantA, "Secreto A", ("Protocolo cateter", "Cateter venoso central."));
        await VincularAsync(_tenantA, agenteA, (cerebroA, AiAgentCerebroModos.Ambos, 6000));
        var agenteB = await AgenteAsync(_tenantB, "Auditor B");

        var desdeB = Consulta(_tenantB);
        Assert.False(await desdeB.TieneContextoAsync(agenteA));
        Assert.True((await desdeB.BuscarRelevantesAsync(agenteA, "cateter")).EsVacio);
        Assert.Empty(await desdeB.BuscarNotasAsync(null, "cateter"));
        Assert.Empty(await desdeB.BuscarNotasAsync(agenteA, "cateter"));
        Assert.Null(await desdeB.VerNotaAsync(null, cerebroA.Slug, "Protocolo cateter"));

        // B no puede vincular el cerebro de A ni ver los vinculos del agente de A.
        var vinculosB = Vinculos(_tenantB);
        Assert.DoesNotContain(await vinculosB.ListarDisponiblesAsync(), o => o.Id == cerebroA.Id);
        Assert.Equal(CerebroEstado.NotFound, (await vinculosB.GuardarAsync(agenteB, new[] { new AgenteCerebroEntrada(cerebroA.Id, "contexto", 6000) }, _usuarioA)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await vinculosB.GuardarAsync(agenteA, Array.Empty<AgenteCerebroEntrada>(), _usuarioA)).Estado);
        Assert.Empty(await vinculosB.ListarAsync(agenteA));
        Assert.Single(await Vinculos(_tenantA).ListarAsync(agenteA));
    }

    [Fact]
    public async Task Editor_de_vinculos_valida_reemplaza_y_ordena()
    {
        var agente = await AgenteAsync(_tenantA, "Editor");
        var uno = await CerebroAsync(_tenantA, "Uno");
        var dos = await CerebroAsync(_tenantA, "Dos");
        var svc = Vinculos(_tenantA);

        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarAsync(agente, new[] { new AgenteCerebroEntrada(uno.Id, "otro", 6000) }, _usuarioA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarAsync(agente, new[] { new AgenteCerebroEntrada(uno.Id, "contexto", 100) }, _usuarioA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await svc.GuardarAsync(agente, new[] { new AgenteCerebroEntrada(uno.Id, "contexto", 6000), new AgenteCerebroEntrada(uno.Id, "ambos", 6000) }, _usuarioA)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await svc.GuardarAsync(agente, new[] { new AgenteCerebroEntrada(Guid.NewGuid(), "contexto", 6000) }, _usuarioA)).Estado);

        var r = await svc.GuardarAsync(agente, new[] { new AgenteCerebroEntrada(dos.Id, "ambos", 8000), new AgenteCerebroEntrada(uno.Id, "contexto", 6000) }, _usuarioA);
        Assert.True(r.EsOk, r.Mensaje);
        Assert.Equal(new[] { ("Dos", "ambos", 8000, 0), ("Uno", "contexto", 6000, 1) },
            r.Valor!.Select(v => (v.Nombre, v.Modo, v.MaxTokensContexto, v.Orden)));

        var r2 = await svc.GuardarAsync(agente, new[] { new AgenteCerebroEntrada(uno.Id, "herramientas", 2000) }, _usuarioA);
        Assert.True(r2.EsOk, r2.Mensaje);
        var unico = Assert.Single(r2.Valor!);
        Assert.Equal(("Uno", "herramientas", 2000, 0), (unico.Nombre, unico.Modo, unico.MaxTokensContexto, unico.Orden));
        await using var raw = CreateContext(null);
        Assert.Single(await raw.AiAgentCerebros.IgnoreQueryFilters().Where(v => v.AgentId == agente).ToListAsync());
        Assert.True(await raw.SuperAdminAuditLogs.IgnoreQueryFilters().AnyAsync(l => l.TenantId == _tenantA && l.ActionName == "ai-agent.cerebros"));
    }

    // ------------------------------------------------------------------ AiInferenceService (WhatsApp, PQR, prueba)

    [Fact]
    public async Task AiInference_sin_vinculos_deja_el_prompt_identico_y_con_vinculos_anexa_el_bloque()
    {
        var agente = await AgenteAsync(_tenantA, "WhatsApp", prompt: "Eres el asistente de citas.");
        await using (var db = CreateContext(_tenantA))
        {
            db.AiAgentPrompts.Add(new AiAgentPrompt { AgentId = agente, Name = "Horarios", Rule = "cuando pregunte horarios", Body = "Atendemos de 7 a 5." });
            await db.SaveChangesAsync();
        }
        var turnos = new List<AiChatTurn> { new("user", "Hola"), new("model", "Hola, en que te ayudo?"), new("user", "Que requisitos hay para terapia respiratoria?") };

        var (antes, aiAntes) = Inferencia(_tenantA, conCerebros: false);
        var (ahora, aiAhora) = Inferencia(_tenantA, conCerebros: true);
        var r0 = await antes.RunAgentAsync(agente, turnos, null, "whatsapp");
        var r1 = await ahora.RunAgentAsync(agente, turnos, null, "whatsapp");
        Assert.True(r0.Ok && r1.Ok);
        Assert.NotNull(aiAntes.UltimoSystemPrompt);
        Assert.Equal(aiAntes.UltimoSystemPrompt, aiAhora.UltimoSystemPrompt);
        Assert.Equal(r0.Text, r1.Text);

        // Vinculo solo de herramientas: tampoco cambia el prompt.
        var cerebro = await CerebroAsync(_tenantA, "Requisitos", ("Terapia respiratoria", "Traer orden medica y autorizacion."), ("Odontologia", "Ayuno no requerido."));
        await VincularAsync(_tenantA, agente, (cerebro, AiAgentCerebroModos.Herramientas, 6000));
        await ahora.RunAgentAsync(agente, turnos, null, "whatsapp");
        Assert.Equal(aiAntes.UltimoSystemPrompt, aiAhora.UltimoSystemPrompt);

        // Contexto: se anexa el bloque con la nota relevante para el ULTIMO mensaje del usuario.
        await using (var db = CreateContext(_tenantA))
        {
            var v = await db.AiAgentCerebros.SingleAsync(x => x.AgentId == agente);
            v.Modo = AiAgentCerebroModos.Contexto;
            await db.SaveChangesAsync();
        }
        await ahora.TestChatAsync(agente, turnos);
        Assert.Equal(aiAntes.UltimoSystemPrompt + "\n\n" + (await Consulta(_tenantA).BuscarRelevantesAsync(agente, turnos[^1].Text)).Bloque,
            aiAhora.UltimoSystemPrompt);
        Assert.Contains("### Requisitos / Terapia respiratoria", aiAhora.UltimoSystemPrompt);
        Assert.DoesNotContain("Odontologia", aiAhora.UltimoSystemPrompt);

        // Sin coincidencias con el ultimo mensaje: prompt identico.
        var sinCoincidencia = new List<AiChatTurn> { new("user", "Hola, buenas tardes") };
        await antes.RunAgentAsync(agente, sinCoincidencia, null, "whatsapp");
        await ahora.RunAgentAsync(agente, sinCoincidencia, null, "whatsapp");
        Assert.Equal(aiAntes.UltimoSystemPrompt, aiAhora.UltimoSystemPrompt);
    }

    // ------------------------------------------------------------------ herramientas MCP

    [Fact]
    public async Task Mcp_cerebros_exige_permisos_y_respeta_el_candado()
    {
        var libre = await CerebroAsync(_tenantA, "Libre", ("Guia de curaciones", "Lavar con suero. #curaciones"));
        var bloqueado = await CerebroAsync(_tenantA, "Plataforma", ("Norma", "Texto de la plataforma."));
        await using (var db = CreateContext(_tenantA))
        {
            (await db.Cerebros.SingleAsync(c => c.Id == bloqueado.Id)).Bloqueado = true;
            await db.SaveChangesAsync();
        }
        var tools = Toolset(_tenantA);
        var lector = ActorMcp(_tenantA, admin: false, "cerebros");
        var editor = ActorMcp(_tenantA, admin: false, "cerebros", "cerebros.editar");
        var sinPermiso = ActorMcp(_tenantA, admin: false, "formularios");

        var nombres = tools.GetSpecs(lector).Select(s => s.Name).ToList();
        Assert.Contains("buscar_notas", nombres);
        Assert.Contains("guia_visal", nombres);
        Assert.DoesNotContain("crear_nota", nombres);
        Assert.Contains("crear_nota", tools.GetSpecs(editor).Select(s => s.Name));
        Assert.DoesNotContain("listar_cerebros", tools.GetSpecs(sinPermiso).Select(s => s.Name));
        Assert.Contains("guia_visal", tools.GetSpecs(sinPermiso).Select(s => s.Name));
        Assert.True((await tools.ExecuteAsync("listar_cerebros", "{}", sinPermiso, default)).IsError);

        var lista = Json(await tools.ExecuteAsync("listar_cerebros", "{}", lector, default));
        Assert.Contains(lista.GetProperty("cerebros").EnumerateArray(), c => c.GetProperty("slug").GetString() == bloqueado.Slug && c.GetProperty("solo_lectura").GetBoolean());
        var busqueda = Json(await tools.ExecuteAsync("buscar_notas", "{\"consulta\":\"curaciones\"}", lector, default));
        Assert.Equal("Guia de curaciones", busqueda.GetProperty("notas")[0].GetProperty("titulo").GetString());
        var nota = Json(await tools.ExecuteAsync("ver_nota", $"{{\"cerebro\":\"{libre.Slug}\",\"titulo\":\"guia de curaciones\"}}", lector, default));
        Assert.Equal("Lavar con suero. #curaciones", nota.GetProperty("cuerpo").GetString());
        Assert.False((await tools.ExecuteAsync("grafo_cerebro", $"{{\"cerebro\":\"{libre.Slug}\"}}", lector, default)).IsError);
        Assert.False((await tools.ExecuteAsync("listar_adjuntos", $"{{\"cerebro\":\"{libre.Slug}\"}}", lector, default)).IsError);

        // Escribir: el lector no puede; falta el motivo; el bloqueado es de solo lectura; el editor crea y edita.
        var crear = $"{{\"cerebro\":\"{libre.Slug}\",\"titulo\":\"Nueva\",\"cuerpo\":\"Ver [[Guia de curaciones]]\",\"motivo\":\"Prueba de MCP\"}}";
        Assert.True((await tools.ExecuteAsync("crear_nota", crear, lector, default)).IsError);
        Assert.True((await tools.ExecuteAsync("crear_nota", crear.Replace(",\"motivo\":\"Prueba de MCP\"", ""), editor, default)).IsError);
        var enBloqueado = await tools.ExecuteAsync("crear_nota", crear.Replace(libre.Slug, bloqueado.Slug), editor, default);
        Assert.True(enBloqueado.IsError);
        Assert.Contains("solo lectura", Json(enBloqueado).GetProperty("error").GetString());
        var editarBloqueado = await tools.ExecuteAsync("editar_nota", $"{{\"cerebro\":\"{bloqueado.Slug}\",\"titulo\":\"Norma\",\"cuerpo\":\"x\",\"motivo\":\"Prueba de MCP\"}}", editor, default);
        Assert.True(editarBloqueado.IsError);

        var creada = await tools.ExecuteAsync("crear_nota", crear, editor, default);
        Assert.False(creada.IsError, creada.Json);
        Assert.NotNull(creada.AuditAfter);
        var vieja = await tools.ExecuteAsync("editar_nota", $"{{\"cerebro\":\"{libre.Slug}\",\"titulo\":\"Nueva\",\"cuerpo\":\"otra\",\"version\":99,\"motivo\":\"Prueba de MCP\"}}", editor, default);
        Assert.True(vieja.IsError);
        var editada = await tools.ExecuteAsync("editar_nota", $"{{\"cerebro\":\"{libre.Slug}\",\"titulo\":\"Nueva\",\"nuevo_titulo\":\"Nueva renombrada\",\"motivo\":\"Prueba de MCP\"}}", editor, default);
        Assert.False(editada.IsError, editada.Json);
        var leida = await Consulta(_tenantA).VerNotaAsync(null, libre.Slug, "Nueva renombrada");
        Assert.Equal("Ver [[Guia de curaciones]]", leida!.Cuerpo);
        // Lo que cambia la IA queda en el historial con su origen y motivo.
        await using (var raw = CreateContext(null))
        {
            var version = await raw.CerebroNotaVersiones.IgnoreQueryFilters().SingleAsync(v => v.TenantId == _tenantA && v.Titulo == "Nueva");
            Assert.Equal(("ia", "Prueba de MCP"), (version.Origen, version.Motivo));
        }

        // Otro tenant no ve nada del A.
        var deB = Json(await Toolset(_tenantB).ExecuteAsync("buscar_notas", "{\"consulta\":\"curaciones\"}", ActorMcp(_tenantB, admin: true), default));
        Assert.Equal(0, deB.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Mcp_guia_visal_lista_temas_y_lee_la_copia_sembrada_o_la_plantilla()
    {
        var tema = "t" + Guid.NewGuid().ToString("N")[..8];
        var plantilla = new CerebroPlantilla { Nombre = "Guia " + tema, EsGuiaMcp = true, TemaGuia = tema, VersionPublicada = 1 };
        await using (var db = CreateContext(null))
        {
            db.CerebroPlantillas.Add(plantilla);
            db.CerebroPlantillaNotas.Add(new CerebroPlantillaNota { PlantillaId = plantilla.Id, Titulo = "00 - LEEME PRIMERO", TituloClave = "00 - leeme primero", Cuerpo = "Entrada de plantilla" });
            db.CerebroPlantillaNotas.Add(new CerebroPlantillaNota { PlantillaId = plantilla.Id, Titulo = "Formularios", TituloClave = "formularios", Cuerpo = "Como editar formularios" });
            await db.SaveChangesAsync();
        }
        var tools = Toolset(_tenantA);
        var actor = ActorMcp(_tenantA, admin: false);

        var temas = Json(await tools.ExecuteAsync("guia_visal", "{}", actor, default));
        Assert.Contains(temas.GetProperty("temas").EnumerateArray(), t => t.GetProperty("tema").GetString() == tema);

        // Sin copia sembrada: respaldo con la plantilla.
        var guia = Json(await tools.ExecuteAsync("guia_visal", $"{{\"tema\":\"{tema}\"}}", actor, default));
        Assert.Equal("plantilla", guia.GetProperty("fuente").GetString());
        Assert.Equal("Entrada de plantilla", guia.GetProperty("entrada").GetProperty("cuerpo").GetString());
        var parcial = Json(await tools.ExecuteAsync("guia_visal", $"{{\"tema\":\"{tema}\",\"nota\":\"formul\"}}", actor, default));
        Assert.Equal("Como editar formularios", parcial.GetProperty("cuerpo").GetString());

        // Con copia sembrada en la entidad: se lee la copia.
        var copia = await CerebroAsync(_tenantA, "Guia sembrada", ("00 - LEEME PRIMERO", "Entrada de la copia"));
        await using (var db = CreateContext(_tenantA))
        {
            var c = await db.Cerebros.SingleAsync(x => x.Id == copia.Id);
            c.PlantillaOrigenId = plantilla.Id;
            c.Bloqueado = true;
            await db.SaveChangesAsync();
        }
        var sembrada = Json(await tools.ExecuteAsync("guia_visal", $"{{\"tema\":\"{tema}\"}}", actor, default));
        Assert.Equal("cerebro", sembrada.GetProperty("fuente").GetString());
        Assert.Equal("Entrada de la copia", sembrada.GetProperty("entrada").GetProperty("cuerpo").GetString());
        Assert.True((await tools.ExecuteAsync("guia_visal", "{\"tema\":\"no-existe-xyz\"}", actor, default)).IsError);
    }

    [Fact]
    public async Task Plantilla_marcada_como_guia_mcp_valida_el_tema_audita_y_guia_visal_la_encuentra()
    {
        var actor = Guid.CreateVersion7();
        var plataforma = new CerebroPlantillaService(new Factory(this, null), new AuditWriter(CreateContext(null)),
            NullLogger<CerebroPlantillaService>.Instance);
        var tema = "g" + Guid.NewGuid().ToString("N")[..8];
        CerebroPlantillaEntrada Entrada(string nombre, bool guia, string? t)
            => new(nombre, null, null, null, true, CerebroPlantillaDestinos.Agencias, new[] { _tenantA }, guia, t);

        Assert.Equal(CerebroEstado.Invalid, (await plataforma.GuardarAsync(null, Entrada("Guia mala " + tema, true, "Tema Malo!"), actor)).Estado);
        var creada = await plataforma.GuardarAsync(null, Entrada("Guia " + tema, true, " " + tema.ToUpperInvariant() + " "), actor);
        Assert.True(creada.EsOk, creada.Mensaje);
        var resumen = (await plataforma.ObtenerAsync(creada.Valor))!.Plantilla;
        Assert.Equal((true, tema), (resumen.EsGuiaMcp, resumen.TemaGuia));

        // Tema repetido en otra guia vigente: conflicto. La misma plantilla se puede volver a guardar con su tema.
        Assert.Equal(CerebroEstado.Conflict, (await plataforma.GuardarAsync(null, Entrada("Otra " + tema, true, tema), actor)).Estado);
        Assert.True((await plataforma.GuardarAsync(creada.Valor, Entrada("Guia " + tema, true, tema), actor)).EsOk);
        // Sin la marca no se guarda tema (ni choca con la guia).
        var noGuia = await plataforma.GuardarAsync(null, Entrada("No guia " + tema, false, tema), actor);
        Assert.True(noGuia.EsOk, noGuia.Mensaje);
        Assert.Equal((false, (string?)null), ((await plataforma.ObtenerAsync(noGuia.Valor))!.Plantilla.EsGuiaMcp, (await plataforma.ObtenerAsync(noGuia.Valor))!.Plantilla.TemaGuia));

        Assert.True((await plataforma.GuardarNotaAsync(creada.Valor, null, "00 - LEEME PRIMERO", "Bienvenida " + tema, actor)).EsOk);
        var tools = Toolset(_tenantA);
        var lector = ActorMcp(_tenantA, admin: false);
        // Sin publicar, guia_visal no la ofrece.
        var antes = Json(await tools.ExecuteAsync("guia_visal", "{}", lector, default));
        Assert.DoesNotContain(antes.GetProperty("temas").EnumerateArray(), t => t.GetProperty("tema").GetString() == tema);

        Assert.True((await plataforma.PublicarAsync(creada.Valor, actor)).EsOk);
        var temas = Json(await tools.ExecuteAsync("guia_visal", "{}", lector, default));
        Assert.Contains(temas.GetProperty("temas").EnumerateArray(), t => t.GetProperty("tema").GetString() == tema);
        var guia = Json(await tools.ExecuteAsync("guia_visal", $"{{\"tema\":\"{tema}\"}}", lector, default));
        Assert.Equal("Bienvenida " + tema, guia.GetProperty("entrada").GetProperty("cuerpo").GetString());

        // Archivada, el tema queda libre para otra guia.
        Assert.True((await plataforma.ArchivarAsync(creada.Valor, actor)).EsOk);
        Assert.True((await plataforma.GuardarAsync(null, Entrada("Reemplazo " + tema, true, tema), actor)).EsOk);

        await using var raw = CreateContext(null);
        Assert.True(await raw.SuperAdminAuditLogs.AnyAsync(x => x.ActionName == "cerebro.plantilla.guia-mcp" && x.EntityId == creada.Valor));
    }

    // ------------------------------------------------------------------ infraestructura del test

    private async Task<Guid> AgenteAsync(Guid tenantId, string nombre, string prompt = "")
    {
        await using var db = CreateContext(tenantId);
        var agente = new AiAgent { Name = nombre, Provider = AiProvider.Claude, IsActive = true, SystemPrompt = prompt };
        db.AiAgents.Add(agente);
        await db.SaveChangesAsync();
        return agente.Id;
    }

    private async Task<Cerebro> CerebroAsync(Guid tenantId, string nombre, params (string Titulo, string Cuerpo)[] notas)
    {
        var actor = new CerebroActor(tenantId, _usuarioA, "Admin", PuedeEditar: true, EsAdmin: true);
        var (cerebros, notasSvc) = Servicios(tenantId);
        var creado = await cerebros.CrearAsync(nombre, null, null, actor);
        Assert.True(creado.EsOk, creado.Mensaje);
        foreach (var (titulo, cuerpo) in notas)
        {
            var n = await notasSvc.GuardarNotaAsync(creado.Valor!.Slug, null, titulo, cuerpo, null, actor);
            Assert.True(n.EsOk, n.Mensaje);
        }
        await using var db = CreateContext(tenantId);
        return await db.Cerebros.AsNoTracking().SingleAsync(c => c.Id == creado.Valor!.Id);
    }

    private async Task VincularAsync(Guid tenantId, Guid agentId, params (Cerebro Cerebro, string Modo, int Max)[] vinculos)
    {
        await using var db = CreateContext(tenantId);
        var orden = 0;
        foreach (var (c, modo, max) in vinculos)
        {
            db.AiAgentCerebros.Add(new AiAgentCerebro { AgentId = agentId, CerebroId = c.Id, Modo = modo, MaxTokensContexto = max, Orden = orden++ });
        }
        await db.SaveChangesAsync();
    }

    private (ICerebroService Cerebros, ICerebroNotasService Notas) Servicios(Guid tenantId)
    {
        var factory = new Factory(this, tenantId);
        var tenant = new FixedTenantContext(tenantId);
        var audit = new AuditWriter(CreateContext(tenantId));
        return (new CerebroService(factory, tenant, audit), new CerebroNotasService(factory, tenant, audit));
    }

    private CerebroConsultaService Consulta(Guid tenantId) => new(new Factory(this, tenantId));

    private AgenteCerebroService Vinculos(Guid tenantId)
        => new(new Factory(this, tenantId), new FixedTenantContext(tenantId), new AuditWriter(CreateContext(tenantId)));

    private (AiInferenceService Svc, CapturaIa Ia) Inferencia(Guid tenantId, bool conCerebros)
    {
        var factory = new Factory(this, tenantId);
        var ia = new CapturaIa();
        var svc = new AiInferenceService(factory, new SinCifrado(), ia, new AiUsageService(factory, new FixedTenantContext(tenantId)),
            conCerebros ? new CerebroConsultaService(factory) : null);
        return (svc, ia);
    }

    private VisalMcpToolset Toolset(Guid tenantId)
    {
        var factory = new Factory(this, tenantId);
        var tenant = new FixedTenantContext(tenantId);
        var audit = new AuditWriter(CreateContext(tenantId));
        // Formularios y snapshots no se usan en estas pruebas.
        return new VisalMcpToolset(factory, null!, null!, null!, new CerebroService(factory, tenant, audit),
            new CerebroNotasService(factory, tenant, audit), new CerebroConsultaService(factory));
    }

    private McpActor ActorMcp(Guid tenantId, bool admin, params string[] permisos)
        => new(Guid.NewGuid(), tenantId, Guid.NewGuid(), _usuarioA, "Usuario MCP", admin, new HashSet<string>(permisos, StringComparer.OrdinalIgnoreCase), null);

    private static JsonElement Json(McpToolResult r) => JsonDocument.Parse(r.Json).RootElement;

    private VisalDbContext CreateContext(Guid? tenantId)
    {
        var tenantContext = new FixedTenantContext(tenantId);
        var options = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(fx.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new AuditableTenantInterceptor(tenantContext, TimeProvider.System))
            .Options;
        return new VisalDbContext(options, tenantContext);
    }

    private sealed class FixedTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }

    private sealed class Factory(CerebrosConsultaPgTests owner, Guid? tenantId) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.CreateContext(tenantId);
    }

    /// <summary>Proveedor de IA FALSO: guarda el system prompt y responde fijo (nunca sale a la red).</summary>
    private sealed class CapturaIa : IAiProviderClient
    {
        public string? UltimoSystemPrompt { get; private set; }

        public Task<AiChatResult> CompleteAsync(AiProvider provider, string apiKey, string? baseUrl, string model, string systemPrompt,
            IReadOnlyList<AiChatTurn> turns, CancellationToken cancellationToken = default)
        {
            UltimoSystemPrompt = systemPrompt;
            return Task.FromResult(new AiChatResult(true, "Respuesta de prueba", null, 50, 10));
        }

        public Task<AiModelsResult> ListModelsAsync(AiProvider provider, string apiKey, string? baseUrl, CancellationToken cancellationToken = default)
            => Task.FromResult(new AiModelsResult(true, Array.Empty<string>(), null));
    }

    private sealed class SinCifrado : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext;
        public string Unprotect(string ciphertext) => ciphertext;
    }
}
