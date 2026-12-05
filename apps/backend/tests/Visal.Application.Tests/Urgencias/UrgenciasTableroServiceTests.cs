using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>Capa 8 Ola 3A: tablero por unidad (B1 aislamiento, B2 dos unidades de la misma sede, P9 columnas).</summary>
public sealed class UrgenciasTableroServiceTests
{
    [Fact]
    public async Task Tablero_reparte_columnas_y_boxes_solo_de_su_unidad()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var suc = k.Sucursal();
        var (u1, boxes1) = await k.UnidadAsync(suc, "URG", boxes: 3);
        var (u2, _) = await k.UnidadAsync(suc, "URGP", boxes: 2);   // misma sede (B2)

        var pre = await k.PrealertaAsync(suc.Id, u1, k.Paciente("1").Id);
        var lleg = await k.LlegadaAsync(suc.Id, u1, k.Paciente("2").Id, llegadaEn: Kit.Ahora.AddMinutes(-30));
        var enBox = await k.LlegadaAsync(suc.Id, u1, k.Paciente("3").Id);
        await k.Urgencias.UbicarAsync(new UbicarCmd(enBox.Episodio.Id, boxes1[1], null));
        var otraUnidad = await k.LlegadaAsync(suc.Id, u2, k.Paciente("4").Id);
        var cancelada = await k.PrealertaAsync(suc.Id, u1, k.Paciente("5").Id);
        await k.Urgencias.CancelarAsync(cancelada.Episodio.Id, "Desviada a otra IPS");

        var t = await k.Tablero.GetTableroAsync(u1);

        Assert.Equal(u1, t.UnidadLocationId);
        Assert.Equal(pre.Episodio.Id, Assert.Single(t.Prealertas).EpisodioId);
        Assert.Equal(lleg.Episodio.Id, Assert.Single(t.PendientesTriaje).EpisodioId);
        Assert.Empty(t.EnEspera);       // P9: Ola 4
        Assert.Empty(t.Observacion);    // P9: Ola 6
        Assert.Equal(3, t.Boxes.Count);
        var ocupado = Assert.Single(t.Boxes, b => b.Ocupante is not null);
        Assert.Equal(boxes1[1], ocupado.LocationId);
        Assert.Equal(enBox.Episodio.Id, ocupado.Ocupante!.EpisodioId);
        Assert.Equal(LocationEstado.Ocupada, ocupado.Estado);
        Assert.DoesNotContain(t.Prealertas.Concat(t.PendientesTriaje), c => c.EpisodioId == otraUnidad.Episodio.Id);
        Assert.Equal(1, t.Contadores.Prealertas);
        Assert.Equal(1, t.Contadores.PendientesTriaje);
        Assert.Equal(1, t.Contadores.EnBox);
        Assert.Equal(3, t.Contadores.BoxesTotal);
        Assert.Equal(3, t.BoxesActivos);
        Assert.False(t.HabilitadoProduccion);
        Assert.Equal("ABC123", t.Prealertas[0].AmbulanciaPlaca);

        var t2 = await k.Tablero.GetTableroAsync(u2);
        Assert.Equal(otraUnidad.Episodio.Id, Assert.Single(t2.PendientesTriaje).EpisodioId);
        Assert.Empty(t2.Prealertas);
        Assert.Equal(2, t2.Boxes.Count);
    }

    [Fact]
    public async Task Paciente_liberado_a_sala_vuelve_a_pendientes_y_el_box_queda_en_limpieza()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var suc = k.Sucursal();
        var (u, boxes) = await k.UnidadAsync(suc);
        var d = await k.LlegadaAsync(suc.Id, u, k.Paciente().Id);
        await k.Urgencias.UbicarAsync(new UbicarCmd(d.Episodio.Id, boxes[0], null));
        await k.Urgencias.LiberarASalaAsync(d.Episodio.Id, null);

        var t = await k.Tablero.GetTableroAsync(u);
        Assert.Equal(d.Episodio.Id, Assert.Single(t.PendientesTriaje).EpisodioId);
        Assert.All(t.Boxes, b => Assert.Null(b.Ocupante));
        Assert.Equal(LocationEstado.Limpieza, t.Boxes.Single(b => b.LocationId == boxes[0]).Estado);
    }

    [Fact]
    public async Task Tablero_rechaza_lo_que_no_es_unidad_de_urgencias_y_aisla_por_tenant()
    {
        var nombre = Guid.NewGuid().ToString();
        var a = new Kit(Kit.TenantA, nombre);
        var b = new Kit(Kit.TenantB, nombre);
        var sucA = a.Sucursal();
        var (uA, boxesA) = await a.UnidadAsync(sucA);
        var (hos, _) = await a.UnidadAsync(sucA, "HOS", LocationServicio.Hospitalizacion);
        await a.LlegadaAsync(sucA.Id, uA, a.Paciente().Id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => a.Tablero.GetTableroAsync(hos));
        await Assert.ThrowsAsync<InvalidOperationException>(() => a.Tablero.GetTableroAsync(boxesA[0]));
        // B1: el tenant B no ve la unidad ni los episodios del tenant A.
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Tablero.GetTableroAsync(uA));
        var sucB = b.Sucursal();
        var (uB, _) = await b.UnidadAsync(sucB);
        var tb = await b.Tablero.GetTableroAsync(uB);
        Assert.Empty(tb.PendientesTriaje);
        Assert.Equal(1, (await a.Tablero.GetTableroAsync(uA)).Contadores.PendientesTriaje);
    }
}
