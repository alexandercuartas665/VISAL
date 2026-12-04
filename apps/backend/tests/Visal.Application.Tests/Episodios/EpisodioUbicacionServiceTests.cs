using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>Fase 8.1 Ola 2 (doc 5): reservar/ocupar/mover/liberar, R1-R5, caches y aislamiento. La carrera real va en Integration.</summary>
public class EpisodioUbicacionServiceTests
{
    private static EpisodiosTestKit Kit(string? db = null) => new(EpisodiosTestKit.TenantA, db ?? Guid.NewGuid().ToString());

    [Fact]
    public async Task Reservar_y_ocupar_actualiza_la_misma_fila()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0], EpisodioEstado.Planned);
        Assert.Equal(LocationEstado.Reservada, k.Location(a.Boxes[0]).Estado);

        k.Clock.Now = EpisodiosTestKit.Ahora.AddMinutes(20);
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Arrived, null));
        var ocupada = await k.Ubicaciones.OcuparAsync(new OcuparUbicacionCmd(e.Id, a.Boxes[0], UbicacionMotivo.Ingreso, null));

        Assert.False(ocupada.EsReserva);
        Assert.Equal(k.Clock.Now, ocupada.Desde);
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
        using var c = k.Nuevo();
        Assert.Equal(1, await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == e.Id));
        var log = await c.SuperAdminAuditLogs.SingleAsync(x => x.ActionName == "ubicacion.ocupar_reserva" && x.EntityId == ocupada.Id);
        Assert.Equal("EpisodioUbicacion", log.EntityName);
        using var previo = System.Text.Json.JsonDocument.Parse(log.PreviousValue!);
        Assert.Equal(EpisodiosTestKit.Ahora, previo.RootElement.GetProperty("reservadaDesde").GetDateTimeOffset());
        Assert.True(previo.RootElement.GetProperty("esReserva").GetBoolean());
    }

    [Fact]
    public async Task Mover_cierra_origen_lo_deja_en_limpieza_y_actualiza_caches()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0]);

        await k.Ubicaciones.MoverAsync(new MoverUbicacionCmd(e.Id, a.Camas[0], UbicacionMotivo.Traslado, null, false), false);

        Assert.Equal(LocationEstado.Limpieza, k.Location(a.Boxes[0]).Estado);
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Camas[0]).Estado);
        var ep = k.Episodio(e.Id);
        Assert.Equal(a.Camas[0], ep.UbicacionActualId);
        Assert.Equal(a.UnidadId, ep.UnidadActualId);
        var hist = await k.Ubicaciones.ListarHistorialAsync(e.Id);
        Assert.Equal(2, hist.Count);
        Assert.Single(hist, h => h.Hasta is null);
    }

    [Fact]
    public async Task Mover_a_recurso_bloqueado_falla()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0]);
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.Boxes[1], LocationEstado.Bloqueada, "Dano en toma"), new LocationOperacionContexto(true, false));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Ubicaciones.MoverAsync(new MoverUbicacionCmd(e.Id, a.Boxes[1], UbicacionMotivo.Traslado, null, false), false));
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Boxes[0]).Estado);
    }

    [Fact]
    public async Task Ocupar_recurso_ya_ocupado_falla_con_mensaje_operativo()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        await k.AbrirUrgenciasAsync(k.Paciente("1").Id, suc.Id, a.Boxes[0]);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.AbrirUrgenciasAsync(k.Paciente("2").Id, suc.Id, a.Boxes[0]));
        Assert.Equal("El recurso acaba de ser ocupado por otro usuario. Actualiza el tablero.", ex.Message);
    }

    [Fact]
    public async Task Cohorte_de_otro_sexo_falla()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc, LocationSexoCohorte.F);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.AbrirUrgenciasAsync(k.Paciente("9", "MASCULINO").Id, suc.Id, a.Camas[0]));
        Assert.Contains("cohorte", ex.Message);
    }

    [Fact]
    public async Task Ocupar_nivel_no_ocupable_falla()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.HabitacionId));
    }

    [Fact]
    public async Task Liberar_saltando_limpieza_sin_permiso_falla_y_con_permiso_deja_disponible()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0]);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Ubicaciones.LiberarAsync(new LiberarUbicacionCmd(e.Id, UbicacionMotivo.Egreso, null, true), false));
        await k.Ubicaciones.LiberarAsync(new LiberarUbicacionCmd(e.Id, UbicacionMotivo.Egreso, null, true), true);

        Assert.Equal(LocationEstado.Disponible, k.Location(a.Boxes[0]).Estado);
        var ep = k.Episodio(e.Id);
        Assert.Null(ep.UbicacionActualId);
        using var c = k.Nuevo();
        Assert.True(await c.SuperAdminAuditLogs.AnyAsync(x => x.ActionName == "ubicacion.saltar_limpieza"));
    }

    [Fact]
    public async Task Cancelar_reserva_libera_recurso()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0], EpisodioEstado.Planned);
        await k.Ubicaciones.CancelarReservaAsync(new CancelarReservaCmd(e.Id, "Paciente no llego"));
        Assert.Equal(LocationEstado.Disponible, k.Location(a.Boxes[0]).Estado);
        Assert.Null(await k.Ubicaciones.GetActualAsync(e.Id));
    }

    [Fact]
    public async Task Ocupacion_de_unidad_muestra_episodio_y_libres()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[1]);
        var mapa = await k.Ubicaciones.GetOcupacionUnidadAsync(a.UnidadId);
        Assert.Equal(5, mapa.Count);
        Assert.Equal(e.Id, mapa[a.Boxes[1]]!.Id);
        Assert.Null(mapa[a.Boxes[0]]);
    }

    [Fact]
    public async Task Aislamiento_por_tenant_no_ubica_en_recurso_de_otro_tenant()
    {
        var store = Guid.NewGuid().ToString();
        var ka = new EpisodiosTestKit(EpisodiosTestKit.TenantA, store);
        var a = await ka.ArbolAsync(ka.Sucursal());
        var kb = new EpisodiosTestKit(EpisodiosTestKit.TenantB, store);
        var sucB = kb.Sucursal("BOG", "BOGOTA");
        var eb = await kb.AbrirUrgenciasAsync(kb.Paciente().Id, sucB.Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            kb.Ubicaciones.OcuparAsync(new OcuparUbicacionCmd(eb.Id, a.Boxes[0], UbicacionMotivo.Ingreso, null)));
        Assert.Empty(await kb.Ubicaciones.GetOcupacionUnidadAsync(a.UnidadId));
        Assert.Equal(LocationEstado.Disponible, ka.Location(a.Boxes[0]).Estado);
    }
}
