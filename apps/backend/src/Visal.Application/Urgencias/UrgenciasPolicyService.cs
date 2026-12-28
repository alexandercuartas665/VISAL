using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 doc 3 seccion 9 y doc 4 seccion 3 (patron RevisionPolicyService con resolucion por sede, ADR-001 seccion 4).
/// Cache 5 min por (tenant, sede) atada a un token por tenant: guardar o aprobar CUALQUIER fila del tenant invalida
/// todas sus sedes (una sede sin fila propia hereda la del tenant).
/// </summary>
public sealed class UrgenciasPolicyService(
    IApplicationDbContextFactory dbFactory, ITenantContext tenant, IMemoryCache cache, IAuditWriter audit,
    IAprobacionClinicaService aprobacion) : IUrgenciasPolicyService
{
    private const string Prefix = "urgencias-policy:";
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public async Task<UrgenciasPolicyDto> GetAsync(Guid sucursalId, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { return UrgenciasPolicyDto.Defaults(sucursalId); }
        var key = Prefix + tid + ":" + sucursalId;
        if (cache.TryGetValue(key, out UrgenciasPolicyDto? hit) && hit is not null) { return hit; }

        using var db = dbFactory.Create();
        var filas = await db.UrgenciasPolicies.AsNoTracking()
            .Where(p => p.SucursalId == sucursalId || p.SucursalId == null)
            .Select(p => new { Fila = p, SucursalNombre = p.Sucursal != null ? p.Sucursal.Nombre : null })
            .ToListAsync(ct);
        var sede = filas.FirstOrDefault(f => f.Fila.SucursalId == sucursalId);
        var delTenant = filas.FirstOrDefault(f => f.Fila.SucursalId == null);
        var dto = sede is not null ? UrgenciasPolicyDto.Desde(sede.Fila, sede.SucursalNombre, UrgenciasPolicyOrigen.Sede)
            : delTenant is not null ? UrgenciasPolicyDto.Desde(delTenant.Fila, null, UrgenciasPolicyOrigen.Tenant)
            : UrgenciasPolicyDto.Defaults(sucursalId);
        Guardar(tid, key, dto);
        return dto;
    }

    public async Task<UrgenciasPolicyDto> GetDelTenantAsync(CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { return UrgenciasPolicyDto.Defaults(); }
        var key = Prefix + tid + ":tenant";
        if (cache.TryGetValue(key, out UrgenciasPolicyDto? hit) && hit is not null) { return hit; }
        using var db = dbFactory.Create();
        var fila = await db.UrgenciasPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.SucursalId == null, ct);
        var dto = fila is null ? UrgenciasPolicyDto.Defaults() : UrgenciasPolicyDto.Desde(fila, null, UrgenciasPolicyOrigen.Tenant);
        Guardar(tid, key, dto);
        return dto;
    }

    public async Task<IReadOnlyList<UrgenciasPolicyDto>> ListarAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await db.UrgenciasPolicies.AsNoTracking()
            .Select(p => new { Fila = p, SucursalNombre = p.Sucursal != null ? p.Sucursal.Nombre : null })
            .ToListAsync(ct);
        return filas
            .Select(f => UrgenciasPolicyDto.Desde(f.Fila, f.SucursalNombre, f.Fila.SucursalId is null ? UrgenciasPolicyOrigen.Tenant : UrgenciasPolicyOrigen.Sede))
            .OrderBy(p => p.SucursalId is null ? 0 : 1).ThenBy(p => p.SucursalNombre ?? "", StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<UrgenciasPolicyDto> SaveAsync(UrgenciasPolicyDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para guardar la politica de urgencias."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException("Sin usuario activo para guardar la politica de urgencias."); }

        using var db = dbFactory.Create();
        if (dto.SucursalId is Guid suc && !await db.Sucursales.AnyAsync(s => s.Id == suc, ct))
        {
            throw new InvalidOperationException("La sede no existe en esta empresa.");
        }
        if (dto.EscalarAlertaARolId is Guid rol && !await db.Roles.AnyAsync(r => r.Id == rol, ct))
        {
            throw new InvalidOperationException("El rol al que se escalan las alertas no existe en esta empresa.");
        }
        // Ola 8D (U9, P3): rol destino existente, del tenant (query filter) y activo.
        foreach (var (rolDestino, destino) in new[] { (dto.RolTrabajoSocialId, "Trabajo Social"), (dto.RolPsiquiatriaId, "Psiquiatria"), (dto.RolCalidadId, "Calidad") })
        {
            if (rolDestino is Guid r && !await db.Roles.AnyAsync(x => x.Id == r && x.Activo, ct))
            {
                throw new InvalidOperationException(MsgRolDestino(destino));
            }
        }
        // Ola 8D (U14, P4): los codigos de cada destinatario deben ser del catalogo del tenant.
        if (UrgenciasPolicyValidator.LeerDestinatariosWhatsApp(dto.CodigosWhatsAppDestinatariosJson) is { Count: > 0 } dest
            && dest.SelectMany(d => d.Tipos).Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } tipos)
        {
            var catalogo = await db.CodigoActivacionTipos.AsNoTracking().Select(t => t.Codigo).ToListAsync(ct);
            var faltan = tipos.Where(t => !catalogo.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
            if (faltan.Count > 0) { throw new InvalidOperationException($"Codigos que no estan en el catalogo: {string.Join(", ", faltan)}."); }
        }

        // R-fix H-R-7 (C-RF-1): los tipos certificantes deben ser del catalogo del tenant (query filter).
        if (UrgenciasPolicyValidator.LeerCertificantesTipos(dto.CertificantesTiposJson) is { Count: > 0 } tiposCert)
        {
            var existentes = await db.TiposProfesional.AsNoTracking().Where(t => tiposCert.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct);
            if (tiposCert.Distinct().Count() != existentes.Count) { throw new InvalidOperationException(MsgCertificantesTiposCatalogo); }
        }

        var fila = await db.UrgenciasPolicies.FirstOrDefaultAsync(p => p.SucursalId == dto.SucursalId, ct);
        var nueva = fila is null;
        if (fila is null)
        {
            fila = new UrgenciasPolicy { TenantId = tid, SucursalId = dto.SucursalId };
            db.UrgenciasPolicies.Add(fila);
        }
        var antes = nueva ? null : Configuracion(fila);
        var antesDestinatarios = fila.CodigosWhatsAppDestinatariosJson;
        Copiar(dto, fila);
        var despues = Configuracion(fila);
        // La auditoria lleva los telefonos enmascarados (Q-8D-8); la comparacion usa el JSON completo.
        if (!nueva && Equals(antes, despues) && antesDestinatarios == fila.CodigosWhatsAppDestinatariosJson)
        {
            return UrgenciasPolicyDto.Desde(fila, dto.SucursalNombre, Origen(fila));
        }
        // Ola 8B-2 (Q4): con la politica en produccion no se cambia nada; primero se quita de produccion (auditado).
        if (!nueva && fila.HabilitadoProduccion) { throw new InvalidOperationException(MsgHabilitadaEnProduccion); }

        if (!nueva && fila.Estado != ProtocoloEstado.Borrador)
        {
            // Doc 4 seccion 3: un cambio pide nueva aprobacion. La aprobacion anterior queda en la auditoria.
            var error = ProtocoloEstadoValidator.Validar(fila.Estado, ProtocoloEstado.Borrador, new ContextoTransicionProtocolo());
            if (error is not null) { throw new InvalidOperationException(error); }
            fila.Estado = ProtocoloEstado.Borrador;
            fila.AprobadoPorUsuarioId = null;
            fila.AprobadoEn = null;
            fila.EvidenciaAprobacionUrl = null;
        }
        var errores = UrgenciasPolicyValidator.Validar(fila).ToList();
        if (errores.Count > 0) { throw new InvalidOperationException(string.Join(" ", errores)); }

        audit.Write(db, actor, "urgencias.policy.guardar", nameof(UrgenciasPolicy), fila.Id, antes,
            new { Configuracion = despues, Estado = fila.Estado.ToString() }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        Invalidar(tid);
        return UrgenciasPolicyDto.Desde(fila, dto.SucursalNombre, Origen(fila));
    }

    public async Task<UrgenciasPolicyDto> AprobarAsync(Guid policyId, string? evidenciaUrl, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para aprobar la politica de urgencias."); }
        Guid? sucursalId;
        using (var db = dbFactory.Create())
        {
            var actual = await db.UrgenciasPolicies.AsNoTracking().Where(p => p.Id == policyId)
                .Select(p => new { p.SucursalId, p.HabilitadoProduccion }).FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("La politica de urgencias no existe.");
            sucursalId = actual.SucursalId;
            if (actual.HabilitadoProduccion && !await HayProtocoloActivoAprobadoAsync(db, sucursalId, ct))
            {
                throw new InvalidOperationException(ErrorProduccionSinProtocolo);
            }
        }
        await aprobacion.AprobarAsync(AmbitosAprobacion.UrgenciasPolicy, policyId, sucursalId, evidenciaUrl, ct);
        Invalidar(tid);
        using var lectura = dbFactory.Create();
        var fila = await lectura.UrgenciasPolicies.AsNoTracking()
            .Where(p => p.Id == policyId)
            .Select(p => new { Fila = p, SucursalNombre = p.Sucursal != null ? p.Sucursal.Nombre : null })
            .FirstAsync(ct);
        return UrgenciasPolicyDto.Desde(fila.Fila, fila.SucursalNombre, Origen(fila.Fila));
    }

    public async Task<UrgenciasPolicyDto> HabilitarProduccionAsync(Guid policyId, bool habilitar, bool tienePermiso, CancellationToken ct = default)
    {
        if (!tienePermiso) { throw new InvalidOperationException("Habilitar o quitar la politica de produccion requiere el permiso urgencias.habilitar_produccion."); }
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para cambiar la politica de urgencias."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException("Sin usuario activo para cambiar la politica de urgencias."); }
        using var db = dbFactory.Create();
        var fila = await db.UrgenciasPolicies.FirstOrDefaultAsync(p => p.Id == policyId, ct)
            ?? throw new InvalidOperationException("La politica de urgencias no existe.");
        var nombre = fila.SucursalId is Guid s ? await db.Sucursales.AsNoTracking().Where(x => x.Id == s).Select(x => x.Nombre).FirstOrDefaultAsync(ct) : null;
        if (fila.HabilitadoProduccion == habilitar) { return UrgenciasPolicyDto.Desde(fila, nombre, Origen(fila)); }   // idempotente
        if (habilitar)
        {
            if (fila.Estado < ProtocoloEstado.Aprobado) { throw new InvalidOperationException("Para habilitar produccion la politica debe estar aprobada."); }
            if (fila.PermitirProtocoloNoAprobado)
            {
                throw new InvalidOperationException("No se puede habilitar produccion y a la vez permitir protocolos no aprobados.");
            }
            if (!await HayProtocoloActivoAprobadoAsync(db, fila.SucursalId, ct)) { throw new InvalidOperationException(ErrorProduccionSinProtocolo); }
        }
        fila.HabilitadoProduccion = habilitar;
        var errores = UrgenciasPolicyValidator.Validar(fila);
        if (errores.Count > 0) { throw new InvalidOperationException(string.Join(" ", errores)); }
        audit.Write(db, actor, habilitar ? "urgencias.policy.habilitar_produccion" : "urgencias.policy.deshabilitar_produccion",
            nameof(UrgenciasPolicy), fila.Id, new { HabilitadoProduccion = !habilitar },
            new { HabilitadoProduccion = habilitar, Estado = fila.Estado.ToString(), fila.SucursalId }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        Invalidar(tid);
        return UrgenciasPolicyDto.Desde(fila, nombre, Origen(fila));
    }

    public const string MsgCertificantesTiposCatalogo = "Algun tipo de profesional certificante no existe en el catalogo de esta empresa.";

    public static string MsgRolDestino(string destino) => $"El rol elegido para {destino} no existe o esta inactivo.";

    public const string MsgHabilitadaEnProduccion = "La politica esta habilitada en produccion: quitala de produccion antes de cambiarla.";

    public const string ErrorProduccionSinProtocolo =
        "No se puede habilitar produccion: la sede no tiene un protocolo de triaje Activo y aprobado (propio de la sede o del tenant).";

    /// <summary>
    /// Ajuste 2C (doc 3 seccion 9, H-2B-1): HabilitadoProduccion exige al menos un ProtocoloTriajeVersion Activo con
    /// AprobadoEn resoluble para la sede (SucursalId = la sede o NULL del tenant). Para la fila del tenant
    /// (sucursalId null) solo cuentan los protocolos del tenant. El query filter del DbContext acota al tenant.
    /// </summary>
    private static Task<bool> HayProtocoloActivoAprobadoAsync(IApplicationDbContext db, Guid? sucursalId, CancellationToken ct) =>
        db.ProtocolosTriajeVersion.AsNoTracking().AnyAsync(p =>
            p.Estado == ProtocoloEstado.Activo && p.AprobadoEn != null
            && (p.SucursalId == null || p.SucursalId == sucursalId), ct);

    private static UrgenciasPolicyOrigen Origen(UrgenciasPolicy p) => p.SucursalId is null ? UrgenciasPolicyOrigen.Tenant : UrgenciasPolicyOrigen.Sede;

    /// <summary>
    /// Lo que edita la pantalla (sin gobierno): Estado, aprobacion y, desde la 8B-2 (U5), HabilitadoProduccion nunca salen
    /// del dto (HabilitarProduccionAsync).
    /// </summary>
    private static void Copiar(UrgenciasPolicyDto d, UrgenciasPolicy p)
    {
        p.PermitirProtocoloNoAprobado = d.PermitirProtocoloNoAprobado;
        p.NivelCriticoMax = d.NivelCriticoMax;
        p.CriticoSinUbicacionMin = d.CriticoSinUbicacionMin;
        p.OrdenNivelesAscendente = d.OrdenNivelesAscendente;
        p.KpiUmbralesJson = string.IsNullOrWhiteSpace(d.KpiUmbralesJson) ? "{}" : d.KpiUmbralesJson.Trim();
        p.OverrideRequiereSegundoUsuario = d.OverrideRequiereSegundoUsuario;
        p.OverrideMinChars = d.OverrideMinChars;
        p.EgresoMenorExigeCodigo = d.EgresoMenorExigeCodigo;   // IMP-152
        p.EscalarAlertaSinAcuseMin = d.EscalarAlertaSinAcuseMin;
        p.EscalarAlertaARolId = d.EscalarAlertaARolId;
        p.NnProlongadoHoras = d.NnProlongadoHoras;
        p.PrealertaSinLlegadaMin = d.PrealertaSinLlegadaMin;
        p.SeguirReevaluandoEnAtencion = d.SeguirReevaluandoEnAtencion;
        p.SaturacionAmarillaPct = d.SaturacionAmarillaPct;
        p.SaturacionRojaPct = d.SaturacionRojaPct;
        p.SaturacionNegraPct = d.SaturacionNegraPct;
        p.SaturacionAutomatica = d.SaturacionAutomatica;
        p.WorkerIntervaloSeg = d.WorkerIntervaloSeg;
        p.NotificarCodigosWhatsApp = d.NotificarCodigosWhatsApp;
        p.CodigosChecklistJson = string.IsNullOrWhiteSpace(d.CodigosChecklistJson) ? null : d.CodigosChecklistJson.Trim();
        p.TableroRefrescoSeg = d.TableroRefrescoSeg;
        p.HospitalesDesvioJson = NormalizarHospitales(d.HospitalesDesvioJson);
        // Ola 8D (U8, U9, U14, U15).
        p.ReservaTraumaMin = d.ReservaTraumaMin;
        p.RolTrabajoSocialId = d.RolTrabajoSocialId;
        p.RolPsiquiatriaId = d.RolPsiquiatriaId;
        p.RolCalidadId = d.RolCalidadId;
        p.CodigosWhatsAppDestinatariosJson = NormalizarDestinatarios(d.CodigosWhatsAppDestinatariosJson);
        p.SaturacionChecklistJson = NormalizarChecklist(d.SaturacionChecklistJson);
        p.CertificantesTiposJson = NormalizarCertificantes(d.CertificantesTiposJson);   // R-fix H-R-7
    }

    /// <summary>R-fix H-R-7: ids en minuscula; lista vacia = null; forma invalida se deja para el validador.</summary>
    private static string? NormalizarCertificantes(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var lista = UrgenciasPolicyValidator.LeerCertificantesTipos(json);
        if (lista is null) return json.Trim();
        return lista.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(lista.Select(g => g.ToString()));
    }

    /// <summary>Ola 8D (U14): nombres y telefonos recortados, tipos sin vacios; lista vacia = null; forma invalida se deja para el validador.</summary>
    private static string? NormalizarDestinatarios(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var lista = UrgenciasPolicyValidator.LeerDestinatariosWhatsApp(json);
        if (lista is null) return json.Trim();
        if (lista.Count == 0) return null;
        return System.Text.Json.JsonSerializer.Serialize(lista.Select(x => new { nombre = x.Nombre.Trim(), telefono = x.Telefono.Trim(), tipos = x.Tipos }));
    }

    /// <summary>Ola 8D (U15): items recortados, niveles sin items fuera; sin niveles = null; forma invalida se deja para el validador.</summary>
    private static string? NormalizarChecklist(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        var mapa = UrgenciasPolicyValidator.LeerSaturacionChecklist(json);
        if (mapa is null) return json.Trim();
        var limpio = UrgenciasPolicyValidator.SaturacionChecklistNiveles.Where(mapa.ContainsKey)
            .Select(n => (n, items: mapa[n].Select(i => i.Trim()).ToList())).Where(x => x.items.Count > 0)
            .ToDictionary(x => x.n, x => x.items);
        return limpio.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(limpio);
    }

    /// <summary>Q-8D-8: telefono enmascarado (ultimos 4 digitos) para auditoria y pantalla.</summary>
    public static string Enmascarar(string? telefono)
    {
        var t = telefono?.Trim() ?? "";
        return t.Length <= 4 ? new string('*', t.Length) : new string('*', t.Length - 4) + t[^4..];
    }

    private static string? DestinatariosAuditables(string? json) =>
        UrgenciasPolicyValidator.LeerDestinatariosWhatsApp(json) is { Count: > 0 } l
            ? string.Join("; ", l.Select(x => $"{x.Nombre.Trim()} {Enmascarar(x.Telefono)} [{string.Join(",", x.Tipos)}]"))
            : null;

    /// <summary>Lista recortada; vacia = null. Un JSON que no es lista se deja tal cual para que el validador lo rechace.</summary>
    private static string? NormalizarHospitales(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var lista = System.Text.Json.JsonSerializer.Deserialize<List<string?>>(json);
            if (lista is null || lista.Count == 0) return null;
            return System.Text.Json.JsonSerializer.Serialize(lista.Select(h => h?.Trim()).ToList());
        }
        catch (System.Text.Json.JsonException) { return json.Trim(); }
    }

    private static object Configuracion(UrgenciasPolicy p) => new ConfiguracionPolicy(
        p.HabilitadoProduccion, p.PermitirProtocoloNoAprobado, p.NivelCriticoMax, p.CriticoSinUbicacionMin, p.OrdenNivelesAscendente,
        p.KpiUmbralesJson, p.OverrideRequiereSegundoUsuario, p.OverrideMinChars, p.EscalarAlertaSinAcuseMin, p.EscalarAlertaARolId,
        p.NnProlongadoHoras, p.PrealertaSinLlegadaMin, p.SeguirReevaluandoEnAtencion, p.SaturacionAmarillaPct, p.SaturacionRojaPct,
        p.SaturacionNegraPct, p.SaturacionAutomatica, p.WorkerIntervaloSeg, p.NotificarCodigosWhatsApp, p.CodigosChecklistJson, p.TableroRefrescoSeg,
        p.HospitalesDesvioJson, p.ReservaTraumaMin, p.RolTrabajoSocialId, p.RolPsiquiatriaId, p.RolCalidadId,
        DestinatariosAuditables(p.CodigosWhatsAppDestinatariosJson), p.SaturacionChecklistJson, p.CertificantesTiposJson,
        p.EgresoMenorExigeCodigo);

    private sealed record ConfiguracionPolicy(bool HabilitadoProduccion, bool PermitirProtocoloNoAprobado, int NivelCriticoMax,
        int CriticoSinUbicacionMin, bool OrdenNivelesAscendente, string KpiUmbralesJson, bool OverrideRequiereSegundoUsuario, int OverrideMinChars,
        int EscalarAlertaSinAcuseMin, Guid? EscalarAlertaARolId, int NnProlongadoHoras, int PrealertaSinLlegadaMin, bool SeguirReevaluandoEnAtencion,
        decimal SaturacionAmarillaPct, decimal SaturacionRojaPct, decimal SaturacionNegraPct, bool SaturacionAutomatica, int WorkerIntervaloSeg,
        bool NotificarCodigosWhatsApp, string? CodigosChecklistJson, int TableroRefrescoSeg, string? HospitalesDesvioJson,
        int? ReservaTraumaMin, Guid? RolTrabajoSocialId, Guid? RolPsiquiatriaId, Guid? RolCalidadId, string? CodigosWhatsAppDestinatarios,
        string? SaturacionChecklistJson, string? CertificantesTiposJson, bool EgresoMenorExigeCodigo);

    private void Guardar(Guid tid, string key, UrgenciasPolicyDto dto)
    {
        var cts = cache.GetOrCreate(Prefix + tid + ":cts", e =>
        {
            e.Priority = CacheItemPriority.NeverRemove;
            return new CancellationTokenSource();
        })!;
        cache.Set(key, dto, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl }.AddExpirationToken(new CancellationChangeToken(cts.Token)));
    }

    private void Invalidar(Guid tid)
    {
        var key = Prefix + tid + ":cts";
        if (cache.TryGetValue(key, out CancellationTokenSource? cts) && cts is not null)
        {
            cache.Remove(key);
            cts.Cancel();
            cts.Dispose();
        }
    }
}
