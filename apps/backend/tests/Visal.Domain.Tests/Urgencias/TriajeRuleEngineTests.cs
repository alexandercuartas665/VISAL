using Visal.Domain.Urgencias;

namespace Visal.Domain.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 1 (doc 5): motor de reglas de triaje. Cada operador, all/any, default, nivel mas urgente en ambos
/// ordenes, campos faltantes, tipos tolerantes, definicion invalida y codigos sugeridos. La definicion es la del
/// ejemplo del doc 3 seccion 2.1 (datos de prueba; nada clinico vive en C#).
/// </summary>
public sealed class TriajeRuleEngineTests
{
    private const string Def = """
    {
      "niveles": [
        { "nivel": 1, "nombre": "Reanimacion", "color": "#dc2626", "tiempoObjetivoMin": 0,  "reevaluacionCadaMin": 0,  "circuito": "Reanimacion" },
        { "nivel": 2, "nombre": "Emergencia",  "color": "#ea580c", "tiempoObjetivoMin": 15, "reevaluacionCadaMin": 15, "circuito": "Reanimacion" },
        { "nivel": 3, "nombre": "Urgencia",    "color": "#ca8a04", "tiempoObjetivoMin": 30, "reevaluacionCadaMin": 30, "circuito": "Consulta" },
        { "nivel": 4, "nombre": "Menos urgente","color": "#16a34a", "tiempoObjetivoMin": 60, "reevaluacionCadaMin": 60, "circuito": "Rapido" },
        { "nivel": 5, "nombre": "No urgente",  "color": "#2563eb", "tiempoObjetivoMin": 120,"reevaluacionCadaMin": 120,"circuito": "Rapido" }
      ],
      "reglas": [
        { "id": "R01", "nivel": 1, "cuando": { "campo": "glasgow", "op": "<=", "valor": 8 }, "etiqueta": "Glasgow <= 8" },
        { "id": "R02", "nivel": 1, "cuando": { "campo": "paro_cardiorrespiratorio", "op": "==", "valor": true }, "etiqueta": "PCR" },
        { "id": "R10", "nivel": 2, "cuando": { "campo": "spo2", "op": "<", "valor": 90 }, "etiqueta": "SpO2 < 90%" },
        { "id": "R11", "nivel": 2, "cuando": { "all": [ { "campo": "fc", "op": ">", "valor": 130 }, { "campo": "pas", "op": "<", "valor": 90 } ] }, "etiqueta": "Shock" },
        { "id": "R20", "nivel": 3, "cuando": { "campo": "dolor_eva", "op": ">=", "valor": 7 }, "etiqueta": "Dolor severo" },
        { "id": "R90", "nivel": 5, "cuando": { "default": true }, "etiqueta": "Sin discriminador" }
      ],
      "modoResolucion": "nivelMasUrgente",
      "camposObligatorios": ["motivo_consulta", "fc", "fr", "pas", "pad", "spo2", "temp", "dolor_eva", "glasgow"],
      "codigosSugeridos": [
        { "codigo": "Sepsis", "cuando": { "all": [ { "campo": "qsofa", "op": ">=", "valor": 2 }, { "campo": "sospecha_infeccion", "op": "==", "valor": true } ] } },
        { "codigo": "Ictus",  "cuando": { "all": [ { "campo": "deficit_neurologico", "op": "==", "valor": true }, { "campo": "horas_inicio_sintomas", "op": "<", "valor": 4.5 } ] } }
      ]
    }
    """;

    private const string Completas = """
    { "motivo_consulta": "dolor", "fc": 80, "fr": 16, "pas": 120, "pad": 80, "spo2": 98, "temp": 36.5, "dolor_eva": 2, "glasgow": 15 }
    """;

