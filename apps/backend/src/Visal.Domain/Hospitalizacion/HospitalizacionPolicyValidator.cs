using System.Globalization;
using System.Text.Json;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Reglas de combinacion de <see cref="HospitalizacionPolicy"/> (Capa 9 doc 3 seccion 10). Puro: lo que necesita BD
/// (hay checklist Activo para la sede, el rol de escalamiento existe) llega resuelto. Mensajes en espanol para la UI.
/// </summary>
public static class HospitalizacionPolicyValidator
{
    /// <param name="tieneChecklistActivo">Hay una EgresoChecklistVersion Activo resoluble para la sede.</param>
    /// <param name="formatosClinicosAprobados">
    /// Plan de cuidados y epicrisis configurados con aprobacion clinica vigente (doc 3 seccion 11, decision 6).
    /// </param>
    /// <param name="rolEscalamientoExiste">EscalarAlertaARolId es un rol del tenant (se ignora si es null).</param>
    public static IReadOnlyList<string> Validar(HospitalizacionPolicy policy, bool tieneChecklistActivo,
        bool formatosClinicosAprobados, bool rolEscalamientoExiste = true)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var errores = new List<string>();
        if (policy.HabilitadoProduccion && policy.Estado < ProtocoloEstado.Aprobado)
            errores.Add("Para habilitar la sede la politica debe estar aprobada.");
        if (policy.HabilitadoProduccion && policy.Estado == ProtocoloEstado.Retirado)
            errores.Add("Una politica retirada no puede habilitar la sede.");
        if (policy.HabilitadoProduccion && !tieneChecklistActivo)
            errores.Add("Para habilitar la sede debe haber una lista de egreso activa.");
        if (policy.HabilitadoProduccion && !formatosClinicosAprobados)
            errores.Add("Para habilitar la sede los formatos de plan de cuidados y epicrisis deben estar activos y aprobados.");
        if (policy.EscalarAlertaARolId is not null && !rolEscalamientoExiste)
            errores.Add("El rol al que se escalan las alertas no existe.");

        foreach (var (valor, nombre) in Plazos(policy))
            if (valor <= 0) errores.Add($"{nombre} debe ser mayor que cero.");
        if (policy.MaxContingenciaPorUnidad < 0)
            errores.Add("El maximo de espacios de contingencia por unidad no puede ser negativo.");
        if (policy.EstanciaCriticaDias < policy.EstanciaProlongadaDias)
            errores.Add("La estancia critica no puede ser menor que la estancia prolongada.");
        if (policy.LimpiezaAlertaMin < policy.MinutosLimpiezaVencida)
            errores.Add("La alerta de limpieza no puede salir antes del objetivo de limpieza.");

        if (policy.ReservaLiberaMin <= policy.ReservaAvisoMin)
            errores.Add("La reserva se libera despues de avisar: ese plazo debe ser mayor que el del aviso.");

