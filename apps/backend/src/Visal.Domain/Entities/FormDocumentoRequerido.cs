using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>Momento en que se exige el documento dentro del servicio (IMP-122).</summary>
public enum MomentoDocumentoRequerido
{
    /// <summary>Una sola vez, al terminar las sesiones del profesional en el servicio.</summary>
    AlTerminar = 0,
    /// <summary>Uno por cada sesion atendida.</summary>
    CadaSesion = 1,
    /// <summary>Una sola vez, desde la primera sesion.</summary>
    PrimeraSesion = 2,
}

/// <summary>
/// IMP-122: documento externo que un formulario exige anexar (ej. "Lista de firmas" al terminar el
/// servicio). Se configura en el formulario BASE del servicio y sus evoluciones lo heredan. El
/// documento se cumple con un <see cref="NotaMedicaDocumento"/> de esa tipologia en alguna historia
/// del servicio. Tenant-scoped.
/// </summary>
public class FormDocumentoRequerido : TenantEntity
{
    public Guid FormDefinitionId { get; set; }
    public FormDefinition? FormDefinition { get; set; }

    /// <summary>Tipologia (categoria) exigida.</summary>
    public Guid TipologiaArchivoId { get; set; }
    public TipologiaArchivo? TipologiaArchivo { get; set; }

    /// <summary>Ids de las subcategorias validas, como arreglo JSON. Null o vacio = cualquiera.</summary>
    public string? SubcategoriaIdsJson { get; set; }

    public MomentoDocumentoRequerido Momento { get; set; } = MomentoDocumentoRequerido.AlTerminar;
}
