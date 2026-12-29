using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Cerebros;

/// <summary>
/// NOTAS de un cerebro (portado de ECOREX MockupBrainService, sin maquetas ni tarjetas): markdown enlazado al estilo
/// Obsidian con backlinks, grafo, papelera, adjuntos e importar/exportar vault. Todo resuelve el cerebro por slug
/// dentro del tenant actual y excluye lo archivado. Los enlaces se derivan del cuerpo y se reescriben en el MISMO
/// SaveChanges en que se guarda la nota. Leen todos; escribe quien <see cref="CerebroActor.PuedeEditar"/>; archiva o
/// restaura una nota su autor o el admin; borrar un adjunto es del admin. Un cerebro bloqueado es de solo lectura.
/// </summary>
public interface ICerebroNotasService
{
    Task<IReadOnlyList<CerebroNotaResumenDto>> ListarNotasAsync(string slug, string? busqueda = null, CancellationToken ct = default);

    /// <summary>Nota por id o, si no viene, por titulo (sin distinguir mayusculas). Null si no existe o esta archivada.</summary>
    Task<CerebroNotaDto?> ObtenerNotaAsync(string slug, Guid? id, string? titulo = null, CancellationToken ct = default);

    /// <summary>
    /// Crea (<paramref name="id"/> null) o actualiza una nota. Al actualizar exige la <paramref name="versionEsperada"/>
    /// leida (conflicto si otro la cambio). Si el titulo cambia, reescribe los <c>[[...]]</c> de las demas notas que
    /// apuntaban a ella. Lo que se reemplaza queda en el historial con el origen y motivo de <paramref name="cambio"/>.
    /// </summary>
    Task<CerebroResultado<CerebroNotaDto>> GuardarNotaAsync(string slug, Guid? id, string titulo, string cuerpo, long? versionEsperada,
        CerebroActor actor, CerebroCambio? cambio = null, string? carpeta = null, CancellationToken ct = default);

    /// <summary>
    /// Mueve notas a una carpeta (null o vacia = raiz). No cambia su contenido: no crea version en el historial. Devuelve
    /// cuantas cambiaron de carpeta.
    /// </summary>
    Task<CerebroResultado<int>> MoverNotasAsync(string slug, IReadOnlyCollection<Guid> ids, string? carpeta, CerebroActor actor,
        CancellationToken ct = default);

    /// <summary>
    /// Cambia la ruta de una carpeta y de todo lo que tiene dentro (renombrar o mover). Si el destino ya existe, las notas
    /// se juntan con las de alli. Devuelve cuantas notas cambiaron.
    /// </summary>
    Task<CerebroResultado<int>> MoverCarpetaAsync(string slug, string origen, string? destino, CerebroActor actor, CancellationToken ct = default);

    /// <summary>Historial: versiones anteriores de una nota activa, la mas reciente primero (max <see cref="CerebroNotasService.MaxVersionesListadas"/>).</summary>
    Task<IReadOnlyList<CerebroNotaVersionResumenDto>> ListarVersionesAsync(string slug, Guid notaId, CancellationToken ct = default);

    /// <summary>Contenido de una version anterior. Null si no es de esa nota.</summary>
    Task<CerebroNotaVersionDto?> ObtenerVersionAsync(string slug, Guid notaId, Guid versionId, CancellationToken ct = default);

    /// <summary>
    /// Vuelve la nota al titulo y contenido de una version anterior. Es una edicion mas: lo que habia pasa al historial.
    /// Exige la <paramref name="versionEsperada"/> de la nota que el usuario estaba viendo.
    /// </summary>
    Task<CerebroResultado<CerebroNotaDto>> RestaurarVersionAsync(string slug, Guid notaId, Guid versionId, long versionEsperada,
        CerebroActor actor, CancellationToken ct = default);

    Task<CerebroResultado<bool>> ArchivarNotaAsync(string slug, Guid id, CerebroActor actor, CancellationToken ct = default);

    /// <summary>Papelera: notas archivadas del cerebro, la mas reciente primero.</summary>
    Task<IReadOnlyList<CerebroNotaArchivadaDto>> ListarArchivadasAsync(string slug, CerebroActor actor, CancellationToken ct = default);

    /// <summary>Restaura una nota archivada. Si otra activa ya usa su titulo, vuelve como "Titulo (restaurada)".</summary>
    Task<CerebroResultado<CerebroNotaDto>> RestaurarNotaAsync(string slug, Guid id, CerebroActor actor, CancellationToken ct = default);

    Task<CerebroGrafoDto?> ObtenerGrafoAsync(string slug, CancellationToken ct = default);

    /// <summary>Importa un ZIP de vault de Obsidian (notas .md + imagenes/PDF). Lo existente se omite salvo <paramref name="sobrescribir"/>.</summary>
    Task<CerebroResultado<CerebroImportacionDto>> ImportarVaultAsync(string slug, byte[] zip, bool sobrescribir, CerebroActor actor,
        CancellationToken ct = default);

    /// <summary>Exporta el cerebro como vault de Obsidian: una .md por nota activa y la carpeta adjuntos/. Auditado.</summary>
    Task<CerebroResultado<CerebroExportZip>> ExportarVaultAsync(string slug, CerebroActor actor, CancellationToken ct = default);

    /// <summary>Adjuntos del cerebro por nombre. <paramref name="conUso"/> = calcula en que notas se embebe cada uno.</summary>
    Task<IReadOnlyList<CerebroAdjuntoDto>> ListarAdjuntosAsync(string slug, bool conUso = false, CancellationToken ct = default);

    /// <summary>Sube un adjunto (imagen o PDF, max 10 MB, firma verificada). Si el nombre existe, se numera.</summary>
    Task<CerebroResultado<CerebroAdjuntoDto>> SubirAdjuntoAsync(string slug, string nombreArchivo, byte[] contenido, CerebroActor actor,
        CancellationToken ct = default);

    /// <summary>Borra un adjunto (definitivo, solo admin, auditado). Las notas que lo embebian lo muestran como no encontrado.</summary>
    Task<CerebroResultado<bool>> BorrarAdjuntoAsync(string slug, Guid adjuntoId, CerebroActor actor, CancellationToken ct = default);

    /// <summary>Binario de un adjunto del cerebro (para un endpoint que lo sirva). Null si no existe.</summary>
    Task<CerebroAdjuntoContenido?> LeerAdjuntoAsync(string slug, Guid adjuntoId, CancellationToken ct = default);
}

public sealed class CerebroNotasService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit) : ICerebroNotasService
{
    public const int MaxCuerpoLength = CerebroVault.MaxCuerpoLength;
    public const int MaxNotasPorCerebro = CerebroComun.MaxNotasPorCerebro;
    public const int MaxEnlacesPorNota = CerebroComun.MaxEnlacesPorNota;

