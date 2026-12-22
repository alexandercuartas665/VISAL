using Visal.Domain.Enums;

namespace Visal.Application.Facturacion;

/// <summary>
/// Command para <c>GenerarAsync</c>. El servicio arma el nombre por defecto si
/// <see cref="Nombre"/> es null (patron "{Tipo} {Timestamp}").
/// </summary>
public sealed record GenerarSnapshotCmd(
    TipoSnapshot Tipo,
    string? Nombre,
    string FiltrosJson,
    // Version del sistema (AppVersion.Current) con la que se genera. La pasa el
    // caller (capa web) porque AppVersion vive en SuperAdmin, no en Application.
    string? VersionApp = null);

/// <summary>Filtros del listado de snapshots.</summary>
public sealed record FiltrosListaSnapshotDto(
    Guid? UsuarioId = null,
    DateOnly? FechaInicio = null,
    DateOnly? FechaFin = null,
    Guid? AseguradoraId = null,
    // Sede (sucursal) por la que se filtra. Como la sede del snapshot es derivada
    // de FiltrosJson.sucursalIds (no una columna), el filtro se aplica en memoria:
    // pasan los snapshots cuyas sucursales incluyen esta, y tambien los de "Todas"
    // (sin sucursales, que cubren cualquier sede).
    Guid? SucursalId = null);

/// <summary>Fila del listado.</summary>
public sealed record FacturacionSnapshotDto(
    Guid Id,
    string Nombre,
    TipoSnapshot Tipo,
    EstadoSnapshot Estado,
    DateTimeOffset FechaEjecucionInicio,
    DateTimeOffset? FechaEjecucionFin,
    int? DuracionMs,
    int TotalFilas,
    Guid? CreadoPor,
    Guid? ArchivadoPor,
    string? MotivoArchivado,
    DateTimeOffset? FechaArchivado,
    string? ErrorMensaje,
    Guid? AseguradoraId,
    string? AseguradoraNombre,
    string? VersionApp = null,
    // Nombre/email del usuario que creo el snapshot (resuelto de CreadoPor via
    // tenant_users). Null si no se pudo resolver.
    string? CreadoPorNombre = null,
    // Sede(s) del snapshot, derivadas de FiltrosJson.sucursalIds. SedeNombre = texto
    // corto para la columna ("Todas" / nombre unico / "Varias (N)"); SedeDetalle =
    // lista completa de nombres para el tooltip.
    string? SedeNombre = null,
    string? SedeDetalle = null);

/// <summary>Vista detallada de un snapshot (metadata + columnas del builder).</summary>
public sealed record FacturacionSnapshotDetalleDto(
    FacturacionSnapshotDto Metadata,
    IReadOnlyList<string> Columnas,
    string FiltrosJson,
    string? CreadoPorNombre = null);

/// <summary>
/// Paciente distinto dentro de un snapshot (agrupado por documento), con su
/// nombre, tipo de documento, autorizaciones y numero de servicios/filas. Base
/// del resumen de tipologias/archivos que se generarian por paciente.
/// </summary>
public sealed record PacienteSnapshotDto(
    string Documento,
    string TipoDocumento,
    string Nombre,
    IReadOnlyList<string> Autorizaciones,
    int Servicios,
    // Codigo de habilitacion de la sede que atendio (columna "codigo habilitacion"
    // del snapshot) — el "id de la sede" para armar el nombre de archivo. "" si no viene.
    string CodigoHabilitacionSede = "");

/// <summary>Resultado de completar los codigos de trazabilidad de un snapshot.</summary>
public sealed record CompletarCodigosResultado(
    bool Ok,
    string Mensaje,
    int FilasReparadas,
    int TotalFilas);

/// <summary>Filtro por columna del detalle de un snapshot. Varios se combinan con AND (cascada).
/// La columna debe existir en el catalogo del builder. <paramref name="Operador"/> es uno de
/// <see cref="SnapshotFiltroOperador"/> (null = "contiene", compatibilidad con filtros guardados).</summary>
public sealed record FiltroColumna(string Columna, string Valor, string? Operador = null);

