using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Episodios;

/// <summary>
/// IMP-117: una asignacion con episodio (puente homecare) no se podia borrar porque
/// <c>episodios.asignacion_id</c> es FK RESTRICT. El episodio nunca se borra: se desliga y queda anulado.
/// </summary>
internal static class EpisodioAsignacion
{
    internal const string Motivo = "Se elimino la asignacion que origino el episodio";

    /// <summary>
    /// Llamar justo antes de borrar la asignacion. NO guarda: lo compone el SaveChanges del caller (EF pone
    /// el UPDATE del episodio antes del DELETE de la asignacion).
    /// </summary>
    internal static async Task DesligarAsync(IApplicationDbContext db, Guid asignacionId, CancellationToken ct)
    {
        var episodios = await db.Episodios.Where(e => e.AsignacionId == asignacionId).ToListAsync(ct);
        foreach (var e in episodios)
        {
            e.AsignacionId = null;
            // Se anula aunque el cierre contractual automatico ya lo hubiera terminado: sin asignacion no hubo servicio.
            if (e.Tipo == EpisodioTipo.Domiciliario && e.Estado is not (EpisodioEstado.Cancelled or EpisodioEstado.EnteredInError))
            {
                e.Estado = EpisodioEstado.EnteredInError;
                e.MotivoCancelacion = Motivo;
            }
        }
    }
}
