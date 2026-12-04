using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>Fase 8.1 Ola 2 (doc 5): arbol fisico, alta masiva, cascada de bloqueo, permisos y aislamiento.</summary>
public class LocationServiceTests
{
    private static EpisodiosTestKit Kit(string? db = null) => new(EpisodiosTestKit.TenantA, db ?? Guid.NewGuid().ToString());
    private static readonly LocationOperacionContexto SinPermisos = new(false, false);
    private static readonly LocationOperacionContexto ConBloquear = new(true, false);

    [Fact]
    public async Task Jerarquia_invalida_cama_bajo_sede_falla()
    {
        var k = Kit();
        var sede = await k.Locations.AsegurarSedeAsync(k.Sucursal().Id);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.GuardarAsync(
            new GuardarLocationCmd(null, sede, LocationNivel.Cama, "Cama", "X1", null, null, null, null, null, false, 1)));
        Assert.Contains("no puede ir dentro", ex.Message);
    }

    [Fact]
    public async Task Servicio_fuera_de_unidad_falla()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.GuardarAsync(
            new GuardarLocationCmd(null, a.UnidadId, LocationNivel.Box, "Box X", "BX", null, LocationServicio.Urgencias, null, null, null, false, 1)));
    }

    [Fact]
    public async Task AsegurarSede_es_idempotente()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.Locations.AsegurarSedeAsync(suc.Id);
        var b = await k.Locations.AsegurarSedeAsync(suc.Id);
        Assert.Equal(a, b);
        using var c = k.Nuevo();
        Assert.Equal(1, await c.Locations.CountAsync(l => l.Nivel == LocationNivel.Sede));
        Assert.Equal("SCL", (await c.Locations.FirstAsync(l => l.Id == a)).Codigo);
    }

    [Fact]
    public async Task Cantidad_5_crea_5_boxes_numerados()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        var creados = await k.Locations.GuardarVariosAsync(new GuardarLocationCmd(null, a.UnidadId, LocationNivel.Box, "Box obs", "OBS",
            null, null, null, null, null, false, 1, Cantidad: 5));
        Assert.Equal(5, creados.Count);
        Assert.Equal(new[] { "OBS-01", "OBS-02", "OBS-03", "OBS-04", "OBS-05" }, creados.Select(c => c.Codigo).ToArray());
        Assert.All(creados, c => Assert.Equal(LocationEstado.Disponible, c.Estado));
        Assert.Equal("Box obs 3", creados[2].Nombre);
    }

    [Fact]
    public async Task Cantidad_mayor_a_1_con_Id_falla()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.GuardarVariosAsync(new GuardarLocationCmd(a.Boxes[0], a.UnidadId,
            LocationNivel.Box, "Box", "BOX-SCL-01", null, null, null, null, null, false, 1, Cantidad: 3)));
    }

    [Fact]
    public async Task Cantidad_mayor_a_1_en_nivel_no_ocupable_falla()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.GuardarVariosAsync(new GuardarLocationCmd(null, a.UnidadId,
            LocationNivel.Habitacion, "Hab", "HX", null, null, null, null, null, false, 1, Cantidad: 2)));
    }

    [Fact]
    public async Task Codigo_duplicado_falla()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.GuardarAsync(new GuardarLocationCmd(null, a.UnidadId,
            LocationNivel.Box, "Otro", "BOX-SCL-01", null, null, null, null, null, false, 1)));
        Assert.Contains("BOX-SCL-01", ex.Message);
    }

    [Fact]
    public async Task Desactivar_con_ocupacion_abierta_falla()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.DesactivarAsync(a.Boxes[0], "Remodelacion"));
    }

    [Fact]
    public async Task Desactivar_con_hijos_activos_falla_y_sin_hijos_funciona()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.DesactivarAsync(a.HabitacionId, "Remodelacion"));
        await k.Locations.DesactivarAsync(a.Camas[0], "Remodelacion");
        Assert.False(k.Location(a.Camas[0]).Activo);
    }

    [Fact]
    public async Task Bloquear_habitacion_cascada_a_camas_libres_no_a_ocupadas_y_libera_solo_las_marcadas()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Camas[0]);

        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.HabitacionId, LocationEstado.Bloqueada, "Fuga de agua"), ConBloquear);
        Assert.Equal(LocationEstado.Bloqueada, k.Location(a.HabitacionId).Estado);
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Camas[0]).Estado);
        var libre = k.Location(a.Camas[1]);
        Assert.Equal(LocationEstado.Bloqueada, libre.Estado);
        Assert.StartsWith("Bloqueo en cascada desde ", libre.EstadoMotivo);

        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.HabitacionId, LocationEstado.Disponible, null), ConBloquear);
        Assert.Equal(LocationEstado.Disponible, k.Location(a.Camas[1]).Estado);
        Assert.Equal(LocationEstado.Ocupada, k.Location(a.Camas[0]).Estado);
    }

    [Fact]
    public async Task Desbloquear_padre_no_libera_hijo_bloqueado_por_su_cuenta()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.Camas[1], LocationEstado.Mantenimiento, "Cambio de colchon"), ConBloquear);
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.HabitacionId, LocationEstado.Bloqueada, "Fumigacion"), ConBloquear);
        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.HabitacionId, LocationEstado.Disponible, null), ConBloquear);
        Assert.Equal(LocationEstado.Disponible, k.Location(a.Camas[0]).Estado);
        Assert.Equal(LocationEstado.Mantenimiento, k.Location(a.Camas[1]).Estado);
    }

    [Fact]
    public async Task Bloquear_sin_permiso_falla_y_con_origen_sistema_pasa_auditado()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.CambiarEstadoAsync(
            new CambiarEstadoLocationCmd(a.Boxes[0], LocationEstado.Bloqueada, "Dano"), SinPermisos));

        await k.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(a.Boxes[0], LocationEstado.Bloqueada, "Reserva de contingencia"),
            new LocationOperacionContexto(false, false, "hospitalizacion.asignar_cama"));
        Assert.Equal(LocationEstado.Bloqueada, k.Location(a.Boxes[0]).Estado);
        using var c = k.Nuevo();
        Assert.True(await c.SuperAdminAuditLogs.AnyAsync(x => x.EntityId == a.Boxes[0] && x.ActionName == "location.bloquear"));
    }

    [Fact]
    public async Task Bloquear_sin_motivo_falla()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal());
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Locations.CambiarEstadoAsync(
            new CambiarEstadoLocationCmd(a.Boxes[0], LocationEstado.Bloqueada, " "), ConBloquear));
    }

    [Fact]
    public async Task Arbol_cuenta_ocupables_y_disponibles()
    {
        var k = Kit();
        var suc = k.Sucursal();
        var a = await k.ArbolAsync(suc);
        await k.AbrirUrgenciasAsync(k.Paciente().Id, suc.Id, a.Boxes[0]);
        var arbol = await k.Locations.GetArbolAsync(suc.Id);
        var sede = Assert.Single(arbol);
        Assert.Equal(5, sede.OcupablesTotal);
        Assert.Equal(4, sede.OcupablesDisponibles);
    }

    [Fact]
    public async Task Ocupables_disponibles_respeta_cohorte_de_sexo()
    {
        var k = Kit();
        var a = await k.ArbolAsync(k.Sucursal(), LocationSexoCohorte.F);
        var hombre = await k.Locations.ListarOcupablesDisponiblesAsync(a.UnidadId, null, "MASCULINO");
        Assert.Equal(3, hombre.Count); // solo boxes; las camas son de cohorte F
        var mujer = await k.Locations.ListarOcupablesDisponiblesAsync(a.UnidadId, null, "F");
        Assert.Equal(5, mujer.Count);
        var desconocido = await k.Locations.ListarOcupablesDisponiblesAsync(a.UnidadId, null, null);
        Assert.Equal(5, desconocido.Count);
    }

    [Fact]
    public async Task Aislamiento_por_tenant_en_arbol_y_cambio_de_estado()
    {
        var store = Guid.NewGuid().ToString();
        var ka = new EpisodiosTestKit(EpisodiosTestKit.TenantA, store);
        var a = await ka.ArbolAsync(ka.Sucursal());
        var kb = new EpisodiosTestKit(EpisodiosTestKit.TenantB, store);
        kb.Sucursal("BOG", "BOGOTA");

        Assert.Empty(await kb.Locations.GetArbolAsync(null));
        Assert.Empty(await kb.Locations.ListarAsync(null, null, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kb.Locations.CambiarEstadoAsync(
            new CambiarEstadoLocationCmd(a.Boxes[0], LocationEstado.Bloqueada, "Intento cruzado"), ConBloquear));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kb.Locations.DesactivarAsync(a.Boxes[0], "Intento cruzado"));
        Assert.Equal(LocationEstado.Disponible, ka.Location(a.Boxes[0]).Estado);
    }
}
