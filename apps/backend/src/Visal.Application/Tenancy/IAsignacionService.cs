using Visal.Domain.Enums;

namespace Visal.Application.Tenancy;

/// <summary>Datos del paciente seleccionado para alimentar la columna izquierda del wizard.</summary>
public sealed record PacienteAsignacionDto(
    Guid Id, string NumeroDocumento, string TipoDocumento, string NombreCompleto,
    string? Sede, string? Ciudad,
    IReadOnlyList<ContratoMiniDto> Contratos,
    // ----- Campos clinicos del paciente para prefill de historias / notas -----
    string? PrimerNombre = null, string? SegundoNombre = null,
    string? PrimerApellido = null, string? SegundoApellido = null,
    DateOnly? FechaNacimiento = null,
    string? Sexo = null, string? EstadoCivil = null,
    string? Telefono = null, string? CodigoPaisTelefono = null, string? Email = null,
    string? Direccion = null, string? Zona = null,
    string? Ocupacion = null, string? Regimen = null,
    string? ContactoEmergencia = null, string? Parentesco = null, string? TelefonoEmergencia = null,
    // Nombre de la aseguradora/EPS principal del paciente. Disponible como ruta de
    // prefill "paciente.eps" en cualquier formulario.
    string? Eps = null,
    // Estado de admision: "Abierto" o "Cerrado". Solo pacientes Cerrados pueden asignarse.
    string EstadoAdmision = "Abierto",
    // ----- Ampliacion: campos administrativos, de clasificacion y diagnostico
    //       que la ficha de admision captura y que deben poder enrutarse como
    //       prefill a HC / Escalas / Consentimientos. Todos opcionales. -----
    string? Barrio = null,
    string? Incapacidad = null,
    string? GrupoRh = null,
    string? Estado = null,
    string? EstratoSocial = null,
    string? Tutela = null,
    string? CodigoAceptacion = null,
    string? Cie10Codigo = null,
    string? DiagnosticoPrincipal = null,
    // Fechas de la estancia PAD (formato ISO en el prefill).
    DateOnly? FechaComentan = null,
    DateOnly? FechaIngresoPad = null,
    DateOnly? FechaEgresoPad = null,
    // Nombre legible resuelto de los FK a catalogos_paciente. El servicio hace
    // el join una sola vez y devuelve el texto para que el prefill lo escriba
    // directo al input/dropdown del formulario destino.
    string? TipoUsuario = null,
    string? ClasificacionPaciente = null,
    string? ClasificacionGrupoPatologia = null,
    string? TipoTutela = null,
    string? MedContratado = null,
    // Datos de la SEDE de atencion del paciente (Sucursal). Los consume la impresion de la
    // Orden de Incapacidad: NIT y codigo de habilitacion del prestador + lugar de expedicion
    // (ciudad + departamento de la sede). OJO: `Ciudad` (arriba) es la ciudad de RESIDENCIA
    // del paciente; `SedeCiudad`/`SedeDepartamento` son de la sede que expide.
    string? SedeNit = null,
    string? SedeCodigoHabilitacion = null,
    string? SedeCiudad = null,
    string? SedeDepartamento = null);

public sealed record ContratoMiniDto(Guid ContratoId, Guid AseguradoraId, string AseguradoraNombre, string CodigoContrato, string Estado, bool RequierePdfAutorizacion);

/// <summary>Datos de autorizacion de una asignacion + contexto para el modal.</summary>
public sealed record AutorizacionInfoDto(
    Guid AsignacionId, string? CodigoAutorizacion, string? PdfAutorizacionUrl,
    string? NombreServicio, string? ContratoCodigo, string? PacienteNombre, string? PacienteDoc,
    // Contacto actual del paciente, para comparar con lo extraido de la autorizacion.
    Guid PacienteId = default, string? PacienteTelefono = null, string? PacienteCorreo = null,
    string? PacienteDireccion = null,
    // Pago del paciente (cuota moderadora / copago) registrado en la asignacion.
    // TipoPago: "CUOTA", "COPAGO", "SIN_CARGO" (registrado explicitamente sin cobro) o null (sin registrar).
    string? TipoPago = null, string? CategoriaCopago = null,
    decimal? ValorPagoSugerido = null, decimal? ValorPagoReal = null);

/// <summary>Resultado del control anti-duplicados de una autorizacion. Cada match trae
/// una descripcion de DONDE esta en uso (paciente + AS-xxxxxx) para el aviso al usuario.</summary>
public sealed record DuplicadoAutorizacionDto(
    bool MatchHash, string? HashUsadoEn,
    bool MatchNumero, string? NumeroUsadoEn)
{
    /// <summary>True si hay al menos un duplicado (por archivo o por numero).</summary>
    public bool HayDuplicado => MatchHash || MatchNumero;
}

/// <summary>Contacto a actualizar en la ficha del paciente (desde el modal de autorizacion).</summary>
public sealed record ActualizarContactoPacienteRequest(
    Guid PacienteId, bool ActualizarTelefono, string? Telefono,
    bool ActualizarCorreo, string? Correo, bool ActualizarDireccion, string? Direccion,
    // 2do telefono (va a TelefonoEmergencia) y nombre separado en los 4 campos del paciente.
    bool ActualizarTelefono2 = false, string? Telefono2 = null,
    bool ActualizarNombre = false,
    string? PrimerNombre = null, string? SegundoNombre = null,
    string? PrimerApellido = null, string? SegundoApellido = null);

/// <summary>Filtro tipado para la busqueda avanzada de pacientes (modal BUSCAR PACIENTES).</summary>
public sealed record BusquedaPacienteFiltro(
    IReadOnlyList<Guid>? ContratoIds = null,
    string? Documento = null,
    string? Nombre = null,
    string? Telefono = null,
    string? Correo = null);

/// <summary>Fila del grid de resultados del modal (incluye contrato de la aseguradora del paciente).</summary>
public sealed record PacienteFiltroResultadoDto(
    Guid Id, string Documento, string NombreCompleto, string? Contrato,
    string? Telefono, string? Correo);

