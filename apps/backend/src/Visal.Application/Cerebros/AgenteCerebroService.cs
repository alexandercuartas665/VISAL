using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Cerebros;

/// <summary>Cerebro vinculado a un agente de IA (editor de agentes).</summary>
/// <param name="Archivado">El cerebro fue archivado: el vinculo queda pero no se consulta (quitalo o restaura el cerebro).</param>
public sealed record AgenteCerebroDto(Guid CerebroId, string Slug, string Nombre, string Modo, int MaxTokensContexto, int Orden,
    bool Archivado, bool Bloqueado);

/// <summary>Vinculo pedido desde el editor (el orden es el de la lista).</summary>
public sealed record AgenteCerebroEntrada(Guid CerebroId, string Modo, int MaxTokensContexto);

/// <summary>Cerebro vigente de la entidad que se puede vincular a un agente.</summary>
public sealed record CerebroOpcionDto(Guid Id, string Slug, string Nombre, bool Bloqueado);

/// <summary>
/// IMP-150: que cerebros consulta cada agente de IA (tabla ai_agent_cerebros) y como: "contexto" (se inyectan notas
/// relevantes en el prompt hasta MaxTokensContexto), "herramientas" (el agente las busca/lee con herramientas) o
/// "ambos". El permiso lo da la pagina de agentes (menu "agentes-ia", el mismo que edita el agente). Contexto corto
/// por operacion; todo tenant-scoped por el filtro global y auditado ("ai-agent.cerebros").
/// </summary>
public interface IAgenteCerebroService
{
    Task<IReadOnlyList<AgenteCerebroDto>> ListarAsync(Guid agentId, CancellationToken ct = default);

    /// <summary>Cerebros NO archivados de la entidad actual.</summary>
    Task<IReadOnlyList<CerebroOpcionDto>> ListarDisponiblesAsync(CancellationToken ct = default);

    /// <summary>Reemplaza el conjunto de cerebros del agente por <paramref name="items"/> (en ese orden).</summary>
    Task<CerebroResultado<IReadOnlyList<AgenteCerebroDto>>> GuardarAsync(Guid agentId, IReadOnlyList<AgenteCerebroEntrada> items,
        Guid actorUserId, CancellationToken ct = default);
}

public sealed class AgenteCerebroService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit) : IAgenteCerebroService
{
    public const int MinTokens = 500;
    public const int MaxTokens = 30_000;
    public const int MaxCerebrosPorAgente = 20;

    public async Task<IReadOnlyList<AgenteCerebroDto>> ListarAsync(Guid agentId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await ListarAsync(db, agentId, ct);
    }

    public async Task<IReadOnlyList<CerebroOpcionDto>> ListarDisponiblesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.Cerebros.AsNoTracking()
            .Where(c => c.ArchivadoEn == null)
            .OrderBy(c => c.Nombre).ThenBy(c => c.Id)
            .Select(c => new CerebroOpcionDto(c.Id, c.Slug, c.Nombre, c.Bloqueado))
            .ToListAsync(ct);
    }

    public async Task<CerebroResultado<IReadOnlyList<AgenteCerebroDto>>> GuardarAsync(Guid agentId, IReadOnlyList<AgenteCerebroEntrada> items,
        Guid actorUserId, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tenantId) { return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.Forbidden("No hay una entidad activa."); }
        items ??= Array.Empty<AgenteCerebroEntrada>();
        if (items.Count > MaxCerebrosPorAgente)
        {
            return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.Invalid($"Un agente puede consultar hasta {MaxCerebrosPorAgente} cerebros.");
        }
        if (items.Select(i => i.CerebroId).Distinct().Count() != items.Count)
        {
            return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.Invalid("Un cerebro esta repetido en la lista.");
        }
        foreach (var i in items)
        {
            if (!AiAgentCerebroModos.EsValido(i.Modo))
            {
                return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.Invalid("El modo debe ser contexto, herramientas o ambos.");
            }
            if (i.MaxTokensContexto < MinTokens || i.MaxTokensContexto > MaxTokens)
            {
                return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.Invalid($"El limite de tokens debe estar entre {MinTokens:N0} y {MaxTokens:N0}.");
            }
        }

        using var db = dbFactory.Create();
        // El filtro global impide vincular un agente o un cerebro de otra entidad aunque se conozca su id.
        var agente = await db.AiAgents.AsNoTracking().Where(a => a.Id == agentId).Select(a => new { a.Id, a.Name }).FirstOrDefaultAsync(ct);
        if (agente is null) { return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.NotFound("El agente no existe."); }

        var actuales = await db.AiAgentCerebros.Where(v => v.AgentId == agentId).ToListAsync(ct);
        var nuevosIds = items.Select(i => i.CerebroId).Where(id => actuales.All(a => a.CerebroId != id)).ToList();
        if (nuevosIds.Count > 0)
        {
            var validos = await db.Cerebros.AsNoTracking().Where(c => nuevosIds.Contains(c.Id) && c.ArchivadoEn == null).Select(c => c.Id).ToListAsync(ct);
            if (validos.Count != nuevosIds.Count)
            {
                return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.NotFound("Alguno de los cerebros no existe o esta archivado.");
            }
        }

        var antes = await ListarAsync(db, agentId, ct);
        db.AiAgentCerebros.RemoveRange(actuales.Where(a => items.All(i => i.CerebroId != a.CerebroId)));
        for (var orden = 0; orden < items.Count; orden++)
        {
            var i = items[orden];
            var v = actuales.FirstOrDefault(a => a.CerebroId == i.CerebroId);
            if (v is null)
            {
                db.AiAgentCerebros.Add(new AiAgentCerebro
                {
                    TenantId = tenantId,
                    AgentId = agentId,
                    CerebroId = i.CerebroId,
                    Modo = i.Modo,
                    MaxTokensContexto = i.MaxTokensContexto,
                    Orden = orden
                });
                continue;
            }
            v.Modo = i.Modo;
            v.MaxTokensContexto = i.MaxTokensContexto;
            v.Orden = orden;
        }

        audit.Write(db, actorUserId, "ai-agent.cerebros", nameof(AiAgent), agentId,
            previousValue: new { cerebros = antes.Select(a => new { a.Slug, a.Modo, a.MaxTokensContexto }) },
            newValue: new { agente = agente.Name, cerebros = items.Select(i => new { i.CerebroId, i.Modo, i.MaxTokensContexto }) },
            tenantId: tenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.Conflict("Otra persona cambio los cerebros del agente. Recarga e intenta de nuevo.");
        }
        return CerebroResultado<IReadOnlyList<AgenteCerebroDto>>.Ok(await ListarAsync(db, agentId, ct));
    }

    private static async Task<IReadOnlyList<AgenteCerebroDto>> ListarAsync(IApplicationDbContext db, Guid agentId, CancellationToken ct)
        => await (from v in db.AiAgentCerebros.AsNoTracking()
                  where v.AgentId == agentId
                  join c in db.Cerebros.AsNoTracking() on v.CerebroId equals c.Id
                  orderby v.Orden, c.Nombre
                  select new AgenteCerebroDto(c.Id, c.Slug, c.Nombre, v.Modo, v.MaxTokensContexto, v.Orden, c.ArchivadoEn != null, c.Bloqueado))
            .ToListAsync(ct);
}
