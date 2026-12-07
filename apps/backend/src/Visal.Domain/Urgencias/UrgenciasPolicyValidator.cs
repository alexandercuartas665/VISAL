using System.Text.Json;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Domain.Urgencias;

/// <summary>
/// Capa 8 doc 3 seccion 9: validador puro de <see cref="UrgenciasPolicy"/>. Rechaza PermitirProtocoloNoAprobado junto
/// con HabilitadoProduccion; HabilitadoProduccion con Estado menor que Aprobado; umbrales de saturacion fuera de orden
/// (ajuste 2C); y un KpiUmbralesJson que no sea un objeto cuyas claves tengan "objetivo" y "alerta" numericos. La regla
/// "produccion exige protocolo Activo aprobado en la sede" necesita BD y vive en UrgenciasPolicyService.
/// Mensajes en espanol para la UI.
/// </summary>
public static class UrgenciasPolicyValidator
{
    public static IReadOnlyList<string> Validar(UrgenciasPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var errores = new List<string>();
        if (policy.PermitirProtocoloNoAprobado && policy.HabilitadoProduccion)
        {
            errores.Add("No se puede habilitar produccion y a la vez permitir protocolos no aprobados.");
        }
        if (policy.HabilitadoProduccion && policy.Estado < ProtocoloEstado.Aprobado)
        {
            errores.Add("Para habilitar produccion la politica debe estar aprobada.");
        }
        var umbrales = ValidarUmbralesSaturacion(policy.SaturacionAmarillaPct, policy.SaturacionRojaPct, policy.SaturacionNegraPct);
        if (umbrales is not null) { errores.Add(umbrales); }
        errores.AddRange(ValidarKpiUmbrales(policy.KpiUmbralesJson));
        errores.AddRange(ValidarHospitalesDesvio(policy.HospitalesDesvioJson));
        var reserva = ValidarReservaTraumaMin(policy.ReservaTraumaMin);
        if (reserva is not null) { errores.Add(reserva); }
        errores.AddRange(ValidarDestinatariosWhatsApp(policy.CodigosWhatsAppDestinatariosJson));
        errores.AddRange(ValidarSaturacionChecklist(policy.SaturacionChecklistJson));
        errores.AddRange(ValidarCertificantesTipos(policy.CertificantesTiposJson));
        return errores;
    }

    public const int ReservaTraumaMinMinimo = 5;
    public const int ReservaTraumaMinMaximo = 240;

    /// <summary>Ola 8D (U8, Q-8D-2): null o entre 5 y 240 minutos.</summary>
    public static string? ValidarReservaTraumaMin(int? minutos) =>
        minutos is null or (>= ReservaTraumaMinMinimo and <= ReservaTraumaMinMaximo)
            ? null
            : $"El tiempo maximo de un box reservado debe estar entre {ReservaTraumaMinMinimo} y {ReservaTraumaMinMaximo} minutos.";

    public const int DestinatariosWhatsAppMax = 10;
    public const int DestinatarioNombreMaxLength = 80;

    /// <summary>Destinatario de WhatsApp de codigos (U14). Tipos vacio = todos los codigos.</summary>
    public sealed record DestinatarioWhatsApp(string Nombre, string Telefono, IReadOnlyList<string> Tipos);

    /// <summary>
    /// Ola 8D (U14, P4): [{"nombre","telefono","tipos":[...]}]: maximo 10; nombre obligatorio de maximo 80 caracteres;
    /// telefono de 10 a 15 digitos sin "+" ni otros signos; sin telefonos repetidos. null o vacio = valido. Los tipos se
    /// validan contra el catalogo del tenant en el servicio (necesita BD).
    /// </summary>
    public static IReadOnlyList<string> ValidarDestinatariosWhatsApp(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        var lista = LeerDestinatariosWhatsApp(json);
        if (lista is null) { return ["Los destinatarios de WhatsApp deben ser una lista de {nombre, telefono, tipos}."]; }
        var errores = new List<string>();
        if (lista.Count > DestinatariosWhatsAppMax) { errores.Add($"Registra maximo {DestinatariosWhatsAppMax} destinatarios de WhatsApp."); }
        if (lista.Any(d => string.IsNullOrWhiteSpace(d.Nombre))) { errores.Add("Cada destinatario de WhatsApp necesita un nombre."); }
        if (lista.Any(d => d.Nombre.Trim().Length > DestinatarioNombreMaxLength))
        {
            errores.Add($"El nombre de cada destinatario admite maximo {DestinatarioNombreMaxLength} caracteres.");
        }
        if (lista.Any(d => !TelefonoValido(d.Telefono)))
        {
            errores.Add("Cada telefono debe tener de 10 a 15 digitos con el indicativo del pais, sin + ni espacios.");
        }
        var tels = lista.Select(d => d.Telefono.Trim()).Where(t => t.Length > 0).ToList();
        if (tels.Count != tels.Distinct(StringComparer.Ordinal).Count()) { errores.Add("Hay telefonos de WhatsApp repetidos."); }
        return errores;
    }

