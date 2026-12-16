namespace Visal.Application.Tenancy;

/// <summary>Un contacto de emergencia del paciente. El paciente puede tener varios.</summary>
public sealed record PacienteContactoEmergenciaDto(
    Guid? Id, string Nombre, string? Parentesco, string CodigoPais, string? Telefono, int Orden,
    // Firma del acompañante — data URL (image/png base64) capturada con canvas.
    // Opcional; null si el contacto no firmo.
    string? FirmaUrl);

/// <summary>
/// Un contrato asociado al paciente. Un paciente puede tener N contratos y
/// pueden ser de aseguradoras distintas. Reemplaza los slots fijos
/// Contrato1/2/3Id del modelo viejo (que quedan como dual-write por
/// compatibilidad hasta que /asignacion consuma la lista N).
///
/// Los campos AseguradoraId/AseguradoraNombre/ContratoCodigo son de solo
/// lectura (los llena el servidor); el cliente solo necesita mandar
/// ContratoAseguradoraId + Orden al guardar.
/// </summary>
public sealed record PacienteContratoDto(
    Guid? Id,
    Guid ContratoAseguradoraId,
    Guid? AseguradoraId,
    string? AseguradoraNombre,
    string? ContratoCodigo,
    int Orden);

/// <param name="EsNn">Capa 8 Ola 8F (S2, IMP-97): paciente NN provisional de Urgencias (PacienteNn.Es).</param>
/// <param name="Activo">Ola 8F: false para el NN ya reconciliado o cancelado ("NN inactivo" en la lista).</param>
/// <param name="Desafiliado">IMP-127: casilla "Paciente desafiliado" de la ficha (PacienteDesafiliado.Es).</param>
public sealed record PacienteDto(
    Guid Id, string NumeroDocumento, string NombreCompleto, string? Ciudad, string? Telefono,
    string? Aseguradora, string? Sede, string? Estado, DateOnly? FechaIngresoPad,
    bool EsNn = false, bool Activo = true, bool Desafiliado = false);