/// <summary>Item del catalogo de servicios filtrado por contrato + tipo de servicio.</summary>
public sealed record ServicioCatalogoDto(
    Guid Id, string? Codigo, string Descripcion, string? Modulo, string? Especialidad, decimal? Tarifa,
    string? CodigoInterno, string? Historia, string? Clasificacion, string? Modalidad,
    Guid? PaqueteId, string? PaqueteCodigo);

/// <summary>Fila del historico (ultimos N) del paciente. Incluye todos los datos
/// de la programacion (autorizacion, periodo y observaciones) para que el menu
/// "Copiar programacion" de la tarjeta pueda pre-llenar el formulario lateral
/// y pre-seleccionar el contrato + modulo + servicio en la grilla.</summary>
public sealed record AsignacionMiniDto(
    Guid Id, string NombreServicio, string TipoServicio, int Cantidad,
    DateOnly FechaInicio, DateOnly? FechaFinal, string Estado,
    string ContratoCodigo, DateTimeOffset CreadoEn,
    string? CodigoAutorizacion, short? AnioServicio,
    short? MesVigencia, short? MesFinal, string? Observaciones,
    string ServicioId, string? Modulo,
    // Consecutivo del LOTE (asignacion_lotes.Consecutivo) para mostrar el codigo
    // publico AS-xxxxxx en la tarjeta. Null si el lote no tiene consecutivo asignado.
    long? Consecutivo,
    // IMP-143: agrupar la tarjeta del paquete y mostrar a donde se suma un servicio tardio.
    Guid LoteId, Guid? PaqueteInstanciaId, string? PaqueteCodigo, string? PaqueteNombre,
    bool EsAdicionalPaquete, bool AutorizacionPendiente, bool EsFolio);

/// <summary>Fila del grid "Servicios No Asignados" en /coordinacion. Incluye paciente y contrato.
/// TurnosCoordinados es la suma de Cantidad de los AsignacionTurnos creados para esta
/// asignacion — sirve para distinguir "Parcial" (algun turno pero no todos) de
/// "Pendiente" (cero turnos) cuando el filtro es TODOS.</summary>
public sealed record AsignacionPendienteDto(
    Guid Id, int Orden, string PacienteNombre, string PacienteDocumento, string PacienteTipoDoc,
    string NombreServicio, int Cantidad, string? Observaciones,
    string TipoServicio, string ContratoCodigo, string CodigoServicio,
    DateOnly FechaInicio, DateOnly? FechaFinal,
    string? CodigoAutorizacion, DateTimeOffset CreadoEn, string EstadoTexto,
    int TurnosCoordinados,
    string? Especialidad,
    string? PdfAutorizacionUrl,
    string? Sucursal,
    string? PacienteAseguradora);

/// <summary>Profesional disponible para asignar al servicio (alimenta "Seleccione Medico Especialista").</summary>
public sealed record EspecialistaDto(Guid Id, string NumeroDocumento, string NombreCompleto, string? TipoProfesional);

/// <summary>Turno coordinado: que profesional atendera cuantos turnos.
///
/// Cuando <paramref name="TurnoProgramacionId"/> viene con valor, este turno
/// proviene del modal "Programar": el servicio va a generar sesiones con
/// tipo/horas del grid de esa programacion en vez del flujo manual (sesiones
/// vacias que se crean al atender). <paramref name="TurnoRowNombre"/> identifica
/// la fila del grid (ej. "Turno 1") y <paramref name="DiaArranque"/> el dia
/// del mes desde el que se materializan las sesiones.</summary>
public sealed record TurnoCoordinadoRequest(
    Guid ProfesionalId, int Cantidad, decimal? HorasPorTurno,
    DateOnly? FechaInicio, short? MesAsignar,
    decimal? Tarifa = null,
    Guid? TurnoProgramacionId = null,
    string? TurnoRowNombre = null,
    int? DiaArranque = null,
    // Hora del slot cuando el turno se agenda desde el modulo de asignacion por
    // agendas (cita a una hora concreta). Null en la coordinacion clasica.
    TimeOnly? HoraInicio = null);

/// <summary>Turno ya guardado para una asignacion.</summary>
public sealed record TurnoCoordinadoDto(
    Guid Id, Guid ProfesionalId, string ProfesionalNombre,
    int Cantidad, decimal? HorasPorTurno,
    DateOnly? FechaInicio, short? MesAsignar,
    decimal? Tarifa = null);

/// <summary>Turno de una asignacion visto desde el flujo "Reasignar doctor".
/// <paramref name="Orden"/> es el indice cronologico dentro de la asignacion (1..N).
/// Un turno es reasignable si NO tiene una HC cerrada (<paramref name="TieneHcCerrada"/> = false).
/// Si tiene una HC abierta (<paramref name="TieneHcAbierta"/>), se puede reasignar el turno
/// pero esa HC abierta queda con el doctor original.</summary>
public sealed record TurnoReasignableDto(
    Guid Id, int Orden, Guid ProfesionalId, string ProfesionalNombre,
    DateOnly? FechaInicio, short? MesAsignar,
    bool TieneHcCerrada, bool TieneHcAbierta);

/// <summary>Payload del boton "Reasignar": mueve los turnos indicados al nuevo doctor.</summary>
public sealed record ReasignarTurnosRequest(IReadOnlyList<Guid> TurnoIds, Guid NuevoProfesionalId);

/// <summary>Resultado de la reasignacion: cuantos se movieron y por que se omitieron los demas.</summary>
public sealed record ReasignarTurnosResult(int Reasignados, IReadOnlyList<string> Omitidos);

/// <summary>Payload del boton "Asignar el servicio": graba todos los turnos de un servicio en una transaccion.</summary>
public sealed record AsignarServicioRequest(
    Guid AsignacionId, IReadOnlyList<TurnoCoordinadoRequest> Turnos);

/// <summary>Vista compacta de una TurnoProgramacion para el modal "Aplicar programacion"
/// en Coordinacion. Muestra lo minimo para elegir cual usar.</summary>
public sealed record TurnoProgramacionCardDto(
    Guid Id, string Nombre, int Anio, int Mes, string? SedeNombre, string? TipoServicio,
    int NumTurnos, string GridDataJson);

