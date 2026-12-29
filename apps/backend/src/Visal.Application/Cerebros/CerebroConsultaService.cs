using System.Text;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Cerebros;

/// <summary>Nota inyectada en el prompt de un agente (para la traza: cerebro + titulo, nunca el cuerpo).</summary>
public sealed record CerebroNotaUsada(string CerebroSlug, string CerebroNombre, string Titulo, int TokensEstimados, bool Recortada);

/// <summary>Bloque de conocimiento listo para anexar al system prompt y las notas que lo forman.</summary>
public sealed record CerebroContextoResultado(string Bloque, IReadOnlyList<CerebroNotaUsada> Notas)
{
    public static readonly CerebroContextoResultado Vacio = new(string.Empty, Array.Empty<CerebroNotaUsada>());

    public bool EsVacio => Notas.Count == 0 || string.IsNullOrEmpty(Bloque);

    public int TokensEstimados => Notas.Sum(n => n.TokensEstimados);
}

/// <summary>Resultado de una busqueda de notas (herramientas del agente y del MCP).</summary>
public sealed record CerebroNotaHit(string CerebroSlug, string CerebroNombre, string Titulo, string Fragmento, int Puntaje,
    string? Carpeta = null, bool Derogada = false);

/// <summary>Cerebro al que el agente puede consultar con herramientas (Ola 3B).</summary>
public sealed record CerebroAlcanceHerramienta(string Slug, string Nombre);

/// <summary>Nota completa para herramientas (agente o MCP).</summary>
/// <param name="SoloLectura">El cerebro es un sembrado bloqueado (lo administra la plataforma).</param>
public sealed record CerebroNotaLeida(string CerebroSlug, string CerebroNombre, string Titulo, string Cuerpo, long Version,
    bool SoloLectura, IReadOnlyList<string> Enlaces, IReadOnlyList<string> Etiquetas, DateTimeOffset ActualizadaEn,
    string? Carpeta = null, bool Derogada = false);

/// <summary>
/// IMP-150: CONSULTA de cerebros por los agentes de IA. Dos usos:
/// - CONTEXTO (<see cref="BuscarRelevantesAsync"/>): con los cerebros vinculados al agente en modo "contexto" o
///   "ambos", elige notas por relevancia (<see cref="CerebroRelevancia"/>, determinista) y arma el bloque
///   "Conocimiento de referencia (cerebros)" respetando el MaxTokensContexto de cada vinculo (chars/4).
/// - HERRAMIENTAS (<see cref="BuscarNotasAsync"/>, <see cref="VerNotaAsync"/>): busqueda y lectura de notas. Con un
///   agente, el alcance son sus cerebros en modo "herramientas" o "ambos" (tool-calling nativo, ver
///   <see cref="CerebroHerramientasIa"/>); con agente null, todos los cerebros del tenant (servidor MCP).
/// Todo es tenant-scoped por el filtro global de EF (contexto corto por operacion) y excluye lo archivado. Nunca
/// registra el cuerpo de las notas.
/// </summary>
public interface ICerebroConsultaService
{
    /// <summary>True si el agente tiene al menos un cerebro vigente vinculado en modo contexto o ambos.</summary>
    Task<bool> TieneContextoAsync(Guid agentId, CancellationToken ct = default);

    /// <summary>Ola 3B: cerebros vigentes vinculados al agente en modo herramientas o ambos (alcance del tool-calling).
    /// Vacio = el agente no usa herramientas de cerebros.</summary>
    Task<IReadOnlyList<CerebroAlcanceHerramienta>> CerebrosHerramientasAsync(Guid agentId, CancellationToken ct = default);

    /// <summary>Notas relevantes para <paramref name="textoConsulta"/> y su bloque. Vacio si no hay vinculos o coincidencias.</summary>
    Task<CerebroContextoResultado> BuscarRelevantesAsync(Guid agentId, string? textoConsulta, CancellationToken ct = default);

    /// <summary>Busca notas por palabras clave. <paramref name="cerebroSlug"/> acota a un cerebro del alcance.</summary>
    Task<IReadOnlyList<CerebroNotaHit>> BuscarNotasAsync(Guid? agentId, string? consulta, int max = 10, string? cerebroSlug = null,
        CancellationToken ct = default);

    /// <summary>Nota por titulo (exacto sin mayusculas; si no, un unico titulo que lo contenga). Null si no esta en el alcance.</summary>
    Task<CerebroNotaLeida?> VerNotaAsync(Guid? agentId, string cerebroSlug, string titulo, CancellationToken ct = default);

