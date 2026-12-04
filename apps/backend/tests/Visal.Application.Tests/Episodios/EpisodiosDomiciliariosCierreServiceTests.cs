using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Xunit;

namespace Visal.Application.Tests.Episodios;

/// <summary>Fase 8.1 Ola 3 (D15): cierre diario sin usuario queda auditado como Sistema (O2 del veredicto de la parte A).</summary>
public class EpisodiosDomiciliariosCierreServiceTests
{
    [Fact]
    public async Task Cierre_diario_sin_usuario_audita_como_sistema_y_cierra_vencidos()
    {
        var k = new EpisodiosTestKit(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());
        var suc = k.Sucursal();
        var p = k.Paciente();
        var vencida = k.Asignacion(p.Id);
        var futura = k.Asignacion(p.Id);
        using (var c = k.Nuevo())
        {
            var v = await c.Asignaciones.FirstAsync(a => a.Id == vencida.Id);
            v.FechaInicio = new DateOnly(2026, 10, 1); v.FechaFinal = new DateOnly(2026, 11, 30);
            var f = await c.Asignaciones.FirstAsync(a => a.Id == futura.Id);
            f.FechaInicio = new DateOnly(2026, 12, 2); f.FechaFinal = new DateOnly(2027, 1, 31);
            await c.SaveChangesAsync();
        }
        AbrirEpisodioCmd Dom(Guid asig, EpisodioEstado inicial) => new(p.Id, EpisodioTipo.Domiciliario, suc.Id, inicial,
            EpisodioPrioridad.Electivo, null, EpisodioTipoIngreso.Domiciliario, null, asig, false, null, null, null);
        var eVen = await k.Episodios.AbrirAsync(Dom(vencida.Id, EpisodioEstado.InProgress));
        var eFut = await k.Episodios.AbrirAsync(Dom(futura.Id, EpisodioEstado.Planned));

        k.Tenant.UserId = null; // scope del worker
        var r = await k.Cierre.CorrerAsync();

        Assert.Equal((1, 1, 0), (r.Cerrados, r.Iniciados, r.Errores));
        var cerrado = k.Episodio(eVen.Id);
        Assert.Equal(EpisodioEstado.Finished, cerrado.Estado);
        Assert.Equal(cerrado.FechaInicio, cerrado.FechaFin); // abierto despues de la fecha final contractual: cierra en su inicio
        Assert.Equal(EpisodioEstado.InProgress, k.Episodio(eFut.Id).Estado);
        using var c2 = k.Nuevo();
        var logs = await c2.SuperAdminAuditLogs.Where(l => l.EntityId == eVen.Id || l.EntityId == eFut.Id).ToListAsync();
        var cierre = Assert.Single(logs, l => l.ActionName == "episodio.cerrar");
        var inicio = Assert.Single(logs, l => l.ActionName == "episodio.estado");
        Assert.All(new[] { cierre, inicio }, l =>
        {
            Assert.Equal(AuditActorType.System, l.ActorType);
            Assert.Equal(Guid.Empty, l.ActorUserId);
        });
    }

    [Fact]
    public async Task Con_usuario_la_auditoria_sigue_siendo_humana()
    {
        var k = new EpisodiosTestKit(EpisodiosTestKit.TenantA, Guid.NewGuid().ToString());
        var e = await k.AbrirUrgenciasAsync(k.Paciente().Id, k.Sucursal().Id);
        await k.Episodios.CambiarEstadoAsync(new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Triaged, null));
        using var c = k.Nuevo();
        var log = await c.SuperAdminAuditLogs.SingleAsync(l => l.EntityId == e.Id && l.ActionName == "episodio.estado");
        Assert.Equal(AuditActorType.Human, log.ActorType);
        Assert.Equal(EpisodiosTestKit.UsuarioA, log.ActorUserId);
    }
}
