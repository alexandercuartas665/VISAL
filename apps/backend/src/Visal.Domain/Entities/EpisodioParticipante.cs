using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Profesional que participa en un episodio con un rol y una vigencia (Fase 8.1).
/// Solo un MedicoTratante activo por episodio: cambiarlo cierra el anterior (Hasta) y abre
/// uno nuevo en la misma transaccion.
/// </summary>
public class EpisodioParticipante : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }
    public Guid ProfesionalId { get; set; }
    public Profesional? Profesional { get; set; }
    public ParticipanteRol Rol { get; set; }
    public DateTimeOffset Desde { get; set; }

    /// <summary>null = participacion activa.</summary>
    public DateTimeOffset? Hasta { get; set; }
}

public enum ParticipanteRol { Admisor = 0, Triador = 1, MedicoTratante = 2, MedicoInterconsultor = 3, EnfermeraJefe = 4, Auxiliar = 5, Anestesiologo = 6, Cirujano = 7, Instrumentador = 8, TerapiaRespiratoria = 9, Camillero = 10, Otro = 99 }
