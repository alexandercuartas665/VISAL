namespace Visal.Application.Urgencias;

/// <summary>
/// IMP-106 (hotfix interruptor de Urgencias): el modulo de Urgencias (Capa 8) se enciende POR ENTORNO. Punto unico de verdad
/// para el menu, las rutas, los CSV, el worker y los filtros de Roles/Autorizaciones: todos consultan este servicio y nadie
/// lee la variable de entorno directamente salvo <see cref="UrgenciasFeature"/>.
/// </summary>
public interface IUrgenciasFeature
{
    /// <summary>True si Urgencias esta encendido en este entorno.</summary>
    bool Habilitado { get; }
}

/// <summary>
/// Implementacion de <see cref="IUrgenciasFeature"/>. Encendido si la variable <see cref="Variable"/> vale "true" (sin
/// distinguir mayusculas) O el entorno es Development (dev 5086 y los tests siguen igual). Variable ausente o con otro valor
/// fuera de Development = APAGADO (fail-closed): PROD no muestra Urgencias aunque el codigo este en main. Solo filtra la
/// pantalla: no borra ni reescribe datos (migraciones, rol_permisos y filas de urgencias quedan como estan).
/// </summary>
public sealed class UrgenciasFeature : IUrgenciasFeature
{
    public const string Variable = "VISAL_URGENCIAS_HABILITADO";

    /// <summary>Texto unico de las paginas de Urgencias cuando el interruptor esta apagado (usuario final, espanol).</summary>
    public const string MensajeNoHabilitado = "Modulo no habilitado en este entorno";

    /// <summary>Items del menu lateral (NavMenuCatalog) que el interruptor oculta.</summary>
    public static readonly IReadOnlySet<string> ClavesMenu =
        new HashSet<string>(["urgencias", "cfg-urgencias", "cfg-ubicaciones", "cfg-aprobadores-clinicos"], StringComparer.OrdinalIgnoreCase);

    public UrgenciasFeature(bool habilitado) => Habilitado = habilitado;

    public bool Habilitado { get; }

    /// <summary>Regla pura (para los tests): "true" en la variable o entorno Development.</summary>
    public static UrgenciasFeature Desde(string? valorVariable, bool esDevelopment) =>
        new(esDevelopment || string.Equals(valorVariable?.Trim(), "true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Lee <see cref="Variable"/> del proceso. Unico sitio del codigo que la lee.</summary>
    public static UrgenciasFeature DesdeEntorno(bool esDevelopment) =>
        Desde(Environment.GetEnvironmentVariable(Variable), esDevelopment);

    /// <summary>
    /// True si la clave (item de menu, permiso de rol o permiso generador de Autorizaciones) pertenece a Urgencias:
    /// "urgencias", "urgencias.*", "ubicaciones.*" y los items de configuracion de <see cref="ClavesMenu"/>.
    /// </summary>
    public static bool EsClaveDeUrgencias(string? clave)
    {
        if (string.IsNullOrWhiteSpace(clave)) return false;
        var c = clave.Trim();
        return ClavesMenu.Contains(c)
            || c.StartsWith("urgencias.", StringComparison.OrdinalIgnoreCase)
            || c.StartsWith("ubicaciones.", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Atajos sobre <see cref="IUrgenciasFeature"/> para filtrar listas de pantalla.</summary>
public static class UrgenciasFeatureExtensions
{
    /// <summary>True si la clave se puede mostrar: el interruptor esta encendido o la clave no es de Urgencias.</summary>
    public static bool Muestra(this IUrgenciasFeature feature, string? clave) =>
        feature.Habilitado || !UrgenciasFeature.EsClaveDeUrgencias(clave);
}
