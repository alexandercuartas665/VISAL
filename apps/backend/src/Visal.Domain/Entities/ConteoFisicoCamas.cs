using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 8 (D13): conteo fisico de camas por turno contra lo que dice el sistema. Una discrepancia solo
/// se resuelve con una accion trazable; la ocupacion nunca se edita a mano.
/// </summary>
public class ConteoFisicoCamas : TenantEntity
{
    public Guid UnidadLocationId { get; set; }
    /// <summary>Nombre del turno segun policy.TurnosJson.</summary>
    public string Turno { get; set; } = null!;
    public DateOnly Fecha { get; set; }
    public DateTimeOffset IniciadoEn { get; set; }
    public DateTimeOffset? CerradoEn { get; set; }
    public Guid RealizadoPorUsuarioId { get; set; }
    public string ItemsJson { get; set; } = "[]";
    public int TotalCamas { get; set; }
    /// <summary>Calculado al cerrar.</summary>
    public int Discrepancias { get; set; }
    public string? ResolucionJson { get; set; }
    /// <summary>false mientras haya discrepancias sin accion.</summary>
    public bool Resuelto { get; set; }
    public Guid? AlertaId { get; set; }
}
