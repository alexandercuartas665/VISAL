using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 ola 5: estados de la limpieza, lista por tipo, p75 y turnos del conteo fisico.</summary>
public sealed class TareaLimpiezaReglasTests
{
    [Theory]
    [InlineData(TareaLimpiezaEstado.Pendiente, TareaLimpiezaEstado.EnCurso, true)]
    [InlineData(TareaLimpiezaEstado.Pendiente, TareaLimpiezaEstado.Terminada, true)]
    [InlineData(TareaLimpiezaEstado.EnCurso, TareaLimpiezaEstado.Terminada, true)]
    [InlineData(TareaLimpiezaEstado.EnCurso, TareaLimpiezaEstado.Cancelada, true)]
    [InlineData(TareaLimpiezaEstado.Terminada, TareaLimpiezaEstado.Verificada, true)]
    [InlineData(TareaLimpiezaEstado.EnCurso, TareaLimpiezaEstado.Pendiente, false)]
    [InlineData(TareaLimpiezaEstado.Terminada, TareaLimpiezaEstado.Cancelada, false)]
    [InlineData(TareaLimpiezaEstado.Pendiente, TareaLimpiezaEstado.Verificada, false)]
    [InlineData(TareaLimpiezaEstado.Verificada, TareaLimpiezaEstado.Terminada, false)]
    [InlineData(TareaLimpiezaEstado.Cancelada, TareaLimpiezaEstado.EnCurso, false)]
    public void Transiciones(TareaLimpiezaEstado actual, TareaLimpiezaEstado nuevo, bool valida) =>
        Assert.Equal(valida, TareaLimpiezaReglas.Validar(actual, nuevo) is null);

    [Fact]
    public void Abiertas_son_pendiente_y_en_curso() =>
        Assert.Equal([TareaLimpiezaEstado.Pendiente, TareaLimpiezaEstado.EnCurso], Enum.GetValues<TareaLimpiezaEstado>().Where(TareaLimpiezaReglas.EstaAbierta));

    [Theory]
    [InlineData(null, false, TareaLimpiezaTipo.Rutinaria)]
    [InlineData(LocationAislamiento.Contacto, false, TareaLimpiezaTipo.TerminalAislamiento)]
    [InlineData(null, true, TareaLimpiezaTipo.TerminalAislamiento)]
    public void Tipo_segun_el_ultimo_paciente(LocationAislamiento? aislamiento, bool vecina, TareaLimpiezaTipo esperado) =>
        Assert.Equal(esperado, TareaLimpiezaReglas.TipoPara(aislamiento, vecina));

    [Fact]
    public void La_terminal_sirve_para_aislamiento_si_esta_no_tiene_lista_y_faltan_solo_las_obligatorias()
    {
        var terminal = new List<ChecklistItem> { new("a", "Paredes", true), new("b", "Cortinas", false) };
        var listas = new Dictionary<TareaLimpiezaTipo, List<ChecklistItem>> { [TareaLimpiezaTipo.Terminal] = terminal };

        Assert.Same(terminal, TareaLimpiezaReglas.ListaPara(listas, TareaLimpiezaTipo.TerminalAislamiento));
        Assert.Empty(TareaLimpiezaReglas.ListaPara(listas, TareaLimpiezaTipo.Rutinaria));
        Assert.Equal(["Paredes"], TareaLimpiezaReglas.Faltantes(terminal, ["b"]));
        Assert.Empty(TareaLimpiezaReglas.Faltantes(terminal, ["a"]));
    }

    [Fact]
    public void P75_ignora_negativos_y_sin_datos_es_null()
    {
        Assert.Null(TareaLimpiezaReglas.P75([]));
        Assert.Equal(30, TareaLimpiezaReglas.P75([10, 20, 30, 40]));
        Assert.Equal(15, TareaLimpiezaReglas.P75([15, -3]));
    }

    [Fact]
    public void Turnos_ordenados_e_inicio_en_hora_de_bogota()
    {
        var turnos = HospitalizacionHora.Turnos("""[{"nombre":"Noche","inicio":"19:00"},{"nombre":"Manana","inicio":"07:00"}]""");

        Assert.Equal(["Manana", "Noche"], turnos.Select(t => t.Nombre));
        Assert.Empty(HospitalizacionHora.Turnos("no es json"));
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero), HospitalizacionHora.InicioTurno(new DateOnly(2026, 12, 5), new TimeOnly(7, 0)));
    }
}
