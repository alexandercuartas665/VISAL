using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20 Ola 1 (doc 4 seccion 3.1, D4). Fuentes en orden: (1) turno de asignacion del profesional del usuario,
/// sin cierre de periodo, en una asignacion del paciente; (2) participante activo (Hasta null) de un episodio del
/// paciente; (3) rol Owner/Admin del tenant, o SuperAdmin de plataforma sin membresia; (4) permiso
/// <c>historias.revisar</c> del rol. Sin <c>TenantUser.ProfesionalId</c> las fuentes (1) y (2) dan false.
/// Cache 60 s por (tenant, usuario, paciente). Todas las consultas van con el filtro de tenant.
/// </summary>
public sealed class RelacionAsistencialResolver(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IMemoryCache cache)
    : IRelacionAsistencialResolver
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);
    public const string PermisoRevisar = "historias.revisar";

    public async Task<RelacionAsistencialDto> ResolverAsync(Guid usuarioId, Guid pacienteId, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid || pacienteId == Guid.Empty) { return new(false, null); }
        var key = $"relacion-asistencial:{tid}:{usuarioId}:{pacienteId}";
        if (cache.TryGetValue(key, out RelacionAsistencialDto? cached) && cached is not null) { return cached; }

        using var db = dbFactory.Create();
        var dto = await ResolverSinCacheAsync(db, usuarioId, pacienteId, ct);
        cache.Set(key, dto, CacheTtl);
        return dto;
    }

    internal static async Task<RelacionAsistencialDto> ResolverSinCacheAsync(
        IApplicationDbContext db, Guid usuarioId, Guid pacienteId, CancellationToken ct)
    {
        var tu = await db.TenantUsers.AsNoTracking()
            .Where(t => t.PlatformUserId == usuarioId)
            .Select(t => new { t.ProfesionalId, t.TenantRole, t.RolId })
            .FirstOrDefaultAsync(ct);

        if (tu?.ProfesionalId is Guid prof)
        {
            // (1) Homecare: el profesional vive en AsignacionTurno; "activo" = turno sin cierre de periodo.
            var turnoId = await db.AsignacionTurnos.AsNoTracking()
                .Where(t => t.ProfesionalId == prof && t.CierrePeriodoId == null
                    && db.Asignaciones.Any(a => a.Id == t.AsignacionId && a.PacienteId == pacienteId))
                .Select(t => (Guid?)t.Id)
                .FirstOrDefaultAsync(ct);
            if (turnoId is Guid tId) { return new(true, $"asignacion_turno:{tId}"); }

            // (2) Fase 8.1: participante activo de un episodio del paciente.
            var partId = await db.EpisodioParticipantes.AsNoTracking()
                .Where(p => p.ProfesionalId == prof && p.Hasta == null
                    && db.Episodios.Any(e => e.Id == p.EpisodioId && e.PacienteId == pacienteId))
                .Select(p => (Guid?)p.Id)
                .FirstOrDefaultAsync(ct);
            if (partId is Guid pId) { return new(true, $"episodio_participante:{pId}"); }
        }

        // (3) Rol del tenant. Sin membresia en el tenant: solo el SuperAdmin de plataforma (el login lo trata como Owner).
        if (tu is null)
        {
            var esSuperAdmin = await db.PlatformUsers.AsNoTracking()
                .AnyAsync(u => u.Id == usuarioId && u.PlatformRole == PlatformRole.SuperAdmin, ct);
            return esSuperAdmin ? new(true, "rol:SuperAdmin") : new(false, null);
        }
        if (tu.TenantRole is TenantRole.Owner or TenantRole.Admin) { return new(true, $"rol:{tu.TenantRole}"); }

        // (4) Permiso de auditoria interna.
        if (tu.RolId is Guid rolId
            && await db.RolPermisos.AsNoTracking().AnyAsync(p => p.RolId == rolId && p.Modulo == PermisoRevisar && p.Ver, ct))
        {
            return new(true, "permiso:" + PermisoRevisar);
        }
        return new(false, null);
    }
}

/// <summary>
/// Capa 20 Ola 1: modo observacion. Siempre permite y solo informa la relacion asistencial; el bloqueo por
/// <c>HabilitadoProduccion &amp;&amp; ExigirRelacionAsistencial</c> y el acceso de emergencia llegan con la Ola 2 recortada.
/// </summary>
public sealed class ClinicalAccessGuard(IRelacionAsistencialResolver resolver) : IClinicalAccessGuard
{
    public async Task<AccesoClinicoDecision> EvaluarAsync(Guid usuarioId, Guid pacienteId, ObjetoClinicoTipo objetoTipo, CancellationToken ct = default)
    {
        var rel = await resolver.ResolverAsync(usuarioId, pacienteId, ct);
        return new AccesoClinicoDecision(AccesoClinicoResultado.Permitido, rel.TieneRelacion, null, null);
    }
}