/// <summary>Payload para aplicar una TurnoProgramacion a una asignacion:
/// crea 1 asignacion_turno por cada fila del grid (con su profesional) y
/// N asignacion_turno_sesiones (una por celda pintada, incluidas las Libres).</summary>
public sealed record AplicarProgramacionRequest(
    Guid AsignacionId, Guid ProgramacionId, int DiaArranque,
    IReadOnlyDictionary<string, Guid> ProfesionalPorFila);

/// <summary>Resultado del apply: cuantas filas de asignacion_turno se crearon
/// y cuantas sesiones se materializaron. Sirve para el toast de confirmacion.</summary>
public sealed record AplicarProgramacionResult(
    int TurnosCreados, int SesionesCreadas, int SesionesDescanso);

/// <summary>Estados derivados del tablero de Coordinacion. Se calculan a partir de la
/// asignacion + sus turnos + sesiones + notas medicas ligadas. No hay drag and drop:
/// la tarjeta se mueve sola cuando cambia el estado en BD.</summary>
public enum EstadoTablero
{
    /// <summary>Asignacion creada (viene de /asignacion) sin ningun turno todavia:
    /// el coordinador aun no ha tocado el servicio.</summary>
    Asignado = 0,
    /// <summary>Tiene asignacion_turnos con profesional, sin sesiones creadas todavia.</summary>
    Coordinado = 1,
    /// <summary>Al menos una sesion con fecha_atencion; sin notas medicas creadas aun.</summary>
    Programado = 2,
    /// <summary>Al menos una nota medica creada, ninguna cerrada (Definitivo).</summary>
    Atendido = 3,
    /// <summary>Al menos una nota Definitivo, pero no todas las esperadas.</summary>
    EnProgreso = 4,
    /// <summary>Todas las sesiones esperadas tienen nota Definitivo.</summary>
    Terminado = 5
}

/// <summary>Tarjeta del Kanban: una por asignacion. Incluye contadores para el badge
/// de progreso (X/Y sesiones o notas cerradas) y datos de identificacion. El estado
/// viene calculado del backend.</summary>
public sealed record AsignacionTableroKanbanDto(
    Guid Id, EstadoTablero Estado,
    string PacienteNombre, string PacienteDocumento,
    string NombreServicio, string TipoServicio,
    string ContratoCodigo,
    int Cantidad,
    int SesionesTotales, int NotasDefinitivas,
    int TurnosCoordinados,
    string? EspecialistasNombres,
    DateOnly FechaInicio, DateOnly? FechaFinal);

/// <summary>Chip del calendario: una sesion en un dia especifico. Incluye el estado
/// derivado del turno + paciente/profesional/servicio para el tooltip. El color se
/// deriva del estado por CSS.</summary>
/// <summary>Fila del tab "Profesionales" de Coordinacion: pacientes pendientes por
/// atender y pacientes atendidos (todas sus sesiones completadas) por profesional.</summary>
public sealed record ResumenProfesionalDto(
    Guid ProfesionalId,
    string ProfesionalNombre,
    int PacientesPendientes,
    int PacientesAtendidos);

public sealed record SesionCalendarioDto(
    Guid Id, DateOnly Fecha,
    Guid AsignacionTurnoId, Guid AsignacionId,
    EstadoTablero Estado,
    string PacienteNombre,
    string ProfesionalNombre,
    string NombreServicio,
    string? TipoTurnoCodigo,
    decimal? Horas,
    int SessionNo,
    bool TieneNota, bool NotaDefinitiva);

/// <summary>
/// Coordinacion candidata a eliminarse desde el tab "Coordinaciones" del modulo
/// Coordinacion. Cada fila representa UNA asignacion con turnos coordinados pero
/// sin ningun artefacto clinico downstream (HC ni notas medicas). La UI la agrupa
/// por AsignacionId (no repite filas por turno) y ofrece un boton eliminar.
/// </summary>
public sealed record CoordinacionEliminableDto(
    Guid AsignacionId,
    string PacienteDoc,
    string PacienteNombre,
    string ContratoCodigo,
    string TipoServicio,
    string NombreServicio,
    string Sucursal,
    int Cantidad,
    int TurnosCoordinados,
    int SesionesProgramadas,
    string EspecialistasNombres,
    DateOnly? PrimeraFecha,
    DateOnly? UltimaFecha,
    DateTimeOffset CreadoEn,
    DateOnly? FechaAsignacion,
    // Sesiones ya COMPLETADAS (con HC cerrada) y si la coordinacion tiene alguna
    // actividad clinica (HC). Cuando TieneAtencion es true, borrar la coordinacion
    // elimina historias clinicas -> la UI exige doble confirmacion.
    int SesionesCompletadas = 0,
    bool TieneAtencion = false,
    // Consecutivo del LOTE (codigo publico AS-xxxxxx) para mostrar/filtrar por el id
    // de la asignacion. Null si el lote no tiene consecutivo.
    long? Consecutivo = null);

/// <summary>Fila del historial de eliminaciones de coordinaciones (auditoria).
/// Reconstruida desde super_admin_audit_logs + el snapshot JSON guardado.</summary>
public sealed record EliminacionCoordinacionLogDto(
    DateTimeOffset Fecha,
    string ActorNombre,
    /// <summary>"Coordinacion completa" o "Profesional(es) de la coordinacion".</summary>
    string Tipo,
    string? PacienteNombre,
    string? PacienteDoc,
    string? NombreServicio,
    string? Sede,
    int Turnos,
    bool ConDatosClinicos);

/// <summary>Un profesional dentro de una coordinacion, para el borrado selectivo.</summary>
public sealed record ProfesionalCoordinacionDto(
    Guid ProfesionalId,
    string ProfesionalNombre,
    int TurnosCount,
    int SesionesProgramadas,
    int SesionesCompletadas,
    bool TieneAtencion);

