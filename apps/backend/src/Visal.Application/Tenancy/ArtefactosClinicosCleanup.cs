using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tenancy;

/// <summary>Historia clinica ligada a turnos que se van a borrar (por la sesion o por una nota del turno).</summary>
public sealed record HcLigadaDto(Guid HistoriaClinicaId, long Consecutivo, HistoriaClinicaEstado Estado, Guid ProfesionalId)
{
    public string Codigo => CodigoPublico.Hc(Consecutivo);
    public bool Activa => Estado != HistoriaClinicaEstado.Inactiva;
}

/// <summary>
/// IMP-119: lo que pasa con las historias clinicas cuando se borran turnos (eliminar coordinacion,
/// quitar profesionales, cancelar cita de Agendas). Una historia clinica NUNCA se borra de la base:
///
/// - Si alguna HC ligada esta Abierta o Cerrada, el borrado se rechaza nombrando los HC-XXXXXX que hay
///   que descartar primero (no hay forma de saltarlo).
/// - Si todas estan Inactivas (descartadas por un usuario), se desligan: se quita solo el pivote
///   sesion-HC y el enlace de sus notas con el turno. La HC, sus notas, revisiones, eventos RDA y
///   ordenes se conservan, y la HC queda Inactiva con el motivo y su registro de auditoria.
///
/// Caso que lo motivo (2026-10-16): eliminar una coordinacion borro en cascada la HC-014183 ya
/// cerrada e impresa. Antes esta clase hacia RemoveRange de la HC y sus hijos.
///
/// Refuerzo 5 sigue vigente: la FK <c>asignacion_turno_sesion_hcs.sesion_id</c> es ON DELETE
/// RESTRICT, por eso el pivote se quita aqui antes que la sesion. NO llama a SaveChanges.
/// </summary>
internal static class ArtefactosClinicosCleanup
{
    /// <summary>HC ligadas a los turnos: por el pivote de sus sesiones o por notas medicas del turno.</summary>
    public static async Task<IReadOnlyList<HcLigadaDto>> HcsLigadasAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> turnoIds, CancellationToken ct)
    {
        if (turnoIds.Count == 0) { return Array.Empty<HcLigadaDto>(); }
        var porSesion = await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(pv => turnoIds.Contains(pv.Sesion!.AsignacionTurnoId))
            .Select(pv => new { pv.HistoriaClinicaId, TurnoId = pv.Sesion!.AsignacionTurnoId })
            .ToListAsync(ct);
        var porNota = await db.NotasMedicas.AsNoTracking()
            .Where(n => n.AsignacionTurnoId != null && turnoIds.Contains(n.AsignacionTurnoId!.Value))
            .Select(n => new { n.HistoriaClinicaId, TurnoId = n.AsignacionTurnoId!.Value })
            .ToListAsync(ct);
        var turnoDeHc = new Dictionary<Guid, Guid>();
        foreach (var x in porSesion.Concat(porNota)) { turnoDeHc.TryAdd(x.HistoriaClinicaId, x.TurnoId); }
        if (turnoDeHc.Count == 0) { return Array.Empty<HcLigadaDto>(); }

        var ids = turnoDeHc.Keys.ToList();
        var hcs = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => ids.Contains(h.Id))
            .Select(h => new { h.Id, h.Consecutivo, h.Estado })
            .ToListAsync(ct);
        var profDeTurno = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => turnoIds.Contains(t.Id))
            .ToDictionaryAsync(t => t.Id, t => t.ProfesionalId, ct);
        return hcs
            .Select(h => new HcLigadaDto(h.Id, h.Consecutivo, h.Estado, profDeTurno.GetValueOrDefault(turnoDeHc[h.Id])))
            .OrderBy(h => h.Consecutivo)
            .ToList();
    }

    /// <summary>Mensaje de bloqueo con los consecutivos de las HC que siguen activas.</summary>
    public static string MensajeBloqueo(IEnumerable<HcLigadaDto> activas, string que = "esta coordinacion")
    {
        var codigos = activas.Select(h => h.Codigo).Distinct().ToList();
        var lista = codigos.Count <= 1 ? string.Join("", codigos)
            : string.Join(", ", codigos.Take(codigos.Count - 1)) + " y " + codigos[^1];
        var (la, sigue) = codigos.Count == 1 ? ("la historia clinica", "sigue activa. Descartala") : ("las historias clinicas", "siguen activas. Descartalas");
        return $"No se puede eliminar: {la} {lista} {sigue} manualmente desde Atencion u Ordenes Clinicas antes de eliminar {que}.";
    }

    /// <summary>
    /// Prepara el borrado de los turnos sin destruir historias clinicas: lanza si alguna HC ligada
    /// sigue Abierta o Cerrada; si no, desliga las Inactivas (pivote + enlace de notas) y deja su
    /// rastro. Devuelve cuantas HC se conservaron desligadas.
    /// </summary>
    public static async Task<int> DesligarHcsDeTurnosAsync(
        IApplicationDbContext db, IReadOnlyList<Guid> turnoIds, Guid actor, string motivo,
        IAuditWriter? audit, string que, CancellationToken ct)
    {
        var ligadas = await HcsLigadasAsync(db, turnoIds, ct);
        var activas = ligadas.Where(h => h.Activa).ToList();
        if (activas.Count > 0) { throw new InvalidOperationException(MensajeBloqueo(activas, que)); }
        if (ligadas.Count == 0) { return 0; }

        var hcIds = ligadas.Select(h => h.HistoriaClinicaId).ToList();

        // Pivote sesion-HC: SIEMPRE antes de la sesion (FK RESTRICT). Es lo unico que se borra.
        var pivotes = await db.AsignacionTurnoSesionHcs
            .Where(pv => turnoIds.Contains(pv.Sesion!.AsignacionTurnoId))
            .ToListAsync(ct);
        db.AsignacionTurnoSesionHcs.RemoveRange(pivotes);

        // Las notas se conservan con su HC; solo pierden el enlace con el turno que se borra.
        var notas = await db.NotasMedicas
            .Where(n => n.AsignacionTurnoId != null && turnoIds.Contains(n.AsignacionTurnoId!.Value))
            .ToListAsync(ct);
        foreach (var n in notas) { n.AsignacionTurnoId = null; }

        var hcs = await db.HistoriasClinicas.Where(h => hcIds.Contains(h.Id)).ToListAsync(ct);
        foreach (var hc in hcs)
        {
            // Precondicion: el chequeo de arriba ya garantizo que todas estan Inactivas.
            if (hc.Estado != HistoriaClinicaEstado.Inactiva)
            {
                throw new InvalidOperationException(MensajeBloqueo([new HcLigadaDto(hc.Id, hc.Consecutivo, hc.Estado, Guid.Empty)], que));
            }
            var motivoPrev = hc.MotivoInactivacion;
            var nuevo = string.IsNullOrWhiteSpace(motivoPrev) ? motivo : $"{motivoPrev.Trim()} | {motivo}";
            hc.MotivoInactivacion = nuevo.Length <= 500 ? nuevo : nuevo[..500];
            hc.FechaCierre ??= DateTimeOffset.UtcNow;
            audit?.Write(db, actor, "historia-clinica.inactivar-coordinacion", nameof(HistoriaClinica), hc.Id,
                previousValue: new { estado = hc.Estado.ToString(), motivo = motivoPrev },
                newValue: new { estado = hc.Estado.ToString(), motivo = hc.MotivoInactivacion, pacienteId = hc.PacienteId },
                tenantId: hc.TenantId);
        }
        return hcs.Count;
    }
}