public sealed record PacienteDetailDto(
    // Identificacion
    Guid Id, string NumeroDocumento, string TipoDocumento,
    string? PrimerNombre, string? SegundoNombre, string? PrimerApellido, string? SegundoApellido,
    string NombreCompleto, DateOnly? FechaNacimiento, int? Edad,
    // Admin PAD
    Guid? IpsComentaId, string? CodigoAceptacion, DateTimeOffset? FechaComentan,
    Guid? AseguradoraId, DateOnly? FechaIngresoPad, DateOnly? FechaEgresoPad,
    int? DiasEstancia, int? OpIngresoDias,
    // Clasificaciones (FKs a catalogos_paciente)
    string? Incapacidad, string? GrupoRh, Guid? TipoUsuarioId, string? Estado,
    Guid? ClasificacionPacienteId, Guid? ClasificacionGrupoPatologiaId,
    string? EstratoSocial, string? Sexo, string? EstadoCivil, string? Zona,
    string? Ocupacion, string? Regimen,
    // Contratos: lista N via tabla paciente_contratos (fuente de verdad).
    IReadOnlyList<PacienteContratoDto> Contratos,
    // Diagnostico
    Guid? Cie10Id, string? Cie10Codigo, string? DiagnosticoPrincipal,
    // Tutela
    string? Tutela, Guid? TipoTutelaId, Guid? MedContratadoId,
    // Geografia
    Guid? PaisResidenciaId, Guid? PaisOrigenId, Guid? DepartamentoId, Guid? MunicipioId,
    string? Direccion, string? Barrio, string? Ciudad,
    // Contacto
    string? CodigoPaisTelefono, string? Telefono, string? Email,
    // Sede
    Guid? SedeAtencionId,
    // Emergencia legacy (primer contacto, mantenido por compat)
    string? ContactoEmergencia, string? Parentesco, string? TelefonoEmergencia,
    // Lista completa de contactos de emergencia (puede tener 0..N)
    IReadOnlyList<PacienteContactoEmergenciaDto> ContactosEmergencia,
    bool Activo,
    // Estado de admision: "Abierto" (default) o "Cerrado". Un paciente Cerrado
    // pasa validacion de campos obligatorios y ya se puede usar en /asignacion.
    string EstadoAdmision = "Abierto",
    // Valores de los campos dinamicos del tenant (jsonb plano campoKey->valor).
    string? CamposDinamicosJson = null,
    // Decision de ingreso (CENSO): true=SI / false=NO / null=sin definir; motivo solo cuando NO.
    bool? Ingreso = null, string? MotivoNoIngreso = null,
    // Fecha y hora de atencion del paciente (CENSO), con offset local.
    DateTimeOffset? FechaAtencion = null,
    // Usuario del ingreso: FK al PlatformUser elegido + su nombre desnormalizado (solo lectura; lo resuelve el servidor).
    Guid? UsuarioIngresoId = null, string? UsuarioIngresoNombre = null,
    // Contrato principal (nombre de aseguradora del contrato de Orden 1), desnormalizado y solo lectura.
    string? ContratoPrincipal = null,
    // Condicion del paciente (valor de lista fija).
    string? Condicion = null,
    // SLA del ingreso en minutos (Comentan -> Atencion). Solo lectura: lo calcula el servidor.
    int? SlaIngresoMinutos = null,
    // Barthel denormalizado (solo lectura; lo llena el cierre de escala / el recalculo).
    int? BarthelTotal = null, string? BarthelClasificacion = null,
    string? BarthelDatosJson = null, DateTimeOffset? BarthelActualizadoEn = null,
    // Fallecimiento / mortalidad (solo lectura; lo llena RegistrarDecesoAsync).
    DateTimeOffset? FechaFallecimiento = null, string? FallecimientoReportadoPor = null,
    string? CertificadoVisal = null, string? MotivoFallecimiento = null,
    // Motivo de ingreso (CENSO): FK a catalogos_paciente (tipo=MotivoIngreso). Lista configurable.
    Guid? MotivoIngresoId = null,
    // Detalles de la direccion (apto, torre, referencias...), debajo de Direccion en Admision.
    string? DireccionDetalle = null);

public sealed record SavePacienteRequest(
    Guid? Id,
    // Identificacion
    string NumeroDocumento, string TipoDocumento,
    string? PrimerNombre, string? SegundoNombre, string? PrimerApellido, string? SegundoApellido,
    string? NombreCompleto, DateOnly? FechaNacimiento, int? Edad,
    // Admin PAD
    Guid? IpsComentaId, string? CodigoAceptacion, DateTimeOffset? FechaComentan,
    Guid? AseguradoraId, DateOnly? FechaIngresoPad, DateOnly? FechaEgresoPad,
    int? DiasEstancia, int? OpIngresoDias,
    // Clasificaciones (FKs)
    string? Incapacidad, string? GrupoRh, Guid? TipoUsuarioId, string? Estado,
    Guid? ClasificacionPacienteId, Guid? ClasificacionGrupoPatologiaId,
    string? EstratoSocial, string? Sexo, string? EstadoCivil, string? Zona,
    string? Ocupacion, string? Regimen,
    // Contratos: lista N (fuente de verdad post-PC4). Vacio limpia; el
    // servidor persiste en paciente_contratos.
    IReadOnlyList<PacienteContratoDto> Contratos,
    // Diagnostico
    Guid? Cie10Id, string? Cie10Codigo, string? DiagnosticoPrincipal,
    // Tutela
    string? Tutela, Guid? TipoTutelaId, Guid? MedContratadoId,
    // Geografia
    Guid? PaisResidenciaId, Guid? PaisOrigenId, Guid? DepartamentoId, Guid? MunicipioId,
    string? Direccion, string? Barrio, string? Ciudad,
    // Contacto
    string? CodigoPaisTelefono, string? Telefono, string? Email,
    // Sede
    Guid? SedeAtencionId,
    // Emergencia legacy (primer contacto)
    string? ContactoEmergencia, string? Parentesco, string? TelefonoEmergencia,
    // Lista completa de contactos de emergencia (la UI envia 0..N)
    IReadOnlyList<PacienteContactoEmergenciaDto> ContactosEmergencia,
    bool Activo,
    // Valores de los campos dinamicos del tenant (jsonb plano campoKey->valor).
    string? CamposDinamicosJson = null,
    // Decision de ingreso (CENSO): true=SI / false=NO / null=sin definir; motivo solo cuando NO.
    bool? Ingreso = null, string? MotivoNoIngreso = null,
    // Fecha y hora de atencion del paciente (CENSO), con offset local.
    DateTimeOffset? FechaAtencion = null,
    // Usuario del ingreso: solo se envia el Id del PlatformUser elegido; el servidor resuelve el nombre.
    Guid? UsuarioIngresoId = null,
    // Condicion del paciente (valor de lista fija). El SLA NO se envia: lo calcula el servidor.
    string? Condicion = null,
    // Motivo de ingreso (CENSO): FK a catalogos_paciente (tipo=MotivoIngreso). Lista configurable.
    Guid? MotivoIngresoId = null,
    // Detalles de la direccion (apto, torre, referencias...). Se guarda tal cual (null = vacio).
    string? DireccionDetalle = null);