/// <summary>Un criterio de orden de la vista "Ver" (columna + direccion).</summary>
public sealed record SnapshotOrdenCrit(string Col, bool Desc);

/// <summary>
/// Orden y agrupacion de la vista "Ver" de un snapshot, para que la descarga xlsx
/// salga igual que la pantalla. <see cref="Orden"/> se aplica en cascada; <see cref="Grupos"/>
/// inserta una cabecera de grupo con conteo por nivel (anidadas). Vacio = orden natural.
/// </summary>
public sealed record SnapshotVistaOrden(
    IReadOnlyList<SnapshotOrdenCrit> Orden,
    IReadOnlyList<string> Grupos);

/// <summary>Resultado paginado de un ListarFilas.</summary>
public sealed record PagedResult<T>(
    IReadOnlyList<T> Items,
    int Total,
    int Pagina,
    int TamanoPagina);

/// <summary>Entrada del historial de cambios de celdas de un snapshot.</summary>
public sealed record CambioCeldaDto(
    Guid Id,
    Guid FilaId,
    int NumeroFila,
    string ColumnaOriginal,
    string? ValorAntes,
    string? ValorDespues,
    Guid ActorUserId,
    DateTimeOffset Fecha,
    string? Motivo);

/// <summary>
/// Motor generico de snapshots de facturacion. Los tipos concretos aportan un
/// <see cref="ISnapshotBuilder"/>; el motor orquesta ciclo de vida, persistencia
/// paginada y archivado.
/// </summary>
public interface IFacturacionSnapshotService
{
    /// <summary>
    /// Genera un snapshot sincronicamente. Levanta la fila metadata, corre el
    /// builder y persiste filas. Devuelve el id del snapshot cualquiera sea el
    /// resultado (Vigente o Fallido) — el caller consulta <c>Obtener</c> para el
    /// estado final.
    /// </summary>
    Task<Guid> GenerarAsync(GenerarSnapshotCmd cmd, Guid actor, CancellationToken ct = default);

    /// <summary>Lista snapshots del tenant activo. <c>estado</c> filtra Vigentes o Archivados.</summary>
    Task<IReadOnlyList<FacturacionSnapshotDto>> ListarAsync(
        EstadoSnapshot estado,
        TipoSnapshot? tipo = null,
        FiltrosListaSnapshotDto? filtros = null,
        CancellationToken ct = default);

    /// <summary>Devuelve la metadata + columnas + filtros del snapshot.</summary>
    Task<FacturacionSnapshotDetalleDto?> ObtenerAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Devuelve una pagina de filas del snapshot. <c>ordenColumna</c> es opcional; si es
    /// null se ordena por <c>NumeroFila</c>. <c>buscar</c> hace ILIKE sobre <c>DatosJson::text</c>
    /// (texto libre global). <c>filtros</c> son filtros POR COLUMNA apilables (se combinan con
    /// AND): cada uno aplica su operador (SnapshotFiltroOperador) sobre <c>datos_json-&gt;&gt;columna</c>. La columna se valida
    /// contra el catalogo del builder (whitelist) para evitar inyeccion.
    /// Cada fila del resultado es un diccionario columna -&gt; valor.
    /// </summary>
    Task<PagedResult<IReadOnlyDictionary<string, object?>>> ListarFilasAsync(
        Guid snapshotId,
        int pagina,
        int tamanoPagina,
        string? ordenColumna = null,
        bool ordenDesc = false,
        string? buscar = null,
        IReadOnlyList<FiltroColumna>? filtros = null,
        string? colorFiltro = null,
        string? observacionFiltro = null,
        CancellationToken ct = default);

