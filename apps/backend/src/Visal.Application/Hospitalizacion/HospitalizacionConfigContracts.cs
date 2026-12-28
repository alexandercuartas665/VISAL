using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

public enum HospitalizacionPolicyOrigen { Defaults = 0, Tenant = 1, Sede = 2 }

/// <summary>
/// Politica de hospitalizacion resuelta para una sede (Capa 9 doc 4 seccion 3). Los valores editables (los que tienen
/// "set") se llaman igual que en <see cref="HospitalizacionPolicy"/> y se copian por nombre: una columna nueva se agrega
/// tambien aqui (hay prueba).
/// </summary>
public sealed record HospitalizacionPolicyDto
{
    public Guid Id { get; init; }
    /// <summary>Sede de la fila; null = la de la empresa.</summary>
    public Guid? SucursalId { get; init; }
    public string? SucursalNombre { get; init; }
    public HospitalizacionPolicyOrigen Origen { get; init; }

    // Gobierno: lo cambian AprobarAsync, HabilitarProduccionAsync y AprobarFormatoAsync; SaveAsync lo ignora.
    public ProtocoloEstado Estado { get; init; }
    public Guid? AprobadoPorUsuarioId { get; init; }
    public DateTimeOffset? AprobadoEn { get; init; }
    public string? EvidenciaAprobacionUrl { get; init; }
    public bool EsSeed { get; init; }
    public bool HabilitadoProduccion { get; init; }
    public string? FormatosAprobadosJson { get; init; }

    // Editables.
    public string KpiUmbralesJson { get; set; } = "";
    public int HorasPlanCuidadoVencido { get; set; }
    public int HorasEpicrisisVencida { get; set; }
    public int MinutosLimpiezaVencida { get; set; }
    public int HorasCierreAdministrativoVencido { get; set; }
    public int HorasAvisoAutorizacionVence { get; set; }
    public int MinutosConteoFisicoTrasTurno { get; set; }
    public TimeOnly? HoraReporteDiario { get; set; }
    public int SolicitudSinCamaAlertaMin { get; set; }
    public bool PermitirIngresoDirectoSinSolicitud { get; set; }
    public bool PermitirContingencia { get; set; }
    public int MaxContingenciaPorUnidad { get; set; }
    public bool AislamientoBloqueaHermanas { get; set; }
    public bool ExigirPlanCuidadoParaRecibir { get; set; }
    public bool ExigirBrazaleteParaRecibir { get; set; }
    public int EstanciaProlongadaDias { get; set; }
    public int EstanciaCriticaDias { get; set; }
    public int EvolucionSinRegistroHoras { get; set; }
    public string InterconsultaObjetivoHorasJson { get; set; } = "";
    public bool InterconsultaPermiteRespuestaTexto { get; set; }
    public int PermisoSalidaMaxHoras { get; set; }
    public bool PermisoSalidaLiberaCama { get; set; }
    public bool PermisoSalidaExigeConsentimiento { get; set; }
    public int LimpiezaAlertaMin { get; set; }
    public bool LimpiezaRequiereVerificacionEnfermeria { get; set; }
    public string? LimpiezaChecklistJson { get; set; }
    public bool ExigirEpicrisisParaSalida { get; set; }
    public bool ExigirCierreHcParaSalida { get; set; }
    public bool ExigirConciliacionParaSalida { get; set; }
    public bool EgresoMenorExigeDocumento { get; set; }
    public int SalidaTrasAltaHoras { get; set; }
    public string CondicionesEgresoJson { get; set; } = "";
    public bool NotificarAltaWhatsApp { get; set; }
    public bool ConteoFisicoPorTurno { get; set; }
    public string TurnosJson { get; set; } = "";
    public int EscalarAlertaSinAcuseMin { get; set; }
    public Guid? EscalarAlertaARolId { get; set; }
    public Guid? RolTrabajoSocialId { get; set; }
    public Guid? RolPsiquiatriaId { get; set; }
    public Guid? RolCalidadId { get; set; }
    public Guid? RolDireccionMedicaId { get; set; }
    public Guid? RolComiteInfeccionesId { get; set; }
    public Guid? RolCoordinacionCamasId { get; set; }
    public int WorkerIntervaloSeg { get; set; }
    public int TableroRefrescoSeg { get; set; }
    public string? MapaSignosRiesgoJson { get; set; }
    public int CaidaRecienteHoras { get; set; }
    public int ReservaCohorteHoras { get; set; }
    public int FallecimientoTardioHoras { get; set; }
    public int TrasladoSinRecibirMin { get; set; }
    public int ReservaAvisoMin { get; set; }
    public int ReservaLiberaMin { get; set; }