public interface IPacienteService
{
    Task<IReadOnlyList<PacienteDto>> ListAsync(string? filtro, CancellationToken ct = default);
    Task<PacienteDetailDto?> GetAsync(Guid id, CancellationToken ct = default);
    Task<PacienteDetailDto?> SaveAsync(SavePacienteRequest req, Guid actor, CancellationToken ct = default);
    /// <summary>Hard delete. Lanza InvalidOperationException con mensaje legible
    /// si el paciente tiene HC, notas o asignaciones (FK con ON DELETE RESTRICT).
    /// Para esos casos, usar DesactivarAsync.</summary>
    Task<bool> DeleteAsync(Guid id, Guid actor, CancellationToken ct = default);

    /// <summary>Soft delete: marca Activo=false sin borrar. Util cuando el
    /// paciente tiene datos clinicos que impiden el hard delete.</summary>
    Task<bool> DesactivarAsync(Guid id, Guid actor, CancellationToken ct = default);

    /// <summary>Cierre de la Ola 8, C2.1: true si el paciente es NN y tiene un episodio de urgencias activo y no
    /// terminal (Admision oculta "Desactivar"; DesactivarAsync lo rechaza con PacienteNn.MsgNnConEpisodioAbierto).</summary>
    Task<bool> NnConEpisodioUrgenciasAbiertoAsync(Guid id, CancellationToken ct = default);

    /// <summary>Actualiza solo el telefono del paciente (rapido desde el chat WhatsApp).
    /// Devuelve null si el paciente no existe, o el telefono ya normalizado a digitos.</summary>
    Task<string?> UpdateTelefonoAsync(Guid pacienteId, string telefono, Guid actor, CancellationToken ct = default);

    /// <summary>Lista los contactos de emergencia de un paciente, ordenados. Sirve
    /// para el modal "Solicitar firmas" del WhatsAppChatPanel sin tener que traer
    /// el PacienteDetailDto completo.</summary>
    Task<IReadOnlyList<PacienteContactoEmergenciaDto>> ListContactosEmergenciaAsync(Guid pacienteId, CancellationToken ct = default);