/// <summary>Filtro de estado para el grid de Coordinacion. Equivale al cmbEstado del legacy.</summary>
public enum AsignacionEstadoFiltro
{
    Pendientes = 0,
    Asignados = 1,
    Todos = 2
}

/// <summary>Tarifa del ServicioContrato consultada por (contratoCodigo, codigoServicio).</summary>
public sealed record TarifaServicioDto(decimal? Tarifa);

/// <summary>Grupo de asignaciones que comparten <c>PaqueteInstanciaId</c> (un lote
/// aplicado en /asignacion). <c>TotalServicios</c> cuenta las asignaciones del lote,
/// <c>ValorPactado</c> es el valor del paquete tomado del unico registro que lo lleva.
/// Alimenta el banner "Este paciente fue programado con paquete" en la HC.</summary>
public sealed record PaqueteAsignadoDto(
    Guid PaqueteInstanciaId, string PaqueteCodigo,
    int TotalServicios, decimal? ValorPactado,
    DateTimeOffset CreadoEn);

/// <summary>Paquete de UNA asignacion especifica (no todos los del paciente). Alimenta
/// el banner de la HC en /atencion: solo aparece cuando el servicio que el profesional
/// esta atendiendo nacio de aplicar un paquete. Incluye <c>PaqueteNombre</c> (resuelto
/// via JOIN a Paquete por codigo) para que el banner sea autoexplicativo.</summary>
public sealed record PaqueteDeServicioDto(
    Guid PaqueteInstanciaId, string PaqueteCodigo, string PaqueteNombre);

/// <summary>Detalle de un servicio dentro de un paquete al aplicarlo en /asignacion.
/// Cada servicio del paquete se convierte en un chip del carrito con estos datos.
/// <c>NombreServicio</c> se resuelve buscando el <c>Codigo</c> primero en
/// <c>ServicioContrato</c> del mismo contrato (para heredar la tarifa y el modulo)
/// y si no aparece, en el catalogo global; de ultimo cae al codigo suelto.</summary>
public sealed record PaqueteExpansionItemDto(
    string CodigoServicio, string NombreServicio,
    string TipoServicio, string? Modulo,
    int Cantidad,
    Guid? ServicioContratoId, decimal? Tarifa);

/// <summary>Retorno de <see cref="IAsignacionService.ObtenerPaqueteExpansionAsync"/>.
/// Trae el precio del paquete + los N servicios ya materializados para pintarlos
/// como chips en el carrito. El frontend genera el Guid del lote y lo stampa en
/// cada chip antes de guardar.</summary>
public sealed record PaqueteExpansionDto(
    Guid PaqueteId, string PaqueteCodigo, string PaqueteNombre,
    decimal? Precio,
    IReadOnlyList<PaqueteExpansionItemDto> Items);

/// <summary>Item del carrito que se envia al guardar el lote. Cuando el item viene
/// de aplicar un paquete, los 3 campos <c>Paquete*</c> viajan iguales para todo el
/// lote — el frontend los genera al elegir el servicio ancla y los stampa en cada
/// chip expandido. <c>PaqueteValorPactado</c> viaja SOLO en el primer chip con
/// <c>Cantidad > 0</c> (regla de una sola fila con el valor).</summary>
public sealed record AsignacionItemRequest(
    string ServicioId, string NombreServicio, string TipoServicio, string? Modulo,
    int Cantidad, string? CodigoAutorizacion,
    short? AnioServicio, short MesVigencia, short? MesFinal,
    DateOnly FechaInicio, DateOnly? FechaFinal,
    string? Observaciones, string? FormatoHistoria,
    Guid? PaqueteInstanciaId = null,
    string? PaqueteCodigo = null,
    decimal? PaqueteValorPactado = null,
    // Datos RIPS que antes se preguntaban en el modal al iniciar HC. Via se pide
    // aqui una sola vez por asignacion y viaja como snapshot inmutable al crear
    // la HC. Requerido en servicio nuevo — el UI /asignacion valida bloqueante.
    string? RipsViaIngresoCodigo = null,
    string? RipsViaIngresoNombre = null,
    string? NumeroSiniestro = null,
    // IMP-121: servicio fuera de la definicion del paquete agregado a su lote. Exige
    // PaqueteInstanciaId/PaqueteCodigo y nunca lleva PaqueteValorPactado.
    bool EsAdicionalPaquete = false);

public sealed record CrearLoteRequest(
    Guid PacienteId, string ContratoCodigo, string Sucursal,
    IReadOnlyList<AsignacionItemRequest> Items,
    string? PdfAutorizacionUrl = null,
    string? TipoPago = null,
    string? CategoriaCopago = null,
    decimal? ValorPagoSugerido = null,
    decimal? ValorPagoReal = null,
    // Cuando es true, el lote se guarda SIN exigir el PDF de autorizacion (aunque el
    // contrato lo pida) y cada asignacion queda marcada como "autorizacion pendiente"
    // para completarla despues desde el tab Listado.
    bool AutorizacionPendiente = false,
    // Cuando es true, todas las asignaciones del lote se marcan como "folio" (EsFolio):
    // servicios que NO caen en el snapshot RelacionFacturas (excluidos de Snapshots).
    bool EsFolio = false,
    // SHA-256 (hex) del PDF de autorizacion, para el control anti-duplicados.
    string? PdfAutorizacionHash = null,
    // Modulo por el que se crea el lote (para la trazabilidad de autorizacion cargada en el
    // alta). Null/vacio => "Asignaciones"; Agendas pasa "Asignacion por agendas".
    string? OrigenModulo = null,
    // IMP-143: asignacion ya guardada a cuyo LOTE se suman los items (null = lote nuevo).
    // Si es de un paquete, entran al mismo paquete sin valor pactado. Autorizacion, PDF,
    // sede y folio se toman de esa asignacion, no de este request.
    Guid? AgregarAAsignacionId = null);

