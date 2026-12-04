using System.Globalization;
using System.Text.Json;

namespace Visal.Domain.Urgencias;

/// <summary>Resultado de <see cref="TriajeRuleEngine.Evaluar"/> (doc 4 seccion 2). Nivel 0 = ninguna regla aplico y la
/// definicion no tiene regla default (ValidarDefinicion lo impide).</summary>
public sealed record TriajeEvaluacion(int Nivel, IReadOnlyList<ReglaDisparada> Reglas, int TiempoObjetivoMin,
    int ReevaluacionCadaMin, string? Circuito, IReadOnlyList<string> CodigosSugeridos, IReadOnlyList<string> CamposFaltantes);

public sealed record ReglaDisparada(string Id, int Nivel, string Etiqueta);

/// <summary>
/// Capa 8 doc 3 seccion 2.1 y doc 4 seccion 2: motor de reglas de triaje. Puro (sin BD ni DI). Evalua las reglas del
/// <c>DefinicionJson</c> del protocolo sobre las respuestas del formulario TRIAJE (name -> valor).
/// <list type="bullet">
/// <item>Condiciones: {"campo","op","valor"} con op == != &lt; &lt;= &gt; &gt;= in; {"all":[...]}; {"any":[...]}; {"default":true}.</item>
/// <item>modoResolucion "nivelMasUrgente": de las reglas no default que aplican gana el nivel mas urgente segun
/// <c>ordenNivelesAscendente</c> (true = menor numero mas urgente). Si ninguna aplica, se usa la regla default.</item>
/// <item>Conversion tolerante: "120", 120 y 120.0 son iguales (tambien "4,5"); booleanos true/"true"/"si"/"1".</item>
/// <item>Un campo ausente, null o vacio hace falsa cualquier comparacion sobre el.</item>
/// <item>Faltan camposObligatorios -> CamposFaltantes (el servicio rechaza guardar).</item>
/// </list>
/// Nada clinico se asume en C#: niveles, tiempos, circuitos, reglas y codigos sugeridos vienen de la definicion.
/// </summary>
public static class TriajeRuleEngine
{
    public const string ModoNivelMasUrgente = "nivelMasUrgente";
    private static readonly HashSet<string> Operadores = new(StringComparer.Ordinal) { "==", "!=", "<", "<=", ">", ">=", "in" };

    public static TriajeEvaluacion Evaluar(string definicionJson, string respuestasJson, bool ordenNivelesAscendente = true)
    {
        using var def = Parsear(definicionJson, "La definicion del protocolo");
        using var resp = Parsear(respuestasJson, "Las respuestas del triaje");
        if (def.RootElement.ValueKind != JsonValueKind.Object) { throw new ArgumentException("La definicion del protocolo debe ser un objeto JSON."); }
        if (resp.RootElement.ValueKind != JsonValueKind.Object) { throw new ArgumentException("Las respuestas del triaje deben ser un objeto JSON."); }
        var raiz = def.RootElement;
        var respuestas = resp.RootElement;

        var aplicadas = new List<ReglaDisparada>();
        var defaults = new List<ReglaDisparada>();
        if (raiz.TryGetProperty("reglas", out var reglas) && reglas.ValueKind == JsonValueKind.Array)
        {
            foreach (var r in reglas.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("cuando", out var cuando)) { continue; }
                if (!r.TryGetProperty("nivel", out var nv) || !EsEntero(nv, out var nivel)) { continue; }
                var regla = new ReglaDisparada(Texto(r, "id") ?? "", nivel, Texto(r, "etiqueta") ?? "");
                if (EsDefault(cuando)) { defaults.Add(regla); }
                else if (Cumple(cuando, respuestas)) { aplicadas.Add(regla); }
            }
        }

        var disparadas = aplicadas.Count > 0 ? aplicadas : defaults;
        var nivelFinal = disparadas.Count == 0 ? 0 : MasUrgente(disparadas.Select(d => d.Nivel), ordenNivelesAscendente);

