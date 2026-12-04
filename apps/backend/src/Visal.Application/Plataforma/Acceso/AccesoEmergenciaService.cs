using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20 Ola 2 recortada (doc 3 seccion 2, doc 4 seccion 3.1): acceso de emergencia. Contexto corto por operacion.
/// Auditoria en super_admin_audit_logs (<c>plataforma.acceso_emergencia.solicitar/revocar/revisar</c>) con solo ids,
/// motivo, vencimiento y revision en new_value (sin nombre ni documento del paciente); la justificacion va en reason.
/// </summary>
public sealed class AccesoEmergenciaService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IPoliticaAccesoClinicoService politicas,
    IAuditWriter audit,
    IClinicalAccessOrigen origen,
    IPlataformaAlertNotifier notifier,
    ILogger<AccesoEmergenciaService> logger) : IAccesoEmergenciaService
{
    public const string PermisoSolicitar = "historias.acceso_emergencia";
    public const string PermisoRevisar = "plataforma.accesos_emergencia.revisar";
    public const int MaxFilasListado = 500;
    private const int MotivoRevocarMin = 5;

    public async Task<AccesoEmergenciaDto> SolicitarAsync(SolicitarAccesoEmergenciaCmd cmd, bool tienePermiso, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var (tid, uid) = Contexto();
        if (!tienePermiso) { throw new InvalidOperationException("No tiene permiso para solicitar acceso de emergencia."); }
        var pol = await politicas.GetAsync(ct);
        if (!pol.BreakTheGlassHabilitado) { throw new InvalidOperationException("El acceso de emergencia esta deshabilitado en la politica de acceso clinico."); }
        if (!Enum.IsDefined(cmd.Motivo)) { throw new InvalidOperationException("Seleccione el motivo del acceso de emergencia."); }
        var justificacion = (cmd.Justificacion ?? "").Trim();
        if (justificacion.Length < pol.BreakTheGlassJustificacionMinChars)
        {
            throw new InvalidOperationException($"La justificacion debe tener al menos {pol.BreakTheGlassJustificacionMinChars} caracteres.");
        }
        if (justificacion.Length > 2000) { throw new InvalidOperationException("La justificacion no puede superar 2000 caracteres."); }

        AccesoEmergencia nuevo;
        using (var db = dbFactory.Create())
        {
            if (!await db.Pacientes.AsNoTracking().AnyAsync(p => p.Id == cmd.PacienteId, ct))
            {
                throw new InvalidOperationException("El paciente no existe en esta entidad.");
            }
            if (cmd.EpisodioId is Guid eid && !await db.Episodios.AsNoTracking().AnyAsync(e => e.Id == eid && e.PacienteId == cmd.PacienteId, ct))
            {
                throw new InvalidOperationException("El episodio no corresponde al paciente.");
            }

            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var ahora = DateTimeOffset.UtcNow;
            // Vencimiento perezoso en la MISMA transaccion: libera el UNIQUE parcial (estado = 0) de los vencidos.
            await MarcarVencidosAsync(db, ahora, ct);

            var vigente = await db.AccesosEmergencia.AsNoTracking()
                .FirstOrDefaultAsync(a => a.UsuarioId == uid && a.PacienteId == cmd.PacienteId && a.Estado == AccesoEmergenciaEstado.Activo && a.VenceEn > ahora, ct);
            if (vigente is not null)
            {
                await tx.CommitAsync(ct);
                return (await ADtosAsync(db, new[] { vigente }, ahora, ct))[0];
            }

            nuevo = new AccesoEmergencia
            {
                TenantId = tid,
                UsuarioId = uid,
                ProfesionalId = await db.TenantUsers.AsNoTracking().Where(t => t.PlatformUserId == uid).Select(t => t.ProfesionalId).FirstOrDefaultAsync(ct),
                PacienteId = cmd.PacienteId,
                EpisodioId = cmd.EpisodioId,
                Motivo = cmd.Motivo,
                Justificacion = justificacion,
                SolicitadoEn = ahora,
                VenceEn = ahora.AddMinutes(pol.BreakTheGlassDuracionMin),
                RevisionVenceEn = ahora.AddHours(pol.BreakTheGlassRevisionMaxHoras),
                IpAddress = Recortar(origen.IpAddress, 64),
            };
            db.AccesosEmergencia.Add(nuevo);
            audit.Write(db, uid, "plataforma.acceso_emergencia.solicitar", nameof(AccesoEmergencia), nuevo.Id, null,
                new { nuevo.Id, nuevo.UsuarioId, nuevo.PacienteId, nuevo.EpisodioId, Motivo = nuevo.Motivo.ToString(), nuevo.VenceEn, nuevo.RevisionVenceEn, origen.CorrelationId },
                tid, reason: justificacion);
            try
            {
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            catch (DbUpdateException ex) when (EsViolacionUnica(ex))
            {
                // Carrera: otra peticion del mismo usuario creo el acceso activo entre la consulta y el insert.
                await tx.RollbackAsync(CancellationToken.None);
                var existente = await GetActivoAsync(uid, cmd.PacienteId, ct);
                if (existente is not null) { return existente; }
                throw new InvalidOperationException("No se pudo registrar el acceso de emergencia. Intente de nuevo.", ex);
            }
        }

        if (pol.BreakTheGlassNotificarOwnerEmail)
        {
            await notifier.NotificarAsync(await AlertaSolicitudAsync(nuevo, ct), ct);
        }
        using var lectura = dbFactory.Create();
        return (await ADtosAsync(lectura, new[] { nuevo }, DateTimeOffset.UtcNow, ct))[0];
    }

    public async Task<AccesoEmergenciaDto?> GetActivoAsync(Guid usuarioId, Guid pacienteId, CancellationToken ct = default)
    {
        if (tenant.TenantId is null || pacienteId == Guid.Empty) { return null; }
        using var db = dbFactory.Create();
        var ahora = DateTimeOffset.UtcNow;
        var fila = await db.AccesosEmergencia.AsNoTracking()
            .Where(a => a.UsuarioId == usuarioId && a.PacienteId == pacienteId && a.Estado == AccesoEmergenciaEstado.Activo && a.VenceEn > ahora)
            .OrderByDescending(a => a.VenceEn)
            .FirstOrDefaultAsync(ct);
        return fila is null ? null : (await ADtosAsync(db, new[] { fila }, ahora, ct))[0];
    }

    public async Task<AccesoEmergenciaDto> RevocarAsync(Guid id, Guid usuarioId, string motivo, bool tienePermisoRevisar = false, CancellationToken ct = default)
    {
        var (tid, _) = Contexto();
        var texto = (motivo ?? "").Trim();
        if (texto.Length < MotivoRevocarMin) { throw new InvalidOperationException($"Escriba el motivo de la revocacion (minimo {MotivoRevocarMin} caracteres)."); }
        if (texto.Length > 1000) { throw new InvalidOperationException("El motivo de la revocacion no puede superar 1000 caracteres."); }

        using var db = dbFactory.Create();
        var fila = await db.AccesosEmergencia.FirstOrDefaultAsync(a => a.Id == id, ct)
            ?? throw new InvalidOperationException("El acceso de emergencia no existe.");
        if (fila.UsuarioId != usuarioId && !tienePermisoRevisar)
        {
            throw new InvalidOperationException("Solo el solicitante o un revisor de accesos de emergencia puede revocarlo.");
        }
        var ahora = DateTimeOffset.UtcNow;
        if (fila.Estado != AccesoEmergenciaEstado.Activo || fila.VenceEn <= ahora)
        {
            throw new InvalidOperationException("El acceso de emergencia ya no esta activo.");
        }
        fila.Estado = AccesoEmergenciaEstado.Revocado;
        fila.RevocadoEn = ahora;
        fila.RevocadoPorUsuarioId = usuarioId;
        fila.RevocadoMotivo = texto;
        audit.Write(db, usuarioId, "plataforma.acceso_emergencia.revocar", nameof(AccesoEmergencia), fila.Id,
            new { Estado = AccesoEmergenciaEstado.Activo.ToString() },
            new { fila.Id, fila.UsuarioId, fila.PacienteId, Estado = fila.Estado.ToString(), fila.RevocadoEn, fila.VenceEn },
            tid, reason: texto);
        await db.SaveChangesAsync(ct);
        return (await ADtosAsync(db, new[] { fila }, ahora, ct))[0];
    }

    public async Task<AccesoEmergenciaDto> RevisarAsync(RevisarAccesoEmergenciaCmd cmd, bool tienePermisoRevisar, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var (tid, uid) = Contexto();
        if (!tienePermisoRevisar) { throw new InvalidOperationException("No tiene permiso para revisar accesos de emergencia."); }
        if (cmd.Revision == AccesoEmergenciaRevision.Pendiente || !Enum.IsDefined(cmd.Revision))
        {
            throw new InvalidOperationException("Seleccione el resultado de la revision.");
        }
        var nota = string.IsNullOrWhiteSpace(cmd.Nota) ? null : cmd.Nota.Trim();
        if (nota is { Length: > 2000 }) { throw new InvalidOperationException("La nota de revision no puede superar 2000 caracteres."); }

        using var db = dbFactory.Create();
        var fila = await db.AccesosEmergencia.FirstOrDefaultAsync(a => a.Id == cmd.AccesoId, ct)
            ?? throw new InvalidOperationException("El acceso de emergencia no existe.");
        if (fila.UsuarioId == uid) { throw new InvalidOperationException("Quien solicito el acceso de emergencia no puede revisarlo."); }
        // Justificado y No justificado cierran la revision; "Requiere investigacion" es intermedio y admite el resultado final.
        if (fila.Revision is AccesoEmergenciaRevision.Justificado or AccesoEmergenciaRevision.NoJustificado)
        {
            throw new InvalidOperationException("Este acceso de emergencia ya fue revisado.");
        }
        var antes = fila.Revision;
        fila.Revision = cmd.Revision;
        fila.RevisadoPorUsuarioId = uid;
        fila.RevisadoEn = DateTimeOffset.UtcNow;
        fila.RevisionNota = nota;
        audit.Write(db, uid, "plataforma.acceso_emergencia.revisar", nameof(AccesoEmergencia), fila.Id,
            new { Revision = antes.ToString() },
            new { fila.Id, fila.UsuarioId, fila.PacienteId, Revision = fila.Revision.ToString(), fila.RevisadoEn },
            tid, reason: nota);
        await db.SaveChangesAsync(ct);
        return (await ADtosAsync(db, new[] { fila }, DateTimeOffset.UtcNow, ct))[0];
    }

    public async Task<IReadOnlyList<AccesoEmergenciaDto>> ListarAsync(AccesoEmergenciaFiltro filtro, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        if (tenant.TenantId is null) { return Array.Empty<AccesoEmergenciaDto>(); }
        using var db = dbFactory.Create();
        var ahora = DateTimeOffset.UtcNow;
        var q = db.AccesosEmergencia.AsNoTracking().AsQueryable();
        if (filtro.Estado is AccesoEmergenciaEstado est)
        {
            // Estado efectivo: un Activo con VenceEn pasado cuenta como Vencido.
            q = est switch
            {
                AccesoEmergenciaEstado.Activo => q.Where(a => a.Estado == AccesoEmergenciaEstado.Activo && a.VenceEn > ahora),
                AccesoEmergenciaEstado.Vencido => q.Where(a => a.Estado == AccesoEmergenciaEstado.Vencido
                    || (a.Estado == AccesoEmergenciaEstado.Activo && a.VenceEn <= ahora)),
                _ => q.Where(a => a.Estado == est),
            };
        }
        if (filtro.Revision is AccesoEmergenciaRevision rev) { q = q.Where(a => a.Revision == rev); }
        if (filtro.UsuarioId is Guid u) { q = q.Where(a => a.UsuarioId == u); }
        if (filtro.PacienteId is Guid p) { q = q.Where(a => a.PacienteId == p); }
        if (filtro.Desde is DateTimeOffset d) { q = q.Where(a => a.SolicitadoEn >= d); }
        if (filtro.Hasta is DateTimeOffset h) { q = q.Where(a => a.SolicitadoEn < h); }
        var filas = await q
            .OrderBy(a => a.Revision == AccesoEmergenciaRevision.Pendiente ? 0 : 1)
            .ThenBy(a => a.Revision == AccesoEmergenciaRevision.Pendiente ? a.RevisionVenceEn : DateTimeOffset.MaxValue)
            .ThenByDescending(a => a.SolicitadoEn)
            .Take(MaxFilasListado)
            .ToListAsync(ct);
        return await ADtosAsync(db, filas, ahora, ct);
    }

    public async Task<int> ExpirarVencidosAsync(CancellationToken ct = default)
    {
        if (tenant.TenantId is null) { return 0; }
        using var db = dbFactory.Create();
        return await MarcarVencidosAsync(db, DateTimeOffset.UtcNow, ct);
    }

    /// <summary>Marca Vencido los Activo con VenceEn &lt;= ahora del tenant y guarda en <paramref name="db"/> (dentro de la transaccion del llamador si la hay).</summary>
    private static async Task<int> MarcarVencidosAsync(IApplicationDbContext db, DateTimeOffset ahora, CancellationToken ct)
    {
        var vencidos = await db.AccesosEmergencia
            .Where(a => a.Estado == AccesoEmergenciaEstado.Activo && a.VenceEn <= ahora)
            .ToListAsync(ct);
        foreach (var a in vencidos) { a.Estado = AccesoEmergenciaEstado.Vencido; }
        if (vencidos.Count > 0) { await db.SaveChangesAsync(ct); }
        return vencidos.Count;
    }

    private async Task<PlataformaAlerta> AlertaSolicitudAsync(AccesoEmergencia a, CancellationToken ct)
    {
        string solicitante;
        using (var db = dbFactory.Create())
        {
            var nombres = await AuditLecturaConsultaService.NombresUsuariosAsync(db, new[] { a.UsuarioId }, ct);
            solicitante = AuditLecturaConsultaService.Nombre(nombres, a.UsuarioId);
        }
        var vence = a.VenceEn.ToOffset(TimeSpan.FromHours(-5)).ToString("yyyy-MM-dd HH:mm");
        var revisar = a.RevisionVenceEn.ToOffset(TimeSpan.FromHours(-5)).ToString("yyyy-MM-dd HH:mm");
        var cuerpo =
            "Se registro un acceso de emergencia a una historia clinica.\n\n" +
            $"Solicitante: {solicitante}\n" +
            $"Motivo: {AccesoEmergenciaEtiquetas.Motivo(a.Motivo)}\n" +
            $"Vence: {vence} (hora Colombia)\n" +
            $"Revisar antes de: {revisar}\n\n" +
            "Reviselo en VISAL: Centro de operaciones > Accesos de emergencia (/admin/plataforma).\n" +
            "Si llegan varias solicitudes seguidas, este correo se envia una sola vez; el detalle completo esta en esa pantalla.\n\n" +
            "Mensaje automatico de VISAL. No responda a este correo.";
        return new PlataformaAlerta(PlataformaAlertTipos.BtgSolicitado, "Acceso de emergencia registrado en VISAL", cuerpo, a.Id);
    }

    private async Task<IReadOnlyList<AccesoEmergenciaDto>> ADtosAsync(IApplicationDbContext db, IReadOnlyList<AccesoEmergencia> filas,
        DateTimeOffset ahora, CancellationToken ct)
    {
        if (filas.Count == 0) { return Array.Empty<AccesoEmergenciaDto>(); }
        var usuarios = filas.Select(f => f.UsuarioId)
            .Concat(filas.Where(f => f.RevocadoPorUsuarioId.HasValue).Select(f => f.RevocadoPorUsuarioId!.Value))
            .Concat(filas.Where(f => f.RevisadoPorUsuarioId.HasValue).Select(f => f.RevisadoPorUsuarioId!.Value));
        var nombres = await AuditLecturaConsultaService.NombresUsuariosAsync(db, usuarios, ct);
        var pacIds = filas.Select(f => f.PacienteId).Distinct().ToList();
        var docs = await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.TipoDocumento, p.NumeroDocumento })
            .ToDictionaryAsync(p => p.Id, p => AuditLecturaConsultaService.Enmascarar(p.TipoDocumento, p.NumeroDocumento), ct);
        return filas.Select(f =>
        {
            var vigente = f.Estado == AccesoEmergenciaEstado.Activo && f.VenceEn > ahora;
            var estado = f.Estado == AccesoEmergenciaEstado.Activo && !vigente ? AccesoEmergenciaEstado.Vencido : f.Estado;
            return new AccesoEmergenciaDto(f.Id, f.UsuarioId, AuditLecturaConsultaService.Nombre(nombres, f.UsuarioId), f.ProfesionalId, f.PacienteId,
                docs.TryGetValue(f.PacienteId, out var d) ? d : "-", f.EpisodioId, f.Motivo, f.Justificacion, f.SolicitadoEn, f.VenceEn, estado, vigente,
                f.RevocadoEn, f.RevocadoPorUsuarioId is Guid r ? AuditLecturaConsultaService.Nombre(nombres, r) : null, f.RevocadoMotivo,
                f.Revision, f.RevisadoPorUsuarioId is Guid v ? AuditLecturaConsultaService.Nombre(nombres, v) : null, f.RevisadoEn, f.RevisionNota,
                f.RevisionVenceEn, f.Revision == AccesoEmergenciaRevision.Pendiente && f.RevisionVenceEn <= ahora, f.LecturasRegistradas, f.IpAddress);
        }).ToList();
    }

    private (Guid Tenant, Guid Usuario) Contexto()
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("No hay una entidad activa."); }
        if (tenant.UserId is not Guid uid || uid == Guid.Empty) { throw new InvalidOperationException("No hay un usuario activo."); }
        return (tid, uid);
    }

    private static bool EsViolacionUnica(DbUpdateException ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            if (e.GetType().GetProperty("SqlState")?.GetValue(e) as string == "23505") { return true; }
        }
        return false;
    }

    private static string? Recortar(string? s, int max) => s is null ? null : (s.Length <= max ? s : s[..max]);
}