/// <summary>Filtros del tab "Listado" en /asignacion. Todos opcionales; los null/vacios
/// simplemente no aplican. Fecha_inicial y fecha_final aplican sobre FechaInicio de la
/// asignacion (rango inclusivo). El filtro NombreServicio es contains case-insensitive.</summary>
public sealed record AsignacionListadoFiltro(
    DateOnly? FechaInicial, DateOnly? FechaFinal,
    Guid? AseguradoraId, Guid? PacienteId,
    string? ContratoCodigo, string? Modulo, string? NombreServicio,
    // Cuando es true, solo devuelve asignaciones con la autorizacion pendiente.
    bool SoloAutorizacionPendiente = false,
    // Nombre de sede (Asignacion.Sucursal) para filtrar por sede. Null = todas.
    string? Sucursal = null,
    // Filtra por numero de autorizacion (CONTIENE, case-insensitive). Null = todas.
    string? CodigoAutorizacionFiltro = null,
    // Consecutivo publico del servicio (AS-NNNNNN -> numero). Match EXACTO. Null = todos.
    long? ConsecutivoFiltro = null,
    // Usuario que registro la asignacion (CreatedBy). Match EXACTO por id. Null = todos.
    Guid? CreadoPorUserId = null,
    // Solo asignaciones SIN cuota moderadora/copago cargado: TipoPago sin registrar, o CUOTA/COPAGO
    // sin valor pagado (> 0). Las marcadas "SIN_CARGO" cuentan como cargadas.
    bool SoloSinPago = false);

/// <summary>Fila del listado tabular de asignaciones. Incluye todos los datos
/// relacionados (paciente + aseguradora + contrato + programacion) para que el
/// tab "Listado" pueda mostrarlos sin joins extra en la UI.</summary>
public sealed record AsignacionListadoDto(
    Guid Id, DateTimeOffset CreadoEn,
    string PacienteDocumento, string PacienteNombre,
    string ContratoCodigo, string? AseguradoraNombre,
    string NombreServicio, string TipoServicio, string? Modulo,
    int Cantidad, string Estado,
    DateOnly FechaInicio, DateOnly? FechaFinal,
    short? AnioServicio, short? MesVigencia, short? MesFinal,
    string? CodigoAutorizacion, string? Observaciones,
    string? Sucursal,
    bool AutorizacionPendiente = false,
    string? PdfAutorizacionUrl = null,
    // Consecutivo publico del lote de asignacion (se muestra "AS-000045").
    long? Consecutivo = null,
    // Nombre del usuario que registro la asignacion (CreatedBy resuelto via PlatformUsers).
    // Null si CreatedBy es null o no se pudo resolver.
    string? CreadoPorNombre = null,
    // Pago del paciente: "CUOTA" / "COPAGO" / "SIN_CARGO" / null (sin registrar) + valor pagado.
    string? TipoPago = null, decimal? ValorPagoReal = null);

/// <summary>Usuario que ha creado asignaciones, para el dropdown del filtro
/// "usuario que asigno" del Listado. Id = PlatformUser.Id; Nombre = nombre resuelto.</summary>
public sealed record UsuarioCreadorDto(Guid Id, string Nombre);

/// <summary>Payload para actualizar una asignacion existente (solo si esta Pendiente).
/// Se persiste sobre el mismo registro sin tocar el lote. Los campos vienen de la
/// misma forma que un AsignacionItemRequest + el codigo del contrato.</summary>
public sealed record ActualizarAsignacionRequest(
    Guid AsignacionId, string ContratoCodigo,
    string ServicioId, string NombreServicio, string TipoServicio, string? Modulo,
    int Cantidad, string? CodigoAutorizacion,
    short? AnioServicio, short MesVigencia, short? MesFinal,
    DateOnly FechaInicio, DateOnly? FechaFinal,
    string? Observaciones, string? FormatoHistoria,
    string? RipsViaIngresoCodigo = null,
    string? RipsViaIngresoNombre = null);

public sealed record LoteCreadoDto(Guid LoteId, int CantidadServicios);

public interface IAsignacionService
{
    /// <summary>Datos del paciente + sus contratos (de su aseguradora). Devuelve null si no existe.</summary>
    Task<PacienteAsignacionDto?> GetPacienteAsync(Guid pacienteId, CancellationToken ct = default);

    /// <summary>Busca pacientes por documento/nombre/telefono para el modal de busqueda avanzada (simple).</summary>
    Task<IReadOnlyList<PacienteAsignacionDto>> BuscarPacientesAsync(string? texto, Guid? contratoId, CancellationToken ct = default);

    /// <summary>Busqueda avanzada con filtro tipado (multi-contrato + 4 campos). Alimenta el grid del modal.</summary>
    Task<IReadOnlyList<PacienteFiltroResultadoDto>> BuscarPacientesAvanzadoAsync(BusquedaPacienteFiltro filtro, CancellationToken ct = default);

    /// <summary>Lista todos los contratos activos del tenant para el CheckBoxList del modal.</summary>
    Task<IReadOnlyList<ContratoMiniDto>> ListContratosDisponiblesAsync(CancellationToken ct = default);

    /// <summary>Tipos de servicio disponibles para un contrato: DISTINCT de servicios_contrato.Modulo.</summary>
    Task<IReadOnlyList<string>> TiposServicioPorContratoAsync(Guid contratoId, CancellationToken ct = default);

    /// <summary>Servicios del contrato filtrados por tipo (Modulo).</summary>
    Task<IReadOnlyList<ServicioCatalogoDto>> ServiciosPorContratoAsync(Guid contratoId, string? tipo, CancellationToken ct = default);

    /// <summary>Ultimas N asignaciones del paciente (para la columna del centro).</summary>
    /// <summary>Servicios de los ultimos <c>n</c> LOTES del paciente (IMP-143: por lote y no
    /// por servicio, para que un paquete nunca llegue partido a la tarjeta).</summary>
    Task<IReadOnlyList<AsignacionMiniDto>> UltimasAsignacionesAsync(Guid pacienteId, int n, CancellationToken ct = default);

    /// <summary>Crea un lote + N asignaciones en una sola transaccion. Estado = Pendiente.</summary>
    Task<LoteCreadoDto> CrearLoteAsync(CrearLoteRequest req, Guid actor, CancellationToken ct = default);