    /// <summary>Definicion minima de una regla (para probar operadores sueltos).</summary>
    private static string Una(string cuando, int nivel = 2) => $$"""
    { "niveles": [ { "nivel": 2, "nombre": "A", "tiempoObjetivoMin": 15, "reevaluacionCadaMin": 10, "circuito": "X" },
                   { "nivel": 9, "nombre": "B", "tiempoObjetivoMin": 99, "reevaluacionCadaMin": 0 } ],
      "reglas": [ { "id": "R", "nivel": {{nivel}}, "cuando": {{cuando}}, "etiqueta": "regla" },
                  { "id": "D", "nivel": 9, "cuando": { "default": true }, "etiqueta": "defecto" } ] }
    """;

    private static int Nivel(string cuando, string respuestas) => TriajeRuleEngine.Evaluar(Una(cuando), respuestas).Nivel;

    [Fact]
    public void Sin_discriminador_aplica_el_default_con_sus_parametros()
    {
        var r = TriajeRuleEngine.Evaluar(Def, Completas);
        Assert.Equal(5, r.Nivel);
        Assert.Equal("R90", Assert.Single(r.Reglas).Id);
        Assert.Equal(120, r.TiempoObjetivoMin);
        Assert.Equal(120, r.ReevaluacionCadaMin);
        Assert.Equal("Rapido", r.Circuito);
        Assert.Empty(r.CamposFaltantes);
        Assert.Empty(r.CodigosSugeridos);
    }

    [Fact]
    public void Gana_el_nivel_mas_urgente_y_se_reportan_todas_las_reglas_aplicadas()
    {
        var r = TriajeRuleEngine.Evaluar(Def, """{ "glasgow": 7, "spo2": 85, "dolor_eva": 9 }""");
        Assert.Equal(1, r.Nivel);
        Assert.Equal(new[] { "R01", "R10", "R20" }, r.Reglas.Select(x => x.Id));
        Assert.Equal("Reanimacion", r.Circuito);
        Assert.Equal(0, r.TiempoObjetivoMin);
    }

    [Fact]
    public void Con_orden_descendente_gana_el_numero_mayor()
    {
        var r = TriajeRuleEngine.Evaluar(Def, """{ "glasgow": 7, "dolor_eva": 9 }""", ordenNivelesAscendente: false);
        Assert.Equal(3, r.Nivel);
        Assert.Equal(30, r.TiempoObjetivoMin);
    }

    [Fact]
    public void El_default_no_compite_cuando_otra_regla_aplica_en_ningun_orden()
    {
        Assert.Equal(3, TriajeRuleEngine.Evaluar(Def, """{ "dolor_eva": 8 }""", true).Nivel);
        Assert.Equal(3, TriajeRuleEngine.Evaluar(Def, """{ "dolor_eva": 8 }""", false).Nivel);
    }

    [Fact]
    public void All_exige_todas_las_condiciones()
    {
        Assert.Equal(2, TriajeRuleEngine.Evaluar(Def, """{ "fc": 140, "pas": 80 }""").Nivel);
        Assert.Equal(5, TriajeRuleEngine.Evaluar(Def, """{ "fc": 140, "pas": 100 }""").Nivel);
    }

    [Fact]
    public void Any_basta_con_una()
    {
        const string c = """{ "any": [ { "campo": "a", "op": "==", "valor": 1 }, { "campo": "b", "op": "==", "valor": 1 } ] }""";
        Assert.Equal(2, Nivel(c, """{ "a": 0, "b": 1 }"""));
        Assert.Equal(9, Nivel(c, """{ "a": 0, "b": 0 }"""));
    }

    [Fact]
    public void All_y_any_anidados()
    {
        const string c = """{ "all": [ { "campo": "x", "op": ">", "valor": 1 }, { "any": [ { "campo": "y", "op": "==", "valor": "s" }, { "campo": "z", "op": "==", "valor": true } ] } ] }""";
        Assert.Equal(2, Nivel(c, """{ "x": 2, "z": true }"""));
        Assert.Equal(9, Nivel(c, """{ "x": 2, "y": "n", "z": false }"""));
    }

