using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 3: una valoracion de triaje (inicial, reevaluacion u override). Append-only: nunca se edita.
/// Un override copia las respuestas del previo, deja NivelCalculado y cambia solo NivelFinal con motivo.
/// </summary>
public class Triaje : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }
    public Guid ProtocoloVersionId { get; set; }
    public ProtocoloTriajeVersion? ProtocoloVersion { get; set; }

    /// <summary>1 = inicial, 2.. = reevaluaciones.</summary>
    public int Secuencia { get; set; }
    /// <summary>Encadena reevaluaciones.</summary>
    public Guid? TriajePrevioId { get; set; }
    public TriajeTipo Tipo { get; set; }

    /// <summary>Respuestas del FormDefinition TRIAJE (jsonb). Fuente para recalcular y auditar.</summary>
    public string RespuestasJson { get; set; } = "{}";

    /// <summary>Lo que dijo el motor.</summary>
    public int NivelCalculado { get; set; }
    /// <summary>Ids + etiquetas de las reglas que aplicaron.</summary>
    public string ReglasDisparadasJson { get; set; } = "[]";
    /// <summary>Lo que quedo (igual al calculado salvo override).</summary>
    public int NivelFinal { get; set; }
    public bool EsOverride { get; set; }
    /// <summary>Obligatorio si EsOverride.</summary>
    public string? OverrideMotivo { get; set; }
    /// <summary>Doble validacion opcional (policy).</summary>
    public Guid? OverrideAutorizadoPorUsuarioId { get; set; }

    /// <summary>Quien valoro.</summary>
    public Guid ProfesionalId { get; set; }
    public Profesional? Profesional { get; set; }
    /// <summary>Hora clinica (editable al registrar, no despues).</summary>
    public DateTimeOffset OcurridoEn { get; set; }

    /// <summary>Copiado del protocolo al momento del triaje.</summary>
    public int TiempoObjetivoMin { get; set; }
    public string? Circuito { get; set; }
    /// <summary>Lo que el motor sugirio activar; no activa nada.</summary>
    public string? CodigosSugeridosJson { get; set; }
}

/// <summary>Abreviado (cierre de la Ola 8, 8G): triaje por colores durante el Desastre; ver TriajeAbreviado.</summary>
public enum TriajeTipo { Inicial = 0, Reevaluacion = 1, Override = 2, Abreviado = 3 }
