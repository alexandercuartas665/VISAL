using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Cerebros;

// ---------------------------------------------------------------------- DTOs de la plantilla de plataforma

public sealed record CerebroPlantillaResumenDto(
    Guid Id, string Nombre, string? Descripcion, string? CategoriaNombre, string? CategoriaColor, bool Bloqueado,
    string DestinoModo, IReadOnlyList<Guid> DestinoIds, int VersionPublicada, DateTimeOffset? PublicadaEn, int Notas,
    bool EsGuiaMcp = false, string? TemaGuia = null);

public sealed record CerebroPlantillaNotaDto(Guid Id, string Titulo, string Cuerpo);

public sealed record CerebroPlantillaDetalleDto(CerebroPlantillaResumenDto Plantilla, IReadOnlyList<CerebroPlantillaNotaDto> Notas);

/// <summary>Datos editables de la plantilla. <paramref name="DestinoIds"/> = ids de SaasPlan (planes) o de Tenant (agencias).
/// <paramref name="EsGuiaMcp"/>: la plantilla es la guia de uso que lee guia_visal (MCP) para el tema
/// <paramref name="TemaGuia"/> (slug; vacio = "general"; unico entre las guias no archivadas).</summary>
public sealed record CerebroPlantillaEntrada(
    string Nombre, string? Descripcion, string? CategoriaNombre, string? CategoriaColor, bool Bloqueado, string DestinoModo,
    IReadOnlyList<Guid>? DestinoIds, bool EsGuiaMcp = false, string? TemaGuia = null);

/// <summary>Opcion del selector de destinos (plan o agencia).</summary>
public sealed record CerebroPlantillaOpcionDto(Guid Id, string Nombre, string? Detalle = null);

/// <summary>Resultado de importar un vault en la plantilla. Los adjuntos (imagenes/PDF) NO se importan: solo se cuentan.</summary>
public sealed record CerebroPlantillaImportacionDto(int Creadas, int Actualizadas, int ArchivosIgnorados, int AdjuntosOmitidos,
    IReadOnlyList<string> Avisos);

/// <summary>Resultado de la siembra en una agencia: ver <see cref="CerebroSiembraResultados"/>.</summary>
public sealed record CerebroSiembraAgenciaDto(Guid TenantId, string TenantNombre, string Resultado, string? Motivo, string? CerebroSlug,
    int NotasCreadas, int NotasActualizadas, int NotasArchivadas);

/// <summary>Resultado de una publicacion completa (version publicada + una fila por agencia apuntada).</summary>
public sealed record CerebroPublicacionDto(int Version, IReadOnlyList<CerebroSiembraAgenciaDto> Agencias)
{
    public int Contar(string resultado) => Agencias.Count(a => a.Resultado == resultado);
}

/// <summary>Resultado de la siembra por agencia.</summary>
public static class CerebroSiembraResultados
{
    public const string Sembrado = "sembrado";
    public const string Sincronizado = "sincronizado";
    public const string Omitido = "omitido";
    public const string Error = "error";
}

/// <summary>
/// CEREBROS PLANTILLA de PLATAFORMA (portado de ECOREX BrainTemplateService + BrainTemplatePublisher +
/// BrainService.ApplyTemplateAsync, ADR-0200 ola 3; la marca "guia MCP" + tema la lee guia_visal). Solo el operador de plataforma (la pagina lo
/// exige) y TODO auditado con acciones "cerebro.plantilla.*" (sin el cuerpo de las notas).
/// La SIEMBRA sigue el patron de ReportePlantillaPlataformaService.PlantarAsync: un contexto CORTO por agencia,
/// consultas con IgnoreQueryFilters + TenantId EXPLICITO y un solo SaveChanges (una transaccion) por agencia; si una
/// agencia falla se reporta y se sigue con las demas.
/// </summary>
public interface ICerebroPlantillaService
{
    Task<IReadOnlyList<CerebroPlantillaResumenDto>> ListarAsync(CancellationToken ct = default);

    Task<CerebroPlantillaDetalleDto?> ObtenerAsync(Guid id, CancellationToken ct = default);

