using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>
/// Capa 9 Ola 1 (decisiones 3 y 4): ajustes OPCIONALES a la Fase 8.1. Hora real de un movimiento, transiciones de cama
/// que solo hace el sistema, cancelar dentro de la transaccion del llamador y cierre de una hospitalizacion antes de
/// recibir al paciente. Sin usarlos, el comportamiento es el de siempre (lo cubren los tests existentes, sin cambios).
/// </summary>
public class EpisodiosAjustesCapa9Tests
{
    private const string Nota = "Registro tardio por contingencia";
    private static readonly LocationOperacionContexto Sistema = new(false, false, "Hospitalizacion");
    private static DateTimeOffset Ahora => EpisodiosTestKit.Ahora;

    private static EpisodiosTestKit Kit() => new(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());

    private static Task<EpisodioDto> HospitalizarAsync(EpisodiosTestKit k, Guid paciente, Guid sede, Guid? cama, EpisodioEstado estado = EpisodioEstado.Arrived) =>
        k.Episodios.AbrirAsync(new AbrirEpisodioCmd(paciente, EpisodioTipo.Hospitalizacion, sede, estado, EpisodioPrioridad.Electivo,
            null, EpisodioTipoIngreso.Planeado, null, null, false, null, cama, null));

    private static async Task<List<EpisodioUbicacion>> UbicacionesAsync(EpisodiosTestKit k, Guid episodioId)
    {
        using var c = k.Nuevo();
        return await c.EpisodioUbicaciones.AsNoTracking().Where(u => u.EpisodioId == episodioId).OrderBy(u => u.Desde).ToListAsync();
    }

    private static async Task<bool> AuditadoAsync(EpisodiosTestKit k, string accion)
    {
        using var c = k.Nuevo();
        return await c.SuperAdminAuditLogs.AnyAsync(a => a.ActionName == accion);
    }

