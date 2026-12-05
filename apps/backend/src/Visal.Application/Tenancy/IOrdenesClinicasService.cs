using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

/// <summary>Item del listado de "Ordenes Clinicas" — una HC con su paciente y conteos de ordenes.</summary>
public sealed record OrdenClinicaItemDto(
    Guid HistoriaClinicaId,
    Guid PacienteId,
    string PacienteNombre,
    string PacienteTipoDoc,
    string PacienteDoc,
    string Estado,
    DateTimeOffset FechaApertura,
    DateTimeOffset? FechaCierre,
    string FormatoNombre,
    string? EspecialistaNombre,
    int MedicamentosCount,
    int ServiciosCount,
    int RemisionesCount,
    int IncapacidadesCount,
    int CertificacionesCount,
    int InsumosCount = 0,
    int RxImagCount = 0,
    int LabExtCount = 0,
    int InsExtCount = 0,
    int EscalasCount = 0,
    int EvolucionesCount = 0,
    int ConsentimientosCount = 0,
    // ── Capa 08: Revision Clinica (Ola 2) ────────────────────────────────
    /// <summary>Id de la revision viva cuando existe; null si la HC nunca entro al ciclo.</summary>
    Guid? RevisionId = null,
    /// <summary>Estado agregado de la revision. Null cuando no hay revision (HC abierta o cerrada sin solicitud).</summary>
    RevisionEstadoAgregado? RevisionEstado = null,
    /// <summary>Ultimo veredicto emitido por el agente IA. Null si el agente aun no corrio.</summary>
    RevisionResultado? RevisionAgente = null,
    /// <summary>Iteracion actual del ciclo. 1 al inicio; aumenta por cada reenvio tras rechazo.</summary>
    int? RevisionIteracion = null,
    /// <summary>Ultima nota o motivo del agente — resumen para el tooltip del chip pre-revision.</summary>
    string? RevisionAgenteResumen = null,
    /// <summary>Aseguradora (EPS) del contrato principal del paciente bajo el cual se
    /// ejecuto la atencion. Resuelta via el primer contrato del paciente en
    /// paciente_contratos (orden=1) -> Contrato.AseguradoraId.
    /// Null cuando el paciente no tiene Contrato1 configurado o esta huerfano.</summary>
    string? AseguradoraNombre = null,
    Guid? AseguradoraId = null,
    /// <summary>Sede (sucursal) donde se atiende al paciente. Resuelta via
    /// Paciente.SedeAtencionId -> Sucursal.Nombre. Null si el paciente no
    /// tiene sede configurada.</summary>
    string? SedeNombre = null,
    Guid? SedeId = null,
    /// <summary>Numero global de sesion dentro de la asignacion que origino
    /// esta HC (1..N ordenado por CreatedAt de los turnos hermanos). Se
    /// resuelve via el pivote AsignacionTurnoSesionHc -> AsignacionTurnoSesion
    /// -> AsignacionTurno y la posicion del turno en su asignacion. Null
    /// cuando la HC no vino de /atencion o quedo huerfana.</summary>
    int? SesionNumero = null,
    /// <summary>REV-12 — Cantidad de items en la tabla externa
    /// <c>HistoriaClinicaOrdenesExternas</c> con Tipo=ServicioGeneral. Se
    /// separa de <see cref="ServiciosCount"/> (esa es la tabla propia de
    /// servicios). Usado por <c>BuildAllDocsQuery</c> para decidir si incluir
    /// el bloque SRVEXT en el paquete de impresion.</summary>
    int SrvExtCount = 0,
    /// <summary>FAT — Fecha real de la atencion clinica, calculada por
    /// <c>FechaAtencionHelper</c> a partir de los campos del formulario marcados
    /// con <c>IsFechaAtencion=true</c>. Null cuando el formato no marca ningun
    /// campo o ninguno tiene valor. En /ordenes el usuario puede elegir ordenar
    /// por esta fecha o por FechaCierre.</summary>
    DateTimeOffset? FechaAtencion = null,
    /// <summary>Id del lote de asignacion (<c>AsignacionLote</c>) que agrupa TODOS
    /// los servicios que se le asignaron al paciente en una misma operacion — el
    /// "codigo de asignacion" que ata todos los servicios. Se resuelve via
    /// HC -> AsignacionTurnoSesionHc -> Sesion -> Turno -> Asignacion.LoteId.
    /// Null cuando la HC no vino de /atencion o quedo huerfana. En la UI se
    /// muestra como los primeros 8 hex del GUID (igual que el "HC N°").</summary>
    Guid? AsignacionLoteId = null,
    /// <summary>True si la HC tiene >=1 formula de medicamentos EMITIDA y ACTIVA cuyo
    /// snapshot quedo SIN firma del profesional, pero el profesional tratante hoy SI
    /// tiene firma registrada (es reparable). Habilita la accion "Reparar firma".</summary>
    bool TieneFirmaFaltante = false,
    /// <summary>True si la HC imprime SIN firma porque su profesional tratante no tiene
    /// firma registrada (o no hay profesional asignado). No es reparable por inyeccion:
    /// se resuelve registrando la firma del profesional (luego re-resuelve en vivo).</summary>
    bool ProfesionalSinFirma = false,
    /// <summary>Codigo del servicio del contrato (ServicioContrato.CodigoServicio) con el
    /// que se cargo el servicio en /asignacion. Se resuelve via la cadena HC -> sesion ->
    /// turno -> asignacion -> ServicioId -> ServicioContrato. Null si la HC no tiene cadena.</summary>
    string? CodigoServicio = null,
    /// <summary>Id de la Asignacion (servicio concreto, a.id) que origino esta HC —
    /// el nivel al que pertenece el N° de sesion. A diferencia de AsignacionLoteId
    /// (el lote que agrupa VARIOS servicios), este es UNICO por servicio. Se usa
    /// para navegar/filtrar/marcar por servicio aunque el codigo corto de 8 hex
    /// coincida entre servicios del mismo lote. Null si la HC no tiene cadena.</summary>
    Guid? AsignacionId = null,
    /// <summary>Consecutivo publico de la HC (secuencia global). Se muestra "HC-000123".</summary>
    long? HcConsecutivo = null,
    /// <summary>Consecutivo publico del lote/asignacion. Se muestra "AS-000045".</summary>
    long? AsignacionConsecutivo = null,
    /// <summary>Numero de documento (identificacion) del profesional tratante. Null si
    /// la HC no tiene profesional. Se muestra bajo el nombre del especialista.</summary>
    string? ProfesionalDocumento = null,
    /// <summary>True si la asignacion de la HC esta marcada como "folio": ese servicio
    /// NO cae en el snapshot RelacionFacturas. Se puede marcar/quitar desde el kebab.</summary>
    bool EsFolio = false,
    /// <summary>Numero de autorizacion de la asignacion (Asignacion.CodigoAutorizacion).
    /// Se muestra en el listado con su boton de copiar. Null si no tiene.</summary>
    string? CodigoAutorizacion = null,
    /// <summary>Numero de grupo de "texto repetido": las HCs del MISMO formato cuyo texto
    /// clinico (narrativa) es identico comparten el mismo numero. Null cuando el filtro de
    /// texto repetido esta apagado o la HC no pertenece a ningun grupo duplicado.</summary>
    int? GrupoTextoRepetido = null,
    /// <summary>Texto clinico (narrativa) compartido por el grupo — para mostrar "que texto se
    /// repitio". Solo se llena cuando la HC pertenece a un grupo de texto repetido.</summary>
    string? TextoRepetido = null,
    /// <summary>El texto repetido desglosado POR CAMPO (label del campo + su valor), para ver
    /// de que campo salio cada fragmento. Solo se llena en grupos de texto repetido.</summary>
    IReadOnlyList<CampoRepetidoDto>? TextoRepetidoCampos = null,
    /// <summary>Descripcion/nombre del servicio del contrato (ServicioContrato.Descripcion) con el
    /// que se cargo el servicio en /asignacion. Se resuelve por la misma cadena que
    /// <see cref="CodigoServicio"/>. Null si la HC no tiene cadena o el servicio no tiene descripcion.</summary>
    string? DescripcionServicio = null,
    /// <summary>IMP-92: codigo del formato de la HC (FormDefinition.Codigo). Lo usa la revision
    /// masiva para dejar por fuera los formatos excluidos de la revision IA.</summary>
    string? FormatoCodigo = null);

