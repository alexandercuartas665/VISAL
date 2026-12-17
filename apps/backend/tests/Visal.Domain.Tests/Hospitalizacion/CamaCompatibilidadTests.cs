using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 doc 4 seccion 2: compatibilidad de cama (R4, R5, HOS-RF-03, HOS-RN-06) y puntaje.</summary>
public class CamaCompatibilidadTests
{
    private static CamaCandidata Cama(LocationEstado estado = LocationEstado.Disponible, LocationAislamiento? aislamiento = null,
        LocationSexoCohorte? cohorte = null, bool contingencia = false, bool monitor = false, string? ocupanteSexo = null,
        LocationAislamiento? ocupanteAislamiento = null, bool mismaUnidad = false, bool enHabitacion = true) =>
        new(Guid.NewGuid(), "C1", estado, aislamiento, cohorte, contingencia, monitor, ocupanteSexo, ocupanteAislamiento, mismaUnidad, enHabitacion);

    private static RequisitosCama Req(LocationAislamiento? aislamiento = null, string? sexo = "FEMENINO", bool monitoreo = false, bool contingencia = true) =>
        new(aislamiento, sexo, monitoreo, contingencia);

    private static CamaCandidata Ocupada(string? sexo = "FEMENINO", LocationAislamiento? aislamiento = null) =>
        Cama(aislamiento is null ? LocationEstado.Ocupada : LocationEstado.Aislamiento, ocupanteSexo: sexo, ocupanteAislamiento: aislamiento);

    [Theory]
    [InlineData(LocationEstado.Disponible, true)]
    [InlineData(LocationEstado.Reservada, false)]
    [InlineData(LocationEstado.Ocupada, false)]
    [InlineData(LocationEstado.Limpieza, false)]
    [InlineData(LocationEstado.Mantenimiento, false)]
    [InlineData(LocationEstado.Aislamiento, false)]
    [InlineData(LocationEstado.Bloqueada, false)]
    public void Solo_una_cama_disponible_es_compatible(LocationEstado estado, bool esperado)
    {
        var r = CamaCompatibilidad.Evaluar(Cama(estado), Req(), [Cama()]);
        Assert.Equal(esperado, r.Compatible);
        Assert.Equal(esperado ? 0 : 1, r.Motivos.Count);
    }

    [Fact]
    public void Aislamiento_con_cama_del_mismo_tipo_es_compatible() =>
        Assert.True(CamaCompatibilidad.Evaluar(Cama(aislamiento: LocationAislamiento.Contacto), Req(LocationAislamiento.Contacto), [Cama()]).Compatible);

    [Fact]
    public void Aislamiento_con_cama_de_otro_tipo_no_es_compatible() =>
        Assert.False(CamaCompatibilidad.Evaluar(Cama(aislamiento: LocationAislamiento.Gotas), Req(LocationAislamiento.Contacto), [Cama()]).Compatible);

    [Fact]
    public void Aislamiento_en_cama_sin_tipo_y_habitacion_compartida_no_es_compatible() =>
        Assert.False(CamaCompatibilidad.Evaluar(Cama(), Req(LocationAislamiento.Aereo), [Cama()]).Compatible);

    [Theory]
    [InlineData(null, null, false)]   // en Aislamiento sin tipo conocido: no se supone "sin aislamiento"
    [InlineData(null, LocationAislamiento.Contacto, true)]   // el tipo sale de la cama del vecino
    [InlineData(null, LocationAislamiento.Gotas, false)]
    public void Vecino_en_aislamiento_sin_tipo_de_ocupante(LocationAislamiento? ocupante, LocationAislamiento? cama, bool compatible)
    {
        var vecino = Cama(LocationEstado.Aislamiento, cama, ocupanteSexo: "FEMENINO", ocupanteAislamiento: ocupante);
        Assert.Equal(compatible, CamaCompatibilidad.Evaluar(Cama(aislamiento: LocationAislamiento.Contacto), Req(LocationAislamiento.Contacto), [vecino]).Compatible);
        Assert.False(CamaCompatibilidad.Evaluar(Cama(), Req(), [vecino]).Compatible);
    }

    [Fact]
    public void Aislamiento_en_habitacion_individual_es_compatible() =>
        Assert.True(CamaCompatibilidad.Evaluar(Cama(), Req(LocationAislamiento.Aereo), []).Compatible);

    [Fact]
    public void Una_camilla_de_pasillo_sin_hermanas_no_cuenta_como_individual() =>
        Assert.False(CamaCompatibilidad.Evaluar(Cama(contingencia: true), Req(LocationAislamiento.Contacto), []).Compatible);

    [Fact]
    public void Una_cama_de_sala_abierta_no_cuenta_como_individual() =>
        Assert.False(CamaCompatibilidad.Evaluar(Cama(enHabitacion: false), Req(LocationAislamiento.Contacto), []).Compatible);

