using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Cerebros;

// ---------------------------------------------------------------------- resultado y actor

/// <summary>Estado de una operacion del modulo Cerebros (como TaskCoreResult de ECOREX).</summary>
public enum CerebroEstado
{
    Ok,
    NotFound,
    Forbidden,
    Invalid,
    Conflict
}

/// <summary>Resultado de una operacion: <see cref="Valor"/> si <see cref="EsOk"/>; si no, <see cref="Mensaje"/> para el usuario.</summary>
public sealed record CerebroResultado<T>(CerebroEstado Estado, T? Valor, string? Mensaje)
{
    public bool EsOk => Estado == CerebroEstado.Ok;

    public static CerebroResultado<T> Ok(T valor) => new(CerebroEstado.Ok, valor, null);
    public static CerebroResultado<T> NotFound(string? mensaje = null) => new(CerebroEstado.NotFound, default, mensaje ?? "No encontrado.");
    public static CerebroResultado<T> Forbidden(string mensaje) => new(CerebroEstado.Forbidden, default, mensaje);
    public static CerebroResultado<T> Invalid(string mensaje) => new(CerebroEstado.Invalid, default, mensaje);
    public static CerebroResultado<T> Conflict(string mensaje) => new(CerebroEstado.Conflict, default, mensaje);
}

/// <summary>
/// Quien opera sobre los cerebros. <paramref name="UsuarioId"/> es el usuario de PLATAFORMA (el mismo de
/// ITenantContext.UserId y de la auditoria). <paramref name="PuedeEditar"/> = admin de la agencia o permiso
/// "cerebros.editar"; <paramref name="EsAdmin"/> = Owner/Admin de la agencia. Todos los del tenant leen.
/// </summary>
public sealed record CerebroActor(Guid TenantId, Guid UsuarioId, string Nombre, bool PuedeEditar, bool EsAdmin)
{
    /// <summary>Permiso del rol que habilita escribir en los cerebros (ademas del admin).</summary>
    public const string PermisoEditar = "cerebros.editar";
}

/// <summary>De donde viene un cambio de contenido y por que: queda en el historial de la nota.</summary>
/// <param name="Origen">Ver <see cref="CerebroCambioOrigenes"/>.</param>
public sealed record CerebroCambio(string Origen, string? Motivo = null)
{
    public static readonly CerebroCambio Pantalla = new(CerebroCambioOrigenes.Pantalla);
}

// ---------------------------------------------------------------------- DTOs del catalogo

/// <summary>Tarjeta de la galeria de cerebros.</summary>
public sealed record CerebroTarjetaDto(
    Guid Id, string Slug, string Nombre, string? Descripcion, Guid? CategoriaId, string? CategoriaNombre, string? CategoriaColor,
    int Notas, DateTimeOffset ActualizadoEn, bool Bloqueado, DateTimeOffset? ArchivadoEn = null);

/// <summary>Cerebro con lo necesario para su pagina (/cerebros/{slug}). Bloqueado = sembrado de solo lectura.</summary>
public sealed record CerebroDetalleDto(
    Guid Id, string Slug, string Nombre, string? Descripcion, Guid? CategoriaId, string? CategoriaNombre, string? CategoriaColor,
    long Version, bool Bloqueado, Guid? PlantillaOrigenId, string? CreadoPorNombre);

public sealed record CerebroCategoriaDto(Guid Id, string Nombre, string? Color, int Orden, int Cerebros);

// ---------------------------------------------------------------------- DTOs de notas

/// <summary>Nota en la lista del cerebro.</summary>
public sealed record CerebroNotaResumenDto(
    Guid Id, string Titulo, string Resumen, DateTimeOffset ActualizadaEn, string? ActualizadaPorNombre, int EnlacesSalientes, int EnlacesEntrantes,
    string? Carpeta = null, bool Derogada = false);

/// <summary>Enlace saliente de una nota, ya resuelto (si el destino existe).</summary>
public sealed record CerebroNotaEnlaceDto(string Tipo, string Clave, string Etiqueta, bool Existe, Guid? NotaId);

/// <summary>Nota que enlaza a otra (backlink).</summary>
public sealed record CerebroNotaRefDto(Guid Id, string Titulo, string Resumen);

/// <summary>Nota completa con sus enlaces y backlinks.</summary>
public sealed record CerebroNotaDto(
    Guid Id, string Titulo, string Cuerpo, long Version, Guid? AutorUsuarioId, string? AutorNombre, string? ActualizadaPorNombre,
    DateTimeOffset CreadaEn, DateTimeOffset ActualizadaEn, string? ImportadoDe,
    IReadOnlyList<CerebroNotaEnlaceDto> Enlaces, IReadOnlyList<CerebroNotaRefDto> Referencias, string? Carpeta = null, bool Derogada = false);

/// <summary>Version anterior de una nota en la lista del historial (sin el cuerpo).</summary>
public sealed record CerebroNotaVersionResumenDto(
    Guid Id, long Version, string Titulo, int Caracteres, string? EscritaPorNombre, DateTimeOffset VigenteDesde,
    DateTimeOffset ReemplazadaEn, string? ReemplazadaPorNombre, string Origen, string? Motivo);

