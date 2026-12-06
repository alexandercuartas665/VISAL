using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// Capa 8 Ola 8B-1 (IMP-34, revision nivel4 N2/N4): el codigo de segunda persona se consume en la transaccion del
/// llamador en Postgres real (migracion AddAutorizacionTokenOperacion aplicada por la fixture). Confirmar deja el uso
/// con su referencia; revertir deja el codigo Activo; otro tenant no lo encuentra.
/// </summary>
public sealed class AutorizacionOperacionPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private const string Negra = AutorizacionOperaciones.UrgenciasSaturacionNegra;
    private static readonly Guid Generador = Guid.Parse("c3333333-3333-3333-3333-333333333333");
    private static readonly Guid Consumidor = Guid.Parse("d4444444-4444-4444-4444-444444444444");

    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; set; } = tenantId;
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private AutorizacionTokenService Svc(EpisodiosPgFixture.Servicios s) =>
        new(s.Factory, new Tenant(s.TenantId), new AuditWriter(s.Factory.Create()), TimeProvider.System);

    [Fact]
    public async Task Consumir_en_la_transaccion_del_llamador_confirma_o_revierte()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var svc = Svc(s);
        var revertido = await svc.GenerarAsync("Aval", "DIRECTORA", Generador, Negra, tienePermisoOperacion: true);
        var confirmado = await svc.GenerarAsync("Aval", "DIRECTORA", Generador, Negra, tienePermisoOperacion: true);
        var referencia = Guid.NewGuid();

        await using (var db = fx.NewContext(s.TenantId))
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var r = await svc.ConsumirParaOperacionAsync(db, revertido, Negra, Guid.NewGuid(), null, Consumidor, "MEDICO");
            Assert.True(r.Ok, r.Mensaje);
            await db.SaveChangesAsync();
            await tx.RollbackAsync();
        }
        await using (var db = fx.NewContext(s.TenantId))
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var r = await svc.ConsumirParaOperacionAsync(db, confirmado, Negra, referencia, null, Consumidor, "MEDICO");
            Assert.Equal(Generador, r.GeneradoPorUsuarioId);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }

        await using var c = fx.NewContext(s.TenantId);
        var tRev = await c.AutorizacionTokens.SingleAsync(t => t.Codigo == revertido);
        Assert.Equal(AutorizacionTokenEstado.Activo, tRev.Estado);
        Assert.Null(tRev.OperacionRef);
        var tConf = await c.AutorizacionTokens.SingleAsync(t => t.Codigo == confirmado);
        Assert.Equal(AutorizacionTokenEstado.Usado, tConf.Estado);
        Assert.Equal(referencia, tConf.OperacionRef);
        Assert.Equal(Negra, tConf.OperacionTipo);
        Assert.Equal(Generador, tConf.CreatedBy);
    }

    [Fact]
    public async Task Otro_tenant_no_encuentra_el_codigo()
    {
        var a = fx.Para(await fx.NuevoTenantAsync());
        var b = fx.Para(await fx.NuevoTenantAsync());
        var codigo = await Svc(a).GenerarAsync("Aval", "DIRECTORA", Generador, Negra, tienePermisoOperacion: true);

        await using (var db = fx.NewContext(b.TenantId))
        {
            var r = await Svc(b).ConsumirParaOperacionAsync(db, codigo, Negra, Guid.NewGuid(), null, Consumidor, "MEDICO");
            Assert.False(r.Ok);
            Assert.Equal("Codigo de autorizacion no encontrado.", r.Mensaje);
        }

        await using var c = fx.NewContext(a.TenantId);
        Assert.Equal(AutorizacionTokenEstado.Activo, (await c.AutorizacionTokens.SingleAsync(t => t.Codigo == codigo)).Estado);
    }
}
