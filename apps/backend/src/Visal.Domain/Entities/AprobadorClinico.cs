using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 2.2 (ADR-001 seccion 3), COMPARTIDA con Capa 9+: quien aprueba protocolos, politicas y
/// checklists clinicos, por ambito y sede. SucursalId null = aprueba en todas las sedes del tenant.
/// </summary>
public class AprobadorClinico : TenantEntity
{
    public Guid? SucursalId { get; set; }
    public Sucursal? Sucursal { get; set; }
    /// <summary>FK TenantUser.</summary>
    public Guid UsuarioId { get; set; }
    public TenantUser? Usuario { get; set; }
    /// <summary>Catalogo string por tenant: "triaje.protocolo", "urgencias.policy", "hospitalizacion.policy",
    /// "hospitalizacion.checklist_egreso", "formulario.clinico".</summary>
    public string Ambito { get; set; } = null!;
    /// <summary>Texto para el acta ("Director medico", "Jefe de enfermeria").</summary>
    public string? Cargo { get; set; }
    public bool Activo { get; set; } = true;
}
