using Visal.Domain.Entities;

namespace Visal.Application.Facturacion.Selectors;

/// <summary>
/// Filtros aceptados por el selector de Relacion de Facturas. Aseguradora es
/// obligatoria; sucursal y rango de fecha son opcionales (si el rango viene
/// nulo se asume el mes calendario actual).
/// </summary>
public sealed record RelacionFacturasFiltros(
    Guid AseguradoraId,
    IReadOnlyList<Guid>? SucursalIds,
    DateOnly FechaInicio,
    DateOnly FechaFin,
    // Opcional: filtra los pacientes cuyo nombre completo o identificacion CONTIENE
    // ALGUNO de estos textos (case-insensitive, sin tildes). Pensado para pruebas del
    // sistema — uno o varios pacientes por snapshot. Vacio/null => no filtra.
    IReadOnlyList<string>? PacienteQueries = null,
    // Opcional: cuando es true, las columnas Direccion/Telefono/Correo salen del
    // PACIENTE (Paciente.Direccion/Telefono/Email) en vez de la sede que atendio.
    // Default false => datos de la sede (comportamiento historico).
    bool UsarDatosPaciente = false,
    // Opcional: lista blanca de contratos (ContratoAseguradora.Id) DE la aseguradora
    // filtrada. Si trae alguno de esta EPS, solo entran las HC cuyo contrato resuelto
    // este en la lista; vacio/null o ninguno de esta EPS => no acota (= todos los
    // contratos de la aseguradora). Pensado para el selector de contrato del modal.
    IReadOnlyList<Guid>? ContratoIds = null,
    // IMP-101: modo "atenciones" (informe del Constructor de Reportes). Con true el selector
    // devuelve TODAS las HC cerradas del periodo, de cualquier EPS: ignora AseguradoraId y
    // ContratoIds, no aplica el gate de revision por sede, no excluye folios y no arma la linea
    // de cabecera de paquete (una fila por HC). Las HC sin contrato resoluble salen con
    // Contrato/Aseguradora null. Default false => comportamiento del Snapshot sin cambios.
    bool ModoAtenciones = false,
    // IMP-146: agregar filas a un snapshot existente desde HC puntuales (servidor MCP). Con alguna HC el
    // selector trae SOLO esas HC (cerradas), sin mirar el periodo; el resto de reglas del snapshot (EPS,
    // contrato, gate de revision, paquetes) se aplican igual. Vacio/null => comportamiento sin cambios.
    IReadOnlyList<Guid>? HistoriaClinicaIds = null);

