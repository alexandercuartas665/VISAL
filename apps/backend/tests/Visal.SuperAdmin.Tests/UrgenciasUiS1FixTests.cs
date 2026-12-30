using Visal.SuperAdmin.Components.Urgencias;

namespace Visal.SuperAdmin.Tests;

/// <summary>Capa 8 S1-fix (menores): precarga del motivo en la reevaluacion, contador del NN al tope y (commit 3) aviso de la entrega del cuerpo y recarga de alertas de la unidad.</summary>
public sealed class UrgenciasUiS1FixTests
{
    private const string Campo = "motivo_consulta";

    [Fact]
    public void Reevaluacion_precarga_el_motivo_del_triaje_vigente_y_si_no_el_de_la_llegada()
    {
        Assert.Equal("Dolor toracico", UrgenciasUi.MotivoParaTriaje("{\"motivo_consulta\":\"Dolor toracico\",\"fc\":\"110\"}", "Dolor", Campo));
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje("{\"fc\":\"110\"}", "Dolor", Campo));          // el vigente no lo trae
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje("{\"motivo_consulta\":\"  \"}", "Dolor", Campo));
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje("no es json", "Dolor", Campo));
        Assert.Equal("Dolor", UrgenciasUi.MotivoParaTriaje(null, "Dolor", Campo));                      // triaje inicial
        Assert.Null(UrgenciasUi.MotivoParaTriaje(null, " ", Campo));
    }

    [Fact]
    public void Contador_del_NN_cambia_de_color_y_avisa_al_tope()
    {
        var tope = new string('x', UrgenciasUi.NnDescripcionMax);
        Assert.Equal("text-muted", UrgenciasUi.ClaseContadorNn("abc"));
        Assert.Equal("text-muted", UrgenciasUi.ClaseContadorNn(null));
        Assert.Contains("text-warning", UrgenciasUi.ClaseContadorNn(tope));
        Assert.StartsWith("3 / 76 - Maximo", UrgenciasUi.ContadorNn("abc"));
        Assert.StartsWith("76 / 76 - Se alcanzo el maximo.", UrgenciasUi.ContadorNn(tope));
    }

    [Fact]
    public void Entrega_del_cuerpo_solo_menciona_la_limpieza_si_habia_box()   // O-S1F-2
    {
        Assert.Equal("Entrega del cuerpo registrada: el box BOX-02 paso a limpieza.", UrgenciasUi.MensajeEntregaCuerpo("BOX-02"));
        Assert.Equal("Entrega del cuerpo registrada.", UrgenciasUi.MensajeEntregaCuerpo(null));
        Assert.Equal("Entrega del cuerpo registrada.", UrgenciasUi.MensajeEntregaCuerpo("  "));
        Assert.DoesNotContain("limpieza", UrgenciasUi.MensajeEntregaCuerpo(null));
    }

    [Fact]
    public void Saturacion_recarga_las_alertas_tras_un_acuse_en_la_banda_sin_releer_el_historial()   // O-S1F-1
    {
        var unidad = Guid.NewGuid();
        var nivel = Guid.NewGuid();
        // Primera carga: todo.
        Assert.Equal((true, true), UrgenciasUi.RecargaSaturacion(default, (unidad, null), 0, 0));
        // Refresco del tablero sin cambios: nada (no consulta en cada ciclo del temporizador).
        Assert.Equal((false, false), UrgenciasUi.RecargaSaturacion((unidad, null), (unidad, null), 0, 0));
        // Acuse desde la banda: solo las alertas de la unidad.
        Assert.Equal((false, true), UrgenciasUi.RecargaSaturacion((unidad, null), (unidad, null), 0, 1));
        // Nuevo nivel vigente o cambio de unidad: historial y alertas (comportamiento previo).
        Assert.Equal((true, true), UrgenciasUi.RecargaSaturacion((unidad, null), (unidad, nivel), 1, 1));
        Assert.Equal((true, true), UrgenciasUi.RecargaSaturacion((unidad, nivel), (Guid.NewGuid(), nivel), 1, 1));
    }

    [Fact]
    public void Motivo_de_consulta_reservado_no_muestra_el_texto()   // IMP-159
    {
        Assert.Equal("Reservado", UrgenciasUi.TextoReservable(null, true));
        Assert.Equal("Reservado", UrgenciasUi.TextoReservable("Texto que revela el caso", true));
        Assert.Equal("Dolor", UrgenciasUi.TextoReservable(" Dolor ", false));
        Assert.Equal("-", UrgenciasUi.TextoReservable(null, false));
    }
}
