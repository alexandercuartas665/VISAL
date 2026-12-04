using Visal.Domain.Enums;

namespace Visal.Domain.GobiernoClinico;

/// <summary>
/// Capa 8 doc 3 seccion 2.2: las cinco propiedades de gobierno que lleva toda version clinica aprobable (protocolo,
/// policy, checklist) mas la sede. Solo contrato C# (sin esquema): lo implementan <c>ProtocoloTriajeVersion</c> y
/// <c>UrgenciasPolicy</c>; la Capa 9 lo implementa en las suyas. Lo escribe IAprobacionClinicaService, nunca la UI.
/// </summary>
public interface IVersionClinicaAprobable
{
    Guid Id { get; }
    Guid? SucursalId { get; }
    ProtocoloEstado Estado { get; set; }
    Guid? AprobadoPorUsuarioId { get; set; }
    DateTimeOffset? AprobadoEn { get; set; }
    string? EvidenciaAprobacionUrl { get; set; }
    bool EsSeed { get; }
}
