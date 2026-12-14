namespace Visal.Application.Tenancy;

/// <summary>IMP-81: referencia (remision) del paciente, con marca de la vigente.</summary>
public sealed record PacienteReferenciaDto(
    Guid Id, Guid? IpsComentaId, string? IpsComentaNombre, string? CodigoAceptacion,
    DateTimeOffset? FechaComentan, DateTimeOffset? FechaRespuesta, int? SlaMinutos, bool Vigente,
    Guid? ContratoAseguradoraId = null, string? ContratoNombre = null);

/// <summary>IMP-81: ingreso PAD del paciente, con marca del vigente.</summary>
public sealed record PacienteIngresoPadDto(
    Guid Id, bool? Ingreso, string? MotivoNoIngreso, DateOnly? FechaIngreso, DateOnly? FechaEgreso, int? DiasEstancia, int? OpIngresoDias,
    Guid? MotivoIngresoId, string? MotivoIngresoNombre, Guid? UsuarioIngresoId, string? UsuarioIngresoNombre,
    string? Condicion, bool Vigente,
    Guid? ReferenciaId = null, DateTimeOffset? ReferenciaFechaComentan = null);

public sealed record GuardarReferenciaRequest(
    Guid? Id, Guid PacienteId, Guid? IpsComentaId, string? CodigoAceptacion,
    DateTimeOffset? FechaComentan, DateTimeOffset? FechaRespuesta,
    Guid? ContratoAseguradoraId = null);

public sealed record GuardarIngresoPadRequest(
    Guid? Id, Guid PacienteId, bool? Ingreso, string? MotivoNoIngreso, DateOnly? FechaIngreso, DateOnly? FechaEgreso, int? OpIngresoDias,
    Guid? MotivoIngresoId, Guid? UsuarioIngresoId, string? Condicion,
    Guid? ReferenciaId = null);

/// <summary>
/// IMP-81: historico de referencias e ingresos PAD del paciente. Cada cambio recalcula el registro
/// VIGENTE (referencia con la Fecha Comentan mas reciente; ingreso con la fecha efectiva mas
/// reciente = Fecha Ingreso o, si no tiene, la de registro) y lo copia a los campos del paciente, que siguen alimentando Censo, reportes y Asignacion.
/// </summary>
public interface IPacienteHistorialService
{
    Task<IReadOnlyList<PacienteReferenciaDto>> ListarReferenciasAsync(Guid pacienteId, CancellationToken ct = default);
    Task<IReadOnlyList<PacienteIngresoPadDto>> ListarIngresosAsync(Guid pacienteId, CancellationToken ct = default);
    Task<Guid> GuardarReferenciaAsync(GuardarReferenciaRequest req, CancellationToken ct = default);
    Task EliminarReferenciaAsync(Guid id, CancellationToken ct = default);
    Task<Guid> GuardarIngresoAsync(GuardarIngresoPadRequest req, CancellationToken ct = default);
    Task EliminarIngresoAsync(Guid id, CancellationToken ct = default);
}
