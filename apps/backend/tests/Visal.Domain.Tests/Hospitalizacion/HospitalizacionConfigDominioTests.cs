using System.Text.Json.Nodes;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 Ola 2: listas de egreso y limpieza, umbrales, formatos aprobados, plazos y hora de la sede.</summary>
public class HospitalizacionConfigDominioTests
{
    [Theory]
    [InlineData("""[{"clave":"epicrisis","etiqueta":"Epicrisis","obligatorio":true,"automatico":"EpicrisisDocumentoId"}]""", true)]
    [InlineData("""[{"clave":"a","etiqueta":"A","obligatorio":true},{"clave":"a","etiqueta":"B","obligatorio":false}]""", false)]
    [InlineData("""[{"clave":"Con espacio","etiqueta":"A","obligatorio":true}]""", false)]
    [InlineData("""[{"clave":"a","etiqueta":" ","obligatorio":true}]""", false)]
    [InlineData("""[{"clave":"a","etiqueta":"A","obligatorio":true,"automatico":"Inventado"}]""", false)]
    [InlineData("[]", false)]
    [InlineData("[null]", false)]
    [InlineData("{}", false)]
    [InlineData("no es json", false)]
    [InlineData(null, false)]
    public void Lista_de_egreso(string? json, bool valida) => Assert.Equal(valida, ChecklistItems.ValidarEgreso(json).Count == 0);

    [Theory]
    [InlineData(null, true)]
    [InlineData("""{"Terminal":[{"clave":"ropa","etiqueta":"Ropa","obligatorio":true}]}""", true)]
    [InlineData("""{"Otra":[]}""", false)]
    [InlineData("""{"Terminal":[{"clave":"ropa","etiqueta":"Ropa","obligatorio":true,"automatico":"DispositivosRetirados"}]}""", false)]
    [InlineData("[]", false)]
    public void Listas_de_limpieza(string? json, bool valida) =>
        Assert.Equal(valida, HospitalizacionPolicyValidator.Validar(new HospitalizacionPolicy { LimpiezaChecklistJson = json }, true, true).Count == 0);

    [Fact]
    public void Las_listas_de_limpieza_van_y_vuelven()
    {
        var mapa = new Dictionary<TareaLimpiezaTipo, List<ChecklistItem>> { [TareaLimpiezaTipo.Terminal] = [new("ropa", "Ropa", true)], [TareaLimpiezaTipo.Rutinaria] = [] };
        var leido = ChecklistItems.LeerLimpieza(ChecklistItems.EscribirLimpieza(mapa))!;
        Assert.Equal(new ChecklistItem("ropa", "Ropa", true), Assert.Single(Assert.Single(leido).Value));
        Assert.Null(ChecklistItems.EscribirLimpieza(new Dictionary<TareaLimpiezaTipo, List<ChecklistItem>>()));
    }

    [Fact]
    public void Los_cuatro_plazos_de_la_decision_5_son_positivos()
    {
        var p = new HospitalizacionPolicy();
        Assert.Equal((24, 4, 6, 60), (p.CaidaRecienteHoras, p.ReservaCohorteHoras, p.FallecimientoTardioHoras, p.TrasladoSinRecibirMin));
        Assert.Equal(4, HospitalizacionPolicyValidator.Validar(new HospitalizacionPolicy
            { CaidaRecienteHoras = 0, ReservaCohorteHoras = 0, FallecimientoTardioHoras = 0, TrasladoSinRecibirMin = 0 }, true, true).Count);
    }