    [Theory]
    [InlineData("==", 5, 5, true)]
    [InlineData("==", 5, 6, false)]
    [InlineData("!=", 5, 6, true)]
    [InlineData("!=", 5, 5, false)]
    [InlineData("<", 4, 5, true)]
    [InlineData("<", 5, 5, false)]
    [InlineData("<=", 5, 5, true)]
    [InlineData("<=", 6, 5, false)]
    [InlineData(">", 6, 5, true)]
    [InlineData(">", 5, 5, false)]
    [InlineData(">=", 5, 5, true)]
    [InlineData(">=", 4, 5, false)]
    public void Cada_operador_numerico(string op, int dato, int valor, bool aplica)
    {
        var c = $$"""{ "campo": "v", "op": "{{op}}", "valor": {{valor}} }""";
        Assert.Equal(aplica ? 2 : 9, Nivel(c, $$"""{ "v": {{dato}} }"""));
    }

    [Fact]
    public void In_con_texto_y_numeros()
    {
        const string c = """{ "campo": "tipo", "op": "in", "valor": ["trauma", "quemadura", 3] }""";
        Assert.Equal(2, Nivel(c, """{ "tipo": "Trauma" }"""));
        Assert.Equal(2, Nivel(c, """{ "tipo": "3" }"""));
        Assert.Equal(9, Nivel(c, """{ "tipo": "fiebre" }"""));
    }

    [Theory]
    [InlineData("\"120\"")]
    [InlineData("120")]
    [InlineData("120.0")]
    [InlineData("\" 120,0 \"")]
    public void Numeros_tolerantes(string dato)
    {
        Assert.Equal(2, Nivel("""{ "campo": "fc", "op": "==", "valor": 120 }""", $$"""{ "fc": {{dato}} }"""));
        Assert.Equal(2, Nivel("""{ "campo": "fc", "op": ">", "valor": "119.5" }""", $$"""{ "fc": {{dato}} }"""));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("\"true\"", true)]
    [InlineData("\"si\"", true)]
    [InlineData("\"SI\"", true)]
    [InlineData("\"1\"", true)]
    [InlineData("1", true)]
    [InlineData("false", false)]
    [InlineData("\"no\"", false)]
    [InlineData("0", false)]
    public void Booleanos_tolerantes(string dato, bool esVerdadero)
    {
        Assert.Equal(esVerdadero ? 2 : 9, Nivel("""{ "campo": "pcr", "op": "==", "valor": true }""", $$"""{ "pcr": {{dato}} }"""));
    }

    [Fact]
    public void Texto_se_compara_sin_mayusculas_y_sin_espacios()
    {
        Assert.Equal(2, Nivel("""{ "campo": "sexo", "op": "==", "valor": "F" }""", """{ "sexo": " f " }"""));
    }

    [Fact]
    public void Campo_ausente_nulo_o_vacio_hace_falsa_la_comparacion_incluso_distinto()
    {
        Assert.Equal(9, Nivel("""{ "campo": "x", "op": "!=", "valor": 1 }""", "{}"));
        Assert.Equal(9, Nivel("""{ "campo": "x", "op": "<", "valor": 1 }""", """{ "x": null }"""));
        Assert.Equal(9, Nivel("""{ "campo": "x", "op": "<", "valor": 1 }""", """{ "x": "" }"""));
    }

    [Fact]
    public void Texto_no_numerico_no_cumple_comparaciones_de_orden()
    {
        Assert.Equal(9, Nivel("""{ "campo": "x", "op": ">", "valor": 1 }""", """{ "x": "alto" }"""));
    }

    [Fact]
    public void Campos_obligatorios_faltantes_se_reportan()
    {
        var r = TriajeRuleEngine.Evaluar(Def, """{ "motivo_consulta": "  ", "fc": 80, "spo2": null }""");
        Assert.Equal(new[] { "motivo_consulta", "fr", "pas", "pad", "spo2", "temp", "dolor_eva", "glasgow" }, r.CamposFaltantes);
    }

