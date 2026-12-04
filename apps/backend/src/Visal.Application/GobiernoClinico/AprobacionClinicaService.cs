using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;

namespace Visal.Application.GobiernoClinico;

/// <summary>A4: unico sitio que traduce PlatformUser (contexto) -> TenantUser activo del tenant activo.</summary>
public sealed class UsuarioTenantActual(IApplicationDbContextFactory dbFactory, ITenantContext tenant) : IUsuarioTenantActual
{
    public async Task<Guid?> TenantUserIdAsync(CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid || tenant.UserId is not Guid uid) { return null; }
        using var db = dbFactory.Create();
        // TenantId explicito ademas del query filter: un usuario de plataforma puede ser miembro de varios tenants.
        return await db.TenantUsers.AsNoTracking()
            .Where(t => t.TenantId == tid && t.PlatformUserId == uid && t.Status == PlatformUserStatus.Active)
            .Select(t => (Guid?)t.Id)
            .FirstOrDefaultAsync(ct);
    }
}

/// <summary>Doc 4 seccion 3.1 (ADR-001 seccion 3). Contexto corto por operacion.</summary>
public sealed class AprobacionClinicaService(
    IApplicationDbContextFactory dbFactory, ITenantContext tenant, IUsuarioTenantActual usuarioActual,
    IAmbitoAprobacionRegistry ambitos, IAuditWriter audit, TimeProvider clock) : IAprobacionClinicaService
{
    public async Task<bool> PuedeAprobarAsync(Guid usuarioId, string ambito, Guid? sucursalId, CancellationToken ct = default)
    {
        if (tenant.TenantId is null || string.IsNullOrWhiteSpace(ambito)) { return false; }
        using var db = dbFactory.Create();
        return await EsAprobadorAsync(db, usuarioId, ambito, sucursalId, ct);
    }

    public async Task<bool> PuedeAprobarUsuarioActualAsync(string ambito, Guid? sucursalId, CancellationToken ct = default) =>
        await usuarioActual.TenantUserIdAsync(ct) is Guid tu && await PuedeAprobarAsync(tu, ambito, sucursalId, ct);

    public async Task AprobarAsync(string ambito, Guid objetoId, Guid? sucursalId, string? evidenciaUrl, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para aprobar."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException("Sin usuario activo para aprobar."); }
        var registro = ambitos.Buscar(ambito) ?? throw new InvalidOperationException($"El ambito de aprobacion \"{ambito}\" no esta registrado.");

        using var db = dbFactory.Create();
        var objeto = await registro.Cargar(db, objetoId, ct) ?? throw new InvalidOperationException("La version a aprobar no existe.");
        if (objeto.SucursalId != sucursalId)
        {
            throw new InvalidOperationException("La sede indicada no coincide con la de la version a aprobar.");
        }
        var aprobador = await usuarioActual.TenantUserIdAsync(ct);
        if (aprobador is not Guid tu || !await EsAprobadorAsync(db, tu, ambito, objeto.SucursalId, ct))
        {
            throw new InvalidOperationException($"El usuario no es aprobador clinico de \"{ambito}\" para esta sede.");
        }
        var error = ProtocoloEstadoValidator.Validar(objeto.Estado, ProtocoloEstado.Aprobado, new ContextoTransicionProtocolo(ViaAprobacionClinica: true));
        if (error is not null) { throw new InvalidOperationException(error); }

        var antes = new { Estado = objeto.Estado.ToString(), objeto.AprobadoPorUsuarioId, objeto.AprobadoEn, objeto.EvidenciaAprobacionUrl };
        objeto.Estado = ProtocoloEstado.Aprobado;
        objeto.AprobadoPorUsuarioId = tu;
        objeto.AprobadoEn = clock.GetUtcNow();
        objeto.EvidenciaAprobacionUrl = string.IsNullOrWhiteSpace(evidenciaUrl) ? null : evidenciaUrl.Trim();
        audit.Write(db, actor, "gobierno_clinico.aprobar", objeto.GetType().Name, objeto.Id, antes,
            new { Ambito = ambito, Estado = objeto.Estado.ToString(), objeto.AprobadoPorUsuarioId, objeto.AprobadoEn, objeto.EvidenciaAprobacionUrl, objeto.SucursalId },
            tenantId: tid);
        await db.SaveChangesAsync(ct);
    }

    private static Task<bool> EsAprobadorAsync(IApplicationDbContext db, Guid tenantUserId, string ambito, Guid? sucursalId, CancellationToken ct) =>
        db.AprobadoresClinicos.AsNoTracking().AnyAsync(a => a.Activo && a.UsuarioId == tenantUserId && a.Ambito == ambito
            && (a.SucursalId == null || a.SucursalId == sucursalId)
            // el aprobador tambien debe seguir activo como usuario del tenant
            && db.TenantUsers.Any(t => t.Id == a.UsuarioId && t.Status == PlatformUserStatus.Active), ct);
}
