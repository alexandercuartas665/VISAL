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
}
