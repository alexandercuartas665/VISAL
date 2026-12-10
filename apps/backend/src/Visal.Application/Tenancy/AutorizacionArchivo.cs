using System.Globalization;
using System.Text.RegularExpressions;

namespace Visal.Application.Tenancy;

/// <summary>
/// IMP-112: fecha en que se subio el PDF de una autorizacion. Sale del nombre del archivo
/// ("yyyyMMdd-HHmmss-nombre.pdf", hora local de la subida) y no de Asignacion.AutorizacionCargadaEn:
/// esa se renueva al guardar el numero aunque el PDF no cambie, y falta en las historicas.
/// </summary>
public static partial class AutorizacionArchivo
{
    [GeneratedRegex(@"(?:^|/)(\d{8}-\d{6})-[^/]*$")]
    private static partial Regex MarcaEnNombre();

    /// <summary>Fecha/hora local de subida, o null si el nombre no la trae.</summary>
    public static DateTime? FechaCarga(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) { return null; }
        var m = MarcaEnNombre().Match(url.Trim());
        return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd-HHmmss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var f) ? f : null;
    }

    /// <summary>Texto para las ventanas: "Archivo cargado el 09/12/2026 11:47"; null sin fecha.</summary>
    public static string? TextoCarga(string? url) =>
        FechaCarga(url) is DateTime f
            ? "Archivo cargado el " + f.ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture)
            : null;
}
