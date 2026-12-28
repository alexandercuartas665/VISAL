using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// CEREBRO (portado de ECOREX, ADR-0200): base de conocimiento del tenant hecha de notas markdown enlazadas al
/// estilo Obsidian (<c>[[Titulo]]</c>, <c>#etiqueta</c>), con grafo y adjuntos (imagenes/PDF). Sirve para depositar
/// criterio y contexto que los agentes de IA (p.ej. los auditores) consultan (<see cref="AiAgentCerebro"/>).
/// Tenant-scoped + archivado logico (<see cref="ArchivadoEn"/>, sin filtro global: cada consulta lo excluye) +
/// concurrencia optimista manual (<see cref="Version"/>).
/// </summary>
public class Cerebro : TenantEntity
{
    /// <summary>Identificador corto en URL (/cerebros/{slug}). Unico por tenant entre los no archivados (max 40).</summary>
    public string Slug { get; set; } = string.Empty;

    public string Nombre { get; set; } = string.Empty;

    public string? Descripcion { get; set; }

    /// <summary>Categoria del tenant (opcional).</summary>
    public Guid? CategoriaId { get; set; }

    public CerebroCategoria? Categoria { get; set; }

    /// <summary>Nombre de quien lo creo (desnormalizado).</summary>
    public string? CreadoPorNombre { get; set; }

    /// <summary>Plantilla de plataforma de la que se sembro (sin FK: la plantilla vive fuera del tenant). Null = propio.</summary>
    public Guid? PlantillaOrigenId { get; set; }

    /// <summary>Sembrado BLOQUEADO: solo lectura para todo el tenant (incluido el admin); lo administra la plataforma.</summary>
    public bool Bloqueado { get; set; }

    /// <summary>Version de la plantilla aplicada por ultima vez (sembrados).</summary>
    public int? VersionPlantilla { get; set; }

    /// <summary>Concurrencia optimista: la incrementa el servicio en cada cambio.</summary>
    public long Version { get; set; }

    public DateTimeOffset? ArchivadoEn { get; set; }

    public Guid? ArchivadoPor { get; set; }
}

/// <summary>Categoria de cerebros del tenant: agrupa y filtra la galeria.</summary>
public class CerebroCategoria : TenantEntity
{
    public string Nombre { get; set; } = string.Empty;

    /// <summary>Color de acento de la tarjeta (#RRGGBB).</summary>
    public string? Color { get; set; }

    public int Orden { get; set; }

    public DateTimeOffset? ArchivadoEn { get; set; }

    public Guid? ArchivadoPor { get; set; }
}

/// <summary>
/// Nota de un cerebro: markdown tipo Obsidian. Los enlaces se derivan del cuerpo al guardar
/// (<see cref="CerebroNotaEnlace"/>). Titulo unico por cerebro entre las no archivadas (por <see cref="TituloClave"/>).
/// </summary>
public class CerebroNota : TenantEntity
{
    public Guid CerebroId { get; set; }

    public Cerebro? Cerebro { get; set; }

    /// <summary>Titulo visible (max 200).</summary>
    public string Titulo { get; set; } = string.Empty;

    /// <summary>Titulo normalizado (minusculas, espacios colapsados): la llave con la que se resuelven los enlaces.</summary>
    public string TituloClave { get; set; } = string.Empty;

    /// <summary>Cuerpo en markdown (texto largo). No se registra en logs.</summary>
    public string Cuerpo { get; set; } = string.Empty;

    /// <summary>Usuario (plataforma) que creo la nota: puede archivarla ademas del admin.</summary>
    public Guid? AutorUsuarioId { get; set; }

    public string? AutorNombre { get; set; }

    public string? ActualizadoPorNombre { get; set; }

    /// <summary>Ruta del .md de origen cuando la nota llego importando un vault de Obsidian.</summary>
    public string? ImportadoDe { get; set; }

    /// <summary>Carpeta de la nota: ruta con '/' (p.ej. "Normas/2025"). Null = raiz del cerebro (max 300).</summary>
    public string? Carpeta { get; set; }

    public long Version { get; set; }

    public DateTimeOffset? ArchivadoEn { get; set; }

    public Guid? ArchivadoPor { get; set; }
}

/// <summary>
/// Version ANTERIOR de una nota: foto de titulo y cuerpo tomada en el mismo SaveChanges que la reemplaza (editar,
/// renombrar, importar sobrescribiendo o restaurar). La version vigente vive en <see cref="CerebroNota"/>. No se edita
/// ni se borra desde la aplicacion.
/// </summary>
public class CerebroNotaVersion : TenantEntity
{
    public Guid CerebroId { get; set; }

    public Guid NotaId { get; set; }

