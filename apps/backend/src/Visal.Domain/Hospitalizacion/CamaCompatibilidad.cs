using System.Text.Json;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Domain.Hospitalizacion;

/// <summary>Cama vista por la regla de compatibilidad (Capa 9 doc 4 seccion 2).</summary>
/// <param name="OcupanteSexo">Sexo crudo del ocupante; null si la cama esta libre o no se conoce.</param>
/// <param name="MismaUnidadSolicitada">true si la cama es de la unidad que pidio la solicitud (solo puntaje).</param>
/// <param name="EnHabitacion">false si la cama cuelga directo de la unidad (sala abierta): no se puede aislar sola.</param>
public sealed record CamaCandidata(Guid LocationId, string Codigo, LocationEstado Estado, LocationAislamiento? Aislamiento,
    LocationSexoCohorte? SexoCohorteHabitacion, bool EsContingencia, bool TieneMonitor, string? OcupanteSexo,
    LocationAislamiento? OcupanteAislamiento, bool MismaUnidadSolicitada = false, bool EnHabitacion = true);

public sealed record RequisitosCama(LocationAislamiento? Aislamiento, string? SexoPaciente, bool RequiereMonitoreo, bool PermitirContingencia);

/// <param name="Motivos">Por que no es compatible; vacio si lo es.</param>
/// <param name="Puntaje">Ordena las propuestas; solo tiene sentido entre camas compatibles.</param>
public sealed record CompatibilidadResultado(bool Compatible, IReadOnlyList<string> Motivos, int Puntaje);

/// <summary>
/// Compatibilidad entre una cama y los requisitos del paciente (R4 y R5 de la Fase 8.1 mas las reglas de la Capa 9,
/// HOS-RF-03 y HOS-RN-06). Pura: no toca BD. La validacion definitiva la repite EpisodioUbicacionService al ocupar.
/// </summary>
public static class CamaCompatibilidad
{
    public const int PuntosMismaUnidad = 10;
    public const int PuntosCohorteIgual = 5;
    public const int PuntosSinHermanas = 3;
    public const int PuntosContingencia = -20;

    /// <param name="hermanasHabitacion">Las demas camas de la misma habitacion (sin la evaluada).</param>
    public static CompatibilidadResultado Evaluar(CamaCandidata cama, RequisitosCama req, IReadOnlyList<CamaCandidata> hermanasHabitacion)
    {
        ArgumentNullException.ThrowIfNull(cama);
        ArgumentNullException.ThrowIfNull(req);
        ArgumentNullException.ThrowIfNull(hermanasHabitacion);

        var motivos = new List<string>();
        // La camilla de pasillo y la sala abierta no son una habitacion individual aunque no tengan hermanas.
        var individual = cama.EnHabitacion && !cama.EsContingencia && hermanasHabitacion.Count == 0;
        var ocupadas = hermanasHabitacion.Where(h => h.Estado is LocationEstado.Ocupada or LocationEstado.Aislamiento).ToList();

        if (cama.Estado != LocationEstado.Disponible)
            motivos.Add($"La cama no esta disponible ({LocationTransicionValidator.Nombre(cama.Estado).ToLowerInvariant()}).");

        if (req.Aislamiento is { } pedido && cama.Aislamiento != pedido && !individual)
            motivos.Add($"La cama no es de aislamiento {NombreAislamiento(pedido)} ni es una habitacion individual.");

        if (ocupadas.Any(h => AislamientoDelOcupante(h) is var (conocido, tipo) && (!conocido || tipo != req.Aislamiento)))
            motivos.Add("En la habitacion hay un paciente con otra condicion de aislamiento.");

        if (!SexoNormalizer.CumpleCohorte(cama.SexoCohorteHabitacion, req.SexoPaciente))
            motivos.Add("La habitacion es de cohorte de otro sexo.");

        if (req.RequiereMonitoreo && !cama.TieneMonitor)
            motivos.Add("El paciente necesita monitoreo y la cama no tiene monitor.");

        if (cama.EsContingencia && !req.PermitirContingencia)
            motivos.Add("Es un espacio de contingencia y la sede no lo permite.");

        var puntaje = 0;
        if (cama.MismaUnidadSolicitada) puntaje += PuntosMismaUnidad;
        if (CohorteIgual(cama, req, ocupadas)) puntaje += PuntosCohorteIgual;
        if (req.Aislamiento is not null && individual) puntaje += PuntosSinHermanas;
        if (cama.EsContingencia) puntaje += PuntosContingencia;
        return new CompatibilidadResultado(motivos.Count == 0, motivos, puntaje);
    }

    /// <summary>Una cama en Aislamiento sin tipo conocido no cuenta como "sin aislamiento": se trata como incompatible.</summary>
    private static (bool Conocido, LocationAislamiento? Tipo) AislamientoDelOcupante(CamaCandidata cama)
    {
        var tipo = cama.OcupanteAislamiento ?? (cama.Estado == LocationEstado.Aislamiento ? cama.Aislamiento : null);
        return (tipo is not null || cama.Estado != LocationEstado.Aislamiento, tipo);
    }

    /// <summary>Habitacion declarada de ese sexo, o con todos sus ocupantes de ese sexo. Sexo desconocido no suma.</summary>
    private static bool CohorteIgual(CamaCandidata cama, RequisitosCama req, List<CamaCandidata> ocupadas)
    {
        var sexo = SexoNormalizer.Normalizar(req.SexoPaciente);
        if (sexo is null) return false;
        var cohorte = cama.SexoCohorteHabitacion switch
        {
            LocationSexoCohorte.F => "F",
            LocationSexoCohorte.M => "M",
            _ => null,
        };
        if (cohorte is not null) return cohorte == sexo;
        return ocupadas.Count > 0 && ocupadas.All(h => SexoNormalizer.Normalizar(h.OcupanteSexo) == sexo);
    }

    /// <summary>Lee Location.AtributosJson.tieneMonitor; ausente, mal formado o de otro tipo = false.</summary>
    public static bool TieneMonitor(string? atributosJson)
    {
        if (string.IsNullOrWhiteSpace(atributosJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(atributosJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("tieneMonitor", out var v) && v.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string NombreAislamiento(LocationAislamiento tipo) => tipo switch
    {
        LocationAislamiento.Contacto => "por contacto",
        LocationAislamiento.Gotas => "por gotas",
        LocationAislamiento.Aereo => "aereo",
        LocationAislamiento.Protector => "protector",
        _ => tipo.ToString(),
    };
}