    /// <summary>Elimina una asignacion del lote (caso "eliminar item" de la grilla).</summary>
    Task<bool> EliminarAsignacionAsync(Guid asignacionId, Guid actor, string? motivo = null, CancellationToken ct = default);

    /// <summary>Actualiza una asignacion existente. Solo se permite si esta Pendiente y
    /// no tiene turnos coordinados. Lanza InvalidOperationException si no se cumple.</summary>
    Task<bool> ActualizarAsignacionAsync(ActualizarAsignacionRequest req, Guid actor, CancellationToken ct = default);

    /// <summary>Completa la autorizacion de una asignacion que quedo pendiente: guarda el
    /// numero de autorizacion (obligatorio) y, si se adjunta, la URL del PDF; luego quita
    /// la marca de pendiente. Si el contrato exige PDF y la asignacion no tiene uno (ni se
    /// adjunta ahora) lanza InvalidOperationException. Se puede completar en cualquier
    /// estado de la asignacion (es un dato administrativo).</summary>
    /// <summary>Registra/actualiza el pago del paciente de una asignacion ya creada (cuota
    /// moderadora o copago), desde el modal de Autorizacion. <paramref name="tipoPago"/>:
    /// "CUOTA", "COPAGO" o "SIN_CARGO" (el paciente no paga; queda registrado como cargado).
    /// Con CUOTA/COPAGO el valor pagado es obligatorio (&gt;= 0). Queda auditado.</summary>
    Task<bool> ActualizarPagoAsync(
        Guid asignacionId, string tipoPago, string? categoria, decimal? valorSugerido, decimal? valorReal,
        Guid actor, CancellationToken ct = default);

    Task<bool> CompletarAutorizacionAsync(
        Guid asignacionId, string codigoAutorizacion, string? pdfAutorizacionUrl,
        Guid actor, string? pdfAutorizacionHash = null, string? origenModulo = null,
        CancellationToken ct = default);

    /// <summary>Control anti-duplicados de autorizaciones: busca si el HASH del PDF o el
    /// NUMERO de autorizacion ya estan en uso en OTRA asignacion del tenant (cualquier
    /// paciente). Solo informa (para pedir doble confirmacion en la UI), no bloquea.
    /// <paramref name="excludeAsignacionId"/> excluye la asignacion en edicion (null al crear).</summary>
    Task<DuplicadoAutorizacionDto> VerificarDuplicadoAutorizacionAsync(
        string? pdfAutorizacionHash, string? codigoAutorizacion,
        Guid? excludeAsignacionId = null, CancellationToken ct = default);

    /// <summary>Datos de autorizacion (numero + PDF) de una asignacion, con contexto
    /// (servicio, contrato, paciente) para mostrar en el modal. Null si no existe.
    /// Lo usa el modal de autorizacion reutilizable (Asignacion y Ordenes Clinicas).</summary>
    Task<AutorizacionInfoDto?> GetAutorizacionAsync(Guid asignacionId, CancellationToken ct = default);

    /// <summary>Actualiza el contacto (telefono/correo/direccion) del paciente con lo que
    /// el usuario confirmo desde el modal de autorizacion. Solo toca los campos marcados.</summary>
    Task<bool> ActualizarContactoPacienteAsync(ActualizarContactoPacienteRequest req, Guid actor, CancellationToken ct = default);

    /// <summary>Lista tabular de asignaciones para el tab "Listado" con filtros compuestos.
    /// Ordena por CreadoEn desc. Sin limite implicito; la UI puede paginar/scrollear.</summary>
    Task<IReadOnlyList<AsignacionListadoDto>> ListarAsignacionesAsync(AsignacionListadoFiltro filtro, CancellationToken ct = default);

    /// <summary>Nombres de sede (Asignacion.Sucursal) distintos presentes en las
    /// asignaciones del tenant, para poblar el filtro por sede del listado.</summary>
    Task<IReadOnlyList<string>> ListarSucursalesAsignacionesAsync(CancellationToken ct = default);

    /// <summary>Usuarios (CreatedBy) distintos que han registrado asignaciones en el
    /// tenant, con su nombre resuelto, para poblar el filtro "usuario que asigno"
    /// del listado. Ordenados por nombre.</summary>
    Task<IReadOnlyList<UsuarioCreadorDto>> ListarUsuariosCreadoresAsignacionesAsync(CancellationToken ct = default);

    /// <summary>
    /// Lista las asignaciones cuyo modulo coincida con uno de los permitidos, filtradas
    /// por estado (Pendientes/Asignados/Todos), periodo (anio + mes vigencia), numero de
    /// orden, y documento del paciente. Es el feed del grid "SERVICIOS NO ASIGNADOS"
    /// del modulo Coordinacion.
    /// </summary>
    Task<IReadOnlyList<AsignacionPendienteDto>> ListarPendientesAsync(
        IReadOnlyList<string> modulosPermitidos,
        AsignacionEstadoFiltro estado = AsignacionEstadoFiltro.Pendientes,
        int? anio = null, int? mesVigencia = null,
        string? noOrden = null, string? documentoPaciente = null,
        string? sucursalNombre = null,
        string? aseguradoraNombre = null,
        CancellationToken ct = default);

    /// <summary>
    /// Profesionales habilitados para atender un modulo (TERAPIAS, ENFERMERIA, ...).
    /// El filtro es por TipoProfesional.Nombre comparado case-insensitive con el modulo.
    /// Si el catalogo de tipos esta vacio o sin matches, devuelve TODOS los profesionales.
    /// </summary>
    Task<IReadOnlyList<EspecialistaDto>> ListarEspecialistasPorModuloAsync(
        string modulo, CancellationToken ct = default);

    /// <summary>Lista los turnos ya coordinados para una asignacion (especialistas + cantidad).</summary>
    Task<IReadOnlyList<TurnoCoordinadoDto>> ListarTurnosAsync(Guid asignacionId, CancellationToken ct = default);

