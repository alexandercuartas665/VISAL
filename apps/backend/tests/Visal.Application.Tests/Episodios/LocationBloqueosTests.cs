using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>
/// Capa 9 doc 3 seccion 17.1 (D25, D37): las causas de bloqueo de una cama se acumulan y liberar una no la deja
/// disponible si queda otra. Sin causas del sistema, bloquear y liberar se comporta como siempre.
/// </summary>
public class LocationBloqueosTests
{
    private const string Origen = "Hospitalizacion";
    private static readonly LocationOperacionContexto Jefe = new(true, false);

    private static async Task<(EpisodiosTestKit K, EpisodiosTestKit.Arbol A, Guid Cama)> MontarAsync()
    {
        var k = new EpisodiosTestKit(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());
        var a = await k.ArbolAsync(k.Sucursal());
        return (k, a, a.Camas[1]);
    }

    private static Task<LocationDto> EstadoAsync(EpisodiosTestKit k, Guid id, LocationEstado estado, string? motivo = null) =>
        k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(id, estado, motivo), Jefe);

    private static async Task<LocationBloqueoDto> AislarVecinaAsync(EpisodiosTestKit k, Guid cama, Guid aislada)
    {
        using var db = k.Nuevo();
        await using var tx = await db.Database.BeginTransactionAsync();
        return await k.Locations.AgregarBloqueoAsync(db, new AgregarBloqueoCmd(cama, LocationBloqueoTipo.AislamientoVecino,
            "Aislamiento en habitacion", aislada, RequiereLimpieza: true), Origen);
    }

    private static async Task<LocationDto> LevantarAsync(EpisodiosTestKit k, Guid bloqueo)
    {
        using var db = k.Nuevo();
        await using var tx = await db.Database.BeginTransactionAsync();
        return await k.Locations.LevantarBloqueoAsync(db, bloqueo, "Termina el aislamiento", Origen);
    }

    [Fact]
    public async Task Terminar_el_mantenimiento_no_libera_la_cama_con_un_aislado_al_lado()
    {
        var (k, a, cama) = await MontarAsync();
        await EstadoAsync(k, cama, LocationEstado.Mantenimiento, "Barandas");
        var vecina = await AislarVecinaAsync(k, cama, a.Camas[0]);
        Assert.Equal("Barandas", k.Location(cama).EstadoMotivo);

        Assert.Equal(LocationEstado.Bloqueada, (await EstadoAsync(k, cama, LocationEstado.Disponible)).Estado);
        Assert.Equal("Aislamiento en habitacion", k.Location(cama).EstadoMotivo);
        Assert.Equal(vecina.Id, Assert.Single(await k.Locations.ListarBloqueosAsync(cama)).Id);

        // La ultima causa exigia limpieza terminal.
        Assert.Equal(LocationEstado.Limpieza, (await LevantarAsync(k, vecina.Id)).Estado);
        Assert.Empty(await k.Locations.ListarBloqueosAsync(cama));
        Assert.Equal(2, (await k.Locations.ListarBloqueosAsync(cama, soloVigentes: false)).Count);
    }

    [Fact]
    public async Task Si_el_aislamiento_termina_primero_la_limpieza_no_se_pierde()
    {
        var (k, a, cama) = await MontarAsync();
        var vecina = await AislarVecinaAsync(k, cama, a.Camas[0]);
        await EstadoAsync(k, cama, LocationEstado.Mantenimiento, "Barandas");

        Assert.Equal(LocationEstado.Mantenimiento, (await LevantarAsync(k, vecina.Id)).Estado);
        Assert.Equal("Barandas", k.Location(cama).EstadoMotivo);
        Assert.Equal(LocationEstado.Limpieza, (await EstadoAsync(k, cama, LocationEstado.Disponible)).Estado);
    }

    [Fact]
    public async Task Un_usuario_no_libera_una_cama_bloqueada_solo_por_el_sistema()
    {
        var (k, a, cama) = await MontarAsync();
        await AislarVecinaAsync(k, cama, a.Camas[0]);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => EstadoAsync(k, cama, LocationEstado.Disponible));
        Assert.Contains("Aislamiento en habitacion", ex.Message);
        Assert.Equal(LocationEstado.Bloqueada, k.Location(cama).Estado);
    }

    [Fact]
    public async Task Bloquear_y_liberar_sin_causas_del_sistema_funciona_como_siempre()
    {
        var (k, _, cama) = await MontarAsync();
        await EstadoAsync(k, cama, LocationEstado.Bloqueada, "Sin colchon");
        Assert.Equal(LocationBloqueoTipo.Manual, Assert.Single(await k.Locations.ListarBloqueosAsync(cama)).Tipo);
        await EstadoAsync(k, cama, LocationEstado.Mantenimiento, "Reparacion");
        Assert.Equal(LocationBloqueoTipo.Mantenimiento, Assert.Single(await k.Locations.ListarBloqueosAsync(cama)).Tipo);
        Assert.Equal(LocationEstado.Disponible, (await EstadoAsync(k, cama, LocationEstado.Disponible)).Estado);
        Assert.Empty(await k.Locations.ListarBloqueosAsync(cama));
    }

    [Fact]
    public async Task Una_cama_bloqueada_antes_de_la_tabla_se_libera_igual_y_conserva_su_causa_al_sumar_otra()
    {
        var (k, a, cama) = await MontarAsync();
        async Task SinFilasAsync(Guid id)
        {
            await EstadoAsync(k, id, LocationEstado.Bloqueada, "De antes");
            using var c = k.Nuevo();
            c.LocationBloqueos.RemoveRange(await c.LocationBloqueos.Where(b => b.LocationId == id).ToListAsync());
            await c.SaveChangesAsync();
        }
        await SinFilasAsync(a.Boxes[0]);
        Assert.Equal(LocationEstado.Disponible, (await EstadoAsync(k, a.Boxes[0], LocationEstado.Disponible)).Estado);

        await SinFilasAsync(cama);
        var vecina = await AislarVecinaAsync(k, cama, a.Camas[0]);
        Assert.Equal(2, (await k.Locations.ListarBloqueosAsync(cama)).Count);
        Assert.Equal(LocationEstado.Bloqueada, (await LevantarAsync(k, vecina.Id)).Estado);
        Assert.Equal("De antes", k.Location(cama).EstadoMotivo);
    }

    [Fact]
    public async Task Liberar_la_unidad_suelta_sus_camas_menos_la_que_tiene_otra_causa()
    {
        var (k, a, cama) = await MontarAsync();
        var vecina = await AislarVecinaAsync(k, cama, a.Camas[0]);
        await EstadoAsync(k, a.UnidadId, LocationEstado.Bloqueada, "Obra");

        // Con la unidad bloqueada, terminar el aislamiento no libera la cama.
        await LevantarAsync(k, vecina.Id);
        Assert.Equal(LocationEstado.Bloqueada, k.Location(cama).Estado);

        var otra = await AislarVecinaAsync(k, a.Boxes[0], a.Boxes[1]);
        await EstadoAsync(k, a.UnidadId, LocationEstado.Disponible);
        Assert.Equal(LocationEstado.Disponible, k.Location(a.Boxes[1]).Estado);
        Assert.Equal(LocationEstado.Limpieza, k.Location(cama).Estado);
        Assert.Equal(LocationEstado.Bloqueada, k.Location(a.Boxes[0]).Estado);
        Assert.Equal(otra.Id, Assert.Single(await k.Locations.ListarBloqueosAsync(a.Boxes[0])).Id);
    }

    [Fact]
    public async Task El_sistema_no_repite_causas_ni_bloquea_una_cama_ocupada()
    {
        var (k, a, cama) = await MontarAsync();
        var uno = await AislarVecinaAsync(k, cama, a.Camas[0]);
        Assert.Equal(uno.Id, (await AislarVecinaAsync(k, cama, a.Camas[0])).Id);

        var pac = k.Paciente();
        await k.AbrirUrgenciasAsync(pac.Id, (await SucursalAsync(k)), a.Boxes[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => AislarVecinaAsync(k, a.Boxes[0], a.Boxes[1]));

        using var db = k.Nuevo();
        await using var tx = await db.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.AgregarBloqueoAsync(db,
            new AgregarBloqueoCmd(a.Boxes[2], LocationBloqueoTipo.Manual, "No aplica"), Origen));
    }

    private static async Task<Guid> SucursalAsync(EpisodiosTestKit k)
    {
        using var c = k.Nuevo();
        return (await c.Sucursales.SingleAsync()).Id;
    }
}
