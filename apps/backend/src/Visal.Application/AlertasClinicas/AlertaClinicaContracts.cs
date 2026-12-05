using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.AlertasClinicas;

/// <summary>
/// Capa 8 Ola 4A (doc 3 seccion 6, doc 4 seccion 3, D7): servicio COMPARTIDO de alertas clinicas. Lo construye la capa
/// de urgencias y lo reusan las Capas 9, 10, 12, 13, 14 y 18 con sus propias constantes de Tipo. No conoce a ninguna
/// capa (C15): ni Urgencias ni sus politicas. Idempotencia por Modulo + Tipo + EpisodioId (+ ReferenciaId) con la
/// alerta "viva" (Abierta, Acusada o Escalada): la verificacion y el insert van en la misma transaccion (C3).
/// Las sobrecargas con db corren dentro de la transaccion del llamador (patron D16 de la 8.1).
/// </summary>
public interface IAlertaClinicaService
{
    /// <summary>Crea la alerta si no hay una viva con la misma clave. Null si ya existia.</summary>
    Task<AlertaClinicaDto?> CrearSiNoExisteAsync(CrearAlertaCmd cmd, CancellationToken ct = default);
    Task<AlertaCreacion> CrearSiNoExisteAsync(IApplicationDbContext db, CrearAlertaCmd cmd, CancellationToken ct = default);

    /// <summary>Abierta o Escalada -> Acusada. Auditoria "&lt;modulo&gt;.alerta.acusar".</summary>
    Task<AlertaClinicaDto> AcusarAsync(Guid alertaId, Guid usuarioId, string? nota, CancellationToken ct = default);
    Task<int> AcusarVariosAsync(IReadOnlyList<Guid> alertaIds, Guid usuarioId, string? nota, CancellationToken ct = default);

    /// <summary>Abierta -> Escalada (sin acuse en el plazo del modulo). EscaladaA = destino legible.</summary>
    Task<AlertaClinicaDto> EscalarAsync(Guid alertaId, string escaladaA, CancellationToken ct = default);
    /// <summary>Dentro de la transaccion del llamador; el id del rol destino queda en PayloadJson.escaladaARolId. False si ya no esta Abierta.</summary>
    Task<bool> EscalarAsync(IApplicationDbContext db, Guid alertaId, string escaladaA, Guid? escaladaARolId, CancellationToken ct = default);

    /// <summary>
    /// Ola 4B (E2): mezcla las claves de payloadJson en el PayloadJson de una alerta viva (no Cerrada), dentro de la
    /// transaccion del llamador; auditada sin el contenido. False si la alerta ya esta cerrada o el payload no cambia.
    /// </summary>
    Task<bool> ActualizarPayloadAsync(IApplicationDbContext db, Guid alertaId, string? payloadJson, CancellationToken ct = default);

    Task CerrarAsync(Guid alertaId, string? motivo, CancellationToken ct = default);
    Task CerrarPorEpisodioAsync(Guid episodioId, AlertaModulo? modulo, string? tipo, CancellationToken ct = default);
    /// <summary>Cierra las alertas vivas del episodio (filtradas por modulo/tipo). Devuelve cuantas cerro.</summary>
    Task<int> CerrarPorEpisodioAsync(IApplicationDbContext db, Guid episodioId, AlertaModulo? modulo, IReadOnlyCollection<string>? tipos, string? motivo,
        CancellationToken ct = default);
    /// <summary>
    /// Ola 5A: cierra las alertas vivas del modulo cuya ReferenciaId esta en referenciaIds (p. ej. las de un codigo de
    /// activacion y sus hitos vencidos, con o sin episodio), dentro de la transaccion del llamador. Devuelve cuantas cerro.
    /// </summary>
    Task<int> CerrarPorReferenciaAsync(IApplicationDbContext db, AlertaModulo modulo, IReadOnlyCollection<Guid> referenciaIds, string? motivo,
        CancellationToken ct = default);

    /// <summary>Pendientes de acuse (Abierta o Escalada): criticas primero, luego por antiguedad.</summary>
    Task<IReadOnlyList<AlertaClinicaDto>> ListarAbiertasAsync(AlertaModulo? modulo, Guid? unidadLocationId, Guid? episodioId, CancellationToken ct = default);
    /// <summary>Abiertas (sin acuse ni escalamiento) creadas hace al menos antiguedadMinima.</summary>
    Task<IReadOnlyList<AlertaClinicaDto>> ListarSinAcuseAsync(TimeSpan antiguedadMinima, CancellationToken ct = default);
    /// <summary>Todas las alertas del episodio (vivas y cerradas), recientes primero (tab Alertas del modal).</summary>
    Task<IReadOnlyList<AlertaClinicaDto>> ListarPorEpisodioAsync(Guid episodioId, CancellationToken ct = default);
    Task<IReadOnlyList<AlertaClinicaDto>> ListarPorRangoAsync(AlertaModulo? modulo, Guid? unidadLocationId, DateTimeOffset desde, DateTimeOffset hasta,
        CancellationToken ct = default);
}

public sealed record CrearAlertaCmd(AlertaModulo Modulo, string Tipo, AlertaSeveridad Severidad, string Titulo, string? Detalle,
    Guid? EpisodioId, Guid? PacienteId, Guid? UnidadLocationId, Guid? ReferenciaId, string? ReferenciaTipo, string? PayloadJson,
    string? DestinatarioRol, Guid? DestinatarioUsuarioId);

/// <summary>Resultado de la sobrecarga con db: la alerta viva (nueva o existente) y si se creo en esta llamada.</summary>
public sealed record AlertaCreacion(Guid AlertaId, bool Creada);

/// <summary>
/// Espejo de AlertaClinica + numero del episodio. PayloadJson puede traer datos sensibles (p. ej. la causa de una
/// notificacion obligatoria, D33): la pantalla decide si lo muestra segun los permisos de su modulo.
/// </summary>
public sealed record AlertaClinicaDto(Guid Id, AlertaModulo Modulo, string Tipo, AlertaSeveridad Severidad, string Titulo, string? Detalle,
    Guid? EpisodioId, string? EpisodioNumero, Guid? PacienteId, Guid? UnidadLocationId, Guid? ReferenciaId, string? ReferenciaTipo, string? PayloadJson,
    DateTimeOffset CreadaEn, AlertaEstado Estado, string? DestinatarioRol, Guid? DestinatarioUsuarioId,
    Guid? AcusadaPorUsuarioId, DateTimeOffset? AcusadaEn, string? AcuseNota, DateTimeOffset? EscaladaEn, string? EscaladaA,
    DateTimeOffset? CerradaEn, string? CerradaMotivo);
