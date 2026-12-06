using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>Contrato Capa 8 - Capa 9 (fijo, doc 4 seccion 3). Tipo = CodigoActivacionTipo.Codigo; Modulo/AlertaTipo deciden la alerta.</summary>
public sealed record ActivarCodigoCmd(Guid EpisodioId, string Tipo, Guid? LocationId, AlertaModulo Modulo, string AlertaTipo, string? Observacion);

public sealed record CodigoActivacionDto(
    Guid Id, Guid? EpisodioId, string? EpisodioNumero, Guid UnidadLocationId, string Tipo, string TipoNombre, string? TipoColor,
    AlertaModulo Modulo, DateTimeOffset ActivadoEn, Guid ActivadoPorUsuarioId, string? MotivoActivacion,
    DateTimeOffset? CanceladoEn, string? MotivoCancelacion, DateTimeOffset? CerradoEn, string? Resultado,
    IReadOnlyList<CodigoHitoDto> Hitos, IReadOnlyList<CodigoChecklistItemDto> Checklist)
{
    public bool Activo => CanceladoEn is null && CerradoEn is null;
}

/// <summary>Hito registrado (HitosJson): nombre, hora y usuario que lo marco.</summary>
public sealed record CodigoHitoDto(string Hito, DateTimeOffset En, Guid? Por);

/// <summary>Item de la foto del checklist (ChecklistJson) con su estado: marcado (hora del hito) y vencido (objetivo superado sin marcar).</summary>
public sealed record CodigoChecklistItemDto(string Hito, int? ObjetivoMin, bool Obligatorio, DateTimeOffset? MarcadoEn, bool Vencido);

/// <summary>
/// Ola 5A (F5, Q6 diferido): puerto de la notificacion WhatsApp de un codigo activado. Best-effort: el servicio lo llama
/// FUERA de la transaccion y solo si la politica de la sede tiene NotificarCodigosWhatsApp; una excepcion nunca aborta
/// la activacion. Sin datos del paciente ni telefonos. Ola 8D (U14): destinatarios por sede en la politica e
/// implementacion real en segundo plano (CodigoActivacionNotifierWhatsApp).
/// </summary>
public interface ICodigoActivacionNotifier
{
    Task NotificarActivacionAsync(CodigoActivacionNotificacion n, CancellationToken ct = default);
}

/// <summary>Datos minimos para el aviso (sin PHI): que codigo, donde y cuando.</summary>
public sealed record CodigoActivacionNotificacion(Guid TenantId, Guid SucursalId, Guid CodigoId, string Tipo, string TipoNombre, Guid UnidadLocationId,
    Guid? EpisodioId, DateTimeOffset ActivadoEn);