        errores.AddRange(ValidarKpiUmbrales(policy.KpiUmbralesJson));
        errores.AddRange(ValidarTurnos(policy.TurnosJson));
        errores.AddRange(ValidarObjetivosInterconsulta(policy.InterconsultaObjetivoHorasJson));
        errores.AddRange(ValidarCondicionesEgreso(policy.CondicionesEgresoJson));
        errores.AddRange(ChecklistItems.ValidarLimpieza(policy.LimpiezaChecklistJson));
        if (MapaRiesgos.Error(policy.MapaSignosRiesgoJson) is { } errorMapa)
            errores.Add(errorMapa);
        return errores;
    }

    private static IEnumerable<(int Valor, string Nombre)> Plazos(HospitalizacionPolicy p) =>
    [
        (p.HorasPlanCuidadoVencido, "El plazo del plan de cuidados"),
        (p.HorasEpicrisisVencida, "El plazo de la epicrisis"),
        (p.MinutosLimpiezaVencida, "El objetivo de limpieza"),
        (p.LimpiezaAlertaMin, "La alerta de limpieza"),
        (p.HorasCierreAdministrativoVencido, "El plazo del cierre administrativo"),
        (p.HorasAvisoAutorizacionVence, "El aviso de autorizacion por vencer"),
        (p.MinutosConteoFisicoTrasTurno, "El plazo del conteo fisico"),
        (p.SolicitudSinCamaAlertaMin, "La alerta de solicitud sin cama"),
        (p.CaidaRecienteHoras, "La marca de caida reciente"),
        (p.ReservaCohorteHoras, "El vencimiento de la reserva de cohorte"),
        (p.FallecimientoTardioHoras, "El plazo para registrar un fallecimiento sin motivo"),
        (p.TrasladoSinRecibirMin, "El aviso de traslado sin recibir"),
        (p.ReservaAvisoMin, "El aviso de reserva sin ingreso"),
        (p.ReservaLiberaMin, "La liberacion de la reserva"),
        (p.EstanciaProlongadaDias, "La estancia prolongada"),
        (p.EvolucionSinRegistroHoras, "El plazo sin evolucion"),
        (p.PermisoSalidaMaxHoras, "La duracion maxima del permiso de salida"),
        (p.SalidaTrasAltaHoras, "El plazo de salida tras el alta"),
        (p.EscalarAlertaSinAcuseMin, "El plazo para escalar alertas"),
        (p.WorkerIntervaloSeg, "El intervalo de revision"),
        (p.TableroRefrescoSeg, "El refresco del tablero"),
    ];

    /// <summary>
    /// Objeto cuyas claves son objetos con valores numericos y al menos un objetivo y una alerta (admite rango:
    /// objetivoMin, objetivoMax, alertaMin, alertaMax).
    /// </summary>
    public static IReadOnlyList<string> ValidarKpiUmbrales(string? json)
    {
        using var doc = Leer(json);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
            return ["Los umbrales de los indicadores no tienen un formato valido."];
        var errores = new List<string>();
        foreach (var p in doc.RootElement.EnumerateObject())
        {
            var valido = p.Value.ValueKind == JsonValueKind.Object;
            var (objetivo, alerta) = (false, false);
            if (valido)
            {
                foreach (var v in p.Value.EnumerateObject())
                {
                    if (v.Value.ValueKind != JsonValueKind.Number) { valido = false; break; }
                    objetivo |= v.Name.StartsWith("objetivo", StringComparison.Ordinal);
                    alerta |= v.Name.StartsWith("alerta", StringComparison.Ordinal);
                }
            }
            if (!valido || !objetivo || !alerta)
                errores.Add($"El indicador \"{p.Name}\" debe tener objetivo y alerta numericos.");
        }
        return errores;
    }

    /// <summary>[{"nombre","inicio":"HH:mm"}]: al menos uno, sin nombres ni horas repetidos.</summary>
    public static IReadOnlyList<string> ValidarTurnos(string? json)
    {
        const string formato = "Los turnos deben ser una lista con nombre y hora de inicio (HH:mm).";
        using var doc = Leer(json);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array) return [formato];
        var nombres = new List<string>();
        var horas = new List<TimeOnly>();
        foreach (var t in doc.RootElement.EnumerateArray())
        {
            if (Texto(t, "nombre") is not { } nombre || string.IsNullOrWhiteSpace(nombre)
                || !TimeOnly.TryParseExact(Texto(t, "inicio"), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var hora))
                return [formato];
            nombres.Add(nombre.Trim());
            horas.Add(hora);
        }
        if (nombres.Count == 0) return ["Registra al menos un turno."];
        if (nombres.Distinct(StringComparer.OrdinalIgnoreCase).Count() != nombres.Count || horas.Distinct().Count() != horas.Count)
            return ["Hay turnos con el nombre o la hora repetidos."];
        return [];
    }

    /// <summary>Una hora positiva por cada prioridad de interconsulta.</summary>
    public static IReadOnlyList<string> ValidarObjetivosInterconsulta(string? json)
    {
        using var doc = Leer(json);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Object)
            return ["Los tiempos de respuesta de interconsulta no tienen un formato valido."];
        return Enum.GetNames<InterconsultaPrioridad>()
            .Where(n => !doc.RootElement.TryGetProperty(n, out var v) || v.ValueKind != JsonValueKind.Number || v.GetDouble() <= 0)
            .Select(n => $"Falta el tiempo de respuesta de las interconsultas de prioridad {n.ToLowerInvariant()}.")
            .ToList();
    }

    public static IReadOnlyList<string> ValidarCondicionesEgreso(string? json)
    {
        using var doc = Leer(json);
        if (doc is null || doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0
            || doc.RootElement.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(x.GetString())))
            return ["Las condiciones de egreso deben ser una lista de textos con al menos una opcion."];
        return [];
    }

    private static JsonDocument? Leer(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonDocument.Parse(json); }
        catch (JsonException) { return null; }
    }

    private static string? Texto(JsonElement obj, string prop) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