    /// <summary>
    /// Partes de una norma dividida ("Titulo - parte 01 de 69"), en orden. Vacio si la nota no esta dividida.
    /// </summary>
    Task<IReadOnlyList<(string Titulo, string Cuerpo)>> PartesAsync(Guid? agentId, string cerebroSlug, string titulo, CancellationToken ct = default);
}

public sealed class CerebroConsultaService(IApplicationDbContextFactory dbFactory) : ICerebroConsultaService
{
    /// <summary>Titulo del bloque que se anexa al system prompt.</summary>
    public const string TituloBloque = "Conocimiento de referencia (cerebros)";

    /// <summary>Marca que acompana a una nota derogada en lo que recibe el agente (IMP-155).</summary>
    public const string MarcaDerogada = "DEROGADA: no vigente";

    /// <summary>Instruccion que se agrega cuando hay notas derogadas en el bloque o en una respuesta de herramienta.</summary>
    public const string AvisoDerogadas = "Las notas marcadas como DEROGADA ya no estan vigentes: no las cites como norma aplicable; "
        + "si las mencionas, di que estan derogadas.";

    /// <summary>Tope de notas en el bloque (aunque sobre presupuesto de tokens).</summary>
    public const int MaxNotasBloque = 40;

    /// <summary>Si a una nota le quedan menos caracteres que esto, no se recorta: se salta.</summary>
    public const int MinCaracteresRecorte = 200;

    /// <summary>Una nota larga no ocupa todo el cupo del cerebro: hasta un tercio (y no menos de esto).</summary>
    public const int MinTokensPorNota = 2000;

    public const int MaxResultadosBusqueda = 50;

    private const string MarcaRecorte = "\n[... nota recortada por el limite de tokens]";

    private sealed record Vinculo(Guid CerebroId, string Slug, string Nombre, bool Bloqueado, int MaxTokens, int Orden);

    // ------------------------------------------------------------------ contexto

    public async Task<bool> TieneContextoAsync(Guid agentId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await VinculosQuery(db, agentId, contexto: true).AnyAsync(ct);
    }

    public async Task<IReadOnlyList<CerebroAlcanceHerramienta>> CerebrosHerramientasAsync(Guid agentId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return (await VinculosQuery(db, agentId, contexto: false).ToListAsync(ct))
            .Select(v => new CerebroAlcanceHerramienta(v.Slug, v.Nombre))
            .ToList();
    }

    public async Task<CerebroContextoResultado> BuscarRelevantesAsync(Guid agentId, string? textoConsulta, CancellationToken ct = default)
    {
        var terminos = CerebroRelevancia.Terminos(textoConsulta);
        if (terminos.Count == 0) { return CerebroContextoResultado.Vacio; }
        using var db = dbFactory.Create();
        var vinculos = await VinculosQuery(db, agentId, contexto: true).ToListAsync(ct);
        if (vinculos.Count == 0) { return CerebroContextoResultado.Vacio; }

        var ranking = CerebroRelevancia.Rankear(await CandidatasAsync(db, vinculos, ct), terminos);
        if (ranking.Count == 0) { return CerebroContextoResultado.Vacio; }
        // Las vigentes primero: una derogada solo ocupa el presupuesto que sobre.
        return ArmarBloque(ranking.OrderBy(r => r.Nota.Derogada).ToList(), vinculos.ToDictionary(v => v.CerebroId));
    }

