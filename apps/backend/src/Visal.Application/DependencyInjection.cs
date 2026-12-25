using Visal.Application.GobiernoClinico;
using Visal.Application.Admin;
using Visal.Application.Auth;
using Visal.Application.Common;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Visal.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // TimeProvider centralizado — permite fakeal en tests sin cambiar produccion.
        services.TryAddSingleton(TimeProvider.System);
        // Ola 6 (RC6a): cache in-memory para services que leen singletons por tenant
        // (RevisionPolicy, y en futuro otras policies). TryAdd para no romper otras
        // pilas que ya registran el suyo (SuperAdmin/Api).
        services.AddMemoryCache();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IMiPerfilService, MiPerfilService>();
        services.AddScoped<IAuditWriter, AuditWriter>();
        services.AddScoped<ITenantAdminService, TenantAdminService>();
        services.AddScoped<IPlanAdminService, PlanAdminService>();
        services.AddScoped<ISubscriptionAdminService, SubscriptionAdminService>();
        services.AddScoped<IPaymentAdminService, PaymentAdminService>();
        services.AddScoped<IPaymentReceiptService, PaymentReceiptService>();
        services.AddScoped<IAuditAdminService, AuditAdminService>();
        services.AddScoped<IWompiConfigService, WompiConfigService>();
        services.AddScoped<IEvolutionMasterConfigService, EvolutionMasterConfigService>();
        services.AddScoped<IAiServerConfigService, AiServerConfigService>();
        services.AddScoped<IWompiWebhookService, WompiWebhookService>();
        services.AddScoped<IWompiCheckoutService, WompiCheckoutService>();
        services.AddScoped<IRecurringBillingService, RecurringBillingService>();
        services.AddScoped<IOnboardingService, OnboardingService>();
        services.AddScoped<ISelfSignupService, SelfSignupService>();
        services.AddScoped<IPasswordResetService, PasswordResetService>();
        services.AddScoped<IGoogleSignInService, GoogleSignInService>();
        services.AddScoped<IPlatformBrandingService, PlatformBrandingService>();
        services.AddScoped<IEmailConfigService, EmailConfigService>();
        services.AddScoped<IGoogleAuthConfigService, GoogleAuthConfigService>();
        services.AddScoped<Tenancy.ITenantUserService, Tenancy.TenantUserService>();
        services.AddScoped<Tenancy.IAdvisorService, Tenancy.AdvisorService>();
        services.AddScoped<Tenancy.IEvolutionConfigService, Tenancy.EvolutionConfigService>();
        services.AddScoped<Tenancy.IWhatsAppLineService, Tenancy.WhatsAppLineService>();
        services.AddScoped<Tenancy.IWhatsAppConnectorService, Tenancy.WhatsAppConnectorService>();
        services.AddScoped<Tenancy.WhatsApp.IHsmTemplateService, Tenancy.WhatsApp.HsmTemplateService>();
        services.AddScoped<Tenancy.WhatsApp.IGupshupConfigService, Tenancy.WhatsApp.GupshupConfigService>();
        services.AddScoped<Tenancy.WhatsApp.IWhatsAppMetricsService, Tenancy.WhatsApp.WhatsAppMetricsService>();
        services.AddScoped<Tenancy.WhatsApp.IWhatsAppTemplateBindingService, Tenancy.WhatsApp.WhatsAppTemplateBindingService>();
        services.AddScoped<Tenancy.Alertas.IAlertaService, Tenancy.Alertas.AlertaService>();
        services.AddScoped<Tenancy.IInformeTerapiasService, Tenancy.InformeTerapiasService>();
        services.AddScoped<Tenancy.Email.INotificacionEmailSender, Tenancy.Email.NotificacionEmailSender>();
        services.AddScoped<Tenancy.Alertas.IAlertaInformeAutoResponder, Tenancy.Alertas.AlertaInformeAutoResponder>();
        services.AddScoped<Voz.IVozLlamadaService, Voz.VozLlamadaService>();
        services.AddScoped<Voz.ISeguimientoIaResolver, Voz.SeguimientoIaResolver>();
        services.AddScoped<Voz.IRetellConfig, Voz.RetellConfig>();
        services.AddScoped<Voz.ITenantVozConfigService, Voz.TenantVozConfigService>();
        services.AddScoped<Tenancy.IPipelineService, Tenancy.PipelineService>();
        services.AddScoped<Tenancy.ILeadService, Tenancy.LeadService>();
        services.AddScoped<Tenancy.ITenantApiService, Tenancy.TenantApiService>();
        services.AddScoped<Tenancy.IFormWebhookService, Tenancy.FormWebhookService>();
        services.AddScoped<Tenancy.IFollowUpTaskService, Tenancy.FollowUpTaskService>();
        services.AddScoped<Tenancy.IChatService, Tenancy.ChatService>();
        services.AddScoped<Tenancy.IMessageTemplateService, Tenancy.MessageTemplateService>();
        services.AddScoped<Tenancy.IFirmaRemotaService, Tenancy.FirmaRemotaService>();
        services.AddScoped<Tenancy.IFirmaResolverService, Tenancy.FirmaResolverService>();
        services.AddScoped<Tenancy.ITipologiaArchivoService, Tenancy.TipologiaArchivoService>();
        services.AddScoped<Tenancy.IDocumentosRequeridosService, Tenancy.DocumentosRequeridosService>();
        services.AddScoped<Tenancy.ICuentaMedicaConfigService, Tenancy.CuentaMedicaConfigService>();
        services.AddScoped<Tenancy.IQuoteTemplateService, Tenancy.QuoteTemplateService>();
        services.AddScoped<Tenancy.ITemplateAssetService, Tenancy.TemplateAssetService>();
        services.AddScoped<Tenancy.IQuoteRenderService, Tenancy.QuoteRenderService>();
        // Broadcaster por defecto (no-op); la app host con SignalR lo reemplaza.
        services.AddScoped<Tenancy.IChatBroadcaster, Tenancy.NoOpChatBroadcaster>();
        services.AddScoped<Tenancy.IWebhookAdminService, Tenancy.WebhookAdminService>();
        // Tunel por defecto (no-op); la app host con cloudflared lo reemplaza por singleton.
        services.AddSingleton<Tenancy.IDevTunnel, Tenancy.NoOpDevTunnel>();
        services.AddScoped<Tenancy.IChatIngestService, Tenancy.ChatIngestService>();
        services.AddScoped<Tenancy.IDashboardService, Tenancy.DashboardService>();
        services.AddScoped<Tenancy.IAiAgentService, Tenancy.AiAgentService>();
        services.AddScoped<Tenancy.IAiUsageService, Tenancy.AiUsageService>();
        services.AddScoped<Tenancy.IAiInferenceService, Tenancy.AiInferenceService>();
        services.AddScoped<Tenancy.IAutorizacionExtractorService, Tenancy.AutorizacionExtractorService>();
        services.AddScoped<Tenancy.ICierrePeriodoService, Tenancy.CierrePeriodoService>();
        // Ingesta de correos -> PQR: procesador (lee buzon + clasifica + crea tarjeta) + ABM de buzones.
        services.AddScoped<Tenancy.Email.IEmailIngestProcessor, Tenancy.Email.EmailIngestProcessor>();
        services.AddScoped<Tenancy.Email.IEmailIngestConfigService, Tenancy.Email.EmailIngestConfigService>();
        services.AddScoped<Tenancy.Email.IPqrEmailReplyService, Tenancy.Email.PqrEmailReplyService>();
        services.AddScoped<Tenancy.Menu.INavMenuConfigService, Tenancy.Menu.NavMenuConfigService>();
        services.AddScoped<Tenancy.IAutomationService, Tenancy.AutomationService>();
        services.AddScoped<Tenancy.IFormDefinitionService, Tenancy.FormDefinitionService>();
        services.AddScoped<Tenancy.IFormDefinitionVersionService, Tenancy.FormDefinitionVersionService>();
        services.AddScoped<Tenancy.IAseguradoraService, Tenancy.AseguradoraService>();
        services.AddScoped<Tenancy.IServicioBulkUpdateService, Tenancy.ServicioBulkUpdateService>();
        services.AddScoped<Tenancy.ITaskBoardService, Tenancy.TaskBoardService>();
        services.AddScoped<Tenancy.ITaskBoardMemberService, Tenancy.TaskBoardMemberService>();
        services.AddScoped<Tenancy.ITaskFieldService, Tenancy.TaskFieldService>();
        services.AddScoped<Tenancy.ITaskBoardColumnPrefService, Tenancy.TaskBoardColumnPrefService>();
        services.AddScoped<Tenancy.IPaqueteService, Tenancy.PaqueteService>();
        services.AddScoped<Tenancy.ICuotaCopagoService, Tenancy.CuotaCopagoService>();
        services.AddScoped<Tenancy.IProfesionalConfigService, Tenancy.ProfesionalConfigService>();
        services.AddScoped<Tenancy.IRolService, Tenancy.RolService>();
        services.AddScoped<Tenancy.ICursoService, Tenancy.CursoService>();
        services.AddScoped<Tenancy.IMiFormacionService, Tenancy.MiFormacionService>();
        services.AddScoped<Tenancy.ISucursalService, Tenancy.SucursalService>();
        services.AddScoped<Tenancy.IPacienteService, Tenancy.PacienteService>();
        services.AddScoped<Tenancy.IPacienteHistorialService, Tenancy.PacienteHistorialService>();
        services.AddScoped<Tenancy.IPacientePruebaService, Tenancy.PacientePruebaService>();
        services.AddScoped<Tenancy.IUsuarioAdminService, Tenancy.UsuarioAdminService>();
        services.AddScoped<Tenancy.IEmpresaSelectorService, Tenancy.EmpresaSelectorService>();
        services.AddScoped<Tenancy.ISedeSelectorService, Tenancy.SedeSelectorService>();
        services.AddScoped<Tenancy.ISedeCatalogoPublicoService, Tenancy.SedeCatalogoPublicoService>();
        services.AddScoped<Tenancy.ICatalogoPacienteService, Tenancy.CatalogoPacienteService>();
        services.AddScoped<Tenancy.IGeografiaService, Tenancy.GeografiaService>();
        services.AddScoped<Tenancy.ICie11Service, Tenancy.Cie11Service>();
        services.AddScoped<Tenancy.IInteroperabilidadConfigService, Tenancy.InteroperabilidadConfigService>();
        services.AddScoped<Tenancy.IRdaBuilderService, Tenancy.RdaBuilderService>();
        services.AddScoped<Tenancy.IRdaConsultaBuilderService, Tenancy.RdaConsultaBuilderService>();
        services.AddScoped<Tenancy.IRdaConsoleService, Tenancy.RdaConsoleService>();
        services.AddScoped<Tenancy.IIhceSenderService, Tenancy.IhceSenderService>();
        services.AddScoped<Tenancy.IRdaReintentoService, Tenancy.RdaReintentoService>();
        services.AddScoped<Tenancy.IAsignacionService, Tenancy.AsignacionService>();
        services.AddScoped<Tenancy.IConfiguracionClinicaService, Tenancy.ConfiguracionClinicaService>();
        services.AddScoped<Tenancy.IAtencionProfesionalService, Tenancy.AtencionProfesionalService>();
        services.AddScoped<Tenancy.IHistoriaClinicaService, Tenancy.HistoriaClinicaService>();
        services.AddScoped<Tenancy.IMedicamentoService, Tenancy.MedicamentoService>();
        services.AddScoped<Tenancy.IDiagnosticoService, Tenancy.DiagnosticoService>();
        services.AddScoped<Tenancy.ICatalogoServicioService, Tenancy.CatalogoServicioService>();
        services.AddScoped<Tenancy.IOrdenExternaService, Tenancy.OrdenExternaService>();
        services.AddScoped<Tenancy.IOrdenMedicamentoService, Tenancy.OrdenMedicamentoService>();
        services.AddScoped<Tenancy.IOrdenMedicamentoPublicaService, Tenancy.OrdenMedicamentoPublicaService>();
        services.AddScoped<Tenancy.IOrdenServicioService, Tenancy.OrdenServicioService>();
        services.AddScoped<Tenancy.IInsumoService, Tenancy.InsumoService>();
        services.AddScoped<Tenancy.ISuministroMedicamentoService, Tenancy.SuministroMedicamentoService>();
        services.AddScoped<Tenancy.ISeguimientoService, Tenancy.SeguimientoService>();
        services.AddScoped<Tenancy.IReporteService, Tenancy.ReporteService>();
        // Constructor de reportes multi-hoja (Capa 13, Ola 1): modelo semantico curado +
        // generador de SQL con aislamiento por tenant + ejecutor multi-hoja.
        services.AddSingleton<Tenancy.Reportes.IReportSemanticModel, Tenancy.Reportes.ReportSemanticModel>();
        services.AddScoped<Tenancy.Reportes.IReporteSqlGenerator, Tenancy.Reportes.ReporteSqlGenerator>();
        services.AddScoped<Tenancy.Reportes.IReportePackService, Tenancy.Reportes.ReportePackService>();
        services.AddScoped<Tenancy.Reportes.IReporteAtencionesFuente, Tenancy.Reportes.ReporteAtencionesFuente>();
        services.AddScoped<Tenancy.Reportes.IReporteMorbilidadFuente, Tenancy.Reportes.ReporteMorbilidadFuente>();
        services.AddScoped<Tenancy.Reportes.IReporteServiciosPrestadosFuente, Tenancy.Reportes.ReporteServiciosPrestadosFuente>();
        services.AddScoped<Tenancy.Reportes.IReportePlantillaPlataformaService, Tenancy.Reportes.ReportePlantillaPlataformaService>();
        services.AddScoped<Tenancy.Reportes.IReporteBuilderService, Tenancy.Reportes.ReporteBuilderService>();
        services.AddScoped<Tenancy.Reportes.IPacienteIngresoService, Tenancy.Reportes.PacienteIngresoService>();
        // Gestor de campos dinamicos de la ficha de paciente (tabs + campos) + su exposicion al CENSO.
        services.AddScoped<Tenancy.CamposDinamicos.IPacienteFichaService, Tenancy.CamposDinamicos.PacienteFichaService>();
        services.AddScoped<Tenancy.CamposDinamicos.IPacienteCampoService, Tenancy.CamposDinamicos.PacienteCampoService>();
        services.AddScoped<Tenancy.CamposDinamicos.IPacienteCampoRigidoService, Tenancy.CamposDinamicos.PacienteCampoRigidoService>();
        services.AddScoped<Tenancy.Reportes.IReporteCamposDinamicos, Tenancy.Reportes.ReporteCamposDinamicos>();
        services.AddScoped<Tenancy.IIncapacidadService, Tenancy.IncapacidadService>();
        services.AddScoped<Tenancy.ICertificacionService, Tenancy.CertificacionService>();
        services.AddScoped<Tenancy.IRemisionService, Tenancy.RemisionService>();
        services.AddScoped<Tenancy.IOrdenesClinicasService, Tenancy.OrdenesClinicasService>();
        services.AddScoped<Tenancy.IHcMarcaErrorService, Tenancy.HcMarcaErrorService>();
        services.AddScoped<Tenancy.IAsistenteIaService, Tenancy.AsistenteIaService>();
        services.AddScoped<Tenancy.IRelacionFormularioService, Tenancy.RelacionFormularioService>();
        services.AddScoped<Tenancy.Forms.IHistoriaPrefillService, Tenancy.Forms.HistoriaPrefillService>();
        services.AddScoped<Tenancy.Forms.IBarthelDenormalizador, Tenancy.Forms.BarthelDenormalizador>();
        services.AddScoped<Tenancy.IEscalaService, Tenancy.EscalaService>();
        services.AddScoped<Tenancy.IDocumentoHcService, Tenancy.DocumentoHcService>();
        services.AddScoped<Tenancy.INotaMedicaService, Tenancy.NotaMedicaService>();
        // Notas de trabajo sobre documentos del paciente (task ADM2). Append-only, archivable.
        services.AddScoped<Tenancy.IDocumentoNotaService, Tenancy.DocumentoNotaService>();
        services.AddScoped<Tenancy.IHcMenuConfigService, Tenancy.HcMenuConfigService>();
        services.AddScoped<Tenancy.ICatalogoTipoServicioService, Tenancy.CatalogoTipoServicioService>();
        services.AddScoped<Tenancy.IExcepcionCierreService, Tenancy.ExcepcionCierreService>();
        services.AddScoped<Tenancy.IAutorizacionTokenService, Tenancy.AutorizacionTokenService>();
        services.AddScoped<Tenancy.IAtencionColumnaConfigService, Tenancy.AtencionColumnaConfigService>();
        services.AddScoped<Tenancy.IAtencionOrdenService, Tenancy.AtencionOrdenService>();
        services.AddScoped<Tenancy.Turnos.ITurnoProgramacionService, Tenancy.Turnos.TurnoProgramacionService>();
        services.AddScoped<Tenancy.Turnos.ITipoTurnoService, Tenancy.Turnos.TipoTurnoService>();
        // Agendas (Ola 1): plantillas de agenda reutilizables.
        services.AddScoped<Tenancy.Agendas.IPlantillaAgendaService, Tenancy.Agendas.PlantillaAgendaService>();
        // Agendas (Ola 2): agenda propia por profesional (importada de una plantilla).
        services.AddScoped<Tenancy.Agendas.IAgendaProfesionalService, Tenancy.Agendas.AgendaProfesionalService>();
        // Agendas (Ola 3): festivos de Colombia (calculador puro) + calendario por sede.
        services.AddSingleton<Tenancy.Agendas.IFestivosColombiaService, Tenancy.Agendas.FestivosColombiaService>();
        services.AddScoped<Tenancy.Agendas.ICalendarioService, Tenancy.Agendas.CalendarioService>();
        // Agendas (Ola 4): novedades por profesional (vacaciones/incapacidad/permiso).
        services.AddScoped<Tenancy.Agendas.INovedadProfesionalService, Tenancy.Agendas.NovedadProfesionalService>();
        // Agendas: servicios que presta cada profesional (vinculo explicito al catalogo).
        services.AddScoped<Tenancy.Agendas.IProfesionalServicioService, Tenancy.Agendas.ProfesionalServicioService>();
        // Agendas (asignacion): explorador de disponibilidad por agenda (solo lectura).
        services.AddScoped<Tenancy.Agendas.IAsignacionAgendasService, Tenancy.Agendas.AsignacionAgendasService>();
        // Recepcion intramural: llegadas + reprogramacion.
        services.AddScoped<Tenancy.Agendas.IRecepcionService, Tenancy.Agendas.RecepcionService>();
        services.AddScoped<Tenancy.ITenantBrandingPublicoService, Tenancy.TenantBrandingPublicoService>();
        // Facturacion — motor generico de snapshots + builders por tipo.
        services.AddScoped<Facturacion.IFacturacionSnapshotService, Facturacion.FacturacionSnapshotService>();
        services.AddScoped<Facturacion.ISnapshotColumnaConfigService, Facturacion.SnapshotColumnaConfigService>();
        services.AddScoped<Facturacion.Selectors.IRelacionFacturasSelector, Facturacion.Selectors.RelacionFacturasSelector>();
        services.AddScoped<Facturacion.ISnapshotBuilder, Facturacion.Builders.SnapshotRelacionFacturasBuilder>();
        // RIPS JSON — Resolucion 2275 de 2023. R1 emite el esqueleto; olas R2-R6 completan.
        services.AddScoped<Facturacion.Rips.IRipsJsonBuilder, Facturacion.Rips.RipsJsonBuilder>();
        // Revision Clinica (Capa 08) — motor del ciclo con bitacora append-only.
        services.AddScoped<Revision.IRevisionClinicaService, Revision.RevisionClinicaService>();
        // Fase 8.1 - Episodio + Location (contexto corto por operacion + sobrecargas con db, D16).
        services.AddScoped<Episodios.ILocationService, Episodios.LocationService>();
        services.AddScoped<Episodios.IEpisodioNumeroService, Episodios.EpisodioNumeroService>();
        services.AddScoped<Episodios.IEpisodioUbicacionService, Episodios.EpisodioUbicacionService>();
        services.AddScoped<Episodios.IEpisodioService, Episodios.EpisodioService>();
        services.AddScoped<Episodios.IEpisodiosDomiciliariosCierreService, Episodios.EpisodiosDomiciliariosCierreService>();
        // Tablero Kanban + tab Archivo del modulo /ordenes (Ola 2).
        services.AddScoped<Revision.IRevisionKanbanService, Revision.RevisionKanbanService>();
        // Policy singleton por tenant que controla el trigger automatico (Ola 4).
        services.AddScoped<Revision.IRevisionPolicyService, Revision.RevisionPolicyService>();
        // Capa 20 Ola 1 - acceso clinico: auditoria de lectura, relacion asistencial, guard (modo observacion) y politica.
        // IClinicalAccessOrigen: Null aqui; la capa web lo reemplaza por el que lee IP/correlation de la peticion.
        services.TryAddScoped<Plataforma.Acceso.IClinicalAccessOrigen, Plataforma.Acceso.NullClinicalAccessOrigen>();
        services.AddScoped<Plataforma.Acceso.IPoliticaAccesoClinicoService, Plataforma.Acceso.PoliticaAccesoClinicoService>();
        services.AddScoped<Plataforma.Acceso.IRelacionAsistencialResolver, Plataforma.Acceso.RelacionAsistencialResolver>();
        services.AddScoped<Plataforma.Acceso.IClinicalAccessGuard, Plataforma.Acceso.ClinicalAccessGuard>();
        services.AddScoped<Plataforma.Acceso.IClinicalReadAuditor, Plataforma.Acceso.ClinicalReadAuditor>();
        services.AddScoped<Plataforma.Acceso.IAuditLecturaConsultaService, Plataforma.Acceso.AuditLecturaConsultaService>();
        // H2 (AE-8): el aviso al Owner sale en segundo plano; el envio real lo hace EmailPlataformaAlertNotifier en su scope.
        services.AddScoped<Plataforma.Acceso.EmailPlataformaAlertNotifier>();
        services.AddScoped<Plataforma.Acceso.IPlataformaAlertNotifier, Plataforma.Acceso.PlataformaAlertNotifierEnSegundoPlano>();
        services.AddScoped<Plataforma.Acceso.IAccesoEmergenciaService, Plataforma.Acceso.AccesoEmergenciaService>();

        // Capa 8 Ola 2: gobierno de aprobacion clinica (COMPARTIDO con Capas 9+, ADR-001 seccion 3) y configuracion de urgencias.
        services.AddSingleton<GobiernoClinico.IAmbitoAprobacionRegistry, GobiernoClinico.AmbitoAprobacionRegistry>();
        services.AddAprobacionAmbito(GobiernoClinico.AmbitosAprobacion.TriajeProtocolo, db => db.ProtocolosTriajeVersion);
        services.AddAprobacionAmbito(GobiernoClinico.AmbitosAprobacion.UrgenciasPolicy, db => db.UrgenciasPolicies);
        // Capa 9. formulario.clinico solo se registra para poder nombrar aprobadores: lo aprueba la politica de hospitalizacion.
        services.AddAprobacionAmbito(GobiernoClinico.AmbitosAprobacion.HospitalizacionPolicy, db => db.HospitalizacionPolicies);
        services.AddAprobacionAmbito(GobiernoClinico.AmbitosAprobacion.HospitalizacionChecklistEgreso, db => db.EgresoChecklistVersiones);
        services.AddSingleton(new GobiernoClinico.AmbitoAprobacion(GobiernoClinico.AmbitosAprobacion.FormularioClinico,
            (_, _, _) => Task.FromResult<Visal.Domain.GobiernoClinico.IVersionClinicaAprobable?>(null)));
        services.AddScoped<Hospitalizacion.IHospitalizacionPolicyService, Hospitalizacion.HospitalizacionPolicyService>();
        // Capa 9 Ola 3: solicitudes de ingreso, estancia y mapa de camas. El cierre de solicitudes tambien lo usa el egreso de urgencias.
        services.AddScoped<Hospitalizacion.SolicitudIngresoCierre>();
        services.AddScoped<Hospitalizacion.ISolicitudIngresoCierre>(sp => sp.GetRequiredService<Hospitalizacion.SolicitudIngresoCierre>());
        services.AddScoped<Urgencias.IUrgenciasCierreHook>(sp => sp.GetRequiredService<Hospitalizacion.SolicitudIngresoCierre>());
        services.AddScoped<Episodios.IReconciliacionNnListener, Hospitalizacion.SolicitudIngresoReconciliacion>();
        services.AddScoped<Hospitalizacion.ISolicitudIngresoService, Hospitalizacion.SolicitudIngresoService>();
        services.AddScoped<Hospitalizacion.IHospitalizacionService, Hospitalizacion.HospitalizacionService>();
        services.AddScoped<Hospitalizacion.IHospitalizacionTableroService, Hospitalizacion.HospitalizacionTableroService>();
        services.AddScoped<Hospitalizacion.IHospitalizacionKpiService, Hospitalizacion.HospitalizacionKpiService>();
        services.AddScoped<Hospitalizacion.IHospitalizacionEstanciaService, Hospitalizacion.HospitalizacionEstanciaService>();
        services.AddScoped<Hospitalizacion.IPlanCuidadoService, Hospitalizacion.PlanCuidadoService>();
        services.AddScoped<Hospitalizacion.IInterconsultaService, Hospitalizacion.InterconsultaService>();
        services.AddScoped<Hospitalizacion.IPermisoSalidaService, Hospitalizacion.PermisoSalidaService>();
        // Ola 6: egreso en tres hitos. El concreto se registra aparte porque el no retorno del permiso usa su salida interna.
        services.AddScoped<Hospitalizacion.EgresoHospitalarioService>();
        services.AddScoped<Hospitalizacion.IEgresoHospitalarioService>(sp => sp.GetRequiredService<Hospitalizacion.EgresoHospitalarioService>());
        services.AddScoped<Hospitalizacion.IHospitalizacionEgresoListener, Hospitalizacion.HospitalizacionEgresoLoggerListener>();
        services.AddScoped<Hospitalizacion.IHospitalizacionAltaNotifier, Hospitalizacion.HospitalizacionAltaNotifierWhatsApp>();
        // EpisodioEstanciaCargoSource (D22) NO se registra: ICargoSource de la Capa 17 no existe todavia (nota en el doc 6 y prueba que lo fija).
        services.AddScoped<Hospitalizacion.IHospitalizacionVencimientosService, Hospitalizacion.HospitalizacionVencimientosService>();
        services.AddScoped<Hospitalizacion.ITareaLimpiezaService, Hospitalizacion.TareaLimpiezaService>();
        services.AddScoped<Hospitalizacion.IConteoFisicoService, Hospitalizacion.ConteoFisicoService>();
        services.AddScoped<Hospitalizacion.IHospitalizacionAccesoClinicoService, Hospitalizacion.HospitalizacionAccesoClinicoService>();
        services.AddScoped<GobiernoClinico.IUsuarioTenantActual, GobiernoClinico.UsuarioTenantActual>();
        services.AddScoped<GobiernoClinico.IAprobacionClinicaService, GobiernoClinico.AprobacionClinicaService>();
        services.AddScoped<GobiernoClinico.IAprobadorClinicoService, GobiernoClinico.AprobadorClinicoService>();
        services.AddScoped<Urgencias.IUrgenciasPolicyService, Urgencias.UrgenciasPolicyService>();
        services.AddScoped<Urgencias.IProtocoloTriajeService, Urgencias.ProtocoloTriajeService>();
        services.AddScoped<Urgencias.ICodigoActivacionService, Urgencias.CodigoActivacionService>();
        // Capa 8 Ola 5A (F5) / Ola 8D (U14, P5): notificacion WhatsApp real de codigos, en segundo plano y best-effort.
        services.AddScoped<Urgencias.ICodigoActivacionNotifier, Urgencias.CodigoActivacionNotifierWhatsApp>();
        // Capa 8 Ola 5A (F6, F10): saturacion de la unidad.
        services.AddScoped<Urgencias.ISaturacionService, Urgencias.SaturacionService>();
        // Capa 8 Ola 3A: episodio de urgencias (prealerta, llegada, box, NN) y tablero, sobre la Fase 8.1.
        services.AddScoped<Urgencias.IUrgenciasEpisodioService, Urgencias.UrgenciasEpisodioService>();
        services.AddScoped<Urgencias.IUrgenciasTableroService, Urgencias.UrgenciasTableroService>();
        services.AddScoped<Urgencias.IUrgenciasKpiService, Urgencias.UrgenciasKpiService>();
        services.AddScoped<Urgencias.ITriajeConcordanciaService, Urgencias.TriajeConcordanciaService>();   // Ola 8E (U12)
        // Capa 8 Ola 8A (item 11): guard de la Capa 20 y lectura auditada al abrir el episodio.
        services.AddScoped<Urgencias.IUrgenciasAccesoClinicoService, Urgencias.UrgenciasAccesoClinicoService>();
        // Capa 8 Ola 6A (D13): gancho de egreso; implementacion minima de log (Capas 9, 16 y 17 suman los suyos).
        services.AddScoped<Urgencias.IUrgenciasEgresoListener, Urgencias.UrgenciasEgresoLoggerListener>();
        // Capa 8 Ola 4A: alertas clinicas COMPARTIDAS (D7, C15), triaje y vencimientos (lo usa UrgenciasVencimientosWorker).
        services.AddScoped<AlertasClinicas.IAlertaClinicaService, AlertasClinicas.AlertaClinicaService>();
        services.AddScoped<Urgencias.ITriajeService, Urgencias.TriajeService>();
        services.AddScoped<Urgencias.IUrgenciasVencimientosService, Urgencias.UrgenciasVencimientosService>();
        // Tools MCP de solo lectura para el agente REVISOR CLINICO IA (Ola 5).
        services.AddScoped<Revision.Ia.IRevisionMcpToolsService, Revision.Ia.RevisionMcpToolsService>();
        // Orquestador del agente REVISOR CLINICO IA (Ola 5).
        services.AddScoped<Revision.Ia.IPreRevisionIaService, Revision.Ia.PreRevisionIaService>();
        // IMP-72: bitacora del auditor IA (modulo + API de solo lectura).
        services.AddScoped<Revision.Bitacora.IBitacoraIaService, Revision.Bitacora.BitacoraIaService>();
        // IMP-146: servidor MCP de VISAL (tokens personales + herramientas de Formularios y Snapshots).
        services.AddScoped<Mcp.IMcpTokenService, Mcp.McpTokenService>();
        services.AddScoped<Mcp.IVisalMcpToolset, Mcp.VisalMcpToolset>();
        // Metricas del dashboard Kanban de /ordenes (Ola 7 RC7a).
        services.AddScoped<Revision.IRevisionDashboardService, Revision.RevisionDashboardService>();
        // Notificador WA al profesional cuando su HC es rechazada (Ola 8 RC8c).
        services.AddScoped<Revision.IRevisionRechazoNotifier, Revision.RevisionRechazoNotifier>();
        // Cerebros (bases de conocimiento tipo Obsidian, portado de ECOREX): catalogo + notas/adjuntos/vault.
        services.AddScoped<Cerebros.ICerebroService, Cerebros.CerebroService>();
        services.AddScoped<Cerebros.ICerebroNotasService, Cerebros.CerebroNotasService>();
        // Cerebros plantilla de PLATAFORMA (Super Admin): CRUD, importar vault y publicar (siembra/sincroniza por agencia).
        services.AddScoped<Cerebros.ICerebroPlantillaService, Cerebros.CerebroPlantillaService>();
        // IMP-150: cerebros que consulta cada agente de IA (editor de agentes) + consulta por relevancia (contexto del
        // prompt) y herramientas de busqueda/lectura (agentes y servidor MCP).
        services.AddScoped<Cerebros.IAgenteCerebroService, Cerebros.AgenteCerebroService>();
        services.AddScoped<Cerebros.ICerebroConsultaService, Cerebros.CerebroConsultaService>();
        return services;
    }
}
