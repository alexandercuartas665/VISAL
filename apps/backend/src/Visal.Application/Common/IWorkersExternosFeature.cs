namespace Visal.Application.Common;

/// <summary>
/// IMP-123: interruptor por entorno de los workers con efectos fuera de VISAL (alertas de WhatsApp, reintentos
/// RDA a MinSalud y lectura de buzones de correo). Un VISAL local sobre una copia de PROD trae las reglas
/// activas y las credenciales reales: sin este interruptor repite los envios que PROD ya hizo.
/// </summary>
public interface IWorkersExternosFeature
{
    bool Habilitados { get; }

    /// <summary>De donde sale el valor, para el log de arranque.</summary>
    string Origen { get; }
}

/// <summary>
/// Implementacion de <see cref="IWorkersExternosFeature"/>. La variable <see cref="Variable"/> manda si vale "true" o
/// "false"; ausente o con otro valor decide el entorno: APAGADO en Development y ENCENDIDO en los demas. PRUEBAS y PROD
/// corren en Production, asi que no necesitan la variable.
/// </summary>
public sealed class WorkersExternosFeature(bool habilitados, string origen) : IWorkersExternosFeature
{
    public const string Variable = "VISAL_WORKERS_EXTERNOS_HABILITADOS";

    public bool Habilitados { get; } = habilitados;

    public string Origen { get; } = origen;

    /// <summary>Regla pura (para los tests).</summary>
    public static WorkersExternosFeature Desde(string? valorVariable, bool esDevelopment)
    {
        if (bool.TryParse(valorVariable, out var valor)) { return new(valor, $"{Variable}={(valor ? "true" : "false")}"); }
        var entorno = esDevelopment ? "entorno Development" : "entorno distinto de Development";
        return new(!esDevelopment, string.IsNullOrWhiteSpace(valorVariable)
            ? entorno
            : $"{entorno}; {Variable} no vale true ni false y se ignora");
    }

    /// <summary>Lee <see cref="Variable"/> del proceso. Unico sitio del codigo que la lee.</summary>
    public static WorkersExternosFeature DesdeEntorno(bool esDevelopment) =>
        Desde(Environment.GetEnvironmentVariable(Variable), esDevelopment);
}