/// <summary>Etiquetas en espanol para la UI y el correo.</summary>
public static class AccesoEmergenciaEtiquetas
{
    public static string Motivo(AccesoEmergenciaMotivo m) => m switch
    {
        AccesoEmergenciaMotivo.PacienteCriticoSinAsignacion => "Paciente critico sin profesional asignado",
        AccesoEmergenciaMotivo.ProfesionalTratanteNoDisponible => "Profesional tratante no disponible",
        AccesoEmergenciaMotivo.Interconsulta => "Interconsulta",
        AccesoEmergenciaMotivo.Traslado => "Traslado",
        AccesoEmergenciaMotivo.CodigoActivado => "Codigo de emergencia activado",
        AccesoEmergenciaMotivo.Otro => "Otro",
        _ => m.ToString(),
    };

    public static string Estado(AccesoEmergenciaEstado e) => e switch
    {
        AccesoEmergenciaEstado.Activo => "Activo",
        AccesoEmergenciaEstado.Vencido => "Vencido",
        AccesoEmergenciaEstado.Revocado => "Revocado",
        _ => e.ToString(),
    };

    public static string Revision(AccesoEmergenciaRevision r) => r switch
    {
        AccesoEmergenciaRevision.Pendiente => "Pendiente de revision",
        AccesoEmergenciaRevision.Justificado => "Justificado",
        AccesoEmergenciaRevision.NoJustificado => "No justificado",
        AccesoEmergenciaRevision.RequiereInvestigacion => "Requiere investigacion",
        _ => r.ToString(),
    };
}
