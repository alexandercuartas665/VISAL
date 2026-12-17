using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Politica de hospitalizacion por sede (Capa 9 doc 3 seccion 10). Mismo patron que UrgenciasPolicyService: cache atada a un
/// token por empresa (una sede sin fila propia hereda, asi que cualquier cambio invalida todas), contexto corto por operacion.
/// </summary>
public sealed partial class HospitalizacionPolicyService(
    IApplicationDbContextFactory dbFactory, ITenantContext tenant, IMemoryCache cache, IAuditWriter audit, TimeProvider clock,
    IAprobacionClinicaService aprobacion, IUsuarioTenantActual usuarioActual) : IHospitalizacionPolicyService
{
    private const string Prefix = "hospitalizacion-policy:";
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public const string MsgHabilitada = "La sede esta habilitada: deshabilitala antes de cambiar la politica.";
    public const string MsgSinCamas = "Para habilitar la sede registra primero sus camas en Ubicaciones fisicas.";
    public const string MsgListaSinAprobar = "Hay una lista de egreso activa sin aprobar que usaria la sede: apruebala o retirala.";

    public Task<HospitalizacionPolicyDto> GetAsync(Guid sucursalId, CancellationToken ct = default) => LeerAsync(sucursalId, ct);

    public Task<HospitalizacionPolicyDto> GetDelTenantAsync(CancellationToken ct = default) => LeerAsync(null, ct);

    private async Task<HospitalizacionPolicyDto> LeerAsync(Guid? sucursalId, CancellationToken ct)
    {
        if (tenant.TenantId is not Guid tid) return HospitalizacionPolicyDto.Defaults(sucursalId);
        var key = Prefix + tid + ":" + (sucursalId?.ToString() ?? "tenant");
        // El dto se edita en la pantalla: se entrega siempre una copia de lo guardado en cache.
        if (cache.TryGetValue(key, out HospitalizacionPolicyDto? hit) && hit is not null) return hit with { };

        // El token se toma antes de leer: un cambio durante la lectura invalida tambien lo que se guarde aqui.
        var cts = cache.GetOrCreate(Prefix + tid + ":cts", e =>
        {
            e.Priority = CacheItemPriority.NeverRemove;
            return new CancellationTokenSource();
        })!;
        var token = new CancellationChangeToken(cts.Token);
        using var db = dbFactory.Create();
        var filas = await db.HospitalizacionPolicies.AsNoTracking().Include(p => p.Sucursal)
            .Where(p => p.SucursalId == sucursalId || p.SucursalId == null).ToListAsync(ct);
        var fila = filas.FirstOrDefault(p => p.SucursalId == sucursalId) ?? filas.FirstOrDefault();
        var dto = fila is null ? HospitalizacionPolicyDto.Defaults(sucursalId) : Dto(fila);
        cache.Set(key, dto, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl }.AddExpirationToken(token));
        return dto with { };
    }

    public async Task<IReadOnlyList<HospitalizacionPolicyDto>> ListarAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await db.HospitalizacionPolicies.AsNoTracking().Include(p => p.Sucursal).ToListAsync(ct);
        return filas.Select(Dto).OrderBy(p => p.SucursalId is null ? 0 : 1).ThenBy(p => p.SucursalNombre ?? "", StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<HospitalizacionPolicyDto> SaveAsync(HospitalizacionPolicyDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        var (tid, actor) = Contexto();
        using var db = dbFactory.Create();
        await ValidarSedeAsync(db, dto.SucursalId, ct);
        foreach (var (rol, destino) in new[]
        {
            (dto.EscalarAlertaARolId, "escalar las alertas"), (dto.RolTrabajoSocialId, "Trabajo Social"), (dto.RolPsiquiatriaId, "Psiquiatria"),
            (dto.RolCalidadId, "Calidad"), (dto.RolDireccionMedicaId, "Direccion Medica"), (dto.RolComiteInfeccionesId, "el comite de infecciones"),
            (dto.RolCoordinacionCamasId, "coordinacion de camas"),
        })
        {
            if (rol is Guid r && !await db.Roles.AnyAsync(x => x.Id == r && x.Activo, ct))
                throw new InvalidOperationException($"El rol elegido para {destino} no existe o esta inactivo.");
        }

        var fila = await db.HospitalizacionPolicies.Include(p => p.Sucursal).FirstOrDefaultAsync(p => p.SucursalId == dto.SucursalId, ct);
        var nueva = fila is null;
        fila ??= db.HospitalizacionPolicies.Add(new HospitalizacionPolicy { TenantId = tid, SucursalId = dto.SucursalId }).Entity;
        var antes = HospitalizacionPolicyDto.Valores(fila);
        dto.CopiarA(fila);
        fila.LimpiezaChecklistJson = string.IsNullOrWhiteSpace(fila.LimpiezaChecklistJson) ? null : fila.LimpiezaChecklistJson;
        var despues = HospitalizacionPolicyDto.Valores(fila);
        var cambios = despues.Where(x => !HospitalizacionPolicyDto.Igual(x.Key, antes[x.Key], x.Value)).Select(x => x.Key).ToList();
        if (!nueva && cambios.Count == 0) return Dto(fila);
        if (fila.HabilitadoProduccion) throw new InvalidOperationException(MsgHabilitada);
        if (fila.Estado != ProtocoloEstado.Borrador)
        {
            // La aprobacion anterior queda en la auditoria. Los formatos aprobados no dependen de estos valores.
            Exigir(ProtocoloEstadoValidator.Validar(fila.Estado, ProtocoloEstado.Borrador, new ContextoTransicionProtocolo()));
            (fila.Estado, fila.AprobadoPorUsuarioId, fila.AprobadoEn, fila.EvidenciaAprobacionUrl) = (ProtocoloEstado.Borrador, null, null, null);
        }
        Exigir(HospitalizacionPolicyValidator.Validar(fila, tieneChecklistActivo: true, formatosClinicosAprobados: true));

        audit.Write(db, actor, "hospitalizacion.policy.guardar", nameof(HospitalizacionPolicy), fila.Id,
            nueva ? null : cambios.ToDictionary(c => c, c => antes[c]),
            new { Valores = nueva ? despues : cambios.ToDictionary(c => c, c => despues[c]), fila.SucursalId, Estado = fila.Estado.ToString() }, tenantId: tid);
        await EpisodiosDb.GuardarAsync(db, ct, "Otro usuario acaba de crear la politica de esta sede. Actualiza la pantalla.");
        Invalidar(tid);
        return await LeerPorIdAsync(fila.Id, ct);
    }

    public async Task<HospitalizacionPolicyDto> AprobarAsync(Guid policyId, string? evidenciaUrl, CancellationToken ct = default)
    {
        var (tid, _) = Contexto();
        var actual = await LeerPorIdAsync(policyId, ct);
        await aprobacion.AprobarAsync(AmbitosAprobacion.HospitalizacionPolicy, policyId, actual.SucursalId, evidenciaUrl, ct);
        Invalidar(tid);
        return await LeerPorIdAsync(policyId, ct);
    }

    public async Task<HospitalizacionPolicyDto> HabilitarProduccionAsync(Guid policyId, bool habilitar, bool tienePermiso, CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException($"Habilitar o deshabilitar la sede requiere el permiso {HospitalizacionPermisos.PermPolicyAprobar}.");
        var (tid, actor) = Contexto();
        using var db = dbFactory.Create();
        var fila = await FilaAsync(db, policyId, ct);
        if (fila.HabilitadoProduccion == habilitar) return Dto(fila);   // idempotente
        fila.HabilitadoProduccion = habilitar;
        if (habilitar)
        {
            var listas = await ListasActivasAsync(db, fila.SucursalId, ct);
            Exigir(HospitalizacionPolicyValidator.Validar(fila,
                tieneChecklistActivo: listas.Any(l => l.ServicioTratante is null && l.AprobadoEn is not null && (l.SucursalId is null || l.SucursalId == fila.SucursalId)),
                formatosClinicosAprobados: await FormatosListosAsync(db, fila, ct)));
            // Una lista activada en pruebas sin aprobar ganaria a la aprobada en su servicio o sede.
            if (listas.Any(l => l.AprobadoEn is null)) throw new InvalidOperationException(MsgListaSinAprobar);
            if (!await TieneCamasAsync(db, fila.SucursalId, ct))
                throw new InvalidOperationException(MsgSinCamas);
        }
        audit.Write(db, actor, habilitar ? "hospitalizacion.policy.habilitar_sede" : "hospitalizacion.policy.deshabilitar_sede", nameof(HospitalizacionPolicy),
            fila.Id, new { HabilitadoProduccion = !habilitar }, new { HabilitadoProduccion = habilitar, fila.SucursalId }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        Invalidar(tid);
        return Dto(fila);
    }

    /// <summary>
    /// Listas activas que puede usar lo que gobierna la fila: las de la sede y las de la empresa; para la fila de la empresa,
    /// tambien las de las sedes que la heredan.
    /// </summary>
    private static Task<List<EgresoChecklistVersion>> ListasActivasAsync(IApplicationDbContext db, Guid? sucursalId, CancellationToken ct)
    {
        var activas = db.EgresoChecklistVersiones.AsNoTracking().Where(v => v.Estado == ProtocoloEstado.Activo);
        return (sucursalId is Guid s
            ? activas.Where(v => v.SucursalId == null || v.SucursalId == s)
            : activas.Where(v => v.SucursalId == null || !db.HospitalizacionPolicies.Any(p => p.SucursalId == v.SucursalId))).ToListAsync(ct);
    }

    /// <summary>La sede solo esta en la raiz del arbol: se baja desde ella por ubicaciones activas hasta encontrar una cama.</summary>
    private static async Task<bool> TieneCamasAsync(IApplicationDbContext db, Guid? sucursalId, CancellationToken ct)
    {
        var activas = await db.Locations.AsNoTracking().Where(l => l.Activo).Select(l => new { l.Id, l.ParentId, l.Nivel, l.SucursalId }).ToListAsync(ct);
        var hijos = activas.ToLookup(l => l.ParentId);
        var nivel = activas.Where(l => l.Nivel == LocationNivel.Sede && (sucursalId is null || l.SucursalId == sucursalId)).ToList();
        while (nivel.Count > 0)
        {
            if (nivel.Any(l => l.Nivel == LocationNivel.Cama)) return true;
            nivel = nivel.SelectMany(l => hijos[l.Id]).ToList();
        }
        return false;
    }

    private async Task<HospitalizacionPolicyDto> LeerPorIdAsync(Guid id, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        return Dto(await FilaAsync(db, id, ct));
    }

    private static async Task<HospitalizacionPolicy> FilaAsync(IApplicationDbContext db, Guid id, CancellationToken ct) =>
        await db.HospitalizacionPolicies.Include(p => p.Sucursal).FirstOrDefaultAsync(p => p.Id == id, ct)
            ?? throw new InvalidOperationException("La politica de hospitalizacion no existe.");

    private static HospitalizacionPolicyDto Dto(HospitalizacionPolicy p) =>
        HospitalizacionPolicyDto.Desde(p, p.Sucursal?.Nombre, p.SucursalId is null ? HospitalizacionPolicyOrigen.Tenant : HospitalizacionPolicyOrigen.Sede);

    private (Guid Tenant, Guid Actor) Contexto()
    {
        if (tenant.TenantId is not Guid tid) throw new InvalidOperationException("Sin empresa activa para configurar Hospitalizacion.");
        if (tenant.UserId is not Guid actor) throw new InvalidOperationException("Sin usuario activo para configurar Hospitalizacion.");
        return (tid, actor);
    }

    private static async Task ValidarSedeAsync(IApplicationDbContext db, Guid? sucursalId, CancellationToken ct)
    {
        if (sucursalId is Guid s && !await db.Sucursales.AnyAsync(x => x.Id == s, ct))
            throw new InvalidOperationException("La sede no existe en esta empresa.");
    }

    private static void Exigir(string? error)
    {
        if (error is not null) throw new InvalidOperationException(error);
    }

    private static void Exigir(IReadOnlyList<string> errores)
    {
        if (errores.Count > 0) throw new InvalidOperationException(string.Join(" ", errores));
    }

    private void Invalidar(Guid tid)
    {
        var key = Prefix + tid + ":cts";
        if (cache.TryGetValue(key, out CancellationTokenSource? cts) && cts is not null)
        {
            cache.Remove(key);
            cts.Cancel();
        }
    }
}
