using Visal.Domain.Common;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 2: protocolo de triaje versionado POR SEDE (SucursalId null = default del tenant, ADR-001
/// seccion 4). Una version usada nunca se edita: se crea otra. El ciclo lo gobierna <see cref="ProtocoloEstado"/> y
/// la aprobacion la hace IAprobacionClinicaService (ambito "triaje.protocolo"). Estado menor que Aprobado = no
/// usable en produccion. "Activo" = Estado == ProtocoloEstado.Activo (una sola por sede y poblacion).
/// </summary>
public class ProtocoloTriajeVersion : TenantEntity, IVersionClinicaAprobable
{
    public Guid? SucursalId { get; set; }
    public Sucursal? Sucursal { get; set; }
    /// <summary>"SET", "ESI", "MTS", "PROPIO-VISAL".</summary>
    public string Codigo { get; set; } = null!;
    public int Version { get; set; }
    public string Nombre { get; set; } = null!;
    public PoblacionTriaje Poblacion { get; set; }

    /// <summary>Formulario del motor (tipo TRIAJE) con el que se capturan signos, dolor, discriminadores y motivo.</summary>
    public Guid FormDefinitionId { get; set; }
    public FormDefinition? FormDefinition { get; set; }

    /// <summary>Reglas de calculo del nivel y parametros por nivel (doc 3 seccion 2.1). Lo evalua TriajeRuleEngine.</summary>
    public string DefinicionJson { get; set; } = "{}";

    public ProtocoloEstado Estado { get; set; } = ProtocoloEstado.Borrador;
    /// <summary>Se fija al pasar a Activo.</summary>
    public DateTimeOffset? VigenteDesde { get; set; }
    /// <summary>Se fija al pasar a Retirado.</summary>
    public DateTimeOffset? VigenteHasta { get; set; }

    /// <summary>FK TenantUser; lo escribe el servicio de aprobacion, nunca la UI.</summary>
    public Guid? AprobadoPorUsuarioId { get; set; }
    public TenantUser? AprobadoPorUsuario { get; set; }
    public DateTimeOffset? AprobadoEn { get; set; }
    /// <summary>Acta en IUploadStorage.</summary>
    public string? EvidenciaAprobacionUrl { get; set; }
    public string? Notas { get; set; }
    /// <summary>true para SET/ESI de fabrica (nacen Borrador).</summary>
    public bool EsSeed { get; set; }
}

public enum PoblacionTriaje { General = 0, Adulto = 1, Pediatria = 2, Obstetricia = 3, Trauma = 4 }
