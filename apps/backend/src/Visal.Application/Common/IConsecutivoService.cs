namespace Visal.Application.Common;

/// <summary>
/// Contador generico por tenant y clave (tabla <c>consecutivos</c>, Fase 8.1 doc 3 seccion 11).
/// Concurrente-seguro: un solo INSERT ... ON CONFLICT (tenant_id, clave) DO UPDATE ... RETURNING.
/// Lo comparten Fase 8.1 (episodios), Capas 8, 9, 17, 20 y 27. Ninguna capa crea su propia tabla
/// de contadores. Si la transaccion del llamador se revierte queda un hueco: aceptable, es un
/// identificador, no un folio fiscal.
/// </summary>
public interface IConsecutivoService
{
    /// <summary>Crea su propio contexto y su propia transaccion. Devuelve el siguiente valor (1, 2, ...).</summary>
    Task<long> SiguienteAsync(string clave, CancellationToken ct = default);

    /// <summary>
    /// Corre dentro de la transaccion del llamador: no abre ni commitea. Lanza
    /// <see cref="InvalidOperationException"/> si <paramref name="db"/> no tiene transaccion activa.
    /// </summary>
    Task<long> SiguienteAsync(IApplicationDbContext db, string clave, CancellationToken ct = default);
}
