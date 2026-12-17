using Visal.Domain.Common;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 10.1 (D21, HOS-PA-05): checklist de egreso versionado por sede y servicio, con el ciclo
/// <see cref="ProtocoloEstado"/> (ambito "hospitalizacion.checklist_egreso"). Una sola version Activo por sede y
/// servicio. Una version usada por algun egreso es inmutable: se crea otra.
/// </summary>
public class EgresoChecklistVersion : TenantEntity, IVersionClinicaAprobable
{
    /// <summary>null = default del tenant.</summary>
    public Guid? SucursalId { get; set; }
    public Sucursal? Sucursal { get; set; }
    public int Version { get; set; }
    public string Nombre { get; set; } = null!;
    /// <summary>null = todos los servicios.</summary>
    public string? ServicioTratante { get; set; }
    /// <summary>[{"clave","etiqueta","obligatorio","automatico"}] (doc 3 seccion 10.2).</summary>
    public string ItemsJson { get; set; } = "[]";
    public ProtocoloEstado Estado { get; set; } = ProtocoloEstado.Borrador;
    public DateTimeOffset? VigenteDesde { get; set; }
    public DateTimeOffset? VigenteHasta { get; set; }
    /// <summary>FK TenantUser; lo escribe el servicio de aprobacion, nunca la UI.</summary>
    public Guid? AprobadoPorUsuarioId { get; set; }
    public DateTimeOffset? AprobadoEn { get; set; }
    public string? EvidenciaAprobacionUrl { get; set; }
    public string? Notas { get; set; }
    public bool EsSeed { get; set; }
}
