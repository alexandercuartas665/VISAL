namespace Visal.Application.Tenancy;

/// <summary>Modulo del sistema sobre el que se definen permisos.</summary>
public sealed record ModuloInfo(string Key, string Label, string Grupo);

public static class ModuloCatalogo
{
    public static readonly IReadOnlyList<ModuloInfo> Todos = new List<ModuloInfo>
    {
        new("pacientes", "Pacientes / Admision", "Operacion Clinica"),
        new("asignacion", "Asignacion de Servicios", "Operacion Clinica"),
        new("coordinacion", "Coordinacion", "Operacion Clinica"),
        // Permiso destructivo: eliminar una coordinacion (o los turnos de un
        // profesional dentro de ella). Sin este permiso el usuario ve la
        // coordinacion pero NO el boton Eliminar. Owner/Admin del tenant y el
        // SuperAdmin de plataforma lo tienen implicito. Cada eliminacion queda
        // auditada (quien, cuando, que) en super_admin_audit_logs.
        new("coordinacion.eliminar", "Coordinacion - Eliminar coordinacion", "Operacion Clinica"),
        new("asignacion-agendas", "Asignacion por agendas", "Operacion Clinica"),
        new("recepcion", "Recepcion intramural", "Operacion Clinica"),
        new("profesionales", "Profesionales (atencion)", "Operacion Clinica"),
        new("turnos", "Turnos", "Operacion Clinica"),
        new("historias", "Historias Clinicas", "Operacion Clinica"),
        // Permiso administrativo: reabrir una HC previamente cerrada (marcarla
        // como Abierta y limpiar FechaCierre para permitir editarla de nuevo).
        // Sin este permiso, el rol solo puede consultar las HC cerradas. Los
        // roles tenant Owner/Admin y el SuperAdmin de plataforma tienen este
        // permiso implicitamente aunque el rol no lo tenga marcado.
        new("historias.reabrir", "Historias Clinicas - Reabrir HC cerrada", "Operacion Clinica"),
        // Revision Clinica (Capa 08): habilita el flujo de revision de HCs cerradas.
        // Sin este permiso, el usuario no ve el tab Kanban ni puede aprobar/rechazar.
        new("historias.revisar", "Historias Clinicas - Revisar HC cerradas", "Operacion Clinica"),
        // Permiso final: cerrar el ciclo con ArchivadoOk o Inactivacion. Se pide adicional a
        // historias.revisar. Owner/Admin del tenant y SuperAdmin lo tienen implicito.
        // IMP-110: descartar una HC aunque su tipo de servicio bloquee el descarte. Owner/Admin/Administrador implicito.
        new(PermisosUsuario.DescartarBloqueado, "Historias Clinicas - Descartar aun con bloqueo por tipo de servicio", "Operacion Clinica"),
        // IMP-122: cerrar sin el documento exigido por el formulario (pide motivo y queda auditado).
        new(PermisosUsuario.CerrarSinFirmas, "Historias Clinicas - Cerrar sin lista de firmas (con motivo)", "Operacion Clinica"),
        new("historias.revisar.aprobar_final", "Historias Clinicas - Archivar/Inactivar revision aprobada", "Operacion Clinica"),
        // Capa 20 Ola 2 recortada (doc 3 seccion 22): solicitar acceso de emergencia (break-the-glass). EXPLICITO para
        // todos: ni Owner/Admin ni SuperAdmin lo tienen implicito (el gate es el permiso, no el rol).
        new("historias.acceso_emergencia", "Historias Clinicas - Solicitar acceso de emergencia (break-the-glass)", "Operacion Clinica"),
        new("notas", "Notas Medicas", "Operacion Clinica"),
        // Escape administrativo: abrir HC de una sesion aun teniendo sesiones
        // anteriores del mismo turno pendientes. Sin este permiso, el rol tiene
        // que respetar el orden secuencial en /atencion. Owner/Admin del tenant
        // lo tienen implicito (mismo criterio que historias.reabrir).
        new("atencion.saltar-orden", "Atencion - Abrir HC saltando el orden secuencial", "Operacion Clinica"),
        new("ordenes", "Ordenes Clinicas", "Operacion Clinica"),
        // Fase 8.1 - Episodios y ubicaciones fisicas (doc 3 seccion 8). Owner/Admin del tenant y el
        // SuperAdmin los tienen implicitos (mismo criterio que historias.reabrir).
        new("episodios", "Episodios - Consultar linea de tiempo", "Operacion Clinica"),
        new("episodios.reabrir", "Episodios - Reabrir episodio cerrado (ADT A13)", "Operacion Clinica"),
        new("episodios.anular", "Episodios - Marcar entered-in-error", "Operacion Clinica"),
        new("episodios.reconciliar_nn", "Episodios - Reconciliar identidad NN (ADT A40)", "Operacion Clinica"),
        // D17 (8.1 doc 4): quien GENERA el codigo de autorizacion para reconciliar un NN necesita este
        // permiso propio; el de ejecutar la reconciliacion no basta.
        new("episodios.autorizar_reconciliar_nn", "Episodios - Autorizar reconciliacion de NN (generar codigo)", "Operacion Clinica"),
        new("ubicaciones.operar", "Ubicaciones - Cambiar estado operativo (limpieza, aislamiento)", "Operacion Clinica"),
        new("ubicaciones.bloquear", "Ubicaciones - Bloquear / mantenimiento / liberar", "Operacion Clinica"),
        new("ubicaciones.saltar_limpieza", "Ubicaciones - Liberar sin paso por limpieza (excepcional)", "Operacion Clinica"),
        // Capa 8 Urgencias y Triaje (doc 3 seccion 13), grupo nuevo "Operacion Hospitalaria". Separacion de
        // funciones (ADR-001 seccion 3): cfg-urgencias edita; urgencias.protocolo_aprobar + fila en
        // aprobadores_clinicos aprueba. ver_casos_sensibles (D33) y autorizar_saturacion_negra (D35) son del doc 4.
        new("urgencias", "Urgencias - Ver tablero y episodios", "Operacion Hospitalaria"),
        new("urgencias.admitir", "Urgencias - Registrar prealerta, llegada y datos administrativos", "Operacion Hospitalaria"),
        new("urgencias.triaje", "Urgencias - Realizar triaje y reevaluaciones", "Operacion Hospitalaria"),
        new("urgencias.override", "Urgencias - Cambiar nivel de triaje con justificacion", "Operacion Hospitalaria"),
        new("urgencias.ubicar", "Urgencias - Asignar y mover box", "Operacion Hospitalaria"),
        new("urgencias.atender", "Urgencias - Abrir HC, ordenes y registrar atencion medica", "Operacion Hospitalaria"),
        new("urgencias.codigos", "Urgencias - Activar y cancelar codigos tiempo-dependientes", "Operacion Hospitalaria"),
        new("urgencias.saturacion", "Urgencias - Declarar nivel de saturacion", "Operacion Hospitalaria"),
        new("urgencias.cerrar", "Urgencias - Cerrar episodio con destino", "Operacion Hospitalaria"),
        new("urgencias.alertas", "Urgencias - Acusar y gestionar alertas", "Operacion Hospitalaria"),
        new("urgencias.kpis", "Urgencias - Ver indicadores (incluye por profesional)", "Operacion Hospitalaria"),
        new("urgencias.protocolo_aprobar", "Urgencias - Aprobar versiones de protocolo y politica (ademas debe ser aprobador clinico del ambito y sede)", "Operacion Hospitalaria"),
        new("urgencias.egreso_menor_autorizar", "Urgencias - Autorizar egreso de menor sin acompanante (documento firmado y codigo de segunda persona)", "Operacion Hospitalaria"),
        new("urgencias.ver_casos_sensibles", "Urgencias - Ver casos sensibles (violencia y salud mental)", "Operacion Hospitalaria"),
        new("urgencias.autorizar_saturacion_negra", "Urgencias - Autorizar: saturacion negra (codigo de Direccion Medica)", "Operacion Hospitalaria"),
        // IMP-34 (Ola 8B-1, clave de la fila IMP-34): genera el codigo de segunda persona para cambiar el nivel de triaje.
        new("urgencias.autorizar_cambio_triaje", "Urgencias - Autorizar: cambio de nivel de triaje (codigo de segunda persona)", "Operacion Hospitalaria"),
        // Ola 8B-2 (U5, N9): habilitar o quitar la politica de urgencias de produccion. Explicito: sin implicito por rol (Q7).
        new("urgencias.habilitar_produccion", "Urgencias - Habilitar o quitar la politica de urgencias de produccion", "Operacion Hospitalaria"),
        // Ola 8E (U12, R2): muestreo y evaluacion ciega de concordancia. Explicito: sin implicito por rol.
        new("urgencias.kappa", "Urgencias - Muestreo y evaluacion ciega de concordancia de triaje (Calidad)", "Operacion Hospitalaria"),
        new("cfg-urgencias", "Configuracion de urgencias (protocolos, politica por sede, catalogo de codigos; no aprueba)", "Operacion Hospitalaria"),
        new("cfg-aprobadores-clinicos", "Configuracion de aprobadores clinicos por ambito y sede", "Operacion Hospitalaria"),
        // Capa 9 Hospitalizacion (doc 3 seccion 14). Quien edita (cfg-hospitalizacion) no aprueba (policy_aprobar).
        new("hospitalizacion", "Hospitalizacion - Ver mapa de camas, lista y episodios", "Operacion Hospitalaria"),
        new("hospitalizacion.solicitar", "Hospitalizacion - Crear y cancelar solicitudes de ingreso", "Operacion Hospitalaria"),
        new("hospitalizacion.asignar_cama", "Hospitalizacion - Reservar, asignar y cambiar cama", "Operacion Hospitalaria"),
        new("hospitalizacion.ingresar", "Hospitalizacion - Registrar llegada a cama y recepcion del paciente", "Operacion Hospitalaria"),
        new("hospitalizacion.trasladar", "Hospitalizacion - Trasladar entre camas / unidades y solicitar UCI o quirofano", "Operacion Hospitalaria"),
        new("hospitalizacion.cambiar_tratante", "Hospitalizacion - Cambiar medico tratante y servicio tratante", "Operacion Hospitalaria"),
        new("hospitalizacion.plan_cuidado", "Hospitalizacion - Elaborar plan de cuidados de enfermeria", "Operacion Hospitalaria"),
        new("hospitalizacion.interconsulta", "Hospitalizacion - Solicitar y cerrar interconsultas", "Operacion Hospitalaria"),
        new("hospitalizacion.interconsulta.responder", "Hospitalizacion - Aceptar y responder interconsultas (interconsultor)", "Operacion Hospitalaria"),
        new("hospitalizacion.permiso_salida", "Hospitalizacion - Registrar permisos de salida y retornos", "Operacion Hospitalaria"),
        new("hospitalizacion.limpieza", "Hospitalizacion - Cola de limpieza (sin datos clinicos)", "Operacion Hospitalaria"),
        new("hospitalizacion.conteo_fisico", "Hospitalizacion - Conteo fisico de camas por turno y resolver discrepancias", "Operacion Hospitalaria"),
        new("hospitalizacion.alta_medica", "Hospitalizacion - Registrar alta medica y epicrisis", "Operacion Hospitalaria"),
        new("hospitalizacion.egresar", "Hospitalizacion - Registrar salida fisica y checklist de egreso", "Operacion Hospitalaria"),
        new("hospitalizacion.egreso_no_retorno", "Hospitalizacion - Cerrar episodio como fuga o abandono sin alta medica previa", "Operacion Hospitalaria"),
        new("hospitalizacion.cierre_administrativo", "Hospitalizacion - Cierre administrativo del egreso", "Operacion Hospitalaria"),
        new("hospitalizacion.policy_aprobar", "Hospitalizacion - Aprobar politica y lista de egreso (ademas debe ser aprobador clinico del ambito y sede)", "Operacion Hospitalaria"),
        new("hospitalizacion.codigos", "Hospitalizacion - Activar y cerrar codigo azul en piso", "Operacion Hospitalaria"),
        new("hospitalizacion.alertas", "Hospitalizacion - Acusar y gestionar alertas", "Operacion Hospitalaria"),
        new("hospitalizacion.kpis", "Hospitalizacion - Ver indicadores", "Operacion Hospitalaria"),
        // Doc 3 seccion 17.5 (decision 2, aprobada por el usuario 2026-12-16).
        new("hospitalizacion.levantar_aislamiento", "Hospitalizacion - Levantar un aislamiento (comite de infecciones o delegado)", "Operacion Hospitalaria"),
        new("hospitalizacion.egreso_menor_autorizar", "Hospitalizacion - Autorizar: egreso de menor sin acudiente (codigo de segunda persona)", "Operacion Hospitalaria"),
        new("hospitalizacion.ver_casos_sensibles", "Hospitalizacion - Ver casos sensibles (salud mental, violencia y menores en riesgo)", "Operacion Hospitalaria"),
        new("cfg-hospitalizacion", "Configuracion de hospitalizacion (politica por sede, lista de egreso, turnos; no aprueba)", "Configuracion de la Entidad"),
        // Autorizaciones: genera tokens de 6 chars (30 min, un solo uso) para saltar el
        // control de fecha de atencion. Solo los "usuarios de autorizacion" (y Owner/Admin
        // por bypass) ven el modulo /autorizaciones y pueden generar tokens.
        new("autorizaciones", "Autorizaciones (tokens y solicitudes de cierre)", "Operacion Clinica"),
        // Exento del patron de cierre de HC del tipo de servicio (p. ej. coordinadores): cierra
        // sin que se le pida autorizacion. Owner/Admin del tenant lo tienen implicito.
        new(PermisosUsuario.SinControlCierre, "Historias Clinicas - Cerrar sin control de tiempo (patron de cierre)", "Operacion Clinica"),
        // Capacitaciones (LMS interno de personal): gestor de cursos + evaluaciones.
        new("capacitaciones", "Capacitaciones", "Operacion Clinica"),
        new("reportes-constructor", "Constructor de Reportes", "Operacion Clinica"),
        new("cie11", "Configuracion CIE-11", "Configuracion del Sistema"),
        new("formularios", "Motor de Formularios", "Operacion Clinica"),
        new("formularios.versionado", "Formularios - Historial y restaurar versiones", "Operacion Clinica"),
        new("lineas", "Lineas WhatsApp", "Infraestructura & IA"),
        new("agentes", "Agentes IA", "Infraestructura & IA"),
        // IMP-72: bitacora del auditor IA (que reviso, intentos, hallazgos, contexto). Contiene datos
        // clinicos. Owner/Admin lo tienen implicito; la llave de la API solo la generan ellos.
        new(PermisosUsuario.BitacoraIa, "Bitacora del auditor IA", "Infraestructura & IA"),
        // IMP-146: generar el token personal con el que una IA externa usa el servidor MCP de VISAL (/api/mcp).
        // Lo que la IA puede hacer despues lo deciden los demas permisos del rol (formularios, facturacion.snapshots).
        new("conectar-ia", "Conectar IA (token personal del servidor MCP)", "Infraestructura & IA"),
        // Cerebros (portado de ECOREX): "cerebros" ve el modulo (galeria, notas, grafo, adjuntos, exportar);
        // "cerebros.editar" crea y edita cerebros, notas, categorias y adjuntos e importa vaults. Owner/Admin implicito.
        // El slug "cerebros" DEBE coincidir con el Permission del item en NavMenuCatalog.
        new("cerebros", "Cerebros - Ver bases de conocimiento (notas, grafo, adjuntos, exportar)", "Infraestructura & IA"),
        new(Cerebros.CerebroActor.PermisoEditar, "Cerebros - Crear y editar cerebros, notas, categorias y adjuntos (importar vault)", "Infraestructura & IA"),
        new("automatizaciones", "Automatizaciones", "Infraestructura & IA"),
        new("metricas", "Metricas", "Infraestructura & IA"),
        // Capa 20 Ola 1 (doc 3 seccion 22): centro de operaciones + tab Auditoria de lectura. Owner/Admin y SuperAdmin
        // los tienen implicitos. Los demas permisos de la capa llegan con sus olas.
        new("plataforma", "Plataforma - Ver centro de operaciones (salud, SLOs)", "Infraestructura & IA"),
        new("plataforma.auditoria_lectura", "Plataforma - Consultar y exportar auditoria de lectura de HC", "Infraestructura & IA"),
        // Capa 20 Ola 2 recortada: revisar/revocar accesos de emergencia. Owner/Admin y SuperAdmin implicito.
        new("plataforma.accesos_emergencia.revisar", "Plataforma - Revisar accesos de emergencia (break-the-glass)", "Infraestructura & IA"),
        // IMP-104: opciones del menu que no tenian casilla en Roles (solo Owner/Admin por bypass).
        new("whatsapp.lineas", "Lineas WhatsApp", "Infraestructura & IA"),
        new("whatsapp.plantillas", "Plantillas WhatsApp", "Infraestructura & IA"),
        new("agentes-ia", "Agentes IA", "Infraestructura & IA"),
        new("cfg-voz", "Voz IA (llamadas)", "Infraestructura & IA"),
        new("cfg-aseguradoras", "Entidades Aseguradoras", "Configuracion del Sistema"),
        new("cfg-profesionales", "Profesionales (catalogo)", "Configuracion del Sistema"),
        new("cfg-servicios", "Servicios", "Configuracion del Sistema"),
        new("cfg-pacientes", "Configuracion Pacientes", "Configuracion del Sistema"),
        // Tipologia Archivos: catalogo de categorias de los adjuntos de notas medicas.
        // El slug DEBE coincidir con el Permission del item de menu en NavMenuCatalog
        // ("cfg-tipologia-archivos"); sin esta entrada no hay checkbox en Roles y el
        // modulo solo lo ven Owner/Admin por bypass.
        new("cfg-tipologia-archivos", "Tipologia Archivos", "Configuracion del Sistema"),
        new("cfg-turnos", "Configuracion de Turnos", "Configuracion del Sistema"),
        new("cfg-ubicaciones", "Ubicaciones fisicas (sedes, unidades, camas, boxes)", "Configuracion del Sistema"),
        new("cfg-agendas", "Agendas base", "Configuracion del Sistema"),
        new("cfg-agendas-prof", "Agendas de profesionales", "Configuracion del Sistema"),
        new("cfg-calendario", "Calendario", "Configuracion del Sistema"),
        new("cfg-novedades", "Novedades de profesionales", "Configuracion del Sistema"),
        // IMP-104: opciones del menu que no tenian casilla en Roles (solo Owner/Admin por bypass).
        new("cfg-tipos-profesional", "Tipos de Profesional", "Configuracion del Sistema"),
        new("cfg-subcategorias", "Subcategorias", "Configuracion del Sistema"),
        new("cfg-paquetes", "Paquetes", "Configuracion del Sistema"),
        new("cfg-cuotas-copagos", "Cuotas / Copagos", "Configuracion del Sistema"),
        new("medicamentos", "Base de datos Medicamentos", "Configuracion del Sistema"),
        new("diagnosticos", "Base de datos Diagnosticos", "Configuracion del Sistema"),
        new("catalogo.rx", "Catalogo RX Imagenologia", "Configuracion del Sistema"),
        new("catalogo.laboratorios", "Catalogo Laboratorios", "Configuracion del Sistema"),
        new("catalogo.servicios", "Catalogo Servicios", "Configuracion del Sistema"),
        new("catalogo.insumos", "Catalogo Insumos", "Configuracion del Sistema"),
        new("relaciones-formularios", "Relaciones de formularios", "Configuracion del Sistema"),
        new("cfg-tipos-servicio", "Tipos de servicio", "Configuracion del Sistema"),
        new("cfg-menu-hc", "Menu HC por servicio", "Configuracion del Sistema"),
        new("cfg-alertas", "Alertas", "Configuracion del Sistema"),
        new("cfg-empresa", "Configuracion de Empresa", "Configuracion de la Entidad"),
        new("cfg-interoperabilidad", "Configuracion de Interoperabilidad", "Configuracion de la Entidad"),
        new("cfg-roles", "Roles y Permisos", "Configuracion de la Entidad"),
        new("cfg-usuarios", "Administracion de Usuarios", "Configuracion de la Entidad"),
        // Capa 20 Ola 1: politica de acceso clinico (/config/acceso-clinico). Owner/Admin y SuperAdmin implicito.
        new("cfg-acceso-clinico", "Politica de acceso clinico (auditoria, MFA, sesiones, break-the-glass)", "Configuracion de la Entidad"),
        // Menu lateral configurable por tenant: crear grupos, mover/ocultar opciones,
        // enlaces externos e iconos. Owner/Admin del tenant lo tienen implicito.
        new("cfg-menu-lateral", "Menu lateral (personalizar)", "Configuracion de la Entidad"),
        // IMP-104: la pagina solo deja EDITAR la politica a Owner/SuperAdmin; con la casilla el rol la consulta.
        new("cfg-revision-policy", "Politica de Revision Clinica", "Configuracion de la Entidad"),
        // Copias de seguridad: ver el inventario de respaldos del servidor + export de los
        // datos de la agencia. El slug DEBE coincidir con el Permission del item en
        // NavMenuCatalog. Owner/Admin y SuperAdmin lo tienen implicito. Descargar/borrar
        // respaldos de plataforma lo gatea la pagina solo al SuperAdmin.
        new("copias-seguridad", "Copias de seguridad", "Configuracion de la Entidad"),
        // Facturacion (Capa 07): snapshots transaccionales para radicacion EPS.
        // Permite generar, ver y descargar. Owner/Admin y SuperAdmin lo tienen implicito.
        // IMP-104: Consola RDA. El slug DEBE coincidir con el Permission del item en NavMenuCatalog
        // ("interoperabilidad.rda"); sin esta entrada no habia casilla en Roles y la consola solo la
        // veian Owner/Admin por bypass.
        new("interoperabilidad.rda", "Consola RDA", "Interoperabilidad"),
        new("facturacion.snapshots", "Facturacion - Snapshots Transaccionales", "Facturacion"),
        // Permite archivar snapshots con motivo obligatorio. Requiere adicional a
        // "facturacion.snapshots". Por defecto solo Owner + Admin del tenant.
        new("facturacion.snapshots.archivar", "Facturacion - Archivar snapshots", "Facturacion"),
    };
}

