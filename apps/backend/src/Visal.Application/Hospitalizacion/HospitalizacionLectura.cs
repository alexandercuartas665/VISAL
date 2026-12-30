using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>Arma los episodios de Hospitalizacion del mapa, la lista y la ficha: las mismas consultas para uno o para cien.</summary>
internal static class HospitalizacionLectura
{
    internal static async Task<List<HospitalizacionEpisodioDto>> DtosAsync(IApplicationDbContext db, IReadOnlyList<Episodio> lista, HospitalizacionPermisos permisos,
        IReadOnlyDictionary<Guid, HospitalizacionPolicyDto> politicaPorSede, DateTimeOffset ahora, CancellationToken ct)
    {
        if (lista.Count == 0) return [];
        var ids = lista.Select(e => e.Id).ToList();
        var episodios = await EpisodiosDb.EpisodioDtosAsync(db, lista, ct);

        var pacIds = lista.Select(e => e.PacienteId).Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto, p.TipoDocumento, p.NumeroDocumento, p.FechaNacimiento, p.Sexo, Aseguradora = p.Aseguradora == null ? null : p.Aseguradora.Nombre })
            .ToDictionaryAsync(p => p.Id, ct);
        var ingresos = await db.HospitalizacionIngresos.AsNoTracking().Where(i => ids.Contains(i.EpisodioId)).ToDictionaryAsync(i => i.EpisodioId, ct);
        var solicitudes = await db.SolicitudesIngreso.AsNoTracking().Where(s => ids.Contains(s.EpisodioId)).ToDictionaryAsync(s => s.EpisodioId, ct);
        var ubicaciones = await db.EpisodioUbicaciones.AsNoTracking().Where(u => ids.Contains(u.EpisodioId) && !(u.EsReserva && u.Hasta != null))
            .Select(u => new { u.EpisodioId, u.LocationId, u.Desde, u.Hasta, u.EsReserva }).ToListAsync(ct);
        var porEpisodio = ubicaciones.ToLookup(u => u.EpisodioId);

        var camaIds = ubicaciones.Where(u => u.Hasta == null).Select(u => u.LocationId).Distinct().ToList();
        var camas = await db.Locations.AsNoTracking().Where(l => camaIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        var habIds = camas.Values.Select(c => c.ParentId).OfType<Guid>().Distinct().ToList();
        var habs = await db.Locations.AsNoTracking().Where(l => habIds.Contains(l.Id) && l.Nivel == LocationNivel.Habitacion).ToDictionaryAsync(l => l.Id, l => l.Nombre, ct);

        var participantes = await (from p in db.EpisodioParticipantes.AsNoTracking()
                                   join pr in db.Profesionales.AsNoTracking() on p.ProfesionalId equals pr.Id
                                   where ids.Contains(p.EpisodioId) && (p.Rol == ParticipanteRol.MedicoTratante || p.Rol == ParticipanteRol.EnfermeraJefe)
                                   select new { p.EpisodioId, p.Rol, p.ProfesionalId, pr.NombreCompleto, p.Desde, p.Hasta }).ToListAsync(ct);
        // En un episodio cerrado se muestra el ultimo: la 8.1 cierra a los participantes con el egreso.
        var responsables = participantes.GroupBy(p => (p.EpisodioId, p.Rol))
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.Hasta != null).ThenByDescending(p => p.Desde).First());

        var alertas = await db.AlertasClinicas.AsNoTracking().Where(a => a.EpisodioId != null && ids.Contains(a.EpisodioId.Value) && a.Estado != AlertaEstado.Cerrada)
            .GroupBy(a => a.EpisodioId!.Value).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N, ct);
        var planes = await db.PlanesCuidadoEnfermeria.AsNoTracking().Where(p => ids.Contains(p.EpisodioId) && p.Vigente && !p.Anulado)
            .Select(p => new { p.EpisodioId, p.Secuencia, p.Turno, p.ResumenCuidados, p.OcurridoEn }).ToDictionaryAsync(p => p.EpisodioId, ct);
        var interconsultas = (await db.Interconsultas.AsNoTracking().Where(i => ids.Contains(i.EpisodioId)
                && (i.Estado == InterconsultaEstado.Solicitada || i.Estado == InterconsultaEstado.Aceptada))
            .Select(i => new { i.EpisodioId, i.VenceEn }).ToListAsync(ct)).ToLookup(i => i.EpisodioId, i => i.VenceEn);
        var permisosSalida = await db.PermisosSalida.AsNoTracking().Where(p => ids.Contains(p.EpisodioId)
                && (p.Estado == PermisoSalidaEstado.Vigente || p.Estado == PermisoSalidaEstado.Vencido))
            .Select(p => new { p.EpisodioId, p.Id, p.SalidaEn, p.RetornoEsperadoEn, p.CamaLiberada }).ToDictionaryAsync(p => p.EpisodioId, ct);
        var traslados = await TrasladosAsync(db, ids, ver: permisos.VerNombre, ahora, ct);
        var evoluciones = await UltimasEvolucionesAsync(db, ids, ct);
        var hijos = (await db.Episodios.AsNoTracking().Where(h => h.EpisodioPadreId != null && ids.Contains(h.EpisodioPadreId.Value) && h.Activo
                && (h.Tipo == EpisodioTipo.Uci || h.Tipo == EpisodioTipo.Quirofano)
                && h.Estado != EpisodioEstado.Finished && h.Estado != EpisodioEstado.Cancelled && h.Estado != EpisodioEstado.EnteredInError)
            .Select(h => new { Padre = h.EpisodioPadreId!.Value, h.Numero }).ToListAsync(ct)).ToLookup(h => h.Padre, h => h.Numero);
        var padreIds = lista.Select(e => e.EpisodioPadreId).OfType<Guid>().Distinct().ToList();
        var padres = await db.Episodios.AsNoTracking().Where(p => padreIds.Contains(p.Id)).Select(p => new { p.Id, p.Numero, p.Tipo }).ToDictionaryAsync(p => p.Id, ct);
        var usuarios = await UrgenciasNombres.UsuariosAsync(db, ingresos.Values.Select(i => i.BrazaleteVerificadoPorUsuarioId), ct);

        var ver = permisos.VerNombre;
        var reservados = permisos.VerMotivoReservado ? [] : await UrgenciasEpisodioService.SensiblesAsync(db, lista.Select(e => e.EpisodioPadreId), ct);   // IMP-159
        return lista.Select((e, i) =>
        {
            var pac = pacs.GetValueOrDefault(e.PacienteId);
            var iniciales = SolicitudesLectura.Iniciales(pac?.NombreCompleto);
            var nombre = ver ? pac?.NombreCompleto ?? "" : iniciales;
            var s = solicitudes.GetValueOrDefault(e.Id);
            var actual = porEpisodio[e.Id].FirstOrDefault(u => u.Hasta == null);
            var cama = actual is null ? null : camas.GetValueOrDefault(actual.LocationId);
            // La llegada a la primera cama. El episodio empieza antes, al pedirla: no sirve para contar la estancia.
            var ingresadaEn = s?.IngresadaEn ?? porEpisodio[e.Id].Where(u => !u.EsReserva).Min(u => (DateTimeOffset?)u.Desde);
            var dias = Dias(ingresadaEn, e.FechaFin ?? ahora);
            var politica = politicaPorSede.GetValueOrDefault(e.SucursalId);
            var plan = planes.GetValueOrDefault(e.Id);
            var permiso = permisosSalida.GetValueOrDefault(e.Id);
            DateTimeOffset? evolucion = evoluciones.TryGetValue(e.Id, out var ultima) ? ultima : null;
            var padre = e.EpisodioPadreId is Guid p ? padres.GetValueOrDefault(p) : null;
            var tratante = responsables.GetValueOrDefault((e.Id, ParticipanteRol.MedicoTratante));
            var enfermera = responsables.GetValueOrDefault((e.Id, ParticipanteRol.EnfermeraJefe));
            var dto = episodios[i] with { PacienteNombre = nombre, PacienteDocumento = ver ? episodios[i].PacienteDocumento : "",
                MotivoConsulta = ver && !(e.EpisodioPadreId is Guid pm && reservados.Contains(pm)) ? episodios[i].MotivoConsulta : null };
            return new HospitalizacionEpisodioDto(dto, e.PacienteId, nombre, iniciales, UrgenciasEpisodioService.Edad(pac?.FechaNacimiento, ahora), pac?.Sexo,
                ver ? pac?.TipoDocumento : null, ver ? pac?.NumeroDocumento : null, ver ? pac?.Aseguradora : null,
                s?.Id, s?.Origen, s?.Estado, s?.SolicitadaEn, e.EpisodioPadreId, padre?.Numero, padre?.Tipo, ver ? s?.ReferenciaExterna : null,
                ingresos.TryGetValue(e.Id, out var ing) ? Ingreso(ing, ver, ing.BrazaleteVerificadoPorUsuarioId is Guid u2 ? usuarios.GetValueOrDefault(u2) : null) : null,
                cama?.Codigo ?? cama?.Nombre, actual?.LocationId, actual?.EsReserva ?? false,
                cama?.ParentId is Guid h ? habs.GetValueOrDefault(h) : null, dto.UnidadActualNombre, e.UnidadActualId, actual?.Desde, cama?.EsContingencia ?? false, ingresadaEn,
                tratante?.ProfesionalId, tratante?.NombreCompleto, enfermera?.ProfesionalId, enfermera?.NombreCompleto,
                dias, alertas.GetValueOrDefault(e.Id),
                !EpisodioTransicionValidator.EsTerminal(e.Estado) && politica is not null && dias >= politica.EstanciaProlongadaDias,
                hijos[e.Id].FirstOrDefault(), plan is not null, ver,
                plan is null ? null : new PlanCuidadoResumenDto(plan.Secuencia, plan.Turno, ver ? plan.ResumenCuidados : null, plan.OcurridoEn,
                    politica is not null && plan.OcurridoEn.AddHours(politica.HorasPlanCuidadoVencido) < ahora),
                interconsultas[e.Id].Count(), interconsultas[e.Id].Count(v => v < ahora),
                permiso is null ? null : new PermisoSalidaResumenDto(permiso.Id, permiso.SalidaEn, permiso.RetornoEsperadoEn, permiso.RetornoEsperadoEn < ahora, permiso.CamaLiberada),
                traslados.GetValueOrDefault(e.Id), evolucion,
                politica is not null && e.Estado == EpisodioEstado.InProgress && (evolucion ?? ingresadaEn)?.AddHours(politica.EvolucionSinRegistroHoras) < ahora);
        }).ToList();
    }

    /// <summary>Ultima historia clinica o evolucion de cada episodio; sin ninguna, no aparece.</summary>
    internal static async Task<Dictionary<Guid, DateTimeOffset>> UltimasEvolucionesAsync(IApplicationDbContext db, List<Guid> ids, CancellationToken ct)
    {
        var historias = await db.HistoriasClinicas.AsNoTracking().Where(h => h.EpisodioId != null && ids.Contains(h.EpisodioId.Value) && h.Estado != HistoriaClinicaEstado.Inactiva)
            .Select(h => new { h.Id, EpisodioId = h.EpisodioId!.Value, h.FechaApertura }).ToListAsync(ct);
        var episodioDe = historias.ToDictionary(h => h.Id, h => h.EpisodioId);
        var hcIds = historias.Select(h => h.Id).ToList();
        var documentos = await db.HistoriaClinicaDocumentos.AsNoTracking().Where(d => hcIds.Contains(d.HistoriaClinicaId) && d.Tipo == InterconsultaService.TipoEvolucion
            && d.Estado != HistoriaClinicaEstado.Inactiva).Select(d => new { d.HistoriaClinicaId, d.FechaApertura }).ToListAsync(ct);
        return historias.Select(h => (h.EpisodioId, h.FechaApertura)).Concat(documentos.Select(d => (EpisodioId: episodioDe[d.HistoriaClinicaId], d.FechaApertura)))
            .GroupBy(x => x.EpisodioId).ToDictionary(g => g.Key, g => g.Max(x => x.FechaApertura));
    }

    private static async Task<Dictionary<Guid, TrasladoPendienteDto>> TrasladosAsync(IApplicationDbContext db, List<Guid> ids, bool ver, DateTimeOffset ahora, CancellationToken ct) =>
        await (from t in db.TrasladosPendientes.AsNoTracking()
               join d in db.Locations.AsNoTracking() on t.LocationDestinoId equals d.Id
               join u in db.Locations.AsNoTracking() on t.UnidadDestinoId equals u.Id
               join o in db.Locations.AsNoTracking() on t.LocationOrigenId equals o.Id
               where ids.Contains(t.EpisodioId) && (t.Estado == TrasladoPendienteEstado.EnCola || t.Estado == TrasladoPendienteEstado.EnTraslado)
               select new TrasladoPendienteDto(t.Id, t.EpisodioId, o.Codigo ?? o.Nombre, d.Id, d.Codigo ?? d.Nombre, u.Id, u.Nombre, t.Motivo, ver ? t.Justificacion : "",
                   t.SolicitadoEn, t.VenceEn, t.VenceEn != null && t.VenceEn < ahora)).ToDictionaryAsync(t => t.EpisodioId, ct);

    /// <summary>Noches de estancia en hora de Colombia: 0 el dia del ingreso.</summary>
    internal static int Dias(DateTimeOffset? desde, DateTimeOffset hasta) => desde is not DateTimeOffset d ? 0
        : Math.Max(0, DateOnly.FromDateTime(HospitalizacionHora.Local(hasta).DateTime).DayNumber - DateOnly.FromDateTime(HospitalizacionHora.Local(d).DateTime).DayNumber);

    /// <summary>Sin permiso para ver datos clinicos quedan solo los que cuidan la seguridad en la cama.</summary>
    private static HospitalizacionIngresoDto Ingreso(HospitalizacionIngreso i, bool ver, string? verificador) =>
        new(i.ServicioTratante, ver ? i.DiagnosticoIngresoCodigo : null, ver ? i.DiagnosticoIngresoNombre : null, i.AislamientoRequerido,
            ver ? i.AislamientoMotivo : null, i.RequiereMonitoreo, i.RequiereAcompanantePermanente, i.BrazaleteVerificado, i.BrazaleteVerificadoEn, verificador,
            i.RiesgoCaidas, i.RiesgoUlceras, i.RiesgoFuga, i.MonitoreoIntensivoEnPiso,
            ver ? i.AcompananteNombre : null, ver ? i.AcompananteParentesco : null, ver ? i.AcompananteTelefono : null,
            ver ? i.AutorizacionNumero : null, i.DiasAutorizados, i.AutorizacionVenceEn, ver ? i.Observaciones : null,
            i.AltaPrevistaEn, ver ? i.AltaPrevistaNota : null);
}