    /// <summary>Agrega un contacto de emergencia al paciente (o actualiza si viene
    /// con Id). Devuelve el DTO persistido con Id asignado. Usado desde el modal
    /// "Solicitar firmas" cuando el operador crea un pariente nuevo sobre la marcha.</summary>
    Task<PacienteContactoEmergenciaDto?> UpsertContactoEmergenciaAsync(Guid pacienteId, PacienteContactoEmergenciaDto contacto, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Valida los campos obligatorios y cambia el estado del paciente a Cerrado.
    /// Devuelve la lista de campos faltantes si la validacion falla — en ese
    /// caso el estado NO cambia. Los unicos campos NO obligatorios son
    /// DiasEstancia, OpIngresoDias, GrupoRh y Email; el resto de los datos
    /// basicos (identificacion, fechas, aseguradora, diagnostico, contacto y
    /// contactos de emergencia) deben estar diligenciados.
    /// </summary>
    Task<CerrarPacienteResult> CerrarAsync(Guid id, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Reabre un paciente Cerrado (vuelve a Abierto) permitiendo editarlo y
    /// eliminarlo. El caller debe validar el permiso administrativo del actor
    /// antes de invocar este metodo (mismo permiso "historias.reabrir" usado
    /// para reabrir HC).
    /// </summary>
    Task<bool> ReabrirAsync(Guid id, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Registra el deceso del paciente: fija Estado clinico "FALLECIMIENTO", guarda la fecha/hora,
    /// el usuario que reporta y si VISAL emitio el certificado (SI/NO), y CIERRA la admision
    /// automaticamente (EstadoAdmision "Cerrado") para que no se agreguen mas servicios — sin
    /// exigir los campos obligatorios del cierre normal (el deceso manda). El PDF del certificado
    /// se adjunta aparte por el mecanismo de documentos del paciente. Auditado.
    /// </summary>
    Task<bool> RegistrarDecesoAsync(RegistrarDecesoRequest req, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Capa 20 Ola 1 (H9, IMP-10): busqueda por texto para el componente compartido <c>PacienteBuscador</c>.
    /// Documento, nombres o apellidos; minimo 3 caracteres (menos devuelve lista vacia); solo pacientes activos
    /// del tenant actual; cada palabra del texto debe aparecer en el documento o en el nombre. Primero las
    /// coincidencias exactas de documento. <paramref name="max"/> por defecto 20 (tope 50). Metodo nuevo: los
    /// buscadores existentes (<see cref="ListAsync"/>) no cambian.
    /// </summary>
    Task<IReadOnlyList<PacienteBuscadorDto>> BuscarAsync(string texto, int max = 20, CancellationToken ct = default);
}

/// <summary>
/// Resultado de <see cref="IPacienteService.BuscarAsync"/>. El doc 4 de la Capa 20 lo llama PacienteBusquedaDto,
/// pero ese nombre ya existe en <c>PacientePruebaService</c> con otra forma: se usa PacienteBuscadorDto.
/// </summary>
public sealed record PacienteBuscadorDto(Guid Id, string TipoDocumento, string NumeroDocumento, string NombreCompleto,
    DateOnly? FechaNacimiento, bool Activo);

/// <summary>
/// Datos del deceso capturados en la pestana "Mortalidad" de la ficha. El usuario que reporta
/// se toma de la sesion (no del formulario). <see cref="CertificadoVisal"/> es true si VISAL
/// emitio el certificado (entonces la UI adjunta el PDF); false = no hay certificado VISAL.
/// </summary>
public sealed record RegistrarDecesoRequest(
    Guid PacienteId,
    DateTimeOffset FechaFallecimiento,
    bool CertificadoVisal,
    Guid ReportadoPorId,
    string? ReportadoPorNombre,
    string? Motivo = null);

/// <summary>
/// Resultado de intentar cerrar un paciente. Si Ok=true el cierre se aplico;
/// si Ok=false, CamposFaltantes trae los campos que falta llenar (nombres
/// legibles para mostrar al usuario).
/// </summary>
public sealed record CerrarPacienteResult(bool Ok, IReadOnlyList<string> CamposFaltantes);
