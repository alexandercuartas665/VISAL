using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 4: observacion estructurada de un signo vital, extraida del triaje o registrada suelta desde
/// el box. Reutilizable por Capa 10 UCI (Fuente = Dispositivo). Correccion aditiva: se anula y se registra otro.
/// </summary>
public class SignoVital : TenantEntity
{
    public Guid EpisodioId { get; set; }
    /// <summary>null si se tomo fuera del triaje.</summary>
    public Guid? TriajeId { get; set; }
    public SignoVitalTipo Tipo { get; set; }
    public decimal Valor { get; set; }
    /// <summary>"lpm", "rpm", "mmHg", "%", "C", "EVA", "pts".</summary>
    public string Unidad { get; set; } = null!;
    public DateTimeOffset TomadoEn { get; set; }
    public SignoVitalFuente Fuente { get; set; } = SignoVitalFuente.Manual;
    /// <summary>Capa 10.</summary>
    public string? DispositivoId { get; set; }
    public Guid? ProfesionalId { get; set; }
    public bool Anulado { get; set; }
    public string? AnuladoMotivo { get; set; }
}

public enum SignoVitalTipo { FrecuenciaCardiaca = 0, FrecuenciaRespiratoria = 1, PresionSistolica = 2, PresionDiastolica = 3, PresionArterialMedia = 4, SpO2 = 5, Temperatura = 6, DolorEva = 7, Glasgow = 8, Glucometria = 9, Peso = 10, Talla = 11, Otro = 99 }

public enum SignoVitalFuente { Manual = 0, Dispositivo = 1, Importado = 2 }