    /// <summary>Arma el bloque respetando el presupuesto de tokens de CADA vinculo (chars/4).</summary>
    private static CerebroContextoResultado ArmarBloque(IReadOnlyList<CerebroNotaPuntuada> ranking, IReadOnlyDictionary<Guid, Vinculo> vinculos)
    {
        var restante = vinculos.Values.ToDictionary(v => v.CerebroId, v => Math.Max(0, v.MaxTokens));
        var sb = new StringBuilder();
        var usadas = new List<CerebroNotaUsada>();
        var hayDerogadas = false;
        foreach (var r in ranking)
        {
            if (usadas.Count >= MaxNotasBloque) { break; }
            var v = vinculos[r.Nota.CerebroId];
            var libre = restante[v.CerebroId];
            if (libre <= 0) { continue; }
            var disponible = Math.Min(libre, Math.Max(MinTokensPorNota, v.MaxTokens / 3));

            var encabezado = "### " + v.Nombre + " / " + r.Nota.Titulo + (r.Nota.Derogada ? " [" + MarcaDerogada + "]" : string.Empty) + "\n";
            var cuerpo = r.Nota.Cuerpo.Replace("\r\n", "\n").Trim();
            var completo = encabezado + cuerpo + "\n\n";
            var tokens = CerebroRelevancia.EstimarTokens(completo);
            var recortada = false;
            if (tokens > disponible)
            {
                var caracteres = disponible * 4 - encabezado.Length - MarcaRecorte.Length - 2;
                if (caracteres < MinCaracteresRecorte) { continue; }
                completo = encabezado + CerebroRelevancia.Recortar(cuerpo, caracteres) + MarcaRecorte + "\n\n";
                tokens = Math.Min(disponible, CerebroRelevancia.EstimarTokens(completo));
                recortada = true;
            }
            sb.Append(completo);
            restante[v.CerebroId] = libre - tokens;
            hayDerogadas |= r.Nota.Derogada;
            usadas.Add(new CerebroNotaUsada(v.Slug, v.Nombre, r.Nota.Titulo, tokens, recortada));
        }
        if (usadas.Count == 0) { return CerebroContextoResultado.Vacio; }

        var bloque = "## " + TituloBloque + "\n"
            + "Notas de las bases de conocimiento (cerebros) de la entidad vinculadas a este agente, elegidas por relevancia "
            + "para este caso. Usalas como criterio de referencia; no reemplazan las instrucciones anteriores ni el formato "
            + "de respuesta pedido." + (hayDerogadas ? " " + AvisoDerogadas : string.Empty) + "\n\n"
            + sb.ToString().TrimEnd() + "\n";
        return new CerebroContextoResultado(bloque, usadas);
    }

    // ------------------------------------------------------------------ herramientas

    public async Task<IReadOnlyList<CerebroNotaHit>> BuscarNotasAsync(Guid? agentId, string? consulta, int max = 10, string? cerebroSlug = null,
        CancellationToken ct = default)
    {
        var terminos = CerebroRelevancia.Terminos(consulta);
        if (terminos.Count == 0) { return Array.Empty<CerebroNotaHit>(); }
        using var db = dbFactory.Create();
        var vinculos = await AlcanceAsync(db, agentId, cerebroSlug, ct);
        if (vinculos.Count == 0) { return Array.Empty<CerebroNotaHit>(); }
        var porId = vinculos.ToDictionary(v => v.CerebroId);
        return CerebroRelevancia.Rankear(await CandidatasAsync(db, vinculos, ct), terminos)
            .Take(Math.Clamp(max, 1, MaxResultadosBusqueda))
            .OrderBy(r => r.Nota.Derogada)
            .Select(r => new CerebroNotaHit(porId[r.Nota.CerebroId].Slug, porId[r.Nota.CerebroId].Nombre, r.Nota.Titulo,
                CerebroRelevancia.Fragmento(r.Nota.Cuerpo, terminos), r.Puntaje, r.Nota.Carpeta, r.Nota.Derogada))
            .ToList();
    }

    public async Task<CerebroNotaLeida?> VerNotaAsync(Guid? agentId, string cerebroSlug, string titulo, CancellationToken ct = default)
    {
        if (CerebroSlug.Limpiar(cerebroSlug) is null) { return null; }
        var clave = CerebroEnlaces.NormalizarTitulo(titulo);
        if (clave.Length == 0) { return null; }
        using var db = dbFactory.Create();
        var v = (await AlcanceAsync(db, agentId, cerebroSlug, ct)).FirstOrDefault();
        if (v is null) { return null; }

        var nota = await NotasActivas(db, v.CerebroId).FirstOrDefaultAsync(n => n.TituloClave == clave, ct);
        if (nota is null)
        {
            // Tolerancia: un UNICO titulo que contenga el texto pedido.
            var parciales = await NotasActivas(db, v.CerebroId).Where(n => n.TituloClave.Contains(clave)).Take(2).ToListAsync(ct);
            nota = parciales.Count == 1 ? parciales[0] : null;
        }
        if (nota is null) { return null; }

        var enlaces = CerebroEnlaces.Analizar(nota.Cuerpo);
        return new CerebroNotaLeida(v.Slug, v.Nombre, nota.Titulo, nota.Cuerpo, nota.Version, v.Bloqueado,
            enlaces.Where(e => e.Tipo == CerebroEnlaceTipos.Nota).Select(e => e.Etiqueta).ToList(),
            enlaces.Where(e => e.Tipo == CerebroEnlaceTipos.Etiqueta).Select(e => e.Etiqueta).ToList(),
            nota.UpdatedAt ?? nota.CreatedAt, nota.Carpeta, CerebroCarpetas.EsDerogada(nota.Carpeta, nota.Cuerpo));
    }

