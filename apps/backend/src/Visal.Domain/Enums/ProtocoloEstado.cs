namespace Visal.Domain.Enums;

/// <summary>
/// Capa 8 doc 3 seccion 2.2 (ADR-001 seccion 3): ciclo de vida de toda version clinica gobernada (protocolo de
/// triaje, politica de urgencias; en Capa 9 politica de hospitalizacion y checklist de egreso). Compartido.
/// Borrador = no usable en produccion; Aprobado = aprobado via IAprobacionClinicaService; Activo = la version
/// vigente; Retirado = terminal. Se persiste como int.
/// </summary>
public enum ProtocoloEstado { Borrador = 0, Aprobado = 1, Activo = 2, Retirado = 3 }
