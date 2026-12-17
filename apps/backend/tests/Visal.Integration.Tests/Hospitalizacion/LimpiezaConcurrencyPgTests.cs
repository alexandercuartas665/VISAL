using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Hospitalizacion;

/// <summary>Capa 9 ola 5 sobre Postgres 16 real: dos operarios sobre la misma cama en limpieza; gana uno y la tarea es una.</summary>
public sealed class LimpiezaConcurrencyPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private const int Vueltas = 5;
    private static readonly HospitalizacionPermisos SoloLimpieza = new(false, false, false, false, false, false, false, false, false, false, Limpieza: true);

    private sealed class Tenant(Guid tenantId, Guid usuario) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId { get; } = usuario;
        public Guid? SucursalId => null;
    }

    private async Task<(TareaLimpiezaService A, TareaLimpiezaService B, EpisodiosPgFixture.Servicios S, Guid Unidad)> MontarAsync()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, _, _) = await fx.SembrarAsync(s, 0);
        TareaLimpiezaService Servicio(Guid usuario)
        {
            var tenant = new Tenant(s.TenantId, usuario);
            var audit = new AuditWriter(s.Factory.Create());
            var actual = new UsuarioTenantActual(s.Factory, tenant);
            var aprobacion = new AprobacionClinicaService(s.Factory, tenant, actual, new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
            var politicas = new HospitalizacionPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, TimeProvider.System, aprobacion, actual);
            var locations = new LocationService(s.Factory, tenant, audit, TimeProvider.System);
            return new TareaLimpiezaService(s.Factory, tenant, audit, TimeProvider.System, locations, new AlertaClinicaService(s.Factory, tenant, audit, TimeProvider.System), politicas);
        }
        var sede = await s.Locations.AsegurarSedeAsync(suc);
        var unidad = (await s.Locations.GuardarAsync(new GuardarLocationCmd(null, sede, LocationNivel.Unidad, "Piso 1", "HOS", null, LocationServicio.Hospitalizacion, null, null, null, false, 2))).Id;
        await using (var c = fx.NewContext(s.TenantId))
        {
            c.HospitalizacionPolicies.Add(new HospitalizacionPolicy { TenantId = s.TenantId, SucursalId = suc, HabilitadoProduccion = true });
            await c.SaveChangesAsync();
        }
        return (Servicio(Guid.NewGuid()), Servicio(Guid.NewGuid()), s, unidad);
    }

    private async Task<Guid> CamaEnLimpiezaAsync(EpisodiosPgFixture.Servicios s, Guid unidad, string codigo)
    {
        var cama = (await s.Locations.GuardarAsync(new GuardarLocationCmd(null, unidad, LocationNivel.Cama, codigo, codigo, null, null, null, null, null, false, 1))).Id;
        await using var c = fx.NewContext(s.TenantId);
        var l = await c.Locations.SingleAsync(x => x.Id == cama);
        (l.Estado, l.EstadoDesde) = (LocationEstado.Limpieza, DateTimeOffset.UtcNow);
        await c.SaveChangesAsync();
        return cama;
    }

    private static async Task GanaUnaAsync(params Func<Task>[] acciones)
    {
        var r = await Task.WhenAll(acciones.Select(a => Task.Run(async () =>
        {
            try { await a(); return (Exception?)null; }
            catch (Exception ex) { return ex; }
        })));
        Assert.All(r.OfType<Exception>(), ex => Assert.IsType<InvalidOperationException>(ex));
        Assert.Single(r, x => x is null);
    }

    [Fact]
    public async Task Dos_operarios_toman_la_misma_cama_y_gana_uno()
    {
        var (a, b, s, unidad) = await MontarAsync();
        for (var i = 0; i < Vueltas; i++)
        {
            var cama = await CamaEnLimpiezaAsync(s, unidad, "T" + i);

            await GanaUnaAsync(() => a.TomarAsync(cama, SoloLimpieza), () => b.TomarAsync(cama, SoloLimpieza));

            await using var c = fx.NewContext(s.TenantId);
            Assert.Equal(1, await c.TareasLimpieza.CountAsync(t => t.LocationId == cama));
        }
    }

    [Fact]
    public async Task Dos_operarios_terminan_la_misma_cama_y_queda_una_tarea_terminada()
    {
        var (a, b, s, unidad) = await MontarAsync();
        for (var i = 0; i < Vueltas; i++)
        {
            var cama = await CamaEnLimpiezaAsync(s, unidad, "F" + i);

            await GanaUnaAsync(() => a.TerminarAsync(new(cama, [], null), SoloLimpieza), () => b.TerminarAsync(new(cama, [], null), SoloLimpieza));

            await using var c = fx.NewContext(s.TenantId);
            Assert.Equal(TareaLimpiezaEstado.Terminada, (await c.TareasLimpieza.SingleAsync(t => t.LocationId == cama)).Estado);
            Assert.Equal(LocationEstado.Disponible, (await c.Locations.SingleAsync(l => l.Id == cama)).Estado);
        }
    }
}