    private static readonly (PropertyInfo Dto, PropertyInfo Fila)[] Editables = typeof(HospitalizacionPolicyDto)
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.SetMethod is { } s && !s.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)))
        .Select(p => (p, typeof(HospitalizacionPolicy).GetProperty(p.Name)!)).ToArray();

    /// <summary>Nombres de los valores que edita la pantalla.</summary>
    public static IReadOnlyList<string> CamposEditables => Editables.Select(e => e.Dto.Name).ToList();

    public static HospitalizacionPolicyDto Defaults(Guid? sucursalId = null) =>
        Desde(new HospitalizacionPolicy { Id = Guid.Empty, SucursalId = sucursalId }, null, HospitalizacionPolicyOrigen.Defaults);

    public static HospitalizacionPolicyDto Desde(HospitalizacionPolicy p, string? sucursalNombre, HospitalizacionPolicyOrigen origen)
    {
        ArgumentNullException.ThrowIfNull(p);
        var dto = new HospitalizacionPolicyDto
        {
            Id = p.Id, SucursalId = p.SucursalId, SucursalNombre = sucursalNombre, Origen = origen, Estado = p.Estado,
            AprobadoPorUsuarioId = p.AprobadoPorUsuarioId, AprobadoEn = p.AprobadoEn, EvidenciaAprobacionUrl = p.EvidenciaAprobacionUrl,
            EsSeed = p.EsSeed, HabilitadoProduccion = p.HabilitadoProduccion, FormatosAprobadosJson = p.FormatosAprobadosJson,
        };
        foreach (var (d, f) in Editables) d.SetValue(dto, f.GetValue(p));
        return dto;
    }

    internal void CopiarA(HospitalizacionPolicy p)
    {
        foreach (var (d, f) in Editables) f.SetValue(p, d.GetValue(this));
    }

    /// <summary>Los dos tienen los mismos valores editables.</summary>
    public static bool MismosValores(HospitalizacionPolicyDto a, HospitalizacionPolicyDto b) =>
        Editables.All(e => Igual(e.Dto.Name, e.Dto.GetValue(a), e.Dto.GetValue(b)));

    /// <summary>Los JSON se comparan por contenido: jsonb cambia el orden de las claves y los espacios.</summary>
    internal static bool Igual(string campo, object? a, object? b)
    {
        if (Equals(a, b)) return true;
        if (!campo.EndsWith("Json", StringComparison.Ordinal) || a is not string x || b is not string y) return false;
        try { return JsonNode.DeepEquals(JsonNode.Parse(x), JsonNode.Parse(y)); }
        catch (JsonException) { return false; }
    }

    /// <summary>Valores editables de una fila, para comparar y auditar.</summary>
    internal static Dictionary<string, object?> Valores(HospitalizacionPolicy p) => Editables.ToDictionary(e => e.Fila.Name, e => e.Fila.GetValue(p));
}

