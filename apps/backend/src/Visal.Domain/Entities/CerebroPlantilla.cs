using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// CEREBRO PLANTILLA de PLATAFORMA (portado de ECOREX, ADR-0200 ola 3): lo cura el Super Admin y se SIEMBRA en los
/// tenants como un <see cref="Cerebro"/> propio de cada agencia (<see cref="Cerebro.PlantillaOrigenId"/>). NO es
/// tenant-scoped. Bloqueado = el cerebro sembrado es de solo lectura en el tenant y se re-sincroniza al publicar.
/// </summary>
public class CerebroPlantilla : BaseEntity
{
    public string Nombre { get; set; } = string.Empty;

    public string? Descripcion { get; set; }

    /// <summary>Categoria con la que llega al tenant (se crea alli si no existe, por nombre).</summary>
    public string? CategoriaNombre { get; set; }

    public string? CategoriaColor { get; set; }

    /// <summary>true = los cerebros sembrados quedan de solo lectura y se sincronizan al publicar.</summary>
    public bool Bloqueado { get; set; } = true;

    /// <summary>A quien se siembra: <see cref="CerebroPlantillaDestinos"/> (todas | planes | agencias).</summary>
    public string DestinoModo { get; set; } = CerebroPlantillaDestinos.Todas;

    /// <summary>Ids de planes o de agencias (JSON array) segun <see cref="DestinoModo"/>.</summary>
    public string? DestinoIdsJson { get; set; }

    /// <summary>Version publicada (0 = nunca publicada). Cada publicacion la incrementa.</summary>
    public int VersionPublicada { get; set; }

    public DateTimeOffset? PublicadaEn { get; set; }

    public bool Archivada { get; set; }

    /// <summary>Es una guia de uso para las IA conectadas por MCP.</summary>
    public bool EsGuiaMcp { get; set; }

    /// <summary>Tema de la guia MCP (null o "general" = la guia de entrada).</summary>
    public string? TemaGuia { get; set; }

    public List<CerebroPlantillaNota> Notas { get; set; } = new();
}

/// <summary>Nota de un cerebro plantilla (mismas reglas de titulo que las notas del tenant).</summary>
public class CerebroPlantillaNota : BaseEntity
{
    public Guid PlantillaId { get; set; }

    public CerebroPlantilla? Plantilla { get; set; }

    public string Titulo { get; set; } = string.Empty;

    /// <summary>Titulo normalizado: llave de sincronizacion con las notas del cerebro sembrado.</summary>
    public string TituloClave { get; set; } = string.Empty;

    public string Cuerpo { get; set; } = string.Empty;
}

/// <summary>Modos de destino de la siembra de un cerebro plantilla.</summary>
public static class CerebroPlantillaDestinos
{
    public const string Todas = "todas";
    public const string Planes = "planes";
    public const string Agencias = "agencias";

    public static bool EsValido(string? modo) => modo is Todas or Planes or Agencias;
}
