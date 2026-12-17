using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Domain.Tests.Episodios;

public class LocationTransicionValidatorTests
{
    [Theory]
    [InlineData(LocationEstado.Disponible, LocationEstado.Reservada)]
    [InlineData(LocationEstado.Disponible, LocationEstado.Ocupada)]
    [InlineData(LocationEstado.Reservada, LocationEstado.Ocupada)]
    [InlineData(LocationEstado.Reservada, LocationEstado.Disponible)]
    [InlineData(LocationEstado.Ocupada, LocationEstado.Limpieza)]
    [InlineData(LocationEstado.Ocupada, LocationEstado.Aislamiento)]
    [InlineData(LocationEstado.Aislamiento, LocationEstado.Limpieza)]
    [InlineData(LocationEstado.Limpieza, LocationEstado.Disponible)]
    public void Ocupable_transiciones_operativas_sin_permisos_especiales(LocationEstado desde, LocationEstado hacia)
    {
        Assert.Null(LocationTransicionValidator.Validar(LocationNivel.Cama, desde, hacia, false, false));
    }

    [Theory]
    [InlineData(LocationEstado.Disponible, LocationEstado.Bloqueada)]
    [InlineData(LocationEstado.Disponible, LocationEstado.Mantenimiento)]
    [InlineData(LocationEstado.Limpieza, LocationEstado.Mantenimiento)]
    [InlineData(LocationEstado.Bloqueada, LocationEstado.Disponible)]
    [InlineData(LocationEstado.Mantenimiento, LocationEstado.Disponible)]
    [InlineData(LocationEstado.Mantenimiento, LocationEstado.Bloqueada)]
    public void Bloqueo_exige_permiso(LocationEstado desde, LocationEstado hacia)
    {
        Assert.NotNull(LocationTransicionValidator.Validar(LocationNivel.Box, desde, hacia, false, false));
        Assert.Null(LocationTransicionValidator.Validar(LocationNivel.Box, desde, hacia, true, false));
    }

    [Theory]
    [InlineData(LocationEstado.Ocupada)]
    [InlineData(LocationEstado.Reservada)]
    [InlineData(LocationEstado.Aislamiento)]
    public void No_se_bloquea_con_paciente(LocationEstado desde)
    {
        Assert.NotNull(LocationTransicionValidator.Validar(LocationNivel.Cama, desde, LocationEstado.Bloqueada, true, true));
        Assert.NotNull(LocationTransicionValidator.Validar(LocationNivel.Cama, desde, LocationEstado.Mantenimiento, true, true));
    }

    [Fact]
    public void Saltar_limpieza_exige_permiso()
    {
        Assert.NotNull(LocationTransicionValidator.Validar(LocationNivel.Cama, LocationEstado.Ocupada, LocationEstado.Disponible, true, false));
        Assert.Null(LocationTransicionValidator.Validar(LocationNivel.Cama, LocationEstado.Ocupada, LocationEstado.Disponible, false, true));
    }

    [Theory]
    [InlineData(LocationEstado.Disponible, LocationEstado.Limpieza)]
    [InlineData(LocationEstado.Disponible, LocationEstado.Aislamiento)]
    [InlineData(LocationEstado.Limpieza, LocationEstado.Ocupada)]
    [InlineData(LocationEstado.Aislamiento, LocationEstado.Disponible)]
    [InlineData(LocationEstado.Bloqueada, LocationEstado.Ocupada)]
    [InlineData(LocationEstado.Reservada, LocationEstado.Limpieza)]
    [InlineData(LocationEstado.Ocupada, LocationEstado.Ocupada)]
    public void Ocupable_transiciones_invalidas(LocationEstado desde, LocationEstado hacia)
    {
        Assert.NotNull(LocationTransicionValidator.Validar(LocationNivel.Quirofano, desde, hacia, true, true));
    }

