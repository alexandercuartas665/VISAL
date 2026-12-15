using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

/// <summary>Documento que un formulario exige anexar (IMP-122), tal como se configura.</summary>
public sealed record DocumentoRequeridoDto(
    Guid Id, Guid TipologiaArchivoId, string Categoria, IReadOnlyList<Guid> SubcategoriaIds,
    MomentoDocumentoRequerido Momento);

public sealed record GuardarDocumentoRequeridoRequest(
    Guid? Id, Guid TipologiaArchivoId, IReadOnlyList<Guid> SubcategoriaIds, MomentoDocumentoRequerido Momento);

/// <summary>Estado de un documento exigido. El orden es la prioridad con que se muestra.</summary>
public enum EstadoDocumentoRequerido
{
    Entregado = 0,
    /// <summary>Todavia no toca (faltan sesiones).</summary>
    AlFinal = 1,
    /// <summary>Toca en la proxima sesion: hay que llevar la hoja.</summary>
    EnEstaVisita = 2,
    Debe = 3,
}

/// <summary>Celda "Firmas" de una sesion en la parrilla de Atencion.</summary>
public sealed record DocumentoSesionCelda(EstadoDocumentoRequerido Estado, string Texto, string Detalle);

/// <summary>Documento pendiente de un servicio para un profesional.</summary>
public sealed record DocumentoPendienteDto(
    Guid AsignacionId, long Consecutivo, Guid PacienteId, string NombrePaciente, string TipoDocPaciente, string NumeroDocPaciente,
    string NombreServicio, Guid ProfesionalId, string NombreProfesional, int SesionesAtendidas, int SesionesTotal,
    string Categoria, IReadOnlyList<string> Subcategorias, MomentoDocumentoRequerido Momento, EstadoDocumentoRequerido Estado,
    // Historia a la que se sube el archivo. Null cuando todavia no toca subirlo.
    Guid? HistoriaClinicaId, long? HistoriaConsecutivo,
    DateTimeOffset? DebeDesde, int? Dias,
    // El servicio quedo con sesiones sin hacer y su periodo ya termino.
    bool ServicioIncompleto,
    // Archivos de la misma categoria que no cuentan por su subcategoria.
    int ArchivosOtraSubcategoria);

/// <param name="HayConfiguracion">False si ningun formulario exige documentos.</param>
/// <param name="Pendientes">Lo que se debe y lo que toca en la proxima visita.</param>
/// <param name="Celdas">Por sesion: (AsignacionTurnoId, SessionNo).</param>
public sealed record DeudaDocumentosDto(
    bool HayConfiguracion,
    IReadOnlyList<DocumentoPendienteDto> Pendientes,
    IReadOnlyDictionary<(Guid TurnoId, int SessionNo), DocumentoSesionCelda> Celdas)
{
    public static readonly DeudaDocumentosDto Vacia = new(false, Array.Empty<DocumentoPendienteDto>(),
        new Dictionary<(Guid, int), DocumentoSesionCelda>());
}

/// <summary>Documento que falta para poder cerrar una historia.</summary>
public sealed record DocumentoFaltanteCierreDto(
    Guid RequisitoId, string Categoria, IReadOnlyList<string> Subcategorias, MomentoDocumentoRequerido Momento,
    int ArchivosOtraSubcategoria);

/// <summary>
/// IMP-122: documentos que cada formulario exige anexar (ej. la lista de firmas) y su deuda.
/// Se configuran en el formulario base del servicio; las evoluciones lo heredan. Cada profesional
/// debe los suyos, y cada servicio los propios.
/// </summary>
public interface IDocumentosRequeridosService
{
    Task<IReadOnlyList<DocumentoRequeridoDto>> ListarPorFormularioAsync(Guid formDefinitionId, CancellationToken ct = default);

    /// <summary>Deja como exigidos exactamente los documentos de <paramref name="items"/>.</summary>
    Task GuardarPorFormularioAsync(Guid formDefinitionId, IReadOnlyList<GuardarDocumentoRequeridoRequest> items, Guid actor, CancellationToken ct = default);

    /// <summary>Deuda de los servicios cuya fecha inicial cae en el mes (mismo criterio de la parrilla
    /// de Atencion). Sin mes: ultimos 12 meses. Alcance: <see cref="AtencionAlcance"/>.</summary>
    Task<DeudaDocumentosDto> GetDeudaAsync(Guid platformUserId, int? anio, int? mes, CancellationToken ct = default);

    /// <summary>Documentos que impiden cerrar esta historia: los que tocan en su sesion y no estan.</summary>
    Task<IReadOnlyList<DocumentoFaltanteCierreDto>> FaltantesAlCerrarAsync(Guid historiaClinicaId, CancellationToken ct = default);

    /// <summary>True si el usuario puede cerrar sin el documento, escribiendo el motivo.</summary>
    Task<bool> PuedeCerrarSinDocumentosAsync(Guid actor, CancellationToken ct = default);
}

/// <summary>El cierre se rechazo porque falta un documento exigido por el formulario (IMP-122).</summary>
public sealed class CierreSinDocumentosException(string message) : InvalidOperationException(message);
