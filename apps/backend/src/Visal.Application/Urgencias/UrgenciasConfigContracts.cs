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
    /// Borrador (pide nueva aprobacion). Estado, aprobacion y HabilitadoProduccion NO salen del dto (8B-2, U5); un cambio a
    /// una politica habilitada en produccion se rechaza (Q4: primero se quita de produccion).
    /// </summary>
    Task<UrgenciasPolicyDto> SaveAsync(UrgenciasPolicyDto dto, CancellationToken ct = default);
    /// <summary>Borrador -> Aprobado via IAprobacionClinicaService (ambito urgencias.policy).</summary>
    Task<UrgenciasPolicyDto> AprobarAsync(Guid policyId, string? evidenciaUrl, CancellationToken ct = default);
    /// <summary>
    /// Ola 8B-2 (U5, N9, H-2C-1): unico camino para encender o apagar HabilitadoProduccion. Permiso EXPLICITO
    /// urgencias.habilitar_produccion (bool del llamador, fail-closed). Habilitar exige Estado &gt;= Aprobado,
    /// PermitirProtocoloNoAprobado = false y protocolo Activo aprobado resoluble para la sede; quitar siempre se permite.
    /// No toca Estado ni aprobacion. Auditoria urgencias.policy.habilitar_produccion / deshabilitar_produccion; invalida la cache.
    /// </summary>
    Task<UrgenciasPolicyDto> HabilitarProduccionAsync(Guid policyId, bool habilitar, bool tienePermiso, CancellationToken ct = default);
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
    bool NotificarCodigosWhatsApp, string? CodigosChecklistJson, int TableroRefrescoSeg,
    // Ola 8B-2 (U10, D-4A-8: opcional al final): ["hospital", ...] de desvio con saturacion Negra.
    string? HospitalesDesvioJson = null,
    // Ola 8D (U8, U9, U14, U15; opcionales al final): null = como antes de la 8D.
    int? ReservaTraumaMin = null, Guid? RolTrabajoSocialId = null, Guid? RolPsiquiatriaId = null, Guid? RolCalidadId = null,
    string? CodigosWhatsAppDestinatariosJson = null, string? SaturacionChecklistJson = null,
    // R-fix H-R-7 (Q-RF-1, opcional al final): tipos de profesional que certifican un fallecimiento en la sede.
    string? CertificantesTiposJson = null,
    // IMP-152 (D29, opcional al final): codigo de segunda persona para el egreso de un menor sin acompanante.
    bool EgresoMenorExigeCodigo = false)
{
    /// <summary>Defaults del doc 3 seccion 9 (los de la entidad), sin fila.</summary>
    public static UrgenciasPolicyDto Defaults(Guid? sucursalId = null) => Desde(new UrgenciasPolicy { Id = Guid.Empty, SucursalId = sucursalId }, null, UrgenciasPolicyOrigen.Defaults);

    public static UrgenciasPolicyDto Desde(UrgenciasPolicy p, string? sucursalNombre, UrgenciasPolicyOrigen origen) => new(
        p.Id, p.SucursalId, sucursalNombre, origen, p.Estado, p.AprobadoPorUsuarioId, p.AprobadoEn, p.EvidenciaAprobacionUrl, p.EsSeed,
        p.HabilitadoProduccion, p.PermitirProtocoloNoAprobado, p.NivelCriticoMax, p.CriticoSinUbicacionMin, p.OrdenNivelesAscendente,
        p.KpiUmbralesJson, p.OverrideRequiereSegundoUsuario, p.OverrideMinChars, p.EscalarAlertaSinAcuseMin, p.EscalarAlertaARolId,
        p.NnProlongadoHoras, p.PrealertaSinLlegadaMin, p.SeguirReevaluandoEnAtencion, p.SaturacionAmarillaPct, p.SaturacionRojaPct,
        p.SaturacionNegraPct, p.SaturacionAutomatica, p.WorkerIntervaloSeg, p.NotificarCodigosWhatsApp, p.CodigosChecklistJson, p.TableroRefrescoSeg,
        p.HospitalesDesvioJson, p.ReservaTraumaMin, p.RolTrabajoSocialId, p.RolPsiquiatriaId, p.RolCalidadId,
        p.CodigosWhatsAppDestinatariosJson, p.SaturacionChecklistJson, p.CertificantesTiposJson, p.EgresoMenorExigeCodigo);

    /// <summary>Ola 8D (U9): rol destino configurado para un destino de alerta (TrabajoSocial, Psiquiatria, Calidad); null = unidad.</summary>
    public Guid? RolDestino(string para) => para switch
    {
        UrgenciasAlertaPara.TrabajoSocial => RolTrabajoSocialId,
        UrgenciasAlertaPara.Psiquiatria => RolPsiquiatriaId,
        UrgenciasAlertaPara.Calidad => RolCalidadId,
        _ => null,
    };

    /// <summary>Ola 8D (U15): items del checklist institucional del nivel (vacio si no hay o el JSON no es valido).</summary>
    public IReadOnlyList<string> ChecklistSaturacion(SaturacionNivel nivel) =>
        Visal.Domain.Urgencias.UrgenciasPolicyValidator.LeerSaturacionChecklist(SaturacionChecklistJson) is { } m
        && m.TryGetValue(nivel.ToString(), out var items)
            ? items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).ToList()
            : [];

    /// <summary>R-fix H-R-7: tipos de profesional certificantes (vacia si no hay o el JSON no es una lista de ids).</summary>
    public IReadOnlyList<Guid> CertificantesTipos =>
        Visal.Domain.Urgencias.UrgenciasPolicyValidator.LeerCertificantesTipos(CertificantesTiposJson) ?? [];

    /// <summary>Ola 8B-2: nombres de la lista de desvio (vacia si no hay o el JSON no es una lista).</summary>
    public IReadOnlyList<string> HospitalesDesvio => LeerHospitales(HospitalesDesvioJson);

    public static IReadOnlyList<string> LeerHospitales(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return (System.Text.Json.JsonSerializer.Deserialize<List<string?>>(json) ?? [])
                .Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h!.Trim()).ToList();
        }
        catch (System.Text.Json.JsonException) { return []; }
    }
}

