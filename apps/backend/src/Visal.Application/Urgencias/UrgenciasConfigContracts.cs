using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Urgencias;

/// <summary>Capa 8 doc 4 seccion 3: protocolos de triaje versionados por sede (D14, D16).</summary>
public interface IProtocoloTriajeService
{
    /// <summary>sucursalId null = todas (config); con sede: las de esa sede + las del tenant (SucursalId null).</summary>
    Task<IReadOnlyList<ProtocoloTriajeVersionDto>> ListarAsync(Guid? sucursalId, bool soloActivos, CancellationToken ct = default);
    Task<ProtocoloTriajeVersionDto?> GetAsync(Guid id, CancellationToken ct = default);
    /// <summary>Version N+1 (en Borrador) copiando la indicada o desde cero; "copiar el del tenant a mi sede" = DesdeVersionId + SucursalId.</summary>
    Task<ProtocoloTriajeVersionDto> CrearVersionAsync(CrearVersionProtocoloCmd cmd, CancellationToken ct = default);
    /// <summary>Solo Borrador y sin triajes.</summary>
    Task<ProtocoloTriajeVersionDto> ActualizarBorradorAsync(ActualizarProtocoloCmd cmd, CancellationToken ct = default);
    /// <summary>Borrador -> Aprobado via IAprobacionClinicaService (ambito triaje.protocolo, sede de la version).</summary>
    Task<ProtocoloTriajeVersionDto> AprobarAsync(Guid id, string? evidenciaUrl, CancellationToken ct = default);
    /// <summary>Aprobado -> Activo (o Borrador -> Activo con politica permisiva sin produccion); retira la Activo anterior de la misma sede y poblacion.</summary>
    Task<ProtocoloTriajeVersionDto> ActivarAsync(Guid id, CancellationToken ct = default);
    /// <summary>Activo -> Retirado (doc 3 seccion 2: Retirado solo desde Activo).</summary>
    Task<ProtocoloTriajeVersionDto> RetirarAsync(Guid id, string motivo, CancellationToken ct = default);
    /// <summary>Activo de la sede para la poblacion; si no, el del tenant; si no, General con la misma cascada; null si no hay.</summary>
    Task<ProtocoloTriajeVersionDto?> ResolverActivoAsync(Guid sucursalId, PoblacionTriaje poblacion, CancellationToken ct = default);
}

public sealed record CrearVersionProtocoloCmd(Guid? DesdeVersionId, Guid? SucursalId, string Codigo, PoblacionTriaje Poblacion, string Nombre,
    Guid FormDefinitionId, string? DefinicionJson, string? Notas);

public sealed record ActualizarProtocoloCmd(Guid Id, string Nombre, Guid FormDefinitionId, string DefinicionJson, string? Notas);

public sealed record ProtocoloTriajeVersionDto(Guid Id, Guid? SucursalId, string? SucursalNombre, string Codigo, int Version, string Nombre,
    PoblacionTriaje Poblacion, Guid FormDefinitionId, string? FormDefinitionCodigo, string DefinicionJson, ProtocoloEstado Estado,
    DateTimeOffset? VigenteDesde, DateTimeOffset? VigenteHasta, Guid? AprobadoPorUsuarioId, string? AprobadoPorNombre, DateTimeOffset? AprobadoEn,
    string? EvidenciaAprobacionUrl, string? Notas, bool EsSeed, bool TieneTriajes);

/// <summary>Doc 4 seccion 3: politica de urgencias por sede con resolucion sede -> tenant -> defaults.</summary>
public interface IUrgenciasPolicyService
{
    /// <summary>Nunca null. Cache 5 min por (tenant, sede); se invalida al guardar o aprobar cualquier fila del tenant.</summary>
    Task<UrgenciasPolicyDto> GetAsync(Guid sucursalId, CancellationToken ct = default);
    /// <summary>Fila del tenant (SucursalId null) o defaults.</summary>
    Task<UrgenciasPolicyDto> GetDelTenantAsync(CancellationToken ct = default);
    /// <summary>Tenant + sedes con fila propia (config).</summary>
    Task<IReadOnlyList<UrgenciasPolicyDto>> ListarAsync(CancellationToken ct = default);
    /// <summary>
    /// Crea o actualiza la fila de dto.SucursalId. UrgenciasPolicyValidator. Un cambio a una fila Aprobada la deja en
    /// Borrador (pide nueva aprobacion; con produccion encendida el validador lo rechaza). Estado y aprobacion NO salen del dto.
    /// </summary>
    Task<UrgenciasPolicyDto> SaveAsync(UrgenciasPolicyDto dto, CancellationToken ct = default);
    /// <summary>Borrador -> Aprobado via IAprobacionClinicaService (ambito urgencias.policy).</summary>
    Task<UrgenciasPolicyDto> AprobarAsync(Guid policyId, string? evidenciaUrl, CancellationToken ct = default);
}