/// <summary>
/// "Hecho facturable" resuelto por el selector — todo lo que el builder de
/// snapshot necesita para producir UNA fila del template EPS. Se compone
/// enteramente de entidades ya cargadas: el builder no vuelve a la BD.
///
/// Criterio actual (v3): 1 hecho = 1 <see cref="HistoriaClinica"/> con
/// <c>Estado = Cerrada</c> cuya <c>fecha_cierre</c> cae en el rango. El
/// vinculo con la aseguradora se resuelve por el primer contrato del paciente
/// en <c>paciente_contratos</c> que apunte a la aseguradora filtrada. Los
/// campos de sesion/turno/asignacion/servicio/paquete se dejan nullable — v3
/// no los usa, pero el record los mantiene para backward-compat con builders
/// y tests que puedan haberlos referenciado antes.
/// </summary>
public sealed record RelacionFacturasHecho(
    HistoriaClinica Hc,
    Paciente Paciente,
    // IMP-101: null solo en ModoAtenciones (HC sin contrato resoluble). El Snapshot siempre los trae.
    ContratoAseguradora? Contrato,
    Aseguradora? Aseguradora,
    Sucursal? Sucursal,
    Profesional? Profesional,
    /// <summary>CUPS a mostrar en la fila. Puede venir del contrato o del
    /// FormDefinition; null si no se puede resolver.</summary>
    string? CupsCodigo,
    /// <summary>Descripcion del CUPS resuelta desde el catalogo de referencia.</summary>
    string? CupsDescripcion,
    string? DepartamentoNombre,
    string? MunicipioNombre,
    /// <summary>Nombre del pais de residencia (fallback COLOMBIA en el builder).</summary>
    string? NacionalidadNombre,
    /// <summary>Codigo de habilitacion REPS de la sede, resuelto desde
    /// InteroperabilidadCredencialSede (ambiente activo) con fallback a
    /// Sucursal.CodigoHabilitacion.</summary>
    string? CodigoHabilitacionResuelto,
    /// <summary>Tipo de archivo RIPS (AC/AP/AT/AM) tomado del catalogo de
    /// tipos de servicio segun el modulo de la asignacion asociada a la HC.</summary>
    string? TipoArchivoRips,
    /// <summary>Numero de autorizacion de la EPS, viene de la asignacion.</summary>
    string? CodigoAutorizacion,
    /// <summary>Nombre del servicio prestado (Asignacion.NombreServicio).</summary>
    string? NombreServicio,
    /// <summary>Tarifa unitaria del servicio segun el contrato (ServicioContrato.Tarifa).</summary>
    decimal? ValorUnitario,
    /// <summary>Valor total pre-calculado en el ServicioContrato (col 26). Se
    /// prefiere sobre ValorUnitario para permitir "tarifa x cantidad tope"
    /// configurada en el contrato; si esta null, el builder cae a ValorUnitario.</summary>
    decimal? ValorTotal,
    /// <summary>Cuota moderadora pagada por el paciente (solo si Asignacion.TipoPago == CUOTA).</summary>
    decimal? ValorCuotaModeradora,
    /// <summary>Copago pagado por el paciente (solo si Asignacion.TipoPago == COPAGO).</summary>
    decimal? ValorCopago,
    /// <summary>Modalidad de atencion para facturacion (col 33), configurada en
    /// el servicio del contrato (ServicioContrato.ModalidadFacturacion).</summary>
    string? ModalidadFacturacion,
    /// <summary>Grupo de servicios para facturacion (col 35), configurado en
    /// el servicio del contrato (ServicioContrato.GrupoServicioFacturacion).</summary>
    string? GrupoServicioFacturacion,
    /// <summary>Codigo/categoria de servicio para facturacion (col 36),
    /// configurado en el servicio del contrato (ServicioContrato.ServicioFacturacion).</summary>
    string? ServicioFacturacion,
    /// <summary>LoteId de la asignacion relevante (el "codigo de asignacion" que agrupa
    /// todos los servicios del paciente en una operacion). Se muestra en la columna
    /// "Cod. Asignacion" (primeros 8 hex). Null si no se resolvio asignacion.</summary>
    Guid? AsignacionLoteId = null,
    /// <summary>Consecutivo publico del lote/asignacion (AS-000045) para la trazabilidad
    /// del snapshot. Se resuelve en el selector desde AsignacionLote.Consecutivo.</summary>
    long? AsignacionConsecutivo = null,
    /// <summary>Codigo del paquete con el que se presto el servicio (Asignacion.PaqueteCodigo),
    /// SIN el sufijo de modalidad d/f (listo para mostrar y para CUPS). Null cuando la
    /// asignacion no nacio de aplicar un paquete en /asignacion.</summary>
    string? PaqueteCodigo = null,
    /// <summary>Id de la instancia del paquete (Asignacion.PaqueteInstanciaId): agrupa las
    /// asignaciones de una misma aplicacion de paquete. Se usa para agrupar las lineas de
    /// detalle bajo su linea primaria. Null cuando el servicio no nacio de un paquete.</summary>
    Guid? PaqueteInstanciaId = null,
    /// <summary>True si este hecho es la LINEA PRIMARIA (cabecera) de un paquete: su CUPS y
    /// codigo externo = codigo del paquete (sin sufijo), la descripcion = nombre del paquete
    /// y el valor = valor pactado del paquete; el resto de campos se clona de la primera HC
    /// del paquete. Las lineas de detalle (las HC individuales) van con valor 0.</summary>
    bool EsLineaPaquetePrimaria = false,
    /// <summary>True si la asignacion de este hecho tiene un PDF de autorizacion guardado
    /// (Asignacion.PdfAutorizacionUrl no vacio). Refleja exactamente la condicion que usa el
    /// generador del archivo AUTOTIZACIONES de Cuenta Medica: predice si ese numero de
    /// autorizacion aportara un PDF al ZIP. Se muestra como SI/NO en la columna
    /// "Autorizacion con archivo"; vacio cuando la fila no tiene numero de autorizacion.</summary>
    bool AutorizacionTieneArchivo = false,
    /// <summary>Cantidad de archivos con tipologia "Lista de firmas" colgados de ESTA HC
    /// (nota_medica_documentos.categoria = "Lista de firmas", filtrado por historia_clinica_id).
    /// Conteo por HISTORIA (no por autorizacion). Se muestra en la columna
    /// "Historia con listado firmas"; la cabecera de paquete lo deja vacio.</summary>
    int HistoriaListadoFirmasCount = 0,
    /// <summary>Nombre del usuario que cargo la autorizacion (Asignacion.AutorizacionCargadaPorNombre,
    /// denormalizado al cargarla). Vacio en autorizaciones historicas. Columna "Autorizacion cargada por".</summary>
    string? AutorizacionCargadaPorNombre = null,
    /// <summary>Modulo por el que entro la autorizacion (Asignacion.AutorizacionOrigenModulo):
    /// "Asignaciones", "Ordenes Clinicas", "Asignacion por agendas". Vacio en historicas.
    /// Columna "Origen autorizacion".</summary>
    string? AutorizacionOrigenModulo = null,
    /// <summary>Nombre(s) distinto(s) del/los usuario(s) que cargaron los documentos
    /// "Lista de firmas" de ESTA HC (NotaMedicaDocumento.CreatedBy, por historia_clinica_id),
    /// separados por coma y ordenados por fecha de carga. Vacio si la HC no tiene ninguno.
    /// Columna "Listado firmas cargado por"; vacio en la cabecera de paquete.</summary>
    string? ListadoFirmasCargadoPor = null,
    /// <summary>Nombre del "Tipo Usuario" del paciente (catalogo de Admision, primer tab;
    /// Paciente.TipoUsuarioId -> catalogos_paciente.nombre). Alimenta la columna "Regimen".
    /// Null si el paciente no tiene Tipo Usuario.</summary>
    string? TipoUsuarioNombre = null,
    /// <summary>Resultado de la ULTIMA validacion del agente revisor IA sobre ESTA HC
    /// (revision_agente_logs mas reciente con Ok y veredicto): "Aprobado" / "Rechazado".
    /// Incluye la auditoria al cerrar, los intentos de cierre y las revisiones de Ordenes
    /// Clinicas. Null si la HC nunca fue validada por el agente.</summary>
    string? ValidacionIaResultado = null,
    /// <summary>Confianza (0..1) de esa validacion IA.</summary>
    decimal? ValidacionIaConfianza = null,
    /// <summary>Cantidad de hallazgos de esa validacion IA (0 si no reporto ninguno).</summary>
    int? ValidacionIaHallazgos = null,
    /// <summary>Nota/concepto del agente en esa validacion IA.</summary>
    string? ValidacionIaNota = null);