    // Capa 9 (decision 3): levantar el aislamiento y limpiar una cama bloqueada solo por operacion de sistema.
    [Theory]
    [InlineData(LocationEstado.Aislamiento, LocationEstado.Ocupada, true)]
    [InlineData(LocationEstado.Bloqueada, LocationEstado.Limpieza, true)]
    [InlineData(LocationEstado.Mantenimiento, LocationEstado.Limpieza, false)]
    [InlineData(LocationEstado.Aislamiento, LocationEstado.Disponible, false)]
    [InlineData(LocationEstado.Bloqueada, LocationEstado.Ocupada, false)]
    public void Transiciones_de_sistema(LocationEstado desde, LocationEstado hacia, bool validaPorSistema)
    {
        Assert.NotNull(LocationTransicionValidator.Validar(LocationNivel.Cama, desde, hacia, true, true));
        Assert.Equal(validaPorSistema, LocationTransicionValidator.Validar(LocationNivel.Cama, desde, hacia, true, true, operacionSistema: true) is null);
    }

    [Theory]
    [InlineData(LocationNivel.Unidad, LocationEstado.Disponible, LocationEstado.Bloqueada, true)]
    [InlineData(LocationNivel.Habitacion, LocationEstado.Bloqueada, LocationEstado.Disponible, true)]
    [InlineData(LocationNivel.Sede, LocationEstado.Disponible, LocationEstado.Mantenimiento, true)]
    [InlineData(LocationNivel.Habitacion, LocationEstado.Disponible, LocationEstado.Ocupada, false)]
    [InlineData(LocationNivel.Unidad, LocationEstado.Disponible, LocationEstado.Limpieza, false)]
    public void No_ocupables_solo_disponible_bloqueada_mantenimiento(LocationNivel nivel, LocationEstado desde, LocationEstado hacia, bool valido)
    {
        var msg = LocationTransicionValidator.Validar(nivel, desde, hacia, true, true);
        Assert.Equal(valido, msg is null);
    }

    [Theory]
    [InlineData(LocationNivel.Cama, true)]
    [InlineData(LocationNivel.Box, true)]
    [InlineData(LocationNivel.Quirofano, true)]
    [InlineData(LocationNivel.Consultorio, true)]
    [InlineData(LocationNivel.SalonProcedimiento, true)]
    [InlineData(LocationNivel.Habitacion, false)]
    [InlineData(LocationNivel.Unidad, false)]
    [InlineData(LocationNivel.Sede, false)]
    public void Ocupables(LocationNivel nivel, bool esperado)
    {
        Assert.Equal(esperado, LocationTransicionValidator.EsOcupable(nivel));
    }

    [Theory]
    [InlineData(null, LocationNivel.Sede, true)]
    [InlineData(null, LocationNivel.Unidad, false)]
    [InlineData(LocationNivel.Sede, LocationNivel.Unidad, true)]
    [InlineData(LocationNivel.Sede, LocationNivel.Cama, false)]
    [InlineData(LocationNivel.Unidad, LocationNivel.Habitacion, true)]
    [InlineData(LocationNivel.Unidad, LocationNivel.Box, true)]
    [InlineData(LocationNivel.Unidad, LocationNivel.Cama, true)]
    [InlineData(LocationNivel.Unidad, LocationNivel.Quirofano, true)]
    [InlineData(LocationNivel.Unidad, LocationNivel.Consultorio, true)]
    [InlineData(LocationNivel.Unidad, LocationNivel.SalonProcedimiento, true)]
    [InlineData(LocationNivel.Unidad, LocationNivel.Unidad, false)]
    [InlineData(LocationNivel.Habitacion, LocationNivel.Cama, true)]
    [InlineData(LocationNivel.Habitacion, LocationNivel.Box, false)]
    [InlineData(LocationNivel.Cama, LocationNivel.Cama, false)]
    [InlineData(LocationNivel.Box, LocationNivel.Cama, false)]
    public void Jerarquia(LocationNivel? padre, LocationNivel hijo, bool valido)
    {
        Assert.Equal(valido, LocationTransicionValidator.ValidarJerarquia(padre, hijo) is null);
    }
}
