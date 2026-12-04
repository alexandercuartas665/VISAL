using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 6: alerta clinica COMPARTIDA (la construye Urgencias; la reusan Capas 9, 10, 12, 13, 14,
/// 18). Tipo es un codigo string por modulo (sin migracion para tipos nuevos); Modulo dice quien la emitio.
/// Idempotencia en el servicio (CrearSiNoExisteAsync: alerta abierta del mismo Modulo + Tipo + EpisodioId
/// (+ ReferenciaId)). No agregar campos fuera del doc 3 seccion 6.
/// </summary>
public class AlertaClinica : TenantEntity
{
    public AlertaModulo Modulo { get; set; }
    /// <summary>Codigo por modulo. Urgencias: <see cref="Visal.Domain.Urgencias.UrgenciasAlertaTipos"/>.</summary>
    public string Tipo { get; set; } = null!;
    /// <summary>null en alertas de unidad (saturacion).</summary>
    public Guid? EpisodioId { get; set; }
    /// <summary>Util para alertas sin episodio (laboratorio ambulatorio).</summary>
    public Guid? PacienteId { get; set; }
    public Guid? UnidadLocationId { get; set; }
    /// <summary>Id de la entidad origen (ReevaluacionProgramada, ResultadoLaboratorio, etc.).</summary>
    public Guid? ReferenciaId { get; set; }
    /// <summary>Nombre de la entidad origen.</summary>
    public string? ReferenciaTipo { get; set; }
    public AlertaSeveridad Severidad { get; set; }
    public string Titulo { get; set; } = null!;
    public string? Detalle { get; set; }
    /// <summary>Ids relacionados, minutos excedidos, valor critico, etc.</summary>
    public string? PayloadJson { get; set; }
    public DateTimeOffset CreadaEn { get; set; }
    public AlertaEstado Estado { get; set; } = AlertaEstado.Abierta;
    /// <summary>Rol que debe acusar.</summary>
    public string? DestinatarioRol { get; set; }
    public Guid? DestinatarioUsuarioId { get; set; }
    public Guid? AcusadaPorUsuarioId { get; set; }
    public DateTimeOffset? AcusadaEn { get; set; }
    public string? AcuseNota { get; set; }
    /// <summary>Worker: sin acuse en N min.</summary>
    public DateTimeOffset? EscaladaEn { get; set; }
    /// <summary>Rol/usuario destino del escalamiento.</summary>
    public string? EscaladaA { get; set; }
    public DateTimeOffset? CerradaEn { get; set; }
    public string? CerradaMotivo { get; set; }
}

/// <summary>Facturacion = Capa 17, Plataforma = Capa 20, Esterilizacion = Capa 15. Agregar valores siempre al final.</summary>
public enum AlertaModulo { Urgencias = 0, Hospitalizacion = 1, Uci = 2, Laboratorio = 3, Imagenologia = 4, Farmacia = 5, Calidad = 6, Quirofanos = 7, Referencia = 8, Facturacion = 9, Plataforma = 10, Esterilizacion = 11 }

public enum AlertaSeveridad { Info = 0, Advertencia = 1, Critica = 2 }

public enum AlertaEstado { Abierta = 0, Acusada = 1, Escalada = 2, Cerrada = 3 }
