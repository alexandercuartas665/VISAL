using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Hospitalizacion;

/// <summary>Arma las solicitudes para pantalla con un numero fijo de consultas y con el recorte de datos por permiso.</summary>
internal static class SolicitudesLectura
{
    /// <summary>Iniciales de hasta cuatro palabras del nombre, para quien no puede verlo completo.</summary>
    internal static string Iniciales(string? nombre) =>
        string.Concat((nombre ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(4).Select(p => char.ToUpperInvariant(p[0])));

    internal static async Task<List<SolicitudIngresoDto>> DtosAsync(IApplicationDbContext db, IReadOnlyList<SolicitudIngreso> lista, HospitalizacionPermisos permisos,
        int alertaMin, DateTimeOffset ahora, CancellationToken ct)
    {
        if (lista.Count == 0) return [];
        var epIds = lista.Select(s => (Guid?)s.EpisodioId).Concat(lista.Select(s => s.EpisodioOrigenId)).OfType<Guid>().Distinct().ToList();
        var eps = await db.Episodios.AsNoTracking().Where(e => epIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Numero, e.Tipo, e.Estado, e.UbicacionActualId }).ToDictionaryAsync(e => e.Id, ct);
        var pacIds = lista.Select(s => s.PacienteId).Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto, p.TipoDocumento, p.NumeroDocumento, p.FechaNacimiento, p.Sexo }).ToDictionaryAsync(p => p.Id, ct);
        var locIds = lista.SelectMany(s => new[] { s.UnidadSolicitadaId, s.CamaAsignadaId })
            .Concat(eps.Values.Select(e => e.UbicacionActualId)).OfType<Guid>().Distinct().ToList();
        var locs = await db.Locations.AsNoTracking().Where(l => locIds.Contains(l.Id)).Select(l => new { l.Id, l.Nombre, l.Codigo }).ToDictionaryAsync(l => l.Id, ct);
        var profIds = lista.Select(s => s.SolicitadaPorProfesionalId).Distinct().ToList();
        var profs = await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        var usuarios = await UrgenciasNombres.UsuariosAsync(db, lista.Select(s => s.CamaAsignadaPorUsuarioId), ct);
        // Los codigos activos del origen impiden el ingreso: se muestran antes de intentarlo.
        var origenes = lista.Where(s => s.Estado is SolicitudEstado.Pendiente or SolicitudEstado.CamaAsignada).Select(s => s.EpisodioOrigenId).OfType<Guid>().ToList();
        var codigos = (await db.CodigosActivacion.AsNoTracking()
            .Where(c => c.EpisodioId != null && origenes.Contains(c.EpisodioId.Value) && c.CanceladoEn == null && c.CerradoEn == null)
            .Select(c => new { c.EpisodioId, c.Tipo }).ToListAsync(ct)).ToLookup(c => c.EpisodioId!.Value, c => c.Tipo);

        string? Codigo(Guid? id) => id is Guid g && locs.TryGetValue(g, out var l) ? l.Codigo ?? l.Nombre : null;
        var ver = permisos.VerNombre;
        var reservados = permisos.VerMotivoReservado ? [] : await UrgenciasEpisodioService.SensiblesAsync(db, lista.Select(s => s.EpisodioOrigenId), ct);   // IMP-159
        return lista.Select(s =>
        {
            var pac = pacs.GetValueOrDefault(s.PacienteId);
            var origen = s.EpisodioOrigenId is Guid o ? eps.GetValueOrDefault(o) : null;
            return new SolicitudIngresoDto(s.Id, s.EpisodioId, eps.GetValueOrDefault(s.EpisodioId)?.Numero ?? "", s.PacienteId,
                ver ? pac?.NombreCompleto ?? "" : Iniciales(pac?.NombreCompleto),
                ver && pac is not null ? $"{pac.TipoDocumento} {pac.NumeroDocumento}" : null,
                UrgenciasEpisodioService.Edad(pac?.FechaNacimiento, ahora), pac?.Sexo,
                string.Equals(pac?.TipoDocumento, "NN", StringComparison.OrdinalIgnoreCase), s.SucursalId,
                s.Origen, s.EpisodioOrigenId, origen?.Numero, origen?.Tipo, origen is not null && !EpisodioTransicionValidator.EsTerminal(origen.Estado),
                Codigo(origen?.UbicacionActualId), s.EpisodioOrigenId is Guid og ? codigos[og].Distinct().ToList() : [],
                ver ? s.ReferenciaExterna : null, s.Prioridad, s.ServicioSolicitado, s.UnidadSolicitadaId,
                s.UnidadSolicitadaId is Guid u && locs.TryGetValue(u, out var unidad) ? unidad.Nombre : null,
                s.AislamientoRequerido, s.RequiereMonitoreo, ver && !(s.EpisodioOrigenId is Guid om && reservados.Contains(om)) ? s.MotivoIngreso : null, ver ? s.DiagnosticoCodigo : null, ver ? s.DiagnosticoNombre : null,
                s.SolicitadaPorProfesionalId, profs.GetValueOrDefault(s.SolicitadaPorProfesionalId), s.SolicitadaEn, s.ProgramadaPara,
                s.Estado, s.CamaAsignadaId, Codigo(s.CamaAsignadaId), s.CamaAsignadaEn,
                s.CamaAsignadaPorUsuarioId is Guid us ? usuarios.GetValueOrDefault(us) : null,
                s.IngresadaEn, s.CerradaEn, ver ? s.CierreMotivo : null, ver ? s.Nota : null,
                // Una solicitud programada no espera antes de la fecha para la que se pidio.
                s.Estado == SolicitudEstado.Pendiente && alertaMin > 0 && (ahora - (s.ProgramadaPara ?? s.SolicitadaEn)).TotalMinutes > alertaMin);
        }).ToList();
    }
}
