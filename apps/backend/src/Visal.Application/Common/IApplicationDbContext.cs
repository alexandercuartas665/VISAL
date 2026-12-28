using Visal.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Visal.Application.Common;

/// <summary>
/// Abstraccion del DbContext para los casos de uso de Application, sin acoplar a la
/// implementacion concreta de Infrastructure. Expone solo los conjuntos que la capa necesita.
/// </summary>
public interface IApplicationDbContext : System.IDisposable, System.IAsyncDisposable
{
    DbSet<PlatformUser> PlatformUsers { get; }
    DbSet<TenantUser> TenantUsers { get; }
    DbSet<Tenant> Tenants { get; }
    DbSet<TenantConfiguration> TenantConfigurations { get; }
    DbSet<TenantEvolutionConfig> TenantEvolutionConfigs { get; }
    DbSet<TenantGupshupConfig> TenantGupshupConfigs { get; }
    DbSet<TenantWhatsAppTemplateBinding> TenantWhatsAppTemplateBindings { get; }
    DbSet<WhatsAppLine> WhatsAppLines { get; }
    DbSet<PipelineStage> PipelineStages { get; }
    DbSet<PipelineFieldDefinition> PipelineFieldDefinitions { get; }
    DbSet<Lead> Leads { get; }
    DbSet<LeadActivity> LeadActivities { get; }
    DbSet<LeadNote> LeadNotes { get; }
    DbSet<LeadFile> LeadFiles { get; }
    DbSet<FollowUpTask> FollowUpTasks { get; }
    DbSet<Conversation> Conversations { get; }
    DbSet<Message> Messages { get; }
    DbSet<MessageTemplate> MessageTemplates { get; }
    DbSet<QuoteTemplate> QuoteTemplates { get; }
    DbSet<TemplateAsset> TemplateAssets { get; }
    DbSet<AiAgent> AiAgents { get; }
    DbSet<AiAgentResource> AiAgentResources { get; }
    DbSet<AiAgentPrompt> AiAgentPrompts { get; }
    DbSet<AiUsageLog> AiUsageLogs { get; }
    DbSet<AutomationRule> AutomationRules { get; }
    DbSet<FormDefinition> FormDefinitions { get; }
    DbSet<FormDefinitionSnapshot> FormDefinitionSnapshots { get; }
    DbSet<Aseguradora> Aseguradoras { get; }
    DbSet<ContratoAseguradora> ContratosAseguradora { get; }
    DbSet<ContratoSucursal> ContratoSucursales { get; }
    DbSet<AseguradoraCuentaMedicaConfig> AseguradoraCuentaMedicaConfigs { get; }
    DbSet<AseguradoraInformeItem> AseguradoraInformeItems { get; }
    DbSet<AseguradoraInformeContenido> AseguradoraInformeContenidos { get; }
    DbSet<ServicioContrato> ServiciosContrato { get; }
    DbSet<ServicioBulkUpdate> ServicioBulkUpdates { get; }
    DbSet<ServicioBulkUpdateItem> ServicioBulkUpdateItems { get; }
    DbSet<Paquete> Paquetes { get; }
    DbSet<PaqueteServicio> PaqueteServicios { get; }
    DbSet<CuotaCopago> CuotasCopagos { get; }
    DbSet<TipoProfesional> TiposProfesional { get; }
    DbSet<SubCategoriaProfesional> SubCategoriasProfesional { get; }
    DbSet<Profesional> Profesionales { get; }
    DbSet<ProfesionalSubCategoria> ProfesionalSubCategorias { get; }
    DbSet<ProfesionalAgencia> ProfesionalAgencias { get; }
    DbSet<Rol> Roles { get; }
    DbSet<RolPermiso> RolPermisos { get; }
    DbSet<Sucursal> Sucursales { get; }
    DbSet<TenantUserSucursal> TenantUserSucursales { get; }
    DbSet<Paciente> Pacientes { get; }
    DbSet<PacienteContrato> PacienteContratos { get; }
    DbSet<PacienteContactoEmergencia> PacienteContactosEmergencia { get; }
    DbSet<CatalogoPaciente> CatalogosPaciente { get; }
    DbSet<AsignacionLote> AsignacionLotes { get; }
    DbSet<AsignacionAutorizacionDato> AsignacionAutorizacionDatos { get; }
    DbSet<CierrePeriodo> CierrePeriodos { get; }
    DbSet<CierrePeriodoDetalle> CierrePeriodoDetalles { get; }
    DbSet<Asignacion> Asignaciones { get; }
    DbSet<AsignacionTurno> AsignacionTurnos { get; }
    DbSet<AsignacionTurnoSesion> AsignacionTurnoSesiones { get; }
    DbSet<AsignacionTurnoSesionHc> AsignacionTurnoSesionHcs { get; }
    DbSet<HistoriaClinica> HistoriasClinicas { get; }
    DbSet<HistoriaClinicaMedicamento> HistoriaClinicaMedicamentos { get; }
    DbSet<HistoriaClinicaOrdenServicio> HistoriaClinicaOrdenesServicio { get; }
    DbSet<HistoriaClinicaIncapacidad> HistoriaClinicaIncapacidades { get; }
    DbSet<HistoriaClinicaCertificacion> HistoriaClinicaCertificaciones { get; }
    DbSet<HistoriaClinicaRemision> HistoriaClinicaRemisiones { get; }
    DbSet<HistoriaClinicaInsumo> HistoriaClinicaInsumos { get; }
    DbSet<HistoriaClinicaSuministroMedicamento> HistoriaClinicaSuministroMedicamentos { get; }
    DbSet<AsistenteChatMensaje> AsistenteChatMensajes { get; }
    DbSet<RelacionFormulario> RelacionesFormulario { get; }
    DbSet<FormDocumentoRequerido> FormDocumentosRequeridos { get; }
    DbSet<HistoriaClinicaEscala> HistoriaClinicaEscalas { get; }
    DbSet<HistoriaClinicaDocumento> HistoriaClinicaDocumentos { get; }
    DbSet<Medicamento> Medicamentos { get; }
    DbSet<Diagnostico> Diagnosticos { get; }
    DbSet<CatalogoServicioReferencia> CatalogosServicioReferencia { get; }
    DbSet<HistoriaClinicaOrdenExterna> HistoriaClinicaOrdenesExternas { get; }
    DbSet<NotaMedica> NotasMedicas { get; }
    DbSet<NotaMedicaDocumento> NotaMedicaDocumentos { get; }
    DbSet<HcMarcaError> HcMarcasError { get; }
    DbSet<HcMenuConfig> HcMenuConfigs { get; }
    DbSet<HcPestanaAlias> HcPestanaAliases { get; }
    DbSet<AlertaRegla> AlertaReglas { get; }
    DbSet<AlertaEnvio> AlertaEnvios { get; }
    DbSet<InformeAcceso> InformeAccesos { get; }
    DbSet<LlamadaVoz> LlamadasVoz { get; }
    DbSet<TenantRetellConfig> TenantRetellConfigs { get; }
    DbSet<AtencionColumnaConfig> AtencionColumnaConfigs { get; }
    DbSet<TurnoProgramacion> TurnoProgramaciones { get; }
    DbSet<TurnoProgramacionSucursal> TurnoProgramacionSucursales { get; }
    DbSet<TipoTurno> TiposTurno { get; }
    DbSet<PlantillaAgenda> PlantillasAgenda { get; }
    DbSet<PlantillaAgendaTurno> PlantillaAgendaTurnos { get; }
    DbSet<AgendaProfesionalTurno> AgendaProfesionalTurnos { get; }
    DbSet<DiaInactivoSede> DiasInactivosSede { get; }
    DbSet<NovedadProfesional> NovedadesProfesional { get; }
    DbSet<ProfesionalServicio> ProfesionalServicios { get; }
    DbSet<CatalogoTipoServicio> CatalogosTipoServicio { get; }
    DbSet<ExcepcionCierreHc> ExcepcionesCierreHc { get; }
    DbSet<AutorizacionToken> AutorizacionTokens { get; }
    DbSet<AutorizacionConcepto> AutorizacionConceptos { get; }
    DbSet<AutorizacionSolicitud> AutorizacionSolicitudes { get; }
    DbSet<RevisionAgenteLog> RevisionAgenteLogs { get; }
    DbSet<RevisionHallazgoIa> RevisionHallazgosIa { get; }
    DbSet<TenantUserTipoCoordinado> TenantUserTiposCoordinados { get; }
    DbSet<FirmaPacienteRequest> FirmaPacienteRequests { get; }
    DbSet<TipologiaArchivo> TipologiaArchivos { get; }
    DbSet<TipologiaArchivoSubcategoria> TipologiaArchivoSubcategorias { get; }
    DbSet<Cie11Config> Cie11Configs { get; }
    DbSet<Pais> Paises { get; }
    DbSet<Departamento> Departamentos { get; }
    DbSet<Municipio> Municipios { get; }
    DbSet<InteroperabilidadConfig> InteroperabilidadConfigs { get; }
    DbSet<InteroperabilidadCredencialSede> InteroperabilidadCredencialesSede { get; }
    DbSet<RdaEvento> RdaEventos { get; }
    DbSet<RdaEventoIntento> RdaEventoIntentos { get; }
    DbSet<FacturacionSnapshot> FacturacionSnapshots { get; }
    DbSet<FacturacionSnapshotFila> FacturacionSnapshotFilas { get; }
    DbSet<FacturacionSnapshotColumnaConfig> FacturacionSnapshotColumnaConfigs { get; }
    DbSet<FacturacionSnapshotFilaCambio> FacturacionSnapshotFilaCambios { get; }
    DbSet<RevisionClinica> RevisionesClinica { get; }
    DbSet<RevisionClinicaEvento> RevisionClinicaEventos { get; }
    DbSet<RevisionPolicy> RevisionPolicies { get; }
    DbSet<PreRevisionIaPending> PreRevisionIaPendings { get; }
    DbSet<DocumentoNota> DocumentoNotas { get; }
    DbSet<OrdenMedicamentoPublica> OrdenesMedicamentosPublicas { get; }
    DbSet<VerificacionOrdenLog> VerificacionOrdenLogs { get; }
    DbSet<SeguimientoEncuesta> SeguimientoEncuestas { get; }
    DbSet<ReporteCatalogo> ReporteCatalogos { get; }
    DbSet<ReporteTenantActivacion> ReporteTenantActivaciones { get; }
    DbSet<ReporteUsuario> ReporteUsuarios { get; }

