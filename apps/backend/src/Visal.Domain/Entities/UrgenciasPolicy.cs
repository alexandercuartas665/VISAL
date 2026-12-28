using Visal.Domain.Common;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 9 (D11, D16): politica de urgencias por tenant y, opcionalmente, por sede (SucursalId null
/// = default del tenant; resolucion sede -> tenant -> defaults). Toda constante clinica del worker y del tablero y
/// los umbrales de KPI viven aqui, nunca en C#. Version clinica gobernada (ProtocoloEstado, ambito
/// "urgencias.policy"). Las reglas de combinacion las valida <c>UrgenciasPolicyValidator</c>.
/// </summary>
public class UrgenciasPolicy : TenantEntity, IVersionClinicaAprobable
{
    public Guid? SucursalId { get; set; }
    public Sucursal? Sucursal { get; set; }

    // Gobierno (doc 3 seccion 2.2). HabilitadoProduccion = true exige Estado >= Aprobado.
    public ProtocoloEstado Estado { get; set; } = ProtocoloEstado.Borrador;
    public Guid? AprobadoPorUsuarioId { get; set; }
    public DateTimeOffset? AprobadoEn { get; set; }
    public string? EvidenciaAprobacionUrl { get; set; }
    /// <summary>true en la fila creada por la migracion o el seeder.</summary>
    public bool EsSeed { get; set; }

    /// <summary>false hasta que el protocolo de la sede este Activo y esta policy Aprobada. Bloquea triaje con protocolo no aprobado.</summary>
    public bool HabilitadoProduccion { get; set; }
    /// <summary>true solo en dev/piloto para probar seeds. Incompatible con HabilitadoProduccion = true.</summary>
    public bool PermitirProtocoloNoAprobado { get; set; }

    // Constantes del worker y del tablero (doc 4 seccion 4).
    /// <summary>Nivel menor o igual a este valor se considera critico.</summary>
    public int NivelCriticoMax { get; set; } = 2;
    /// <summary>Minutos Triaged sin box para un critico antes de alertar.</summary>
    public int CriticoSinUbicacionMin { get; set; } = 5;
    /// <summary>true = menor numero mas urgente (SET/ESI). Lo usa TriajeRuleEngine via parametro.</summary>
    public bool OrdenNivelesAscendente { get; set; } = true;
    /// <summary>Umbrales objetivo/alerta por indicador: {"llegadaTriajeP75Min":{"objetivo":10,"alerta":15},...}.</summary>
    public string KpiUmbralesJson { get; set; } = "{}";

    public bool OverrideRequiereSegundoUsuario { get; set; }
    public int OverrideMinChars { get; set; } = 10;
    /// <summary>
    /// IMP-152 (D29): el egreso de un menor sin acompanante exige ademas el codigo de Autorizaciones que genera otra persona.
    /// false = como antes (documento firmado, permiso y aviso a la autoridad).
    /// </summary>
    public bool EgresoMenorExigeCodigo { get; set; }
    public int EscalarAlertaSinAcuseMin { get; set; } = 10;
    /// <summary>Rol del tenant al que se escala; null = no escala.</summary>
    public Guid? EscalarAlertaARolId { get; set; }
    public int NnProlongadoHoras { get; set; } = 24;
    public int PrealertaSinLlegadaMin { get; set; } = 60;
    public bool SeguirReevaluandoEnAtencion { get; set; } = false;
    // Umbrales de saturacion (doc 2 seccion 12.5). Propuesta tecnica; el cliente los ajusta.
    public decimal SaturacionAmarillaPct { get; set; } = 70;
    public decimal SaturacionRojaPct { get; set; } = 85;
    public decimal SaturacionNegraPct { get; set; } = 95;
    /// <summary>true = el worker declara niveles; false = solo sugiere.</summary>
    public bool SaturacionAutomatica { get; set; } = false;
    public int WorkerIntervaloSeg { get; set; } = 60;
    /// <summary>Reusa IWhatsAppProvider best-effort.</summary>
    public bool NotificarCodigosWhatsApp { get; set; } = false;
    /// <summary>Checklists por CodigoActivacionTipo.Codigo: { "Sepsis": [ { hito, objetivoMin, obligatorio } ] }.</summary>
    public string? CodigosChecklistJson { get; set; }
    public int TableroRefrescoSeg { get; set; } = 10;
    /// <summary>
    /// Ola 8B-2 (U10, D36, N7): hospitales de red a los que se desvian las ambulancias nuevas con saturacion Negra:
    /// ["nombre", ...], maximo 10, sin repetidos ni vacios, solo nombres (sin telefonos ni datos de paciente). null = sin lista.
    /// </summary>
    public string? HospitalesDesvioJson { get; set; }

    // Ola 8D (U8, U9, U14, U15; condiciones P1-P8 de nivel4). Todos opcionales: null = como antes de la 8D.
    /// <summary>
    /// U8 (D29): minutos maximos de un box reservado por un codigo sobre una prealerta, contados desde el inicio de la
    /// reserva (5 a 240). null = la reserva vence con la prealerta (PrealertaSinLlegadaMin), como en la Ola 5.
    /// </summary>
    public int? ReservaTraumaMin { get; set; }
    /// <summary>U9: rol del tenant que recibe las alertas para Trabajo Social (null = alerta de la unidad).</summary>
    public Guid? RolTrabajoSocialId { get; set; }
    /// <summary>U9: rol del tenant que recibe las alertas para Psiquiatria / salud mental (null = alerta de la unidad).</summary>
    public Guid? RolPsiquiatriaId { get; set; }
    /// <summary>U9: rol del tenant que recibe las alertas para Calidad (null = alerta de la unidad).</summary>
    public Guid? RolCalidadId { get; set; }
    /// <summary>
    /// U14: a quien avisar por WhatsApp cuando se activa un codigo: [{"nombre","telefono","tipos":[...]}], maximo 10;
    /// telefonos del equipo (no del paciente); tipos vacio = todos los codigos. null = sin destinatarios.
    /// </summary>
    public string? CodigosWhatsAppDestinatariosJson { get; set; }
    /// <summary>U15: checklist del protocolo institucional por nivel: {"Amarilla":["..."],"Roja":[...],...}. null = sin checklist.</summary>
    public string? SaturacionChecklistJson { get; set; }

    /// <summary>
    /// R-fix H-R-7 (Q-RF-1, USUARIO 2026-12-07): tipos de profesional (TipoProfesional.Id) que pueden certificar un
    /// fallecimiento en la sede: ["guid", ...]. Nace vacio (sin seed: los tipos son texto libre por tenant). null o vacio
    /// = nadie certifica: el selector avisa y el cierre por fallecimiento se rechaza (fail-closed).
    /// </summary>
    public string? CertificantesTiposJson { get; set; }
}