/// <summary>Contenido completo de una version anterior.</summary>
public sealed record CerebroNotaVersionDto(Guid Id, long Version, string Titulo, string Cuerpo);

/// <summary>Nodo del grafo. Id = "{tipo}:{llave}" (nota por id; el resto por llave).</summary>
/// <param name="Tipo">note | tag | missing (nota enlazada que aun no existe).</param>
public sealed record CerebroNodoDto(string Id, string Tipo, string Etiqueta, int Grado, Guid? NotaId, string? Clave,
    string? Carpeta = null, bool Derogada = false);

public sealed record CerebroAristaDto(string Origen, string Destino);

public sealed record CerebroGrafoDto(IReadOnlyList<CerebroNodoDto> Nodos, IReadOnlyList<CerebroAristaDto> Aristas);

/// <summary>Resultado de importar un vault de Obsidian.</summary>
/// <param name="AdjuntosOmitidos">Adjuntos omitidos porque ya existia uno con el mismo nombre (sin "sobrescribir").</param>
public sealed record CerebroImportacionDto(int Creadas, int Actualizadas, int Omitidas, int ArchivosIgnorados, int Enlaces,
    IReadOnlyList<string> Avisos, int AdjuntosCreados = 0, int AdjuntosReemplazados = 0, int AdjuntosOmitidos = 0);

/// <summary>Nota archivada (papelera del cerebro).</summary>
/// <param name="PuedeRestaurar">El usuario puede restaurarla (autor o admin, la misma regla de archivar).</param>
/// <param name="TituloOcupado">Ya hay otra nota activa con ese titulo: al restaurar se le agrega " (restaurada)".</param>
public sealed record CerebroNotaArchivadaDto(Guid Id, string Titulo, string Resumen, DateTimeOffset? ArchivadaEn, string? ArchivadaPorNombre,
    string? AutorNombre, bool PuedeRestaurar, bool TituloOcupado);

/// <summary>Adjunto (imagen o PDF) de un cerebro.</summary>
/// <param name="UsadoEn">Titulos de las notas que lo embeben (solo si se pidio el uso; si no, null).</param>
public sealed record CerebroAdjuntoDto(Guid Id, string Nombre, string TipoMime, long Tamano, IReadOnlyList<string>? UsadoEn = null)
{
    public bool EsImagen => TipoMime.StartsWith("image/", StringComparison.Ordinal);
}

/// <summary>Binario de un adjunto para servirlo (endpoint futuro).</summary>
public sealed record CerebroAdjuntoContenido(string Nombre, string TipoMime, byte[] Contenido);

// ---------------------------------------------------------------------- slug

/// <summary>Slugs de cerebro: minusculas, digitos y guion; max 40 (como ECOREX MockupService).</summary>
public static partial class CerebroSlug
{
    public const int MaxLength = 40;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex Patron();

    public static bool EsValido(string? slug) => !string.IsNullOrWhiteSpace(slug) && Patron().IsMatch(slug);

    /// <summary>Slug limpio (minusculas, sin espacios) o null si no es valido.</summary>
    public static string? Limpiar(string? slug)
    {
        var limpio = (slug ?? string.Empty).Trim().ToLowerInvariant();
        return EsValido(limpio) ? limpio : null;
    }

    /// <summary>Slug sugerido a partir del nombre (sin tildes, minusculas, guiones).</summary>
    public static string Desde(string nombre)
    {
        var norm = (nombre ?? string.Empty).Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder();
        foreach (var ch in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) { continue; }
            var c = char.ToLowerInvariant(ch);
            sb.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-');
        }
        var slug = Regex.Replace(sb.ToString(), "-{2,}", "-").Trim('-');
        if (slug.Length > MaxLength) { slug = slug[..MaxLength].TrimEnd('-'); }
        return slug;
    }
}

// ---------------------------------------------------------------------- comun a los servicios

/// <summary>Reglas y helpers compartidos por <see cref="CerebroService"/> y <see cref="CerebroNotasService"/>.</summary>
internal static class CerebroComun
{
    public const int MaxEnlacesPorNota = 500;
    public const int MaxNotasPorCerebro = 5_000;
    public const string MotivoAuditoria = "cerebro";

    /// <summary>Respuesta para escrituras sobre un cerebro sembrado bloqueado.</summary>
    public const string MensajeBloqueado = "Este cerebro lo administra la plataforma (solo lectura). Duplicalo como propio para editarlo.";

    public const string MensajeSinPermiso = "No tienes permiso para editar cerebros.";

    public const string MensajeOtraEntidad = "La sesion no corresponde a la entidad del cerebro.";

    /// <summary>El actor opera sobre el tenant del contexto (defensa: las filas nuevas llevan el TenantId del actor).</summary>
    public static bool MismoTenant(ITenantContext tenant, CerebroActor actor) => tenant.TenantId is Guid t && t == actor.TenantId;

