using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Interconsultas de un paciente hospitalizado (Capa 9 doc 4 seccion 3): la pide el tratante, la acepta y responde el
/// interconsultor con una historia o una evolucion, y el tratante la cierra cuando la lee.
/// </summary>
public interface IInterconsultaService
{
    Task<InterconsultaDto> SolicitarAsync(SolicitarInterconsultaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>El interconsultor queda como participante del episodio.</summary>
    Task<InterconsultaDto> AceptarAsync(Guid interconsultaId, Guid interconsultorProfesionalId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<InterconsultaDto> RechazarAsync(Guid interconsultaId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<InterconsultaDto> ResponderAsync(ResponderInterconsultaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<InterconsultaDto> CerrarAsync(Guid interconsultaId, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<InterconsultaDto> CancelarAsync(Guid interconsultaId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<IReadOnlyList<InterconsultaDto>> ListarPorEpisodioAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Las que esperan respuesta en la sede, la que vence antes primero. Con profesional: las sin aceptar y las suyas.</summary>
    Task<IReadOnlyList<InterconsultaDto>> ListarBandejaAsync(Guid sucursalId, Guid? profesionalId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Historias y evoluciones cerradas del episodio con las que se puede responder.</summary>
    Task<IReadOnlyList<RespuestaClinicaDto>> ListarRespuestasAsync(Guid interconsultaId, HospitalizacionPermisos permisos, CancellationToken ct = default);
}

public sealed record SolicitarInterconsultaCmd(Guid EpisodioId, string? EspecialidadCodigo, string EspecialidadNombre, InterconsultaPrioridad Prioridad,
    string Motivo, string? ResumenClinico, Guid SolicitadaPorProfesionalId);

/// <summary>Con historia o con evolucion, no con las dos. Solo texto si la politica de la sede lo permite.</summary>
public sealed record ResponderInterconsultaCmd(Guid InterconsultaId, Guid? HistoriaClinicaId, Guid? DocumentoId, string Resumen);

public sealed record InterconsultaDto(Guid Id, Guid EpisodioId, string EpisodioNumero, string PacienteNombre, string? CamaCodigo, string? EspecialidadCodigo,
    string EspecialidadNombre, InterconsultaPrioridad Prioridad, string Motivo, string? ResumenClinico, string? SolicitadaPorNombre, DateTimeOffset SolicitadaEn,
    DateTimeOffset VenceEn, bool Vencida, InterconsultaEstado Estado, Guid? InterconsultorProfesionalId, string? InterconsultorNombre, DateTimeOffset? AceptadaEn,
    DateTimeOffset? RespondidaEn, string? RespuestaResumen, string? RespuestaDocumento, DateTimeOffset? CerradaEn, string? CierreMotivo);

/// <param name="EsDocumento">true = evolucion; false = historia clinica.</param>
public sealed record RespuestaClinicaDto(Guid Id, bool EsDocumento, string Nombre, DateTimeOffset Fecha);

public sealed class InterconsultaService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit, TimeProvider clock,
    IEpisodioService episodios, IAlertaClinicaService alertas, IHospitalizacionPolicyService politicas) : IInterconsultaService
{
    public const string TipoEvolucion = "EVOLUCION";
    private const string MsgNoExiste = "La interconsulta no existe.";

    public async Task<InterconsultaDto> SolicitarAsync(SolicitarInterconsultaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.Interconsulta, "Pedir una interconsulta", HospitalizacionPermisos.PermInterconsulta);
        var especialidad = SolicitudIngresoService.Obligatorio(cmd.EspecialidadNombre, 200, "Elige la especialidad.", "La especialidad");
        var codigo = SolicitudIngresoService.Opcional(cmd.EspecialidadCodigo, 60, "El codigo de la especialidad");
        var motivo = SolicitudIngresoService.Obligatorio(cmd.Motivo, 4000, "Escribe la pregunta clinica.", "La pregunta clinica");
        var resumen = SolicitudIngresoService.Opcional(cmd.ResumenClinico, 4000, "El resumen clinico");
        if (!Enum.IsDefined(cmd.Prioridad)) throw new InvalidOperationException("La prioridad no es valida.");
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (e, _) = await EstanciaDb.BloquearAsync(db, cmd.EpisodioId, EpisodiosDb.Tenant(tenant), ct);
        if (e.Estado == EpisodioEstado.Arrived) throw new InvalidOperationException("Enfermeria todavia no ha recibido al paciente.");
        await SolicitudIngresoService.ValidarProfesionalAsync(db, cmd.SolicitadaPorProfesionalId, "Quien pide la interconsulta", ct);
        var ahora = clock.GetUtcNow();
        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var i = new Interconsulta
        {
            TenantId = e.TenantId,
            EpisodioId = e.Id,
            EspecialidadCodigo = codigo,
            EspecialidadNombre = especialidad,
            Prioridad = cmd.Prioridad,
            Motivo = motivo,
            ResumenClinico = resumen,
            SolicitadaPorProfesionalId = cmd.SolicitadaPorProfesionalId,
            SolicitadaEn = ahora,
            VenceEn = ahora.AddHours(InterconsultaTransicionValidator.Horas(politica.InterconsultaObjetivoHorasJson, cmd.Prioridad)),
        };
        db.Interconsultas.Add(i);
        // Decision del usuario 2026-12-17 (O4 de la ola 4): avisa al pedirla a quienes responden interconsultas en la sede
        // (bandeja de interconsultas); se cierra al aceptarla o al terminar.
        await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.InterconsultaSolicitada,
            cmd.Prioridad == InterconsultaPrioridad.Urgente ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia,
            $"Interconsulta de {especialidad} - {e.Numero}", $"Prioridad {cmd.Prioridad.ToString().ToLowerInvariant()}. Responder antes de {HospitalizacionHora.Local(i.VenceEn):dd/MM HH:mm}.",
            e, ReferenciaSolicitada(i.Id), nameof(Interconsulta), new { interconsultaId = i.Id, especialidad, i.VenceEn }), ct);
        audit.Auditar(db, tenant, "hospitalizacion.interconsulta", nameof(Interconsulta), i.Id, null,
            new { i.EpisodioId, i.EspecialidadNombre, Prioridad = i.Prioridad.ToString(), i.VenceEn, Estado = i.Estado.ToString() }, e.TenantId);
        await db.SaveChangesAsync(ct);
        return await ConfirmarAsync(db, tx, i, permisos.VerNombre, ct);
    }

    /// <summary>Id estable del aviso "interconsulta pedida" (distinto del de vencida, que usa el id de la interconsulta).</summary>
    internal static Guid ReferenciaSolicitada(Guid interconsultaId) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"ic-solicitada|{interconsultaId:N}")));