    /// <summary>
    /// Mueve el snapshot a Archivado. Requiere <paramref name="motivo"/> no vacio (min 10 chars).
    /// Falla si el snapshot no esta Vigente.
    /// </summary>
    Task ArchivarAsync(Guid id, string motivo, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Mueve el snapshot a Facturado (enviado a facturacion). NO requiere motivo.
    /// Falla si el snapshot no esta Vigente.
    /// </summary>
    Task FacturarAsync(Guid id, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Exporta el snapshot en xlsx. Los headers respetan EXACTAMENTE los nombres del
    /// builder (incluyendo tildes rotas del template original). Devuelve null si el
    /// snapshot no existe o no es del tenant activo.
    /// <paramref name="vista"/> opcional replica el orden y la agrupacion de la pantalla
    /// "Ver" (columnas agrupadas insertan una cabecera con conteo por nivel; el resto se
    /// ordena en cascada). Null o vacio = orden natural (NumeroFila), como el CSV.
    /// </summary>
    Task<ArchivoExportado?> ExportarExcelAsync(Guid id, SnapshotVistaOrden? vista = null, CancellationToken ct = default);

    /// <summary>
    /// Exporta el snapshot en CSV con separador ; y encoding UTF-8 con BOM (para que
    /// Excel Colombia lo abra bien). Devuelve null si no existe o no es del tenant.
    /// </summary>
    Task<ArchivoExportado?> ExportarCsvAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Exporta el snapshot como JSON RIPS (Resolucion 2275 de 2023). UTF-8 puro sin BOM,
    /// llaves nulas omitidas. R1 emite esqueleto; R2 hidrata NIT del tenant y valida
    /// que numFactura no venga vacio. El endpoint mapea el resultado asi:
    /// Archivo != null -> 200 File; Errores != vacio -> 422 con la lista;
    /// snapshot no existe -> Archivo=null y Errores vacio (endpoint devuelve 404).
    /// <paramref name="ignorarValidacion"/>=true genera el archivo incluso si hay errores
    /// (util para depuracion / prueba manual contra el validador MinSalud). En ese caso
    /// el resultado trae <b>ambos</b>: <c>Archivo != null</c> y <c>Errores != vacio</c>.
    /// </summary>
    Task<RipsExportResult> ExportarJsonRipsAsync(Guid id, bool ignorarValidacion = false, CancellationToken ct = default);

    /// <summary>
    /// Bulk-fill: asigna <paramref name="valorNuevo"/> a la misma <paramref name="columna"/>
    /// en TODAS las filas del snapshot. Registra un cambio en la trazabilidad por cada
    /// fila que efectivamente cambio (las que ya tenian el valor destino no se tocan).
    /// Devuelve el numero de filas actualizadas. Solo permitido en snapshots Vigentes.
    /// </summary>
    Task<int> ActualizarColumnaEnLoteAsync(
        Guid snapshotId,
        string columna,
        string? valorNuevo,
        Guid actor,
        string? motivo = null,
        CancellationToken ct = default);

    /// <summary>
    /// Actualiza el valor de una celda especifica del snapshot y persiste el cambio
    /// en la tabla de trazabilidad. Solo permitido en snapshots Vigentes.
    /// <paramref name="valorNuevo"/> = null limpia la celda.
    /// <paramref name="motivo"/> es opcional pero recomendado.
    /// Devuelve true si hubo cambio, false si el valor era igual (no se registra).
    /// </summary>
    Task<bool> ActualizarValorCeldaAsync(
        Guid snapshotId,
        Guid filaId,
        string columna,
        string? valorNuevo,
        Guid actor,
        string? motivo = null,
        CancellationToken ct = default);

    /// <summary>Historial completo de cambios manuales sobre un snapshot, mas reciente primero.</summary>
    Task<IReadOnlyList<CambioCeldaDto>> ListarCambiosAsync(Guid snapshotId, CancellationToken ct = default);

    /// <summary>
    /// Marca (o desmarca) el color de resaltado persistente de una fila del snapshot.
    /// <paramref name="color"/> es un hex corto (#rgb / #rrggbb); null o invalido quita
    /// el color. Es una marca visual del usuario — no toca los datos ni la auditoria de
    /// celdas — y se permite en cualquier estado del snapshot.
    /// </summary>
    Task SetColorFilaAsync(
        Guid snapshotId,
        Guid filaId,
        string? color,
        Guid actor,
        CancellationToken ct = default);

    /// <summary>Set/clear de la observacion (nota manual) de una fila del snapshot.
    /// Vacio/null borra la nota.</summary>
    Task SetObservacionFilaAsync(
        Guid snapshotId,
        Guid filaId,
        string? observacion,
        Guid actor,
        CancellationToken ct = default);

    /// <summary>
    /// Completa las columnas de trazabilidad ("HC N°" y "Cód. Asignación") en un snapshot
    /// que se genero antes de que existieran. SEGURO: re-ejecuta el MISMO builder con los
    /// filtros guardados del snapshot y solo escribe los codigos si la reconstruccion
    /// alinea 1:1 con las filas congeladas (mismo conteo + mismo documento y fecha de
    /// suministro por fila). Si algo no alinea (los datos cambiaron desde que se genero),
    /// NO toca nada y devuelve el motivo — en ese caso hay que regenerar el snapshot.
    /// No sobrescribe codigos ya presentes.
    /// </summary>
    Task<CompletarCodigosResultado> CompletarCodigosSnapshotAsync(Guid snapshotId, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Pacientes distintos del snapshot (agrupados por documento/Identificación),
    /// con nombre armado, autorizaciones y numero de servicios. Usado por el
    /// resumen de tipologias/archivos del detalle del snapshot.
    /// </summary>
    Task<IReadOnlyList<PacienteSnapshotDto>> ListarPacientesSnapshotAsync(
        Guid snapshotId, CancellationToken ct = default);

    /// <summary>
    /// IMP-146 (servidor MCP): agrega al snapshot Vigente las filas de las HC indicadas, armadas con el MISMO
    /// builder y las mismas reglas del snapshot (EPS del snapshot, contrato, gate de revision, paquetes), sin
    /// mirar el periodo. Por defecto omite las HC que ya tienen fila (columna "HC No."). Cada fila agregada
    /// deja traza en facturacion_snapshot_fila_cambios. No toca la HC ni la asignacion.
    /// </summary>
    Task<AgregarFilasResultado> AgregarFilasDesdeHcAsync(
        Guid snapshotId, IReadOnlyList<Guid> historiaClinicaIds, Guid actor, string motivo,
        bool permitirDuplicadas = false, CancellationToken ct = default);

    /// <summary>
    /// IMP-146 (servidor MCP): quita una fila de un snapshot Vigente. Exige motivo. La traza guarda la fila
    /// completa como valor anterior (recortada a 4000 caracteres; la copia completa va en la auditoria).
    /// </summary>
    Task<string> QuitarFilaAsync(Guid snapshotId, Guid filaId, Guid actor, string motivo, CancellationToken ct = default);
}

/// <summary>IMP-146: fila agregada a un snapshot desde una HC.</summary>
public sealed record FilaAgregadaDto(Guid FilaId, int NumeroFila, string? Hc, string? CodAsignacion, string? Servicio, object? ValorTotal);

/// <summary>IMP-146: resultado de agregar filas desde HC (las omitidas llevan la razon en texto).</summary>
public sealed record AgregarFilasResultado(IReadOnlyList<FilaAgregadaDto> Agregadas, IReadOnlyList<string> Omitidas);

/// <summary>
/// Archivo binario producto de un export. La capa de presentacion lo devuelve al cliente
/// via Results.File.
/// </summary>
public sealed record ArchivoExportado(byte[] Contenido, string MimeType, string NombreArchivo);

/// <summary>
/// Resultado del export JSON RIPS: o el archivo listo para descarga, o la lista de
/// errores de validacion. Si ambos son vacios, el snapshot no existe (404).
/// </summary>
public sealed record RipsExportResult(ArchivoExportado? Archivo, IReadOnlyList<string> Errores);
