namespace Visal.Application.Tenancy;

public sealed record NotaMedicaDto(
    Guid Id,
    Guid HistoriaClinicaId,
    Guid PacienteId,
    string CodigoUnico,
    DateOnly FechaNota,
    TimeOnly? HoraNota,
    int? SessionNo,
    string Contenido,
    string? EspecialistaNombre,
    string Estado,            // "Parcial" | "Definitivo"
    string Criticidad,        // "Estable" | "Vigilancia" | "Alerta" | "Critico"
    string? FirmaDataUrl,
    string? FirmaPacienteDataUrl,
    DateTimeOffset CreatedAt);

public sealed record NotaMedicaTarjetaDto(
    Guid Id,
    string CodigoUnico,
    DateOnly FechaNota,
    TimeOnly? HoraNota,
    int? SessionNo,
    string ContenidoPreview,  // primeros ~200 chars
    string? EspecialistaNombre,
    string Estado,
    string Criticidad,
    string? FormatoCodigo,    // del FormDefinition de la HC
    string? FormatoNombre);

public sealed record NotaConteoDto(int Definitivas, int Parciales);

public sealed record GuardarNotaRequest(
    Guid? Id,
    Guid HistoriaClinicaId,
    Guid PacienteId,
    Guid? AsignacionTurnoId,
    int? SessionNo,
    DateOnly FechaNota,
    TimeOnly? HoraNota,
    string Contenido,
    string Estado,
    string Criticidad,
    string? FirmaDataUrl,
    string? EspecialistaNombre = null,
    string? FirmaPacienteDataUrl = null);

public sealed record NotaDocumentoDto(
    Guid Id,
    Guid? NotaMedicaId,
    string NombreOriginal,
    string RutaArchivo,
    string? TipoMime,
    long Tamano,
    string? Categoria,
    string? TipoTerapia,
    string? Mes,
    string? Anotaciones,
    DateTimeOffset CreatedAt,
    // Segundo nivel de la tipologia (opcional) y nombre del usuario que subio el
    // archivo (resuelto desde CreatedBy). Opcionales para no romper constructores
    // existentes que no los informan.
    string? Subcategoria = null,
    string? SubidoPor = null,
    // Fecha efectiva (editable) del documento. Distinta de CreatedAt (carga).
    DateTimeOffset? FechaDocumento = null);

/// <summary>Documento extendido con datos de la nota a la que pertenece. Lo usa el
/// tab "Documentos" de Admision para mostrar contexto de cada adjunto (fecha y
/// codigo de la nota origen).</summary>
public sealed record DocumentoPacienteDto(
    Guid Id,
    Guid? NotaMedicaId,
    string NombreOriginal,
    string RutaArchivo,
    string? TipoMime,
    long Tamano,
    string? Categoria,
    string? TipoTerapia,
    string? Mes,
    string? Anotaciones,
    DateTimeOffset CreatedAt,
    // Datos de la nota origen para mostrar contexto.
    DateOnly? FechaNota,
    string? CodigoNota,
    string? Estado,
    // True cuando el documento NO cuelga de una HC ni de una nota medica: es un
    // Documento NO atado a una nota medica: adjunto "Directo" (subido desde Admision o
    // firma del paciente) o documento externo de una HC (p.ej. scan de WhatsApp). Solo
    // estos permiten editar su categoria/tipologia; los anexos de una nota medica no.
    bool EsLibre = false,
    // Segundo nivel de la tipologia (opcional) y usuario que subio el archivo.
    string? Subcategoria = null,
    string? SubidoPor = null,
    // Fecha efectiva (editable) del documento. Distinta de CreatedAt (carga).
    DateTimeOffset? FechaDocumento = null,
    // Historia clinica de ORIGEN del documento: la HC a la que esta atado directamente
    // (documento externo de la HC) o, si es anexo de una nota medica, la HC de esa nota.
    // Null = documento suelto del paciente (se puede enlazar desde Admision).
    Guid? HistoriaClinicaId = null,
    string? CodigoHc = null,
    DateTimeOffset? FechaAtencionHc = null,
    string? FormatoHc = null,
    // Profesional de la HC de origen y su(s) subcategoria(s) del modulo Profesionales
    // (IMP-76): se muestran debajo del codigo HC en la columna Historia.
    string? ProfesionalHc = null,
    string? SubcategoriaProfesionalHc = null,
    // Paciente dueno del documento. Lo llena la consulta GLOBAL (modulo Documentos);
    // en la vista por paciente de Admision basta el PacienteId.
    Guid? PacienteId = null,
    string? PacienteNombre = null,
    string? PacienteDocumento = null);