    private async Task<InterconsultaDto> ConfirmarAsync(IApplicationDbContext db, IDbContextTransaction tx, Interconsulta i, bool verNombre, CancellationToken ct)
    {
        var dto = (await DtosAsync(db, [i], verNombre, ct))[0];
        await tx.CommitAsync(ct);
        return dto;
    }

    private async Task<InterconsultaDto> CambiarAsync(Guid id, InterconsultaEstado hacia, string? motivo, Func<IApplicationDbContext, Episodio, Interconsulta, Task> accion,
        bool verNombre, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var episodioId = await db.Interconsultas.Where(x => x.Id == id).Select(x => (Guid?)x.EpisodioId).FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException(MsgNoExiste);
        var (e, _) = await EstanciaDb.BloquearAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        var i = await db.Interconsultas.FirstAsync(x => x.Id == id, ct);
        if (InterconsultaTransicionValidator.Validar(i.Estado, hacia) is { } err) throw new InvalidOperationException(err);
        var antes = i.Estado;
        await accion(db, e, i);
        i.Estado = hacia;
        // Aceptada: ya hay quien responde, el aviso de pedida sobra. Terminada: tambien el de vencida.
        await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Hospitalizacion,
            InterconsultaTransicionValidator.EsperaRespuesta(hacia) ? [ReferenciaSolicitada(i.Id)] : [i.Id, ReferenciaSolicitada(i.Id)],
            $"Interconsulta {InterconsultaTransicionValidator.Nombre(hacia)}", ct);
        audit.Auditar(db, tenant, "hospitalizacion.interconsulta", nameof(Interconsulta), i.Id, new { Estado = antes.ToString() },
            new { Estado = hacia.ToString(), i.InterconsultorProfesionalId, i.RespuestaHistoriaClinicaId, i.RespuestaDocumentoId }, e.TenantId, motivo);
        await db.SaveChangesAsync(ct);
        return await ConfirmarAsync(db, tx, i, verNombre, ct);
    }

    public Task<InterconsultaDto> AceptarAsync(Guid interconsultaId, Guid interconsultorProfesionalId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirResponder(permisos, "Aceptar la interconsulta");
        return CambiarAsync(interconsultaId, InterconsultaEstado.Aceptada, null, async (db, e, i) =>
        {
            await SolicitudIngresoService.ValidarProfesionalAsync(db, interconsultorProfesionalId, "El interconsultor", ct);
            (i.InterconsultorProfesionalId, i.AceptadaEn) = (interconsultorProfesionalId, clock.GetUtcNow());
            // Con dos interconsultas al mismo medico sigue siendo un solo participante.
            if (!await db.EpisodioParticipantes.AnyAsync(p => p.EpisodioId == e.Id && p.ProfesionalId == interconsultorProfesionalId
                    && p.Rol == ParticipanteRol.MedicoInterconsultor && p.Hasta == null, ct))
                await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, interconsultorProfesionalId, ParticipanteRol.MedicoInterconsultor, null), ct);
        }, permisos.VerNombre, ct);
    }

    public Task<InterconsultaDto> RechazarAsync(Guid interconsultaId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirResponder(permisos, "Rechazar la interconsulta");
        var texto = SolicitudIngresoService.Motivo(motivo, "rechazar la interconsulta");
        return CambiarAsync(interconsultaId, InterconsultaEstado.Rechazada, texto, (_, _, i) =>
        {
            (i.CerradaEn, i.CierreMotivo) = (clock.GetUtcNow(), texto);
            return Task.CompletedTask;
        }, permisos.VerNombre, ct);
    }

    public Task<InterconsultaDto> ResponderAsync(ResponderInterconsultaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ExigirResponder(permisos, "Responder la interconsulta");
        var resumen = SolicitudIngresoService.Obligatorio(cmd.Resumen, 4000, "Escribe el resumen de la respuesta.", "El resumen");
        if (cmd.HistoriaClinicaId is not null && cmd.DocumentoId is not null)
            throw new InvalidOperationException("Responde con una historia o con una evolucion, no con las dos.");
        return CambiarAsync(cmd.InterconsultaId, InterconsultaEstado.Respondida, null, async (db, e, i) =>
        {
            if (cmd.HistoriaClinicaId is Guid hc)
            {
                if (!await Historias(db, e.Id, i.SolicitadaEn).AnyAsync(h => h.Id == hc && h.PacienteId == e.PacienteId, ct))
                    throw new InvalidOperationException("La historia debe ser de este episodio, estar cerrada y ser posterior a la interconsulta.");
            }
            else if (cmd.DocumentoId is Guid doc)
            {
                if (!await Evoluciones(db, e.Id, i.SolicitadaEn).AnyAsync(d => d.Id == doc, ct))
                    throw new InvalidOperationException("La evolucion debe ser de este episodio, estar cerrada y ser posterior a la interconsulta.");
            }
            else if (!(await politicas.GetAsync(e.SucursalId, ct)).InterconsultaPermiteRespuestaTexto)
                throw new InvalidOperationException("Elige la historia o la evolucion con la respuesta.");
            (i.RespuestaHistoriaClinicaId, i.RespuestaDocumentoId, i.RespuestaResumen, i.RespondidaEn) = (cmd.HistoriaClinicaId, cmd.DocumentoId, resumen, clock.GetUtcNow());
            await SalirAsync(db, i, ct);
        }, permisos.VerNombre, ct);
    }

    public Task<InterconsultaDto> CerrarAsync(Guid interconsultaId, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Interconsulta, "Cerrar la interconsulta", HospitalizacionPermisos.PermInterconsulta);
        var texto = SolicitudIngresoService.Opcional(nota, 1000, "La nota");
        return CambiarAsync(interconsultaId, InterconsultaEstado.Cerrada, texto, (_, _, i) =>
        {
            (i.CerradaEn, i.CierreMotivo) = (clock.GetUtcNow(), texto);
            return Task.CompletedTask;
        }, permisos.VerNombre, ct);
    }

    public Task<InterconsultaDto> CancelarAsync(Guid interconsultaId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Interconsulta, "Cancelar la interconsulta", HospitalizacionPermisos.PermInterconsulta);
        var texto = SolicitudIngresoService.Motivo(motivo, "cancelar la interconsulta");
        return CambiarAsync(interconsultaId, InterconsultaEstado.Cancelada, texto, async (db, _, i) =>
        {
            (i.CerradaEn, i.CierreMotivo) = (clock.GetUtcNow(), texto);
            await SalirAsync(db, i, ct);
        }, permisos.VerNombre, ct);
    }

    private static void ExigirResponder(HospitalizacionPermisos permisos, string accion)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.ResponderInterconsulta, accion, HospitalizacionPermisos.PermResponderInterconsulta);
    }

    /// <summary>El interconsultor deja de participar, salvo que tenga otra interconsulta por responder en el episodio.</summary>
    private async Task SalirAsync(IApplicationDbContext db, Interconsulta i, CancellationToken ct)
    {
        if (i.InterconsultorProfesionalId is not Guid profesional
            || await db.Interconsultas.AnyAsync(x => x.EpisodioId == i.EpisodioId && x.Id != i.Id && x.InterconsultorProfesionalId == profesional
                && x.Estado == InterconsultaEstado.Aceptada, ct))
            return;
        var participacion = await db.EpisodioParticipantes.AsNoTracking().Where(p => p.EpisodioId == i.EpisodioId && p.ProfesionalId == profesional
            && p.Rol == ParticipanteRol.MedicoInterconsultor && p.Hasta == null).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct);
        if (participacion is Guid id) await episodios.CerrarParticipacionAsync(db, new CerrarParticipacionCmd(i.EpisodioId, id, null), ct);
    }

    private static IQueryable<HistoriaClinica> Historias(IApplicationDbContext db, Guid episodioId, DateTimeOffset desde) =>
        db.HistoriasClinicas.AsNoTracking().Where(h => h.EpisodioId == episodioId && h.Estado == HistoriaClinicaEstado.Cerrada && h.FechaCierre >= desde);

    private static IQueryable<HistoriaClinicaDocumento> Evoluciones(IApplicationDbContext db, Guid episodioId, DateTimeOffset desde) =>
        db.HistoriaClinicaDocumentos.AsNoTracking().Where(d => d.Tipo == TipoEvolucion && d.Estado == HistoriaClinicaEstado.Cerrada && d.FechaCierre >= desde
            && db.HistoriasClinicas.Any(h => h.Id == d.HistoriaClinicaId && h.EpisodioId == episodioId));

    public async Task<IReadOnlyList<RespuestaClinicaDto>> ListarRespuestasAsync(Guid interconsultaId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var i = await db.Interconsultas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == interconsultaId, ct) ?? throw new InvalidOperationException(MsgNoExiste);
        var e = await EstanciaDb.LeerAsync(db, i.EpisodioId, permisos, ct);
        var historias = await (from h in Historias(db, e.Id, i.SolicitadaEn)
                               join f in db.FormDefinitions.AsNoTracking() on h.FormDefinitionId equals f.Id
                               select new { h.Id, f.Nombre, h.Consecutivo, Fecha = h.FechaCierre }).ToListAsync(ct);
        var evoluciones = await (from d in Evoluciones(db, e.Id, i.SolicitadaEn)
                                 join f in db.FormDefinitions.AsNoTracking() on d.FormDefinitionId equals f.Id into fs
                                 from f in fs.DefaultIfEmpty()
                                 select new { d.Id, Nombre = f == null ? "Evolucion" : f.Nombre, d.Consecutivo, Fecha = d.FechaCierre }).ToListAsync(ct);
        return historias.Select(h => new RespuestaClinicaDto(h.Id, false, $"Historia {h.Consecutivo} - {h.Nombre}", h.Fecha!.Value))
            .Concat(evoluciones.Select(d => new RespuestaClinicaDto(d.Id, true, $"Evolucion {d.Consecutivo} - {d.Nombre}", d.Fecha!.Value)))
            .OrderByDescending(r => r.Fecha).ToList();
    }

    public async Task<IReadOnlyList<InterconsultaDto>> ListarPorEpisodioAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EstanciaDb.LeerAsync(db, episodioId, permisos, ct);
        return await DtosAsync(db, await db.Interconsultas.AsNoTracking().Where(i => i.EpisodioId == e.Id).OrderByDescending(i => i.SolicitadaEn).ToListAsync(ct),
            permisos.VerNombre, ct);
    }

    public async Task<IReadOnlyList<InterconsultaDto>> ListarBandejaAsync(Guid sucursalId, Guid? profesionalId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirResponder(permisos, "Ver las interconsultas por responder");
        using var db = dbFactory.Create();
        var q = db.Interconsultas.AsNoTracking().Where(i => (i.Estado == InterconsultaEstado.Solicitada || i.Estado == InterconsultaEstado.Aceptada)
            && db.Episodios.Any(e => e.Id == i.EpisodioId && e.SucursalId == sucursalId && (e.Estado == EpisodioEstado.InProgress || e.Estado == EpisodioEstado.OnLeave)));
        if (profesionalId is Guid p) q = q.Where(i => i.InterconsultorProfesionalId == null || i.InterconsultorProfesionalId == p);
        return await DtosAsync(db, await q.OrderBy(i => i.VenceEn).Take(200).ToListAsync(ct), permisos.VerNombre, ct);
    }

    /// <summary>O5 (ola 4): sin permiso de ver el nombre, solo iniciales; la cama es la ocupada, no una reserva.</summary>
    private async Task<List<InterconsultaDto>> DtosAsync(IApplicationDbContext db, List<Interconsulta> lista, bool verNombre, CancellationToken ct)
    {
        if (lista.Count == 0) return [];
        var ahora = clock.GetUtcNow();
        var epIds = lista.Select(i => i.EpisodioId).Distinct().ToList();
        var eps = await (from e in db.Episodios.AsNoTracking()
                         join p in db.Pacientes.AsNoTracking() on e.PacienteId equals p.Id
                         where epIds.Contains(e.Id)
                         select new { e.Id, e.Numero, p.NombreCompleto }).ToDictionaryAsync(x => x.Id, ct);
        var camas = (await (from u in db.EpisodioUbicaciones.AsNoTracking()
                            join l in db.Locations.AsNoTracking() on u.LocationId equals l.Id
                            where epIds.Contains(u.EpisodioId) && u.Hasta == null && !u.EsReserva
                            select new { u.EpisodioId, Codigo = l.Codigo ?? l.Nombre }).ToListAsync(ct)).ToLookup(c => c.EpisodioId, c => c.Codigo);
        var profIds = lista.Select(i => i.SolicitadaPorProfesionalId).Concat(lista.Select(i => i.InterconsultorProfesionalId).OfType<Guid>()).Distinct().ToList();
        var profesionales = await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        var hcIds = lista.Select(i => i.RespuestaHistoriaClinicaId).OfType<Guid>().ToList();
        var historias = await db.HistoriasClinicas.AsNoTracking().Where(h => hcIds.Contains(h.Id)).ToDictionaryAsync(h => h.Id, h => h.Consecutivo, ct);
        var docIds = lista.Select(i => i.RespuestaDocumentoId).OfType<Guid>().ToList();
        var documentos = await db.HistoriaClinicaDocumentos.AsNoTracking().Where(d => docIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Consecutivo, ct);
        return lista.Select(i => new InterconsultaDto(i.Id, i.EpisodioId, eps[i.EpisodioId].Numero,
            verNombre ? eps[i.EpisodioId].NombreCompleto : SolicitudesLectura.Iniciales(eps[i.EpisodioId].NombreCompleto), camas[i.EpisodioId].FirstOrDefault(),
            i.EspecialidadCodigo, i.EspecialidadNombre, i.Prioridad, i.Motivo, i.ResumenClinico, profesionales.GetValueOrDefault(i.SolicitadaPorProfesionalId), i.SolicitadaEn,
            i.VenceEn, InterconsultaTransicionValidator.EsperaRespuesta(i.Estado) && i.VenceEn < ahora, i.Estado, i.InterconsultorProfesionalId,
            i.InterconsultorProfesionalId is Guid p ? profesionales.GetValueOrDefault(p) : null, i.AceptadaEn, i.RespondidaEn, i.RespuestaResumen,
            i.RespuestaHistoriaClinicaId is Guid h && historias.TryGetValue(h, out var nh) ? $"Historia {nh}"
                : i.RespuestaDocumentoId is Guid d && documentos.TryGetValue(d, out var nd) ? $"Evolucion {nd}" : null,
            i.CerradaEn, i.CierreMotivo)).ToList();
    }
}