    /// <summary>Caracteres del comienzo de cada nota que lee la lista: de ahi sale el resumen (160 caracteres).</summary>
    private const int InicioResumen = 1000;

    /// <summary>Versiones que muestra el historial (las mas viejas se conservan en la base).</summary>
    public const int MaxVersionesListadas = 200;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (string Sello, HashSet<Guid> Ids)> DerogadasPorCerebro = new();

    private const string MensajeConflictoNota = "Otra persona modifico la nota mientras la editabas. Recargala para ver sus cambios.";

    // ------------------------------------------------------------------ lectura

    public async Task<IReadOnlyList<CerebroNotaResumenDto>> ListarNotasAsync(string slug, string? busqueda = null, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return Array.Empty<CerebroNotaResumenDto>(); }

        var query = NotasActivas(db, cerebro.Id);
        var s = (busqueda ?? string.Empty).Trim().ToLowerInvariant();
        if (s.Length > 0)
        {
            query = query.Where(n => n.TituloClave.Contains(s) || n.Cuerpo.ToLower().Contains(s));
        }
        var notas = await query
            .OrderByDescending(n => n.UpdatedAt ?? n.CreatedAt)
            .Take(MaxNotasPorCerebro)
            .Select(n => new
            {
                n.Id, n.Titulo, n.TituloClave, n.CreatedAt, n.UpdatedAt, n.ActualizadoPorNombre, n.AutorNombre, n.Carpeta,
                // La lista no trae el texto completo (un cerebro grande son decenas de MB): solo lo que usa.
                Comienzo = n.Cuerpo.Substring(0, InicioResumen),
            })
            .ToListAsync(ct);