    // Constructor de reportes multi-hoja (Capa 13): plantillas + hojas, tenant-scoped.
    DbSet<ReportePlantilla> ReportePlantillas { get; }
    DbSet<PacienteFichaDef> PacienteFichaDefs { get; }
    DbSet<PacienteCampoDef> PacienteCampoDefs { get; }
    DbSet<PacienteCampoRigidoDef> PacienteCampoRigidoDefs { get; }
    DbSet<ReporteHoja> ReporteHojas { get; }
    DbSet<PacienteIngreso> PacienteIngresos { get; }
    DbSet<PacienteReferencia> PacienteReferencias { get; }
    DbSet<PacienteIngresoPad> PacienteIngresosPad { get; }

    // Modulo Tableros (Kanban colaborativo)
    DbSet<TaskBoard> TaskBoards { get; }
    DbSet<TaskBoardMember> TaskBoardMembers { get; }
    DbSet<TaskBoardColumn> TaskBoardColumns { get; }
    DbSet<TaskCard> TaskCards { get; }
    DbSet<TaskCardAssignment> TaskCardAssignments { get; }
    DbSet<TaskCardTag> TaskCardTags { get; }
    DbSet<TaskCardTagAssignment> TaskCardTagAssignments { get; }
    DbSet<TaskCardChecklistItem> TaskCardChecklistItems { get; }
    DbSet<TaskCardActivity> TaskCardActivities { get; }
    DbSet<TaskCardAttachment> TaskCardAttachments { get; }
    DbSet<TaskFieldDefinition> TaskFieldDefinitions { get; }
    DbSet<TaskBoardColumnPref> TaskBoardColumnPrefs { get; }
    DbSet<PqrRespuestaPlantilla> PqrRespuestaPlantillas { get; }
    DbSet<SaasPlan> SaasPlans { get; }
    DbSet<SaasPlanLimit> SaasPlanLimits { get; }
    DbSet<TenantSubscription> TenantSubscriptions { get; }
    DbSet<TenantPayment> TenantPayments { get; }
    DbSet<WompiMasterConfig> WompiMasterConfigs { get; }
    DbSet<WompiWebhookEvent> WompiWebhookEvents { get; }
    DbSet<EvolutionMasterConfig> EvolutionMasterConfigs { get; }
    DbSet<AiProviderConfig> AiProviderConfigs { get; }
    DbSet<PlatformBranding> PlatformBrandings { get; }
    DbSet<EmailConfig> EmailConfigs { get; }
    DbSet<GoogleAuthConfig> GoogleAuthConfigs { get; }
    DbSet<TenantApiConfig> TenantApiConfigs { get; }
    DbSet<BitacoraIaApiConfig> BitacoraIaApiConfigs { get; }
    DbSet<McpTokenPersonal> McpTokensPersonales { get; }
    DbSet<TenantFormWebhookConfig> TenantFormWebhookConfigs { get; }
    DbSet<FormWebhookEvent> FormWebhookEvents { get; }
    DbSet<PasswordResetToken> PasswordResetTokens { get; }
    DbSet<SuperAdminAuditLog> SuperAdminAuditLogs { get; }
    DbSet<SqlConsoleLog> SqlConsoleLogs { get; }
    // Ingesta de correos -> PQR: buzones IMAP por tenant + bitacora/dedup de correos procesados.
    DbSet<TenantEmailIngestConfig> TenantEmailIngestConfigs { get; }
    DbSet<EmailIngestLog> EmailIngestLogs { get; }
    // Menu lateral personalizable por tenant (grupos + orden + ocultas + enlaces externos).
    DbSet<TenantNavMenuConfig> TenantNavMenuConfigs { get; }

