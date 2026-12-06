using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 cierre de la Ola 8, C1 (D21, IMP-98) sobre Postgres 16 real: CerrarPorIngresoAsync compone el egreso de
/// urgencias y la segunda excepcion de la 8.1 en la transaccion de quien llama (el ingreso a cama de la Capa 9).
/// Revertir deja todo como estaba; confirmar cierra urgencias con el hijo de hospitalizacion abierto; sin transaccion
/// del llamador, rechaza.
/// </summary>
public sealed class UrgenciasOla8CierrePgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private sealed record Montaje(EpisodiosPgFixture.Servicios S, UrgenciasEpisodioService Urgencias);

    private async Task<Montaje> MontarAsync()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, TimeProvider.System, s.Episodios, s.Ubicaciones, s.Consecutivos,
            new AlertaClinicaService(s.Factory, tenant, audit, TimeProvider.System), politicas);
        return new Montaje(s, urg);
    }

    private static LlegadaCmd Llegada(Guid suc, Guid unidad, Guid paciente) =>
        new(null, suc, unidad, paciente, false, null, "Dolor abdominal", MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null);

    /// <summary>Llegada, box, inicio de atencion y el hijo de hospitalizacion en Planned (lo abre la Capa 9 al pedir cama).</summary>
    private async Task<(Guid Ep, Guid Box, EpisodioDto Hijo)> EnEsperaDeCamaAsync(Montaje m, Guid suc, Guid unidad, Guid box, Guid paciente)
    {
        Guid medico;
        await using (var c0 = fx.NewContext(m.S.TenantId))
        {
            var p = new Profesional { TenantId = m.S.TenantId, NumeroDocumento = "PGC1" + Guid.NewGuid().ToString("N")[..6], NombreCompleto = "MEDICO PG" };
            c0.Profesionales.Add(p);
            await c0.SaveChangesAsync();
            medico = p.Id;
        }
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(Llegada(suc, unidad, paciente))).Episodio.Id;
        await m.Urgencias.UbicarAsync(new UbicarCmd(ep, box, null));
        await m.Urgencias.IniciarAtencionAsync(ep, medico, true);
        var hijo = await m.S.Episodios.AbrirAsync(new AbrirEpisodioCmd(paciente, EpisodioTipo.Hospitalizacion, suc, EpisodioEstado.Planned,
            EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, ep, null, false, null, null, null));
        return (ep, box, hijo);
    }

    [Fact]
    public async Task Ingreso_a_cama_en_la_transaccion_del_llamador_revierte_o_confirma()
    {
        var m = await MontarAsync();
        var (suc, unidad, boxes, pac) = await fx.SembrarAsync(m.S, 1);
        var (ep, box, hijo) = await EnEsperaDeCamaAsync(m, suc, unidad, boxes[0], pac[0]);

        await using (var db = fx.NewContext(m.S.TenantId))
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await m.Urgencias.CerrarPorIngresoAsync(db, ep, hijo.Id, null);
            await tx.RollbackAsync();
        }
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            Assert.Equal(EpisodioEstado.InProgress, (await c.Episodios.FirstAsync(e => e.Id == ep)).Estado);
            Assert.Equal(LocationEstado.Ocupada, (await c.Locations.FirstAsync(l => l.Id == box)).Estado);
            Assert.Equal(0, await c.SuperAdminAuditLogs.CountAsync(a => a.EntityId == ep
                && (a.ActionName == "urgencias.cerrar" || a.ActionName == "urgencias.cerrar_ingreso_cama" || a.ActionName == "episodio.cerrar")));
        }

        await using (var db = fx.NewContext(m.S.TenantId))
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await m.Urgencias.CerrarPorIngresoAsync(db, ep, hijo.Id, null);
            await tx.CommitAsync();
        }
        await using var v = fx.NewContext(m.S.TenantId);
        var e = await v.Episodios.FirstAsync(x => x.Id == ep);
        Assert.Equal(EpisodioEstado.Finished, e.Estado);
        Assert.Equal(EpisodioTipoEgreso.Hospitalizacion, e.TipoEgreso);
        Assert.Equal(hijo.Numero, e.DestinoEgreso);
        Assert.Equal(EpisodioEstado.Planned, (await v.Episodios.FirstAsync(x => x.Id == hijo.Id)).Estado);
        Assert.Equal(LocationEstado.Limpieza, (await v.Locations.FirstAsync(l => l.Id == box)).Estado);
        foreach (var accion in new[] { "urgencias.cerrar", "urgencias.cerrar_ingreso_cama", "episodio.cerrar" })
            Assert.Equal(1, await v.SuperAdminAuditLogs.CountAsync(a => a.ActionName == accion && a.EntityId == ep));
    }

    [Fact]
    public async Task Sin_transaccion_del_llamador_rechaza_y_no_toca_nada()
    {
        var m = await MontarAsync();
        var (suc, unidad, boxes, pac) = await fx.SembrarAsync(m.S, 1);
        var (ep, box, hijo) = await EnEsperaDeCamaAsync(m, suc, unidad, boxes[0], pac[0]);

        await using (var db = fx.NewContext(m.S.TenantId))
        {
            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.Urgencias.CerrarPorIngresoAsync(db, ep, hijo.Id, null));
            Assert.Equal("Se requiere una transaccion abierta por el llamador.", ex.Message);
        }
        await using var v = fx.NewContext(m.S.TenantId);
        Assert.Equal(EpisodioEstado.InProgress, (await v.Episodios.FirstAsync(e => e.Id == ep)).Estado);
        Assert.Equal(LocationEstado.Ocupada, (await v.Locations.FirstAsync(l => l.Id == box)).Estado);
    }
}