/// <summary>De donde salio la politica efectiva.</summary>
public enum UrgenciasPolicyOrigen { Defaults = 0, Tenant = 1, Sede = 2 }

public sealed record UrgenciasPolicyDto(
    Guid Id, Guid? SucursalId, string? SucursalNombre, UrgenciasPolicyOrigen Origen,
    ProtocoloEstado Estado, Guid? AprobadoPorUsuarioId, DateTimeOffset? AprobadoEn, string? EvidenciaAprobacionUrl, bool EsSeed,
    bool HabilitadoProduccion, bool PermitirProtocoloNoAprobado,
    int NivelCriticoMax, int CriticoSinUbicacionMin, bool OrdenNivelesAscendente, string KpiUmbralesJson,
    bool OverrideRequiereSegundoUsuario, int OverrideMinChars, int EscalarAlertaSinAcuseMin, Guid? EscalarAlertaARolId,
    int NnProlongadoHoras, int PrealertaSinLlegadaMin, bool SeguirReevaluandoEnAtencion,
    decimal SaturacionAmarillaPct, decimal SaturacionRojaPct, decimal SaturacionNegraPct, bool SaturacionAutomatica, int WorkerIntervaloSeg,
    bool NotificarCodigosWhatsApp, string? CodigosChecklistJson, int TableroRefrescoSeg)
{
    /// <summary>Defaults del doc 3 seccion 9 (los de la entidad), sin fila.</summary>
    public static UrgenciasPolicyDto Defaults(Guid? sucursalId = null) => Desde(new UrgenciasPolicy { Id = Guid.Empty, SucursalId = sucursalId }, null, UrgenciasPolicyOrigen.Defaults);

    public static UrgenciasPolicyDto Desde(UrgenciasPolicy p, string? sucursalNombre, UrgenciasPolicyOrigen origen) => new(
        p.Id, p.SucursalId, sucursalNombre, origen, p.Estado, p.AprobadoPorUsuarioId, p.AprobadoEn, p.EvidenciaAprobacionUrl, p.EsSeed,
        p.HabilitadoProduccion, p.PermitirProtocoloNoAprobado, p.NivelCriticoMax, p.CriticoSinUbicacionMin, p.OrdenNivelesAscendente,
        p.KpiUmbralesJson, p.OverrideRequiereSegundoUsuario, p.OverrideMinChars, p.EscalarAlertaSinAcuseMin, p.EscalarAlertaARolId,
        p.NnProlongadoHoras, p.PrealertaSinLlegadaMin, p.SeguirReevaluandoEnAtencion, p.SaturacionAmarillaPct, p.SaturacionRojaPct,
        p.SaturacionNegraPct, p.SaturacionAutomatica, p.WorkerIntervaloSeg, p.NotificarCodigosWhatsApp, p.CodigosChecklistJson, p.TableroRefrescoSeg);
}

/// <summary>
/// Doc 4 seccion 3 (D17). En la Ola 2 solo el catalogo de tipos (ListarTiposAsync, GuardarTipoAsync); activar, hitos y
/// cierre de codigos entran en la Ola 5.
/// </summary>
public interface ICodigoActivacionService
{
    Task<IReadOnlyList<CodigoActivacionTipoDto>> ListarTiposAsync(bool soloActivos, CancellationToken ct = default);
    /// <summary>Alta (Id vacio) o edicion. Nunca DELETE (Activo = false). El Codigo no cambia una vez creado (clave de la FK compuesta, A5).</summary>
    Task<CodigoActivacionTipoDto> GuardarTipoAsync(CodigoActivacionTipoDto dto, CancellationToken ct = default);
}

public sealed record CodigoActivacionTipoDto(Guid Id, string Codigo, string Nombre, string? Color, bool Activo, bool EsSeed, bool RequiereEpisodio, int Orden);