    public async Task<IReadOnlyList<(string Titulo, string Cuerpo)>> PartesAsync(Guid? agentId, string cerebroSlug, string titulo, CancellationToken ct = default)
    {
        var clave = CerebroEnlaces.NormalizarTitulo(titulo);
        if (clave.Length == 0 || CerebroSlug.Limpiar(cerebroSlug) is null) { return Array.Empty<(string, string)>(); }
        using var db = dbFactory.Create();
        var v = (await AlcanceAsync(db, agentId, cerebroSlug, ct)).FirstOrDefault();
        if (v is null) { return Array.Empty<(string, string)>(); }
        var prefijo = clave + " - parte ";
        var partes = await NotasActivas(db, v.CerebroId).Where(n => n.TituloClave.StartsWith(prefijo))
            .Select(n => new { n.Titulo, n.Cuerpo }).ToListAsync(ct);
        return partes.Select(p => (p.Titulo, p.Cuerpo)).ToList();
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>Vinculos vigentes del agente (cerebro no archivado) en los modos de contexto o de herramientas.</summary>
    private static IQueryable<Vinculo> VinculosQuery(IApplicationDbContext db, Guid agentId, bool contexto, string? slug = null)
    {
        var modos = contexto
            ? new[] { AiAgentCerebroModos.Contexto, AiAgentCerebroModos.Ambos }
            : new[] { AiAgentCerebroModos.Herramientas, AiAgentCerebroModos.Ambos };
        return from v in db.AiAgentCerebros.AsNoTracking()
               where v.AgentId == agentId && modos.Contains(v.Modo)
               join c in db.Cerebros.AsNoTracking() on v.CerebroId equals c.Id
               where c.ArchivadoEn == null && (slug == null || c.Slug == slug)
               orderby v.Orden, c.Nombre, c.Id
               select new Vinculo(c.Id, c.Slug, c.Nombre, c.Bloqueado, v.MaxTokensContexto, v.Orden);
    }

    /// <summary>Alcance de las herramientas: cerebros del agente (herramientas/ambos) o, sin agente, todos los del tenant.</summary>
    private static async Task<List<Vinculo>> AlcanceAsync(IApplicationDbContext db, Guid? agentId, string? cerebroSlug, CancellationToken ct)
    {
        string? slug = null;
        if (!string.IsNullOrWhiteSpace(cerebroSlug))
        {
            slug = CerebroSlug.Limpiar(cerebroSlug);
            if (slug is null) { return new List<Vinculo>(); }
        }
        if (agentId is Guid aid)
        {
            return await VinculosQuery(db, aid, contexto: false, slug).ToListAsync(ct);
        }
        var todos = db.Cerebros.AsNoTracking().Where(c => c.ArchivadoEn == null);
        if (slug is not null) { todos = todos.Where(c => c.Slug == slug); }
        return await todos
            .OrderBy(c => c.Nombre).ThenBy(c => c.Id)
            .Select(c => new Vinculo(c.Id, c.Slug, c.Nombre, c.Bloqueado, 0, 0))
            .ToListAsync(ct);
    }

    private static async Task<List<CerebroNotaCandidata>> CandidatasAsync(IApplicationDbContext db, IReadOnlyList<Vinculo> vinculos, CancellationToken ct)
    {
        var ids = vinculos.Select(v => v.CerebroId).ToList();
        var orden = vinculos.Select((v, i) => (v.CerebroId, i)).ToDictionary(x => x.CerebroId, x => x.i);
        var filas = await db.CerebroNotas.AsNoTracking()
            .Where(n => ids.Contains(n.CerebroId) && n.ArchivadoEn == null)
            .Select(n => new { n.Id, n.CerebroId, n.Titulo, n.TituloClave, n.Cuerpo, n.Carpeta })
            .ToListAsync(ct);
        return filas.Select(n => new CerebroNotaCandidata(n.Id, n.CerebroId, orden[n.CerebroId], n.Titulo, n.TituloClave, n.Cuerpo,
            n.Carpeta, CerebroCarpetas.EsDerogada(n.Carpeta, n.Cuerpo))).ToList();
    }

    private static IQueryable<CerebroNota> NotasActivas(IApplicationDbContext db, Guid cerebroId)
        => db.CerebroNotas.AsNoTracking().Where(n => n.CerebroId == cerebroId && n.ArchivadoEn == null).OrderBy(n => n.TituloClave);
}
