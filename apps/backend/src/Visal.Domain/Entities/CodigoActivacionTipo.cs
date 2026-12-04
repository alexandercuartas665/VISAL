using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 8 doc 3 seccion 7.1 (D17): catalogo de tipos de codigo por tenant (reemplaza al enum CodigoTipo). Lo edita
/// el tenant en /config/urgencias; la Capa 9 lo reusa. Nunca DELETE: un tipo se inactiva. Seed de 7 (EsSeed).
/// </summary>
public class CodigoActivacionTipo : TenantEntity
{
    /// <summary>Clave estable: "Azul", "Ictus", "Iam", "Sepsis", "Trauma", "Obstetrico", "Desastre".</summary>
    public string Codigo { get; set; } = null!;
    public string Nombre { get; set; } = null!;
    /// <summary>Hex para el chip; null = neutro.</summary>
    public string? Color { get; set; }
    /// <summary>Inactivo: no se puede activar uno nuevo; los historicos se conservan.</summary>
    public bool Activo { get; set; } = true;
    /// <summary>true para los 7 de fabrica.</summary>
    public bool EsSeed { get; set; }
    /// <summary>false solo para codigos de unidad (Desastre).</summary>
    public bool RequiereEpisodio { get; set; } = true;
    public int Orden { get; set; }
}