    /// <summary>Lee la lista de destinatarios; null si el JSON no tiene la forma esperada. No valida reglas.</summary>
    public static IReadOnlyList<DestinatarioWhatsApp>? LeerDestinatariosWhatsApp(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) { return null; }
            var lista = new List<DestinatarioWhatsApp>();
            foreach (var e in doc.RootElement.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) { return null; }
                var nombre = Texto(e, "nombre");
                var telefono = Texto(e, "telefono");
                if (nombre is null || telefono is null) { return null; }
                var tipos = new List<string>();
                if (e.TryGetProperty("tipos", out var t) && t.ValueKind != JsonValueKind.Null)
                {
                    if (t.ValueKind != JsonValueKind.Array) { return null; }
                    foreach (var x in t.EnumerateArray())
                    {
                        if (x.ValueKind != JsonValueKind.String) { return null; }
                        if (!string.IsNullOrWhiteSpace(x.GetString())) { tipos.Add(x.GetString()!.Trim()); }
                    }
                }
                lista.Add(new DestinatarioWhatsApp(nombre, telefono, tipos));
            }
            return lista;
        }
        catch (JsonException) { return null; }
    }

    private static string? Texto(JsonElement e, string prop) =>
        e.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : null;

    private static bool TelefonoValido(string? t)
    {
        var s = t?.Trim() ?? "";
        return s.Length is >= 10 and <= 15 && s.All(char.IsAsciiDigit);
    }

    public const int SaturacionChecklistMaxItems = 10;
    public const int SaturacionChecklistItemMaxLength = 150;
    public static readonly IReadOnlyList<string> SaturacionChecklistNiveles = ["Verde", "Amarilla", "Roja", "Negra"];

    /// <summary>
    /// Ola 8D (U15, P6): {"Amarilla":["..."],...} con claves Verde, Amarilla, Roja y Negra; maximo 10 items de 150
    /// caracteres por nivel, sin vacios ni repetidos. null o vacio = valido.
    /// </summary>
    public static IReadOnlyList<string> ValidarSaturacionChecklist(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        var mapa = LeerSaturacionChecklist(json);
        if (mapa is null) { return ["El checklist de saturacion debe ser {\"Nivel\": [\"accion\", ...]} con Verde, Amarilla, Roja o Negra."]; }
        var errores = new List<string>();
        foreach (var (nivel, items) in mapa)
        {
            if (items.Count > SaturacionChecklistMaxItems) { errores.Add($"El checklist de {nivel} admite maximo {SaturacionChecklistMaxItems} items."); }
            if (items.Any(string.IsNullOrWhiteSpace)) { errores.Add($"El checklist de {nivel} tiene items vacios."); }
            var t = items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => i.Trim()).ToList();
            if (t.Count != t.Distinct(StringComparer.OrdinalIgnoreCase).Count()) { errores.Add($"El checklist de {nivel} tiene items repetidos."); }
            if (t.Any(i => i.Length > SaturacionChecklistItemMaxLength))
            {
                errores.Add($"Cada item del checklist de {nivel} admite maximo {SaturacionChecklistItemMaxLength} caracteres.");
            }
        }
        return errores;
    }

    /// <summary>Lee el checklist por nivel (clave canonica del nivel); null si la forma no es valida o hay un nivel desconocido.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>>? LeerSaturacionChecklist(string? json)
    {
        var mapa = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) { return mapa; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { return null; }
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var nivel = SaturacionChecklistNiveles.FirstOrDefault(n => string.Equals(n, p.Name, StringComparison.OrdinalIgnoreCase));
                if (nivel is null || p.Value.ValueKind != JsonValueKind.Array || mapa.ContainsKey(nivel)) { return null; }
                var items = new List<string>();
                foreach (var x in p.Value.EnumerateArray())
                {
                    if (x.ValueKind != JsonValueKind.String) { return null; }
                    items.Add(x.GetString() ?? "");
                }
                mapa[nivel] = items;
            }
            return mapa;
        }
        catch (JsonException) { return null; }
    }

    public const int CertificantesTiposMax = 20;

    /// <summary>
    /// R-fix H-R-7 (Q-RF-1): lista JSON de ids de TipoProfesional: maximo 20 y sin repetidos. null o vacio = valido (nadie
    /// certifica). Que los tipos sean del tenant lo valida el servicio (necesita BD).
    /// </summary>
    public static IReadOnlyList<string> ValidarCertificantesTipos(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        var lista = LeerCertificantesTipos(json);
        if (lista is null) { return ["Los tipos de profesional certificantes deben ser una lista de tipos del catalogo."]; }
        var errores = new List<string>();
        if (lista.Count > CertificantesTiposMax) { errores.Add($"Elige maximo {CertificantesTiposMax} tipos de profesional certificantes."); }
        if (lista.Count != lista.Distinct().Count()) { errores.Add("Hay tipos de profesional certificantes repetidos."); }
        return errores;
    }

    /// <summary>R-fix H-R-7: ids de la lista; null si el JSON no es una lista de ids validos.</summary>
    public static IReadOnlyList<Guid>? LeerCertificantesTipos(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        try
        {
            var crudos = JsonSerializer.Deserialize<List<string?>>(json);
            if (crudos is null) { return []; }
            var ids = new List<Guid>();
            foreach (var c in crudos)
            {
                if (!Guid.TryParse(c, out var g) || g == Guid.Empty) { return null; }
                ids.Add(g);
            }
            return ids;
        }
        catch (JsonException) { return null; }
    }

    public const int HospitalesDesvioMax = 10;
    public const int HospitalDesvioMaxLength = 150;

    /// <summary>
    /// Ola 8B-2 (U10, N7): lista JSON de nombres de hospital: maximo 10, sin vacios ni repetidos (sin distinguir mayusculas),
    /// maximo 150 caracteres cada uno y sin numeros de telefono (7 o mas digitos). null o vacio = valido (sin lista).
    /// </summary>
    public static IReadOnlyList<string> ValidarHospitalesDesvio(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return []; }
        List<string?>? lista;
        try { lista = JsonSerializer.Deserialize<List<string?>>(json); }
        catch (JsonException) { return ["La lista de hospitales de desvio debe ser una lista de nombres."]; }
        if (lista is null) { return []; }
        var errores = new List<string>();
        if (lista.Count > HospitalesDesvioMax) { errores.Add($"Registra maximo {HospitalesDesvioMax} hospitales de desvio."); }
        if (lista.Any(h => string.IsNullOrWhiteSpace(h))) { errores.Add("Los hospitales de desvio no pueden tener nombres vacios."); }
        var nombres = lista.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h!.Trim()).ToList();
        if (nombres.Count != nombres.Distinct(StringComparer.OrdinalIgnoreCase).Count()) { errores.Add("Hay hospitales de desvio repetidos."); }
        if (nombres.Any(h => h.Length > HospitalDesvioMaxLength))
        {
            errores.Add($"Cada hospital de desvio admite maximo {HospitalDesvioMaxLength} caracteres.");
        }
        if (nombres.Any(h => h.Count(char.IsDigit) >= 7))
        {
            errores.Add("Los hospitales de desvio llevan solo el nombre, sin telefonos.");
        }
        return errores;
    }

    /// <summary>
    /// Ajuste 2C (doc 3 seccion 9, H-2B-1; wireframe C3): 0 &lt; amarilla &lt; roja &lt; negra &lt;= 100. Null = valido.
    /// </summary>
    public static string? ValidarUmbralesSaturacion(decimal amarillaPct, decimal rojaPct, decimal negraPct) =>
        0 < amarillaPct && amarillaPct < rojaPct && rojaPct < negraPct && negraPct <= 100
            ? null
            : "Los umbrales de saturacion deben cumplir 0 < Amarilla < Roja < Negra <= 100 (en porcentaje).";

    /// <summary>Errores de KpiUmbralesJson: {"indicador":{"objetivo":n,"alerta":n}, ...}. Vacio = valido.</summary>
    public static IReadOnlyList<string> ValidarKpiUmbrales(string? json)
    {
        var errores = new List<string>();
        if (string.IsNullOrWhiteSpace(json)) { return errores; }
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException) { return ["Los umbrales de indicadores no son un JSON valido."]; }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return ["Los umbrales de indicadores deben ser un objeto {\"indicador\": {\"objetivo\": n, \"alerta\": n}}."];
            }
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object
                    || !Numero(p.Value, "objetivo") || !Numero(p.Value, "alerta"))
                {
                    errores.Add($"El indicador \"{p.Name}\" debe tener \"objetivo\" y \"alerta\" numericos.");
                }
            }
        }
        return errores;
    }

    private static bool Numero(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number;
}
