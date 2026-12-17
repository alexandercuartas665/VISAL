using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 3 (D6): plan de cuidados de enfermeria, append-only. Una fila por valoracion (por turno o al
/// cambiar la condicion); nunca se edita: se anula con motivo y se crea otra. Un solo plan vigente por episodio.
/// </summary>
public class PlanCuidadoEnfermeria : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }
    /// <summary>FormDefinition.Tipo = "PLAN_CUIDADO".</summary>
    public Guid FormDefinitionId { get; set; }
    public FormDefinition? FormDefinition { get; set; }

    /// <summary>1 = plan de ingreso; 2 en adelante = actualizaciones.</summary>
    public int Secuencia { get; set; }
    public Guid? PlanPrevioId { get; set; }
    public PlanCuidadoEnfermeria? PlanPrevio { get; set; }
    public string ValoresJson { get; set; } = "{}";
    /// <summary>Nombre del turno segun HospitalizacionPolicy.TurnosJson.</summary>
    public string? Turno { get; set; }
    /// <summary>Texto corto para el mapa de camas.</summary>
    public string? ResumenCuidados { get; set; }
    public bool RiesgoCaidas { get; set; }
    public bool RiesgoUlceras { get; set; }
    public bool Vigente { get; set; } = true;

    public Guid ProfesionalId { get; set; }
    public Profesional? Profesional { get; set; }
    /// <summary>Hora clinica.</summary>
    public DateTimeOffset OcurridoEn { get; set; }
    /// <summary>Borrador solo mientras se diligencia.</summary>
    public PlanCuidadoEstado Estado { get; set; } = PlanCuidadoEstado.Borrador;
    public bool Anulado { get; set; }
    public string? AnuladoMotivo { get; set; }
}

public enum PlanCuidadoEstado { Borrador = 0, Cerrado = 1 }