public sealed record RolDto(Guid Id, string Nombre, string? Descripcion, bool Activo);

public sealed record PermisoDto(string Modulo, bool Ver, bool Crear, bool Editar, bool Eliminar);

public sealed record RolDetailDto(Guid Id, string Nombre, string? Descripcion, bool Activo, IReadOnlyList<PermisoDto> Permisos);

public interface IRolService
{
    Task<IReadOnlyList<RolDto>> ListAsync(CancellationToken ct = default);
    Task<RolDetailDto?> GetAsync(Guid id, CancellationToken ct = default);
    Task<RolDto?> SaveAsync(Guid? id, string nombre, string? descripcion, bool activo, Guid actor, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, Guid actor, CancellationToken ct = default);
    /// <summary>IMP-99: guarda los permisos del rol. <paramref name="puedeGestionar"/> es obligatorio y fail-closed (D-4A-1):
    /// la pagina lo calcula con la misma regla del menu (clave cfg-roles; Owner/Admin por bypass). Sin permiso lanza
    /// <see cref="UnauthorizedAccessException"/> y no guarda ni audita. Con permiso, filas y auditoria van en una sola transaccion.</summary>
    Task SavePermisosAsync(Guid rolId, IReadOnlyList<PermisoDto> permisos, Guid actor, bool puedeGestionar, CancellationToken ct = default);
}
