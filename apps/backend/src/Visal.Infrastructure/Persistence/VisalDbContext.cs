using System.Reflection;
using Visal.Application.Common;
using Visal.Domain.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Visal.Infrastructure.Persistence;

public class VisalDbContext : DbContext, IApplicationDbContext, IDataProtectionKeyContext
{
    private readonly ITenantContext _tenantContext;

    public VisalDbContext(DbContextOptions<VisalDbContext> options, ITenantContext tenantContext)
        : base(options)
    {
        _tenantContext = tenantContext;
    }

    /// <inheritdoc />
    public Task ReloadEntityAsync(object entity, CancellationToken ct = default)
        => Entry(entity).ReloadAsync(ct);

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        RegistrarHistorialEstadoLocationsAsync(false, default).AsTask().GetAwaiter().GetResult();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        await RegistrarHistorialEstadoLocationsAsync(true, cancellationToken);
        return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>
    /// Capa 9 ola 9 (doc 3 seccion 17.6): cada ubicacion nueva o con <c>Estado</c> cambiado deja una fila en
    /// <c>location_estado_historial</c> en el mismo guardado. Un solo punto para todos los caminos (asignar, ocupar,
    /// trasladar, liberar, limpieza, aislamiento, bloqueo, mantenimiento, cascada y los de otros modulos).
    /// </summary>
    private async ValueTask RegistrarHistorialEstadoLocationsAsync(bool async, CancellationToken ct)
    {
        ChangeTracker.DetectChanges();
        var filas = new List<LocationEstadoHistorial>();
        foreach (var e in ChangeTracker.Entries<Location>())
        {
            LocationEstado? anterior;
            if (e.State == EntityState.Added) anterior = null;
            else if (e.State == EntityState.Modified && e.Property(x => x.Estado).IsModified
                && e.Property(x => x.Estado).OriginalValue != e.Entity.Estado) anterior = e.Property(x => x.Estado).OriginalValue;
            else continue;
            var l = e.Entity;
            filas.Add(new LocationEstadoHistorial
            {
                TenantId = l.TenantId, SucursalId = await SedeDeLocationAsync(l, async, ct), LocationId = l.Id, EstadoAnterior = anterior, EstadoNuevo = l.Estado,
                Desde = l.EstadoDesde ?? DateTimeOffset.UtcNow,
                Motivo = anterior is null && l.EstadoMotivo is null ? LocationEstadoHistorial.MotivoInicial : l.EstadoMotivo,
                UsuarioId = l.EstadoPorUsuarioId,
            });
        }
        if (filas.Count > 0) LocationEstadosHistorial.AddRange(filas);
    }

    /// <summary>La sede la guarda el nodo sede del arbol; una cama o un box la heredan de sus ancestros.</summary>
    private async ValueTask<Guid?> SedeDeLocationAsync(Location l, bool async, CancellationToken ct)
    {
        Location? actual = l;
        for (var i = 0; i < 10 && actual is not null; i++)
        {
            if (actual.SucursalId is { } sede) return sede;
            if (actual.ParentId is not { } padre) return null;
            actual = async ? await Locations.FindAsync([padre], ct) : Locations.Find(padre);
        }
        return null;
    }

    // Globales (administradas por Super Admin / plataforma)
    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<SaasPlan> SaasPlans => Set<SaasPlan>();
    public DbSet<SaasPlanLimit> SaasPlanLimits => Set<SaasPlanLimit>();
    public DbSet<TenantSubscription> TenantSubscriptions => Set<TenantSubscription>();
    public DbSet<TenantPayment> TenantPayments => Set<TenantPayment>();
    public DbSet<WompiMasterConfig> WompiMasterConfigs => Set<WompiMasterConfig>();
    public DbSet<WompiWebhookEvent> WompiWebhookEvents => Set<WompiWebhookEvent>();
    public DbSet<EvolutionMasterConfig> EvolutionMasterConfigs => Set<EvolutionMasterConfig>();
    public DbSet<AiProviderConfig> AiProviderConfigs => Set<AiProviderConfig>();
    public DbSet<PlatformBranding> PlatformBrandings => Set<PlatformBranding>();
    public DbSet<EmailConfig> EmailConfigs => Set<EmailConfig>();
    public DbSet<GoogleAuthConfig> GoogleAuthConfigs => Set<GoogleAuthConfig>();
    public DbSet<TenantApiConfig> TenantApiConfigs => Set<TenantApiConfig>();
    public DbSet<BitacoraIaApiConfig> BitacoraIaApiConfigs => Set<BitacoraIaApiConfig>();
    public DbSet<McpTokenPersonal> McpTokensPersonales => Set<McpTokenPersonal>();
    public DbSet<TenantFormWebhookConfig> TenantFormWebhookConfigs => Set<TenantFormWebhookConfig>();
    public DbSet<FormWebhookEvent> FormWebhookEvents => Set<FormWebhookEvent>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<PlatformUser> PlatformUsers => Set<PlatformUser>();
    public DbSet<SuperAdminAuditLog> SuperAdminAuditLogs => Set<SuperAdminAuditLog>();

    // Llaves de Data Protection compartidas entre apps (Api, SuperAdmin, Workers) para
    // que los secretos cifrados (Wompi, Evolution) se descifren en cualquiera de ellas.
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    // Tenant-scoped (con filtro global de consulta)
    public DbSet<TenantUser> TenantUsers => Set<TenantUser>();
    public DbSet<TenantConfiguration> TenantConfigurations => Set<TenantConfiguration>();
    public DbSet<TenantEvolutionConfig> TenantEvolutionConfigs => Set<TenantEvolutionConfig>();
    public DbSet<TenantGupshupConfig> TenantGupshupConfigs => Set<TenantGupshupConfig>();
    public DbSet<TenantWhatsAppTemplateBinding> TenantWhatsAppTemplateBindings => Set<TenantWhatsAppTemplateBinding>();
    public DbSet<WhatsAppLine> WhatsAppLines => Set<WhatsAppLine>();
    public DbSet<PipelineStage> PipelineStages => Set<PipelineStage>();
    public DbSet<PipelineFieldDefinition> PipelineFieldDefinitions => Set<PipelineFieldDefinition>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<LeadActivity> LeadActivities => Set<LeadActivity>();
    public DbSet<LeadNote> LeadNotes => Set<LeadNote>();
    public DbSet<LeadFile> LeadFiles => Set<LeadFile>();
    public DbSet<FollowUpTask> FollowUpTasks => Set<FollowUpTask>();
    public DbSet<Conversation> Conversations => Set<Conversation>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<MessageTemplate> MessageTemplates => Set<MessageTemplate>();
    public DbSet<QuoteTemplate> QuoteTemplates => Set<QuoteTemplate>();
    public DbSet<TemplateAsset> TemplateAssets => Set<TemplateAsset>();
    public DbSet<AiAgent> AiAgents => Set<AiAgent>();
    public DbSet<AiAgentResource> AiAgentResources => Set<AiAgentResource>();
    public DbSet<AiAgentPrompt> AiAgentPrompts => Set<AiAgentPrompt>();
    public DbSet<AiUsageLog> AiUsageLogs => Set<AiUsageLog>();
    public DbSet<AutomationRule> AutomationRules => Set<AutomationRule>();
    public DbSet<FormDefinition> FormDefinitions => Set<FormDefinition>();
    public DbSet<FormDefinitionSnapshot> FormDefinitionSnapshots => Set<FormDefinitionSnapshot>();
    public DbSet<HistoriaClinica> HistoriasClinicas => Set<HistoriaClinica>();
    public DbSet<HistoriaClinicaMedicamento> HistoriaClinicaMedicamentos => Set<HistoriaClinicaMedicamento>();
    public DbSet<HistoriaClinicaOrdenServicio> HistoriaClinicaOrdenesServicio => Set<HistoriaClinicaOrdenServicio>();
    public DbSet<HistoriaClinicaInsumo> HistoriaClinicaInsumos => Set<HistoriaClinicaInsumo>();
    public DbSet<HistoriaClinicaSuministroMedicamento> HistoriaClinicaSuministroMedicamentos => Set<HistoriaClinicaSuministroMedicamento>();
    public DbSet<SeguimientoEncuesta> SeguimientoEncuestas => Set<SeguimientoEncuesta>();
    public DbSet<ReporteCatalogo> ReporteCatalogos => Set<ReporteCatalogo>();
    public DbSet<ReporteTenantActivacion> ReporteTenantActivaciones => Set<ReporteTenantActivacion>();
    public DbSet<ReporteUsuario> ReporteUsuarios => Set<ReporteUsuario>();
    public DbSet<ReportePlantilla> ReportePlantillas => Set<ReportePlantilla>();
    public DbSet<ReporteHoja> ReporteHojas => Set<ReporteHoja>();
    public DbSet<PacienteIngreso> PacienteIngresos => Set<PacienteIngreso>();
    public DbSet<PacienteReferencia> PacienteReferencias => Set<PacienteReferencia>();
    public DbSet<PacienteIngresoPad> PacienteIngresosPad => Set<PacienteIngresoPad>();
    public DbSet<SqlConsoleLog> SqlConsoleLogs => Set<SqlConsoleLog>();
    public DbSet<TenantEmailIngestConfig> TenantEmailIngestConfigs => Set<TenantEmailIngestConfig>();
    public DbSet<EmailIngestLog> EmailIngestLogs => Set<EmailIngestLog>();
    public DbSet<TenantNavMenuConfig> TenantNavMenuConfigs => Set<TenantNavMenuConfig>();

    // Modulo Capacitaciones (LMS interno de personal).
    public DbSet<Curso> Cursos => Set<Curso>();
    public DbSet<CursoModulo> CursoModulos => Set<CursoModulo>();
    public DbSet<CursoLeccion> CursoLecciones => Set<CursoLeccion>();
    public DbSet<CuestionarioCapacitacion> Cuestionarios => Set<CuestionarioCapacitacion>();
    public DbSet<CuestionarioPregunta> CuestionarioPreguntas => Set<CuestionarioPregunta>();
    public DbSet<CursoProgreso> CursoProgresos => Set<CursoProgreso>();
    public DbSet<CuestionarioIntento> CuestionarioIntentos => Set<CuestionarioIntento>();
    public DbSet<HistoriaClinicaIncapacidad> HistoriaClinicaIncapacidades => Set<HistoriaClinicaIncapacidad>();
    public DbSet<HistoriaClinicaCertificacion> HistoriaClinicaCertificaciones => Set<HistoriaClinicaCertificacion>();
    public DbSet<HistoriaClinicaRemision> HistoriaClinicaRemisiones => Set<HistoriaClinicaRemision>();
    public DbSet<AsistenteChatMensaje> AsistenteChatMensajes => Set<AsistenteChatMensaje>();
    public DbSet<RelacionFormulario> RelacionesFormulario => Set<RelacionFormulario>();
    public DbSet<FormDocumentoRequerido> FormDocumentosRequeridos => Set<FormDocumentoRequerido>();
    public DbSet<HistoriaClinicaEscala> HistoriaClinicaEscalas => Set<HistoriaClinicaEscala>();
    public DbSet<HistoriaClinicaDocumento> HistoriaClinicaDocumentos => Set<HistoriaClinicaDocumento>();
    public DbSet<Medicamento> Medicamentos => Set<Medicamento>();
    public DbSet<Diagnostico> Diagnosticos => Set<Diagnostico>();
    public DbSet<CatalogoServicioReferencia> CatalogosServicioReferencia => Set<CatalogoServicioReferencia>();
    public DbSet<HistoriaClinicaOrdenExterna> HistoriaClinicaOrdenesExternas => Set<HistoriaClinicaOrdenExterna>();
    public DbSet<NotaMedica> NotasMedicas => Set<NotaMedica>();
    public DbSet<HcMarcaError> HcMarcasError => Set<HcMarcaError>();
    public DbSet<NotaMedicaDocumento> NotaMedicaDocumentos => Set<NotaMedicaDocumento>();
    public DbSet<HcMenuConfig> HcMenuConfigs => Set<HcMenuConfig>();
    public DbSet<AlertaRegla> AlertaReglas => Set<AlertaRegla>();
    public DbSet<AlertaEnvio> AlertaEnvios => Set<AlertaEnvio>();
    public DbSet<InformeAcceso> InformeAccesos => Set<InformeAcceso>();
    public DbSet<LlamadaVoz> LlamadasVoz => Set<LlamadaVoz>();
    public DbSet<TenantRetellConfig> TenantRetellConfigs => Set<TenantRetellConfig>();
    public DbSet<HcPestanaAlias> HcPestanaAliases => Set<HcPestanaAlias>();
    public DbSet<AtencionColumnaConfig> AtencionColumnaConfigs => Set<AtencionColumnaConfig>();
    public DbSet<TurnoProgramacion> TurnoProgramaciones => Set<TurnoProgramacion>();
    public DbSet<TurnoProgramacionSucursal> TurnoProgramacionSucursales => Set<TurnoProgramacionSucursal>();
    public DbSet<TipoTurno> TiposTurno => Set<TipoTurno>();
    public DbSet<PlantillaAgenda> PlantillasAgenda => Set<PlantillaAgenda>();
    public DbSet<PlantillaAgendaTurno> PlantillaAgendaTurnos => Set<PlantillaAgendaTurno>();
    public DbSet<AgendaProfesionalTurno> AgendaProfesionalTurnos => Set<AgendaProfesionalTurno>();
    public DbSet<DiaInactivoSede> DiasInactivosSede => Set<DiaInactivoSede>();
    public DbSet<NovedadProfesional> NovedadesProfesional => Set<NovedadProfesional>();
    public DbSet<ProfesionalServicio> ProfesionalServicios => Set<ProfesionalServicio>();
    public DbSet<CatalogoTipoServicio> CatalogosTipoServicio => Set<CatalogoTipoServicio>();
    public DbSet<ExcepcionCierreHc> ExcepcionesCierreHc => Set<ExcepcionCierreHc>();
    public DbSet<AutorizacionToken> AutorizacionTokens => Set<AutorizacionToken>();
    public DbSet<AutorizacionConcepto> AutorizacionConceptos => Set<AutorizacionConcepto>();
    public DbSet<AutorizacionSolicitud> AutorizacionSolicitudes => Set<AutorizacionSolicitud>();
    public DbSet<RevisionAgenteLog> RevisionAgenteLogs => Set<RevisionAgenteLog>();
    public DbSet<RevisionHallazgoIa> RevisionHallazgosIa => Set<RevisionHallazgoIa>();
    public DbSet<TenantUserTipoCoordinado> TenantUserTiposCoordinados => Set<TenantUserTipoCoordinado>();
    public DbSet<FirmaPacienteRequest> FirmaPacienteRequests => Set<FirmaPacienteRequest>();
    public DbSet<TipologiaArchivo> TipologiaArchivos => Set<TipologiaArchivo>();
    public DbSet<TipologiaArchivoSubcategoria> TipologiaArchivoSubcategorias => Set<TipologiaArchivoSubcategoria>();
    public DbSet<Aseguradora> Aseguradoras => Set<Aseguradora>();
    public DbSet<ContratoAseguradora> ContratosAseguradora => Set<ContratoAseguradora>();
    public DbSet<ContratoSucursal> ContratoSucursales => Set<ContratoSucursal>();
    public DbSet<AseguradoraCuentaMedicaConfig> AseguradoraCuentaMedicaConfigs => Set<AseguradoraCuentaMedicaConfig>();
    public DbSet<AseguradoraInformeItem> AseguradoraInformeItems => Set<AseguradoraInformeItem>();
    public DbSet<AseguradoraInformeContenido> AseguradoraInformeContenidos => Set<AseguradoraInformeContenido>();
    public DbSet<ServicioContrato> ServiciosContrato => Set<ServicioContrato>();
    public DbSet<ServicioBulkUpdate> ServicioBulkUpdates => Set<ServicioBulkUpdate>();
    public DbSet<ServicioBulkUpdateItem> ServicioBulkUpdateItems => Set<ServicioBulkUpdateItem>();
    public DbSet<Paquete> Paquetes => Set<Paquete>();
    public DbSet<PaqueteServicio> PaqueteServicios => Set<PaqueteServicio>();
    public DbSet<CuotaCopago> CuotasCopagos => Set<CuotaCopago>();
    public DbSet<TipoProfesional> TiposProfesional => Set<TipoProfesional>();
    public DbSet<SubCategoriaProfesional> SubCategoriasProfesional => Set<SubCategoriaProfesional>();
    public DbSet<Profesional> Profesionales => Set<Profesional>();
    public DbSet<ProfesionalSubCategoria> ProfesionalSubCategorias => Set<ProfesionalSubCategoria>();
    public DbSet<ProfesionalAgencia> ProfesionalAgencias => Set<ProfesionalAgencia>();
    public DbSet<Rol> Roles => Set<Rol>();
    public DbSet<RolPermiso> RolPermisos => Set<RolPermiso>();
    public DbSet<Sucursal> Sucursales => Set<Sucursal>();
    public DbSet<TenantUserSucursal> TenantUserSucursales => Set<TenantUserSucursal>();
    public DbSet<Paciente> Pacientes => Set<Paciente>();
    public DbSet<PacienteFichaDef> PacienteFichaDefs => Set<PacienteFichaDef>();
    public DbSet<PacienteCampoDef> PacienteCampoDefs => Set<PacienteCampoDef>();
    public DbSet<PacienteCampoRigidoDef> PacienteCampoRigidoDefs => Set<PacienteCampoRigidoDef>();
    public DbSet<PacienteContrato> PacienteContratos => Set<PacienteContrato>();
    public DbSet<PacienteContactoEmergencia> PacienteContactosEmergencia => Set<PacienteContactoEmergencia>();
    public DbSet<CatalogoPaciente> CatalogosPaciente => Set<CatalogoPaciente>();
    public DbSet<AsignacionLote> AsignacionLotes => Set<AsignacionLote>();
    public DbSet<AsignacionAutorizacionDato> AsignacionAutorizacionDatos => Set<AsignacionAutorizacionDato>();
    public DbSet<CierrePeriodo> CierrePeriodos => Set<CierrePeriodo>();
    public DbSet<CierrePeriodoDetalle> CierrePeriodoDetalles => Set<CierrePeriodoDetalle>();
    public DbSet<Asignacion> Asignaciones => Set<Asignacion>();
    public DbSet<AsignacionTurno> AsignacionTurnos => Set<AsignacionTurno>();
    public DbSet<AsignacionTurnoSesion> AsignacionTurnoSesiones => Set<AsignacionTurnoSesion>();
    public DbSet<AsignacionTurnoSesionHc> AsignacionTurnoSesionHcs => Set<AsignacionTurnoSesionHc>();
    public DbSet<Cie11Config> Cie11Configs => Set<Cie11Config>();
    public DbSet<Pais> Paises => Set<Pais>();
    public DbSet<Departamento> Departamentos => Set<Departamento>();
    public DbSet<Municipio> Municipios => Set<Municipio>();
    public DbSet<InteroperabilidadConfig> InteroperabilidadConfigs => Set<InteroperabilidadConfig>();
    public DbSet<InteroperabilidadCredencialSede> InteroperabilidadCredencialesSede => Set<InteroperabilidadCredencialSede>();
    public DbSet<RdaEvento> RdaEventos => Set<RdaEvento>();
    public DbSet<RdaEventoIntento> RdaEventoIntentos => Set<RdaEventoIntento>();
    public DbSet<FacturacionSnapshot> FacturacionSnapshots => Set<FacturacionSnapshot>();
    public DbSet<FacturacionSnapshotFila> FacturacionSnapshotFilas => Set<FacturacionSnapshotFila>();
    public DbSet<FacturacionSnapshotColumnaConfig> FacturacionSnapshotColumnaConfigs => Set<FacturacionSnapshotColumnaConfig>();
    public DbSet<FacturacionSnapshotFilaCambio> FacturacionSnapshotFilaCambios => Set<FacturacionSnapshotFilaCambio>();
    public DbSet<RevisionClinica> RevisionesClinica => Set<RevisionClinica>();
    public DbSet<RevisionClinicaEvento> RevisionClinicaEventos => Set<RevisionClinicaEvento>();
    public DbSet<RevisionPolicy> RevisionPolicies => Set<RevisionPolicy>();
    public DbSet<PreRevisionIaPending> PreRevisionIaPendings => Set<PreRevisionIaPending>();
    public DbSet<DocumentoNota> DocumentoNotas => Set<DocumentoNota>();

    // Orden de Medicamentos publica (QR de verificacion + snapshot inmutable)
    public DbSet<OrdenMedicamentoPublica> OrdenesMedicamentosPublicas => Set<OrdenMedicamentoPublica>();
    public DbSet<VerificacionOrdenLog> VerificacionOrdenLogs => Set<VerificacionOrdenLog>();

    // Modulo Tableros (Kanban colaborativo)
    public DbSet<TaskBoard> TaskBoards => Set<TaskBoard>();
    public DbSet<TaskBoardMember> TaskBoardMembers => Set<TaskBoardMember>();
    public DbSet<TaskBoardColumn> TaskBoardColumns => Set<TaskBoardColumn>();
    public DbSet<TaskCard> TaskCards => Set<TaskCard>();
    public DbSet<TaskCardAssignment> TaskCardAssignments => Set<TaskCardAssignment>();
    public DbSet<TaskCardTag> TaskCardTags => Set<TaskCardTag>();
    public DbSet<TaskCardTagAssignment> TaskCardTagAssignments => Set<TaskCardTagAssignment>();
    public DbSet<TaskCardChecklistItem> TaskCardChecklistItems => Set<TaskCardChecklistItem>();
    public DbSet<TaskCardActivity> TaskCardActivities => Set<TaskCardActivity>();
    public DbSet<TaskCardAttachment> TaskCardAttachments => Set<TaskCardAttachment>();
    public DbSet<TaskFieldDefinition> TaskFieldDefinitions => Set<TaskFieldDefinition>();
    public DbSet<TaskBoardColumnPref> TaskBoardColumnPrefs => Set<TaskBoardColumnPref>();
    public DbSet<PqrRespuestaPlantilla> PqrRespuestaPlantillas => Set<PqrRespuestaPlantilla>();