/// <summary>Un campo que aporto al texto repetido: su etiqueta (label del schema) y el valor.</summary>
public sealed record CampoRepetidoDto(string Label, string Texto);

public sealed record OrdenesClinicasFiltro(
    string? PacienteTexto = null,
    DateOnly? Desde = null,
    DateOnly? Hasta = null,
    string? Especialista = null,
    // Por defecto ahora traemos todas (abiertas + cerradas). El listado marca
    // el estado con un tag y la UI bloquea Consultar/Imprimir para las abiertas.
    bool SoloCerradas = false,
    /// <summary>Filtra HCs cuya EPS (via Contrato1 del paciente) sea esta aseguradora.</summary>
    Guid? AseguradoraId = null,
    /// <summary>Filtra HCs cuyo paciente atienda en esta sede (SedeAtencionId).</summary>
    Guid? SucursalId = null,
    /// <summary>Filtra HCs por Codigo (o CodigoSecundario) del FormDefinition.
    /// Ejemplo: "HC-FO-08". Vacio = todos los formatos.</summary>
    string? FormatoCodigo = null,
    /// <summary>Filtra por el "HC N°" que ve el usuario: los primeros 8 hex del
    /// GUID de la HC (ej. "019F973B"). Case-insensitive y por prefijo, asi que
    /// sirve el codigo completo o una parte. Vacio = sin filtro.</summary>
    string? CodigoHc = null,
    /// <summary>Filtra por el "codigo de asignacion" (lote) que ata todos los
    /// servicios del paciente: los primeros hasta 8 hex del GUID del
    /// <c>AsignacionLote</c>. Case-insensitive y por prefijo. Trae todas las HCs
    /// cuyos servicios cuelgan de ese lote. Vacio = sin filtro.</summary>
    string? CodigoAsignacion = null,
    /// <summary>Si true, solo trae HCs con formulas emitidas activas SIN firma en el
    /// snapshot y con profesional que hoy si tiene firma (reparables).</summary>
    bool SoloSinFirma = false,
    /// <summary>Filtra por el numero de autorizacion de la asignacion
    /// (Asignacion.CodigoAutorizacion, CONTIENE, case-insensitive). Vacio = sin filtro.</summary>
    string? CodigoAutorizacion = null,
    /// <summary>Si true, solo trae HCs cuyo texto clinico (narrativa) es IDENTICO al de otra(s)
    /// HC del MISMO formato dentro del resultado (deteccion de copy-paste). Cada grupo de
    /// duplicados comparte un numero en <see cref="OrdenClinicaItemDto.GrupoTextoRepetido"/>.</summary>
    bool SoloTextoRepetido = false,
    /// <summary>Filtra por el CUPS/codigo del servicio (ServicioContrato.CodigoServicio) O por la
    /// descripcion/nombre del servicio (ServicioContrato.Descripcion), CONTIENE, case-insensitive y
    /// sin tildes. Sirve el codigo exacto o parte del nombre. Vacio = sin filtro. Se aplica en
    /// memoria sobre el resultado (dentro del tope de 5000, igual que el filtro de texto repetido).</summary>
    string? ServicioTexto = null,
    /// <summary>Rango sobre la FECHA DE ASIGNACION: la fecha inicial de la asignacion
    /// (Asignacion.FechaInicio) de la que cuelga la HC (pivote sesion -> turno -> asignacion).
    /// Independiente del rango Desde/Hasta (fecha de atencion); si vienen ambos se combinan
    /// (AND). Las HC sin vinculo a una asignacion quedan fuera cuando este rango se usa.</summary>
    DateOnly? AsigDesde = null,
    DateOnly? AsigHasta = null);

