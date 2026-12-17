using Visal.Domain.Entities;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Movimientos y responsables durante la estancia (Capa 9 doc 4 seccion 3, D25, D27, D30). Un traslado espera a que la
/// unidad destino confirme: mientras tanto el paciente sigue en su cama y la de destino se ve reservada "en traslado".
/// </summary>
public interface IHospitalizacionEstanciaService
{
    /// <summary>Camas para un traslado, las compatibles primero; la cama actual no se ofrece.</summary>
    Task<IReadOnlyList<CamaPropuestaDto>> ProponerCamasAsync(Guid episodioId, Guid? unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Inicia el traslado. Con motivo Correccion (el paciente ya esta en la otra cama) se registra de una vez.</summary>
    Task<HospitalizacionEpisodioDto> TrasladarAsync(TrasladarCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>La unidad destino recibe: mueve al paciente, la cama de origen pasa a limpieza.</summary>
    Task<HospitalizacionEpisodioDto> ConfirmarRecepcionAsync(RecibirTrasladoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<HospitalizacionEpisodioDto> CancelarTrasladoAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);

    /// <summary>D30: enfermeria lo declara de inmediato y el sistema avisa al comite de infecciones.</summary>
    Task<HospitalizacionEpisodioDto> DeclararAislamientoAsync(DeclararAislamientoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>D25, D30: solo el comite o su delegado; las camas vecinas pasan por limpieza.</summary>
    Task<HospitalizacionEpisodioDto> LevantarAislamientoAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);

    Task<HospitalizacionEpisodioDto> CambiarMedicoTratanteAsync(Guid episodioId, Guid profesionalId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<HospitalizacionEpisodioDto> CambiarServicioTratanteAsync(Guid episodioId, string servicio, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <param name="altaPrevistaEn">null = quitarla.</param>
    Task<HospitalizacionEpisodioDto> RegistrarAltaPrevistaAsync(Guid episodioId, DateTimeOffset? altaPrevistaEn, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default);

    /// <summary>
    /// Ingreso hecho por error, solo mientras enfermeria no haya recibido al paciente (usuario, 2026-12-17). La cama pasa a
    /// limpieza y, si venia de urgencias, su episodio se reabre sin box con una alerta para ubicarlo.
    /// </summary>
    Task<IngresoAnuladoDto> AnularIngresoAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
}

/// <param name="Motivo">Traslado, CambioCama, Aislamiento o Correccion.</param>
/// <param name="HoraReal">Solo con Correccion: cuando paso realmente a la otra cama.</param>
public sealed record TrasladarCmd(Guid EpisodioId, Guid CamaDestinoId, UbicacionMotivo Motivo, string Justificacion, bool ForzarContingencia = false,
    DateTimeOffset? HoraReal = null);

/// <param name="RecibidoEn">null = ahora. Con otra hora (registro tardio) el motivo es obligatorio.</param>
public sealed record RecibirTrasladoCmd(Guid EpisodioId, DateTimeOffset? RecibidoEn = null, string? Motivo = null);

public sealed record DeclararAislamientoCmd(Guid EpisodioId, LocationAislamiento Tipo, string Motivo);

public sealed record IngresoAnuladoDto(string EpisodioNumero, bool UrgenciasReabierta);

public sealed record TrasladoPendienteDto(Guid Id, Guid EpisodioId, string? CamaOrigenCodigo, Guid CamaDestinoId, string? CamaDestinoCodigo, Guid UnidadDestinoId,
    string? UnidadDestinoNombre, UbicacionMotivo Motivo, string Justificacion, DateTimeOffset SolicitadoEn, DateTimeOffset? VenceEn, bool Vencido);
