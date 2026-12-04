using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20 Ola 1: singleton <see cref="PoliticaAccesoClinico"/> por tenant (patron <c>RevisionPolicyService</c>).
/// GetAsync nunca null: sin fila devuelve los defaults sin crearla; SaveAsync hace upsert, audita
/// (<c>plataforma.politica_acceso_clinico.guardar</c>) e invalida el cache del tenant (TTL 5 min).
/// </summary>
public sealed class PoliticaAccesoClinicoService(
    IApplicationDbContextFactory dbFactory, ITenantContext tenant, IMemoryCache cache, IAuditWriter audit) : IPoliticaAccesoClinicoService
{
    private const string CacheKeyPrefix = "politica-acceso-clinico:";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    /// <summary>Doc 3 seccion 3: la retencion nunca es menor a 60 meses.</summary>
    public const int RetencionMinimaMeses = 60;

    public async Task<PoliticaAccesoClinicoDto> GetAsync(CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { return PoliticaAccesoClinicoDto.Defaults; }
        var key = CacheKeyPrefix + tid;
        if (cache.TryGetValue(key, out PoliticaAccesoClinicoDto? cached) && cached is not null) { return cached; }

        using var db = dbFactory.Create();
        var row = await db.PoliticasAccesoClinico.AsNoTracking().FirstOrDefaultAsync(ct);
        var dto = row is null ? PoliticaAccesoClinicoDto.Defaults : PoliticaAccesoClinicoDto.Desde(row);
        cache.Set(key, dto, CacheTtl);
        return dto;
    }

    public async Task<PoliticaAccesoClinicoDto> SaveAsync(PoliticaAccesoClinicoDto dto, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para guardar la politica de acceso clinico."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException("Sin usuario activo para guardar la politica de acceso clinico."); }
        Validar(dto);

        using var db = dbFactory.Create();
        var row = await db.PoliticasAccesoClinico.FirstOrDefaultAsync(ct);
        var antes = row is null ? null : PoliticaAccesoClinicoDto.Desde(row);
        if (row is null)
        {
            row = new PoliticaAccesoClinico { TenantId = tid };
            db.PoliticasAccesoClinico.Add(row);
        }
        row.HabilitadoProduccion = dto.HabilitadoProduccion;
        row.AuditarLecturaHabilitada = dto.AuditarLecturaHabilitada;
        row.AuditarBusquedasPaciente = dto.AuditarBusquedasPaciente;
        row.RetencionAuditLecturaMeses = dto.RetencionAuditLecturaMeses;
        row.AlertarLecturasNoAsignadasPorUsuarioDia = dto.AlertarLecturasNoAsignadasPorUsuarioDia;
        row.ExigirRelacionAsistencial = dto.ExigirRelacionAsistencial;
        row.BreakTheGlassHabilitado = dto.BreakTheGlassHabilitado;
        row.BreakTheGlassDuracionMin = dto.BreakTheGlassDuracionMin;
        row.BreakTheGlassJustificacionMinChars = dto.BreakTheGlassJustificacionMinChars;
        row.BreakTheGlassRevisionMaxHoras = dto.BreakTheGlassRevisionMaxHoras;
        row.BreakTheGlassNotificarOwnerEmail = dto.BreakTheGlassNotificarOwnerEmail;
        row.MfaObligatoriaOwnerAdmin = dto.MfaObligatoriaOwnerAdmin;
        row.MfaObligatoriaPermisosCsv = NormalizarCsv(dto.MfaObligatoriaPermisosCsv);
        row.MfaGraciaDias = dto.MfaGraciaDias;
        row.MfaRecordarDispositivoDias = dto.MfaRecordarDispositivoDias;
        row.SesionMaxHoras = dto.SesionMaxHoras;
        row.SesionInactividadMin = dto.SesionInactividadMin;
        row.SesionesConcurrentesMax = dto.SesionesConcurrentesMax;
        row.LoginIntentosMax = dto.LoginIntentosMax;
        row.LoginBloqueoMin = dto.LoginBloqueoMin;
        row.CerrarSesionesAlCambiarRol = dto.CerrarSesionesAlCambiarRol;

        var despues = PoliticaAccesoClinicoDto.Desde(row);
        audit.Write(db, actor, "plataforma.politica_acceso_clinico.guardar", nameof(PoliticaAccesoClinico), row.Id,
            antes, despues, tenantId: tid);
        await db.SaveChangesAsync(ct);
        cache.Remove(CacheKeyPrefix + tid);
        return despues;
    }

    internal static void Validar(PoliticaAccesoClinicoDto d)
    {
        // Unica regla de negocio del doc 3: retencion >= 60 meses. El resto solo evita valores sin sentido
        // (negativos, o 0 donde el formulario no ofrece "0 = desactivado").
        if (d.RetencionAuditLecturaMeses < RetencionMinimaMeses)
        {
            throw new InvalidOperationException($"La auditoria de lectura se conserva minimo {RetencionMinimaMeses} meses.");
        }
        Minimo(d.AlertarLecturasNoAsignadasPorUsuarioDia, 1, "El umbral de alerta de lecturas sin relacion asistencial debe ser mayor que cero.");
        Minimo(d.BreakTheGlassDuracionMin, 1, "La duracion del acceso de emergencia debe ser mayor que cero.");
        Minimo(d.BreakTheGlassJustificacionMinChars, 1, "La justificacion minima del acceso de emergencia debe ser mayor que cero.");
        Minimo(d.BreakTheGlassRevisionMaxHoras, 1, "El plazo para revisar un acceso de emergencia debe ser mayor que cero.");
        Minimo(d.MfaGraciaDias, 0, "Los dias de gracia del segundo factor no pueden ser negativos.");
        Minimo(d.SesionMaxHoras, 1, "La duracion maxima de la sesion debe ser mayor que cero.");
        Minimo(d.SesionInactividadMin, 0, "El cierre por inactividad no puede ser negativo.");
        Minimo(d.SesionesConcurrentesMax, 0, "Las sesiones simultaneas no pueden ser negativas.");
        Minimo(d.LoginIntentosMax, 1, "Los intentos de inicio de sesion deben ser mayores que cero.");
        Minimo(d.LoginBloqueoMin, 1, "Los minutos de bloqueo deben ser mayores que cero.");
    }

    private static void Minimo(int v, int min, string mensaje)
    {
        if (v < min) { throw new InvalidOperationException(mensaje); }
    }

    internal static string NormalizarCsv(string? csv) => string.Join(',',
        (csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.ToLowerInvariant()).Distinct());
}