public sealed record EgresoChecklistVersionDto(Guid Id, Guid? SucursalId, string? SucursalNombre, string? ServicioTratante, int Version, string Nombre,
    string ItemsJson, ProtocoloEstado Estado, DateTimeOffset? VigenteDesde, DateTimeOffset? VigenteHasta, string? AprobadoPorNombre,
    DateTimeOffset? AprobadoEn, string? EvidenciaAprobacionUrl, string? Notas, bool EsSeed, int Egresos);

public sealed record CrearChecklistVersionCmd(Guid? DesdeVersionId, Guid? SucursalId, string? ServicioTratante, string Nombre, string? ItemsJson, string? Notas);

/// <summary>Formato clinico visto desde la politica de una sede.</summary>
/// <param name="Aprobado">Ultima aprobacion guardada en la politica; puede ser de otro contenido.</param>
/// <param name="Vigente">El formato sigue igual al aprobado.</param>
public sealed record FormatoClinicoDto(Guid FormDefinitionId, string Tipo, string Codigo, string Nombre, string? Version, bool Activo,
    FormatoAprobado? Aprobado, string? AprobadoPorNombre, bool Vigente);

public interface IHospitalizacionPolicyService
{
    /// <summary>Sede, si no la empresa, si no los valores por defecto. Nunca null. Cache de 5 minutos.</summary>
    Task<HospitalizacionPolicyDto> GetAsync(Guid sucursalId, CancellationToken ct = default);
    Task<HospitalizacionPolicyDto> GetDelTenantAsync(CancellationToken ct = default);
    Task<IReadOnlyList<HospitalizacionPolicyDto>> ListarAsync(CancellationToken ct = default);
    /// <summary>Crea o cambia la fila de dto.SucursalId. Un cambio deja la politica en Borrador. Con la sede habilitada no se cambia.</summary>
    Task<HospitalizacionPolicyDto> SaveAsync(HospitalizacionPolicyDto dto, CancellationToken ct = default);
    Task<HospitalizacionPolicyDto> AprobarAsync(Guid policyId, string? evidenciaUrl, CancellationToken ct = default);
    /// <summary>Exige politica aprobada, lista de egreso general activa y aprobada, formatos aprobados y camas registradas.</summary>
    Task<HospitalizacionPolicyDto> HabilitarProduccionAsync(Guid policyId, bool habilitar, bool tienePermiso, CancellationToken ct = default);

    Task<IReadOnlyList<FormatoClinicoDto>> ListarFormatosAsync(Guid policyId, CancellationToken ct = default);
    /// <summary>Ambito formulario.clinico. Guarda en la politica que formato, version y contenido se aprobaron.</summary>
    Task<HospitalizacionPolicyDto> AprobarFormatoAsync(Guid policyId, Guid formDefinitionId, string? evidenciaUrl, CancellationToken ct = default);

    /// <summary>null = todas; una sede = las suyas y las de la empresa.</summary>
    Task<IReadOnlyList<EgresoChecklistVersionDto>> ListarChecklistVersionesAsync(Guid? sucursalId, CancellationToken ct = default);
    Task<EgresoChecklistVersionDto> CrearChecklistVersionAsync(CrearChecklistVersionCmd cmd, CancellationToken ct = default);
    Task<EgresoChecklistVersionDto> ActualizarChecklistBorradorAsync(Guid id, string nombre, string itemsJson, string? notas, CancellationToken ct = default);
    Task<EgresoChecklistVersionDto> AprobarChecklistAsync(Guid id, string? evidenciaUrl, CancellationToken ct = default);
    Task<EgresoChecklistVersionDto> ActivarChecklistAsync(Guid id, CancellationToken ct = default);
    Task<EgresoChecklistVersionDto> RetirarChecklistAsync(Guid id, string motivo, CancellationToken ct = default);
    /// <summary>Sede y servicio, sede, empresa y servicio, empresa. null si no hay ninguna activa.</summary>
    Task<EgresoChecklistVersionDto?> ResolverChecklistActivoAsync(Guid sucursalId, string? servicioTratante, CancellationToken ct = default);
}
