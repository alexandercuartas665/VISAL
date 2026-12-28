namespace Visal.Application.Tenancy;

/// <summary>Operacion que admite el codigo de segunda persona: clave estable, nombre visible y permiso que lo genera.</summary>
public sealed record AutorizacionOperacion(string Clave, string Nombre, string PermisoGenerador);

/// <summary>
/// IMP-34 (Capa 8 Ola 8B-1, revision nivel4 N3): catalogo en codigo, sin esquema, de las operaciones que se confirman con
/// el codigo de Autorizaciones de una segunda persona. El permiso generador es propio de cada operacion y explicito (sin
/// implicito por rol, Q7); el de ejecutar la operacion no basta. Las operaciones de otras capas (Farmacia, Ingresos,
/// Plataforma...) se agregan cuando llegue su capa.
/// </summary>
public static class AutorizacionOperaciones
{
    public const string UrgenciasOverrideTriaje = "urgencias.override_triaje";
    public const string UrgenciasSaturacionNegra = "urgencias.saturacion_negra";
    /// <summary>IMP-152 (D29): egreso de urgencias de un menor sin acompanante, si la sede lo exige.</summary>
    public const string UrgenciasEgresoMenor = "urgencias.egreso_menor";
    /// <summary>Capa 9 (D29): un menor sale de hospitalizacion sin acudiente identificado.</summary>
    public const string HospitalizacionEgresoMenor = "hospitalizacion.egreso_menor";

    public static readonly IReadOnlyList<AutorizacionOperacion> Todas =
    [
        new(UrgenciasOverrideTriaje, "Urgencias - Cambio de nivel de triaje", "urgencias.autorizar_cambio_triaje"),
        new(UrgenciasSaturacionNegra, "Urgencias - Saturacion negra (Direccion Medica)", "urgencias.autorizar_saturacion_negra"),
        new(UrgenciasEgresoMenor, "Urgencias - Egreso de menor sin acompanante", "urgencias.egreso_menor_autorizar"),
        new(HospitalizacionEgresoMenor, "Hospitalizacion - Egreso de menor sin acudiente", "hospitalizacion.egreso_menor_autorizar"),
    ];

    public static AutorizacionOperacion? Buscar(string? clave) =>
        string.IsNullOrWhiteSpace(clave) ? null : Todas.FirstOrDefault(o => string.Equals(o.Clave, clave.Trim(), StringComparison.Ordinal));

    /// <summary>Operaciones cuyo permiso generador esta en <paramref name="permisos"/> (claim "perms"; sin implicito por rol).</summary>
    public static IReadOnlyList<AutorizacionOperacion> Permitidas(IEnumerable<string> permisos)
    {
        var set = new HashSet<string>(permisos, StringComparer.OrdinalIgnoreCase);
        return Todas.Where(o => set.Contains(o.PermisoGenerador)).ToList();
    }
}