public sealed record AseguradoraOpcionDto(Guid Id, string Nombre);
public sealed record SucursalOpcionDto(Guid Id, string Nombre);
public sealed record FormatoHcOpcionDto(string Codigo, string Nombre);

public interface IOrdenesClinicasService
{
    Task<IReadOnlyList<OrdenClinicaItemDto>> BuscarAsync(
        OrdenesClinicasFiltro filtro, CancellationToken ct = default);

    /// <summary>Lista de nombres distintos de especialistas para popular el dropdown.</summary>
    Task<IReadOnlyList<string>> ListarEspecialistasAsync(CancellationToken ct = default);

    /// <summary>Lista de aseguradoras que aparecen realmente en /ordenes (via Contrato1
    /// de los pacientes que tienen HCs). Ordenadas por nombre. Sirve para el dropdown
    /// de filtro EPS.</summary>
    Task<IReadOnlyList<AseguradoraOpcionDto>> ListarAseguradorasAsync(CancellationToken ct = default);

    /// <summary>Lista de sucursales que aparecen realmente en /ordenes (via
    /// SedeAtencionId de los pacientes que tienen HCs). Ordenadas por nombre.</summary>
    Task<IReadOnlyList<SucursalOpcionDto>> ListarSucursalesAsync(CancellationToken ct = default);

    /// <summary>Lista de formatos (FormDefinition) que aparecen realmente en las
    /// HCs del tenant. Sirve para el dropdown Formato HC. Ordenados por codigo.</summary>
    Task<IReadOnlyList<FormatoHcOpcionDto>> ListarFormatosAsync(CancellationToken ct = default);

    /// <summary>Exporta el listado filtrado a Excel (.xlsx). Aplica los mismos
    /// filtros que <see cref="BuscarAsync"/> — el archivo refleja exactamente
    /// lo que el usuario ve en la tabla.</summary>
    Task<OrdenesArchivoExportado> ExportarExcelAsync(OrdenesClinicasFiltro filtro, CancellationToken ct = default);

    /// <summary>Repara las firmas faltantes de las formulas EMITIDAS y ACTIVAS de una
    /// HC: inyecta en el snapshot congelado la firma vigente del profesional tratante
    /// cuando el pie quedo sin firma (se emitio antes de que la registrara). No toca
    /// medicamentos ni el codigo/QR. Devuelve cuantas emisiones se repararon.</summary>
    Task<int> RepararFirmasPorHistoriaAsync(Guid historiaClinicaId, Guid actor, CancellationToken ct = default);

    /// <summary>Repara TODAS las firmas faltantes de formulas emitidas activas del
    /// tenant (bulk). Devuelve cuantas emisiones se repararon.</summary>
    Task<int> RepararFirmasFaltantesAsync(Guid actor, CancellationToken ct = default);
}

/// <summary>Archivo binario listo para servir por HTTP.</summary>
public sealed record OrdenesArchivoExportado(byte[] Contenido, string MimeType, string NombreArchivo);