/// <summary>Filtros de la consulta GLOBAL de documentos de pacientes (modulo /documentos).</summary>
/// <param name="Categoria">Tipologia exacta; <see cref="SinCategoria"/> = documentos sin tipologia; null = todas.</param>
/// <param name="Subcategoria">Subcategoria exacta (null = todas).</param>
/// <param name="Paciente">Texto contenido en el nombre o el numero de documento del paciente.</param>
/// <param name="Texto">Texto contenido en el nombre del archivo o su observacion.</param>
/// <param name="Historia">"con" = con historia de origen, "sin" = sueltos, null = todos.</param>
/// <param name="CampoFecha">"doc" filtra por fecha del documento; cualquier otro valor, por fecha de carga.</param>
public sealed record DocumentosGlobalFiltro(
    string? Categoria = null,
    string? Subcategoria = null,
    string? Paciente = null,
    string? Texto = null,
    string? Historia = null,
    string? CampoFecha = null,
    DateOnly? Desde = null,
    DateOnly? Hasta = null,
    int Pagina = 1,
    int TamanoPagina = 50)
{
    public const string SinCategoria = "__sin__";
}

public sealed record DocumentosGlobalPagina(IReadOnlyList<DocumentoPacienteDto> Items, int Total);

/// <summary>Historia clinica del paciente candidata para enlazar un documento suelto
/// (modal "Enlazar a historia clinica" del tab Documentos de Admision).</summary>
public sealed record HcEnlazableDto(
    Guid Id,
    string Codigo,
    DateTimeOffset? FechaAtencion,
    DateTimeOffset FechaApertura,
    string? FormatoCodigo,
    string? FormatoNombre,
    string? Profesional,
    string Estado,
    // Cuantos archivos de tipologia "Lista de firmas" cuelgan ya de esta HC (directos o via
    // nota medica). El modal permite ver solo las HC que aun no tienen ninguno.
    int ListasFirmas = 0);

public sealed record AdjuntarDocumentoRequest(
    Guid NotaMedicaId,
    string NombreOriginal,
    string RutaArchivo,
    string? TipoMime,
    long Tamano,
    string? Categoria,
    string? TipoTerapia,
    string? Mes,
    string? Anotaciones);

/// <summary>
/// Request para subir un documento externo asociado directamente a una HC
/// (sin nota medica de por medio). Usado por la pestana "Documentos externos"
/// del modal de HC. El documento queda ligado a HistoriaClinicaId + PacienteId
/// para aparecer en ambas vistas: "Archivos de esta HC" y "Documentos del paciente".
/// </summary>
public sealed record AdjuntarDocumentoHcRequest(
    Guid HistoriaClinicaId,
    Guid PacienteId,
    string NombreOriginal,
    string RutaArchivo,
    string? TipoMime,
    long Tamano,
    string? Categoria,
    string? Anotaciones,
    string? Subcategoria = null,
    DateTimeOffset? FechaDocumento = null);