    /// <summary>
    /// Agrega al change tracker la foto del contenido VIGENTE de la nota. Se llama ANTES de cambiar titulo, cuerpo,
    /// autor de la edicion o version, y se guarda en el mismo SaveChanges que el cambio.
    /// </summary>
    public static void GuardarVersionAnterior(IApplicationDbContext db, CerebroNota nota, string? reemplazadaPor, CerebroCambio cambio)
        => db.CerebroNotaVersiones.Add(new CerebroNotaVersion
        {
            TenantId = nota.TenantId,
            CerebroId = nota.CerebroId,
            NotaId = nota.Id,
            Version = nota.Version,
            Titulo = nota.Titulo,
            Cuerpo = nota.Cuerpo,
            EscritaPorNombre = nota.ActualizadoPorNombre ?? nota.AutorNombre,
            VigenteDesde = nota.UpdatedAt ?? nota.CreatedAt,
            ReemplazadaPorNombre = reemplazadaPor,
            Origen = cambio.Origen,
            Motivo = Recortar(cambio.Motivo, 500)
        });

    /// <summary>Enlaces derivados de la nota (sin autoenlace, tope por nota). Se agregan al change tracker.</summary>
    public static int AgregarEnlaces(IApplicationDbContext db, CerebroNota nota)
    {
        var enlaces = CerebroEnlaces.Analizar(nota.Cuerpo)
            .Where(l => !(l.Tipo == CerebroEnlaceTipos.Nota && l.Clave == nota.TituloClave))
            .Take(MaxEnlacesPorNota)
            .ToList();
        foreach (var l in enlaces)
        {
            db.CerebroNotaEnlaces.Add(new CerebroNotaEnlace
            {
                TenantId = nota.TenantId,
                CerebroId = nota.CerebroId,
                NotaOrigenId = nota.Id,
                TipoDestino = l.Tipo,
                ClaveDestino = Recortar(l.Clave, 200)!,
                Etiqueta = Recortar(l.Etiqueta, 200)
            });
        }
        return enlaces.Count;
    }

    /// <summary>Quita los enlaces derivados guardados de una nota (en el change tracker).</summary>
    public static async Task QuitarEnlacesAsync(IApplicationDbContext db, Guid notaId, CancellationToken ct)
    {
        var viejos = await db.CerebroNotaEnlaces.Where(l => l.NotaOrigenId == notaId).ToListAsync(ct);
        db.CerebroNotaEnlaces.RemoveRange(viejos);
    }

    /// <summary>
    /// Igual que <see cref="QuitarEnlacesAsync(IApplicationDbContext, Guid, CancellationToken)"/> pero con el tenant
    /// EXPLICITO (IgnoreQueryFilters): lo usa la siembra de plantillas de plataforma, que no corre en el tenant destino.
    /// </summary>
    public static async Task QuitarEnlacesAsync(IApplicationDbContext db, Guid tenantId, Guid notaId, CancellationToken ct)
    {
        var viejos = await db.CerebroNotaEnlaces.IgnoreQueryFilters()
            .Where(l => l.TenantId == tenantId && l.NotaOrigenId == notaId)
            .ToListAsync(ct);
        db.CerebroNotaEnlaces.RemoveRange(viejos);
    }

    public static string? Recortar(string? valor, int max)
    {
        if (string.IsNullOrWhiteSpace(valor)) { return null; }
        var t = valor.Trim();
        return t.Length > max ? t[..max] : t;
    }

    /// <summary>Slug libre entre los cerebros NO archivados del tenant: base, base-2, base-3...</summary>
    public static Task<string> SlugUnicoAsync(IApplicationDbContext db, string nombreOSlug, CancellationToken ct)
        => SlugUnicoAsync(db.Cerebros.AsNoTracking(), nombreOSlug, ct);

    /// <summary>Slug libre en el tenant EXPLICITO (IgnoreQueryFilters): siembra de plantillas de plataforma.</summary>
    public static Task<string> SlugUnicoAsync(IApplicationDbContext db, Guid tenantId, string nombreOSlug, CancellationToken ct)
        => SlugUnicoAsync(db.Cerebros.AsNoTracking().IgnoreQueryFilters().Where(b => b.TenantId == tenantId), nombreOSlug, ct);

    private static async Task<string> SlugUnicoAsync(IQueryable<Cerebro> cerebros, string nombreOSlug, CancellationToken ct)
    {
        var baseSlug = CerebroSlug.Desde(nombreOSlug);
        if (!CerebroSlug.EsValido(baseSlug)) { baseSlug = "cerebro"; }
        var ocupados = (await cerebros
                .Where(b => b.ArchivadoEn == null && b.Slug.StartsWith(baseSlug))
                .Select(b => b.Slug)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        if (!ocupados.Contains(baseSlug)) { return baseSlug; }
        for (var i = 2; ; i++)
        {
            var sufijo = "-" + i;
            var candidato = (baseSlug.Length + sufijo.Length > CerebroSlug.MaxLength
                ? baseSlug[..(CerebroSlug.MaxLength - sufijo.Length)].TrimEnd('-')
                : baseSlug) + sufijo;
            if (!ocupados.Contains(candidato)) { return candidato; }
        }
    }
}