    /// <summary>Crea (<paramref name="id"/> null) o edita la plantilla (metadatos y destinos).</summary>
    Task<CerebroResultado<Guid>> GuardarAsync(Guid? id, CerebroPlantillaEntrada entrada, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Archiva la plantilla: deja de publicarse; los cerebros ya sembrados quedan como estan.</summary>
    Task<CerebroResultado<bool>> ArchivarAsync(Guid id, Guid actorUserId, CancellationToken ct = default);

    Task<CerebroResultado<Guid>> GuardarNotaAsync(Guid plantillaId, Guid? notaId, string titulo, string cuerpo, Guid actorUserId,
        CancellationToken ct = default);

    /// <summary>Quita la nota de la plantilla. Al publicar, los cerebros BLOQUEADOS la archivan.</summary>
    Task<CerebroResultado<bool>> QuitarNotaAsync(Guid plantillaId, Guid notaId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Importa un vault de Obsidian (.md); la nota con el mismo titulo se reemplaza. Los adjuntos se omiten.</summary>
    Task<CerebroResultado<CerebroPlantillaImportacionDto>> ImportarVaultAsync(Guid plantillaId, byte[] zip, Guid actorUserId,
        CancellationToken ct = default);

    /// <summary>Planes activos (destino "planes").</summary>
    Task<IReadOnlyList<CerebroPlantillaOpcionDto>> ListarPlanesAsync(CancellationToken ct = default);

    /// <summary>Agencias que pueden recibir siembra (destino "agencias").</summary>
    Task<IReadOnlyList<CerebroPlantillaOpcionDto>> ListarAgenciasAsync(CancellationToken ct = default);

    /// <summary>
    /// Publica: sube VersionPublicada y PublicadaEn (auditado) y siembra o sincroniza en cada agencia destino. Devuelve
    /// una fila por agencia: sembrado / sincronizado / omitido (motivo) / error.
    /// </summary>
    Task<CerebroResultado<CerebroPublicacionDto>> PublicarAsync(Guid id, Guid actorUserId, CancellationToken ct = default);
}

public sealed partial class CerebroPlantillaService(
    IApplicationDbContextFactory dbFactory,
    IAuditWriter audit,
    ILogger<CerebroPlantillaService> log) : ICerebroPlantillaService
{
    private const string MotivoAuditoria = "cerebro-plantilla";

    /// <summary>Nombre con el que firma la plataforma en los cerebros y notas sembrados.</summary>
    public const string NombrePlataforma = "Plataforma";

    /// <summary>Origen de las notas sembradas (columna ImportadoDe).</summary>
    public const string OrigenPlantilla = "plantilla";

    public const string MotivoCopiaLibre = "La agencia tiene una copia libre (editable) de esta plantilla: no se sincroniza.";
    public const string MotivoArchivada = "La agencia archivo su copia de esta plantilla: no se vuelve a sembrar.";

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex PatronColor();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacios();

    // ------------------------------------------------------------------ plantilla

    public async Task<IReadOnlyList<CerebroPlantillaResumenDto>> ListarAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await db.CerebroPlantillas.AsNoTracking()
            .Where(t => !t.Archivada)
            .OrderBy(t => t.Nombre)
            .Select(t => new { T = t, Notas = t.Notas.Count })
            .ToListAsync(ct);
        return filas.Select(r => Resumen(r.T, r.Notas)).ToList();
    }

    public async Task<CerebroPlantillaDetalleDto?> ObtenerAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var t = await db.CerebroPlantillas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && !x.Archivada, ct);
        if (t is null) { return null; }
        var notas = await db.CerebroPlantillaNotas.AsNoTracking()
            .Where(n => n.PlantillaId == id)
            .OrderBy(n => n.Titulo)
            .Select(n => new CerebroPlantillaNotaDto(n.Id, n.Titulo, n.Cuerpo))
            .ToListAsync(ct);
        return new CerebroPlantillaDetalleDto(Resumen(t, notas.Count), notas);
    }

    public async Task<CerebroResultado<Guid>> GuardarAsync(Guid? id, CerebroPlantillaEntrada entrada, Guid actorUserId, CancellationToken ct = default)
    {
        var nombre = Espacios().Replace((entrada.Nombre ?? string.Empty).Trim(), " ");
        if (nombre.Length == 0) { return CerebroResultado<Guid>.Invalid("El nombre es obligatorio."); }
        if (nombre.Length > CerebroService.MaxNombreLength)
        {
            return CerebroResultado<Guid>.Invalid($"El nombre admite maximo {CerebroService.MaxNombreLength} caracteres.");
        }
        var desc = string.IsNullOrWhiteSpace(entrada.Descripcion) ? null : entrada.Descripcion.Trim();
        if (desc is { Length: > CerebroService.MaxDescripcionLength })
        {
            return CerebroResultado<Guid>.Invalid($"La descripcion admite maximo {CerebroService.MaxDescripcionLength} caracteres.");
        }
        var categoria = string.IsNullOrWhiteSpace(entrada.CategoriaNombre) ? null : Espacios().Replace(entrada.CategoriaNombre.Trim(), " ");
        if (categoria is { Length: > CerebroService.MaxCategoriaNombreLength })
        {
            return CerebroResultado<Guid>.Invalid($"La categoria admite maximo {CerebroService.MaxCategoriaNombreLength} caracteres.");
        }
        var color = string.IsNullOrWhiteSpace(entrada.CategoriaColor) ? null : entrada.CategoriaColor.Trim();
        if (color is not null && !PatronColor().IsMatch(color)) { return CerebroResultado<Guid>.Invalid("El color debe tener la forma #RRGGBB."); }
        if (!CerebroPlantillaDestinos.EsValido(entrada.DestinoModo))
        {
            return CerebroResultado<Guid>.Invalid("Destino invalido (todas, planes o agencias).");
        }
        var destinos = (entrada.DestinoIds ?? Array.Empty<Guid>()).Distinct().ToList();
        if (entrada.DestinoModo != CerebroPlantillaDestinos.Todas && destinos.Count == 0)
        {
            return CerebroResultado<Guid>.Invalid(entrada.DestinoModo == CerebroPlantillaDestinos.Planes
                ? "Elige al menos un plan."
                : "Elige al menos una agencia.");
        }
        string? tema = null;
        if (entrada.EsGuiaMcp)
        {
            tema = CerebroPlantillaReglas.NormalizarTemaGuia(entrada.TemaGuia);
            if (tema is null)
            {
                return CerebroResultado<Guid>.Invalid(
                    $"El tema de la guia MCP solo admite minusculas, digitos, '_' o '-' (maximo {CerebroPlantillaReglas.MaxTemaGuiaLength} caracteres).");
            }
        }

        using var db = dbFactory.Create();
        if (tema is not null)
        {
            // Un tema por guia: guia_visal elige UNA plantilla por tema (sin tema = "general").
            var otrosTemas = await db.CerebroPlantillas.AsNoTracking()
                .Where(t => t.EsGuiaMcp && !t.Archivada && t.Id != (id ?? Guid.Empty))
                .Select(t => t.TemaGuia)
                .ToListAsync(ct);
            if (otrosTemas.Any(o => (CerebroPlantillaReglas.NormalizarTemaGuia(o) ?? CerebroPlantillaReglas.TemaGuiaGeneral) == tema))
            {
                return CerebroResultado<Guid>.Conflict($"Ya hay otra plantilla marcada como guia MCP con el tema '{tema}'.");
            }
        }

        CerebroPlantilla plantilla;
        object? antes = null;
        bool guiaAntes = false;
        string? temaAntes = null;
        if (id is Guid plantillaId)
        {
            var encontrada = await db.CerebroPlantillas.FirstOrDefaultAsync(t => t.Id == plantillaId && !t.Archivada, ct);
            if (encontrada is null) { return CerebroResultado<Guid>.NotFound("La plantilla no existe."); }
            plantilla = encontrada;
            antes = new { plantilla.Nombre, plantilla.Bloqueado, plantilla.DestinoModo, destinos = CerebroPlantillaReglas.LeerIds(plantilla.DestinoIdsJson).Count };
            (guiaAntes, temaAntes) = (plantilla.EsGuiaMcp, plantilla.TemaGuia);
        }
        else
        {
            plantilla = new CerebroPlantilla();
            db.CerebroPlantillas.Add(plantilla);
        }
        plantilla.EsGuiaMcp = entrada.EsGuiaMcp;
        plantilla.TemaGuia = tema;
        if (guiaAntes != plantilla.EsGuiaMcp || !string.Equals(temaAntes, plantilla.TemaGuia, StringComparison.Ordinal))
        {
            audit.Write(db, actorUserId, "cerebro.plantilla.guia-mcp", nameof(CerebroPlantilla), plantilla.Id,
                previousValue: id is null ? null : new { esGuiaMcp = guiaAntes, tema = temaAntes },
                newValue: new { esGuiaMcp = plantilla.EsGuiaMcp, tema = plantilla.TemaGuia },
                reason: MotivoAuditoria);
        }
        plantilla.Nombre = nombre;
        plantilla.Descripcion = desc;
        plantilla.CategoriaNombre = categoria;
        plantilla.CategoriaColor = color;
        plantilla.Bloqueado = entrada.Bloqueado;
        plantilla.DestinoModo = entrada.DestinoModo;
        plantilla.DestinoIdsJson = CerebroPlantillaReglas.EscribirIds(entrada.DestinoModo, destinos);
        audit.Write(db, actorUserId, id is null ? "cerebro.plantilla.crear" : "cerebro.plantilla.editar", nameof(CerebroPlantilla), plantilla.Id,
            previousValue: antes,
            newValue: new { plantilla.Nombre, plantilla.Bloqueado, plantilla.DestinoModo, destinos = plantilla.DestinoModo == CerebroPlantillaDestinos.Todas ? 0 : destinos.Count },
            reason: MotivoAuditoria);
        await db.SaveChangesAsync(ct);
        return CerebroResultado<Guid>.Ok(plantilla.Id);
    }

    public async Task<CerebroResultado<bool>> ArchivarAsync(Guid id, Guid actorUserId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var plantilla = await db.CerebroPlantillas.FirstOrDefaultAsync(t => t.Id == id && !t.Archivada, ct);
        if (plantilla is null) { return CerebroResultado<bool>.NotFound("La plantilla no existe."); }
        plantilla.Archivada = true;
        audit.Write(db, actorUserId, "cerebro.plantilla.archivar", nameof(CerebroPlantilla), plantilla.Id, previousValue: null,
            newValue: new { plantilla.Nombre }, reason: MotivoAuditoria);
        await db.SaveChangesAsync(ct);
        return CerebroResultado<bool>.Ok(true);
    }

    // ------------------------------------------------------------------ notas de la plantilla

    public async Task<CerebroResultado<Guid>> GuardarNotaAsync(Guid plantillaId, Guid? notaId, string titulo, string cuerpo, Guid actorUserId,
        CancellationToken ct = default)
    {
        var (tituloLimpio, errorTitulo) = CerebroEnlaces.LimpiarTitulo(titulo);
        if (errorTitulo is not null) { return CerebroResultado<Guid>.Invalid(errorTitulo); }
        var cuerpoLimpio = (cuerpo ?? string.Empty).Replace("\r\n", "\n");
        if (cuerpoLimpio.Length > CerebroVault.MaxCuerpoLength)
        {
            return CerebroResultado<Guid>.Invalid($"La nota supera {CerebroVault.MaxCuerpoLength:N0} caracteres.");
        }
        var clave = CerebroEnlaces.NormalizarTitulo(tituloLimpio);

        using var db = dbFactory.Create();
        if (!await db.CerebroPlantillas.AnyAsync(t => t.Id == plantillaId && !t.Archivada, ct))
        {
            return CerebroResultado<Guid>.NotFound("La plantilla no existe.");
        }
        if (await db.CerebroPlantillaNotas.AnyAsync(n => n.PlantillaId == plantillaId && n.TituloClave == clave && n.Id != (notaId ?? Guid.Empty), ct))
        {
            return CerebroResultado<Guid>.Conflict($"Ya hay una nota llamada '{tituloLimpio}' en la plantilla.");
        }

        CerebroPlantillaNota nota;
        string? tituloAnterior = null;
        if (notaId is Guid nid)
        {
            var encontrada = await db.CerebroPlantillaNotas.FirstOrDefaultAsync(n => n.Id == nid && n.PlantillaId == plantillaId, ct);
            if (encontrada is null) { return CerebroResultado<Guid>.NotFound("La nota no existe."); }
            nota = encontrada;
            if (nota.Titulo != tituloLimpio) { tituloAnterior = nota.Titulo; }
        }
        else
        {
            var total = await db.CerebroPlantillaNotas.CountAsync(n => n.PlantillaId == plantillaId, ct);
            if (total >= CerebroComun.MaxNotasPorCerebro)
            {
                return CerebroResultado<Guid>.Invalid($"La plantilla ya tiene {CerebroComun.MaxNotasPorCerebro:N0} notas (tope).");
            }
            nota = new CerebroPlantillaNota { PlantillaId = plantillaId };
            db.CerebroPlantillaNotas.Add(nota);
        }
        nota.Titulo = tituloLimpio!;
        nota.TituloClave = clave;
        nota.Cuerpo = cuerpoLimpio;
        // Sin el cuerpo: la auditoria guarda titulo y tamano, nunca el contenido.
        audit.Write(db, actorUserId, notaId is null ? "cerebro.plantilla.nota.crear" : "cerebro.plantilla.nota.editar", nameof(CerebroPlantilla),
            plantillaId, previousValue: tituloAnterior is null ? null : new { titulo = tituloAnterior },
            newValue: new { nota.Titulo, caracteres = cuerpoLimpio.Length }, reason: MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<Guid>.Conflict($"Ya hay una nota llamada '{tituloLimpio}' en la plantilla.");
        }
        return CerebroResultado<Guid>.Ok(nota.Id);
    }

    public async Task<CerebroResultado<bool>> QuitarNotaAsync(Guid plantillaId, Guid notaId, Guid actorUserId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var nota = await db.CerebroPlantillaNotas.FirstOrDefaultAsync(n => n.Id == notaId && n.PlantillaId == plantillaId, ct);
        if (nota is null) { return CerebroResultado<bool>.NotFound("La nota no existe."); }
        // La nota es parte de la plantilla (no un agregado del tenant): al publicar, los cerebros bloqueados la archivan.
        db.CerebroPlantillaNotas.Remove(nota);
        audit.Write(db, actorUserId, "cerebro.plantilla.nota.quitar", nameof(CerebroPlantilla), plantillaId,
            previousValue: new { nota.Titulo }, newValue: null, reason: MotivoAuditoria);
        await db.SaveChangesAsync(ct);
        return CerebroResultado<bool>.Ok(true);
    }

    public async Task<CerebroResultado<CerebroPlantillaImportacionDto>> ImportarVaultAsync(Guid plantillaId, byte[] zip, Guid actorUserId,
        CancellationToken ct = default)
    {
        var leido = CerebroVault.Leer(zip);
        if (leido.Error is not null) { return CerebroResultado<CerebroPlantillaImportacionDto>.Invalid(leido.Error); }

        using var db = dbFactory.Create();
        if (!await db.CerebroPlantillas.AnyAsync(t => t.Id == plantillaId && !t.Archivada, ct))
        {
            return CerebroResultado<CerebroPlantillaImportacionDto>.NotFound("La plantilla no existe.");
        }
        var existentes = await db.CerebroPlantillaNotas.Where(n => n.PlantillaId == plantillaId).ToListAsync(ct);
        var porClave = existentes.GroupBy(n => n.TituloClave).ToDictionary(g => g.Key, g => g.First());
        var nuevas = leido.Notas.Count(n => !porClave.ContainsKey(CerebroEnlaces.NormalizarTitulo(n.Titulo)));
        if (existentes.Count + nuevas > CerebroComun.MaxNotasPorCerebro)
        {
            return CerebroResultado<CerebroPlantillaImportacionDto>.Invalid(
                $"La importacion superaria el tope de {CerebroComun.MaxNotasPorCerebro:N0} notas de la plantilla.");
        }

        int creadas = 0, actualizadas = 0;
        foreach (var v in leido.Notas)
        {
            var clave = CerebroEnlaces.NormalizarTitulo(v.Titulo);
            if (porClave.TryGetValue(clave, out var nota))
            {
                actualizadas++;
            }
            else
            {
                nota = new CerebroPlantillaNota { PlantillaId = plantillaId, TituloClave = clave };
                db.CerebroPlantillaNotas.Add(nota);
                porClave[clave] = nota;
                creadas++;
            }
            nota.Titulo = v.Titulo;
            nota.Cuerpo = v.Cuerpo;
        }
        var avisos = new List<string>(leido.Avisos);
        if (leido.Adjuntos.Count > 0)
        {
            avisos.Add($"Se omitieron {leido.Adjuntos.Count} adjuntos (imagenes/PDF): las plantillas de plataforma solo llevan notas.");
        }
        audit.Write(db, actorUserId, "cerebro.plantilla.importar", nameof(CerebroPlantilla), plantillaId, previousValue: null,
            newValue: new { creadas, actualizadas, ignorados = leido.ArchivosIgnorados, adjuntosOmitidos = leido.Adjuntos.Count },
            reason: MotivoAuditoria);
        // Un solo SaveChanges = una transaccion (entra todo el vault o nada).
        await db.SaveChangesAsync(ct);
        return CerebroResultado<CerebroPlantillaImportacionDto>.Ok(
            new CerebroPlantillaImportacionDto(creadas, actualizadas, leido.ArchivosIgnorados, leido.Adjuntos.Count, avisos));
    }

    // ------------------------------------------------------------------ destinos

    public async Task<IReadOnlyList<CerebroPlantillaOpcionDto>> ListarPlanesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.SaasPlans.AsNoTracking().Where(p => p.IsActive).OrderBy(p => p.Name)
            .Select(p => new CerebroPlantillaOpcionDto(p.Id, p.Name, null))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<CerebroPlantillaOpcionDto>> ListarAgenciasAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await db.Tenants.AsNoTracking().IgnoreQueryFilters()
            .OrderBy(t => t.Name)
            .Select(t => new { t.Id, t.Name, t.Status })
            .ToListAsync(ct);
        return filas.Where(t => CerebroPlantillaReglas.EstadosSembrables.Contains(t.Status))
            .Select(t => new CerebroPlantillaOpcionDto(t.Id, t.Name, CerebroPlantillaReglas.EstadoTexto(t.Status)))
            .ToList();
    }

    // ------------------------------------------------------------------ publicar y sembrar

    public async Task<CerebroResultado<CerebroPublicacionDto>> PublicarAsync(Guid id, Guid actorUserId, CancellationToken ct = default)
    {
        // 1) Plataforma: version, contenido publicado y destinos (contexto propio, auditado).
        CerebroPlantilla instantanea;
        List<CerebroSyncNotaPlantilla> notas;
        CerebroSiembraDestinos destinos;
        using (var db = dbFactory.Create())
        {
            var plantilla = await db.CerebroPlantillas.FirstOrDefaultAsync(t => t.Id == id && !t.Archivada, ct);
            if (plantilla is null) { return CerebroResultado<CerebroPublicacionDto>.NotFound("La plantilla no existe."); }
            notas = await db.CerebroPlantillaNotas.AsNoTracking().Where(n => n.PlantillaId == id).OrderBy(n => n.Titulo)
                .Select(n => new CerebroSyncNotaPlantilla(n.Titulo, n.Cuerpo)).ToListAsync(ct);
            var ids = CerebroPlantillaReglas.LeerIds(plantilla.DestinoIdsJson);
            var agencias = await db.Tenants.AsNoTracking().IgnoreQueryFilters()
                .Select(t => new CerebroSiembraAgencia(t.Id, t.Name, t.Status))
                .ToListAsync(ct);
            var suscripciones = plantilla.DestinoModo == CerebroPlantillaDestinos.Planes
                ? await db.TenantSubscriptions.AsNoTracking().IgnoreQueryFilters()
                    .Select(s => new CerebroSiembraSuscripcion(s.TenantId, s.PlanId, s.Status, s.StartsAt))
                    .ToListAsync(ct)
                : new List<CerebroSiembraSuscripcion>();
            destinos = CerebroPlantillaReglas.ResolverDestinos(plantilla.DestinoModo, ids, agencias, suscripciones);

            plantilla.VersionPublicada += 1;
            plantilla.PublicadaEn = DateTimeOffset.UtcNow;
            audit.Write(db, actorUserId, "cerebro.plantilla.publicar", nameof(CerebroPlantilla), plantilla.Id, previousValue: null,
                newValue: new
                {
                    plantilla.Nombre, version = plantilla.VersionPublicada, plantilla.DestinoModo, agencias = destinos.Sembrar.Count,
                    omitidas = destinos.Omitidas.Count, notas = notas.Count
                },
                reason: MotivoAuditoria);
            await db.SaveChangesAsync(ct);
            instantanea = new CerebroPlantilla
            {
                Id = plantilla.Id,
                Nombre = plantilla.Nombre,
                Descripcion = plantilla.Descripcion,
                CategoriaNombre = plantilla.CategoriaNombre,
                CategoriaColor = plantilla.CategoriaColor,
                Bloqueado = plantilla.Bloqueado,
                VersionPublicada = plantilla.VersionPublicada
            };
        }

        // 2) Agencias: cada una con su contexto y su transaccion; un fallo no detiene a las demas.
        var resultados = new List<CerebroSiembraAgenciaDto>();
        foreach (var o in destinos.Omitidas)
        {
            resultados.Add(new CerebroSiembraAgenciaDto(o.Agencia.Id, o.Agencia.Nombre, CerebroSiembraResultados.Omitido, o.Motivo, null, 0, 0, 0));
        }
        foreach (var agencia in destinos.Sembrar)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                resultados.Add(await AplicarEnAgenciaAsync(instantanea, notas, agencia, actorUserId, ct));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Fallo al sembrar el cerebro plantilla {PlantillaId} en el tenant {TenantId}", instantanea.Id, agencia.Id);
                resultados.Add(new CerebroSiembraAgenciaDto(agencia.Id, agencia.Nombre, CerebroSiembraResultados.Error,
                    "No se pudo sembrar en esta agencia (ver el log del servidor).", null, 0, 0, 0));
                await AuditarErrorAsync(instantanea, agencia.Id, actorUserId, ex, ct);
            }
        }
        var ordenados = resultados.OrderBy(r => r.TenantNombre, StringComparer.OrdinalIgnoreCase).ToList();
        return CerebroResultado<CerebroPublicacionDto>.Ok(new CerebroPublicacionDto(instantanea.VersionPublicada, ordenados));
    }

    /// <summary>
    /// Siembra o sincroniza la plantilla en UNA agencia: contexto propio, TenantId explicito y un solo SaveChanges
    /// (cerebro, categoria, notas, enlaces y auditoria van juntos o no va nada).
    /// </summary>
    private async Task<CerebroSiembraAgenciaDto> AplicarEnAgenciaAsync(CerebroPlantilla plantilla, IReadOnlyList<CerebroSyncNotaPlantilla> notasPlantilla,
        CerebroSiembraAgencia agencia, Guid actorUserId, CancellationToken ct)
    {
        var tid = agencia.Id;
        using var db = dbFactory.Create();
        var copias = await db.Cerebros.IgnoreQueryFilters()
            .Where(b => b.TenantId == tid && b.PlantillaOrigenId == plantilla.Id)
            .ToListAsync(ct);
        var activa = copias.Where(b => b.ArchivadoEn == null).OrderByDescending(b => b.Bloqueado).FirstOrDefault();
        string? motivoOmision = null;
        if (activa is not null && !activa.Bloqueado) { motivoOmision = MotivoCopiaLibre; }
        else if (activa is null && copias.Count > 0) { motivoOmision = MotivoArchivada; }
        if (motivoOmision is not null)
        {
            audit.Write(db, actorUserId, "cerebro.plantilla.omitir", nameof(Cerebro), activa?.Id ?? copias[0].Id, previousValue: null,
                newValue: new { plantilla = plantilla.Id, version = plantilla.VersionPublicada, motivo = activa is null ? "archivada" : "copia-libre" },
                tenantId: tid, reason: MotivoAuditoria);
            await db.SaveChangesAsync(ct);
            return new CerebroSiembraAgenciaDto(tid, agencia.Nombre, CerebroSiembraResultados.Omitido, motivoOmision, activa?.Slug, 0, 0, 0);
        }

        var categoriaId = await AsegurarCategoriaAsync(db, tid, plantilla.CategoriaNombre, plantilla.CategoriaColor, ct);
        var cerebro = activa;
        var sembrado = cerebro is null;
        if (cerebro is null)
        {
            cerebro = new Cerebro
            {
                TenantId = tid,
                Slug = await CerebroComun.SlugUnicoAsync(db, tid, plantilla.Nombre, ct),
                CreadoPorNombre = NombrePlataforma,
                PlantillaOrigenId = plantilla.Id
            };
            db.Cerebros.Add(cerebro);
        }
        else
        {
            cerebro.Version++;
        }
        cerebro.Nombre = CerebroComun.Recortar(plantilla.Nombre, CerebroService.MaxNombreLength) ?? "Cerebro";
        cerebro.Descripcion = CerebroComun.Recortar(plantilla.Descripcion, CerebroService.MaxDescripcionLength);
        cerebro.CategoriaId = categoriaId;
        cerebro.Bloqueado = plantilla.Bloqueado;
        cerebro.VersionPlantilla = plantilla.VersionPublicada;

        // Notas por titulo normalizado: crea, actualiza y archiva las que ya no estan en la plantilla.
        var existentes = sembrado
            ? new List<CerebroNota>()
            : await db.CerebroNotas.IgnoreQueryFilters()
                .Where(n => n.TenantId == tid && n.CerebroId == cerebro.Id && n.ArchivadoEn == null)
                .ToListAsync(ct);
        var plan = CerebroPlantillaReglas.Planificar(
            existentes.Select(n => new CerebroSyncNotaExistente(n.Id, n.TituloClave, n.Titulo, n.Cuerpo)), notasPlantilla);
        var porId = existentes.ToDictionary(n => n.Id);
        foreach (var c in plan.Crear)
        {
            var nota = new CerebroNota
            {
                TenantId = tid,
                CerebroId = cerebro.Id,
                Titulo = c.Titulo,
                TituloClave = c.Clave,
                Cuerpo = c.Cuerpo,
                AutorNombre = NombrePlataforma,
                ActualizadoPorNombre = NombrePlataforma,
                ImportadoDe = OrigenPlantilla
            };
            db.CerebroNotas.Add(nota);
            CerebroComun.AgregarEnlaces(db, nota);
        }
        foreach (var u in plan.Actualizar)
        {
            var nota = porId[u.NotaId];
            nota.Titulo = u.Titulo;
            nota.Cuerpo = u.Cuerpo;
            nota.ActualizadoPorNombre = NombrePlataforma;
            nota.Version++;
            await CerebroComun.QuitarEnlacesAsync(db, tid, nota.Id, ct);
            CerebroComun.AgregarEnlaces(db, nota);
        }
        var ahora = DateTimeOffset.UtcNow;
        foreach (var notaId in plan.Archivar)
        {
            var nota = porId[notaId];
            nota.ArchivadoEn = ahora;
            nota.ArchivadoPor = actorUserId;
            nota.ActualizadoPorNombre = NombrePlataforma;
            nota.Version++;
            await CerebroComun.QuitarEnlacesAsync(db, tid, nota.Id, ct);
        }

        // Sin cuerpos de notas: solo conteos.
        audit.Write(db, actorUserId, sembrado ? "cerebro.plantilla.sembrar" : "cerebro.plantilla.sincronizar", nameof(Cerebro), cerebro.Id,
            previousValue: null,
            newValue: new
            {
                plantilla = plantilla.Id, version = plantilla.VersionPublicada, cerebro.Slug, cerebro.Bloqueado,
                creadas = plan.Crear.Count, actualizadas = plan.Actualizar.Count, archivadas = plan.Archivar.Count
            },
            tenantId: tid, reason: MotivoAuditoria);
        // Un solo SaveChanges = una transaccion por agencia.
        await db.SaveChangesAsync(ct);
        return new CerebroSiembraAgenciaDto(tid, agencia.Nombre, sembrado ? CerebroSiembraResultados.Sembrado : CerebroSiembraResultados.Sincronizado,
            null, cerebro.Slug, plan.Crear.Count, plan.Actualizar.Count, plan.Archivar.Count);
    }

    /// <summary>Deja constancia del fallo en un contexto NUEVO (el de la agencia se descarto). Nunca relanza.</summary>
    private async Task AuditarErrorAsync(CerebroPlantilla plantilla, Guid tenantId, Guid actorUserId, Exception ex, CancellationToken ct)
    {
        try
        {
            using var db = dbFactory.Create();
            audit.Write(db, actorUserId, "cerebro.plantilla.error", nameof(CerebroPlantilla), plantilla.Id, previousValue: null,
                newValue: new { version = plantilla.VersionPublicada, error = ex.GetType().Name }, tenantId: tenantId, reason: MotivoAuditoria);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception auditEx) when (auditEx is not OperationCanceledException)
        {
            log.LogWarning(auditEx, "No se pudo auditar el fallo de siembra de la plantilla {PlantillaId} en el tenant {TenantId}", plantilla.Id, tenantId);
        }
    }

    /// <summary>Categoria activa de la agencia por nombre (sin distinguir mayusculas); la crea si no existe. Null sin nombre.</summary>
    private static async Task<Guid?> AsegurarCategoriaAsync(IApplicationDbContext db, Guid tenantId, string? nombre, string? color, CancellationToken ct)
    {
        var limpio = Espacios().Replace((nombre ?? string.Empty).Trim(), " ");
        if (limpio.Length == 0) { return null; }
        if (limpio.Length > CerebroService.MaxCategoriaNombreLength) { limpio = limpio[..CerebroService.MaxCategoriaNombreLength]; }
        var minusculas = limpio.ToLowerInvariant();
        var categorias = db.CerebroCategorias.IgnoreQueryFilters().Where(c => c.TenantId == tenantId && c.ArchivadoEn == null);
        var encontrada = await categorias.Where(c => c.Nombre.ToLower() == minusculas).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);
        if (encontrada is not null) { return encontrada; }
        var max = await categorias.Select(c => (int?)c.Orden).MaxAsync(ct) ?? 0;
        var categoria = new CerebroCategoria
        {
            TenantId = tenantId,
            Nombre = limpio,
            Orden = max + 1,
            Color = color is not null && PatronColor().IsMatch(color) ? color : null
        };
        db.CerebroCategorias.Add(categoria);
        return categoria.Id;
    }

    private static CerebroPlantillaResumenDto Resumen(CerebroPlantilla t, int notas)
        => new(t.Id, t.Nombre, t.Descripcion, t.CategoriaNombre, t.CategoriaColor, t.Bloqueado, t.DestinoModo,
            CerebroPlantillaReglas.LeerIds(t.DestinoIdsJson), t.VersionPublicada, t.PublicadaEn, notas, t.EsGuiaMcp, t.TemaGuia);
}