    [Fact]
    public void Hermana_ocupada_con_el_mismo_aislamiento_es_compatible() =>
        Assert.True(CamaCompatibilidad.Evaluar(Cama(aislamiento: LocationAislamiento.Contacto), Req(LocationAislamiento.Contacto),
            [Ocupada(aislamiento: LocationAislamiento.Contacto)]).Compatible);

    [Fact]
    public void Hermana_ocupada_con_otro_aislamiento_no_es_compatible() =>
        Assert.False(CamaCompatibilidad.Evaluar(Cama(aislamiento: LocationAislamiento.Contacto), Req(LocationAislamiento.Contacto),
            [Ocupada(aislamiento: LocationAislamiento.Gotas)]).Compatible);

    [Fact]
    public void Paciente_sin_aislamiento_no_entra_donde_hay_un_aislado() =>
        Assert.False(CamaCompatibilidad.Evaluar(Cama(), Req(), [Ocupada(aislamiento: LocationAislamiento.Contacto)]).Compatible);

    [Fact]
    public void Paciente_aislado_no_entra_donde_hay_uno_sin_aislamiento() =>
        Assert.False(CamaCompatibilidad.Evaluar(Cama(aislamiento: LocationAislamiento.Contacto), Req(LocationAislamiento.Contacto), [Ocupada()]).Compatible);

    [Theory]
    [InlineData(LocationSexoCohorte.F, "FEMENINO", true)]
    [InlineData(LocationSexoCohorte.F, "MASCULINO", false)]
    [InlineData(LocationSexoCohorte.M, "MASCULINO", true)]
    [InlineData(LocationSexoCohorte.M, "FEMENINO", false)]
    [InlineData(null, "MASCULINO", true)]
    public void Cohorte_de_sexo(LocationSexoCohorte? cohorte, string sexo, bool esperado) =>
        Assert.Equal(esperado, CamaCompatibilidad.Evaluar(Cama(cohorte: cohorte), Req(sexo: sexo), [Cama()]).Compatible);

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    public void Monitoreo_exige_monitor(bool requiere, bool tiene, bool esperado) =>
        Assert.Equal(esperado, CamaCompatibilidad.Evaluar(Cama(monitor: tiene), Req(monitoreo: requiere), [Cama()]).Compatible);

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void Contingencia_solo_si_la_sede_la_permite(bool permitida, bool esperado) =>
        Assert.Equal(esperado, CamaCompatibilidad.Evaluar(Cama(contingencia: true), Req(contingencia: permitida), []).Compatible);

    [Fact]
    public void Devuelve_todos_los_motivos_juntos()
    {
        var r = CamaCompatibilidad.Evaluar(Cama(LocationEstado.Limpieza, cohorte: LocationSexoCohorte.M, contingencia: true),
            Req(LocationAislamiento.Contacto, monitoreo: true, contingencia: false), [Ocupada()]);
        Assert.False(r.Compatible);
        Assert.Equal(6, r.Motivos.Count);
    }

    [Fact]
    public void Puntaje_por_unidad_cohorte_individual_y_contingencia()
    {
        Assert.Equal(0, CamaCompatibilidad.Evaluar(Cama(), Req(), [Cama()]).Puntaje);
        Assert.Equal(10, CamaCompatibilidad.Evaluar(Cama(mismaUnidad: true), Req(), [Cama()]).Puntaje);
        Assert.Equal(5, CamaCompatibilidad.Evaluar(Cama(cohorte: LocationSexoCohorte.F), Req(), [Cama()]).Puntaje);
        Assert.Equal(3, CamaCompatibilidad.Evaluar(Cama(), Req(LocationAislamiento.Contacto), []).Puntaje);
        Assert.Equal(-20, CamaCompatibilidad.Evaluar(Cama(contingencia: true), Req(), []).Puntaje);
        Assert.Equal(15, CamaCompatibilidad.Evaluar(Cama(mismaUnidad: true, cohorte: LocationSexoCohorte.F), Req(), [Cama()]).Puntaje);
    }

    [Theory]
    [InlineData("FEMENINO", "FEMENINO", 5)]   // habitacion sin cohorte declarada, ocupada por el mismo sexo
    [InlineData("MASCULINO", "FEMENINO", 0)]
    [InlineData(null, "FEMENINO", 0)]
    [InlineData("FEMENINO", null, 0)]
    public void Puntaje_de_cohorte_por_los_ocupantes(string? ocupante, string? paciente, int esperado) =>
        Assert.Equal(esperado, CamaCompatibilidad.Evaluar(Cama(), Req(sexo: paciente), [Ocupada(ocupante)]).Puntaje);

    [Theory]
    [InlineData("{\"tieneMonitor\":true}", true)]
    [InlineData("{\"tieneMonitor\":false}", false)]
    [InlineData("{\"tieneMonitor\":\"si\"}", false)]
    [InlineData("{}", false)]
    [InlineData("[]", false)]
    [InlineData("no es json", false)]
    [InlineData(null, false)]
    public void Lee_el_monitor_de_los_atributos(string? json, bool esperado) =>
        Assert.Equal(esperado, CamaCompatibilidad.TieneMonitor(json));
}
