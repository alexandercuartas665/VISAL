using Visal.Domain.Common;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;
using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 10 (D21): politica de hospitalizacion por tenant y, opcionalmente, por sede (SucursalId null =
/// default del tenant; resolucion sede, tenant, defaults). Los plazos del worker viven aqui, nunca en C#. Version
/// clinica gobernada (ambito "hospitalizacion.policy"). Las combinaciones las valida
/// <c>Visal.Domain.Hospitalizacion.HospitalizacionPolicyValidator</c>.
/// </summary>
public class HospitalizacionPolicy : TenantEntity, IVersionClinicaAprobable
{
    public Guid? SucursalId { get; set; }
    public Sucursal? Sucursal { get; set; }

    // Gobierno.
    public ProtocoloEstado Estado { get; set; } = ProtocoloEstado.Borrador;
    public Guid? AprobadoPorUsuarioId { get; set; }
    public DateTimeOffset? AprobadoEn { get; set; }
    public string? EvidenciaAprobacionUrl { get; set; }
    /// <summary>true en la fila creada por la migracion o el seeder.</summary>
    public bool EsSeed { get; set; }

    /// <summary>Interruptor por sede (el del ambiente es IHospitalizacionFeature). false = bloquea ingresos reales.</summary>
    public bool HabilitadoProduccion { get; set; }
    /// <summary>{"ocupacionP75Pct":{"objetivoMin":75,"objetivoMax":90,"alertaMax":95,"alertaMin":50},...}.</summary>
    public string KpiUmbralesJson { get; set; } = "{}";

    // Plazos del worker (doc 4 seccion 4).
    public int HorasPlanCuidadoVencido { get; set; } = 48;
    public int HorasEpicrisisVencida { get; set; } = 24;
    /// <summary>Objetivo p75 de limpieza; LimpiezaAlertaMin es el umbral de la alerta.</summary>
    public int MinutosLimpiezaVencida { get; set; } = 60;
    public int HorasCierreAdministrativoVencido { get; set; } = 48;
    public int HorasAvisoAutorizacionVence { get; set; } = 24;
    public int MinutosConteoFisicoTrasTurno { get; set; } = 60;
    /// <summary>Hora local del reporte diario; null = desactivado.</summary>
    public TimeOnly? HoraReporteDiario { get; set; } = new(7, 0);

    // Plazos por sede de la decision 5.
    /// <summary>Horas que se muestra la marca de caida reciente (D33).</summary>
    public int CaidaRecienteHoras { get; set; } = HospitalizacionPlazos.CaidaRecienteHoras;
    /// <summary>Horas que dura la reserva de una cohorte (D37).</summary>
    public int ReservaCohorteHoras { get; set; } = HospitalizacionPlazos.ReservaCohorteHoras;
    /// <summary>Retraso desde el que un fallecimiento exige motivo de registro tardio (D40).</summary>
    public int FallecimientoTardioHoras { get; set; } = HospitalizacionPlazos.FallecimientoTardioHoras;
    /// <summary>Minutos sin recibir un traslado antes de alertar a la unidad destino (D27).</summary>
    public int TrasladoSinRecibirMin { get; set; } = HospitalizacionPlazos.TrasladoSinRecibirMin;
    /// <summary>Desde SolicitudIngreso.CamaAsignadaEn; renovar la reserva reinicia la cuenta.</summary>
    public int ReservaAvisoMin { get; set; } = HospitalizacionPlazos.ReservaAvisoMin;
    /// <summary>Mayor que <see cref="ReservaAvisoMin"/>.</summary>
    public int ReservaLiberaMin { get; set; } = HospitalizacionPlazos.ReservaLiberaMin;

    /// <summary>Que version de cada formato clinico se aprobo (decision 6). Ver <see cref="HospitalizacionFormatos"/>.</summary>
    public string? FormatosAprobadosJson { get; set; }

    // Cola de ingreso.
    public int SolicitudSinCamaAlertaMin { get; set; } = 120;
    /// <summary>Reservada para migrar historicos. Hoy no la usa ningun servicio: nunca permite ingresar en una sede sin habilitar.</summary>
    public bool PermitirIngresoDirectoSinSolicitud { get; set; }
    public bool PermitirContingencia { get; set; } = true;
    public int MaxContingenciaPorUnidad { get; set; } = 2;
    public bool AislamientoBloqueaHermanas { get; set; } = true;
    public bool ExigirPlanCuidadoParaRecibir { get; set; } = true;
    public bool ExigirBrazaleteParaRecibir { get; set; } = true;

    // Estancia.
    public int EstanciaProlongadaDias { get; set; } = 10;
    public int EstanciaCriticaDias { get; set; } = 20;
    public int EvolucionSinRegistroHoras { get; set; } = 24;
    public string InterconsultaObjetivoHorasJson { get; set; } = "{\"Normal\":24,\"Prioritaria\":6,\"Urgente\":1}";
    public bool InterconsultaPermiteRespuestaTexto { get; set; }
    public int PermisoSalidaMaxHoras { get; set; } = 12;
    public bool PermisoSalidaLiberaCama { get; set; }
    public bool PermisoSalidaExigeConsentimiento { get; set; } = true;

    // Limpieza.
    public int LimpiezaAlertaMin { get; set; } = 120;
    public bool LimpiezaRequiereVerificacionEnfermeria { get; set; }
    public string? LimpiezaChecklistJson { get; set; }

    // Egreso.
    public bool ExigirEpicrisisParaSalida { get; set; } = true;
    public bool ExigirCierreHcParaSalida { get; set; }
    /// <summary>true cuando exista la Capa 14.</summary>
    public bool ExigirConciliacionParaSalida { get; set; }
    /// <summary>IMP-152 (D29): el menor que sale sin acudiente exige el documento firmado ademas del codigo. false = solo el codigo.</summary>
    public bool EgresoMenorExigeDocumento { get; set; }
    public int SalidaTrasAltaHoras { get; set; } = 6;
    public string CondicionesEgresoJson { get; set; } = "[\"Mejorado\",\"Igual\",\"Empeorado\",\"Fallecido\"]";
    public bool NotificarAltaWhatsApp { get; set; }

    // Conteo fisico.
    public bool ConteoFisicoPorTurno { get; set; } = true;
    public string TurnosJson { get; set; } = "[{\"nombre\":\"Manana\",\"inicio\":\"07:00\"},{\"nombre\":\"Tarde\",\"inicio\":\"13:00\"},{\"nombre\":\"Noche\",\"inicio\":\"19:00\"}]";

    // Alertas y worker.
    public int EscalarAlertaSinAcuseMin { get; set; } = 15;
    /// <summary>Rol del tenant al que se escala; null = no escala.</summary>
    public Guid? EscalarAlertaARolId { get; set; }
    // Roles del tenant que reciben avisos; null = alerta de la unidad (doc 3 seccion 17.4, igual que en Urgencias).
    public Guid? RolTrabajoSocialId { get; set; }
    public Guid? RolPsiquiatriaId { get; set; }
    public Guid? RolCalidadId { get; set; }
    public Guid? RolDireccionMedicaId { get; set; }
    public Guid? RolComiteInfeccionesId { get; set; }
    public Guid? RolCoordinacionCamasId { get; set; }
    public int WorkerIntervaloSeg { get; set; } = 60;
    public int TableroRefrescoSeg { get; set; } = 15;
    /// <summary>Campos del PLAN_CUIDADO que alimentan RiesgoCaidas y RiesgoUlceras.</summary>
    public string? MapaSignosRiesgoJson { get; set; }
}
