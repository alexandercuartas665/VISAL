using Visal.Application.Urgencias;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Interruptor de Hospitalizacion (Capa 9) POR ENTORNO, propio y separado del de Urgencias (decision 7 del plan de
/// trabajo). Ademas cada sede se habilita en su politica (HospitalizacionPolicy.HabilitadoProduccion).
/// </summary>
public interface IHospitalizacionFeature
{
    /// <summary>True si Hospitalizacion esta encendida en este entorno.</summary>
    bool Habilitado { get; }
}

/// <summary>
/// Misma regla que <see cref="UrgenciasFeature"/>: encendido con <see cref="Variable"/> = "true" o en Development;
/// variable ausente o con otro valor fuera de Development = APAGADO. Solo filtra pantalla: no borra ni reescribe datos.
/// </summary>
public sealed class HospitalizacionFeature(bool habilitado) : IHospitalizacionFeature
{
    public const string Variable = "VISAL_HOSPITALIZACION_HABILITADO";

    public bool Habilitado { get; } = habilitado;

    /// <summary>Regla pura (para los tests): "true" en la variable o entorno Development.</summary>
    public static HospitalizacionFeature Desde(string? valorVariable, bool esDevelopment) =>
        new(esDevelopment || string.Equals(valorVariable?.Trim(), "true", StringComparison.OrdinalIgnoreCase));

    /// <summary>Lee <see cref="Variable"/> del proceso. Unico sitio del codigo que la lee.</summary>
    public static HospitalizacionFeature DesdeEntorno(bool esDevelopment) =>
        Desde(Environment.GetEnvironmentVariable(Variable), esDevelopment);

    /// <summary>
    /// "hospitalizacion", "hospitalizacion.*", "hospitalizacion-*" (opciones del menu) y "cfg-hospitalizacion"; y el ambito de aprobacion "formulario.clinico", que por
    /// ahora solo usa este modulo.
    /// </summary>
    public static bool EsClaveDeHospitalizacion(string? clave)
    {
        var c = clave?.Trim() ?? "";
        return c.Equals("hospitalizacion", StringComparison.OrdinalIgnoreCase)
            || c.Equals("cfg-hospitalizacion", StringComparison.OrdinalIgnoreCase)
            || c.Equals(GobiernoClinico.AmbitosAprobacion.FormularioClinico, StringComparison.OrdinalIgnoreCase)
            || c.StartsWith("hospitalizacion.", StringComparison.OrdinalIgnoreCase)
            || c.StartsWith("hospitalizacion-", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Regla unica de que claves (menu, permisos de rol, permiso generador de Autorizaciones) se muestran segun los dos
/// interruptores. Ubicaciones y aprobadores clinicos los usan los dos modulos: se muestran si CUALQUIERA esta encendido.
/// </summary>
public static class ModulosHospitalarios
{
    /// <summary>Claves que comparten Urgencias y Hospitalizacion.</summary>
    public static bool EsCompartida(string? clave)
    {
        var c = clave?.Trim() ?? "";
        return c.Equals("cfg-ubicaciones", StringComparison.OrdinalIgnoreCase)
            || c.Equals("cfg-aprobadores-clinicos", StringComparison.OrdinalIgnoreCase)
            || c.StartsWith("ubicaciones.", StringComparison.OrdinalIgnoreCase);
    }

    /// <param name="hospitalizacion">null = apagada (fail-closed).</param>
    public static bool Muestra(IUrgenciasFeature urgencias, IHospitalizacionFeature? hospitalizacion, string? clave)
    {
        ArgumentNullException.ThrowIfNull(urgencias);
        var hos = hospitalizacion?.Habilitado ?? false;
        if (HospitalizacionFeature.EsClaveDeHospitalizacion(clave)) return hos;
        if (hos && EsCompartida(clave)) return true;
        return urgencias.Muestra(clave);
    }
}