    [Fact]
    public async Task Mover_y_liberar_con_hora_real_la_usan_en_la_bitacora_y_la_auditan()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, a.Boxes[0]);
        k.Clock.Now = Ahora.AddHours(5);

        // Offset -5: se guarda el mismo instante en UTC.
        var traslado = Ahora.AddHours(2).ToOffset(TimeSpan.FromHours(-5));
        await k.Ubicaciones.MoverAsync(new MoverUbicacionCmd(e.Id, a.Boxes[1], UbicacionMotivo.Traslado, Nota, false, traslado), false);
        await k.Ubicaciones.LiberarAsync(new LiberarUbicacionCmd(e.Id, UbicacionMotivo.Egreso, Nota, false, Ahora.AddHours(4)), false);

        var filas = await UbicacionesAsync(k, e.Id);
        Assert.Equal([Ahora, Ahora.AddHours(2)], filas.Select(f => f.Desde));
        Assert.Equal([Ahora.AddHours(2), Ahora.AddHours(4)], filas.Select(f => f.Hasta!.Value));
        Assert.All(filas, f => Assert.Equal(TimeSpan.Zero, f.Desde.Offset));
        Assert.Equal(Ahora.AddHours(4), k.Location(a.Boxes[1]).EstadoDesde);
        Assert.True(await AuditadoAsync(k, "ubicacion.hora_real"));
    }

    [Fact]
    public async Task Sin_hora_real_usa_el_reloj_y_no_audita_de_mas()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, a.Boxes[0]);
        k.Clock.Now = Ahora.AddHours(1);
        await k.Ubicaciones.MoverAsync(new MoverUbicacionCmd(e.Id, a.Boxes[1], UbicacionMotivo.Traslado, null, false), false);

        Assert.Equal(Ahora.AddHours(1), (await UbicacionesAsync(k, e.Id))[1].Desde);
        Assert.False(await AuditadoAsync(k, "ubicacion.hora_real"));
    }

    [Theory]
    [InlineData(6, Nota, HoraRealRegla.MsgFutura)]
    [InlineData(-1, Nota, HoraRealRegla.MsgAnterior)]
    [InlineData(2, " ", HoraRealRegla.MsgSinMotivo)]
    public async Task Hora_real_invalida_no_mueve_nada(int horas, string nota, string mensaje)
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, a.Boxes[0]);
        k.Clock.Now = Ahora.AddHours(5);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Ubicaciones.MoverAsync(
            new MoverUbicacionCmd(e.Id, a.Boxes[1], UbicacionMotivo.Traslado, nota, false, Ahora.AddHours(horas)), false));

        Assert.Equal(mensaje, ex.Message);
        Assert.Null(Assert.Single(await UbicacionesAsync(k, e.Id)).Hasta);
        Assert.Equal(LocationEstado.Disponible, k.Location(a.Boxes[1]).Estado);
    }

    [Fact]
    public async Task Hora_real_no_puede_pisar_la_estancia_de_otro_paciente_en_la_cama()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e1 = await HospitalizarAsync(k, k.Paciente("1").Id, suc.Id, a.Boxes[0]);
        var e2 = await HospitalizarAsync(k, k.Paciente("2").Id, suc.Id, a.Boxes[1]);
        k.Clock.Now = Ahora.AddHours(3);
        await k.Ubicaciones.LiberarAsync(new LiberarUbicacionCmd(e1.Id, UbicacionMotivo.Egreso, Nota, true), true);
        k.Clock.Now = Ahora.AddHours(5);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Ubicaciones.MoverAsync(
            new MoverUbicacionCmd(e2.Id, a.Boxes[0], UbicacionMotivo.Traslado, Nota, false, Ahora.AddHours(2)), false));
        Assert.Equal(EpisodioUbicacionService.MsgHoraRealCruzada, ex.Message);

        await k.Ubicaciones.MoverAsync(new MoverUbicacionCmd(e2.Id, a.Boxes[0], UbicacionMotivo.Traslado, Nota, false, Ahora.AddHours(4)), false);
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
    }

    [Fact]
    public async Task Cerrar_con_la_hora_de_salida_libera_la_cama_a_esa_hora_solo_si_se_pide()
    {
        foreach (var conHora in new[] { false, true })
        {
            var k = Kit();
            var suc = k.Sucursal();
            var a = await k.ArbolAsync(suc);
            var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, a.Boxes[0]);
            await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, null));
            k.Clock.Now = Ahora.AddHours(8);

            await k.Episodios.CerrarAsync(new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, Ahora.AddHours(6), Nota, false,
                UbicacionHastaCierre: conHora), false);

            Assert.Equal(Ahora.AddHours(6), k.Episodio(e.Id).FechaFin);
            Assert.Equal(Ahora.AddHours(conHora ? 6 : 8), Assert.Single(await UbicacionesAsync(k, e.Id)).Hasta);
        }
    }

    [Fact]
    public async Task Cerrar_con_la_hora_de_salida_exige_la_fecha()
    {
        var k = Kit();
        var e = await HospitalizarAsync(k, k.Paciente().Id, k.Sucursal().Id, null);
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, null));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.CerrarAsync(
            new CerrarEpisodioCmd(e.Id, EpisodioTipoEgreso.AltaMedica, null, null, Nota, false, UbicacionHastaCierre: true), false));
        Assert.Equal(EpisodioService.MsgUbicacionHastaCierreSinFecha, ex.Message);
    }

    [Theory]
    [InlineData(EpisodioTipoEgreso.Fallecimiento, Nota, true)]
    [InlineData(EpisodioTipoEgreso.Fuga, Nota, true)]
    [InlineData(EpisodioTipoEgreso.Abandono, Nota, true)]
    [InlineData(EpisodioTipoEgreso.Fallecimiento, null, false)]
    [InlineData(EpisodioTipoEgreso.AltaMedica, Nota, false)]
    public async Task Cerrar_antes_de_recibir_al_paciente(EpisodioTipoEgreso egreso, string? nota, bool cierra)
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, a.Boxes[0]);
        var cmd = new CerrarEpisodioCmd(e.Id, egreso, null, null, nota, false);

        if (cierra) await k.Episodios.CerrarAsync(cmd, false);
        else await Assert.ThrowsAsync<InvalidOperationException>(() => k.Episodios.CerrarAsync(cmd, false));

        Assert.Equal(cierra ? EpisodioEstado.Finished : EpisodioEstado.Arrived, k.Episodio(e.Id).Estado);
        Assert.Equal(cierra ? LocationEstado.Limpieza : LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
    }

    [Fact]
    public async Task Levantar_el_aislamiento_solo_lo_hace_el_sistema_y_conserva_al_paciente()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, a.Boxes[0]);
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.Boxes[0], LocationEstado.Aislamiento, "Contacto"), Sistema);
        var levantar = new CambiarEstadoLocationCmd(a.Boxes[0], LocationEstado.Ocupada, "Cultivo negativo");

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.CambiarEstadoAsync(levantar, new LocationOperacionContexto(true, true)));
        await k.Locations.CambiarEstadoAsync(levantar, Sistema);

        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
        Assert.Null(Assert.Single(await UbicacionesAsync(k, e.Id)).Hasta);
        Assert.True(await AuditadoAsync(k, "location.levantar_aislamiento"));
    }

    [Fact]
    public async Task Cama_bloqueada_pasa_a_limpieza_solo_por_el_sistema()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        using (var db = k.Nuevo())
            await k.Locations.AgregarBloqueoAsync(db, new AgregarBloqueoCmd(a.Boxes[0], LocationBloqueoTipo.AislamientoVecino, "Aislamiento de la habitacion"), "Hospitalizacion");
        var limpiar = new CambiarEstadoLocationCmd(a.Boxes[0], LocationEstado.Limpieza, "Limpieza terminal");

        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.CambiarEstadoAsync(limpiar, new LocationOperacionContexto(true, true)));
        await k.Locations.CambiarEstadoAsync(limpiar, Sistema);

        Assert.Equal(LocationEstado.Limpieza, k.Location(a.Boxes[0]).Estado);

        // El bloqueo que puso una persona no lo quita el sistema.
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.Boxes[1], LocationEstado.Bloqueada, "Sin colchon"), new LocationOperacionContexto(true, false));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.CambiarEstadoAsync(limpiar with { LocationId = a.Boxes[1] }, Sistema));
    }

    [Fact]
    public async Task La_limpieza_pendiente_sobrevive_al_pasar_de_bloqueada_a_mantenimiento()
    {
        var k = Kit();
        var cama = (await k.ArbolAsync(k.Sucursal())).Boxes[0];
        var usuario = new LocationOperacionContexto(true, false);
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(cama, LocationEstado.Bloqueada, "Colchon roto"), usuario);
        using (var db = k.Nuevo())
        {
            (await db.LocationBloqueos.SingleAsync(b => b.LocationId == cama)).RequiereLimpieza = true;
            await db.SaveChangesAsync(default);
        }

        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(cama, LocationEstado.Mantenimiento, "Cambio de colchon"), usuario);
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(cama, LocationEstado.Disponible, "Listo"), usuario);

        Assert.Equal(LocationEstado.Limpieza, k.Location(cama).Estado);
    }

    [Fact]
    public async Task La_limpieza_pendiente_pasa_a_la_causa_mas_reciente_y_el_mensaje_dice_quien_levanta()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        var cama = a.Boxes[0];
        var usuario = new LocationOperacionContexto(true, false);
        LocationBloqueoDto conLimpieza;
        using (var db = k.Nuevo())
            conLimpieza = await k.Locations.AgregarBloqueoAsync(db, new AgregarBloqueoCmd(cama, LocationBloqueoTipo.AislamientoVecino, "Aislamiento del vecino", RequiereLimpieza: true), "Hospitalizacion");
        k.Clock.Now = Ahora.AddHours(1);
        using (var db = k.Nuevo())
            await k.Locations.AgregarBloqueoAsync(db, new AgregarBloqueoCmd(cama, LocationBloqueoTipo.AislamientoVecino, "Aislamiento de otra cama", OrigenLocationId: a.Boxes[1]), "Hospitalizacion");
        k.Clock.Now = Ahora.AddHours(2);
        using (var db = k.Nuevo())
            await k.Locations.AgregarBloqueoAsync(db, new AgregarBloqueoCmd(cama, LocationBloqueoTipo.Cohorte, "Cohorte de influenza"), "Hospitalizacion");

        using (var db = k.Nuevo())
            await k.Locations.LevantarBloqueoAsync(db, conLimpieza.Id, "Fin del aislamiento", "Hospitalizacion");
        using (var db = k.Nuevo())
            Assert.Equal(LocationBloqueoTipo.Cohorte, (await db.LocationBloqueos.SingleAsync(b => b.Hasta == null && b.RequiereLimpieza)).Tipo);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(cama, LocationEstado.Disponible, "Liberar"), usuario));
        Assert.Contains("Cohorte de influenza: se levanta cuando coordinacion de camas", ex.Message);
        Assert.Contains("Aislamiento de otra cama: se levanta solo cuando el comite de infecciones", ex.Message);
    }

    [Fact]
    public async Task Hora_real_no_puede_pisar_otra_estancia_del_mismo_paciente()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, a.Boxes[0]);
        using (var db = k.Nuevo())
        {
            db.EpisodioUbicaciones.Add(new EpisodioUbicacion
            {
                TenantId = EpisodiosTestKit.TenantA, EpisodioId = e.Id, LocationId = a.Boxes[2], Desde = Ahora.AddHours(-1), Hasta = Ahora.AddHours(3),
                Motivo = UbicacionMotivo.Ingreso,
            });
            await db.SaveChangesAsync(default);
        }
        k.Clock.Now = Ahora.AddHours(5);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Ubicaciones.MoverAsync(
            new MoverUbicacionCmd(e.Id, a.Boxes[1], UbicacionMotivo.Traslado, Nota, false, Ahora.AddHours(2)), false));

        Assert.Equal(EpisodioUbicacionService.MsgHoraRealCruzada, ex.Message);
    }

    [Fact]
    public async Task Cancelar_dentro_de_la_transaccion_del_llamador_libera_la_reserva()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await HospitalizarAsync(k, k.Paciente().Id, suc.Id, null, EpisodioEstado.Planned);
        await k.Ubicaciones.ReservarAsync(new ReservarUbicacionCmd(e.Id, a.Boxes[0], null));
        Assert.Equal(LocationEstado.Reservada, k.Location(a.Boxes[0]).Estado);

        using (var db = k.Nuevo())
            await k.Episodios.CancelarAsync(db, new CancelarEpisodioCmd(e.Id, "Solicitud cancelada por el medico"));

        Assert.Equal(EpisodioEstado.Cancelled, k.Episodio(e.Id).Estado);
        Assert.Equal(LocationEstado.Disponible, k.Location(a.Boxes[0]).Estado);
    }
}
