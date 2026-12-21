using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-143: sumar servicios tarde a una asignacion ya guardada. Entran al mismo lote (y al
/// mismo paquete, sin valor pactado) con la autorizacion y el PDF de esa asignacion.
/// </summary>
public sealed class AgregarALoteExistenteTests
{
    private static readonly Guid Tenant = Guid.Parse("14314314-1431-4314-8143-143143143143");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class ContadorAudit : IAuditWriter
    {
        public List<string> Acciones { get; } = new();
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Acciones.Add(actionName);
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Acciones.Add(actionName);
    }

    private static (VisalDbContext ctx, AsignacionService svc, ContadorAudit audit) Nuevo(string? bd = null, Guid? tenant = null)
    {
        var tc = new FakeTenantContext { TenantId = tenant ?? Tenant };
        var ctx = new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(bd ?? Guid.NewGuid().ToString())
                .AddInterceptors(new AuditableTenantInterceptor(tc, TimeProvider.System))
                .Options,
            tc);
        var audit = new ContadorAudit();
        return (ctx, new AsignacionService(tc, audit, new TestDbContextFactory(ctx, tc)), audit);
    }

    private static AsignacionItemRequest Item(string nombre, Guid? instancia = null, string? paquete = null,
        decimal? valor = null, string aut = "AUT-1", Guid? servicioId = null) =>
        new((servicioId ?? Guid.NewGuid()).ToString(), nombre, "TERAPIA", "TERAPIA", 4, aut,
            2026, 12, 12, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31), null, null,
            instancia, paquete, valor, "02", "Derivado de consulta externa");

    private static async Task<Paciente> SembrarPaciente(VisalDbContext ctx)
    {
        var pac = new Paciente { TenantId = Tenant, NumeroDocumento = "143", NombreCompleto = "PACIENTE LOTE" };
        ctx.Add(pac);
        await ctx.SaveChangesAsync();
        return pac;
    }

    private static async Task<Asignacion> SembrarPaquete(VisalDbContext ctx, AsignacionService svc, Guid pacId)
    {
        var inst = Guid.NewGuid();
        await svc.CrearLoteAsync(new CrearLoteRequest(pacId, "CT-1", "CALI", new[]
        {
            Item("VISITA", inst, "PQ-01", valor: 900000m),
            Item("TERAPIA FISICA", inst, "PQ-01"),
        }, PdfAutorizacionUrl: "/pdf/a.pdf", EsFolio: true, PdfAutorizacionHash: "h1"), Guid.NewGuid());
        return await ctx.Asignaciones.AsNoTracking().FirstAsync(a => a.NombreServicio == "TERAPIA FISICA");
    }

    [Fact]
    public async Task En_paquete_entra_al_mismo_lote_con_su_autorizacion_y_sin_valor()
    {
        var (ctx, svc, audit) = Nuevo();
        var pac = await SembrarPaciente(ctx);
        var destino = await SembrarPaquete(ctx, svc, pac.Id);

        // Aunque el cliente mande otra autorizacion, otra instancia y valor, manda el lote.
        var r = await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "OTRA SEDE",
            new[] { Item("ACIDO URICO", Guid.NewGuid(), "PQ-99", valor: 5m, aut: "AUT-2") },
            PdfAutorizacionUrl: "/pdf/b.pdf", AgregarAAsignacionId: destino.Id), Guid.NewGuid());

        Assert.Equal(destino.LoteId, r.LoteId);
        Assert.Equal(1, await ctx.AsignacionLotes.CountAsync());
        var nueva = await ctx.Asignaciones.AsNoTracking().SingleAsync(a => a.NombreServicio == "ACIDO URICO");
        Assert.Equal(destino.LoteId, nueva.LoteId);
        Assert.Equal(destino.PaqueteInstanciaId, nueva.PaqueteInstanciaId);
        Assert.Equal("PQ-01", nueva.PaqueteCodigo);
        Assert.True(nueva.EsAdicionalPaquete);
        Assert.Null(nueva.PaqueteValorPactado);
        Assert.Equal("AUT-1", nueva.CodigoAutorizacion);
        Assert.Equal("/pdf/a.pdf", nueva.PdfAutorizacionUrl);
        Assert.Equal("CALI", nueva.Sucursal);
        Assert.True(nueva.EsFolio);
        Assert.Equal(AsignacionEstado.Pendiente, nueva.Estado);
        Assert.Equal(900000m, await ctx.Asignaciones.SumAsync(a => a.PaqueteValorPactado));
        Assert.Contains("Asignacion.AgregadaALote", audit.Acciones);
    }

    [Fact]
    public async Task Servicio_del_propio_paquete_no_queda_como_adicional()
    {
        var (ctx, svc, _) = Nuevo();
        var pac = await SembrarPaciente(ctx);
        var destino = await SembrarPaquete(ctx, svc, pac.Id);
        var paquete = new Paquete { TenantId = Tenant, Codigo = "PQ-01", Nombre = "CRONICO" };
        var servicio = new ServicioContrato { TenantId = Tenant, ContratoId = Guid.NewGuid(), CodigoServicio = "890101d", PaqueteId = paquete.Id };
        ctx.AddRange(paquete, servicio);
        await ctx.SaveChangesAsync();

        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI",
            new[] { Item("OTRA VISITA", servicioId: servicio.Id) }, AgregarAAsignacionId: destino.Id), Guid.NewGuid());

        var nueva = await ctx.Asignaciones.AsNoTracking().SingleAsync(a => a.NombreServicio == "OTRA VISITA");
        Assert.False(nueva.EsAdicionalPaquete);
        Assert.Equal(destino.PaqueteInstanciaId, nueva.PaqueteInstanciaId);
        Assert.Equal("890101", nueva.CodigoRips);
    }

    [Fact]
    public async Task Se_permite_aunque_coordinacion_ya_lo_haya_tomado_pero_no_cerrado()
    {
        var (ctx, svc, _) = Nuevo();
        var pac = await SembrarPaciente(ctx);
        var destino = await SembrarPaquete(ctx, svc, pac.Id);
        var fila = await ctx.Asignaciones.FirstAsync(a => a.Id == destino.Id);
        fila.Estado = AsignacionEstado.Asignado;
        await ctx.SaveChangesAsync();
        var req = new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[] { Item("TARDIO") }, AgregarAAsignacionId: destino.Id);

        await svc.CrearLoteAsync(req, Guid.NewGuid());
        Assert.Equal(3, await ctx.Asignaciones.CountAsync());

        fila = await ctx.Asignaciones.FirstAsync(a => a.Id == destino.Id);
        fila.Estado = AsignacionEstado.Cerrado;
        await ctx.SaveChangesAsync();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.CrearLoteAsync(req, Guid.NewGuid()));
        Assert.Contains("cerrada", ex.Message);
        Assert.Equal(3, await ctx.Asignaciones.CountAsync());
    }

    [Fact]
    public async Task En_suelta_entra_a_su_lote_y_rechaza_servicio_de_paquete()
    {
        var (ctx, svc, _) = Nuevo();
        var pac = await SembrarPaciente(ctx);
        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[] { Item("CONSULTA", aut: "AUT-7") }), Guid.NewGuid());
        var destino = await ctx.Asignaciones.AsNoTracking().SingleAsync();

        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[] { Item("CONTROL") },
            AgregarAAsignacionId: destino.Id), Guid.NewGuid());
        var nueva = await ctx.Asignaciones.AsNoTracking().SingleAsync(a => a.NombreServicio == "CONTROL");
        Assert.Equal(destino.LoteId, nueva.LoteId);
        Assert.Equal("AUT-7", nueva.CodigoAutorizacion);
        Assert.Null(nueva.PaqueteInstanciaId);
        Assert.False(nueva.EsAdicionalPaquete);

        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI",
            new[] { Item("DE PAQUETE", Guid.NewGuid(), "PQ-01") }, AgregarAAsignacionId: destino.Id), Guid.NewGuid()));
    }

    [Fact]
    public async Task Rechaza_otro_contrato_otro_paciente_y_otra_agencia()
    {
        var bd = Guid.NewGuid().ToString();
        var (ctx, svc, _) = Nuevo(bd);
        var pac = await SembrarPaciente(ctx);
        var otro = await SembrarPaciente(ctx);
        var destino = await SembrarPaquete(ctx, svc, pac.Id);

        Task Intento(AsignacionService s, Guid paciente, string contrato) => s.CrearLoteAsync(new CrearLoteRequest(
            paciente, contrato, "CALI", new[] { Item("X") }, AgregarAAsignacionId: destino.Id), Guid.NewGuid());

        await Assert.ThrowsAsync<InvalidOperationException>(() => Intento(svc, pac.Id, "CT-2"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Intento(svc, otro.Id, "CT-1"));
        var (_, ajeno, _) = Nuevo(bd, Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Intento(ajeno, pac.Id, "CT-1"));
        Assert.Equal(2, await ctx.Asignaciones.CountAsync());
    }

    [Fact]
    public async Task Historico_trae_los_lotes_completos()
    {
        var (ctx, svc, _) = Nuevo();
        var pac = await SembrarPaciente(ctx);
        await SembrarPaquete(ctx, svc, pac.Id);
        await Task.Delay(20);
        await svc.CrearLoteAsync(new CrearLoteRequest(pac.Id, "CT-1", "CALI", new[] { Item("CONSULTA") }), Guid.NewGuid());

        Assert.Equal("CONSULTA", Assert.Single(await svc.UltimasAsignacionesAsync(pac.Id, 1)).NombreServicio);
        var todos = await svc.UltimasAsignacionesAsync(pac.Id, 2);
        Assert.Equal(3, todos.Count);
        Assert.Equal(2, todos.Count(x => x.PaqueteCodigo == "PQ-01"));
    }
}
