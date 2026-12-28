using Microsoft.EntityFrameworkCore;
using Visal.Application.Cerebros;
using Visal.Domain.Entities;

namespace Visal.Application.Mcp;

/// <summary>
/// IMP-150: herramientas de CEREBROS (bases de conocimiento tipo Obsidian). Lectura con el permiso "cerebros";
/// crear/editar notas con "cerebros.editar" (o admin) y solo en cerebros NO bloqueados: la escritura pasa por
/// ICerebroNotasService, que aplica el candado de los sembrados, la version optimista y la auditoria. La guia de uso
/// (guia_visal) sale de la copia sembrada en la entidad de un cerebro plantilla marcado como guia MCP (respaldo: la
/// plantilla publicada). Todo tenant-scoped por el filtro global de EF.
/// </summary>
public sealed partial class VisalMcpToolset
{
    private const string ArgCerebro = "\"cerebro\":{\"type\":\"string\",\"description\":\"Slug del cerebro (listar_cerebros)\"}";

    /// <summary>Tope para devolver una imagen adjunta en base64 (mas grande: solo metadatos).</summary>
    public const int MaxBytesAdjuntoBase64 = 1024 * 1024;

    /// <summary>Titulo de la nota de entrada de una guia (se compara normalizado).</summary>
    public const string TituloEntradaGuia = "00 - LEEME PRIMERO";

    private IEnumerable<Herramienta> HerramientasCerebros()
    {
        yield return new Herramienta(new McpToolSpec("listar_cerebros",
            "Lista los cerebros (bases de conocimiento de notas enlazadas) de la entidad: slug, nombre, categoria, numero de notas y si es de solo lectura (sembrado por la plataforma).",
            """{"type":"object","properties":{"buscar":{"type":"string","description":"Texto en el nombre o la descripcion"}}}""",
            ReadOnly: true), PermisoCerebros, ListarCerebrosAsync);

        yield return new Herramienta(new McpToolSpec("buscar_notas",
            "Busca notas por palabras clave (sin tildes ni mayusculas; pesa mas el titulo y las #etiquetas) en todos los cerebros o en uno. Devuelve titulo, cerebro y un fragmento.",
            "{\"type\":\"object\",\"properties\":{\"consulta\":{\"type\":\"string\"}," + ArgCerebro + ",\"limite\":{\"type\":\"integer\"}},\"required\":[\"consulta\"]}",
            ReadOnly: true), PermisoCerebros, BuscarNotasCerebroAsync);

        yield return new Herramienta(new McpToolSpec("ver_nota",
            "Lee una nota completa (markdown) por su titulo, con sus enlaces [[...]] y #etiquetas. Acepta un titulo parcial si es unico.",
            "{\"type\":\"object\",\"properties\":{" + ArgCerebro + ",\"titulo\":{\"type\":\"string\"}},\"required\":[\"cerebro\",\"titulo\"]}",
            ReadOnly: true), PermisoCerebros, VerNotaCerebroAsync);

        yield return new Herramienta(new McpToolSpec("grafo_cerebro",
            "Resumen del grafo del cerebro: notas, etiquetas y notas enlazadas que aun no existen, con sus conexiones.",
            "{\"type\":\"object\",\"properties\":{" + ArgCerebro + "},\"required\":[\"cerebro\"]}",
            ReadOnly: true), PermisoCerebros, GrafoCerebroAsync);

        yield return new Herramienta(new McpToolSpec("listar_adjuntos",
            "Adjuntos (imagenes y PDF) del cerebro con su tamano y las notas que los embeben.",
            "{\"type\":\"object\",\"properties\":{" + ArgCerebro + "},\"required\":[\"cerebro\"]}",
            ReadOnly: true), PermisoCerebros, ListarAdjuntosCerebroAsync);

        yield return new Herramienta(new McpToolSpec("ver_adjunto",
            "Metadatos de un adjunto del cerebro. Las imagenes de hasta 1 MB vienen en base64; los PDF y las imagenes mas grandes solo traen metadatos (abrelos en VISAL).",
            "{\"type\":\"object\",\"properties\":{" + ArgCerebro + ",\"nombre\":{\"type\":\"string\"}},\"required\":[\"cerebro\",\"nombre\"]}",
            ReadOnly: true), PermisoCerebros, VerAdjuntoCerebroAsync);

        yield return new Herramienta(new McpToolSpec("crear_nota",
            "Crea una nota markdown en un cerebro que NO sea de solo lectura. Usa [[Titulo]] para enlazar otras notas y #etiqueta para clasificar.",
            "{\"type\":\"object\",\"properties\":{" + ArgCerebro + ",\"titulo\":{\"type\":\"string\"},\"cuerpo\":{\"type\":\"string\"},\"carpeta\":{\"type\":\"string\",\"description\":\"Carpeta con / (ej. Normas/2025). Vacia = raiz\"}," + ArgMotivo + "},\"required\":[\"cerebro\",\"titulo\",\"cuerpo\",\"motivo\"]}",
            ReadOnly: false), PermisoCerebrosEditar, CrearNotaCerebroAsync);

        yield return new Herramienta(new McpToolSpec("editar_nota",
            "Edita una nota de un cerebro que NO sea de solo lectura: cambia el cuerpo y/o el titulo (al renombrar se reescriben los [[...]] de las demas notas). Pasa la version leida con ver_nota para no pisar cambios ajenos.",
            "{\"type\":\"object\",\"properties\":{" + ArgCerebro + ",\"titulo\":{\"type\":\"string\",\"description\":\"Titulo actual\"},\"nuevo_titulo\":{\"type\":\"string\"},\"cuerpo\":{\"type\":\"string\",\"description\":\"Cuerpo completo nuevo (si no viene, se conserva)\"},\"version\":{\"type\":\"integer\"}," + ArgMotivo + "},\"required\":[\"cerebro\",\"titulo\",\"motivo\"]}",
            ReadOnly: false), PermisoCerebrosEditar, EditarNotaCerebroAsync);

        yield return new Herramienta(new McpToolSpec("guia_visal",
            "Guia de uso de VISAL para IAs conectadas (publicada por la plataforma). Sin 'tema' lista los temas disponibles; con 'tema' devuelve la nota de entrada y los titulos; con 'nota' devuelve esa nota.",
            """{"type":"object","properties":{"tema":{"type":"string","description":"Tema de la guia (ej. general)"},"nota":{"type":"string","description":"Titulo de una nota de la guia"}}}""",
            ReadOnly: true), null, GuiaVisalAsync);
    }