/// <summary>
/// Request para subir un documento "libre" al paciente desde el tab Documentos
/// de <c>/admision</c> — sin nota medica y sin HC de por medio. El documento
/// queda ligado solo al paciente y aparece en su historial global. Se usa cuando
/// el operador de admision necesita adjuntar consentimientos previos, escaneos
/// de identificacion, autorizaciones, etc. antes de que exista cualquier HC o
/// nota medica del paciente.
/// </summary>
public sealed record AdjuntarDocumentoPacienteRequest(
    Guid PacienteId,
    string NombreOriginal,
    string RutaArchivo,
    string? TipoMime,
    long Tamano,
    string? Categoria,
    string? Anotaciones,
    string? Subcategoria = null,
    DateTimeOffset? FechaDocumento = null);

/// <summary>
/// Resultado de la validacion previa antes de abrir el modulo de notas.
/// Ok=false significa que el profesional debe primero crear / renovar la HC
/// del paciente para el formato que pide el servicio. HistoriaId es el id
/// de la HC vigente que satisface la regla (si Ok=true).
/// </summary>
public sealed record ValidarHcParaNotaResult(
    bool Ok, string Mensaje, Guid? HistoriaId);

public interface INotaMedicaService
{
    /// <summary>Notas de una HC (todas: parciales y definitivas).</summary>
    Task<IReadOnlyList<NotaMedicaDto>> ListarPorHistoriaAsync(
        Guid historiaId, CancellationToken ct = default);

    /// <summary>Conteo {definitivas, parciales} para el indicador X/Y de la pestana.</summary>
    Task<NotaConteoDto> ContarPorHistoriaAsync(
        Guid historiaId, CancellationToken ct = default);

    /// <summary>Notas anteriores del MISMO paciente (todas las HCs). Tarjetas.</summary>
    Task<IReadOnlyList<NotaMedicaTarjetaDto>> ListarHistorialPacienteAsync(
        Guid pacienteId, CancellationToken ct = default);

    /// <summary>
    /// Devuelve las notas Definitivas del paciente con contenido completo, para
    /// impresion masiva ("Imprimir notas del paciente" en /ordenes). Filtros
    /// opcionales: formatoCodigo restringe a HCs de ese formato (via Codigo o
    /// CodigoSecundario del FormDefinition); desde/hasta acotan por FechaNota.
    /// Ordenado por fecha desc para que la impresion muestre lo mas reciente
    /// primero. Solo notas Definitivas — las Parciales/borrador quedan fuera.
    /// </summary>
    Task<IReadOnlyList<NotaMedicaDto>> ListarNotasCompletasPorPacienteAsync(
        Guid pacienteId, string? formatoCodigo, DateOnly? desde, DateOnly? hasta,
        CancellationToken ct = default);

    Task<NotaMedicaDto?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Antes de abrir el editor de notas en /atencion, valida que exista una HC
    /// para el paciente con el formato exigido por el servicio (formatoCodigo),
    /// y que esa HC este dentro del rango de "Validez de Historia Clinica (Meses)"
    /// configurado en la empresa. Si no cumple devuelve Ok=false con el mensaje
    /// orientativo para el usuario.
    /// </summary>
    Task<ValidarHcParaNotaResult> ValidarHcParaNotaAsync(
        Guid pacienteId, string? formatoCodigo, CancellationToken ct = default);

    Task<NotaMedicaDto> GuardarAsync(
        GuardarNotaRequest req, Guid actorUserId, CancellationToken ct = default);