    [Fact]
    public void Codigos_sugeridos_cuando_cumplen()
    {
        var r = TriajeRuleEngine.Evaluar(Def, """{ "qsofa": 2, "sospecha_infeccion": "si", "deficit_neurologico": true, "horas_inicio_sintomas": 5 }""");
        Assert.Equal(new[] { "Sepsis" }, r.CodigosSugeridos);
        var r2 = TriajeRuleEngine.Evaluar(Def, """{ "deficit_neurologico": true, "horas_inicio_sintomas": "3,5" }""");
        Assert.Equal(new[] { "Ictus" }, r2.CodigosSugeridos);
    }

    [Fact]
    public void Sin_default_y_sin_reglas_aplicadas_devuelve_nivel_cero()
    {
        const string d = """{ "niveles": [ { "nivel": 1, "nombre": "A" } ], "reglas": [ { "id": "R", "nivel": 1, "cuando": { "campo": "x", "op": "==", "valor": 1 } } ] }""";
        var r = TriajeRuleEngine.Evaluar(d, "{}");
        Assert.Equal(0, r.Nivel);
        Assert.Empty(r.Reglas);
        Assert.Null(r.Circuito);
    }

    [Fact]
    public void Json_invalido_lanza_argument_exception()
    {
        Assert.Throws<ArgumentException>(() => TriajeRuleEngine.Evaluar("{ no es json", "{}"));
        Assert.Throws<ArgumentException>(() => TriajeRuleEngine.Evaluar(Def, "[1,2]"));
    }

    [Fact]
    public void Definicion_del_doc_es_valida()
    {
        Assert.Empty(TriajeRuleEngine.ValidarDefinicion(Def));
    }

    [Fact]
    public void ValidarDefinicion_detecta_errores_de_esquema()
    {
        const string mala = """
        { "niveles": [ { "nivel": 1, "nombre": "A", "tiempoObjetivoMin": -1 }, { "nivel": 1 } ],
          "reglas": [ { "id": "R1", "nivel": 7, "cuando": { "campo": "x", "op": "~", "valor": 1 } },
                      { "id": "R1", "nivel": 1, "cuando": { "campo": "x", "op": "in", "valor": 3 } },
                      { "nivel": 1, "cuando": { "all": [] } } ],
          "modoResolucion": "promedio",
          "camposObligatorios": [ 1 ],
          "codigosSugeridos": [ { "cuando": { "default": true } } ] }
        """;
        var e = TriajeRuleEngine.ValidarDefinicion(mala);
        Assert.Contains(e, x => x.Contains("tiempoObjetivoMin"));
        Assert.Contains(e, x => x.Contains("El nivel 1 esta repetido"));
        Assert.Contains(e, x => x.Contains("El nivel 1 no tiene \"nombre\""));
        Assert.Contains(e, x => x.Contains("apunta al nivel 7"));
        Assert.Contains(e, x => x.Contains("operador \"~\""));
        Assert.Contains(e, x => x.Contains("La regla R1 esta repetida"));
        Assert.Contains(e, x => x.Contains("\"in\" necesita una lista"));
        Assert.Contains(e, x => x.Contains("La regla #3 no tiene \"id\""));
        Assert.Contains(e, x => x.Contains("lista no vacia"));
        Assert.Contains(e, x => x.Contains("default\": true}"));
        Assert.Contains(e, x => x.Contains("modoResolucion"));
        Assert.Contains(e, x => x.Contains("camposObligatorios"));
        Assert.Contains(e, x => x.Contains("codigo sugerido #1"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ roto")]
    [InlineData("[]")]
    [InlineData("{}")]
    public void ValidarDefinicion_rechaza_vacias_o_no_objeto(string def)
    {
        Assert.NotEmpty(TriajeRuleEngine.ValidarDefinicion(def));
    }

    [Fact]
    public void Nivel_como_texto_no_rompe_el_motor()
    {
        const string d = """{ "niveles": [ { "nivel": "1", "nombre": "A" } ], "reglas": [ { "id": "R", "nivel": "1", "cuando": { "default": true } } ] }""";
        Assert.Equal(0, TriajeRuleEngine.Evaluar(d, "{}").Nivel);
        Assert.Contains(TriajeRuleEngine.ValidarDefinicion(d), x => x.Contains("entero"));
    }
}