        int tiempo = 0, reevaluacion = 0;
        string? circuito = null;
        if (nivelFinal != 0 && raiz.TryGetProperty("niveles", out var niveles) && niveles.ValueKind == JsonValueKind.Array)
        {
            foreach (var n in niveles.EnumerateArray())
            {
                if (n.ValueKind == JsonValueKind.Object && n.TryGetProperty("nivel", out var x) && EsEntero(x, out var v) && v == nivelFinal)
                {
                    tiempo = Entero(n, "tiempoObjetivoMin");
                    reevaluacion = Entero(n, "reevaluacionCadaMin");
                    circuito = Texto(n, "circuito");
                    break;
                }
            }
        }

        var codigos = new List<string>();
        if (raiz.TryGetProperty("codigosSugeridos", out var cs) && cs.ValueKind == JsonValueKind.Array)
        {
            foreach (var c in cs.EnumerateArray())
            {
                var codigo = c.ValueKind == JsonValueKind.Object ? Texto(c, "codigo") : null;
                if (codigo is null || !c.TryGetProperty("cuando", out var cuando)) { continue; }
                if ((EsDefault(cuando) || Cumple(cuando, respuestas)) && !codigos.Contains(codigo, StringComparer.Ordinal)) { codigos.Add(codigo); }
            }
        }

        var faltantes = new List<string>();
        if (raiz.TryGetProperty("camposObligatorios", out var co) && co.ValueKind == JsonValueKind.Array)
        {
            foreach (var campo in co.EnumerateArray())
            {
                if (campo.ValueKind == JsonValueKind.String && campo.GetString() is { Length: > 0 } nombre && !Presente(respuestas, nombre))
                {
                    faltantes.Add(nombre);
                }
            }
        }

