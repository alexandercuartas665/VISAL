using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// IMP-147: un hallazgo (u observacion) del auditor IA sobre UN campo del formulario. Una corrida del
/// agente con un hallazgo que nombra dos campos deja dos filas. Sirve para la estadistica
/// "Errores por campo" de la Bitacora y para mostrar el campo y el tipo de error al profesional.
/// Solo se llena desde IMP-147 en adelante (el historico no se reclasifica).
/// </summary>
public class RevisionHallazgoIa : TenantEntity
{
    /// <summary>Corrida del agente (revision_agente_logs) que produjo el hallazgo.</summary>
    public Guid RevisionAgenteLogId { get; set; }

    public Guid HistoriaClinicaId { get; set; }

    /// <summary>Formato (form_definitions) de la HC al momento de la corrida.</summary>
    public Guid FormDefinitionId { get; set; }

    /// <summary>Profesional de la HC (puede ser null).</summary>
    public Guid? ProfesionalId { get; set; }

    /// <summary>Sede de atencion del paciente al momento de la corrida (puede ser null).</summary>
    public Guid? SucursalId { get; set; }

    /// <summary>Cierre | Revision (igual que revision_agente_logs.origen).</summary>
    public string? Origen { get; set; }

    /// <summary>Veredicto de la corrida: Aprobado | Rechazado | Neutral.</summary>
    public string? Resultado { get; set; }

    /// <summary>true = observacion (no impide aprobar); false = hallazgo a corregir.</summary>
    public bool EsObservacion { get; set; }

    /// <summary>Posicion del hallazgo en la lista que devolvio el agente (1 = el mas grave).</summary>
    public int Orden { get; set; }

    /// <summary>Codigo del tipo de error (copia, vacio, valor_imposible, fechas, contradiccion,
    /// diagnostico_manejo, redaccion, otro).</summary>
    public string Tipo { get; set; } = null!;

    /// <summary>Etiqueta del campo en el formato, o "(sin campo)" si el agente no nombro uno valido.</summary>
    public string CampoEtiqueta { get; set; } = null!;

    /// <summary>Nombre interno del campo (FormNode.Name / hdr:id / tbl:id), si se pudo resolver.</summary>
    public string? CampoNombre { get; set; }

    /// <summary>Lo que escribio el agente como campo, cuando no coincide con ninguno del formato.</summary>
    public string? CampoCitado { get; set; }

    /// <summary>Texto del hallazgo tal como lo ve el profesional.</summary>
    public string Texto { get; set; } = null!;
}