    Task<bool> EliminarAsync(Guid id, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Cambia solo la criticidad (usado por el drag&drop del kanban).</summary>
    Task<bool> ActualizarCriticidadAsync(
        Guid id, string criticidad, Guid actorUserId, CancellationToken ct = default);

    // ---- Documentos adjuntos ----
    Task<IReadOnlyList<NotaDocumentoDto>> ListarDocumentosAsync(
        Guid notaId, CancellationToken ct = default);

    /// <summary>Documentos de TODAS las notas del paciente (para el tab Documentos
    /// del modulo Admision). Devuelve con datos de la nota origen para mostrar
    /// contexto.</summary>
    Task<IReadOnlyList<DocumentoPacienteDto>> ListarDocumentosPorPacienteAsync(
        Guid pacienteId, CancellationToken ct = default);

    /// <summary>Consulta GLOBAL (todos los pacientes del tenant) de documentos anexos, paginada,
    /// con los mismos datos que el tab Documentos de Admision + el paciente de cada archivo.</summary>
    Task<DocumentosGlobalPagina> ListarDocumentosGlobalAsync(
        DocumentosGlobalFiltro filtro, CancellationToken ct = default);

    Task<NotaDocumentoDto> AdjuntarDocumentoAsync(
        AdjuntarDocumentoRequest req, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Documentos externos atados directamente a una HC (via HistoriaClinicaId
    /// no null). Los subidos desde la pestana "Documentos externos" del modal de HC.</summary>
    Task<IReadOnlyList<NotaDocumentoDto>> ListarDocumentosPorHistoriaAsync(
        Guid historiaId, CancellationToken ct = default);

    /// <summary>Sube un documento externo asociado a la HC + paciente. No requiere nota.</summary>
    Task<NotaDocumentoDto> AdjuntarDocumentoHcAsync(
        AdjuntarDocumentoHcRequest req, Guid actorUserId, CancellationToken ct = default);

    /// <summary>
    /// Adjunta un documento directamente al paciente (sin nota ni HC). Usado
    /// por el tab Documentos de <c>/admision</c>. Verifica que el paciente
    /// exista en el tenant activo.
    /// </summary>
    Task<NotaDocumentoDto> AdjuntarDocumentoPacienteAsync(
        AdjuntarDocumentoPacienteRequest req, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Actualiza la categoria (tipologia) de un documento existente.
    /// null o vacio borra la categoria. Task ADM3. Como la subcategoria pertenece a la
    /// tipologia, al cambiar la categoria a un valor distinto se limpia la subcategoria.</summary>
    Task<bool> ActualizarCategoriaDocumentoAsync(
        Guid documentoId, string? categoria, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Actualiza solo la subcategoria (segundo nivel) de un documento. null/vacio
    /// la borra. Mismo gate que la categoria: solo documentos no atados a una nota medica.</summary>
    Task<bool> ActualizarSubcategoriaDocumentoAsync(
        Guid documentoId, string? subcategoria, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Edicion combinada de los metadatos de un documento externo/libre en una sola
    /// operacion atomica: tipologia (categoria), subcategoria, anotaciones (observacion) y fecha
    /// del documento. Si la categoria cambia a un valor distinto, la subcategoria queda la que se
    /// pase en <paramref name="subcategoria"/> (coherente con el select dependiente de la UI).
    /// Mismo gate: solo documentos no atados a una nota medica.</summary>
    Task<bool> ActualizarDocumentoEditableAsync(
        Guid documentoId, string? categoria, string? subcategoria, string? anotaciones,
        DateTimeOffset? fechaDocumento, Guid actorUserId, CancellationToken ct = default);

    Task<bool> EliminarDocumentoAsync(Guid documentoId, Guid actorUserId, CancellationToken ct = default);

    /// <summary>Historias clinicas del paciente (no inactivas) para elegir a cual enlazar un
    /// documento suelto. Mas recientes primero.</summary>
    Task<IReadOnlyList<HcEnlazableDto>> ListarHcEnlazablesAsync(
        Guid pacienteId, CancellationToken ct = default);

    /// <summary>Enlaza un documento SUELTO del paciente (sin nota medica y sin HC) a una
    /// historia clinica del MISMO paciente. Si <paramref name="usarFechaAtencion"/> es true,
    /// la fecha del documento pasa a ser la fecha de atencion de la HC. Queda auditado.</summary>
    Task EnlazarDocumentoAHistoriaAsync(
        Guid documentoId, Guid historiaClinicaId, bool usarFechaAtencion, Guid actorUserId,
        CancellationToken ct = default);
}
