namespace Visal.Application.Tenancy;

/// <summary>Profesional elegible o ya excluido.</summary>
public sealed record ExcepcionProfesionalDto(Guid ProfesionalId, string Nombre, string Documento);

/// <summary>Servicio (CUP) elegible o ya excluido. <see cref="Busqueda"/> junta todos los nombres
/// que el CUP tiene en contratos y asignaciones, para el autocompletado.</summary>
public sealed record ExcepcionServicioDto(string Cup, string Nombre, string Busqueda = "");

public sealed record ExcepcionesCierreDto(
    IReadOnlyList<ExcepcionProfesionalDto> Profesionales,
    IReadOnlyList<ExcepcionServicioDto> Servicios);

/// <summary>Cambios a aplicar (solo lo agregado y lo quitado: los profesionales son comunes a todos
/// los tipos y otra persona pudo cambiar la lista mientras el modal estaba abierto).</summary>
public sealed record CambiosExcepcionesCierre(
    IReadOnlyList<Guid> AgregarProfesionales,
    IReadOnlyList<Guid> QuitarProfesionales,
    IReadOnlyList<ExcepcionServicioDto> AgregarServicios,
    IReadOnlyList<string> QuitarServicios)
{
    public bool HayCambios => AgregarProfesionales.Count + QuitarProfesionales.Count
        + AgregarServicios.Count + QuitarServicios.Count > 0;
}

/// <summary>IMP-113: excepciones al control de cierre de la HC por dias/horas.</summary>
public interface IExcepcionCierreService
{
    /// <summary>Profesionales excluidos (de todos los tipos) y servicios excluidos del tipo dado.
    /// Con null (tipo aun sin crear) no hay servicios.</summary>
    Task<ExcepcionesCierreDto> ListarAsync(Guid? tipoServicioId, CancellationToken ct = default);

    /// <summary>Todos los profesionales y CUP del tenant, para el autocompletado.</summary>
    Task<ExcepcionesCierreDto> ListarDisponiblesAsync(CancellationToken ct = default);

    Task GuardarAsync(Guid tipoServicioId, CambiosExcepcionesCierre cambios, Guid actor, CancellationToken ct = default);
}
