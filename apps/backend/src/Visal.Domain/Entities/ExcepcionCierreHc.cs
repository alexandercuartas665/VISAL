using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// IMP-113: excepcion al control de cierre de la HC por dias/horas (patron de cierre del tipo de
/// servicio). Cada fila excluye UN profesional o UN servicio:
/// - Profesional: <see cref="ProfesionalId"/>, sin tipo. Queda fuera del control en TODOS los tipos.
/// - Servicio: <see cref="TipoServicioId"/> + <see cref="Cup"/>. Queda fuera en ese tipo, con todos
///   los nombres que el CUP tenga en los contratos.
/// </summary>
public class ExcepcionCierreHc : TenantEntity
{
    public Guid? ProfesionalId { get; set; }
    public Profesional? Profesional { get; set; }

    public Guid? TipoServicioId { get; set; }
    public CatalogoTipoServicio? TipoServicio { get; set; }

    /// <summary>CUP base (sin el sufijo d/f), en MAYUSCULAS.</summary>
    public string? Cup { get; set; }

    /// <summary>Nombre del servicio al agregar la excepcion (solo para mostrar).</summary>
    public string? ServicioNombre { get; set; }
}