/// <summary>
/// Doc 4 seccion 3 (D17). Ola 2: catalogo de tipos (ListarTiposAsync, GuardarTipoAsync). Ola 5A (F3, F4, F5, F11):
/// activar (contrato fijo con Capa 9: <see cref="ActivarCodigoCmd"/>), codigos de unidad, hitos, cancelar, cerrar y
/// listas. El permiso (urgencias.codigos, o el de la capa que llama) llega como bool (patron D-4A-1, fail-closed).
/// </summary>
public interface ICodigoActivacionService
{
    Task<IReadOnlyList<CodigoActivacionTipoDto>> ListarTiposAsync(bool soloActivos, CancellationToken ct = default);
    /// <summary>Alta (Id vacio) o edicion. Nunca DELETE (Activo = false). El Codigo no cambia una vez creado (clave de la FK compuesta, A5).</summary>
    Task<CodigoActivacionTipoDto> GuardarTipoAsync(CodigoActivacionTipoDto dto, CancellationToken ct = default);

    /// <summary>
    /// Tipo activo del catalogo con RequiereEpisodio; uno activo por tipo y episodio (indice + mensaje); checklist copiado
    /// de la politica de la sede de la unidad; alerta Critica con cmd.Modulo/cmd.AlertaTipo en la misma transaccion.
    /// LocationId: box o unidad (null = unidad actual del episodio). Prealerta (Planned) + box = reserva del box (D29).
    /// D24 (F3): fuera del disparador del triaje vigente exige motivo (Observacion) y se audita criterioClinico.
    /// WhatsApp best-effort despues del commit (F5).
    /// </summary>
    Task<CodigoActivacionDto> ActivarAsync(ActivarCodigoCmd cmd, bool tienePermiso, CancellationToken ct = default);
    /// <summary>Codigos de unidad sin episodio (RequiereEpisodio = false, p. ej. Desastre). Uno activo por tipo y unidad.</summary>
    Task<CodigoActivacionDto> ActivarUnidadAsync(Guid unidadLocationId, string tipo, AlertaModulo modulo, string alertaTipo, string? observacion,
        bool tienePermiso, CancellationToken ct = default);
    /// <summary>Hora opcional (default ahora), no futura (+1 min) ni anterior a la activacion; hitos ordenados por hora.</summary>
    Task<CodigoActivacionDto> RegistrarHitoAsync(Guid codigoId, string hito, DateTimeOffset? en, Guid usuarioId, bool tienePermiso, CancellationToken ct = default);
    /// <summary>Motivo obligatorio. Cierra sus alertas; si era el unico codigo de una prealerta con reserva, la libera (D29).</summary>
    Task<CodigoActivacionDto> CancelarAsync(Guid codigoId, string motivo, Guid usuarioId, bool tienePermiso, CancellationToken ct = default);
    /// <summary>D23: con un hito obligatorio sin marcar exige resultado y motivo (p. ej. "sin trombolisis"). Cierra sus alertas.</summary>
    Task<CodigoActivacionDto> CerrarAsync(Guid codigoId, string? resultado, string? motivo, Guid usuarioId, bool tienePermiso, CancellationToken ct = default);
    Task<IReadOnlyList<CodigoActivacionDto>> ListarActivosAsync(Guid unidadLocationId, CancellationToken ct = default);
    Task<IReadOnlyList<CodigoActivacionDto>> ListarPorEpisodioAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>Activados hoy (hora de Colombia) en la unidad, mas los que siguen activos de dias anteriores.</summary>
    Task<IReadOnlyList<CodigoActivacionDto>> ListarDelDiaAsync(Guid unidadLocationId, CancellationToken ct = default);
}

public sealed record CodigoActivacionTipoDto(Guid Id, string Codigo, string Nombre, string? Color, bool Activo, bool EsSeed, bool RequiereEpisodio, int Orden);