    [Fact]
    public void Umbrales_numero_y_rango_van_y_vuelven_y_conservan_lo_desconocido()
    {
        const string json = """{"ocupacionP75Pct":{"objetivoMin":75,"objetivoMax":90,"alertaMax":95},"otro":{"objetivo":1,"alerta":2}}""";
        Assert.Equal("75 - 90", HospitalizacionKpis.Texto(json, "ocupacionP75Pct", "objetivo"));
        Assert.Equal("95", HospitalizacionKpis.Texto(json, "ocupacionP75Pct", "alerta"));
        Assert.Equal("", HospitalizacionKpis.Texto(json, "limpiezaP75Min", "objetivo"));

        var (igual, _) = HospitalizacionKpis.Aplicar(json, [("ocupacionP75Pct", "75 - 90", "95"), ("limpiezaP75Min", "", "")]);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(json), JsonNode.Parse(igual)));

        var (nuevo, error) = HospitalizacionKpis.Aplicar(json, [("limpiezaP75Min", "60", "90,5 - 120"), ("ocupacionP75Pct", "", "")]);
        Assert.Null(error);
        Assert.Equal("90.5 - 120", HospitalizacionKpis.Texto(nuevo, "limpiezaP75Min", "alerta"));
        Assert.Equal("", HospitalizacionKpis.Texto(nuevo, "ocupacionP75Pct", "alerta"));
        Assert.Equal("1", HospitalizacionKpis.Texto(nuevo, "otro", "objetivo"));
        Assert.Empty(HospitalizacionPolicyValidator.ValidarKpiUmbrales(nuevo));
    }

    [Theory]
    [InlineData("60", "")]
    [InlineData("sesenta", "90")]
    [InlineData("90 - 60", "100")]
    [InlineData("1 - 2 - 3", "4")]
    [InlineData("-5", "4")]
    public void Umbral_que_no_se_entiende_nombra_el_indicador(string objetivo, string alerta) =>
        Assert.Contains("Limpieza (p75)", HospitalizacionKpis.Aplicar("{}", [("limpiezaP75Min", objetivo, alerta)]).Error);

    [Fact]
    public void La_aprobacion_de_un_formato_vale_solo_para_el_contenido_aprobado()
    {
        var form = new FormDefinition { Codigo = "EPI", Nombre = "Epicrisis", Tipo = "epicrisis", Version = "1", SchemaJson = "{\"children\":[]}" };
        var a = new FormatoAprobado(form.Id, form.Codigo, form.Version, "H1", Guid.NewGuid(), DateTimeOffset.UnixEpoch, null);
        var leida = HospitalizacionFormatos.Leer(HospitalizacionFormatos.Escribir(new Dictionary<string, FormatoAprobado> { ["EPICRISIS"] = a }))["EPICRISIS"];
        Assert.Equal(a, leida);
        Assert.True(HospitalizacionFormatos.Vigente(leida, "EPICRISIS", form, "H1"));
        Assert.False(HospitalizacionFormatos.Vigente(leida, "PLAN_CUIDADO", form, "H1"));
        Assert.False(HospitalizacionFormatos.Vigente(null, "EPICRISIS", form, "H1"));

        Assert.False(HospitalizacionFormatos.Vigente(leida, "EPICRISIS", form, "H2"));   // editado sin cambiar la version
        Assert.Empty(HospitalizacionFormatos.Leer("ilegible"));
    }

    [Theory]
    [InlineData(" epicrisis ", true)]
    [InlineData("PLAN_CUIDADO", true)]
    [InlineData("HISTORIA", false)]
    [InlineData(null, false)]
    public void Los_formatos_de_hospitalizacion_no_se_ofrecen_como_historia(string? tipo, bool esperado) =>
        Assert.Equal(esperado, HospitalizacionFormatos.EsDeHospitalizacion(tipo));

    [Theory]
    [InlineData("2026-12-17T12:00:00Z", "2026-12-17", "Manana")]   // 07:00 en Bogota
    [InlineData("2026-12-17T11:59:00Z", "2026-12-16", "Noche")]    // 06:59: sigue la noche de ayer
    [InlineData("2026-12-18T02:00:00Z", "2026-12-17", "Noche")]    // 21:00 del 17, ya es 18 en UTC
    [InlineData("2026-12-17T18:30:00Z", "2026-12-17", "Tarde")]
    public void El_turno_se_calcula_con_la_hora_de_bogota(string instante, string fecha, string turno) =>
        Assert.Equal((DateOnly.Parse(fecha), turno), HospitalizacionHora.TurnoEn(DateTimeOffset.Parse(instante), new HospitalizacionPolicy().TurnosJson));

    [Fact]
    public void Sin_turnos_validos_no_hay_turno() => Assert.Null(HospitalizacionHora.TurnoEn(DateTimeOffset.UnixEpoch, "[]"));

    [Fact]
    public void El_plan_de_cuidados_nace_en_borrador() => Assert.Equal(PlanCuidadoEstado.Borrador, new PlanCuidadoEnfermeria().Estado);

    [Theory]
    [InlineData(120, 240, 0)]
    [InlineData(240, 240, 1)]
    [InlineData(0, 240, 1)]
    public void La_reserva_se_libera_despues_de_avisar(int aviso, int libera, int errores) =>
        Assert.Equal(errores, HospitalizacionPolicyValidator.Validar(new HospitalizacionPolicy { ReservaAvisoMin = aviso, ReservaLiberaMin = libera }, true, true).Count);

    [Theory]
    [InlineData("{\"riesgo_caidas\":\"Si\"}", null, true, false)]
    [InlineData("{\"riesgo_caidas\":\"No\",\"riesgo_ulceras\":\"Alto\"}", null, false, true)]
    [InlineData("{\"caida\":true,\"riesgo_caidas\":\"No\"}", "{\"riesgoCaidas\":\"caida\"}", true, false)]
    [InlineData("{\"otra\":\"Si\"}", "{\"riesgoCaidas\":\"no_existe\"}", false, false)]
    public void Las_marcas_de_riesgo_salen_del_plan(string valores, string? mapa, bool caidas, bool ulceras) =>
        Assert.Equal((caidas, ulceras), MapaRiesgos.Leer(valores, mapa));

    [Theory]
    [InlineData(null, true)]
    [InlineData("{\"riesgoCaidas\":\"f1\"}", true)]
    [InlineData("{\"riesgoFuga\":\"f1\"}", false)]
    [InlineData("{\"riesgoCaidas\":5}", false)]
    [InlineData("[", false)]
    public void El_mapa_de_riesgos_se_valida(string? mapa, bool valido) => Assert.Equal(valido, MapaRiesgos.Error(mapa) is null);
}