        var conteos = await ConteoEnlacesAsync(db, cerebro.Id, ct);
        var derogadas = await DerogadasPorEncabezadoAsync(db, cerebro.Id, ct);
        return notas.Select(n => new CerebroNotaResumenDto(
                n.Id, n.Titulo, CerebroEnlaces.Resumen(n.Comienzo), n.UpdatedAt ?? n.CreatedAt, n.ActualizadoPorNombre ?? n.AutorNombre,
                conteos.Salientes.GetValueOrDefault(n.Id), conteos.Entrantes.GetValueOrDefault(n.TituloClave),
                n.Carpeta, derogadas.Contains(n.Id) || CerebroCarpetas.EsDerogada(n.Carpeta, null)))
            .ToList();
    }

    /// <summary>
    /// Notas cuyo ENCABEZADO dice que estan derogadas (la carpeta se mira aparte). Obliga a abrir el texto de todas las
    /// notas (segundos en un cerebro grande): se recuerda hasta que se crea, edita, archiva o restaura alguna.
    /// </summary>
    private static async Task<HashSet<Guid>> DerogadasPorEncabezadoAsync(IApplicationDbContext db, Guid cerebroId, CancellationToken ct)
    {
        var activas = NotasActivas(db, cerebroId);
        var total = await activas.CountAsync(ct);
        var creada = await activas.MaxAsync(n => (DateTimeOffset?)n.CreatedAt, ct);
        var editada = await activas.MaxAsync(n => n.UpdatedAt, ct);
        var sello = $"{total}|{creada?.UtcTicks}|{editada?.UtcTicks}";
        if (DerogadasPorCerebro.TryGetValue(cerebroId, out var guardado) && guardado.Sello == sello) { return guardado.Ids; }

        var candidatas = await activas
            .Where(n => n.Cuerpo.Substring(0, CerebroCarpetas.MaxEncabezado).ToLower().Contains("derogad"))
            .Select(n => new { n.Id, Encabezado = n.Cuerpo.Substring(0, CerebroCarpetas.MaxEncabezado) })
            .ToListAsync(ct);
        var ids = candidatas.Where(n => CerebroCarpetas.EsDerogada(null, n.Encabezado)).Select(n => n.Id).ToHashSet();
        if (DerogadasPorCerebro.Count >= 500) { DerogadasPorCerebro.Clear(); }
        DerogadasPorCerebro[cerebroId] = (sello, ids);
        return ids;
    }

    public async Task<CerebroNotaDto?> ObtenerNotaAsync(string slug, Guid? id, string? titulo = null, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return null; }
        CerebroNota? nota;
        if (id is Guid notaId)
        {
            nota = await NotasActivas(db, cerebro.Id).FirstOrDefaultAsync(n => n.Id == notaId, ct);
        }
        else
        {
            var clave = CerebroEnlaces.NormalizarTitulo(titulo);
            if (clave.Length == 0) { return null; }
            nota = await NotasActivas(db, cerebro.Id).FirstOrDefaultAsync(n => n.TituloClave == clave, ct);
        }
        return nota is null ? null : await ADtoAsync(db, nota, ct);
    }

    public async Task<CerebroGrafoDto?> ObtenerGrafoAsync(string slug, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return null; }
        var notas = await NotasActivas(db, cerebro.Id)
            .Select(n => new { n.Id, n.Titulo, n.TituloClave, n.Carpeta })
            .ToListAsync(ct);
        var enlaces = await EnlacesActivos(db, cerebro.Id)
            .Select(l => new { l.NotaOrigenId, l.TipoDestino, l.ClaveDestino, l.Etiqueta })
            .ToListAsync(ct);

        var derogadas = await DerogadasPorEncabezadoAsync(db, cerebro.Id, ct);

        var porClave = notas.GroupBy(n => n.TituloClave).ToDictionary(g => g.Key, g => g.First().Id);
        var nodos = new Dictionary<string, CerebroNodoDto>(StringComparer.Ordinal);
        foreach (var n in notas)
        {
            var nid = IdNodoNota(n.Id);
            nodos[nid] = new CerebroNodoDto(nid, CerebroEnlaceTipos.Nota, n.Titulo, 0, n.Id, n.TituloClave,
                n.Carpeta, derogadas.Contains(n.Id) || CerebroCarpetas.EsDerogada(n.Carpeta, null));
        }

        var aristas = new HashSet<(string, string)>();
        foreach (var l in enlaces)
        {
            string destino;
            if (l.TipoDestino == CerebroEnlaceTipos.Nota)
            {
                if (porClave.TryGetValue(l.ClaveDestino, out var destinoId))
                {
                    destino = IdNodoNota(destinoId);
                }
                else
                {
                    destino = "missing:" + l.ClaveDestino;
                    if (!nodos.ContainsKey(destino)) { nodos[destino] = new CerebroNodoDto(destino, "missing", l.Etiqueta ?? l.ClaveDestino, 0, null, l.ClaveDestino); }
                }
            }
            else
            {
                destino = l.TipoDestino + ":" + l.ClaveDestino;
                if (!nodos.ContainsKey(destino))
                {
                    var etiqueta = l.TipoDestino == CerebroEnlaceTipos.Etiqueta ? "#" + (l.Etiqueta ?? l.ClaveDestino) : l.Etiqueta ?? l.ClaveDestino;
                    nodos[destino] = new CerebroNodoDto(destino, l.TipoDestino, etiqueta, 0, null, l.ClaveDestino);
                }
            }
            var origen = IdNodoNota(l.NotaOrigenId);
            if (origen != destino && nodos.ContainsKey(origen)) { aristas.Add((origen, destino)); }
        }

        var grado = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (a, b) in aristas)
        {
            grado[a] = grado.GetValueOrDefault(a) + 1;
            grado[b] = grado.GetValueOrDefault(b) + 1;
        }
        return new CerebroGrafoDto(
            nodos.Values.Select(n => n with { Grado = grado.GetValueOrDefault(n.Id) }).ToList(),
            aristas.Select(e => new CerebroAristaDto(e.Item1, e.Item2)).ToList());
    }

    // ------------------------------------------------------------------ escritura de notas

    public async Task<CerebroResultado<CerebroNotaDto>> GuardarNotaAsync(string slug, Guid? id, string titulo, string cuerpo, long? versionEsperada,
        CerebroActor actor, CerebroCambio? cambio = null, string? carpeta = null, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroNotaDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<CerebroNotaDto>.Forbidden(CerebroComun.MensajeSinPermiso); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<CerebroNotaDto>.NotFound($"No existe el cerebro '{slug}'."); }
        if (cerebro.Bloqueado) { return CerebroResultado<CerebroNotaDto>.Forbidden(CerebroComun.MensajeBloqueado); }
        var (tituloLimpio, errorTitulo) = CerebroEnlaces.LimpiarTitulo(titulo);
        if (errorTitulo is not null) { return CerebroResultado<CerebroNotaDto>.Invalid(errorTitulo); }
        var cuerpoLimpio = (cuerpo ?? string.Empty).Replace("\r\n", "\n");
        if (cuerpoLimpio.Length > MaxCuerpoLength) { return CerebroResultado<CerebroNotaDto>.Invalid($"La nota supera {MaxCuerpoLength:N0} caracteres."); }
        var (carpetaLimpia, errorCarpeta) = CerebroCarpetas.Limpiar(carpeta);
        if (errorCarpeta is not null) { return CerebroResultado<CerebroNotaDto>.Invalid(errorCarpeta); }
        var clave = CerebroEnlaces.NormalizarTitulo(tituloLimpio);
        var usuario = CerebroComun.Recortar(actor.Nombre, 150);

        var duplicada = await NotasActivas(db, cerebro.Id).AnyAsync(n => n.TituloClave == clave && n.Id != (id ?? Guid.Empty), ct);
        if (duplicada) { return CerebroResultado<CerebroNotaDto>.Conflict($"Ya existe una nota llamada '{tituloLimpio}'."); }

        CerebroNota nota;
        string? claveVieja = null;
        if (id is Guid notaId)
        {
            var encontrada = await db.CerebroNotas.FirstOrDefaultAsync(n => n.Id == notaId && n.CerebroId == cerebro.Id && n.ArchivadoEn == null, ct);
            if (encontrada is null) { return CerebroResultado<CerebroNotaDto>.NotFound("La nota no existe o fue archivada."); }
            nota = encontrada;
            if (versionEsperada is long v && v != nota.Version) { return CerebroResultado<CerebroNotaDto>.Conflict(MensajeConflictoNota); }
            if (nota.TituloClave != clave) { claveVieja = nota.TituloClave; }
            if (nota.Titulo != tituloLimpio || nota.Cuerpo != cuerpoLimpio)
            {
                CerebroComun.GuardarVersionAnterior(db, nota, usuario, cambio ?? CerebroCambio.Pantalla);
            }
            nota.Titulo = tituloLimpio!;
            nota.TituloClave = clave;
            nota.Cuerpo = cuerpoLimpio;
            nota.ActualizadoPorNombre = usuario;
            nota.Version++;
            await CerebroComun.QuitarEnlacesAsync(db, nota.Id, ct);
        }
        else
        {
            var total = await NotasActivas(db, cerebro.Id).CountAsync(ct);
            if (total >= MaxNotasPorCerebro) { return CerebroResultado<CerebroNotaDto>.Invalid($"El cerebro ya tiene {MaxNotasPorCerebro:N0} notas (tope)."); }
            nota = new CerebroNota
            {
                TenantId = actor.TenantId,
                CerebroId = cerebro.Id,
                Titulo = tituloLimpio!,
                TituloClave = clave,
                Cuerpo = cuerpoLimpio,
                AutorUsuarioId = actor.UsuarioId,
                AutorNombre = usuario,
                ActualizadoPorNombre = usuario,
                Carpeta = carpetaLimpia
            };
            db.CerebroNotas.Add(nota);
        }
        CerebroComun.AgregarEnlaces(db, nota);

        // Renombrar: los [[Viejo]] de las demas notas pasan a [[Nuevo]] (y sus enlaces derivados se recalculan).
        var renombradas = 0;
        if (claveVieja is not null)
        {
            var referencian = await EnlacesActivos(db, cerebro.Id)
                .Where(l => l.TipoDestino == CerebroEnlaceTipos.Nota && l.ClaveDestino == claveVieja && l.NotaOrigenId != nota.Id)
                .Select(l => l.NotaOrigenId).Distinct().ToListAsync(ct);
            if (referencian.Count > 0)
            {
                var otras = await db.CerebroNotas.Where(n => referencian.Contains(n.Id) && n.ArchivadoEn == null).ToListAsync(ct);
                foreach (var otra in otras)
                {
                    var reescrito = CerebroEnlaces.ReescribirEnlacesNota(otra.Cuerpo, claveVieja, nota.Titulo);
                    if (reescrito == otra.Cuerpo) { continue; }
                    CerebroComun.GuardarVersionAnterior(db, otra, usuario,
                        new CerebroCambio(CerebroCambioOrigenes.Renombrar, $"Se renombro una nota enlazada: ahora es '{nota.Titulo}'."));
                    otra.Cuerpo = reescrito;
                    otra.ActualizadoPorNombre = usuario;
                    otra.Version++;
                    await CerebroComun.QuitarEnlacesAsync(db, otra.Id, ct);
                    CerebroComun.AgregarEnlaces(db, otra);
                    renombradas++;
                }
            }
        }

        // Sin el cuerpo: la auditoria guarda titulo y tamano, nunca el contenido de la nota.
        audit.Write(db, actor.UsuarioId, id is null ? "cerebro.nota.crear" : "cerebro.nota.editar", nameof(CerebroNota), nota.Id,
            previousValue: claveVieja is null ? null : new { titulo = claveVieja },
            newValue: new { cerebro = cerebro.Slug, nota.Titulo, caracteres = nota.Cuerpo.Length, notasRenombradas = renombradas, origen = (cambio ?? CerebroCambio.Pantalla).Origen },
            tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<CerebroNotaDto>.Conflict(MensajeConflictoNota);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroNotaDto>.Conflict($"Ya existe una nota llamada '{tituloLimpio}'.");
        }

        var guardada = await db.CerebroNotas.AsNoTracking().FirstAsync(n => n.Id == nota.Id, ct);
        return CerebroResultado<CerebroNotaDto>.Ok(await ADtoAsync(db, guardada, ct));
    }

    // ------------------------------------------------------------------ carpetas

    public async Task<CerebroResultado<int>> MoverNotasAsync(string slug, IReadOnlyCollection<Guid> ids, string? carpeta, CerebroActor actor,
        CancellationToken ct = default)
    {
        var (destino, error) = CerebroCarpetas.Limpiar(carpeta);
        if (error is not null) { return CerebroResultado<int>.Invalid(error); }
        return await ReubicarAsync(slug, actor, n => ids.Contains(n.Id) ? (true, destino) : (false, null),
            new { notas = ids.Count }, new { carpeta = destino ?? "(raiz)" }, "cerebro.nota.mover", ct);
    }

    public async Task<CerebroResultado<int>> MoverCarpetaAsync(string slug, string origen, string? destino, CerebroActor actor, CancellationToken ct = default)
    {
        var (desde, errorDesde) = CerebroCarpetas.Limpiar(origen);
        var (hacia, errorHacia) = CerebroCarpetas.Limpiar(destino);
        if ((errorDesde ?? errorHacia) is { } error) { return CerebroResultado<int>.Invalid(error); }
        if (desde is null) { return CerebroResultado<int>.Invalid("Elige la carpeta."); }
        if (hacia is null) { return CerebroResultado<int>.Invalid("Escribe el nombre de la carpeta."); }
        if (!string.Equals(desde, hacia, StringComparison.OrdinalIgnoreCase) && CerebroCarpetas.EstaEn(hacia, desde))
        {
            return CerebroResultado<int>.Invalid("Una carpeta no se puede mover dentro de si misma.");
        }
        return await ReubicarAsync(slug, actor,
            n => CerebroCarpetas.EstaEn(n.Carpeta, desde) ? (true, hacia + n.Carpeta![desde.Length..]) : (false, null),
            new { carpeta = desde }, new { carpeta = hacia }, "cerebro.carpeta.mover", ct);
    }

    /// <summary>Cambia la carpeta de las notas activas que indique <paramref name="regla"/>, en un solo SaveChanges.</summary>
    private async Task<CerebroResultado<int>> ReubicarAsync(string slug, CerebroActor actor, Func<CerebroNota, (bool Aplica, string? Carpeta)> regla,
        object antes, object despues, string accion, CancellationToken ct)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<int>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<int>.Forbidden(CerebroComun.MensajeSinPermiso); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<int>.NotFound($"No existe el cerebro '{slug}'."); }
        if (cerebro.Bloqueado) { return CerebroResultado<int>.Forbidden(CerebroComun.MensajeBloqueado); }

        var movidas = 0;
        foreach (var nota in await db.CerebroNotas.Where(n => n.CerebroId == cerebro.Id && n.ArchivadoEn == null).ToListAsync(ct))
        {
            var (aplica, carpeta) = regla(nota);
            if (!aplica || nota.Carpeta == carpeta) { continue; }
            if (carpeta is { Length: > CerebroCarpetas.MaxLength })
            {
                return CerebroResultado<int>.Invalid($"La ruta de una de las subcarpetas supera {CerebroCarpetas.MaxLength} caracteres.");
            }
            // Sin subir Version: mover no toca el contenido y no debe chocar con quien esta editando la nota.
            nota.Carpeta = carpeta;
            movidas++;
        }
        if (movidas == 0) { return CerebroResultado<int>.Ok(0); }
        audit.Write(db, actor.UsuarioId, accion, nameof(Cerebro), cerebro.Id, previousValue: antes,
            newValue: new { cerebro = cerebro.Slug, destino = despues, movidas }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<int>.Conflict("Otra persona cambio las notas mientras se movian. Intenta de nuevo.");
        }
        return CerebroResultado<int>.Ok(movidas);
    }

    // ------------------------------------------------------------------ historial

    public async Task<IReadOnlyList<CerebroNotaVersionResumenDto>> ListarVersionesAsync(string slug, Guid notaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null || !await NotasActivas(db, cerebro.Id).AnyAsync(n => n.Id == notaId, ct)) { return Array.Empty<CerebroNotaVersionResumenDto>(); }
        return await db.CerebroNotaVersiones.AsNoTracking()
            .Where(v => v.CerebroId == cerebro.Id && v.NotaId == notaId)
            .OrderByDescending(v => v.Version)
            .Take(MaxVersionesListadas)
            .Select(v => new CerebroNotaVersionResumenDto(v.Id, v.Version, v.Titulo, v.Cuerpo.Length, v.EscritaPorNombre, v.VigenteDesde,
                v.CreatedAt, v.ReemplazadaPorNombre, v.Origen, v.Motivo))
            .ToListAsync(ct);
    }

    public async Task<CerebroNotaVersionDto?> ObtenerVersionAsync(string slug, Guid notaId, Guid versionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null || !await NotasActivas(db, cerebro.Id).AnyAsync(n => n.Id == notaId, ct)) { return null; }
        return await db.CerebroNotaVersiones.AsNoTracking()
            .Where(v => v.Id == versionId && v.CerebroId == cerebro.Id && v.NotaId == notaId)
            .Select(v => new CerebroNotaVersionDto(v.Id, v.Version, v.Titulo, v.Cuerpo))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<CerebroResultado<CerebroNotaDto>> RestaurarVersionAsync(string slug, Guid notaId, Guid versionId, long versionEsperada,
        CerebroActor actor, CancellationToken ct = default)
    {
        var anterior = await ObtenerVersionAsync(slug, notaId, versionId, ct);
        if (anterior is null) { return CerebroResultado<CerebroNotaDto>.NotFound("Esa version ya no esta disponible en el historial de la nota."); }
        // Permiso, candado del cerebro, version optimista, enlaces y auditoria: los mismos de cualquier edicion.
        return await GuardarNotaAsync(slug, notaId, anterior.Titulo, anterior.Cuerpo, versionEsperada, actor,
            new CerebroCambio(CerebroCambioOrigenes.Restaurar, $"Se restauro la version {anterior.Version + 1}."), null, ct);
    }

    public async Task<CerebroResultado<bool>> ArchivarNotaAsync(string slug, Guid id, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<bool>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<bool>.NotFound($"No existe el cerebro '{slug}'."); }
        if (cerebro.Bloqueado) { return CerebroResultado<bool>.Forbidden(CerebroComun.MensajeBloqueado); }
        var nota = await db.CerebroNotas.FirstOrDefaultAsync(n => n.Id == id && n.CerebroId == cerebro.Id && n.ArchivadoEn == null, ct);
        if (nota is null) { return CerebroResultado<bool>.NotFound("La nota no existe o ya fue archivada."); }
        if (!PuedeArchivarORestaurar(actor, nota))
        {
            return CerebroResultado<bool>.Forbidden("Solo quien creo la nota o el administrador de la agencia puede archivarla.");
        }

        nota.ArchivadoEn = DateTimeOffset.UtcNow;
        nota.ArchivadoPor = actor.UsuarioId;
        // La papelera muestra quien la archivo.
        nota.ActualizadoPorNombre = CerebroComun.Recortar(actor.Nombre, 150);
        nota.Version++;
        // Los enlaces SALIENTES son derivados: se quitan. Los ENTRANTES quedan y su destino pasa a "fantasma".
        await CerebroComun.QuitarEnlacesAsync(db, nota.Id, ct);
        audit.Write(db, actor.UsuarioId, "cerebro.nota.archivar", nameof(CerebroNota), nota.Id,
            previousValue: null, newValue: new { cerebro = cerebro.Slug, nota.Titulo }, tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<bool>.Conflict("Otra persona modifico la nota. Recargala e intenta de nuevo.");
        }
        return CerebroResultado<bool>.Ok(true);
    }

    public async Task<IReadOnlyList<CerebroNotaArchivadaDto>> ListarArchivadasAsync(string slug, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return Array.Empty<CerebroNotaArchivadaDto>(); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return Array.Empty<CerebroNotaArchivadaDto>(); }
        var filas = await db.CerebroNotas.AsNoTracking()
            .Where(n => n.CerebroId == cerebro.Id && n.ArchivadoEn != null)
            .OrderByDescending(n => n.ArchivadoEn)
            .Take(MaxNotasPorCerebro)
            .Select(n => new { n.Id, n.Titulo, n.TituloClave, n.Cuerpo, n.ArchivadoEn, n.ActualizadoPorNombre, n.AutorNombre, n.AutorUsuarioId })
            .ToListAsync(ct);
        if (filas.Count == 0) { return Array.Empty<CerebroNotaArchivadaDto>(); }

        var claves = filas.Select(r => r.TituloClave).Distinct().ToList();
        var ocupadas = (await NotasActivas(db, cerebro.Id)
                .Where(n => claves.Contains(n.TituloClave))
                .Select(n => n.TituloClave)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        return filas.Select(r => new CerebroNotaArchivadaDto(r.Id, r.Titulo, CerebroEnlaces.Resumen(r.Cuerpo), r.ArchivadoEn, r.ActualizadoPorNombre,
                r.AutorNombre, actor.EsAdmin || (actor.PuedeEditar && r.AutorUsuarioId == actor.UsuarioId), ocupadas.Contains(r.TituloClave)))
            .ToList();
    }

    public async Task<CerebroResultado<CerebroNotaDto>> RestaurarNotaAsync(string slug, Guid id, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroNotaDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<CerebroNotaDto>.NotFound($"No existe el cerebro '{slug}'."); }
        if (cerebro.Bloqueado) { return CerebroResultado<CerebroNotaDto>.Forbidden(CerebroComun.MensajeBloqueado); }
        var nota = await db.CerebroNotas.FirstOrDefaultAsync(n => n.Id == id && n.CerebroId == cerebro.Id && n.ArchivadoEn != null, ct);
        if (nota is null) { return CerebroResultado<CerebroNotaDto>.NotFound("La nota no esta en la papelera (quizas ya la restauraron)."); }
        if (!PuedeArchivarORestaurar(actor, nota))
        {
            return CerebroResultado<CerebroNotaDto>.Forbidden("Solo quien creo la nota o el administrador de la agencia puede restaurarla.");
        }
        var total = await NotasActivas(db, cerebro.Id).CountAsync(ct);
        if (total >= MaxNotasPorCerebro) { return CerebroResultado<CerebroNotaDto>.Invalid($"El cerebro ya tiene {MaxNotasPorCerebro:N0} notas (tope)."); }

        // Si el titulo ya lo usa otra nota activa, vuelve como "Titulo (restaurada)" (o "(restaurada 2)", ...).
        var tituloOriginal = nota.Titulo;
        var clavesActivas = (await NotasActivas(db, cerebro.Id)
                .Where(n => n.TituloClave.StartsWith(nota.TituloClave))
                .Select(n => n.TituloClave)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        var titulo = TituloRestaurado(nota.Titulo, clavesActivas);

        nota.ArchivadoEn = null;
        nota.ArchivadoPor = null;
        nota.Titulo = titulo;
        nota.TituloClave = CerebroEnlaces.NormalizarTitulo(titulo);
        nota.ActualizadoPorNombre = CerebroComun.Recortar(actor.Nombre, 150);
        nota.Version++;
        // Los enlaces salientes se borraron al archivar: se derivan de nuevo del cuerpo. Los entrantes vuelven solos
        // (se resuelven por titulo).
        await CerebroComun.QuitarEnlacesAsync(db, nota.Id, ct);
        var enlaces = CerebroComun.AgregarEnlaces(db, nota);
        audit.Write(db, actor.UsuarioId, "cerebro.nota.restaurar", nameof(CerebroNota), nota.Id,
            previousValue: null,
            newValue: new { cerebro = cerebro.Slug, nota.Titulo, tituloOriginal = titulo == tituloOriginal ? null : tituloOriginal, enlaces },
            tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<CerebroNotaDto>.Conflict("Otra persona cambio la nota. Recarga la papelera e intenta de nuevo.");
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroNotaDto>.Conflict($"Ya existe una nota llamada '{titulo}'. Recarga e intenta de nuevo.");
        }

        var guardada = await db.CerebroNotas.AsNoTracking().FirstAsync(n => n.Id == nota.Id, ct);
        return CerebroResultado<CerebroNotaDto>.Ok(await ADtoAsync(db, guardada, ct));
    }

    /// <summary>Titulo con el que vuelve una nota: el suyo o, si ya lo usa una activa, "Titulo (restaurada[ n])" (max 200).</summary>
    public static string TituloRestaurado(string titulo, ISet<string> clavesActivas)
    {
        var resultado = titulo;
        for (var i = 1; clavesActivas.Contains(CerebroEnlaces.NormalizarTitulo(resultado)); i++)
        {
            var sufijo = i == 1 ? " (restaurada)" : $" (restaurada {i})";
            var raiz = titulo.Length + sufijo.Length > CerebroEnlaces.MaxTituloLength
                ? titulo[..(CerebroEnlaces.MaxTituloLength - sufijo.Length)].TrimEnd()
                : titulo;
            resultado = raiz + sufijo;
        }
        return resultado;
    }

    // ------------------------------------------------------------------ vault

    public async Task<CerebroResultado<CerebroImportacionDto>> ImportarVaultAsync(string slug, byte[] zip, bool sobrescribir, CerebroActor actor,
        CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroImportacionDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<CerebroImportacionDto>.Forbidden(CerebroComun.MensajeSinPermiso); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<CerebroImportacionDto>.NotFound($"No existe el cerebro '{slug}'."); }
        if (cerebro.Bloqueado) { return CerebroResultado<CerebroImportacionDto>.Forbidden(CerebroComun.MensajeBloqueado); }
        var leido = CerebroVault.Leer(zip);
        if (leido.Error is not null) { return CerebroResultado<CerebroImportacionDto>.Invalid(leido.Error); }

        var avisos = new List<string>(leido.Avisos);
        var usuario = CerebroComun.Recortar(actor.Nombre, 150);
        var existentes = await db.CerebroNotas.Where(n => n.CerebroId == cerebro.Id && n.ArchivadoEn == null).ToListAsync(ct);
        var porClave = existentes.GroupBy(n => n.TituloClave).ToDictionary(g => g.Key, g => g.First());
        if (existentes.Count + leido.Notas.Count(n => !porClave.ContainsKey(CerebroEnlaces.NormalizarTitulo(n.Titulo))) > MaxNotasPorCerebro)
        {
            return CerebroResultado<CerebroImportacionDto>.Invalid($"La importacion superaria el tope de {MaxNotasPorCerebro:N0} notas del cerebro.");
        }

        int creadas = 0, actualizadas = 0, omitidas = 0, enlaces = 0;
        foreach (var v in leido.Notas)
        {
            var clave = CerebroEnlaces.NormalizarTitulo(v.Titulo);
            CerebroNota nota;
            if (porClave.TryGetValue(clave, out var actual))
            {
                if (!sobrescribir) { omitidas++; continue; }
                nota = actual;
                if (nota.Cuerpo != v.Cuerpo)
                {
                    CerebroComun.GuardarVersionAnterior(db, nota, usuario, new CerebroCambio(CerebroCambioOrigenes.Importar, $"Importada de {v.Ruta}"));
                }
                nota.Cuerpo = v.Cuerpo;
                nota.ActualizadoPorNombre = usuario;
                nota.ImportadoDe = CerebroComun.Recortar(v.Ruta, 500);
                nota.Carpeta = v.Carpeta;
                nota.Version++;
                await CerebroComun.QuitarEnlacesAsync(db, nota.Id, ct);
                actualizadas++;
            }
            else
            {
                nota = new CerebroNota
                {
                    TenantId = actor.TenantId,
                    CerebroId = cerebro.Id,
                    Titulo = v.Titulo,
                    TituloClave = clave,
                    Cuerpo = v.Cuerpo,
                    AutorUsuarioId = actor.UsuarioId,
                    AutorNombre = usuario,
                    ActualizadoPorNombre = usuario,
                    ImportadoDe = CerebroComun.Recortar(v.Ruta, 500),
                    Carpeta = v.Carpeta
                };
                db.CerebroNotas.Add(nota);
                porClave[clave] = nota;
                creadas++;
            }
            enlaces += CerebroComun.AgregarEnlaces(db, nota);
        }

        // Adjuntos en el MISMO SaveChanges (viven en la BD): o entra todo el vault o nada.
        int adjCreados = 0, adjReemplazados = 0, adjOmitidos = 0;
        if (leido.Adjuntos.Count > 0)
        {
            var actuales = (await db.CerebroAdjuntos.AsNoTracking()
                    .Where(a => a.CerebroId == cerebro.Id)
                    .Select(a => new { a.Id, a.Nombre })
                    .ToListAsync(ct))
                .GroupBy(a => a.Nombre, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
            foreach (var adj in leido.Adjuntos)
            {
                if (actuales.TryGetValue(adj.Nombre, out var existenteId))
                {
                    // Guid.Empty = agregado en esta misma importacion (el lector ya descarta nombres repetidos).
                    if (!sobrescribir || existenteId == Guid.Empty) { adjOmitidos++; continue; }
                    // Sin cargar el binario viejo: se adjunta un "stub" y se marcan solo las columnas que cambian.
                    var stub = new CerebroAdjunto { Id = existenteId, CerebroId = cerebro.Id, TenantId = actor.TenantId };
                    db.CerebroAdjuntos.Attach(stub);
                    stub.TipoMime = adj.TipoMime;
                    stub.Tamano = adj.Contenido.LongLength;
                    stub.Contenido = adj.Contenido;
                    adjReemplazados++;
                    continue;
                }
                db.CerebroAdjuntos.Add(new CerebroAdjunto
                {
                    TenantId = actor.TenantId,
                    CerebroId = cerebro.Id,
                    Nombre = adj.Nombre,
                    TipoMime = adj.TipoMime,
                    Tamano = adj.Contenido.LongLength,
                    Contenido = adj.Contenido
                });
                actuales[adj.Nombre] = Guid.Empty;
                adjCreados++;
            }
        }

        audit.Write(db, actor.UsuarioId, "cerebro.nota.importar", nameof(Cerebro), cerebro.Id,
            previousValue: null,
            newValue: new
            {
                cerebro = cerebro.Slug, creadas, actualizadas, omitidas, ignorados = leido.ArchivosIgnorados, sobrescribir,
                adjuntosCreados = adjCreados, adjuntosReemplazados = adjReemplazados, adjuntosOmitidos = adjOmitidos
            },
            tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            // Un solo SaveChanges = una transaccion.
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroImportacionDto>.Conflict("Otra persona cambio el cerebro durante la importacion; intenta de nuevo.");
        }

        return CerebroResultado<CerebroImportacionDto>.Ok(new CerebroImportacionDto(creadas, actualizadas, omitidas, leido.ArchivosIgnorados, enlaces,
            avisos, adjCreados, adjReemplazados, adjOmitidos));
    }

    public async Task<CerebroResultado<CerebroExportZip>> ExportarVaultAsync(string slug, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroExportZip>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<CerebroExportZip>.NotFound($"No existe el cerebro '{slug}'."); }

        var notas = (await NotasActivas(db, cerebro.Id)
                .Select(n => new { n.Titulo, n.Cuerpo, n.CreatedAt, n.UpdatedAt, n.Carpeta })
                .ToListAsync(ct))
            .Select(n => new CerebroExportNota(n.Titulo, n.Cuerpo, n.UpdatedAt ?? n.CreatedAt, n.Carpeta))
            .ToList();
        var adjuntos = (await db.CerebroAdjuntos.AsNoTracking()
                .Where(a => a.CerebroId == cerebro.Id)
                .Select(a => new { a.Nombre, a.Contenido })
                .ToListAsync(ct))
            .Where(a => CerebroAdjuntos.TipoMimePara(a.Nombre) is not null)
            .Select(a => new CerebroExportAdjunto(a.Nombre, a.Contenido))
            .ToList();

        var zip = CerebroVault.Construir(cerebro.Slug, notas, adjuntos);
        audit.Write(db, actor.UsuarioId, "cerebro.nota.exportar", nameof(Cerebro), cerebro.Id,
            previousValue: null, newValue: new { cerebro = cerebro.Slug, notas = zip.Notas, adjuntos = zip.Adjuntos, bytes = zip.Zip.Length },
            tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        await db.SaveChangesAsync(ct);
        return CerebroResultado<CerebroExportZip>.Ok(zip);
    }

    // ------------------------------------------------------------------ adjuntos

    public async Task<IReadOnlyList<CerebroAdjuntoDto>> ListarAdjuntosAsync(string slug, bool conUso = false, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return Array.Empty<CerebroAdjuntoDto>(); }
        return await AdjuntosAsync(db, cerebro.Id, conUso, ct);
    }

    public async Task<CerebroResultado<CerebroAdjuntoDto>> SubirAdjuntoAsync(string slug, string nombreArchivo, byte[] contenido, CerebroActor actor,
        CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<CerebroAdjuntoDto>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        if (!actor.PuedeEditar) { return CerebroResultado<CerebroAdjuntoDto>.Forbidden(CerebroComun.MensajeSinPermiso); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<CerebroAdjuntoDto>.NotFound($"No existe el cerebro '{slug}'."); }
        if (cerebro.Bloqueado) { return CerebroResultado<CerebroAdjuntoDto>.Forbidden(CerebroComun.MensajeBloqueado); }
        var nombre = CerebroAdjuntos.NombreSeguro(nombreArchivo);
        var tipo = CerebroAdjuntos.TipoMimePara(nombre);
        if (nombre is null || tipo is null)
        {
            return CerebroResultado<CerebroAdjuntoDto>.Invalid("Solo se adjuntan imagenes PNG, JPG, GIF, WEBP o BMP y documentos PDF.");
        }
        if (contenido is null || contenido.Length == 0) { return CerebroResultado<CerebroAdjuntoDto>.Invalid("El archivo esta vacio."); }
        if (contenido.Length > CerebroAdjuntos.MaxBytes)
        {
            return CerebroResultado<CerebroAdjuntoDto>.Invalid($"El adjunto supera {CerebroAdjuntos.MaxBytes / (1024 * 1024)} MB.");
        }
        if (!CerebroAdjuntos.CoincideFirma(contenido, tipo))
        {
            return CerebroResultado<CerebroAdjuntoDto>.Invalid("El contenido del archivo no corresponde a su extension.");
        }

        var ocupados = (await db.CerebroAdjuntos.AsNoTracking().Where(a => a.CerebroId == cerebro.Id).Select(a => a.Nombre).ToListAsync(ct))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        nombre = CerebroAdjuntos.NombreUnico(nombre, ocupados);
        var adjunto = new CerebroAdjunto
        {
            TenantId = actor.TenantId,
            CerebroId = cerebro.Id,
            Nombre = nombre,
            TipoMime = tipo,
            Tamano = contenido.LongLength,
            Contenido = contenido
        };
        db.CerebroAdjuntos.Add(adjunto);
        audit.Write(db, actor.UsuarioId, "cerebro.adjunto.subir", nameof(CerebroAdjunto), adjunto.Id,
            previousValue: null, newValue: new { cerebro = cerebro.Slug, nombre, bytes = contenido.Length },
            tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            return CerebroResultado<CerebroAdjuntoDto>.Conflict($"Ya existe un adjunto llamado '{nombre}'. Intenta de nuevo.");
        }
        return CerebroResultado<CerebroAdjuntoDto>.Ok(new CerebroAdjuntoDto(adjunto.Id, adjunto.Nombre, adjunto.TipoMime, adjunto.Tamano));
    }

    public async Task<CerebroResultado<bool>> BorrarAdjuntoAsync(string slug, Guid adjuntoId, CerebroActor actor, CancellationToken ct = default)
    {
        if (!CerebroComun.MismoTenant(tenant, actor)) { return CerebroResultado<bool>.Forbidden(CerebroComun.MensajeOtraEntidad); }
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return CerebroResultado<bool>.NotFound($"No existe el cerebro '{slug}'."); }
        if (cerebro.Bloqueado) { return CerebroResultado<bool>.Forbidden(CerebroComun.MensajeBloqueado); }
        if (!actor.EsAdmin) { return CerebroResultado<bool>.Forbidden("Solo el administrador de la agencia borra adjuntos del cerebro (el borrado es definitivo)."); }
        // El adjunto debe ser de ESTE cerebro: no se borra cualquier adjunto por su id.
        var adjunto = (await AdjuntosAsync(db, cerebro.Id, conUso: true, ct)).FirstOrDefault(a => a.Id == adjuntoId);
        if (adjunto is null) { return CerebroResultado<bool>.NotFound("El adjunto no existe en este cerebro."); }

        // Sin cargar el binario: se borra por id con un "stub".
        db.CerebroAdjuntos.Remove(new CerebroAdjunto { Id = adjunto.Id, CerebroId = cerebro.Id, TenantId = actor.TenantId });
        audit.Write(db, actor.UsuarioId, "cerebro.adjunto.borrar", nameof(CerebroAdjunto), adjunto.Id,
            previousValue: new { cerebro = cerebro.Slug, nombre = adjunto.Nombre, bytes = adjunto.Tamano, notas = adjunto.UsadoEn }, newValue: null,
            tenantId: actor.TenantId, reason: CerebroComun.MotivoAuditoria);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return CerebroResultado<bool>.NotFound("El adjunto ya no existe.");
        }
        return CerebroResultado<bool>.Ok(true);
    }

    public async Task<CerebroAdjuntoContenido?> LeerAdjuntoAsync(string slug, Guid adjuntoId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerebro = await BuscarCerebroAsync(db, slug, ct);
        if (cerebro is null) { return null; }
        return await db.CerebroAdjuntos.AsNoTracking()
            .Where(a => a.Id == adjuntoId && a.CerebroId == cerebro.Id)
            .Select(a => new CerebroAdjuntoContenido(a.Nombre, a.TipoMime, a.Contenido))
            .FirstOrDefaultAsync(ct);
    }

    // ------------------------------------------------------------------ helpers

    private sealed record CerebroRef(Guid Id, string Slug, bool Bloqueado);

    /// <summary>Cerebro NO archivado por slug. El filtro global ya lo acota al tenant del contexto.</summary>
    private static async Task<CerebroRef?> BuscarCerebroAsync(IApplicationDbContext db, string slug, CancellationToken ct)
    {
        var limpio = CerebroSlug.Limpiar(slug);
        if (limpio is null) { return null; }
        return await db.Cerebros.AsNoTracking()
            .Where(b => b.Slug == limpio && b.ArchivadoEn == null)
            .Select(b => new CerebroRef(b.Id, b.Slug, b.Bloqueado))
            .FirstOrDefaultAsync(ct);
    }

    private static bool PuedeArchivarORestaurar(CerebroActor actor, CerebroNota nota)
        => actor.EsAdmin || (actor.PuedeEditar && nota.AutorUsuarioId == actor.UsuarioId);

    private static IQueryable<CerebroNota> NotasActivas(IApplicationDbContext db, Guid cerebroId)
        => db.CerebroNotas.AsNoTracking().Where(n => n.CerebroId == cerebroId && n.ArchivadoEn == null);

    /// <summary>Enlaces cuyo origen es una nota activa (el join aplica el filtro de tenant y excluye las archivadas).</summary>
    private static IQueryable<CerebroNotaEnlace> EnlacesActivos(IApplicationDbContext db, Guid cerebroId)
        => from l in db.CerebroNotaEnlaces.AsNoTracking()
           where l.CerebroId == cerebroId
           join n in db.CerebroNotas.AsNoTracking() on l.NotaOrigenId equals n.Id
           where n.ArchivadoEn == null
           select l;

    private static async Task<(Dictionary<Guid, int> Salientes, Dictionary<string, int> Entrantes)> ConteoEnlacesAsync(
        IApplicationDbContext db, Guid cerebroId, CancellationToken ct)
    {
        var filas = await EnlacesActivos(db, cerebroId)
            .Select(l => new { l.NotaOrigenId, l.TipoDestino, l.ClaveDestino })
            .ToListAsync(ct);
        var salientes = filas.Where(r => r.TipoDestino != CerebroEnlaceTipos.Etiqueta)
            .GroupBy(r => r.NotaOrigenId).ToDictionary(g => g.Key, g => g.Count());
        var entrantes = filas.Where(r => r.TipoDestino == CerebroEnlaceTipos.Nota)
            .GroupBy(r => r.ClaveDestino, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(x => x.NotaOrigenId).Distinct().Count(), StringComparer.Ordinal);
        return (salientes, entrantes);
    }

    private static async Task<IReadOnlyList<CerebroAdjuntoDto>> AdjuntosAsync(IApplicationDbContext db, Guid cerebroId, bool conUso, CancellationToken ct)
    {
        var adjuntos = await db.CerebroAdjuntos.AsNoTracking()
            .Where(a => a.CerebroId == cerebroId)
            .Select(a => new { a.Id, a.Nombre, a.TipoMime, a.Tamano })
            .ToListAsync(ct);

        // Uso: que notas (activas) embeben cada adjunto, por la llave del nombre.
        var uso = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (conUso && adjuntos.Count > 0)
        {
            var notas = await NotasActivas(db, cerebroId).Select(n => new { n.Titulo, n.Cuerpo }).ToListAsync(ct);
            foreach (var n in notas)
            {
                foreach (var clave in CerebroAdjuntos.Embebidos(n.Cuerpo))
                {
                    if (!uso.TryGetValue(clave, out var lista)) { uso[clave] = lista = new List<string>(); }
                    lista.Add(n.Titulo);
                }
            }
        }

        return adjuntos
            .OrderBy(a => a.Nombre, StringComparer.OrdinalIgnoreCase)
            .Select(a => new CerebroAdjuntoDto(a.Id, a.Nombre, a.TipoMime, a.Tamano,
                conUso
                    ? (uso.TryGetValue(CerebroAdjuntos.Clave(a.Nombre), out var usado)
                        ? usado.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).ToList()
                        : new List<string>())
                    : null))
            .ToList();
    }

    private static async Task<CerebroNotaDto> ADtoAsync(IApplicationDbContext db, CerebroNota nota, CancellationToken ct)
    {
        var salientes = CerebroEnlaces.Analizar(nota.Cuerpo)
            .Where(l => !(l.Tipo == CerebroEnlaceTipos.Nota && l.Clave == nota.TituloClave))
            .Take(MaxEnlacesPorNota)
            .ToList();
        var clavesNota = salientes.Where(l => l.Tipo == CerebroEnlaceTipos.Nota).Select(l => l.Clave).ToList();
        var destinos = clavesNota.Count == 0
            ? new Dictionary<string, Guid>()
            : (await NotasActivas(db, nota.CerebroId)
                    .Where(n => clavesNota.Contains(n.TituloClave))
                    .Select(n => new { n.TituloClave, n.Id })
                    .ToListAsync(ct))
                .GroupBy(n => n.TituloClave)
                .ToDictionary(g => g.Key, g => g.First().Id);

        var enlaces = salientes.Select(l => l.Tipo == CerebroEnlaceTipos.Nota
                ? new CerebroNotaEnlaceDto(l.Tipo, l.Clave, l.Etiqueta, destinos.ContainsKey(l.Clave), destinos.TryGetValue(l.Clave, out var nid) ? nid : null)
                : new CerebroNotaEnlaceDto(l.Tipo, l.Clave, l.Etiqueta, true, null))
            .ToList();

        var idsReferencias = await EnlacesActivos(db, nota.CerebroId)
            .Where(l => l.TipoDestino == CerebroEnlaceTipos.Nota && l.ClaveDestino == nota.TituloClave && l.NotaOrigenId != nota.Id)
            .Select(l => l.NotaOrigenId).Distinct().ToListAsync(ct);
        var referencias = idsReferencias.Count == 0
            ? new List<CerebroNotaRefDto>()
            : (await NotasActivas(db, nota.CerebroId)
                    .Where(n => idsReferencias.Contains(n.Id))
                    .Select(n => new { n.Id, n.Titulo, n.Cuerpo })
                    .ToListAsync(ct))
                .OrderBy(n => n.Titulo, StringComparer.OrdinalIgnoreCase)
                .Select(n => new CerebroNotaRefDto(n.Id, n.Titulo, CerebroEnlaces.Resumen(n.Cuerpo)))
                .ToList();

        return new CerebroNotaDto(nota.Id, nota.Titulo, nota.Cuerpo, nota.Version, nota.AutorUsuarioId, nota.AutorNombre, nota.ActualizadoPorNombre,
            nota.CreatedAt, nota.UpdatedAt ?? nota.CreatedAt, nota.ImportadoDe, enlaces, referencias,
            nota.Carpeta, CerebroCarpetas.EsDerogada(nota.Carpeta, nota.Cuerpo));
    }

    private static string IdNodoNota(Guid id) => "note:" + id.ToString("N");
}