        return new TriajeEvaluacion(nivelFinal, disparadas, tiempo, reevaluacion, circuito, codigos, faltantes);
    }

    /// <summary>Errores de esquema de la definicion (para la pantalla de configuracion). Vacio = valida.</summary>
    public static IReadOnlyList<string> ValidarDefinicion(string definicionJson)
    {
        var e = new List<string>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(definicionJson) ? "" : definicionJson); }
        catch (JsonException) { return ["La definicion no es un JSON valido."]; }
        using (doc)
        {
            var raiz = doc.RootElement;
            if (raiz.ValueKind != JsonValueKind.Object) { return ["La definicion debe ser un objeto JSON."]; }

            var nivelesDefinidos = new HashSet<int>();
            if (!raiz.TryGetProperty("niveles", out var niveles) || niveles.ValueKind != JsonValueKind.Array || niveles.GetArrayLength() == 0)
            {
                e.Add("Falta la lista \"niveles\" (al menos un nivel).");
            }
            else
            {
                var i = 0;
                foreach (var n in niveles.EnumerateArray())
                {
                    i++;
                    if (n.ValueKind != JsonValueKind.Object || !n.TryGetProperty("nivel", out var nv) || !EsEntero(nv, out var v))
                    {
                        e.Add($"El nivel #{i} no tiene \"nivel\" entero.");
                        continue;
                    }
                    if (!nivelesDefinidos.Add(v)) { e.Add($"El nivel {v} esta repetido."); }
                    if (string.IsNullOrWhiteSpace(Texto(n, "nombre"))) { e.Add($"El nivel {v} no tiene \"nombre\"."); }
                    foreach (var prop in new[] { "tiempoObjetivoMin", "reevaluacionCadaMin" })
                    {
                        if (n.TryGetProperty(prop, out var p) && (!EsEntero(p, out var m) || m < 0))
                        {
                            e.Add($"El nivel {v}: \"{prop}\" debe ser un entero mayor o igual a 0.");
                        }
                    }
                }
            }

            if (!raiz.TryGetProperty("reglas", out var reglas) || reglas.ValueKind != JsonValueKind.Array || reglas.GetArrayLength() == 0)
            {
                e.Add("Falta la lista \"reglas\" (al menos una regla).");
            }
            else
            {
                var ids = new HashSet<string>(StringComparer.Ordinal);
                var hayDefault = false;
                var i = 0;
                foreach (var r in reglas.EnumerateArray())
                {
                    i++;
                    var id = r.ValueKind == JsonValueKind.Object ? Texto(r, "id") : null;
                    var nombre = string.IsNullOrWhiteSpace(id) ? $"#{i}" : id;
                    if (string.IsNullOrWhiteSpace(id)) { e.Add($"La regla #{i} no tiene \"id\"."); }
                    else if (!ids.Add(id)) { e.Add($"La regla {id} esta repetida."); }
                    if (r.ValueKind != JsonValueKind.Object) { continue; }
                    if (!r.TryGetProperty("nivel", out var nv) || !EsEntero(nv, out var nivel))
                    {
                        e.Add($"La regla {nombre} no tiene \"nivel\" entero.");
                    }
                    else if (nivelesDefinidos.Count > 0 && !nivelesDefinidos.Contains(nivel))
                    {
                        e.Add($"La regla {nombre} apunta al nivel {nivel}, que no esta en \"niveles\".");
                    }
                    if (!r.TryGetProperty("cuando", out var cuando)) { e.Add($"La regla {nombre} no tiene \"cuando\"."); continue; }
                    if (EsDefault(cuando)) { hayDefault = true; continue; }
                    ValidarCondicion(cuando, $"La regla {nombre}", e);
                }
                if (!hayDefault) { e.Add("Falta una regla con {\"default\": true} para cuando ninguna otra aplique."); }
            }

            if (raiz.TryGetProperty("modoResolucion", out var modo)
                && (modo.ValueKind != JsonValueKind.String || modo.GetString() != ModoNivelMasUrgente))
            {
                e.Add($"\"modoResolucion\" solo admite \"{ModoNivelMasUrgente}\".");
            }
            if (raiz.TryGetProperty("camposObligatorios", out var co)
                && (co.ValueKind != JsonValueKind.Array || co.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(c.GetString()))))
            {
                e.Add("\"camposObligatorios\" debe ser una lista de nombres de campo.");
            }
            if (raiz.TryGetProperty("codigosSugeridos", out var cs))
            {
                if (cs.ValueKind != JsonValueKind.Array) { e.Add("\"codigosSugeridos\" debe ser una lista."); }
                else
                {
                    var i = 0;
                    foreach (var c in cs.EnumerateArray())
                    {
                        i++;
                        var codigo = c.ValueKind == JsonValueKind.Object ? Texto(c, "codigo") : null;
                        if (string.IsNullOrWhiteSpace(codigo)) { e.Add($"El codigo sugerido #{i} no tiene \"codigo\"."); continue; }
                        if (!c.TryGetProperty("cuando", out var cuando)) { e.Add($"El codigo sugerido {codigo} no tiene \"cuando\"."); continue; }
                        if (!EsDefault(cuando)) { ValidarCondicion(cuando, $"El codigo sugerido {codigo}", e); }
                    }
                }
            }
        }
        return e;
    }

    private static void ValidarCondicion(JsonElement c, string donde, List<string> e)
    {
        if (c.ValueKind != JsonValueKind.Object) { e.Add($"{donde}: la condicion debe ser un objeto."); return; }
        if (c.TryGetProperty("all", out var all) || c.TryGetProperty("any", out all))
        {
            if (all.ValueKind != JsonValueKind.Array || all.GetArrayLength() == 0) { e.Add($"{donde}: \"all\"/\"any\" debe ser una lista no vacia."); return; }
            foreach (var h in all.EnumerateArray()) { ValidarCondicion(h, donde, e); }
            return;
        }
        if (c.TryGetProperty("default", out _)) { e.Add($"{donde}: \"default\" no puede ir dentro de all/any."); return; }
        if (string.IsNullOrWhiteSpace(Texto(c, "campo"))) { e.Add($"{donde}: falta \"campo\"."); }
        var op = Texto(c, "op");
        if (op is null || !Operadores.Contains(op)) { e.Add($"{donde}: operador \"{op}\" no soportado (== != < <= > >= in)."); }
        if (!c.TryGetProperty("valor", out var valor)) { e.Add($"{donde}: falta \"valor\"."); }
        else if (op == "in" && valor.ValueKind != JsonValueKind.Array) { e.Add($"{donde}: \"in\" necesita una lista en \"valor\"."); }
    }

    private static bool EsDefault(JsonElement c) =>
        c.ValueKind == JsonValueKind.Object && c.TryGetProperty("default", out var d) && d.ValueKind == JsonValueKind.True;

    private static bool Cumple(JsonElement c, JsonElement respuestas)
    {
        if (c.ValueKind != JsonValueKind.Object) { return false; }
        if (c.TryGetProperty("all", out var all) && all.ValueKind == JsonValueKind.Array)
        {
            return all.GetArrayLength() > 0 && all.EnumerateArray().All(h => Cumple(h, respuestas));
        }
        if (c.TryGetProperty("any", out var any) && any.ValueKind == JsonValueKind.Array)
        {
            return any.EnumerateArray().Any(h => Cumple(h, respuestas));
        }
        var campo = Texto(c, "campo");
        var op = Texto(c, "op");
        if (campo is null || op is null || !c.TryGetProperty("valor", out var valor)) { return false; }
        if (!respuestas.TryGetProperty(campo, out var dato) || Vacio(dato)) { return false; }

        return op switch
        {
            "==" => Iguales(dato, valor),
            "!=" => !Iguales(dato, valor),
            "<" => Comparar(dato, valor) is < 0,
            "<=" => Comparar(dato, valor) is <= 0,
            ">" => Comparar(dato, valor) is > 0,
            ">=" => Comparar(dato, valor) is >= 0,
            "in" => valor.ValueKind == JsonValueKind.Array && valor.EnumerateArray().Any(v => Iguales(dato, v)),
            _ => false,
        };
    }

    private static int MasUrgente(IEnumerable<int> niveles, bool ascendente) => ascendente ? niveles.Min() : niveles.Max();

    private static bool Presente(JsonElement respuestas, string campo) =>
        respuestas.TryGetProperty(campo, out var v) && !Vacio(v);

    private static bool Vacio(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => true,
        JsonValueKind.String => string.IsNullOrWhiteSpace(v.GetString()),
        JsonValueKind.Array => v.GetArrayLength() == 0,
        _ => false,
    };

    private static bool Iguales(JsonElement a, JsonElement b)
    {
        if (b.ValueKind is JsonValueKind.True or JsonValueKind.False || a.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return Booleano(a) is bool x && Booleano(b) is bool y && x == y;
        }
        if (Numero(a) is decimal na && Numero(b) is decimal nb) { return na == nb; }
        var sa = Cadena(a);
        var sb = Cadena(b);
        return sa is not null && sb is not null && string.Equals(sa, sb, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Solo numerica; null si alguno no es numero (la comparacion de orden es falsa).</summary>
    private static int? Comparar(JsonElement a, JsonElement b) =>
        Numero(a) is decimal na && Numero(b) is decimal nb ? na.CompareTo(nb) : null;

    private static decimal? Numero(JsonElement v)
    {
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) { return d; }
        if (v.ValueKind != JsonValueKind.String) { return null; }
        var s = v.GetString()?.Trim().Replace(',', '.');
        return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : null;
    }

    private static bool? Booleano(JsonElement v)
    {
        switch (v.ValueKind)
        {
            case JsonValueKind.True: return true;
            case JsonValueKind.False: return false;
            case JsonValueKind.Number: return v.TryGetDecimal(out var d) ? d switch { 1 => true, 0 => false, _ => null } : null;
            case JsonValueKind.String:
                return v.GetString()?.Trim().ToLowerInvariant() switch
                {
                    "true" or "si" or "s" or "1" or "yes" => true,
                    "false" or "no" or "n" or "0" => false,
                    _ => null,
                };
            default: return null;
        }
    }

    private static string? Cadena(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString()?.Trim(),
        JsonValueKind.Number => v.GetRawText(),
        _ => null,
    };

    private static string? Texto(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Entero(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var v) && EsEntero(v, out var n) ? n : 0;

    /// <summary>TryGetInt32 sin excepcion cuando el valor no es numerico.</summary>
    private static bool EsEntero(JsonElement v, out int n)
    {
        n = 0;
        return v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out n);
    }

    private static JsonDocument Parsear(string json, string que)
    {
        try { return JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json); }
        catch (JsonException ex) { throw new ArgumentException($"{que} no es un JSON valido.", ex); }
    }
}