    /// <summary>
    /// Devuelve la tarifa pactada en el ServicioContrato para un (contratoCodigo,
    /// codigoServicio) dado. Se usa para pre-llenar el campo TARIFA en el formulario
    /// de coordinacion. Devuelve null si no se encuentra el servicio o el contrato.
    /// </summary>
    Task<decimal?> ObtenerTarifaServicioAsync(string contratoCodigo, string codigoServicio, CancellationToken ct = default);

    /// <summary>
    /// Devuelve la definicion de un paquete listo para expandir en el carrito de /asignacion:
    /// precio + N servicios con nombres, cantidades y tarifas resueltas. El frontend
    /// stampa el Guid del lote y los agrega al carrito como chips independientes. Solo
    /// se resuelven los nombres/tarifas — el frontend decide cual chip lleva el valor
    /// (regla: el primero con Cantidad>0 en orden de carrito).
    /// </summary>
    /// <param name="paqueteId">Id del paquete a expandir.</param>
    /// <param name="contratoCodigo">Codigo del contrato del paciente, para resolver
    /// tarifas heredadas de <c>ServicioContrato</c> cuando el servicio existe en el
    /// contrato pactado. Si el servicio no esta en el contrato, la tarifa queda null.</param>
    Task<PaqueteExpansionDto?> ObtenerPaqueteExpansionAsync(Guid paqueteId, string contratoCodigo, CancellationToken ct = default);

    /// <summary>Devuelve los paquetes con los que el paciente esta programado
    /// (grupos distintos por PaqueteInstanciaId). Alimenta el banner de alerta
    /// en el modulo Historias Medicas — "Este paciente fue programado con paquete PKG-XXX".</summary>
    Task<IReadOnlyList<PaqueteAsignadoDto>> ListarPaquetesDelPacienteAsync(Guid pacienteId, CancellationToken ct = default);

    /// <summary>Devuelve el paquete de la asignacion indicada, o <c>null</c> si la asignacion
    /// no viene de un paquete. Se usa para pintar el banner "Este servicio hace parte del
    /// paquete X" en la HC — reemplaza al listado por paciente que genera falsos positivos.
    /// </summary>
    Task<PaqueteDeServicioDto?> GetPaqueteDeLaAsignacionAsync(Guid asignacionId, CancellationToken ct = default);

    /// <summary>
    /// Persiste los turnos de coordinacion del servicio. Valida que la suma de Cantidad
    /// no supere Asignacion.Cantidad. Si la suma total queda igual a la cantidad de la
    /// asignacion, marca la Asignacion como Asignada. Permite multiples turnos por
    /// profesional distinto.
    /// </summary>
    Task<int> AsignarServicioAsync(AsignarServicioRequest req, Guid actor, CancellationToken ct = default);

    /// <summary>Lista las TurnoProgramacion elegibles para una asignacion, filtrando por
    /// (Anio, Mes, Sede, TipoServicio) de la asignacion. Se muestran como tarjetas en el
    /// modal "Aplicar programacion" del modulo Coordinacion.</summary>
    Task<IReadOnlyList<TurnoProgramacionCardDto>> ListarProgramacionesElegiblesAsync(
        Guid asignacionId, CancellationToken ct = default);

    /// <summary>Aplica una TurnoProgramacion al servicio: para cada fila del grid crea
    /// 1 asignacion_turno con el profesional elegido, y una asignacion_turno_sesion por
    /// cada celda con tipo desde DiaArranque hasta el fin del mes de la programacion.
    /// Las celdas L (Libre) se materializan con horas=0 como sesiones de descanso.</summary>
    Task<AplicarProgramacionResult> AplicarProgramacionAsync(
        AplicarProgramacionRequest req, Guid actor, CancellationToken ct = default);

    /// <summary>Lista las asignaciones para el tablero Kanban. Cada card lleva su estado
    /// derivado (Coordinado/Programado/Atendido/EnProgreso/Terminado). Los filtros son los
    /// mismos que la vista de Solicitudes; la vista Kanban ignora el filtro Estado.</summary>
    Task<IReadOnlyList<AsignacionTableroKanbanDto>> ListarTableroKanbanAsync(
        IReadOnlyList<string> modulosPermitidos,
        int anio, int? mesVigencia = null,
        string? documentoPaciente = null,
        string? sucursalNombre = null,
        CancellationToken ct = default);

    /// <summary>Lista las sesiones del mes para la vista Calendario. Cada chip lleva su
    /// estado, paciente, profesional, servicio, tipo turno y horas. La UI agrupa por
    /// fecha para pintar la grilla del mes.</summary>
    Task<IReadOnlyList<SesionCalendarioDto>> ListarTableroCalendarioAsync(
        IReadOnlyList<string> modulosPermitidos,
        int anio, int mes,
        string? sucursalNombre = null,
        CancellationToken ct = default);

    /// <summary>
    /// Resumen por profesional para el tab "Profesionales" de Coordinacion: cuantos
    /// pacientes tiene pendientes por atender y cuantos ya atendio. Mismos filtros base
    /// que el Kanban (modulos permitidos + periodo/mes de la asignacion + sede + EPS).
    /// Regla (misma de la parrilla de Atencion): cada turno tiene Cantidad sesiones y una
    /// sesion esta atendida cuando su flag Completado es true (HC cerrada vinculada).
    /// Por profesional, cada paciente cae en UNA sola columna: Pendiente si le queda al
    /// menos una sesion sin completar con ese profesional; Atendido si todas estan
    /// completadas. Se excluyen turnos anulados por cierre de periodo.
    /// </summary>
    Task<IReadOnlyList<ResumenProfesionalDto>> ListarResumenProfesionalesAsync(
        IReadOnlyList<string> modulosPermitidos,
        int anio, int? mesVigencia = null,
        string? sucursalNombre = null,
        string? aseguradoraNombre = null,
        CancellationToken ct = default);

