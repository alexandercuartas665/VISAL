using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.SuperAdmin.Components.Hospitalizacion;
using Visal.SuperAdmin.Components.Shared;

namespace Visal.SuperAdmin.Tests;

/// <summary>Capa 9 Ola 3: reglas de pantalla del mapa de camas y de las ventanas de solicitud e ingreso.</summary>
public sealed class HospitalizacionUiTests
{
    private static LocationDto Cama(LocationEstado estado, bool activa = true) =>
        new(Guid.NewGuid(), null, LocationNivel.Cama, "Cama 1", "101-A", null, null, estado, null, null, null, false, 0, activa, null, null, null);

    [Theory]
    [InlineData(LocationEstado.Ocupada)]
    [InlineData(LocationEstado.Reservada)]
    [InlineData(LocationEstado.Aislamiento)]
    public void Una_cama_con_paciente_o_reserva_no_ofrece_cambiar_su_estado(LocationEstado estado) =>
        Assert.Empty(UbicacionAcciones.De(Cama(estado), puedeOperar: true, puedeBloquear: true, puedeSaltarLimpieza: true));

    [Fact]
    public void Las_acciones_dependen_del_permiso()
    {
        // Limpieza terminada exige ubicaciones.operar; bloquear exige ubicaciones.bloquear.
        Assert.Empty(UbicacionAcciones.De(Cama(LocationEstado.Limpieza), false, false, false));
        Assert.Equal((LocationEstado.Disponible, "Limpieza terminada"), Assert.Single(UbicacionAcciones.De(Cama(LocationEstado.Limpieza), true, false, false)));
        Assert.Empty(UbicacionAcciones.De(Cama(LocationEstado.Disponible), true, false, false));
        Assert.Equal([LocationEstado.Bloqueada, LocationEstado.Mantenimiento], UbicacionAcciones.De(Cama(LocationEstado.Disponible), true, true, false).Select(a => a.Hacia));
        Assert.Contains(UbicacionAcciones.De(Cama(LocationEstado.Bloqueada), true, true, false), a => a == (LocationEstado.Disponible, "Liberar"));
        Assert.Empty(UbicacionAcciones.De(Cama(LocationEstado.Disponible, activa: false), true, true, true));
    }

    [Fact]
    public void Solo_bloquear_y_mantenimiento_piden_motivo()
    {
        Assert.True(UbicacionAcciones.MotivoObligatorio(LocationEstado.Bloqueada));
        Assert.True(UbicacionAcciones.MotivoObligatorio(LocationEstado.Mantenimiento));
        Assert.False(UbicacionAcciones.MotivoObligatorio(LocationEstado.Disponible));
    }

    [Fact]
    public void El_origen_del_episodio_sin_solicitud_sale_de_su_padre()
    {
        Assert.Equal(SolicitudOrigen.Urgencias, HospitalizacionUi.OrigenDe(EpisodioTipo.Urgencias));
        Assert.Equal(SolicitudOrigen.Quirofano, HospitalizacionUi.OrigenDe(EpisodioTipo.Quirofano));
        Assert.Equal(SolicitudOrigen.Otro, HospitalizacionUi.OrigenDe(null));
        Assert.Equal(EpisodioTipo.Urgencias, HospitalizacionUi.EpisodioQueExige(SolicitudOrigen.Urgencias));
        Assert.Null(HospitalizacionUi.EpisodioQueExige(SolicitudOrigen.Programado));
    }

    [Fact]
    public void La_autorizacion_vence_al_final_del_dia_en_colombia()
    {
        var m = new DatosIngresoCampos.Modelo { Vence = new DateOnly(2026, 12, 20) };
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 4, 59, 0, TimeSpan.Zero), m.VenceEn!.Value.ToUniversalTime());
        Assert.Null(new DatosIngresoCampos.Modelo().VenceEn);
    }

    [Fact]
    public void Edad_y_sexo_de_un_NN_no_rompen_la_tarjeta()
    {
        Assert.Equal("", HospitalizacionUi.EdadSexo(null, null));
        Assert.Equal("54 a F", HospitalizacionUi.EdadSexo(54, "Femenino"));
    }
}