    // Modulo Capacitaciones (LMS interno de personal): cursos -> modulos -> lecciones
    // + evaluaciones (cuestionarios con preguntas de opcion multiple).
    DbSet<Curso> Cursos { get; }
    DbSet<CursoModulo> CursoModulos { get; }
    DbSet<CursoLeccion> CursoLecciones { get; }
    DbSet<CuestionarioCapacitacion> Cuestionarios { get; }
    DbSet<CuestionarioPregunta> CuestionarioPreguntas { get; }
    // Lado alumno: avance e intentos por usuario (platform_user_id).
    DbSet<CursoProgreso> CursoProgresos { get; }
    DbSet<CuestionarioIntento> CuestionarioIntentos { get; }

    // Fase 8.1 - Fundamentos canonicos: Episodio + Location + contador generico.
    DbSet<Location> Locations { get; }
    DbSet<Episodio> Episodios { get; }
    DbSet<EpisodioParticipante> EpisodioParticipantes { get; }
    DbSet<EpisodioUbicacion> EpisodioUbicaciones { get; }
    DbSet<Consecutivo> Consecutivos { get; }

    // Capa 20 Ola 1 - Plataforma clinica: auditoria de lectura + politica de acceso clinico.
    DbSet<AuditLecturaHc> AuditLecturasHc { get; }
    DbSet<PoliticaAccesoClinico> PoliticasAccesoClinico { get; }
    DbSet<AccesoEmergencia> AccesosEmergencia { get; }
    // Capa 8 Urgencias y Triaje (doc 3 seccion 11).
    DbSet<UrgenciasIngreso> UrgenciasIngresos { get; }
    DbSet<ProtocoloTriajeVersion> ProtocolosTriajeVersion { get; }
    DbSet<AprobadorClinico> AprobadoresClinicos { get; }
    DbSet<Triaje> Triajes { get; }
    DbSet<SignoVital> SignosVitales { get; }
    DbSet<ReevaluacionProgramada> ReevaluacionesProgramadas { get; }
    DbSet<AlertaClinica> AlertasClinicas { get; }
    DbSet<CodigoActivacion> CodigosActivacion { get; }
    DbSet<CodigoActivacionTipo> CodigoActivacionTipos { get; }
    DbSet<EventoSaturacion> EventosSaturacion { get; }
    DbSet<TriajeMuestraConcordancia> TriajeMuestrasConcordancia { get; }
    DbSet<UrgenciasPolicy> UrgenciasPolicies { get; }
    // Capa 9 Hospitalizacion (doc 3 seccion 12).
    DbSet<HospitalizacionIngreso> HospitalizacionIngresos { get; }
    DbSet<SolicitudIngreso> SolicitudesIngreso { get; }
    DbSet<PlanCuidadoEnfermeria> PlanesCuidadoEnfermeria { get; }
    DbSet<Interconsulta> Interconsultas { get; }
    DbSet<TareaLimpieza> TareasLimpieza { get; }
    DbSet<PermisoSalida> PermisosSalida { get; }
    DbSet<EgresoHospitalario> EgresosHospitalarios { get; }
    DbSet<ConteoFisicoCamas> ConteosFisicosCamas { get; }
    DbSet<HospitalizacionPolicy> HospitalizacionPolicies { get; }
    DbSet<EgresoChecklistVersion> EgresoChecklistVersiones { get; }
    DbSet<LocationBloqueo> LocationBloqueos { get; }
    DbSet<LocationEstadoHistorial> LocationEstadosHistorial { get; }
    DbSet<TrasladoPendiente> TrasladosPendientes { get; }
    DbSet<EpisodioBitacora> EpisodioBitacoras { get; }
    // Cerebros (bases de conocimiento tipo Obsidian, portado de ECOREX) + vinculo agente IA - cerebro.
    DbSet<Cerebro> Cerebros { get; }
    DbSet<CerebroCategoria> CerebroCategorias { get; }
    DbSet<CerebroNota> CerebroNotas { get; }
    DbSet<CerebroNotaEnlace> CerebroNotaEnlaces { get; }
    DbSet<CerebroNotaVersion> CerebroNotaVersiones { get; }
    DbSet<CerebroAdjunto> CerebroAdjuntos { get; }
    DbSet<CerebroPlantilla> CerebroPlantillas { get; }
    DbSet<CerebroPlantillaNota> CerebroPlantillaNotas { get; }
    DbSet<AiAgentCerebro> AiAgentCerebros { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Acceso a transacciones y ejecucion de SQL parametrizado. Lo usa el
    /// servicio de limpieza de pacientes de prueba, que borra en varias tablas
    /// (algunas sin DbSet) dentro de una sola transaccion.</summary>
    DatabaseFacade Database { get; }

    /// <summary>Rastreador de cambios del contexto. Lo usan las siembras idempotentes
    /// (EnsureDefaults) para descartar las entidades Added que quedan colgando cuando una
    /// ejecucion concurrente (prerender + interactivo de Blazor Server) ya sembro y el guardado
    /// choca con un indice unico, evitando que el DbContext compartido del circuito reintente
    /// el INSERT en el proximo SaveChanges.</summary>
    ChangeTracker ChangeTracker { get; }

    /// <summary>Refresca una entidad rastreada con los valores actuales de la BD. El
    /// DbContext es scoped (compartido por el circuito Blazor Server); si la entidad venia
    /// rastreada con valores desactualizados, EF compararia los cambios contra ese estado en
    /// memoria y podria OMITIR el UPDATE. Recargar desde la BD hace el guardado fiable.</summary>
    Task ReloadEntityAsync(object entity, CancellationToken ct = default);
}