    public CerebroNota? Nota { get; set; }

    /// <summary>Numero de version que tenia la nota con este contenido (<see cref="CerebroNota.Version"/>).</summary>
    public long Version { get; set; }

    public string Titulo { get; set; } = string.Empty;

    /// <summary>Cuerpo en markdown (texto largo). No se registra en logs.</summary>
    public string Cuerpo { get; set; } = string.Empty;

    /// <summary>Quien escribio este contenido.</summary>
    public string? EscritaPorNombre { get; set; }

    /// <summary>Desde cuando estuvo vigente este contenido.</summary>
    public DateTimeOffset VigenteDesde { get; set; }

    /// <summary>Quien la reemplazo (el momento es <c>CreatedAt</c>).</summary>
    public string? ReemplazadaPorNombre { get; set; }

    /// <summary>Por donde llego el cambio que la reemplazo (ver <see cref="CerebroCambioOrigenes"/>).</summary>
    public string Origen { get; set; } = CerebroCambioOrigenes.Pantalla;

    /// <summary>Motivo del cambio que la reemplazo (lo exige la conexion MCP).</summary>
    public string? Motivo { get; set; }
}

/// <summary>Por donde llega un cambio al contenido de una nota.</summary>
public static class CerebroCambioOrigenes
{
    /// <summary>Editada en la pagina del cerebro.</summary>
    public const string Pantalla = "pantalla";

    /// <summary>Editada por una IA conectada (MCP).</summary>
    public const string Ia = "ia";

    /// <summary>Sobrescrita al importar un vault.</summary>
    public const string Importar = "importar";

    /// <summary>Se renombro otra nota y aqui se reescribieron sus enlaces.</summary>
    public const string Renombrar = "renombrar";

    /// <summary>Se restauro una version anterior.</summary>
    public const string Restaurar = "restaurar";
}

/// <summary>
/// Enlace DERIVADO de una nota: se reescribe en la misma transaccion en que se guarda la nota. Permite los
/// backlinks y el grafo con una sola consulta. Los enlaces a notas se resuelven por <see cref="ClaveDestino"/> =
/// <see cref="CerebroNota.TituloClave"/>, asi un enlace a una nota que aun no existe queda resuelto al crearla.
/// </summary>
public class CerebroNotaEnlace : TenantEntity
{
    public Guid CerebroId { get; set; }

    public Guid NotaOrigenId { get; set; }

    public CerebroNota? NotaOrigen { get; set; }

    /// <summary>note | tag.</summary>
    public string TipoDestino { get; set; } = string.Empty;

    /// <summary>Titulo normalizado o etiqueta en minusculas, segun el tipo.</summary>
    public string ClaveDestino { get; set; } = string.Empty;

    /// <summary>Texto como se escribio (para mostrar el nodo fantasma con su titulo original).</summary>
    public string? Etiqueta { get; set; }
}

/// <summary>
/// Adjunto (imagen rasterizada o PDF) de un cerebro, embebido desde las notas con <c>![[nombre]]</c>. El binario
/// vive en la fila (bytea, max 10 MB validado en el servicio). Nombre unico por cerebro. El borrado es definitivo.
/// </summary>
public class CerebroAdjunto : TenantEntity
{
    public Guid CerebroId { get; set; }

    public Cerebro? Cerebro { get; set; }

    public string Nombre { get; set; } = string.Empty;

    public string TipoMime { get; set; } = string.Empty;

    public long Tamano { get; set; }

    public byte[] Contenido { get; set; } = Array.Empty<byte>();
}

/// <summary>
/// Vinculo agente de IA - cerebro: que cerebros consulta un agente y como. Con <see cref="Modo"/> "contexto" el
/// orquestador inyecta notas del cerebro en el prompt hasta <see cref="MaxTokensContexto"/>.
/// </summary>
public class AiAgentCerebro : TenantEntity
{
    public Guid AgentId { get; set; }

    public AiAgent? Agent { get; set; }

    public Guid CerebroId { get; set; }

    public Cerebro? Cerebro { get; set; }

    /// <summary>contexto | herramientas | ambos (ver <see cref="AiAgentCerebroModos"/>).</summary>
    public string Modo { get; set; } = AiAgentCerebroModos.Contexto;

    public int MaxTokensContexto { get; set; } = 6000;

    public int Orden { get; set; }
}

/// <summary>Modos de consulta de un cerebro por un agente de IA.</summary>
public static class AiAgentCerebroModos
{
    public const string Contexto = "contexto";
    public const string Herramientas = "herramientas";
    public const string Ambos = "ambos";

    public static bool EsValido(string? modo) => modo is Contexto or Herramientas or Ambos;
}