    // Fase 8.1 - Fundamentos canonicos: Episodio + Location + contador generico.
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Episodio> Episodios => Set<Episodio>();
    public DbSet<EpisodioParticipante> EpisodioParticipantes => Set<EpisodioParticipante>();
    public DbSet<EpisodioUbicacion> EpisodioUbicaciones => Set<EpisodioUbicacion>();
    public DbSet<Consecutivo> Consecutivos => Set<Consecutivo>();

    // Capa 20 Ola 1 - Plataforma clinica: auditoria de lectura + politica de acceso clinico.
    public DbSet<AuditLecturaHc> AuditLecturasHc => Set<AuditLecturaHc>();
    public DbSet<PoliticaAccesoClinico> PoliticasAccesoClinico => Set<PoliticaAccesoClinico>();
    public DbSet<AccesoEmergencia> AccesosEmergencia => Set<AccesoEmergencia>();
    // Capa 8 Urgencias y Triaje (doc 3 seccion 11).
    public DbSet<UrgenciasIngreso> UrgenciasIngresos => Set<UrgenciasIngreso>();
    public DbSet<ProtocoloTriajeVersion> ProtocolosTriajeVersion => Set<ProtocoloTriajeVersion>();
    public DbSet<AprobadorClinico> AprobadoresClinicos => Set<AprobadorClinico>();
    public DbSet<Triaje> Triajes => Set<Triaje>();
    public DbSet<SignoVital> SignosVitales => Set<SignoVital>();
    public DbSet<ReevaluacionProgramada> ReevaluacionesProgramadas => Set<ReevaluacionProgramada>();
    public DbSet<AlertaClinica> AlertasClinicas => Set<AlertaClinica>();
    public DbSet<CodigoActivacion> CodigosActivacion => Set<CodigoActivacion>();
    public DbSet<CodigoActivacionTipo> CodigoActivacionTipos => Set<CodigoActivacionTipo>();
    public DbSet<EventoSaturacion> EventosSaturacion => Set<EventoSaturacion>();
    public DbSet<TriajeMuestraConcordancia> TriajeMuestrasConcordancia => Set<TriajeMuestraConcordancia>();
    public DbSet<UrgenciasPolicy> UrgenciasPolicies => Set<UrgenciasPolicy>();
    // Capa 9 Hospitalizacion (doc 3 seccion 12).
    public DbSet<HospitalizacionIngreso> HospitalizacionIngresos => Set<HospitalizacionIngreso>();
    public DbSet<SolicitudIngreso> SolicitudesIngreso => Set<SolicitudIngreso>();
    public DbSet<PlanCuidadoEnfermeria> PlanesCuidadoEnfermeria => Set<PlanCuidadoEnfermeria>();
    public DbSet<Interconsulta> Interconsultas => Set<Interconsulta>();
    public DbSet<TareaLimpieza> TareasLimpieza => Set<TareaLimpieza>();
    public DbSet<PermisoSalida> PermisosSalida => Set<PermisoSalida>();
    public DbSet<EgresoHospitalario> EgresosHospitalarios => Set<EgresoHospitalario>();
    public DbSet<ConteoFisicoCamas> ConteosFisicosCamas => Set<ConteoFisicoCamas>();
    public DbSet<HospitalizacionPolicy> HospitalizacionPolicies => Set<HospitalizacionPolicy>();
    public DbSet<EgresoChecklistVersion> EgresoChecklistVersiones => Set<EgresoChecklistVersion>();
    public DbSet<LocationBloqueo> LocationBloqueos => Set<LocationBloqueo>();
    public DbSet<LocationEstadoHistorial> LocationEstadosHistorial => Set<LocationEstadoHistorial>();
    public DbSet<TrasladoPendiente> TrasladosPendientes => Set<TrasladoPendiente>();
    public DbSet<EpisodioBitacora> EpisodioBitacoras => Set<EpisodioBitacora>();
    // Cerebros (bases de conocimiento tipo Obsidian, portado de ECOREX) + vinculo agente IA - cerebro.
    public DbSet<Cerebro> Cerebros => Set<Cerebro>();
    public DbSet<CerebroCategoria> CerebroCategorias => Set<CerebroCategoria>();
    public DbSet<CerebroNota> CerebroNotas => Set<CerebroNota>();
    public DbSet<CerebroNotaEnlace> CerebroNotaEnlaces => Set<CerebroNotaEnlace>();
    public DbSet<CerebroNotaVersion> CerebroNotaVersiones => Set<CerebroNotaVersion>();
    public DbSet<CerebroAdjunto> CerebroAdjuntos => Set<CerebroAdjunto>();
    public DbSet<CerebroPlantilla> CerebroPlantillas => Set<CerebroPlantilla>();
    public DbSet<CerebroPlantillaNota> CerebroPlantillaNotas => Set<CerebroPlantillaNota>();
    public DbSet<AiAgentCerebro> AiAgentCerebros => Set<AiAgentCerebro>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Todos los enums se persisten como texto (legibles y estables ante reordenamientos).
        configurationBuilder.Properties<TenantStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<TenantKind>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<SubscriptionStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<BillingFrequency>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<PaymentStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<PlatformRole>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<LimitEnforcementMode>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AuditActorType>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<TenantRole>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<PlatformUserStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<LeadVisibility>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<WhatsAppLineStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<WhatsAppProvider>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<LeadStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<FollowUpTaskStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<MessageDirection>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<MessageMediaType>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AiProvider>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AgentResourceType>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AutomationTrigger>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AutomationAction>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<WompiEnvironment>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<WompiIntegrationStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<EvolutionIntegrationStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<WebhookProcessingStatus>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<PipelineFieldType>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AmbienteIhce>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<ModalidadRdaIhce>().HaveConversion<string>().HaveMaxLength(30);
        configurationBuilder.Properties<EstadoRdaEvento>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<TipoRdaIhce>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<TipoSnapshot>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<EstadoSnapshot>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<RevisionEstadoAgregado>().HaveConversion<string>().HaveMaxLength(30);
        configurationBuilder.Properties<RevisionTipoEvento>().HaveConversion<string>().HaveMaxLength(30);
        configurationBuilder.Properties<RevisionResultado>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<RevisionActorTipo>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<AlertaCondicion>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AlertaDisparoTipo>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AlertaAnclaRelativa>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AlertaDestinatario>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AlertaCanal>().HaveConversion<string>().HaveMaxLength(40);
        configurationBuilder.Properties<AlertaGestion>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<LlamadaVozEstado>().HaveConversion<string>().HaveMaxLength(30);
        // DayOfWeek (BCL) como texto ("Monday"...) para las agendas: legible y estable.
        configurationBuilder.Properties<DayOfWeek>().HaveConversion<string>().HaveMaxLength(12);
        configurationBuilder.Properties<TipoNovedadProfesional>().HaveConversion<string>().HaveMaxLength(20);
        configurationBuilder.Properties<PacienteCampoTipo>().HaveConversion<string>().HaveMaxLength(40);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ConfigureEntities(modelBuilder);
        ApplyTenantQueryFilters(modelBuilder);
    }

    private static void ConfigureEntities(ModelBuilder modelBuilder)
    {
        ConfigureEpisodiosYLocations(modelBuilder);
        ConfigurePlataformaAccesoClinico(modelBuilder);
        ConfigureUrgencias(modelBuilder);
        ConfigureHospitalizacion(modelBuilder);
        ConfigureCerebros(modelBuilder);

        // Ingesta de correos -> PQR (buzones IMAP por tenant + bitacora/dedup).
        modelBuilder.Entity<TenantEmailIngestConfig>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(150).IsRequired();
            b.Property(x => x.EmailAddress).HasMaxLength(256).IsRequired();
            b.Property(x => x.ImapHost).HasMaxLength(200).IsRequired();
            b.Property(x => x.Folder).HasMaxLength(200).IsRequired();
            b.Property(x => x.LastResultSummary).HasMaxLength(500);
            b.HasIndex(x => x.TenantId);
        });

        modelBuilder.Entity<EmailIngestLog>(b =>
        {
            b.Property(x => x.MessageId).HasMaxLength(998).IsRequired();
            b.Property(x => x.FromAddress).HasMaxLength(320);
            b.Property(x => x.FromName).HasMaxLength(320);
            b.Property(x => x.Subject).HasMaxLength(500);
            b.Property(x => x.TipoPqrs).HasMaxLength(80);
            // Dedup: un correo (Message-ID) se procesa una sola vez por buzon.
            b.HasIndex(x => new { x.ConfigId, x.MessageId }).IsUnique();
        });

        modelBuilder.Entity<Tenant>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(200).IsRequired();
            b.Property(x => x.LegalName).HasMaxLength(250);
            b.Property(x => x.TaxId).HasMaxLength(80);
            b.Property(x => x.Country).HasMaxLength(80);
            b.Property(x => x.Currency).HasMaxLength(10);
            b.Property(x => x.LogoUrl).HasMaxLength(500);
        });

        modelBuilder.Entity<SaasPlan>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.Currency).HasMaxLength(10);
            b.Property(x => x.MonthlyPrice).HasPrecision(12, 2);
            b.Property(x => x.YearlyPrice).HasPrecision(12, 2);
            b.HasMany(x => x.Limits)
                .WithOne(x => x.Plan!)
                .HasForeignKey(x => x.PlanId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SaasPlanLimit>(b =>
        {
            b.Property(x => x.LimitKey).HasMaxLength(150).IsRequired();
            b.Property(x => x.LimitUnit).HasMaxLength(50);
            b.HasIndex(x => new { x.PlanId, x.LimitKey }).IsUnique();
        });

        modelBuilder.Entity<TenantSubscription>(b =>
        {
            b.HasOne(x => x.Tenant).WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Plan).WithMany().HasForeignKey(x => x.PlanId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.PaymentMethodLabel).HasMaxLength(80);
            b.HasIndex(x => x.TenantId);
        });

        modelBuilder.Entity<TenantPayment>(b =>
        {
            b.Property(x => x.Amount).HasPrecision(12, 2);
            b.Property(x => x.Currency).HasMaxLength(10).IsRequired();
            b.Property(x => x.Provider).HasMaxLength(50).IsRequired();
            b.Property(x => x.ProviderReference).HasMaxLength(200);
            b.HasOne(x => x.Subscription).WithMany().HasForeignKey(x => x.SubscriptionId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => x.TenantId);
        });

        modelBuilder.Entity<PlatformUser>(b =>
        {
            b.Property(x => x.Email).HasMaxLength(256).IsRequired();
            b.Property(x => x.DisplayName).HasMaxLength(200);
            b.Property(x => x.GoogleSubject).HasMaxLength(255);
            b.Property(x => x.AuthProvider).HasMaxLength(50).IsRequired();
            b.Property(x => x.Documento).HasMaxLength(40);
            // Campos personales (modulo Administracion de Usuarios)
            b.Property(x => x.Username).HasMaxLength(80);
            b.Property(x => x.PrimerNombre).HasMaxLength(80);
            b.Property(x => x.SegundoNombre).HasMaxLength(80);
            b.Property(x => x.PrimerApellido).HasMaxLength(80);
            b.Property(x => x.SegundoApellido).HasMaxLength(80);
            b.Property(x => x.Celular).HasMaxLength(40);
            b.Property(x => x.Fijo).HasMaxLength(40);
            b.Property(x => x.Ciudad).HasMaxLength(120);
            b.Property(x => x.Direccion).HasMaxLength(250);
            b.HasIndex(x => x.Email).IsUnique();
            b.HasIndex(x => x.GoogleSubject).IsUnique().HasFilter("google_subject IS NOT NULL");
            b.HasIndex(x => x.Documento).IsUnique().HasFilter("documento IS NOT NULL");
            // Username unico (excluye nulls para no chocar entre usuarios sin username).
            b.HasIndex(x => x.Username).IsUnique().HasFilter("username IS NOT NULL");
        });

        modelBuilder.Entity<SuperAdminAuditLog>(b =>
        {
            b.Property(x => x.ActionName).HasMaxLength(200).IsRequired();
            b.Property(x => x.EntityName).HasMaxLength(150).IsRequired();
            b.Property(x => x.IpAddress).HasMaxLength(80);
            b.Property(x => x.PreviousValue).HasColumnType("jsonb");
            b.Property(x => x.NewValue).HasColumnType("jsonb");
            b.HasIndex(x => x.TenantId);
            b.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<PlatformBranding>(b =>
        {
            b.Property(x => x.PlatformName).HasMaxLength(120).IsRequired();
            b.Property(x => x.Tagline).HasMaxLength(160);
            b.Property(x => x.LoginLogoUrl).HasMaxLength(500);
            b.Property(x => x.LoginHeadline).HasMaxLength(160);
            b.Property(x => x.LoginSubtext).HasMaxLength(600);
        });

        modelBuilder.Entity<EmailConfig>(b =>
        {
            b.Property(x => x.SmtpHost).HasMaxLength(200);
            b.Property(x => x.SmtpUser).HasMaxLength(200);
            b.Property(x => x.FromEmail).HasMaxLength(200);
            b.Property(x => x.FromName).HasMaxLength(160);
        });

        modelBuilder.Entity<PasswordResetToken>(b =>
        {
            b.Property(x => x.TokenHash).HasMaxLength(80).IsRequired();
            b.HasIndex(x => x.TokenHash);
            b.HasIndex(x => x.PlatformUserId);
        });

        modelBuilder.Entity<GoogleAuthConfig>(b =>
        {
            b.Property(x => x.ClientId).HasMaxLength(300);
        });

        modelBuilder.Entity<TenantApiConfig>(b =>
        {
            b.Property(x => x.ApiKeyHash).HasMaxLength(80);
            b.HasIndex(x => x.ApiKeyHash);
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        modelBuilder.Entity<BitacoraIaApiConfig>(b =>
        {
            b.Property(x => x.ApiKeyHash).HasMaxLength(80);
            b.HasIndex(x => x.ApiKeyHash);
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        // IMP-146: tokens personales del servidor MCP. Busqueda por hash (unica lectura cross-tenant).
        modelBuilder.Entity<McpTokenPersonal>(b =>
        {
            b.ToTable("mcp_tokens_personales");
            b.Property(x => x.Nombre).HasMaxLength(80).IsRequired();
            b.Property(x => x.TokenHash).HasMaxLength(80).IsRequired();
            b.Property(x => x.Prefijo).HasMaxLength(16).IsRequired();
            b.HasIndex(x => x.TokenHash).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.TenantUserId });
        });

        modelBuilder.Entity<TenantFormWebhookConfig>(b =>
        {
            b.Property(x => x.TokenHash).HasMaxLength(80);
            b.HasIndex(x => x.TokenHash);
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        modelBuilder.Entity<FormWebhookEvent>(b =>
        {
            b.Property(x => x.DedupHash).HasMaxLength(80).IsRequired();
            // Idempotencia por (tenant + payload) dentro de una ventana de tiempo.
            b.HasIndex(x => new { x.TenantId, x.DedupHash });
            b.HasIndex(x => x.ReceivedAt);
        });

        modelBuilder.Entity<WompiMasterConfig>(b =>
        {
            b.Property(x => x.PublicKey).HasMaxLength(200);
            b.Property(x => x.WebhookEndpoint).HasMaxLength(500);
            b.Property(x => x.Currency).HasMaxLength(10).IsRequired();
        });

        modelBuilder.Entity<EvolutionMasterConfig>(b =>
        {
            b.Property(x => x.BaseUrl).HasMaxLength(500);
            b.Property(x => x.WebhookMode).HasMaxLength(20).HasDefaultValue("Development");
            b.Property(x => x.WebhookPublicUrl).HasMaxLength(500);
            b.Property(x => x.WebhookActiveUrl).HasMaxLength(500);
            b.Property(x => x.WebhookToken).HasMaxLength(200);
        });

        modelBuilder.Entity<AiProviderConfig>(b =>
        {
            b.Property(x => x.Model).HasMaxLength(120);
            b.Property(x => x.BaseUrl).HasMaxLength(500);
            b.HasIndex(x => x.Provider).IsUnique();
        });

        modelBuilder.Entity<WompiWebhookEvent>(b =>
        {
            b.Property(x => x.ProviderEventId).HasMaxLength(250).IsRequired();
            b.Property(x => x.TransactionId).HasMaxLength(200);
            b.Property(x => x.Reference).HasMaxLength(200);
            b.Property(x => x.Note).HasMaxLength(500);
            b.Property(x => x.RawPayload).HasColumnType("jsonb");
            // Idempotencia: un evento (transaction + timestamp) no se procesa dos veces.
            b.HasIndex(x => x.ProviderEventId).IsUnique();
        });

        modelBuilder.Entity<TenantUser>(b =>
        {
            b.Property(x => x.Email).HasMaxLength(256).IsRequired();
            b.Property(x => x.InvitationToken).HasMaxLength(128);
            b.HasOne(x => x.PlatformUser).WithMany().HasForeignKey(x => x.PlatformUserId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.PlatformUserId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Email }).IsUnique();
            b.HasIndex(x => x.InvitationToken);
        });

        modelBuilder.Entity<TenantConfiguration>(b =>
        {
            b.Property(x => x.ConfigKey).HasMaxLength(150).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.ConfigKey }).IsUnique();
        });

        modelBuilder.Entity<TenantEvolutionConfig>(b =>
        {
            // Campos del servidor propio: opcionales (cuando la agencia usa el servidor maestro quedan nulos).
            b.Property(x => x.BaseUrl).HasMaxLength(500);
            b.Property(x => x.InstanceName).HasMaxLength(200);
            b.Property(x => x.WebhookUrl).HasMaxLength(500);
            // Una configuracion Evolution por tenant.
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        modelBuilder.Entity<WhatsAppLine>(b =>
        {
            b.Property(x => x.InstanceName).HasMaxLength(200).IsRequired();
            b.Property(x => x.PhoneNumber).HasMaxLength(40);
            // Token opaco del webhook entrante; formato base64url ~32-64 chars.
            // Buscamos por este valor en el endpoint anonimo, por eso unique
            // globalmente (no scoped a tenant): dos lineas de tenants distintos
            // no pueden colisionar.
            b.Property(x => x.InboundToken).HasMaxLength(128);
            b.HasIndex(x => new { x.TenantId, x.InstanceName }).IsUnique();
            b.HasIndex(x => x.AssignedToTenantUserId);
            b.HasIndex(x => x.InboundToken).IsUnique().HasFilter("inbound_token IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.Provider });
        });

        modelBuilder.Entity<TenantGupshupConfig>(b =>
        {
            b.Property(x => x.AppName).HasMaxLength(200).IsRequired();
            b.Property(x => x.WabaId).HasMaxLength(80);
            b.Property(x => x.PhoneNumber).HasMaxLength(40);
            b.Property(x => x.DisplayName).HasMaxLength(200);
            // Blobs cifrados (Data Protection): dejamos text sin cota; el
            // ciphertext base64 supera los ~500 chars con facilidad.
            b.Property(x => x.ApiKeyEncrypted).HasColumnType("text").IsRequired();
            b.Property(x => x.PartnerTokenEncrypted).HasColumnType("text");
            // Multiples Apps por tenant permitidas; unica por (tenant, appId).
            b.HasIndex(x => new { x.TenantId, x.AppId }).IsUnique();
        });

        modelBuilder.Entity<TenantWhatsAppTemplateBinding>(b =>
        {
            b.Property(x => x.Role).HasConversion<int>();
            b.Property(x => x.TemplateId).HasMaxLength(80).IsRequired();
            b.Property(x => x.TemplateName).HasMaxLength(200).IsRequired();
            b.Property(x => x.LanguageCode).HasMaxLength(20).IsRequired();
            b.HasOne(x => x.Line).WithMany().HasForeignKey(x => x.LineId).OnDelete(DeleteBehavior.Restrict);
            // Solo un binding por (tenant, rol). Al reasignar hacemos UPDATE, no INSERT.
            b.HasIndex(x => new { x.TenantId, x.Role }).IsUnique();
        });

        modelBuilder.Entity<PipelineStage>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Name }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.SortOrder });
        });

        modelBuilder.Entity<PipelineFieldDefinition>(b =>
        {
            b.Property(x => x.FieldKey).HasMaxLength(80).IsRequired();
            b.Property(x => x.Label).HasMaxLength(150).IsRequired();
            b.Property(x => x.Options).HasMaxLength(2000);
            b.Property(x => x.Description).HasMaxLength(600);
            b.Property(x => x.RepeatWithFieldKey).HasMaxLength(80);
            b.HasOne(x => x.Stage).WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.StageId, x.SortOrder });
            b.HasIndex(x => new { x.StageId, x.FieldKey }).IsUnique();
        });

        modelBuilder.Entity<Lead>(b =>
        {
            b.Property(x => x.ContactName).HasMaxLength(200).IsRequired();
            b.Property(x => x.ContactPhone).HasMaxLength(40);
            b.Property(x => x.Destination).HasMaxLength(200);
            b.Property(x => x.Currency).HasMaxLength(10);
            b.Property(x => x.LossReason).HasMaxLength(500);
            b.Property(x => x.EstimatedValue).HasPrecision(14, 2);
            b.Property(x => x.FieldValuesJson).HasColumnType("jsonb");
            b.Property(x => x.ArchiveReason).HasMaxLength(80);
            b.Property(x => x.ArchiveNote).HasMaxLength(1000);
            b.Property(x => x.ArchivedByName).HasMaxLength(200);
            b.HasOne(x => x.Stage).WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.StageId });
            b.HasIndex(x => x.AssignedToTenantUserId);
            b.HasIndex(x => new { x.TenantId, x.ArchivedAt });
        });

        modelBuilder.Entity<LeadActivity>(b =>
        {
            b.Property(x => x.ActivityType).HasMaxLength(80).IsRequired();
            b.Property(x => x.Description).HasMaxLength(1000);
            b.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.LeadId });
        });

        modelBuilder.Entity<LeadNote>(b =>
        {
            b.Property(x => x.Content).HasMaxLength(2000).IsRequired();
            b.Property(x => x.Color).HasMaxLength(20).IsRequired();
            b.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.LeadId });
        });

        modelBuilder.Entity<LeadFile>(b =>
        {
            b.Property(x => x.FileName).HasMaxLength(255).IsRequired();
            b.Property(x => x.Url).HasMaxLength(500).IsRequired();
            b.Property(x => x.ContentType).HasMaxLength(120).IsRequired();
            b.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.LeadId });
        });

        modelBuilder.Entity<FollowUpTask>(b =>
        {
            b.Property(x => x.Title).HasMaxLength(200).IsRequired();
            b.Property(x => x.Notes).HasMaxLength(1000);
            b.HasOne(x => x.Lead).WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.Status });
            b.HasIndex(x => new { x.TenantId, x.DueAt });
        });

        modelBuilder.Entity<Conversation>(b =>
        {
            b.Property(x => x.ContactPhone).HasMaxLength(40).IsRequired();
            b.Property(x => x.ContactName).HasMaxLength(200);
            b.HasIndex(x => new { x.TenantId, x.ContactPhone }).IsUnique();
        });

        modelBuilder.Entity<Message>(b =>
        {
            b.Property(x => x.Body).HasMaxLength(4000);
            b.Property(x => x.MessageType).HasMaxLength(40).IsRequired();
            b.Property(x => x.ExternalId).HasMaxLength(200);
            b.Property(x => x.MediaUrl).HasMaxLength(500);
            b.Property(x => x.MediaMimeType).HasMaxLength(120);
            b.Property(x => x.SentByName).HasMaxLength(200);
            b.HasOne(x => x.Conversation).WithMany().HasForeignKey(x => x.ConversationId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.ConversationId });
            // Idempotencia de ingesta: un mensaje externo no se inserta dos veces.
            b.HasIndex(x => new { x.TenantId, x.ExternalId }).IsUnique().HasFilter("external_id IS NOT NULL");
        });

        modelBuilder.Entity<MessageTemplate>(b =>
        {
            b.Property(x => x.Category).HasMaxLength(40).IsRequired();
            b.Property(x => x.Body).HasMaxLength(4000);
            b.Property(x => x.MediaUrl).HasMaxLength(500);
            b.Property(x => x.MediaMimeType).HasMaxLength(120);
            b.HasIndex(x => new { x.TenantId, x.Category, x.SortOrder });
        });

        modelBuilder.Entity<QuoteTemplate>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.HtmlContent).HasColumnType("text");
            b.HasIndex(x => new { x.TenantId, x.IsDefault });
        });

        modelBuilder.Entity<TemplateAsset>(b =>
        {
            b.Property(x => x.FileName).HasMaxLength(255).IsRequired();
            b.Property(x => x.Url).HasMaxLength(500).IsRequired();
            b.Property(x => x.MimeType).HasMaxLength(120);
            b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<AiAgent>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.Role).HasMaxLength(100);
            b.Property(x => x.Model).HasMaxLength(100);
            b.Property(x => x.SystemPrompt).HasColumnType("text");
            b.HasIndex(x => new { x.TenantId, x.SortOrder });
        });

        modelBuilder.Entity<AiAgentResource>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.Detail).HasColumnType("text");
            b.Property(x => x.FileUrl).HasMaxLength(500);
            b.Property(x => x.FileName).HasMaxLength(255);
            b.HasOne(x => x.Agent).WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.AgentId, x.SortOrder });
        });

        modelBuilder.Entity<AiAgentPrompt>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.Rule).HasMaxLength(500);
            b.Property(x => x.Body).HasColumnType("text");
            b.HasOne(x => x.Agent).WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.AgentId, x.SortOrder });
        });

        modelBuilder.Entity<AiUsageLog>(b =>
        {
            b.Property(x => x.Model).HasMaxLength(120);
            b.Property(x => x.Source).HasMaxLength(40);
            b.Property(x => x.EstimatedCostUsd).HasPrecision(12, 6);
            b.HasIndex(x => new { x.TenantId, x.AgentId });
            b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<AutomationRule>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.FollowUpTitle).HasMaxLength(200);
            b.Property(x => x.TimeWindowStart).HasMaxLength(5);
            b.Property(x => x.TimeWindowEnd).HasMaxLength(5);
            b.Property(x => x.TemplateCategory).HasMaxLength(40);
            b.Property(x => x.ShiftName).HasMaxLength(60);
            b.HasOne(x => x.AiAgent).WithMany().HasForeignKey(x => x.AiAgentId)
                .OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.SortOrder });
            b.HasIndex(x => x.AiAgentId);
        });

        modelBuilder.Entity<FormDefinition>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.CodigoSecundario).HasMaxLength(80);
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Version).HasMaxLength(20);
            b.Property(x => x.Tipo).HasMaxLength(40);
            b.Property(x => x.SchemaJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.PrefillRoutesJson).HasColumnType("jsonb");
            b.Property(x => x.FormatoEvolucionCodigo).HasMaxLength(40);
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
            // CodigoSecundario NO es unico - es un id alternativo libre.
            b.HasIndex(x => new { x.TenantId, x.CodigoSecundario });
        });

        modelBuilder.Entity<FormDefinitionSnapshot>(b =>
        {
            // Misma forma que FormDefinition para que el snapshot pueda contener
            // cualquier valor que aceptaba la fila viva. MaxLength espejado.
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Version).HasMaxLength(20);
            b.Property(x => x.Tipo).HasMaxLength(40);
            b.Property(x => x.SchemaJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.PrefillRoutesJson).HasColumnType("jsonb");
            b.Property(x => x.Motivo).HasMaxLength(80);
            b.HasOne(x => x.FormDefinition)
                .WithMany()
                .HasForeignKey(x => x.FormDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
            // Index compuesto para el listado descendente por FormDefinition
            // (la consulta dominante: "ultimas 20 versiones de este formulario").
            b.HasIndex(x => new { x.FormDefinitionId, x.SnapshotAt })
                .IsDescending(false, true);
        });

        modelBuilder.Entity<Medicamento>(b =>
        {
            // Catalogo CUM (INVIMA). Sin uniques: la unicidad funcional viene del
            // Excel oficial. NO usamos HasMaxLength: el INVIMA cambia los anchos
            // sin avisar (vimos campos de 40 chars desbordando el ancho oficial
            // documentado). En Postgres `text` y `varchar(n)` tienen el mismo
            // rendimiento, asi que dejamos text para tolerar cualquier ancho.
            // Indices solo en las columnas que se usan en busquedas frecuentes.
            b.Property(x => x.Expediente).HasColumnType("text");
            b.Property(x => x.Producto).HasColumnType("text");
            b.Property(x => x.Titular).HasColumnType("text");
            b.Property(x => x.RegistroSanitario).HasColumnType("text");
            b.Property(x => x.EstadoRegistro).HasColumnType("text");
            b.Property(x => x.ExpedienteCum).HasColumnType("text");
            b.Property(x => x.ConsecutivoCum).HasColumnType("text");
            b.Property(x => x.CantidadCum).HasColumnType("text");
            b.Property(x => x.DescripcionComercial).HasColumnType("text");
            b.Property(x => x.EstadoCum).HasColumnType("text");
            b.Property(x => x.MuestraMedica).HasColumnType("text");
            b.Property(x => x.Unidad).HasColumnType("text");
            b.Property(x => x.Atc).HasColumnType("text");
            b.Property(x => x.DescripcionAtc).HasColumnType("text");
            b.Property(x => x.ViaAdministracion).HasColumnType("text");
            b.Property(x => x.Concentracion).HasColumnType("text");
            b.Property(x => x.PrincipioActivo).HasColumnType("text");
            b.Property(x => x.UnidadMedida).HasColumnType("text");
            b.Property(x => x.Cantidad).HasColumnType("text");
            b.Property(x => x.UnidadReferencia).HasColumnType("text");
            b.Property(x => x.FormaFarmaceutica).HasColumnType("text");
            b.Property(x => x.NombreRol).HasColumnType("text");
            b.Property(x => x.TipoRol).HasColumnType("text");
            b.Property(x => x.Modalidad).HasColumnType("text");
            b.Property(x => x.Ium).HasColumnType("text");
            b.HasIndex(x => new { x.TenantId, x.Producto });
            b.HasIndex(x => new { x.TenantId, x.RegistroSanitario });
            b.HasIndex(x => new { x.TenantId, x.Ium });
            b.HasIndex(x => new { x.TenantId, x.Atc });
        });

        modelBuilder.Entity<Diagnostico>(b =>
        {
            // Base de datos de diagnosticos (reemplaza WHO ICD-11 API). Codigo unico
            // por tenant. Nombre y descripcion en text por si la fuente trae
            // clasificaciones largas ("SECCION 00 PROCEDIMIENTOS QUIRURGICOS...").
            b.Property(x => x.Codigo).HasMaxLength(60).IsRequired();
            b.Property(x => x.Nombre).HasColumnType("text").IsRequired();
            b.Property(x => x.Descripcion).HasColumnType("text");
            b.Property(x => x.Fuente).HasMaxLength(60);
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Habilitado });
        });

        modelBuilder.Entity<CatalogoServicioReferencia>(b =>
        {
            // Catalogos "de referencia" (RxImag, Lab, Servicios, Insumos). Un codigo
            // unico por (tenant, tipo) — el usuario puede recargar el Excel y
            // hacemos upsert por codigo. Nombre en text por si el Excel del
            // proveedor trae descripciones largas o con caracteres especiales.
            b.Property(x => x.Codigo).HasMaxLength(60).IsRequired();
            b.Property(x => x.Nombre).HasColumnType("text").IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Tipo, x.Codigo }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Tipo, x.Activo });
        });

        modelBuilder.Entity<HistoriaClinicaOrdenExterna>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(60);
            b.Property(x => x.Descripcion).HasColumnType("text").IsRequired();
            b.Property(x => x.Cantidad).HasMaxLength(60);
            b.Property(x => x.Observaciones).HasColumnType("text");
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.Tipo });
        });

        modelBuilder.Entity<HistoriaClinicaMedicamento>(b =>
        {
            b.Property(x => x.NombreMedicamento).HasColumnType("text").IsRequired();
            b.Property(x => x.Cantidad).HasColumnType("text");
            b.Property(x => x.Frecuencia).HasColumnType("text");
            b.Property(x => x.Dias).HasColumnType("text");
            b.Property(x => x.Posologia).HasColumnType("text");
            b.Property(x => x.Observacion).HasColumnType("text");
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Medicamento).WithMany().HasForeignKey(x => x.MedicamentoId)
                .OnDelete(DeleteBehavior.SetNull);
            b.Property(x => x.NumeroOrden).HasDefaultValue(1);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.NumeroOrden, x.Orden });
        });

        modelBuilder.Entity<HistoriaClinicaOrdenServicio>(b =>
        {
            b.Property(x => x.CodigoServicio).HasColumnType("text");
            b.Property(x => x.Descripcion).HasColumnType("text").IsRequired();
            b.Property(x => x.Cantidad).HasColumnType("text");
            b.Property(x => x.Observaciones).HasColumnType("text");
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.ServicioContrato).WithMany().HasForeignKey(x => x.ServicioContratoId)
                .OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.NumeroOrden, x.Orden });
        });

        modelBuilder.Entity<HistoriaClinicaIncapacidad>(b =>
        {
            b.Property(x => x.Motivo).HasColumnType("text").IsRequired();
            b.Property(x => x.Tipo).HasMaxLength(60);
            b.Property(x => x.InicialOProrroga).HasMaxLength(20);
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.Orden });
        });

        modelBuilder.Entity<HistoriaClinicaInsumo>(b =>
        {
            b.Property(x => x.Codigo).HasColumnType("text");
            b.Property(x => x.Descripcion).HasColumnType("text").IsRequired();
            b.Property(x => x.Cantidad).HasColumnType("text");
            b.Property(x => x.Observaciones).HasColumnType("text");
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.NumeroOrden).HasDefaultValue(1);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.NumeroOrden, x.Orden });
        });

        modelBuilder.Entity<HistoriaClinicaSuministroMedicamento>(b =>
        {
            b.Property(x => x.Presentacion).HasColumnType("text").IsRequired();
            b.Property(x => x.Dosis).HasColumnType("text");
            b.Property(x => x.Cantidad).HasColumnType("text");
            b.Property(x => x.Via).HasColumnType("text");
            b.Property(x => x.UsuarioCreacionNombre).HasMaxLength(200);
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            // Index compuesto para consulta por HC + orden cronologico (FechaHora es el eje natural del PDF).
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.FechaHora });
        });

        modelBuilder.Entity<SqlConsoleLog>(b =>
        {
            b.Property(x => x.Query).HasColumnType("text").IsRequired();
            b.Property(x => x.QueryType).HasMaxLength(20);
            b.Property(x => x.UserName).HasMaxLength(200);
            b.Property(x => x.ErrorMessage).HasColumnType("text");
            b.HasIndex(x => new { x.TenantId, x.ExecutedAt });
            b.HasIndex(x => x.ExecutedAt);
        });

        modelBuilder.Entity<HistoriaClinicaCertificacion>(b =>
        {
            b.Property(x => x.Titulo).HasMaxLength(200).IsRequired();
            b.Property(x => x.Contenido).HasColumnType("text").IsRequired();
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.Orden });
        });

        modelBuilder.Entity<HistoriaClinicaRemision>(b =>
        {
            // Texto libre (sin HasMaxLength) para tolerar capitulos / nombres largos del CUPS oficial.
            b.Property(x => x.Capitulo).HasColumnType("text").IsRequired();
            b.Property(x => x.EspecialidadCodigo).HasColumnType("text");
            b.Property(x => x.EspecialidadNombre).HasColumnType("text").IsRequired();
            b.Property(x => x.Motivo).HasColumnType("text");
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.Orden });
        });

        modelBuilder.Entity<AsistenteChatMensaje>(b =>
        {
            b.Property(x => x.Rol).HasMaxLength(20).IsRequired();
            b.Property(x => x.Texto).HasColumnType("text").IsRequired();
            b.Property(x => x.AgenteNombreSnapshot).HasMaxLength(200);
            b.HasOne(x => x.Paciente).WithMany().HasForeignKey(x => x.PacienteId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.PacienteId, x.Cuando });
        });

        modelBuilder.Entity<RelacionFormulario>(b =>
        {
            b.Property(x => x.TipoRelacion).HasMaxLength(40);
            b.Property(x => x.Observacion).HasMaxLength(500);
            b.HasOne(x => x.FormularioOrigen).WithMany().HasForeignKey(x => x.FormularioOrigenId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.FormularioDestino).WithMany().HasForeignKey(x => x.FormularioDestinoId)
                .OnDelete(DeleteBehavior.Restrict);
            // No se permite el mismo par (origen, destino) duplicado dentro del tenant.
            b.HasIndex(x => new { x.TenantId, x.FormularioOrigenId, x.FormularioDestinoId }).IsUnique();
        });

        // IMP-122: documentos que un formulario exige anexar (ej. "Lista de firmas").
        modelBuilder.Entity<FormDocumentoRequerido>(b =>
        {
            b.ToTable("form_documentos_requeridos");
            b.HasOne(x => x.FormDefinition).WithMany().HasForeignKey(x => x.FormDefinitionId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.TipologiaArchivo).WithMany().HasForeignKey(x => x.TipologiaArchivoId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.FormDefinitionId });
        });

        modelBuilder.Entity<HistoriaClinicaEscala>(b =>
        {
            b.Property(x => x.ValoresJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.EspecialistaNombre).HasMaxLength(200);
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.FormDefinition).WithMany().HasForeignKey(x => x.FormDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.FechaApertura });
        });

        modelBuilder.Entity<HistoriaClinicaDocumento>(b =>
        {
            b.Property(x => x.Tipo).HasMaxLength(40).IsRequired();
            b.Property(x => x.ValoresJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.EspecialistaNombre).HasMaxLength(200);
            // Consecutivo publico desde la MISMA secuencia global que las HC, para que
            // las evoluciones/notas-documento impriman "HC-00xxxx" en vez del hex del GUID.
            b.Property(x => x.Consecutivo)
                .HasDefaultValueSql("nextval('hc_consecutivo_seq')")
                .ValueGeneratedOnAdd();
            b.HasIndex(x => x.Consecutivo).IsUnique();
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.FormDefinition).WithMany().HasForeignKey(x => x.FormDefinitionId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.Tipo, x.FechaApertura });
        });

        modelBuilder.Entity<NotaMedica>(b =>
        {
            b.Property(x => x.CodigoUnico).HasMaxLength(20);
            b.Property(x => x.Contenido).HasColumnType("text").IsRequired();
            b.Property(x => x.EspecialistaNombre).HasMaxLength(200);
            b.Property(x => x.FirmaDataUrl).HasColumnType("text");
            b.Property(x => x.FirmaPacienteDataUrl).HasColumnType("text");
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Paciente).WithMany().HasForeignKey(x => x.PacienteId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.FechaNota });
            b.HasIndex(x => new { x.TenantId, x.PacienteId, x.FechaNota });
            b.HasIndex(x => new { x.TenantId, x.Estado });
            b.HasIndex(x => new { x.TenantId, x.Criticidad });
        });

        modelBuilder.Entity<HcMarcaError>(b =>
        {
            b.Property(x => x.CodigoAsignacion).HasMaxLength(32).IsRequired();
            b.Property(x => x.PacienteNombre).HasMaxLength(200);
            b.Property(x => x.PacienteDoc).HasMaxLength(40);
            b.Property(x => x.Observacion).HasColumnType("text").IsRequired();
            b.Property(x => x.MarcadoPorNombre).HasMaxLength(200);
            b.Property(x => x.ReparadoPorNombre).HasMaxLength(200);
            b.Property(x => x.ObservacionReparacion).HasColumnType("text");
            b.HasIndex(x => new { x.TenantId, x.Estado });
            b.HasIndex(x => new { x.TenantId, x.AsignacionId });
            // Filtro de auditoria: por origen (manual vs auto) + estado.
            b.HasIndex(x => new { x.TenantId, x.Origen, x.Estado });
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId });
        });

        modelBuilder.Entity<NotaMedicaDocumento>(b =>
        {
            b.Property(x => x.NombreOriginal).HasMaxLength(255).IsRequired();
            b.Property(x => x.RutaArchivo).HasMaxLength(500).IsRequired();
            b.Property(x => x.TipoMime).HasMaxLength(120);
            b.Property(x => x.Categoria).HasMaxLength(80);
            b.Property(x => x.TipoTerapia).HasMaxLength(80);
            b.Property(x => x.Mes).HasMaxLength(20);
            b.Property(x => x.Anotaciones).HasColumnType("text");
            b.HasOne(x => x.NotaMedica).WithMany().HasForeignKey(x => x.NotaMedicaId)
                .OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.NotaMedicaId });
            // Indice por paciente para que el tab "Documentos" de Admision liste rapido.
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
            // Indice por historia clinica para la pestana "Documentos externos" del HC.
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId });
        });

        modelBuilder.Entity<HcMenuConfig>(b =>
        {
            b.Property(x => x.TipoServicio).HasMaxLength(40).IsRequired();
            b.Property(x => x.PestanaKey).HasMaxLength(80).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.TipoServicio, x.PestanaKey }).IsUnique();
        });

        modelBuilder.Entity<HcPestanaAlias>(b =>
        {
            b.Property(x => x.PestanaKey).HasMaxLength(80).IsRequired();
            b.Property(x => x.Alias).HasMaxLength(80);
            b.HasIndex(x => new { x.TenantId, x.PestanaKey }).IsUnique();
        });

        modelBuilder.Entity<AtencionColumnaConfig>(b =>
        {
            b.Property(x => x.ColumnaKey).HasMaxLength(60).IsRequired();
            b.Property(x => x.Alias).HasMaxLength(80);
            b.HasIndex(x => new { x.TenantId, x.ColumnaKey }).IsUnique();
        });

        // Capa 6 - Gestion de Turnos.
        modelBuilder.Entity<TurnoProgramacion>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(500);
            // jsonb en Postgres para permitir queries y validacion nativa.
            b.Property(x => x.GridDataJson).HasColumnType("jsonb").IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Anio, x.Mes });
            // Unicidad: no dos programaciones con mismo nombre para el mismo (tenant, anio, mes).
            // La sede salio de la unica porque ahora es N:N (una programacion puede aplicar a
            // varias sedes) y no podemos usarla como discriminador.
            b.HasIndex(x => new { x.TenantId, x.Anio, x.Mes, x.Nombre }).IsUnique();
            // Nav collection a la tabla puente.
            b.HasMany(x => x.Sucursales)
                .WithOne(x => x.TurnoProgramacion!)
                .HasForeignKey(x => x.TurnoProgramacionId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<TurnoProgramacionSucursal>(b =>
        {
            b.HasOne(x => x.Sucursal)
                .WithMany()
                .HasForeignKey(x => x.SucursalId)
                .OnDelete(DeleteBehavior.Restrict);
            // Id es la PK (heredada de BaseEntity). El par (TurnoProgramacionId,
            // SucursalId) va como indice unico para evitar duplicados en el N:N.
            b.HasIndex(x => new { x.TurnoProgramacionId, x.SucursalId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.SucursalId });
        });

        modelBuilder.Entity<TipoTurno>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(8).IsRequired();
            b.Property(x => x.Etiqueta).HasMaxLength(40).IsRequired();
            b.Property(x => x.HorasDefault).HasColumnType("numeric(4,1)");
            b.Property(x => x.ColorFondo).HasMaxLength(9).IsRequired();
            b.Property(x => x.ColorTexto).HasMaxLength(9).IsRequired();
            b.Property(x => x.ColorBorde).HasMaxLength(9).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Activo, x.Orden });
        });

        modelBuilder.Entity<PlantillaAgenda>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(300);
            b.HasIndex(x => new { x.TenantId, x.Nombre }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Activa });
            b.HasMany(x => x.Turnos)
                .WithOne(x => x.PlantillaAgenda!)
                .HasForeignKey(x => x.PlantillaAgendaId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PlantillaAgendaTurno>(b =>
        {
            b.Property(x => x.DiaSemana).HasMaxLength(12);
            b.HasIndex(x => new { x.TenantId, x.PlantillaAgendaId, x.DiaSemana });
        });

        modelBuilder.Entity<AgendaProfesionalTurno>(b =>
        {
            b.Property(x => x.DiaSemana).HasMaxLength(12);
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId, x.DiaSemana });
        });

        modelBuilder.Entity<DiaInactivoSede>(b =>
        {
            b.Property(x => x.Motivo).HasMaxLength(200);
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.Fecha }).IsUnique();
        });

        modelBuilder.Entity<NovedadProfesional>(b =>
        {
            b.Property(x => x.Nota).HasMaxLength(300);
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId, x.FechaDesde });
        });

        modelBuilder.Entity<ProfesionalServicio>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(60).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(300).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId, x.Codigo }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Codigo });
            b.HasOne(x => x.CatalogoServicioReferencia)
                .WithMany()
                .HasForeignKey(x => x.CatalogoServicioReferenciaId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<CatalogoTipoServicio>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.Property(x => x.TipoArchivoRips).HasMaxLength(2);
            // Limites de tiempo (opcionales): primera sesion en dias, siguientes en horas.
            b.Property(x => x.LimiteDiasPrimeraSesion);
            b.Property(x => x.LimiteHorasSesionesSiguientes);
            // Patron de cierre de HC por tipo (LIBRE/MISMO_DIA/HORAS_ATENCION/OPORTUNIDAD).
            b.Property(x => x.PatronCierre).HasMaxLength(30);
            b.Property(x => x.HorasLimiteCierre);
            // IMP-110: permitir descartar HC de este tipo (default true en la migracion).
            b.Property(x => x.PermiteDescartarHc);
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Activo, x.Orden });
        });

        modelBuilder.Entity<AutorizacionToken>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(6).IsRequired();
            b.Property(x => x.ConceptoNombre).HasMaxLength(200);
            b.Property(x => x.Observacion).HasColumnType("text").IsRequired();
            b.Property(x => x.ObservacionHtml).HasColumnType("text");
            b.Property(x => x.GeneradoPorNombre).HasMaxLength(200);
            b.Property(x => x.UsadoPorNombre).HasMaxLength(200);
            b.Property(x => x.MotivoUso).HasColumnType("text");
            b.Property(x => x.OperacionTipo).HasMaxLength(60);   // IMP-34 (8B-1)
            b.Property(x => x.Estado).HasConversion<int>();
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Estado });
        });

        modelBuilder.Entity<AutorizacionSolicitud>(b =>
        {
            b.Property(x => x.Detalle).HasColumnType("text");
            b.Property(x => x.ConceptoNombre).HasMaxLength(200);
            b.Property(x => x.Motivo).HasColumnType("text").IsRequired();
            b.Property(x => x.SolicitadoPorNombre).HasMaxLength(200);
            b.Property(x => x.ResueltoPorNombre).HasMaxLength(200);
            b.Property(x => x.Respuesta).HasColumnType("text");
            b.Property(x => x.RespuestaHtml).HasColumnType("text");
            b.Property(x => x.Estado).HasConversion<int>();
            b.Property(x => x.Tipo).HasConversion<int>();
            b.HasIndex(x => new { x.TenantId, x.Estado, x.CreatedAt });
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId });
        });

        modelBuilder.Entity<AutorizacionConcepto>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Nombre }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Activo, x.Orden });
        });

        modelBuilder.Entity<RevisionAgenteLog>(b =>
        {
            b.Property(x => x.AgenteCodigo).HasMaxLength(120).IsRequired();
            b.Property(x => x.Origen).HasMaxLength(20);
            b.Property(x => x.Proveedor).HasMaxLength(60);
            b.Property(x => x.Modelo).HasMaxLength(120);
            b.Property(x => x.Resultado).HasMaxLength(20);
            b.Property(x => x.Confianza).HasColumnType("numeric(4,3)");
            b.Property(x => x.Nota).HasColumnType("text");
            b.Property(x => x.HallazgosJson).HasColumnType("text");
            b.Property(x => x.SugerenciasJson).HasColumnType("text");
            b.Property(x => x.Error).HasColumnType("text");
            b.Property(x => x.SystemPrompt).HasColumnType("text");
            b.Property(x => x.ContextoEnviado).HasColumnType("text");
            b.Property(x => x.CamposLegiblesJson).HasColumnType("text");
            b.Property(x => x.ToolsJson).HasColumnType("text");
            b.Property(x => x.RespuestaCruda).HasColumnType("text");
            b.Property(x => x.FeedbackComentario).HasColumnType("text");
            b.HasIndex(x => new { x.TenantId, x.RevisionClinicaId });
            b.HasIndex(x => x.HistoriaClinicaId);
            b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        // IMP-147: hallazgos del auditor IA por campo (estadistica "Errores por campo").
        modelBuilder.Entity<RevisionHallazgoIa>(b =>
        {
            b.ToTable("revision_hallazgos_ia");
            b.Property(x => x.Origen).HasMaxLength(20);
            b.Property(x => x.Resultado).HasMaxLength(20);
            b.Property(x => x.Tipo).HasMaxLength(40).IsRequired();
            b.Property(x => x.CampoEtiqueta).HasMaxLength(300).IsRequired();
            b.Property(x => x.CampoNombre).HasMaxLength(200);
            b.Property(x => x.CampoCitado).HasMaxLength(300);
            b.Property(x => x.Texto).HasColumnType("text").IsRequired();
            b.HasIndex(x => x.RevisionAgenteLogId);
            b.HasIndex(x => new { x.TenantId, x.FormDefinitionId, x.CreatedAt });
            b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        // IMP-113: excepciones (profesional o servicio) al control de cierre por dias/horas.
        modelBuilder.Entity<ExcepcionCierreHc>(b =>
        {
            b.ToTable("excepciones_cierre_hc");
            b.Property(x => x.Cup).HasMaxLength(60);
            b.Property(x => x.ServicioNombre).HasMaxLength(300);
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.TipoServicio).WithMany().HasForeignKey(x => x.TipoServicioId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId }).IsUnique().HasFilter("profesional_id IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.TipoServicioId, x.Cup }).IsUnique().HasFilter("cup IS NOT NULL");
        });

        modelBuilder.Entity<TenantUserTipoCoordinado>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.TenantUserId, x.Codigo }).IsUnique();
            b.HasIndex(x => x.TenantUserId);
        });

        modelBuilder.Entity<FirmaPacienteRequest>(b =>
        {
            b.Property(x => x.Token).HasMaxLength(64).IsRequired();
            // 120 para alinear con pacientes.Telefono (misma fuente). El valor se guarda
            // "solo digitos", pero un telefono de paciente puede traer DOS numeros o texto
            // que, al quedar en digitos, supera 20 chars y rompia el guardado (22001).
            b.Property(x => x.Telefono).HasMaxLength(120).IsRequired();
            b.Property(x => x.NombreContacto).HasMaxLength(200);
            b.Property(x => x.ImageDataUrl).HasColumnType("text");
            // Token globalmente unico (no por tenant): es la clave de la URL publica
            // y por eso lo buscamos via IgnoreQueryFilters en la pagina anonima.
            b.HasIndex(x => x.Token).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.NotaMedicaId, x.Status });
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
            b.HasIndex(x => x.ContactoEmergenciaId);
        });

        modelBuilder.Entity<TipologiaArchivo>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.Property(x => x.Color).HasMaxLength(20).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Nombre }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Activo });
        });

        modelBuilder.Entity<TipologiaArchivoSubcategoria>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.HasOne(x => x.TipologiaArchivo).WithMany()
                .HasForeignKey(x => x.TipologiaArchivoId)
                .OnDelete(DeleteBehavior.Cascade);
            // Unica por (tenant, tipologia, nombre): no repetir subcategoria dentro de la misma tipologia.
            b.HasIndex(x => new { x.TenantId, x.TipologiaArchivoId, x.Nombre }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.TipologiaArchivoId, x.Activo });
        });

        // Secuencias globales para los consecutivos publicos (HC-000123 / AS-000045).
        // Globales (no por tenant): el numero es unico en toda la plataforma.
        modelBuilder.HasSequence<long>("hc_consecutivo_seq");
        modelBuilder.HasSequence<long>("asignacion_consecutivo_seq");
        // Consecutivo por SERVICIO (asignaciones.consecutivo). Distinta de la del lote.
        modelBuilder.HasSequence<long>("asignacion_item_consecutivo_seq");

        modelBuilder.Entity<HistoriaClinica>(b =>
        {
            b.Property(x => x.Consecutivo)
                .HasDefaultValueSql("nextval('hc_consecutivo_seq')")
                .ValueGeneratedOnAdd();
            b.HasIndex(x => x.Consecutivo).IsUnique();
            b.Property(x => x.ValoresJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.EspecialistaNombre).HasMaxLength(200);
            b.Property(x => x.MotivoInactivacion).HasMaxLength(500);
            b.Property(x => x.RipsViaIngresoCodigo).HasMaxLength(10);
            b.Property(x => x.RipsViaIngresoNombre).HasMaxLength(200);
            b.Property(x => x.RipsFinalidadCodigo).HasMaxLength(10);
            b.Property(x => x.RipsFinalidadNombre).HasMaxLength(200);
            b.Property(x => x.RipsCausaExternaCodigo).HasMaxLength(10);
            b.Property(x => x.RipsCausaExternaNombre).HasMaxLength(200);
            b.HasOne(x => x.Paciente).WithMany().HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.FormDefinition).WithMany().HasForeignKey(x => x.FormDefinitionId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.PacienteId, x.FechaApertura });
        });

        modelBuilder.Entity<Aseguradora>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Tipo).HasMaxLength(20).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.CodigoMovilidad).HasMaxLength(40);
            b.Property(x => x.Nit).HasMaxLength(30);
            b.Property(x => x.Regimen).HasMaxLength(40);
            b.Property(x => x.CodInt).HasMaxLength(20);
            b.Property(x => x.Descripcion).HasMaxLength(1000);
            b.Property(x => x.CorreoFacturacion).HasMaxLength(200);
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
        });

        modelBuilder.Entity<ContratoAseguradora>(b =>
        {
            b.Property(x => x.CodigoContrato).HasMaxLength(250).IsRequired();
            b.Property(x => x.Estado).HasMaxLength(20).IsRequired();
            b.Property(x => x.Cucon).HasMaxLength(256);
            b.Property(x => x.TipoContrato).HasConversion<string?>().HasMaxLength(20);
            b.HasOne(x => x.Aseguradora).WithMany().HasForeignKey(x => x.AseguradoraId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.AseguradoraId });
            b.HasIndex(x => new { x.TenantId, x.CodigoContrato });
        });

        // Relacion N:M paciente<->contratos (reemplaza slots fijos Contrato1/2/3Id).
        // Un paciente puede tener N contratos; cada uno puede ser de aseguradora distinta.
        // Unique (paciente_id, contrato_aseguradora_id) evita duplicar el mismo contrato.
        // El orden preserva el orden manual del admin y sirve para default en /asignacion.
        modelBuilder.Entity<PacienteContrato>(b =>
        {
            b.ToTable("paciente_contratos");
            b.HasOne(x => x.Paciente).WithMany().HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.ContratoAseguradora).WithMany().HasForeignKey(x => x.ContratoAseguradoraId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.PacienteId, x.ContratoAseguradoraId }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.PacienteId, x.Orden });
        });

        // CS-1: sedes por contrato (N:M informativo). Unique por (tenant, contrato, sucursal)
        // evita duplicados. CASCADE si se borra el contrato o la sucursal.
        modelBuilder.Entity<ContratoSucursal>(b =>
        {
            b.ToTable("contrato_sucursales");
            b.HasOne(x => x.ContratoAseguradora).WithMany().HasForeignKey(x => x.ContratoAseguradoraId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.ContratoAseguradoraId, x.SucursalId }).IsUnique();
        });

        // Cuenta medica: singleton por aseguradora + N items ordenados.
        modelBuilder.Entity<AseguradoraCuentaMedicaConfig>(b =>
        {
            b.ToTable("aseguradora_cuenta_medica_configs");
            b.Property(x => x.PortadaLogoUrl).HasMaxLength(500);
            b.Property(x => x.PortadaTitulo).HasMaxLength(200);
            b.Property(x => x.PortadaSubtitulo).HasMaxLength(300);
            b.Property(x => x.PortadaTextoLegal).HasMaxLength(2000);
            b.Property(x => x.PatronNombreDefault).HasMaxLength(200);
            b.HasIndex(x => new { x.TenantId, x.AseguradoraId }).IsUnique();
        });

        modelBuilder.Entity<AseguradoraInformeItem>(b =>
        {
            b.ToTable("aseguradora_informe_items");
            b.Property(x => x.Alias).HasMaxLength(20).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(300);
            b.Property(x => x.Seccion).HasMaxLength(80);
            b.Property(x => x.PatronNombre).HasMaxLength(200);
            b.Property(x => x.Origen).HasConversion<int>();
            b.HasIndex(x => new { x.TenantId, x.ConfigId, x.Orden });
        });

        // Contenidos de cada archivo/tipologia (N por item). Cascade al borrar el item.
        modelBuilder.Entity<AseguradoraInformeContenido>(b =>
        {
            b.ToTable("aseguradora_informe_contenidos");
            b.Property(x => x.Origen).HasConversion<int>();
            b.Property(x => x.FormularioTipo).HasMaxLength(60);
            b.HasOne(x => x.Item).WithMany(x => x.Contenidos)
                .HasForeignKey(x => x.ItemId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.ItemId, x.Orden });
        });

        modelBuilder.Entity<TipoProfesional>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Nombre }).IsUnique();
        });

        modelBuilder.Entity<SubCategoriaProfesional>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Nombre }).IsUnique();
        });

        modelBuilder.Entity<Profesional>(b =>
        {
            b.Property(x => x.NumeroDocumento).HasMaxLength(30).IsRequired();
            b.Property(x => x.TipoDocumento).HasMaxLength(10).IsRequired();
            b.Property(x => x.PrimerNombre).HasMaxLength(80);
            b.Property(x => x.SegundoNombre).HasMaxLength(80);
            b.Property(x => x.PrimerApellido).HasMaxLength(80);
            b.Property(x => x.SegundoApellido).HasMaxLength(80);
            b.Property(x => x.NombreCompleto).HasMaxLength(250).IsRequired();
            b.Property(x => x.RegistroMedico).HasMaxLength(60);
            b.Property(x => x.Ciudad).HasMaxLength(120);
            b.Property(x => x.Celular).HasMaxLength(40);
            b.Property(x => x.FirmaUrl).HasColumnType("text");
            b.HasOne(x => x.TipoProfesional).WithMany().HasForeignKey(x => x.TipoProfesionalId).OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.NumeroDocumento }).IsUnique();
        });

        modelBuilder.Entity<ProfesionalSubCategoria>(b =>
        {
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.SubCategoria).WithMany().HasForeignKey(x => x.SubCategoriaId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId });
        });

        modelBuilder.Entity<ProfesionalAgencia>(b =>
        {
            b.Property(x => x.Agencia).HasMaxLength(120).IsRequired();
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId });
        });

        modelBuilder.Entity<ServicioContrato>(b =>
        {
            b.Property(x => x.Sede).HasMaxLength(200);
            b.Property(x => x.Historia).HasMaxLength(40);
            b.Property(x => x.CodigoServicio).HasMaxLength(40);
            b.Property(x => x.CodigoInterno).HasMaxLength(40);
            b.Property(x => x.Descripcion).HasMaxLength(300);
            b.Property(x => x.Tarifa).HasPrecision(14, 2);
            b.Property(x => x.Modulo).HasMaxLength(80);
            b.Property(x => x.Especialidad).HasMaxLength(80);
            b.Property(x => x.Modalidad).HasMaxLength(80);
            b.Property(x => x.Clasificacion).HasMaxLength(80);
            b.Property(x => x.Observaciones).HasMaxLength(1000);
            // Codigos RIPS Res 2275 — string directo (spec Facturacion §5.10).
            b.Property(x => x.Finalidad).HasMaxLength(10);
            b.Property(x => x.CausaExterna).HasMaxLength(10);
            b.Property(x => x.ModalidadAtencion).HasMaxLength(10);
            b.Property(x => x.ViaIngreso).HasMaxLength(10);
            b.Property(x => x.GrupoServicios).HasMaxLength(10);
            b.Property(x => x.Servicios).HasMaxLength(10);
            b.Property(x => x.CodOtroServicio).HasMaxLength(10);
            b.Property(x => x.TipoArchivoRips).HasMaxLength(4);
            b.Property(x => x.ValorTotal).HasPrecision(14, 2);
            // Campos comerciales de facturacion (bulk-editables).
            b.Property(x => x.ModalidadFacturacion).HasMaxLength(80);
            b.Property(x => x.GrupoServicioFacturacion).HasMaxLength(120);
            b.Property(x => x.ServicioFacturacion).HasMaxLength(200);
            b.HasOne(x => x.Contrato).WithMany().HasForeignKey(x => x.ContratoId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Paquete).WithMany().HasForeignKey(x => x.PaqueteId).OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.ContratoId });
            b.HasIndex(x => new { x.TenantId, x.PaqueteId });
        });

        modelBuilder.Entity<ServicioBulkUpdate>(b =>
        {
            b.ToTable("servicio_bulk_updates");
            b.Property(x => x.OperadorBusqueda).HasMaxLength(20).IsRequired();
            b.Property(x => x.TextoBusqueda).HasMaxLength(300).IsRequired();
            b.Property(x => x.NuevaModalidadFacturacion).HasMaxLength(80);
            b.Property(x => x.NuevoGrupoServicioFacturacion).HasMaxLength(120);
            b.Property(x => x.NuevoServicioFacturacion).HasMaxLength(200);
            b.Property(x => x.Motivo).HasMaxLength(500).IsRequired();
            b.Property(x => x.Estado).HasMaxLength(20).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.CreatedAt });
        });

        modelBuilder.Entity<ServicioBulkUpdateItem>(b =>
        {
            b.ToTable("servicio_bulk_update_items");
            b.Property(x => x.ModalidadFacturacionAntes).HasMaxLength(80);
            b.Property(x => x.GrupoServicioFacturacionAntes).HasMaxLength(120);
            b.Property(x => x.ServicioFacturacionAntes).HasMaxLength(200);
            b.HasOne(x => x.BulkUpdate).WithMany(x => x.Items).HasForeignKey(x => x.BulkUpdateId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.BulkUpdateId });
            b.HasIndex(x => new { x.TenantId, x.ServicioContratoId });
        });

        modelBuilder.Entity<Paquete>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(500).IsRequired();
            b.Property(x => x.Precio).HasPrecision(14, 2);
            b.Property(x => x.Observacion).HasMaxLength(500);
            // FK opcional al PaqueteServicio representativo para facturacion (spec §5.9).
            b.HasOne(x => x.CupsRepresentativoServicio)
                .WithMany()
                .HasForeignKey(x => x.CupsRepresentativoServicioId)
                .OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
        });

        modelBuilder.Entity<PaqueteServicio>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(60).IsRequired();
            b.HasOne(x => x.Paquete)
                .WithMany(p => p.Servicios)
                .HasForeignKey(x => x.PaqueteId)
                .OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.CatalogoServicioReferencia)
                .WithMany()
                .HasForeignKey(x => x.CatalogoServicioReferenciaId)
                .OnDelete(DeleteBehavior.SetNull);
            // Un codigo no puede repetirse dentro de un paquete (para subir cantidad, se
            // edita la fila existente en vez de agregar duplicados).
            b.HasIndex(x => new { x.TenantId, x.PaqueteId, x.Codigo }).IsUnique();
        });

        modelBuilder.Entity<CuotaCopago>(b =>
        {
            b.Property(x => x.Tipo).HasMaxLength(20).IsRequired();
            b.Property(x => x.Categoria).HasMaxLength(80).IsRequired();
            b.Property(x => x.ValorSugerido).HasPrecision(14, 2);
            b.Property(x => x.Descripcion).HasMaxLength(500);
            b.HasIndex(x => new { x.TenantId, x.Tipo, x.Categoria }).IsUnique();
        });

        modelBuilder.Entity<Rol>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(400);
            b.HasIndex(x => new { x.TenantId, x.Nombre }).IsUnique();
        });

        modelBuilder.Entity<RolPermiso>(b =>
        {
            b.Property(x => x.Modulo).HasMaxLength(60).IsRequired();
            b.HasOne(x => x.Rol).WithMany().HasForeignKey(x => x.RolId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.RolId, x.Modulo }).IsUnique();
        });

        modelBuilder.Entity<Sucursal>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Direccion).HasMaxLength(300);
            b.Property(x => x.Ciudad).HasMaxLength(120);
            b.Property(x => x.Nit).HasMaxLength(30);
            b.Property(x => x.Telefono).HasMaxLength(40);
            b.Property(x => x.Email).HasMaxLength(200);
            b.Property(x => x.CodigoHabilitacion).HasMaxLength(20);
            b.Property(x => x.CodigoAceptacion).HasMaxLength(120);
            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique();
        });

        modelBuilder.Entity<Paciente>(b =>
        {
            // Identificacion
            b.Property(x => x.NumeroDocumento).HasMaxLength(30).IsRequired();
            b.Property(x => x.TipoDocumento).HasMaxLength(10).IsRequired();
            b.Property(x => x.PrimerNombre).HasMaxLength(80);
            b.Property(x => x.SegundoNombre).HasMaxLength(80);
            b.Property(x => x.PrimerApellido).HasMaxLength(80);
            b.Property(x => x.SegundoApellido).HasMaxLength(80);
            b.Property(x => x.NombreCompleto).HasMaxLength(250).IsRequired();
            // Admin PAD
            b.Property(x => x.CodigoAceptacion).HasMaxLength(120);
            // Clasificaciones (texto libre por ahora)
            b.Property(x => x.Incapacidad).HasMaxLength(60);
            b.Property(x => x.GrupoRh).HasMaxLength(10);
            b.Property(x => x.Estado).HasMaxLength(120);
            b.Property(x => x.EstratoSocial).HasMaxLength(20);
            b.Property(x => x.Sexo).HasMaxLength(20);
            b.Property(x => x.EstadoCivil).HasMaxLength(120);
            b.Property(x => x.Zona).HasMaxLength(120);
            b.Property(x => x.Ocupacion).HasMaxLength(120);
            b.Property(x => x.Regimen).HasMaxLength(120);
            b.Property(x => x.Tutela).HasMaxLength(120);
            // Diagnostico
            b.Property(x => x.DiagnosticoPrincipal).HasMaxLength(500);
            b.Property(x => x.Cie10Codigo).HasMaxLength(30);
            // Campos dinamicos (gestor de campos del tenant): jsonb plano campoKey->valor.
            b.Property(x => x.CamposDinamicosJson).HasColumnType("jsonb");
            // Barthel denormalizado (desde la escala PP-FO-46): snapshot jsonb + columnas clave.
            b.Property(x => x.BarthelClasificacion).HasMaxLength(120);
            b.Property(x => x.BarthelDatosJson).HasColumnType("jsonb");
            // Fallecimiento / mortalidad (pestana Mortalidad de la ficha).
            b.Property(x => x.FallecimientoReportadoPor).HasMaxLength(200);
            b.Property(x => x.CertificadoVisal).HasMaxLength(10);
            b.Property(x => x.MotivoFallecimiento).HasColumnType("text");
            // Geografia
            b.Property(x => x.Direccion).HasMaxLength(300);
            b.Property(x => x.DireccionDetalle).HasMaxLength(500);
            b.Property(x => x.Barrio).HasMaxLength(120);
            b.Property(x => x.Ciudad).HasMaxLength(120);
            // Contacto
            b.Property(x => x.CodigoPaisTelefono).HasMaxLength(5);
            b.Property(x => x.Telefono).HasMaxLength(120);
            b.Property(x => x.Email).HasMaxLength(160);
            // Emergencia (legacy: primer contacto duplicado en columnas planas)
            b.Property(x => x.ContactoEmergencia).HasMaxLength(200);
            b.Property(x => x.Parentesco).HasMaxLength(80);
            b.Property(x => x.TelefonoEmergencia).HasMaxLength(120);
            // FKs concretas (las catalogo se haran luego)
            b.HasOne(x => x.Aseguradora).WithMany().HasForeignKey(x => x.AseguradoraId).OnDelete(DeleteBehavior.SetNull);
            b.HasOne(x => x.SedeAtencion).WithMany().HasForeignKey(x => x.SedeAtencionId).OnDelete(DeleteBehavior.SetNull);
            b.HasMany(x => x.ContactosEmergencia).WithOne(x => x.Paciente!)
                .HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.NumeroDocumento }).IsUnique();
            // Estado de admision del paciente. Default "Abierto" para pacientes existentes.
            b.Property(x => x.EstadoAdmision).HasMaxLength(20).HasDefaultValue("Abierto").IsRequired();
            b.HasIndex(x => new { x.TenantId, x.EstadoAdmision });
            // Paciente de prueba: default false para pacientes existentes.
            b.Property(x => x.EsPrueba).HasDefaultValue(false);
            b.HasIndex(x => new { x.TenantId, x.EsPrueba });
        });

        modelBuilder.Entity<PacienteContactoEmergencia>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Parentesco).HasMaxLength(80);
            b.Property(x => x.CodigoPais).HasMaxLength(5).IsRequired();
            b.Property(x => x.Telefono).HasMaxLength(40);
            // Firma como data URL (image/png base64) — puede pesar decenas de
            // KB, asi que usamos text sin cota para tolerar canvases grandes.
            b.Property(x => x.FirmaUrl).HasColumnType("text");
            b.HasIndex(x => x.PacienteId);
        });

        modelBuilder.Entity<TenantUser>(b =>
        {
            b.HasOne(x => x.Rol).WithMany().HasForeignKey(x => x.RolId).OnDelete(DeleteBehavior.SetNull);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.SetNull);
            b.HasMany(x => x.Sucursales).WithOne(x => x.TenantUser!).HasForeignKey(x => x.TenantUserId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => x.ProfesionalId).IsUnique().HasFilter("profesional_id IS NOT NULL");
        });

        modelBuilder.Entity<TenantUserSucursal>(b =>
        {
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantUserId, x.SucursalId }).IsUnique();
        });

        modelBuilder.Entity<CatalogoPaciente>(b =>
        {
            b.Property(x => x.Tipo).HasMaxLength(60).IsRequired();
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(500);
            // Unico por tenant + tipo + codigo: cada catalogo tiene su propio espacio de codigos.
            b.HasIndex(x => new { x.TenantId, x.Tipo, x.Codigo }).IsUnique();
        });

        modelBuilder.Entity<AsignacionLote>(b =>
        {
            b.Property(x => x.Consecutivo)
                .HasDefaultValueSql("nextval('asignacion_consecutivo_seq')")
                .ValueGeneratedOnAdd();
            b.HasIndex(x => x.Consecutivo).IsUnique();
            b.Property(x => x.Sucursal).HasMaxLength(40).IsRequired();
            // 250 para igualar la columna fuente contratos_aseguradora.codigo_contrato
            // (varchar(250)): hay contratos cuyo codigo es un hash de 64 chars (p.ej.
            // temporales autogenerados) que desbordaban este varchar(60) al asignar
            // (Postgres 22001 value too long for character varying(60)).
            b.Property(x => x.ContratoCodigo).HasMaxLength(250).IsRequired();
            b.HasOne(x => x.Paciente).WithMany().HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Restrict);
            b.HasMany(x => x.Items).WithOne(x => x.Lote!).HasForeignKey(x => x.LoteId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
        });

        modelBuilder.Entity<CierrePeriodo>(b =>
        {
            b.Property(x => x.PacienteNombre).HasMaxLength(300);
            b.HasIndex(x => new { x.TenantId, x.Anio, x.Mes });
            b.HasIndex(x => new { x.TenantId, x.Anio, x.Mes, x.PacienteId });
            b.HasMany(x => x.Detalles).WithOne(d => d.CierrePeriodo!)
                .HasForeignKey(d => d.CierrePeriodoId).OnDelete(DeleteBehavior.Cascade);
        });
        modelBuilder.Entity<CierrePeriodoDetalle>(b =>
        {
            b.Property(x => x.PacienteNombre).HasMaxLength(300);
            b.Property(x => x.PacienteDocumento).HasMaxLength(40);
            b.Property(x => x.ServicioNombre).HasMaxLength(300);
            b.Property(x => x.CodigoServicio).HasMaxLength(60);
            b.HasIndex(x => x.CierrePeriodoId);
        });
        modelBuilder.Entity<AsignacionTurno>(b =>
        {
            b.HasIndex(x => x.CierrePeriodoId);
        });

        modelBuilder.Entity<AsignacionAutorizacionDato>(b =>
        {
            b.HasIndex(x => x.AsignacionId).IsUnique();
            b.Property(x => x.Nombre).HasMaxLength(300);
            b.Property(x => x.TipoDocumento).HasMaxLength(20);
            b.Property(x => x.Documento).HasMaxLength(40);
            b.Property(x => x.NumeroAutorizacion).HasMaxLength(60);
            b.Property(x => x.TelefonosCsv).HasMaxLength(300);
            b.Property(x => x.Correo).HasMaxLength(200);
            b.Property(x => x.Direccion).HasMaxLength(300);
            b.HasIndex(x => x.TenantId);
        });

        modelBuilder.Entity<Asignacion>(b =>
        {
            // Consecutivo publico UNICO por servicio (AS-000045). Secuencia global propia,
            // asignado por la BD en cualquier insercion. Reemplaza al consecutivo del lote
            // como fuente del numero visible. Ver Asignacion.Consecutivo.
            b.Property(x => x.Consecutivo)
                .HasDefaultValueSql("nextval('asignacion_item_consecutivo_seq')")
                .ValueGeneratedOnAdd();
            b.HasIndex(x => x.Consecutivo).IsUnique();
            b.Property(x => x.Sucursal).HasMaxLength(40).IsRequired();
            b.Property(x => x.ServicioId).HasMaxLength(60).IsRequired();
            // Sin cap de longitud: las descripciones CUPS de servicios pueden ser
            // largas (incluyen listas de insumos y exclusiones, p.ej. "TERAPIA
            // ENTEROSTOMAL DOMICILIARIA ... Incluye: ..." > 200 chars). Antes era
            // varchar(200) y desbordaba al asignar (Postgres 22001 value too long).
            b.Property(x => x.NombreServicio).HasColumnType("text").IsRequired();
            b.Property(x => x.CodigoRips).HasMaxLength(40);
            b.Property(x => x.TipoServicio).HasMaxLength(40).IsRequired();
            b.Property(x => x.Modulo).HasMaxLength(40);
            // 250 para igualar la columna fuente contratos_aseguradora.codigo_contrato
            // (varchar(250)): hay contratos cuyo codigo es un hash de 64 chars (p.ej.
            // temporales autogenerados) que desbordaban este varchar(60) al asignar
            // (Postgres 22001 value too long for character varying(60)).
            b.Property(x => x.ContratoCodigo).HasMaxLength(250).IsRequired();
            b.Property(x => x.CodigoAutorizacion).HasMaxLength(60);
            b.Property(x => x.NumeroSiniestro).HasMaxLength(60);
            b.Property(x => x.FormatoHistoria).HasMaxLength(60);
            b.Property(x => x.PdfAutorizacionUrl).HasMaxLength(500);
            b.Property(x => x.PdfAutorizacionHash).HasMaxLength(64);
            b.Property(x => x.TipoPago).HasMaxLength(20);
            b.Property(x => x.CategoriaCopago).HasMaxLength(80);
            b.Property(x => x.ValorPagoSugerido).HasPrecision(14, 2);
            b.Property(x => x.ValorPagoReal).HasPrecision(14, 2);
            b.Property(x => x.Estado).HasMaxLength(30).IsRequired();
            b.Property(x => x.PaqueteCodigo).HasMaxLength(40);
            b.Property(x => x.PaqueteValorPactado).HasPrecision(14, 2);
            b.Property(x => x.EsAdicionalPaquete).HasDefaultValue(false);
            // RIPS Via de ingreso (Res. 202/2021). Nullable en BD por backfill;
            // el servicio la exige not-null en operaciones nuevas.
            b.Property(x => x.RipsViaIngresoCodigo).HasMaxLength(10);
            b.Property(x => x.RipsViaIngresoNombre).HasMaxLength(200);
            b.Property(x => x.AutorizacionPendiente).HasDefaultValue(false);
            b.HasOne(x => x.Paciente).WithMany().HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Restrict);
            b.HasCheckConstraint("ck_asignaciones_cantidad", "cantidad > 0");
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
            b.HasIndex(x => new { x.TenantId, x.Estado, x.MesVigencia, x.AnioServicio });
            b.HasIndex(x => x.LoteId);
            b.HasIndex(x => x.PaqueteInstanciaId);
            b.HasIndex(x => new { x.TenantId, x.AutorizacionPendiente });
            // Busqueda del control anti-duplicados: por hash del PDF dentro del tenant.
            b.HasIndex(x => new { x.TenantId, x.PdfAutorizacionHash });
        });

        // Motor de alertas: reglas configurables + outbox de envios (idempotencia).
        modelBuilder.Entity<AlertaRegla>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.Property(x => x.FiltroModulo).HasMaxLength(400);
            b.Property(x => x.DiasDelMes).HasMaxLength(60);
            b.Property(x => x.Asunto).HasMaxLength(200);
            b.Property(x => x.Cuerpo).HasMaxLength(4000);
            b.Property(x => x.HsmTemplateId).HasMaxLength(80);
            b.Property(x => x.HsmTemplateName).HasMaxLength(160);
            b.Property(x => x.HsmParametrosJson).HasMaxLength(2000);
            b.HasIndex(x => new { x.TenantId, x.Activa });
        });

        modelBuilder.Entity<AlertaEnvio>(b =>
        {
            b.Property(x => x.Periodo).HasMaxLength(16).IsRequired();
            b.Property(x => x.Contacto).HasMaxLength(200);
            b.Property(x => x.Error).HasMaxLength(1000);
            b.Property(x => x.ExternalId).HasMaxLength(120);
            b.HasIndex(x => new { x.TenantId, x.ReglaId, x.AsignacionId, x.Periodo }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId, x.Periodo });
        });

        // Bitacora de apertura del enlace del informe de terapias (control de lectura).
        modelBuilder.Entity<InformeAcceso>(b =>
        {
            b.Property(x => x.TokenTipo).HasMaxLength(8).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId, x.AccedidoEn });
        });

        // Llamadas de voz IA (Retell/Telnyx) lanzadas desde Seguimiento.
        modelBuilder.Entity<LlamadaVoz>(b =>
        {
            b.Property(x => x.CallId).HasMaxLength(80);
            b.Property(x => x.FromNumber).HasMaxLength(20).IsRequired();
            b.Property(x => x.ToNumber).HasMaxLength(20).IsRequired();
            b.Property(x => x.AgentId).HasMaxLength(80);
            b.Property(x => x.CostoUsd).HasPrecision(12, 4);
            b.Property(x => x.Error).HasMaxLength(1000);
            b.Property(x => x.AudioArchivoUrl).HasMaxLength(400);
            b.HasIndex(x => x.CallId);
            b.HasIndex(x => new { x.TenantId, x.SeguimientoEncuestaId });
        });

        modelBuilder.Entity<TenantRetellConfig>(b =>
        {
            b.Property(x => x.ApiKeyEncrypted).HasMaxLength(1000);
            b.Property(x => x.AgentId).HasMaxLength(80);
            b.Property(x => x.FromNumber).HasMaxLength(20);
            b.Property(x => x.WebhookToken).HasMaxLength(64);
            b.Property(x => x.TelnyxSipUsername).HasMaxLength(80);
            b.HasIndex(x => x.TenantId).IsUnique();
            b.HasIndex(x => x.WebhookToken);
        });

        modelBuilder.Entity<AsignacionTurnoSesion>(b =>
        {
            // Indice para el filtro Pendiente/Completado de la parrilla /atencion:
            // sirve tanto a la lista tenant-scope como al chequeo "todas las sesiones
            // 1..N-1 estan Completadas" del validador de orden secuencial.
            b.HasIndex(x => new { x.TenantId, x.AsignacionTurnoId, x.Completado });
            // Una sola fila por (turno, numero de sesion). Sin esto, dos aperturas de HC casi
            // simultaneas (doble clic / carrera Blazor) creaban la sesion dos veces y /atencion
            // reventaba con "same key has already been added" (incidente 2026-11-30).
            b.HasIndex(x => new { x.AsignacionTurnoId, x.SessionNo })
                .IsUnique()
                .HasDatabaseName("ux_asignacion_turno_sesiones_turno_no");
        });

        modelBuilder.Entity<AsignacionTurnoSesionHc>(b =>
        {
            // Refuerzo 5: sesion_id en RESTRICT (antes CASCADE). Borrar una sesion que aun
            // tiene una HC ligada queda PROHIBIDO a nivel BD -> imposible orfanar una HC en
            // silencio. Todo borrado de sesion/turno debe limpiar el pivote explicito antes
            // (ver ArtefactosClinicosCleanup + BorrarTurnosConCascadaAsync). La FK hacia la
            // HC se queda en CASCADE: borrar una HC si debe arrastrar su pivote.
            b.HasOne(x => x.Sesion).WithMany().HasForeignKey(x => x.SesionId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId).OnDelete(DeleteBehavior.Cascade);
            // Una fila por (sesion, HC): evita duplicados si el HC service se
            // dispara dos veces por race (Blazor circuit + auto-save concurrente).
            b.HasIndex(x => new { x.SesionId, x.HistoriaClinicaId }).IsUnique();
            b.HasIndex(x => x.HistoriaClinicaId);
        });

        modelBuilder.Entity<Cie11Config>(b =>
        {
            b.Property(x => x.TokenUrl).HasMaxLength(300);
            b.Property(x => x.ClientId).HasMaxLength(200);
            b.Property(x => x.ClientSecret).HasMaxLength(400);
            b.Property(x => x.SearchUrl).HasMaxLength(300);
            b.Property(x => x.MmsUrlBase).HasMaxLength(300);
            // Una sola fila de config por tenant.
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        modelBuilder.Entity<Pais>(b =>
        {
            b.Property(x => x.Codigo).HasMaxLength(10).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.HasIndex(x => x.Codigo).IsUnique();
        });

        modelBuilder.Entity<Departamento>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.HasOne(x => x.Pais).WithMany().HasForeignKey(x => x.PaisId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.PaisId, x.Nombre }).IsUnique();
            b.HasIndex(x => new { x.PaisId, x.ExternalId });
        });

        modelBuilder.Entity<Municipio>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(150).IsRequired();
            b.HasOne(x => x.Departamento).WithMany().HasForeignKey(x => x.DepartamentoId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.DepartamentoId, x.Nombre }).IsUnique();
        });

        modelBuilder.Entity<InteroperabilidadConfig>(b =>
        {
            b.Property(x => x.EndpointSandbox).HasMaxLength(500);
            b.Property(x => x.EndpointProduccion).HasMaxLength(500);
            b.Property(x => x.AzureTenantId).HasMaxLength(80);
            b.Property(x => x.Scope).HasMaxLength(400);
            // Secretos cifrados con Data Protection: el ciphertext crece ~3-4x, dejamos margen.
            b.Property(x => x.ApimSubskeySandboxCifrada).HasColumnType("text");
            b.Property(x => x.ApimSubskeyProduccionCifrada).HasColumnType("text");
            // Paths de operaciones FHIR custom del API IHCE.
            b.Property(x => x.PathEnvioRda).HasMaxLength(200).IsRequired();
            b.Property(x => x.PathEnvioRdaConsulta).HasMaxLength(200).IsRequired();
            b.Property(x => x.PathConsultarPaciente).HasMaxLength(200).IsRequired();
            b.Property(x => x.PathConsultarProfesional).HasMaxLength(200).IsRequired();
            // Una sola fila de configuracion por tenant.
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        modelBuilder.Entity<InteroperabilidadCredencialSede>(b =>
        {
            b.Property(x => x.CodigoHabilitacion).HasMaxLength(20);
            b.Property(x => x.NombreLlave).HasMaxLength(200);
            b.Property(x => x.ClientId).HasMaxLength(80);
            b.Property(x => x.ClientSecretCifrado).HasColumnType("text");
            b.Property(x => x.NumeroSede).HasDefaultValue(1);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId)
                .OnDelete(DeleteBehavior.Cascade);
            // Una credencial por sucursal x ambiente.
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.Ambiente }).IsUnique();
        });

        modelBuilder.Entity<RdaEvento>(b =>
        {
            // El Bundle FHIR completo como texto. Postgres jsonb seria mas rico pero
            // FHIR exige orden estable de propiedades y jsonb no lo respeta — text mantiene
            // el JSON canonico identico al hash calculado.
            b.Property(x => x.BundleJson).HasColumnType("text").IsRequired();
            // SHA-256 hex (64 chars). Limitamos para que el indice unico sea barato.
            b.Property(x => x.BundleHash).HasMaxLength(64).IsRequired();
            b.Property(x => x.ReferenciaMinsalud).HasMaxLength(120);
            b.Property(x => x.ErroresJson).HasColumnType("jsonb");
            // Cuerpo crudo de la respuesta IHCE (aceptado o rechazado). text, NO jsonb:
            // MinSalud puede responder cuerpo vacio o no-JSON en aceptados y jsonb lo rechazaria.
            b.Property(x => x.RespuestaMinsalud).HasColumnType("text");

            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Paciente).WithMany().HasForeignKey(x => x.PacienteId)
                .OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId)
                .OnDelete(DeleteBehavior.SetNull);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId)
                .OnDelete(DeleteBehavior.Restrict);

            // Encontrar rapido el RDA activo de una HC.
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.Estado });
            // Idempotencia: el mismo contenido no se procesa dos veces.
            b.HasIndex(x => new { x.TenantId, x.BundleHash }).IsUnique();
            // Feed de la lista en /interoperabilidad/rda (Ola 4): ultimos eventos por estado.
            b.HasIndex(x => new { x.TenantId, x.Estado, x.FechaGeneracion });
        });

        // Traza de intentos de envio (manual + automatico) de un RDA.
        modelBuilder.Entity<RdaEventoIntento>(b =>
        {
            b.Property(x => x.Mensaje).HasMaxLength(2000);
            b.HasIndex(x => new { x.TenantId, x.RdaEventoId, x.Fecha });
        });

        modelBuilder.Entity<FacturacionSnapshot>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.MotivoArchivado).HasMaxLength(1000);
            b.Property(x => x.ErrorMensaje).HasMaxLength(4000);
            b.Property(x => x.VersionApp).HasMaxLength(20);
            // Filtros del snapshot como jsonb — permite index gin/consultas futuras y
            // el motor no necesita saber la forma concreta por tipo.
            b.Property(x => x.FiltrosJson).HasColumnType("jsonb").IsRequired();

            // Listado principal en /facturacion-clinica/snapshots: tab Vigentes/Archivados
            // ordenado por CreatedAt DESC.
            b.HasIndex(x => new { x.TenantId, x.Estado, x.CreatedAt });
            // Filtro por Tipo en la misma pagina.
            b.HasIndex(x => new { x.TenantId, x.Tipo, x.Estado });
            // Filtro por aseguradora — snapshots multi-EPS generan uno por EPS y la
            // UI necesita agrupar/filtrar sin parsear FiltrosJson.
            b.HasIndex(x => new { x.TenantId, x.AseguradoraId, x.Estado });
            b.HasOne(x => x.Aseguradora)
                .WithMany()
                .HasForeignKey(x => x.AseguradoraId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<FacturacionSnapshotFila>(b =>
        {
            // El corazon del motor: cada fila del snapshot se persiste con su carga
            // como jsonb. Consultas de la UI hacen LIMIT/OFFSET y opcionalmente
            // WHERE DatosJson::text ILIKE '%buscar%' — barato para N por debajo de
            // 100k filas por snapshot.
            b.Property(x => x.DatosJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.Observacion).HasColumnType("text");

            b.HasOne(x => x.Snapshot).WithMany(x => x.Filas)
                .HasForeignKey(x => x.SnapshotId)
                .OnDelete(DeleteBehavior.Cascade);

            // Orden natural + paginacion server-side. Unico por snapshot para que
            // el builder pueda re-emitir la misma numeracion si retry.
            b.HasIndex(x => new { x.SnapshotId, x.NumeroFila }).IsUnique();
        });

        modelBuilder.Entity<FacturacionSnapshotColumnaConfig>(b =>
        {
            b.Property(x => x.ColumnaOriginal).HasMaxLength(200).IsRequired();
            b.Property(x => x.Alias).HasMaxLength(200);
            b.Property(x => x.Descripcion).HasMaxLength(2000);
            b.Property(x => x.RutaOrigen).HasMaxLength(500);

            // Un solo override por (tenant, tipo, columna). Si el tenant guarda
            // dos veces la misma columna, upsert.
            b.HasIndex(x => new { x.TenantId, x.Tipo, x.ColumnaOriginal }).IsUnique();
        });

        modelBuilder.Entity<FacturacionSnapshotFilaCambio>(b =>
        {
            b.Property(x => x.ColumnaOriginal).HasMaxLength(200).IsRequired();
            b.Property(x => x.ValorAntes).HasMaxLength(4000);
            b.Property(x => x.ValorDespues).HasMaxLength(4000);
            b.Property(x => x.Motivo).HasMaxLength(1000);

            b.HasOne(x => x.Snapshot).WithMany()
                .HasForeignKey(x => x.SnapshotId).OnDelete(DeleteBehavior.Cascade);

            // Panel de auditoria: listar cambios por snapshot ordenados por fecha.
            b.HasIndex(x => new { x.SnapshotId, x.CreatedAt });
            // Reporte "quien tocó qué fila" — util cuando la EPS reclama por una fila.
            b.HasIndex(x => new { x.SnapshotId, x.FilaId, x.CreatedAt });
        });

        modelBuilder.Entity<RevisionClinica>(b =>
        {
            b.HasOne(x => x.HistoriaClinica).WithMany().HasForeignKey(x => x.HistoriaClinicaId).OnDelete(DeleteBehavior.Restrict);

            // UNIQUE por HC dentro del tenant: una sola revision viva por HC.
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId }).IsUnique();

            // Feed de /ordenes tab Kanban y contador por columna. El estado agregado
            // se cachea en la cabecera para no scannear la bitacora en cada refresh.
            b.HasIndex(x => new { x.TenantId, x.EstadoAgregado, x.UltimaAccionEn });
        });

        modelBuilder.Entity<RevisionClinicaEvento>(b =>
        {
            b.Property(x => x.ActorAgenteCodigo).HasMaxLength(60);
            b.Property(x => x.Motivo).HasMaxLength(1000);
            b.Property(x => x.Nota).HasMaxLength(4000);
            // Payload estructurado opcional en jsonb; el agente lo puede indexar despues.
            b.Property(x => x.PayloadJson).HasColumnType("jsonb");

            b.HasOne(x => x.RevisionClinica).WithMany(x => x.Eventos)
                .HasForeignKey(x => x.RevisionClinicaId)
                .OnDelete(DeleteBehavior.Cascade);

            // Feed de la bitacora del modal HC — orden cronologico descendente.
            b.HasIndex(x => new { x.RevisionClinicaId, x.OcurridoEn });
        });

        modelBuilder.Entity<RevisionPolicy>(b =>
        {
            b.Property(x => x.UmbralConfianza).HasPrecision(4, 3);
            // Singleton por tenant — una fila max por TenantId.
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        modelBuilder.Entity<OrdenMedicamentoPublica>(b =>
        {
            b.Property(x => x.CodigoVerificacion).HasMaxLength(16).IsRequired();
            b.Property(x => x.RevocacionMotivo).HasMaxLength(1000);
            // Tipo de orden emitida (MED/SRV/REM/...). Default "MED" para las filas previas.
            b.Property(x => x.TipoOrden).HasMaxLength(16).IsRequired().HasDefaultValue("MED");
            // Numero de la orden (grupo) dentro de la HC. Default 1 para filas previas.
            b.Property(x => x.NumeroOrden).HasDefaultValue(1);
            // Snapshot inmutable de la orden emitida (bag del formulario ORD-MEDI).
            b.Property(x => x.SnapshotJson).HasColumnType("jsonb");

            b.HasOne(x => x.HistoriaClinica).WithMany()
                .HasForeignKey(x => x.HistoriaClinicaId)
                .OnDelete(DeleteBehavior.Restrict);

            // El codigo es globalmente unico: la verificacion publica lo busca sin
            // tenant scope (IgnoreQueryFilters) y resuelve el tenant desde la fila.
            b.HasIndex(x => x.CodigoVerificacion).IsUnique();
            // Deteccion de emision activa por HC + tipo + numero de orden (una emision
            // vigente por cada orden imprimible: N ordenes de medicamentos/insumos por HC).
            b.HasIndex(x => new { x.TenantId, x.HistoriaClinicaId, x.TipoOrden, x.NumeroOrden });
        });

        modelBuilder.Entity<VerificacionOrdenLog>(b =>
        {
            b.Property(x => x.CodigoConsultado).HasMaxLength(16).IsRequired();
            b.Property(x => x.Ip).HasMaxLength(64);
            b.Property(x => x.UserAgent).HasMaxLength(500);
            // Trazabilidad por orden en orden cronologico.
            b.HasIndex(x => new { x.OrdenMedicamentoPublicaId, x.ConsultadoEn });
        });

        // ---- Modulo Tableros (Kanban colaborativo) ----
        // Portado de CUBOT.travels con una diferencia clave: se agrega
        // TaskBoardMember para gate por invitacion. Todas las lecturas del
        // servicio filtran por (OwnerPlatformUserId = actor) OR (existe TaskBoardMember(actor, board)).
        modelBuilder.Entity<TaskBoard>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(150).IsRequired();
            b.Property(x => x.Description).HasMaxLength(2000);
            b.Property(x => x.Color).HasMaxLength(20);
            b.HasIndex(x => new { x.TenantId, x.SortOrder });
            b.HasIndex(x => new { x.TenantId, x.OwnerPlatformUserId });
        });

        modelBuilder.Entity<TaskBoardMember>(b =>
        {
            b.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            b.HasOne(x => x.Board).WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
            // Un mismo usuario no se puede invitar 2 veces al mismo tablero.
            b.HasIndex(x => new { x.BoardId, x.PlatformUserId }).IsUnique();
            // Reverse lookup: "los tableros de este usuario" en el listado.
            b.HasIndex(x => new { x.TenantId, x.PlatformUserId });
        });

        modelBuilder.Entity<TaskBoardColumn>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(120).IsRequired();
            b.Property(x => x.Color).HasMaxLength(20);
            b.HasOne(x => x.Board).WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.BoardId, x.SortOrder });
        });

        modelBuilder.Entity<TaskCard>(b =>
        {
            b.Property(x => x.Title).HasMaxLength(200).IsRequired();
            b.Property(x => x.Description).HasColumnType("text");
            b.Property(x => x.Color).HasMaxLength(20);
            // Valores de campos dinamicos del tablero, indexados por FieldKey.
            b.Property(x => x.FieldValuesJson).HasColumnType("jsonb");
            b.HasOne(x => x.Board).WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Column).WithMany().HasForeignKey(x => x.ColumnId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.BoardId, x.ColumnId, x.SortOrder });
            b.HasIndex(x => new { x.TenantId, x.IsArchived });
        });

        // Definiciones de campos dinamicos por tablero (portado del pipeline de CUBOT).
        modelBuilder.Entity<TaskFieldDefinition>(b =>
        {
            b.Property(x => x.FieldKey).HasMaxLength(80).IsRequired();
            b.Property(x => x.Label).HasMaxLength(150).IsRequired();
            b.Property(x => x.FieldType).HasConversion<string>().HasMaxLength(40);
            b.Property(x => x.Options).HasColumnType("text");
            b.Property(x => x.Description).HasColumnType("text");
            b.Property(x => x.TotalSourceKeys).HasMaxLength(2000);
            b.Property(x => x.RepeatWithFieldKey).HasMaxLength(80);
            b.HasOne(x => x.Board).WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
            // FieldKey unico por tablero.
            b.HasIndex(x => new { x.BoardId, x.FieldKey }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.BoardId, x.SortOrder });
        });

        // Preferencias de columnas de la vista tabla, POR USUARIO (individual, no por tenant).
        modelBuilder.Entity<TaskBoardColumnPref>(b =>
        {
            b.Property(x => x.ColumnKey).HasMaxLength(80).IsRequired();
            b.Property(x => x.Alias).HasMaxLength(80);
            // Una fila por (usuario, tablero, columna).
            b.HasIndex(x => new { x.TenantId, x.PlatformUserId, x.BoardId, x.ColumnKey }).IsUnique();
        });

        // Plantillas pregrabadas de respuesta a correos de PQR (por tenant).
        modelBuilder.Entity<PqrRespuestaPlantilla>(b =>
        {
            b.Property(x => x.Nombre).HasMaxLength(120).IsRequired();
            b.Property(x => x.Asunto).HasMaxLength(300);
            b.Property(x => x.Cuerpo).HasColumnType("text").IsRequired();
            b.HasIndex(x => new { x.TenantId, x.SortOrder });
        });

        modelBuilder.Entity<TaskCardAssignment>(b =>
        {
            b.Property(x => x.DisplayName).HasMaxLength(200).IsRequired();
            b.HasOne(x => x.TaskCard).WithMany().HasForeignKey(x => x.TaskCardId).OnDelete(DeleteBehavior.Cascade);
            // Un usuario no se asigna dos veces a la misma tarjeta.
            b.HasIndex(x => new { x.TaskCardId, x.PlatformUserId }).IsUnique();
        });

        modelBuilder.Entity<TaskCardTag>(b =>
        {
            b.Property(x => x.Name).HasMaxLength(80).IsRequired();
            b.Property(x => x.Color).HasMaxLength(20);
            b.HasOne(x => x.Board).WithMany().HasForeignKey(x => x.BoardId).OnDelete(DeleteBehavior.Cascade);
            // El nombre de etiqueta es unico por tablero.
            b.HasIndex(x => new { x.BoardId, x.Name }).IsUnique();
        });

        modelBuilder.Entity<TaskCardTagAssignment>(b =>
        {
            b.HasOne(x => x.TaskCard).WithMany().HasForeignKey(x => x.TaskCardId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Tag).WithMany().HasForeignKey(x => x.TagId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TaskCardId, x.TagId }).IsUnique();
        });

        modelBuilder.Entity<TaskCardChecklistItem>(b =>
        {
            b.Property(x => x.Text).HasMaxLength(500).IsRequired();
            b.HasOne(x => x.TaskCard).WithMany().HasForeignKey(x => x.TaskCardId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TaskCardId, x.SortOrder });
        });

        modelBuilder.Entity<TaskCardActivity>(b =>
        {
            b.Property(x => x.ActorName).HasMaxLength(200).IsRequired();
            b.Property(x => x.Text).HasColumnType("text").IsRequired();
            b.HasOne(x => x.TaskCard).WithMany().HasForeignKey(x => x.TaskCardId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TaskCardId, x.CreatedAt });
        });

        modelBuilder.Entity<TaskCardAttachment>(b =>
        {
            b.Property(x => x.FileName).HasMaxLength(255).IsRequired();
            b.Property(x => x.Url).HasMaxLength(500).IsRequired();
            b.Property(x => x.MimeType).HasMaxLength(120);
            b.Property(x => x.UploadedByName).HasMaxLength(200);
            b.HasOne(x => x.TaskCard).WithMany().HasForeignKey(x => x.TaskCardId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TaskCardId, x.CreatedAt });
        });

        // ===== Modulo Capacitaciones (LMS interno de personal) =====
        modelBuilder.Entity<Curso>(b =>
        {
            b.Property(x => x.Titulo).HasMaxLength(300).IsRequired();
            // Evaluacion final opcional: borrar la evaluacion no borra el curso.
            b.HasOne(x => x.Cuestionario).WithMany().HasForeignKey(x => x.CuestionarioId).OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.Titulo });
        });
        modelBuilder.Entity<CursoModulo>(b =>
        {
            b.Property(x => x.Titulo).HasMaxLength(300).IsRequired();
            b.HasOne(x => x.Curso).WithMany(c => c.Modulos).HasForeignKey(x => x.CursoId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.CursoId, x.Orden });
        });
        modelBuilder.Entity<CursoLeccion>(b =>
        {
            b.Property(x => x.Titulo).HasMaxLength(300).IsRequired();
            b.Property(x => x.Tipo).HasMaxLength(20).IsRequired();
            b.Property(x => x.RutaArchivo).HasMaxLength(500);
            b.Property(x => x.Mime).HasMaxLength(150);
            b.HasOne(x => x.Modulo).WithMany(m => m.Lecciones).HasForeignKey(x => x.CursoModuloId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.CursoModuloId, x.Orden });
        });
        modelBuilder.Entity<CuestionarioCapacitacion>(b =>
        {
            b.Property(x => x.Modulo).HasMaxLength(80).IsRequired();
            b.Property(x => x.Titulo).HasMaxLength(300).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.Modulo });
        });
        modelBuilder.Entity<CuestionarioPregunta>(b =>
        {
            b.Property(x => x.Enunciado).IsRequired();
            b.Property(x => x.OpcionesJson).HasColumnType("jsonb");
            b.HasOne(x => x.Cuestionario).WithMany(q => q.Preguntas).HasForeignKey(x => x.CuestionarioId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.CuestionarioId, x.Orden });
        });
        modelBuilder.Entity<CursoProgreso>(b =>
        {
            b.HasOne(x => x.Curso).WithMany().HasForeignKey(x => x.CursoId).OnDelete(DeleteBehavior.Cascade);
            // Un solo avance por (tenant, curso, usuario).
            b.HasIndex(x => new { x.TenantId, x.CursoId, x.UsuarioId }).IsUnique();
        });
        modelBuilder.Entity<CuestionarioIntento>(b =>
        {
            b.Property(x => x.RespuestasJson).HasColumnType("jsonb");
            b.HasOne(x => x.Cuestionario).WithMany().HasForeignKey(x => x.CuestionarioId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.CuestionarioId, x.UsuarioId });
        });

        // Constructor de reportes multi-hoja (Capa 13).
        modelBuilder.Entity<ReportePlantilla>(b =>
        {
            b.Property(x => x.Nombre).IsRequired();
            b.Property(x => x.MostrarEncabezado).HasDefaultValue(true);
            b.HasIndex(x => new { x.TenantId, x.Orden });
        });

        // Gestor de campos dinamicos de la ficha de paciente (tabs + definiciones de campo).
        modelBuilder.Entity<PacienteFichaDef>(b =>
        {
            b.Property(x => x.TabKey).HasMaxLength(40).IsRequired();
            b.Property(x => x.Titulo).HasMaxLength(80).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(300);
            b.Property(x => x.Color).HasMaxLength(20);
            b.HasIndex(x => new { x.TenantId, x.TabKey }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.Orden });
        });
        modelBuilder.Entity<PacienteCampoDef>(b =>
        {
            b.Property(x => x.TabKey).HasMaxLength(40).IsRequired();
            b.Property(x => x.CampoKey).HasMaxLength(80).IsRequired();
            b.Property(x => x.Label).HasMaxLength(150).IsRequired();
            b.Property(x => x.Opciones).HasMaxLength(2000);
            b.Property(x => x.Descripcion).HasMaxLength(600);
            // CampoKey UNICO por tenant: es la clave del jsonb y la referencia del CENSO.
            b.HasIndex(x => new { x.TenantId, x.CampoKey }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.TabKey, x.Orden });
        });
        // Colocacion por tenant de los campos FIJOS de la ficha (tab/orden/ancho/oculto).
        modelBuilder.Entity<PacienteCampoRigidoDef>(b =>
        {
            b.Property(x => x.CampoKey).HasMaxLength(80).IsRequired();
            b.Property(x => x.TabKey).HasMaxLength(40).IsRequired();
            b.HasIndex(x => new { x.TenantId, x.CampoKey }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.TabKey, x.Orden });
        });
        modelBuilder.Entity<ReporteHoja>(b =>
        {
            b.Property(x => x.Nombre).IsRequired();
            b.Property(x => x.EntidadKey).IsRequired();
            b.Property(x => x.Modo).IsRequired();
            b.Property(x => x.DefinicionJson).HasColumnType("jsonb").IsRequired();
            b.HasOne(x => x.ReportePlantilla).WithMany(p => p.Hojas)
                .HasForeignKey(x => x.ReportePlantillaId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.ReportePlantillaId, x.Orden });
        });

        // Bitacora de ingreso con SLA (Capa 13 - Ola 4b).
        modelBuilder.Entity<PacienteIngreso>(b =>
        {
            b.HasOne(x => x.Paciente).WithMany()
                .HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
            b.HasIndex(x => new { x.TenantId, x.FechaComentan });
        });

        // IMP-81: historico de referencias e ingresos PAD del paciente.
        modelBuilder.Entity<PacienteReferencia>(b =>
        {
            b.ToTable("paciente_referencias");
            b.HasOne(x => x.Paciente).WithMany()
                .HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.CodigoAceptacion).HasMaxLength(120);
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
            b.HasIndex(x => new { x.TenantId, x.FechaComentan });
        });
        modelBuilder.Entity<PacienteIngresoPad>(b =>
        {
            b.ToTable("paciente_ingresos_pad");
            b.HasOne(x => x.Paciente).WithMany()
                .HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Cascade);
            b.Property(x => x.Condicion).HasMaxLength(120);
            b.HasOne(x => x.Referencia).WithMany()
                .HasForeignKey(x => x.ReferenciaId).OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
            b.HasIndex(x => new { x.TenantId, x.FechaIngreso });
            b.HasIndex(x => x.ReferenciaId);
        });
    }

    /// <summary>
    /// Fase 8.1 (Episodio + Location + Consecutivo). Indices parciales segun doc 3: R1 (un recurso con
    /// una sola fila abierta) y R2 (un episodio en un solo lugar) son UNIQUE parciales en SQL. Enums
    /// como int (decision D7). Nunca DELETE fisico: todas las FKs son Restrict.
    /// </summary>
    private static void ConfigureEpisodiosYLocations(ModelBuilder modelBuilder)
    {
        // Fase 8.1 Ola 3 (doc 3 seccion 5, IMP-02): FK nullable al episodio en tablas existentes. Las ordenes
        // heredan el episodio via HistoriaClinica (D6).
        modelBuilder.Entity<HistoriaClinica>(b =>
        {
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId });
        });
        modelBuilder.Entity<NotaMedica>(b =>
        {
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId });
        });
        modelBuilder.Entity<Asignacion>(b =>
        {
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique().HasFilter("episodio_id IS NOT NULL");
        });

        modelBuilder.Entity<Location>(b =>
        {
            b.ToTable("locations");
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Codigo).HasMaxLength(60);
            b.Property(x => x.EstadoMotivo).HasMaxLength(1000);
            b.Property(x => x.AtributosJson).HasColumnType("jsonb");

            b.HasOne(x => x.Parent).WithMany(x => x.Hijos)
                .HasForeignKey(x => x.ParentId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Sucursal).WithMany()
                .HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);

            b.HasIndex(x => new { x.TenantId, x.Codigo }).IsUnique().HasFilter("codigo IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.SucursalId }).IsUnique().HasFilter("sucursal_id IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.ParentId });
            b.HasIndex(x => new { x.TenantId, x.Nivel, x.Estado }).HasFilter("activo");
        });

        modelBuilder.Entity<Episodio>(b =>
        {
            b.ToTable("episodios");
            b.Property(x => x.Numero).HasMaxLength(60).IsRequired();
            b.Property(x => x.NnTemporalId).HasMaxLength(40);
            b.Property(x => x.MotivoConsulta).HasMaxLength(2000);
            b.Property(x => x.DestinoEgreso).HasMaxLength(500);
            b.Property(x => x.MotivoCancelacion).HasMaxLength(1000);
            b.Property(x => x.DatosExtraJson).HasColumnType("jsonb").IsRequired().HasDefaultValueSql("'{}'::jsonb");

            b.HasOne(x => x.Paciente).WithMany()
                .HasForeignKey(x => x.PacienteId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Sucursal).WithMany()
                .HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.EpisodioPadre).WithMany()
                .HasForeignKey(x => x.EpisodioPadreId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Asignacion).WithMany()
                .HasForeignKey(x => x.AsignacionId).OnDelete(DeleteBehavior.Restrict);

            b.HasIndex(x => new { x.TenantId, x.Numero }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.NnTemporalId }).IsUnique().HasFilter("nn_temporal_id IS NOT NULL");
            b.HasIndex(x => new { x.TenantId, x.PacienteId, x.FechaInicio }).IsDescending(false, false, true);
            b.HasIndex(x => new { x.TenantId, x.Tipo, x.Estado }).HasFilter("activo");
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.Tipo, x.Estado }).HasFilter("fecha_fin IS NULL");
            // Puente homecare: una Asignacion = un episodio (doc 3 secciones 2 y 5).
            b.HasIndex(x => new { x.TenantId, x.AsignacionId }).IsUnique().HasFilter("asignacion_id IS NOT NULL");
        });

        modelBuilder.Entity<EpisodioParticipante>(b =>
        {
            b.ToTable("episodio_participantes");
            b.HasOne(x => x.Episodio).WithMany(x => x.Participantes)
                .HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Profesional).WithMany()
                .HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.Restrict);

            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.ProfesionalId, x.Rol, x.Desde }).IsUnique();
            b.HasIndex(x => new { x.TenantId, x.EpisodioId })
                .HasFilter("hasta IS NULL").HasDatabaseName("ix_episodio_participantes_activos");
        });

        modelBuilder.Entity<EpisodioUbicacion>(b =>
        {
            b.ToTable("episodio_ubicaciones");
            b.Property(x => x.Nota).HasMaxLength(2000);
            b.HasOne(x => x.Episodio).WithMany(x => x.Ubicaciones)
                .HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Location).WithMany()
                .HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);

            // R1: no doble ocupacion (una reserva tambien ocupa el recurso).
            b.HasIndex(x => new { x.TenantId, x.LocationId }).IsUnique()
                .HasFilter("hasta IS NULL").HasDatabaseName("ux_episodio_ubicaciones_location_abierta");
            // R2: un episodio esta en un solo lugar a la vez.
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique()
                .HasFilter("hasta IS NULL").HasDatabaseName("ux_episodio_ubicaciones_episodio_abierta");
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.Desde });
        });

        modelBuilder.Entity<Consecutivo>(b =>
        {
            b.ToTable("consecutivos");
            b.HasKey(x => new { x.TenantId, x.Clave });
            b.Property(x => x.Clave).HasMaxLength(200).IsRequired();
        });
    }

    /// <summary>
    /// Capa 20 Ola 1 (doc 3 secciones 1, 3 y 20). <c>audit_lecturas_hc</c> es una tabla particionada por mes
    /// que crea la migracion <c>AddPlataformaAuditoriaLectura</c> con SQL nativo: EF solo registra el modelo
    /// (PK compuesta con la clave de particion, <c>ExcludeFromMigrations</c>). Los inserts van al padre y
    /// Postgres enruta a la particion del mes (o a la DEFAULT).
    /// </summary>
    private static void ConfigurePlataformaAccesoClinico(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditLecturaHc>(b =>
        {
            b.ToTable("audit_lecturas_hc", t => t.ExcludeFromMigrations());
            b.HasKey(x => new { x.Id, x.OcurridoEn });
            b.Property(x => x.ObjetoNumero).HasMaxLength(60);
            b.Property(x => x.Pantalla).HasMaxLength(200).IsRequired();
            b.Property(x => x.Justificacion).HasMaxLength(2000);
            b.Property(x => x.SesionId).HasMaxLength(100);
            b.Property(x => x.CorrelationId).HasMaxLength(100);
            b.Property(x => x.IpAddress).HasMaxLength(64);
            b.Property(x => x.DetalleJson).HasColumnType("jsonb");
            // Los indices viven en el SQL de la migracion (heredados por cada particion).
        });

        modelBuilder.Entity<PoliticaAccesoClinico>(b =>
        {
            b.ToTable("politicas_acceso_clinico");
            b.Property(x => x.MfaObligatoriaPermisosCsv).HasMaxLength(1000).IsRequired();
            // Singleton por tenant - una fila max por TenantId (patron RevisionPolicy).
            b.HasIndex(x => x.TenantId).IsUnique();
        });

        // Capa 20 Ola 2 recortada (doc 3 seccion 2): acceso de emergencia. 3 indices parciales del doc.
        modelBuilder.Entity<AccesoEmergencia>(b =>
        {
            b.ToTable("accesos_emergencia");
            b.Property(x => x.Justificacion).HasMaxLength(2000).IsRequired();
            b.Property(x => x.RevocadoMotivo).HasMaxLength(1000);
            b.Property(x => x.RevisionNota).HasMaxLength(2000);
            b.Property(x => x.IpAddress).HasMaxLength(64);
            // Un acceso activo por usuario-paciente.
            b.HasIndex(x => new { x.TenantId, x.UsuarioId, x.PacienteId }).IsUnique()
                .HasFilter("estado = 0").HasDatabaseName("ux_accesos_emergencia_activo");
            // Vencimiento (perezoso hoy; worker de mantenimiento en una ola posterior).
            b.HasIndex(x => new { x.TenantId, x.Estado, x.VenceEn })
                .HasFilter("estado = 0").HasDatabaseName("ix_accesos_emergencia_vencimiento");
            // Pendientes de revision.
            b.HasIndex(x => new { x.TenantId, x.Revision, x.RevisionVenceEn })
                .HasFilter("revision = 0").HasDatabaseName("ix_accesos_emergencia_revision_pendiente");
        });
    }

    /// <summary>
    /// Capa 8 Urgencias y Triaje Ola 1 (doc 3 secciones 1-11): 11 tablas tenant-scoped (query filter por
    /// ApplyTenantQueryFilters), jsonb, FKs Restrict (Episodio, ProtocoloTriajeVersion, Profesional, FormDefinition,
    /// TenantUser, Sucursal, Rol) y los indices del doc, incluidos los UNIQUE parciales y NULLS NOT DISTINCT donde
    /// entra sucursal_id (Postgres 15+). AlertaClinica es COMPARTIDA (Capas 9+): sin campos fuera del doc.
    /// </summary>
    private static void ConfigureUrgencias(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<UrgenciasIngreso>(b =>
        {
            b.ToTable("urgencias_ingresos");
            b.Property(x => x.AmbulanciaEmpresa).HasMaxLength(200);
            b.Property(x => x.AmbulanciaPlaca).HasMaxLength(20);
            b.Property(x => x.InstitucionRemitente).HasMaxLength(300);
            b.Property(x => x.NumeroRemision).HasMaxLength(60);
            b.Property(x => x.PrealertaResumen).HasMaxLength(2000);
            b.Property(x => x.AcompananteNombre).HasMaxLength(200);
            b.Property(x => x.AcompananteParentesco).HasMaxLength(60);
            b.Property(x => x.AcompananteTelefono).HasMaxLength(40);
            b.Property(x => x.CustodiaEntidad).HasMaxLength(200);
            b.Property(x => x.Circuito).HasMaxLength(60);
            b.Property(x => x.Observaciones).HasMaxLength(2000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique();
            // Prealertas pendientes.
            b.HasIndex(x => new { x.TenantId, x.PrealertaEn }).HasFilter("llegada_en IS NULL")
                .HasDatabaseName("ix_urgencias_ingresos_prealertas_pendientes");
        });

        modelBuilder.Entity<ProtocoloTriajeVersion>(b =>
        {
            b.ToTable("protocolos_triaje_version");
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.DefinicionJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.EvidenciaAprobacionUrl).HasMaxLength(1000);
            b.Property(x => x.Notas).HasMaxLength(2000);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.FormDefinition).WithMany().HasForeignKey(x => x.FormDefinitionId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.AprobadoPorUsuario).WithMany().HasForeignKey(x => x.AprobadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.Codigo, x.Poblacion, x.Version }).IsUnique()
                .AreNullsDistinct(false).HasDatabaseName("ux_protocolos_triaje_version_version");
            // Una sola version Activo por sede y poblacion (sin importar el Codigo).
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.Poblacion }).IsUnique().AreNullsDistinct(false)
                .HasFilter("estado = 2").HasDatabaseName("ux_protocolos_triaje_version_activo");
            b.HasIndex(x => new { x.TenantId, x.Estado });
        });

        modelBuilder.Entity<AprobadorClinico>(b =>
        {
            b.ToTable("aprobadores_clinicos");
            b.Property(x => x.Ambito).HasMaxLength(100).IsRequired();
            b.Property(x => x.Cargo).HasMaxLength(200);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Usuario).WithMany().HasForeignKey(x => x.UsuarioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.UsuarioId, x.Ambito, x.SucursalId }).IsUnique()
                .AreNullsDistinct(false).HasDatabaseName("ux_aprobadores_clinicos_usuario_ambito_sede");
            b.HasIndex(x => new { x.TenantId, x.Ambito, x.SucursalId }).HasFilter("activo")
                .HasDatabaseName("ix_aprobadores_clinicos_activos");
        });

        modelBuilder.Entity<Triaje>(b =>
        {
            b.ToTable("triajes");
            b.Property(x => x.RespuestasJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.ReglasDisparadasJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.CodigosSugeridosJson).HasColumnType("jsonb");
            b.Property(x => x.OverrideMotivo).HasMaxLength(2000);
            b.Property(x => x.Circuito).HasMaxLength(60);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.ProtocoloVersion).WithMany().HasForeignKey(x => x.ProtocoloVersionId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.Restrict);
            // El UNIQUE (tenant_id, episodio_id, secuencia) del doc tambien sirve como el INDEX de las mismas columnas.
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.Secuencia }).IsUnique();
        });

        modelBuilder.Entity<SignoVital>(b =>
        {
            b.ToTable("signos_vitales");
            b.Property(x => x.Valor).HasPrecision(10, 2);
            b.Property(x => x.Unidad).HasMaxLength(20).IsRequired();
            b.Property(x => x.DispositivoId).HasMaxLength(100);
            b.Property(x => x.AnuladoMotivo).HasMaxLength(1000);
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.TomadoEn }).IsDescending(false, false, true);
        });

        modelBuilder.Entity<ReevaluacionProgramada>(b =>
        {
            b.ToTable("reevaluaciones_programadas");
            b.Property(x => x.CanceladaMotivo).HasMaxLength(1000);
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            // Lo que escanea el worker.
            b.HasIndex(x => new { x.TenantId, x.Estado, x.VenceEn }).HasFilter("estado = 0")
                .HasDatabaseName("ix_reevaluaciones_programadas_pendientes");
            b.HasIndex(x => new { x.TenantId, x.EpisodioId });
        });

        modelBuilder.Entity<AlertaClinica>(b =>
        {
            b.ToTable("alertas_clinicas");
            b.Property(x => x.Tipo).HasMaxLength(80).IsRequired();
            b.Property(x => x.ReferenciaTipo).HasMaxLength(100);
            b.Property(x => x.Titulo).HasMaxLength(300).IsRequired();
            b.Property(x => x.Detalle).HasMaxLength(4000);
            b.Property(x => x.PayloadJson).HasColumnType("jsonb");
            b.Property(x => x.DestinatarioRol).HasMaxLength(100);
            b.Property(x => x.AcuseNota).HasMaxLength(2000);
            b.Property(x => x.EscaladaA).HasMaxLength(200);
            b.Property(x => x.CerradaMotivo).HasMaxLength(1000);
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.Modulo, x.Estado, x.Severidad, x.CreadaEn })
                .IsDescending(false, false, false, false, true).HasDatabaseName("ix_alertas_clinicas_bandeja");
            b.HasIndex(x => new { x.TenantId, x.EpisodioId });
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
        });

        modelBuilder.Entity<CodigoActivacionTipo>(b =>
        {
            b.ToTable("codigo_activacion_tipos");
            b.Property(x => x.Codigo).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Color).HasMaxLength(20);
            // UNIQUE (tenant_id, codigo): clave alterna, destino de la FK compuesta de codigos_activacion.
            b.HasAlternateKey(x => new { x.TenantId, x.Codigo }).HasName("ux_codigo_activacion_tipos_codigo");
            b.HasIndex(x => new { x.TenantId, x.Activo, x.Orden });
        });

        modelBuilder.Entity<CodigoActivacion>(b =>
        {
            b.ToTable("codigos_activacion");
            b.Property(x => x.Tipo).HasMaxLength(40).IsRequired();
            b.Property(x => x.MotivoActivacion).HasMaxLength(2000);
            b.Property(x => x.MotivoCancelacion).HasMaxLength(2000);
            b.Property(x => x.Resultado).HasMaxLength(2000);
            b.Property(x => x.HitosJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.ChecklistJson).HasColumnType("jsonb");
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<CodigoActivacionTipo>().WithMany()
                .HasForeignKey(x => new { x.TenantId, x.Tipo }).HasPrincipalKey(t => new { t.TenantId, t.Codigo })
                .OnDelete(DeleteBehavior.Restrict).HasConstraintName("fk_codigos_activacion_tipo");
            b.HasIndex(x => new { x.TenantId, x.EpisodioId });
            b.HasIndex(x => new { x.TenantId, x.UnidadLocationId, x.ActivadoEn }).IsDescending(false, false, true);
            // Un codigo activo del mismo tipo por episodio.
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.Tipo }).IsUnique()
                .HasFilter("cancelado_en IS NULL AND cerrado_en IS NULL").HasDatabaseName("ux_codigos_activacion_activo");
        });

        modelBuilder.Entity<EventoSaturacion>(b =>
        {
            b.ToTable("eventos_saturacion");
            b.Property(x => x.OcupacionPctInicio).HasPrecision(5, 2);
            b.Property(x => x.Motivo).HasMaxLength(2000);
            b.Property(x => x.AccionesJson).HasColumnType("jsonb");
            b.HasIndex(x => new { x.TenantId, x.UnidadLocationId, x.Inicio }).IsDescending(false, false, true);
            // Un nivel vigente por unidad.
            b.HasIndex(x => new { x.TenantId, x.UnidadLocationId }).IsUnique().HasFilter("fin IS NULL")
                .HasDatabaseName("ux_eventos_saturacion_vigente");
        });

        // Ola 8E (U12, R1): muestras de concordancia; un triaje se muestrea una sola vez.
        modelBuilder.Entity<TriajeMuestraConcordancia>(b =>
        {
            b.ToTable("triaje_muestras_concordancia");
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Triaje>().WithMany().HasForeignKey(x => x.TriajeId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.UnidadLocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.TriajeId }).IsUnique().HasDatabaseName("ux_triaje_muestras_concordancia_triaje");
            b.HasIndex(x => new { x.TenantId, x.UnidadLocationId, x.EvaluadaEn });
        });

        modelBuilder.Entity<UrgenciasPolicy>(b =>
        {
            b.ToTable("urgencias_policies");
            b.Property(x => x.EvidenciaAprobacionUrl).HasMaxLength(1000);
            b.Property(x => x.KpiUmbralesJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.CodigosChecklistJson).HasColumnType("jsonb");
            b.Property(x => x.HospitalesDesvioJson).HasColumnType("jsonb");   // Ola 8B-2 (U10)
            b.Property(x => x.CertificantesTiposJson).HasColumnType("jsonb");   // R-fix H-R-7 (Q-RF-1)
            b.Property(x => x.CodigosWhatsAppDestinatariosJson).HasColumnName("codigos_whatsapp_destinatarios_json").HasColumnType("jsonb");   // Ola 8D (U14)
            b.Property(x => x.SaturacionChecklistJson).HasColumnType("jsonb");            // Ola 8D (U15)
            b.Property(x => x.SaturacionAmarillaPct).HasPrecision(5, 2);
            b.Property(x => x.SaturacionRojaPct).HasPrecision(5, 2);
            b.Property(x => x.SaturacionNegraPct).HasPrecision(5, 2);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<TenantUser>().WithMany().HasForeignKey(x => x.AprobadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.EscalarAlertaARolId).OnDelete(DeleteBehavior.Restrict);
            // Ola 8D (U9, P1/P3): rol destino de las alertas por destino, FK Restrict como EscalarAlertaARolId.
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolTrabajoSocialId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolPsiquiatriaId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolCalidadId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.SucursalId }).IsUnique().AreNullsDistinct(false)
                .HasDatabaseName("ux_urgencias_policies_sede");
        });

        // Ola 8B-2 (N8): clave de primer nivel de una columna jsonb, sin LIKE (JsonbDb.Texto).
        modelBuilder.HasDbFunction(typeof(JsonbDb).GetMethod(nameof(JsonbDb.Texto))!)
            .HasName("jsonb_extract_path_text").IsBuiltIn();
    }

    /// <summary>
    /// Capa 9 Hospitalizacion Ola 1 (doc 3 secciones 1-8, 10 y 10.1): 10 tablas tenant-scoped, jsonb, FKs Restrict e
    /// indices parciales. Las referencias a historias clinicas, documentos, alertas y usuarios van sin FK, como en la
    /// Capa 8: el doc no las pide y la limpieza de pacientes de prueba borra las historias antes que los episodios.
    /// </summary>
    private static void ConfigureHospitalizacion(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<LocationBloqueo>(b =>
        {
            b.ToTable("location_bloqueos");
            b.Property(x => x.Motivo).HasMaxLength(1000).IsRequired();
            b.Property(x => x.LevantadoMotivo).HasMaxLength(1000);
            b.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.OrigenLocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioOrigenId).OnDelete(DeleteBehavior.Restrict);
            // Una causa vigente de cada tipo y origen por recurso.
            b.HasIndex(x => new { x.TenantId, x.LocationId, x.Tipo, x.OrigenLocationId }).IsUnique().AreNullsDistinct(false)
                .HasFilter("hasta IS NULL").HasDatabaseName("ux_location_bloqueos_vigente");
            b.HasIndex(x => new { x.TenantId, x.VenceEn }).HasFilter("hasta IS NULL AND vence_en IS NOT NULL")
                .HasDatabaseName("ix_location_bloqueos_por_vencer");
        });

        modelBuilder.Entity<LocationEstadoHistorial>(b =>
        {
            b.ToTable("location_estado_historial");
            b.Property(x => x.Motivo).HasMaxLength(1000);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.LocationId, x.Desde }).HasDatabaseName("ix_location_estado_historial_location_desde");
        });

        modelBuilder.Entity<TrasladoPendiente>(b =>
        {
            b.ToTable("traslados_pendientes");
            b.Property(x => x.Justificacion).HasMaxLength(1000).IsRequired();
            b.Property(x => x.RecibidoTardeMotivo).HasMaxLength(1000);
            b.Property(x => x.CerradoMotivo).HasMaxLength(1000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.LocationDestino).WithMany().HasForeignKey(x => x.LocationDestinoId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationOrigenId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.UnidadDestinoId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique().HasFilter("estado IN (0, 1)")
                .HasDatabaseName("ux_traslados_pendientes_episodio");
            b.HasIndex(x => new { x.TenantId, x.LocationDestinoId }).IsUnique().HasFilter("estado IN (0, 1)")
                .HasDatabaseName("ux_traslados_pendientes_destino");
            b.HasIndex(x => new { x.TenantId, x.VenceEn }).HasFilter("estado IN (0, 1)")
                .HasDatabaseName("ix_traslados_pendientes_por_vencer");
        });

        modelBuilder.Entity<EpisodioBitacora>(b =>
        {
            b.ToTable("episodio_bitacora");
            b.Property(x => x.Detalle).HasMaxLength(2000).IsRequired();
            b.Property(x => x.PersonaNombre).HasMaxLength(200);
            b.Property(x => x.PersonaParentesco).HasMaxLength(60);
            b.Property(x => x.Canal).HasMaxLength(60);
            b.Property(x => x.Referencia).HasMaxLength(100);
            b.Property(x => x.ResolucionNota).HasMaxLength(1000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Corrige).WithMany().HasForeignKey(x => x.CorrigeId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.OcurridoEn }).IsDescending(false, false, true);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.Tipo }).IsUnique().HasFilter("es_pendiente AND resuelto_en IS NULL")
                .HasDatabaseName("ux_episodio_bitacora_pendiente");
        });

        modelBuilder.Entity<HospitalizacionIngreso>(b =>
        {
            b.ToTable("hospitalizacion_ingresos");
            b.Property(x => x.ServicioTratante).HasMaxLength(200).IsRequired();
            b.Property(x => x.DiagnosticoIngresoCodigo).HasMaxLength(40);
            b.Property(x => x.DiagnosticoIngresoNombre).HasMaxLength(500);
            b.Property(x => x.AislamientoMotivo).HasMaxLength(500);
            b.Property(x => x.AcompananteNombre).HasMaxLength(200);
            b.Property(x => x.AcompananteParentesco).HasMaxLength(60);
            b.Property(x => x.AcompananteTelefono).HasMaxLength(40);
            b.Property(x => x.AutorizacionNumero).HasMaxLength(100);
            b.Property(x => x.AltaPrevistaNota).HasMaxLength(1000);
            b.Property(x => x.PertenenciasJson).HasColumnType("jsonb");
            b.Property(x => x.Observaciones).HasMaxLength(2000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.SolicitudIngreso).WithMany().HasForeignKey(x => x.SolicitudIngresoId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.UnidadDestinoId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique().HasDatabaseName("ux_hospitalizacion_ingresos_episodio");
            b.HasIndex(x => new { x.TenantId, x.AltaPrevistaEn }).HasFilter("alta_prevista_en IS NOT NULL")
                .HasDatabaseName("ix_hospitalizacion_ingresos_alta_prevista");
        });

        modelBuilder.Entity<SolicitudIngreso>(b =>
        {
            b.ToTable("solicitudes_ingreso");
            b.Property(x => x.ReferenciaExterna).HasMaxLength(300);
            b.Property(x => x.ServicioSolicitado).HasMaxLength(200).IsRequired();
            b.Property(x => x.SexoPaciente).HasMaxLength(20);
            b.Property(x => x.MotivoIngreso).HasMaxLength(2000);
            b.Property(x => x.DiagnosticoCodigo).HasMaxLength(40);
            b.Property(x => x.DiagnosticoNombre).HasMaxLength(500);
            b.Property(x => x.CierreMotivo).HasMaxLength(1000);
            b.Property(x => x.Nota).HasMaxLength(2000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioOrigenId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Sucursal>().WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.UnidadSolicitadaId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.CamaAsignadaId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.SolicitadaPorProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique().HasDatabaseName("ux_solicitudes_ingreso_episodio");
            // Cola: pendientes y con cama asignada, por prioridad y antiguedad.
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.Estado, x.Prioridad, x.SolicitadaEn })
                .IsDescending(false, false, false, true, false).HasFilter("estado IN (0, 1)")
                .HasDatabaseName("ix_solicitudes_ingreso_cola");
            b.HasIndex(x => new { x.TenantId, x.PacienteId });
        });

        modelBuilder.Entity<PlanCuidadoEnfermeria>(b =>
        {
            b.ToTable("planes_cuidado_enfermeria");
            b.Property(x => x.ValoresJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.Turno).HasMaxLength(60);
            b.Property(x => x.ResumenCuidados).HasMaxLength(1000);
            b.Property(x => x.AnuladoMotivo).HasMaxLength(1000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.FormDefinition).WithMany().HasForeignKey(x => x.FormDefinitionId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.PlanPrevio).WithMany().HasForeignKey(x => x.PlanPrevioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.Profesional).WithMany().HasForeignKey(x => x.ProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.Secuencia }).IsUnique()
                .HasDatabaseName("ux_planes_cuidado_enfermeria_secuencia");
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique().HasFilter("vigente")
                .HasDatabaseName("ux_planes_cuidado_enfermeria_vigente");
            b.HasIndex(x => new { x.TenantId, x.ProfesionalId, x.OcurridoEn }).IsDescending(false, false, true);
        });

        modelBuilder.Entity<Interconsulta>(b =>
        {
            b.ToTable("interconsultas");
            b.Property(x => x.EspecialidadCodigo).HasMaxLength(60);
            b.Property(x => x.EspecialidadNombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.Motivo).HasMaxLength(4000).IsRequired();
            b.Property(x => x.ResumenClinico).HasMaxLength(4000);
            b.Property(x => x.RespuestaResumen).HasMaxLength(4000);
            b.Property(x => x.CierreMotivo).HasMaxLength(1000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.SolicitadaPorProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.InterconsultorProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId, x.SolicitadaEn }).IsDescending(false, false, true);
            b.HasIndex(x => new { x.TenantId, x.Estado, x.VenceEn }).HasFilter("estado IN (0, 1)")
                .HasDatabaseName("ix_interconsultas_por_vencer");
            b.HasIndex(x => new { x.TenantId, x.InterconsultorProfesionalId }).HasFilter("estado IN (1)")
                .HasDatabaseName("ix_interconsultas_interconsultor");
        });

        modelBuilder.Entity<TareaLimpieza>(b =>
        {
            b.ToTable("tareas_limpieza");
            b.Property(x => x.ChecklistJson).HasColumnType("jsonb");
            b.Property(x => x.Observacion).HasMaxLength(2000);
            b.Property(x => x.CanceladaMotivo).HasMaxLength(1000);
            b.HasOne(x => x.Location).WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.UnidadLocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Episodio>().WithMany().HasForeignKey(x => x.EpisodioOrigenId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.RegistroTardioMotivo).HasMaxLength(1000);
            // Una tarea abierta por cama.
            b.HasIndex(x => new { x.TenantId, x.LocationId }).IsUnique().HasFilter("estado IN (0, 1)")
                .HasDatabaseName("ux_tareas_limpieza_abierta");
            b.HasIndex(x => new { x.TenantId, x.UnidadLocationId, x.Estado, x.SolicitadaEn });
        });

        modelBuilder.Entity<PermisoSalida>(b =>
        {
            b.ToTable("permisos_salida");
            b.Property(x => x.Motivo).HasMaxLength(2000).IsRequired();
            b.Property(x => x.AcompananteNombre).HasMaxLength(200);
            b.Property(x => x.AcompananteDocumento).HasMaxLength(60);
            b.Property(x => x.Nota).HasMaxLength(2000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.AutorizadoPorProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.AcompananteParentesco).HasMaxLength(60);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.AvalPsiquiatriaPorProfesionalId).OnDelete(DeleteBehavior.Restrict);
            // Un permiso abierto (Vigente o Vencido) por episodio.
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique().HasFilter("estado IN (0, 2)")
                .HasDatabaseName("ux_permisos_salida_abierto");
            b.HasIndex(x => new { x.TenantId, x.Estado, x.RetornoEsperadoEn }).HasFilter("estado = 0")
                .HasDatabaseName("ix_permisos_salida_por_vencer");
        });

        modelBuilder.Entity<EgresoHospitalario>(b =>
        {
            b.ToTable("egresos_hospitalarios");
            b.Property(x => x.DestinoEgreso).HasMaxLength(300);
            b.Property(x => x.DiagnosticoEgresoCodigo).HasMaxLength(40);
            b.Property(x => x.DiagnosticoEgresoNombre).HasMaxLength(500);
            b.Property(x => x.DiagnosticosRelacionadosJson).HasColumnType("jsonb");
            b.Property(x => x.CondicionEgreso).HasMaxLength(60);
            b.Property(x => x.CausaMuerteCodigo).HasMaxLength(40);
            b.Property(x => x.CausaMuerteNombre).HasMaxLength(500);
            b.Property(x => x.CertificadoDefuncionNumero).HasMaxLength(60);
            b.Property(x => x.ConciliacionMedicamentosNota).HasMaxLength(2000);
            b.Property(x => x.CitasControlJson).HasColumnType("jsonb");
            b.Property(x => x.DocumentosEntregadosJson).HasColumnType("jsonb");
            b.Property(x => x.ChecklistJson).HasColumnType("jsonb");
            b.Property(x => x.PendientesJson).HasColumnType("jsonb");
            b.Property(x => x.MedioSalida).HasMaxLength(100);
            b.Property(x => x.SalidaNota).HasMaxLength(2000);
            b.Property(x => x.SaltoLimpiezaMotivo).HasMaxLength(1000);
            b.Property(x => x.CierreAdministrativoNota).HasMaxLength(2000);
            b.Property(x => x.AnuladoMotivo).HasMaxLength(1000);
            b.HasOne(x => x.Episodio).WithMany().HasForeignKey(x => x.EpisodioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.MedicoAltaProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.MedicoCertificanteProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne(x => x.ChecklistVersion).WithMany().HasForeignKey(x => x.ChecklistVersionId).OnDelete(DeleteBehavior.Restrict);
            b.Property(x => x.AcudienteNombre).HasMaxLength(200);
            b.Property(x => x.AcudienteDocumento).HasMaxLength(60);
            b.Property(x => x.AcudienteParentesco).HasMaxLength(60);
            b.Property(x => x.AvalDireccionNota).HasMaxLength(1000);
            b.Property(x => x.RegistroTardioMotivo).HasMaxLength(1000);
            b.HasOne<Profesional>().WithMany().HasForeignKey(x => x.CapacidadValoradaPorProfesionalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<AutorizacionToken>().WithMany().HasForeignKey(x => x.AutorizacionMenorId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.EpisodioId }).IsUnique().HasFilter("NOT anulado")
                .HasDatabaseName("ux_egresos_hospitalarios_vigente");
            b.HasIndex(x => new { x.TenantId, x.AltaMedicaEn }).HasFilter("salida_fisica_en IS NULL")
                .HasDatabaseName("ix_egresos_hospitalarios_sin_salida");
            b.HasIndex(x => new { x.TenantId, x.SalidaFisicaEn }).HasFilter("cierre_administrativo_en IS NULL")
                .HasDatabaseName("ix_egresos_hospitalarios_sin_cierre");
        });

        modelBuilder.Entity<ConteoFisicoCamas>(b =>
        {
            b.ToTable("conteos_fisicos_camas");
            b.Property(x => x.Turno).HasMaxLength(60).IsRequired();
            b.Property(x => x.ItemsJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.ResolucionJson).HasColumnType("jsonb");
            b.HasOne<Location>().WithMany().HasForeignKey(x => x.UnidadLocationId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.UnidadLocationId, x.Fecha, x.Turno }).IsUnique()
                .HasDatabaseName("ux_conteos_fisicos_camas_turno");
            b.HasIndex(x => new { x.TenantId, x.Resuelto }).HasFilter("NOT resuelto")
                .HasDatabaseName("ix_conteos_fisicos_camas_sin_resolver");
        });

        modelBuilder.Entity<EgresoChecklistVersion>(b =>
        {
            b.ToTable("egreso_checklist_versiones");
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.ServicioTratante).HasMaxLength(200);
            b.Property(x => x.ItemsJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.EvidenciaAprobacionUrl).HasMaxLength(1000);
            b.Property(x => x.Notas).HasMaxLength(2000);
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<TenantUser>().WithMany().HasForeignKey(x => x.AprobadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.ServicioTratante, x.Version }).IsUnique()
                .AreNullsDistinct(false).HasDatabaseName("ux_egreso_checklist_versiones_version");
            b.HasIndex(x => new { x.TenantId, x.SucursalId, x.ServicioTratante }).IsUnique().AreNullsDistinct(false)
                .HasFilter("estado = 2").HasDatabaseName("ux_egreso_checklist_versiones_activo");
        });

        modelBuilder.Entity<HospitalizacionPolicy>(b =>
        {
            b.ToTable("hospitalizacion_policies");
            b.Property(x => x.EvidenciaAprobacionUrl).HasMaxLength(1000);
            b.Property(x => x.KpiUmbralesJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.InterconsultaObjetivoHorasJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.CondicionesEgresoJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.TurnosJson).HasColumnType("jsonb").IsRequired();
            b.Property(x => x.LimpiezaChecklistJson).HasColumnType("jsonb");
            b.Property(x => x.MapaSignosRiesgoJson).HasColumnType("jsonb");
            b.Property(x => x.FormatosAprobadosJson).HasColumnType("jsonb");
            b.HasOne(x => x.Sucursal).WithMany().HasForeignKey(x => x.SucursalId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<TenantUser>().WithMany().HasForeignKey(x => x.AprobadoPorUsuarioId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.EscalarAlertaARolId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolTrabajoSocialId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolPsiquiatriaId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolCalidadId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolDireccionMedicaId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolComiteInfeccionesId).OnDelete(DeleteBehavior.Restrict);
            b.HasOne<Rol>().WithMany().HasForeignKey(x => x.RolCoordinacionCamasId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.TenantId, x.SucursalId }).IsUnique().AreNullsDistinct(false)
                .HasDatabaseName("ux_hospitalizacion_policies_sede");
        });
    }

    /// <summary>
    /// Cerebros (portado de ECOREX ADR-0200): 6 tablas tenant-scoped (cerebros, categorias, notas, enlaces derivados,
    /// adjuntos y vinculo agente IA - cerebro) y 2 de plataforma (plantillas y sus notas). Archivado logico con
    /// archivado_en (sin filtro global: los servicios lo excluyen) y unicos filtrados por "archivado_en IS NULL".
    /// Version es token de concurrencia (el servicio la incrementa y compara con la del cliente).
    /// </summary>
    private static void ConfigureCerebros(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CerebroCategoria>(b =>
        {
            b.ToTable("cerebro_categorias");
            b.Property(x => x.Nombre).HasMaxLength(80).IsRequired();
            b.Property(x => x.Color).HasMaxLength(9);
            b.HasIndex(x => new { x.TenantId, x.Nombre }).IsUnique().HasFilter("archivado_en IS NULL")
                .HasDatabaseName("ux_cerebro_categorias_nombre");
        });

        modelBuilder.Entity<Cerebro>(b =>
        {
            b.ToTable("cerebros");
            b.Property(x => x.Slug).HasMaxLength(40).IsRequired();
            b.Property(x => x.Nombre).HasMaxLength(150).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(600);
            b.Property(x => x.CreadoPorNombre).HasMaxLength(150);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasOne(x => x.Categoria).WithMany().HasForeignKey(x => x.CategoriaId).OnDelete(DeleteBehavior.SetNull);
            b.HasIndex(x => new { x.TenantId, x.Slug }).IsUnique().HasFilter("archivado_en IS NULL")
                .HasDatabaseName("ux_cerebros_slug");
            b.HasIndex(x => new { x.TenantId, x.PlantillaOrigenId });
        });

        modelBuilder.Entity<CerebroNota>(b =>
        {
            b.ToTable("cerebro_notas");
            b.Property(x => x.Titulo).HasMaxLength(200).IsRequired();
            b.Property(x => x.TituloClave).HasMaxLength(200).IsRequired();
            b.Property(x => x.Cuerpo).HasColumnType("text").IsRequired();
            b.Property(x => x.AutorNombre).HasMaxLength(150);
            b.Property(x => x.ActualizadoPorNombre).HasMaxLength(150);
            b.Property(x => x.ImportadoDe).HasMaxLength(500);
            b.Property(x => x.Carpeta).HasMaxLength(300);
            b.Property(x => x.Version).IsConcurrencyToken();
            b.HasOne(x => x.Cerebro).WithMany().HasForeignKey(x => x.CerebroId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CerebroId, x.TituloClave }).IsUnique().HasFilter("archivado_en IS NULL")
                .HasDatabaseName("ux_cerebro_notas_titulo");
            b.HasIndex(x => new { x.TenantId, x.CerebroId });
        });

        modelBuilder.Entity<CerebroNotaEnlace>(b =>
        {
            b.ToTable("cerebro_nota_enlaces");
            b.Property(x => x.TipoDestino).HasMaxLength(20).IsRequired();
            b.Property(x => x.ClaveDestino).HasMaxLength(200).IsRequired();
            b.Property(x => x.Etiqueta).HasMaxLength(200);
            b.HasOne(x => x.NotaOrigen).WithMany().HasForeignKey(x => x.NotaOrigenId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.CerebroId, x.TipoDestino, x.ClaveDestino });
        });

        modelBuilder.Entity<CerebroNotaVersion>(b =>
        {
            b.ToTable("cerebro_nota_versiones");
            b.Property(x => x.Titulo).HasMaxLength(200).IsRequired();
            b.Property(x => x.Cuerpo).HasColumnType("text").IsRequired();
            b.Property(x => x.EscritaPorNombre).HasMaxLength(150);
            b.Property(x => x.ReemplazadaPorNombre).HasMaxLength(150);
            b.Property(x => x.Origen).HasMaxLength(20).IsRequired();
            b.Property(x => x.Motivo).HasMaxLength(500);
            b.HasOne(x => x.Nota).WithMany().HasForeignKey(x => x.NotaId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.NotaId, x.Version }).IsUnique().HasDatabaseName("ux_cerebro_nota_versiones_nota_version");
            b.HasIndex(x => x.TenantId);
        });

        modelBuilder.Entity<CerebroAdjunto>(b =>
        {
            b.ToTable("cerebro_adjuntos");
            b.Property(x => x.Nombre).HasMaxLength(200).IsRequired();
            b.Property(x => x.TipoMime).HasMaxLength(100).IsRequired();
            b.Property(x => x.Contenido).HasColumnType("bytea").IsRequired();
            b.HasOne(x => x.Cerebro).WithMany().HasForeignKey(x => x.CerebroId).OnDelete(DeleteBehavior.Restrict);
            b.HasIndex(x => new { x.CerebroId, x.Nombre }).IsUnique().HasDatabaseName("ux_cerebro_adjuntos_nombre");
            b.HasIndex(x => x.TenantId);
        });

        modelBuilder.Entity<AiAgentCerebro>(b =>
        {
            b.ToTable("ai_agent_cerebros");
            b.Property(x => x.Modo).HasMaxLength(20).IsRequired().HasDefaultValue(AiAgentCerebroModos.Contexto);
            b.Property(x => x.MaxTokensContexto).HasDefaultValue(6000);
            b.HasOne(x => x.Agent).WithMany().HasForeignKey(x => x.AgentId).OnDelete(DeleteBehavior.Cascade);
            b.HasOne(x => x.Cerebro).WithMany().HasForeignKey(x => x.CerebroId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.AgentId, x.CerebroId }).IsUnique().HasDatabaseName("ux_ai_agent_cerebros_agente_cerebro");
            b.HasIndex(x => new { x.TenantId, x.AgentId, x.Orden });
        });

        // Plataforma (sin tenant): las cura el Super Admin.
        modelBuilder.Entity<CerebroPlantilla>(b =>
        {
            b.ToTable("cerebro_plantillas");
            b.Property(x => x.Nombre).HasMaxLength(150).IsRequired();
            b.Property(x => x.Descripcion).HasMaxLength(600);
            b.Property(x => x.CategoriaNombre).HasMaxLength(80);
            b.Property(x => x.CategoriaColor).HasMaxLength(9);
            b.Property(x => x.DestinoModo).HasMaxLength(20).IsRequired();
            b.Property(x => x.DestinoIdsJson).HasColumnType("text");
            b.Property(x => x.TemaGuia).HasMaxLength(40);
        });

        modelBuilder.Entity<CerebroPlantillaNota>(b =>
        {
            b.ToTable("cerebro_plantilla_notas");
            b.Property(x => x.Titulo).HasMaxLength(200).IsRequired();
            b.Property(x => x.TituloClave).HasMaxLength(200).IsRequired();
            b.Property(x => x.Cuerpo).HasColumnType("text").IsRequired();
            b.HasOne(x => x.Plantilla).WithMany(x => x.Notas).HasForeignKey(x => x.PlantillaId).OnDelete(DeleteBehavior.Cascade);
            b.HasIndex(x => new { x.PlantillaId, x.TituloClave }).IsUnique().HasDatabaseName("ux_cerebro_plantilla_notas_titulo");
        });
    }

    private void ApplyTenantQueryFilters(ModelBuilder modelBuilder)
    {
        var applyMethod = typeof(VisalDbContext)
            .GetMethod(nameof(ApplyTenantFilter), BindingFlags.NonPublic | BindingFlags.Instance)!;

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(ITenantScoped).IsAssignableFrom(entityType.ClrType))
            {
                applyMethod.MakeGenericMethod(entityType.ClrType).Invoke(this, [modelBuilder]);
            }
        }
    }

    private void ApplyTenantFilter<TEntity>(ModelBuilder modelBuilder)
        where TEntity : class, ITenantScoped
    {
        // Fail-closed: si no hay tenant activo, TenantId del contexto es null y no devuelve filas.
        modelBuilder.Entity<TEntity>().HasQueryFilter(e => e.TenantId == _tenantContext.TenantId);
    }
}