    // ---------------------------------------------------------------------------------------------

    private static CerebroActor ActorCerebro(McpActor actor)
        => new(actor.TenantId, actor.PlatformUserId, actor.Nombre, actor.Puede(PermisoCerebrosEditar), actor.EsAdmin);

    private static string SlugObligatorio(Args a)
        => CerebroSlug.Limpiar(a.TextoObligatorio("cerebro")) ?? throw new ArgumentException("'cerebro' no es un slug valido (usa listar_cerebros).");

    private async Task<McpToolResult> ListarCerebrosAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var lista = await cerebros.ListarAsync(a.Texto("buscar"), null, ct);
        return Ok(new
        {
            total = lista.Count,
            cerebros = lista.Select(c => new
            {
                slug = c.Slug, nombre = c.Nombre, descripcion = c.Descripcion, categoria = c.CategoriaNombre, notas = c.Notas,
                solo_lectura = c.Bloqueado, actualizado = c.ActualizadoEn
            })
        });
    }

    private async Task<McpToolResult> BuscarNotasCerebroAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var consulta = a.TextoObligatorio("consulta");
        string? slug = null;
        if (a.Texto("cerebro") is not null) { slug = SlugObligatorio(a); }
        var hits = await cerebroConsulta.BuscarNotasAsync(null, consulta, Math.Clamp(a.Entero("limite") ?? 10, 1, CerebroConsultaService.MaxResultadosBusqueda), slug, ct);
        return Ok(new
        {
            total = hits.Count,
            notas = hits.Select(h => new { cerebro = h.CerebroSlug, cerebro_nombre = h.CerebroNombre, titulo = h.Titulo, carpeta = h.Carpeta, estado = h.Derogada ? CerebroConsultaService.MarcaDerogada : null, fragmento = h.Fragmento, puntaje = h.Puntaje }),
            aviso = hits.Count == 0 ? "Sin coincidencias. Prueba otras palabras (sin articulos ni conectores) o lista las notas con grafo_cerebro."
                : hits.Any(h => h.Derogada) ? CerebroConsultaService.AvisoDerogadas : null
        });
    }

    private async Task<McpToolResult> VerNotaCerebroAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var slug = SlugObligatorio(a);
        var titulo = a.TextoObligatorio("titulo");
        var nota = await cerebroConsulta.VerNotaAsync(null, slug, titulo, ct);
        if (nota is null) { return Error($"No hay una nota '{titulo}' en el cerebro '{slug}' (o el titulo parcial coincide con varias). Usa buscar_notas."); }
        return Ok(new
        {
            cerebro = nota.CerebroSlug, cerebro_nombre = nota.CerebroNombre, titulo = nota.Titulo, version = nota.Version,
            solo_lectura = nota.SoloLectura, actualizada = nota.ActualizadaEn, enlaces = nota.Enlaces, etiquetas = nota.Etiquetas,
            carpeta = nota.Carpeta, estado = nota.Derogada ? CerebroConsultaService.MarcaDerogada : null,
            aviso = nota.Derogada ? CerebroConsultaService.AvisoDerogadas : null, cuerpo = nota.Cuerpo
        });
    }

    private async Task<McpToolResult> GrafoCerebroAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var slug = SlugObligatorio(a);
        var g = await cerebroNotas.ObtenerGrafoAsync(slug, ct);
        if (g is null) { return Error($"No existe el cerebro '{slug}'."); }
        const int maxNodos = 400, maxAristas = 800;
        var etiqueta = g.Nodos.ToDictionary(n => n.Id, n => n.Etiqueta, StringComparer.Ordinal);
        return Ok(new
        {
            cerebro = slug,
            notas = g.Nodos.Count(n => n.Tipo == CerebroEnlaceTipos.Nota),
            etiquetas = g.Nodos.Count(n => n.Tipo == CerebroEnlaceTipos.Etiqueta),
            faltantes = g.Nodos.Count(n => n.Tipo == "missing"),
            conexiones = g.Aristas.Count,
            nodos = g.Nodos.OrderByDescending(n => n.Grado).ThenBy(n => n.Etiqueta, StringComparer.OrdinalIgnoreCase).Take(maxNodos)
                .Select(n => new { tipo = n.Tipo == "missing" ? "faltante" : n.Tipo == CerebroEnlaceTipos.Nota ? "nota" : "etiqueta", n.Etiqueta, n.Carpeta, conexiones = n.Grado }),
            aristas = g.Aristas.Take(maxAristas).Select(e => new { de = etiqueta.GetValueOrDefault(e.Origen, e.Origen), a = etiqueta.GetValueOrDefault(e.Destino, e.Destino) }),
            recortado = g.Nodos.Count > maxNodos || g.Aristas.Count > maxAristas
        });
    }

    private async Task<McpToolResult> ListarAdjuntosCerebroAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var slug = SlugObligatorio(a);
        if (await cerebros.ObtenerAsync(slug, ct) is null) { return Error($"No existe el cerebro '{slug}'."); }
        var lista = await cerebroNotas.ListarAdjuntosAsync(slug, conUso: true, ct);
        return Ok(new
        {
            cerebro = slug, total = lista.Count,
            adjuntos = lista.Select(x => new { x.Nombre, tipo = x.TipoMime, bytes = x.Tamano, es_imagen = x.EsImagen, usado_en = x.UsadoEn })
        });
    }

    private async Task<McpToolResult> VerAdjuntoCerebroAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var slug = SlugObligatorio(a);
        var nombre = a.TextoObligatorio("nombre");
        var meta = (await cerebroNotas.ListarAdjuntosAsync(slug, conUso: true, ct))
            .FirstOrDefault(x => string.Equals(x.Nombre, nombre, StringComparison.OrdinalIgnoreCase));
        if (meta is null) { return Error($"No hay un adjunto '{nombre}' en el cerebro '{slug}'. Usa listar_adjuntos."); }
        string? base64 = null;
        string? aviso = null;
        if (meta.EsImagen && meta.Tamano <= MaxBytesAdjuntoBase64)
        {
            var contenido = await cerebroNotas.LeerAdjuntoAsync(slug, meta.Id, ct);
            base64 = contenido is null ? null : Convert.ToBase64String(contenido.Contenido);
        }
        else
        {
            aviso = meta.EsImagen
                ? $"La imagen supera {MaxBytesAdjuntoBase64 / 1024} KB: no se envia el contenido. Abrela en VISAL."
                : "Los PDF no se envian por este servidor. Abrelo en VISAL.";
        }
        return Ok(new { cerebro = slug, meta.Nombre, tipo = meta.TipoMime, bytes = meta.Tamano, usado_en = meta.UsadoEn, base64, aviso });
    }

    private async Task<McpToolResult> CrearNotaCerebroAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var slug = SlugObligatorio(a);
        var motivo = a.Motivo();
        var titulo = a.TextoObligatorio("titulo");
        var cuerpo = a.Texto("cuerpo") ?? throw new ArgumentException("Falta el argumento 'cuerpo'.");
        var r = await cerebroNotas.GuardarNotaAsync(slug, null, titulo, cuerpo, null, ActorCerebro(actor), new CerebroCambio(CerebroCambioOrigenes.Ia, motivo), a.Texto("carpeta"), ct);
        if (!r.EsOk) { return Error(r.Mensaje ?? "No se pudo crear la nota."); }
        return Ok(new { ok = true, cerebro = slug, titulo = r.Valor!.Titulo, version = r.Valor.Version, mensaje = "Nota creada." },
            despues: new { cerebro = slug, titulo = r.Valor.Titulo, caracteres = r.Valor.Cuerpo.Length, motivo });
    }

    private async Task<McpToolResult> EditarNotaCerebroAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var slug = SlugObligatorio(a);
        var motivo = a.Motivo();
        var titulo = a.TextoObligatorio("titulo");
        var actual = await cerebroNotas.ObtenerNotaAsync(slug, null, titulo, ct);
        if (actual is null) { return Error($"No hay una nota '{titulo}' en el cerebro '{slug}'. Usa buscar_notas o ver_nota."); }
        var nuevoTitulo = a.Texto("nuevo_titulo") ?? actual.Titulo;
        var cuerpo = a.Tiene("cuerpo") ? a.Texto("cuerpo") ?? string.Empty : actual.Cuerpo;
        long version = a.Entero("version") is int v ? v : actual.Version;
        var r = await cerebroNotas.GuardarNotaAsync(slug, actual.Id, nuevoTitulo, cuerpo, version, ActorCerebro(actor), new CerebroCambio(CerebroCambioOrigenes.Ia, motivo), null, ct);
        if (!r.EsOk) { return Error(r.Mensaje ?? "No se pudo editar la nota."); }
        return Ok(new { ok = true, cerebro = slug, titulo = r.Valor!.Titulo, version = r.Valor.Version, mensaje = "Nota actualizada." },
            antes: new { cerebro = slug, titulo = actual.Titulo, version = actual.Version, caracteres = actual.Cuerpo.Length },
            despues: new { cerebro = slug, titulo = r.Valor.Titulo, version = r.Valor.Version, caracteres = r.Valor.Cuerpo.Length, motivo });
    }

    // ---------------------------------------------------------------------------------------------
    // guia_visal (simplificado de ECOREX McpGuideService)
    // ---------------------------------------------------------------------------------------------

    /// <summary>Tema normalizado: null/vacio = "general"; minusculas, [a-z0-9_-] (max 40). Invalido = null.</summary>
    public static string? TemaGuiaNormalizado(string? tema) => CerebroPlantillaReglas.NormalizarTemaGuia(tema);

    private sealed record NotaGuia(string Titulo, string Clave, string Cuerpo);

    private async Task<McpToolResult> GuiaVisalAsync(Args a, McpActor actor, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        // Plantillas de plataforma (sin tenant) marcadas como guia y publicadas.
        var guias = (await db.CerebroPlantillas.AsNoTracking()
                .Where(p => p.EsGuiaMcp && !p.Archivada && p.VersionPublicada > 0)
                .Select(p => new { p.Id, p.Nombre, p.TemaGuia, p.VersionPublicada })
                .ToListAsync(ct))
            .Select(p => new { p.Id, p.Nombre, Tema = TemaGuiaNormalizado(p.TemaGuia) ?? "general", p.VersionPublicada })
            .GroupBy(p => p.Tema).Select(g => g.OrderBy(p => p.Nombre, StringComparer.Ordinal).First())
            .OrderBy(p => p.Tema == "general" ? 0 : 1).ThenBy(p => p.Tema, StringComparer.Ordinal)
            .ToList();
        if (guias.Count == 0)
        {
            return Ok(new { temas = Array.Empty<object>(), aviso = "La plataforma aun no publica la guia de uso. Usa las descripciones de las herramientas (tools/list)." });
        }

        var temaPedido = a.Texto("tema");
        if (temaPedido is null && a.Texto("nota") is null)
        {
            return Ok(new
            {
                temas = guias.Select(g => new { tema = g.Tema, nombre = g.Nombre, version = g.VersionPublicada }),
                siguiente = "Llama guia_visal con 'tema' (empieza por 'general' si existe) para leer la guia."
            });
        }

        var tema = TemaGuiaNormalizado(temaPedido) ?? throw new ArgumentException("Tema no valido: usa minusculas, digitos, '_' o '-'.");
        var guia = guias.FirstOrDefault(g => g.Tema == tema);
        if (guia is null) { return Error($"No hay guia publicada para el tema '{tema}'. Temas disponibles: {string.Join(", ", guias.Select(g => g.Tema))}."); }

        // 1) La copia sembrada en ESTA entidad (filtro global de tenant). 2) Respaldo: las notas de la plantilla.
        var sembrado = await db.Cerebros.AsNoTracking()
            .Where(c => c.PlantillaOrigenId == guia.Id && c.ArchivadoEn == null)
            .OrderBy(c => c.CreatedAt)
            .Select(c => new { c.Id, c.Slug })
            .FirstOrDefaultAsync(ct);
        List<NotaGuia> notas;
        string fuente;
        if (sembrado is not null)
        {
            notas = (await db.CerebroNotas.AsNoTracking()
                    .Where(n => n.CerebroId == sembrado.Id && n.ArchivadoEn == null)
                    .Select(n => new { n.Titulo, n.TituloClave, n.Cuerpo })
                    .ToListAsync(ct))
                .Select(n => new NotaGuia(n.Titulo, n.TituloClave, n.Cuerpo)).ToList();
            fuente = "cerebro";
        }
        else
        {
            notas = (await db.CerebroPlantillaNotas.AsNoTracking()
                    .Where(n => n.PlantillaId == guia.Id)
                    .Select(n => new { n.Titulo, n.TituloClave, n.Cuerpo })
                    .ToListAsync(ct))
                .Select(n => new NotaGuia(n.Titulo, n.TituloClave, n.Cuerpo)).ToList();
            fuente = "plantilla";
        }
        notas = notas.OrderBy(n => n.Clave, StringComparer.Ordinal).ToList();

        if (a.Texto("nota") is string pedida)
        {
            var clave = CerebroEnlaces.NormalizarTitulo(pedida);
            var hit = notas.FirstOrDefault(n => n.Clave == clave);
            if (hit is null)
            {
                var parciales = notas.Where(n => clave.Length > 0 && n.Clave.Contains(clave, StringComparison.Ordinal)).Take(2).ToList();
                hit = parciales.Count == 1 ? parciales[0] : null;
            }
            if (hit is null) { return Error($"No hay una nota '{pedida}' en la guia '{tema}'. Llama guia_visal(tema=\"{tema}\") para ver los titulos."); }
            return Ok(new { tema, guia = guia.Nombre, version = guia.VersionPublicada, fuente, titulo = hit.Titulo, cuerpo = hit.Cuerpo });
        }

        var claveEntrada = CerebroEnlaces.NormalizarTitulo(TituloEntradaGuia);
        var entrada = notas.FirstOrDefault(n => n.Clave == claveEntrada) ?? notas.FirstOrDefault(n => n.Titulo.StartsWith("00", StringComparison.Ordinal));
        return Ok(new
        {
            tema, guia = guia.Nombre, version = guia.VersionPublicada, fuente,
            entrada = entrada is null ? null : new { titulo = entrada.Titulo, cuerpo = entrada.Cuerpo },
            titulos = notas.Select(n => n.Titulo),
            siguiente = "Lee cualquier nota con guia_visal(tema, nota)."
        });
    }
}