    /// <summary>
    /// Lista las asignaciones **coordinadas pero no atendidas** — feed del tab
    /// "Coordinaciones" del modulo Coordinacion. Criterios:
    ///   - Tiene al menos un asignacion_turno (fue coordinada).
    ///   - Ninguna de sus sesiones aparece en asignacion_turno_sesion_hc
    ///     (nunca se abrio HC — ni siquiera en estado abierta/descartada).
    ///   - Ningun turno tiene notas medicas asociadas.
    /// El resultado se puede eliminar con seguridad porque no hay artefacto
    /// clinico downstream.
    /// </summary>
    /// <summary>EPS/aseguradora congelada en la asignacion de la que proviene esta HC
    /// (via pivote sesion→turno→asignacion). Null si la HC no tiene ese enlace
    /// (ej. ordenes sueltas) o la asignacion no tiene el snapshot. El caller cae a la
    /// EPS en vivo del paciente cuando esto es null.</summary>
    Task<string?> ResolverEpsAsignacionPorHcAsync(Guid historiaId, CancellationToken ct = default);

    Task<IReadOnlyList<CoordinacionEliminableDto>> ListarCoordinacionesEliminablesAsync(
        IReadOnlyList<string> modulosPermitidos,
        string? sucursalNombre = null,
        int? anio = null, int? mesVigencia = null,
        string? noOrden = null, string? documentoPaciente = null,
        string? aseguradoraNombre = null,
        DateOnly? fechaAsignacion = null,
        // Cuando es true, incluye tambien coordinaciones que YA tienen atencion
        // (HC/notas) — el DTO marca TieneAtencion y SesionesCompletadas para que
        // la UI las distinga y pida doble confirmacion al borrarlas.
        bool incluirConAtencion = false,
        // Filtro por el codigo de asignacion (consecutivo del lote, AS-xxxxxx). Se
        // leen solo sus digitos: "AS-000045", "000045" o "45" matchean el lote 45.
        string? idAsignacion = null,
        // IMP-83: filtro por profesional de cualquiera de los turnos: nombre (contiene,
        // sin distinguir mayusculas) o numero de identificacion.
        string? profesional = null,
        CancellationToken ct = default);

    /// <summary>
    /// Elimina una coordinacion completa (asignacion + turnos + sesiones) con
    /// doble validacion:
    ///   Paso 1: verifica que la asignacion aparece en la lista eliminable.
    ///   Paso 2: re-verifica dentro de la transaccion, justo antes del delete,
    ///           que no aparecio ninguna HC/nota en la ventana (carrera).
    /// Si algun paso falla lanza <see cref="InvalidOperationException"/>.
    /// La asignacion vuelve al estado "no coordinado": se puede volver a coordinar
    /// (o eliminar del lote desde /asignacion).
    /// </summary>
    /// <remarks>IMP-119: nunca borra historias clinicas. Si alguna HC ligada sigue Abierta o
    /// Cerrada se rechaza nombrando los HC-XXXXXX; las Inactivas se conservan desligadas.</remarks>
    Task<bool> EliminarCoordinacionAsync(Guid asignacionId, Guid actor, CancellationToken ct = default);

    /// <summary>IMP-119: historias clinicas ligadas a la coordinacion (por sesion o por nota), para
    /// que el dialogo de eliminar diga cuales hay que descartar antes.</summary>
    Task<IReadOnlyList<HcLigadaDto>> ListarHcsLigadasCoordinacionAsync(Guid asignacionId, CancellationToken ct = default);

    /// <summary>
    /// Historial de eliminaciones de coordinaciones del tenant (auditoria), mas
    /// recientes primero. Resuelve el nombre del actor y extrae del snapshot el
    /// paciente / servicio / sede / turnos borrados para mostrarlo en el panel de
    /// Coordinaciones. <paramref name="limite"/> topa el numero de filas.
    /// </summary>
    Task<IReadOnlyList<EliminacionCoordinacionLogDto>> ListarEliminacionesCoordinacionAsync(
        int limite = 100, CancellationToken ct = default);

    /// <summary>
    /// Profesionales asignados dentro de una coordinacion, con sus contadores de
    /// turnos/sesiones y si ya tienen atencion clinica. Usado para el borrado
    /// selectivo "eliminar solo un doctor" cuando la coordinacion tiene varios.
    /// </summary>
    Task<IReadOnlyList<ProfesionalCoordinacionDto>> ListarProfesionalesDeCoordinacionAsync(
        Guid asignacionId, CancellationToken ct = default);

    /// <summary>
    /// Elimina de una coordinacion SOLO los turnos (y su cascada) de un
    /// profesional. Se rechaza si ese profesional tiene HC Abierta o Cerrada (IMP-119);
    /// las HC Inactivas se conservan desligadas.
    /// Si era el ultimo profesional, elimina tambien la asignacion vacia.
    /// </summary>
    Task<bool> EliminarProfesionalDeCoordinacionAsync(
        Guid asignacionId, Guid profesionalId, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Elimina de una coordinacion los turnos (y su cascada) de VARIOS profesionales
    /// seleccionados a la vez, en una sola transaccion. Rechaza si alguno tiene HC
    /// Abierta o Cerrada (IMP-119); las Inactivas se conservan desligadas. Si se
    /// seleccionan todos los profesionales, elimina tambien la asignacion.
    /// </summary>
    Task<bool> EliminarProfesionalesDeCoordinacionAsync(
        Guid asignacionId, IReadOnlyList<Guid> profesionalIds, Guid actor, CancellationToken ct = default);

    /// <summary>
    /// Lista los turnos de una asignacion coordinada para el flujo "Reasignar doctor",
    /// con banderas de HC cerrada/abierta por turno. Ordenados cronologicamente.
    /// </summary>
    Task<IReadOnlyList<TurnoReasignableDto>> ListarTurnosReasignablesAsync(
        Guid asignacionId, CancellationToken ct = default);

    /// <summary>
    /// Reasigna los turnos indicados a <c>NuevoProfesionalId</c>. Solo mueve los turnos
    /// que NO tengan una HC cerrada (re-valida dentro de la operacion para evitar carreras).
    /// Valida que el nuevo doctor sea del tipo de profesional compatible con el servicio.
    /// Devuelve cuantos se reasignaron y la lista de omitidos con su motivo.
    /// </summary>
    Task<ReasignarTurnosResult> ReasignarTurnosAsync(
        ReasignarTurnosRequest req, Guid actor, CancellationToken ct = default);
}
