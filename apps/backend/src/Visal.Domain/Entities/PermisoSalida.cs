using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 6: permiso de salida con retorno esperado (Episodio OnLeave). Un permiso abierto por episodio.
/// Mientras <see cref="CamaLiberada"/> sea false la ubicacion abierta se conserva.
/// </summary>
public class PermisoSalida : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }
    public DateTimeOffset SalidaEn { get; set; }
    /// <summary>Maximo SalidaEn + policy.PermisoSalidaMaxHoras.</summary>
    public DateTimeOffset RetornoEsperadoEn { get; set; }
    public DateTimeOffset? RetornoRealEn { get; set; }
    public string Motivo { get; set; } = null!;
    /// <summary>Medico tratante.</summary>
    public Guid AutorizadoPorProfesionalId { get; set; }
    public Guid RegistradoPorUsuarioId { get; set; }
    public string? AcompananteNombre { get; set; }
    public string? AcompananteDocumento { get; set; }
    public string? AcompananteParentesco { get; set; }
    /// <summary>Aval obligatorio con marca de conducta suicida (D32).</summary>
    public Guid? AvalPsiquiatriaPorProfesionalId { get; set; }
    public DateTimeOffset? AvalPsiquiatriaEn { get; set; }
    /// <summary>HistoriaClinicaDocumento CONSENTIMIENTO firmado (policy).</summary>
    public Guid? ConsentimientoDocumentoId { get; set; }
    public PermisoSalidaEstado Estado { get; set; } = PermisoSalidaEstado.Vigente;
    /// <summary>policy.PermisoSalidaLiberaCama; false = la cama sigue Ocupada.</summary>
    public bool CamaLiberada { get; set; }
    public Guid? AlertaVencidoId { get; set; }
    public string? Nota { get; set; }
}

public enum PermisoSalidaEstado { Vigente = 0, Retornado = 1, Vencido = 2, NoRetorno = 3, Cancelado = 4 }
