namespace Visal.Application.Tenancy;

/// <summary>
/// Capa 8 Ola 8F (S1, IMP-97): regla unica de "paciente NN provisional". El NN lo crea solo Urgencias (P8) con
/// TipoDocumento = "NN"; Admision lo muestra con etiqueta y no lo modifica (S5). El literal de EpisodioService (8.1)
/// no se toca (B7).
/// </summary>
public static class PacienteNn
{
    public const string Tipo = "NN";

    public const string MsgNoModificar =
        "Un paciente NN provisional se identifica desde Urgencias (reconciliacion); Admision no lo modifica.";

    public const string MsgSoloUrgencias = "El tipo de documento NN solo lo crea Urgencias.";

    /// <summary>Cierre de la Ola 8, C2.1 (O1 de la 8F, Q-C-2 a): un NN con un episodio de urgencias abierto no se
    /// desactiva desde Admision.</summary>
    public const string MsgNnConEpisodioAbierto =
        "Este paciente NN tiene un episodio de urgencias abierto; Urgencias lo inactiva al reconciliarlo o cancelarlo.";

    /// <summary>true si el tipo de documento es NN (sin distinguir mayusculas ni espacios).</summary>
    public static bool Es(string? tipoDocumento) =>
        tipoDocumento is not null && string.Equals(tipoDocumento.Trim(), Tipo, StringComparison.OrdinalIgnoreCase);
}
