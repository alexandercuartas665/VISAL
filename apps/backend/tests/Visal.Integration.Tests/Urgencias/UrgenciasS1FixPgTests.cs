using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 S1-fix H-S1-2 sobre Postgres 16 real (W6): el historial de alertas de la unidad del panel de Saturacion lista
/// solo alertas SIN episodio de esa unidad y de la entidad activa (filtro de tenant), de las ultimas 24 h, recientes
/// primero, con el tope de filas, y con quien la acuso.
/// </summary>
public sealed class UrgenciasS1FixPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Ahora = new(2026, 12, 7, 20, 0, 0, TimeSpan.Zero);

    private sealed class Reloj(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private static AlertaClinica Unidad(Guid tenant, Guid unidad, string titulo, DateTimeOffset creada) => new()
    {
        TenantId = tenant, Modulo = AlertaModulo.Urgencias, Tipo = UrgenciasAlertaTipos.SaturacionCambio, Severidad = AlertaSeveridad.Critica,
        Titulo = titulo, UnidadLocationId = unidad, CreadaEn = creada,
    };

    [Fact]
    public async Task H_S1_2_historial_de_alertas_de_la_unidad_aislado_por_tenant_y_unidad_con_acuse_y_tope()
    {
        var reloj = new Reloj(Ahora);
        var s = fx.Para(await fx.NuevoTenantAsync(), reloj);
        var otro = fx.Para(await fx.NuevoTenantAsync(), reloj);
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var alertas = new AlertaClinicaService(s.Factory, tenant, audit, reloj);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, reloj);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var saturacion = new SaturacionService(s.Factory, tenant, audit, reloj, politicas, alertas);

        var (suc, unidad, _, pac) = await fx.SembrarAsync(s, 1);
        var unidad2 = (await s.Locations.GuardarAsync(new GuardarLocationCmd(null, await s.Locations.AsegurarSedeAsync(suc), LocationNivel.Unidad,
            "Urgencias 2", "URG2", null, LocationServicio.Urgencias, null, null, null, false, 2))).Id;
        var (_, unidadOtro, _, _) = await fx.SembrarAsync(otro, 1);
        var episodio = (await s.AbrirAsync(pac[0], suc)).Id;

        var acusador = Guid.NewGuid();
        Guid acusada;
        await using (var c = fx.NewContext(null))
        {
            c.PlatformUsers.Add(new PlatformUser { Id = acusador, Email = acusador.ToString("N")[..8] + "@visal.test", DisplayName = "COORDINADORA S1" });
            await c.SaveChangesAsync();
        }
        await using (var c = fx.NewContext(s.TenantId))
        {
            var a = Unidad(s.TenantId, unidad, "Saturacion Negra en Urgencias", Ahora.AddHours(-2));
            a.Estado = AlertaEstado.Acusada; a.AcusadaEn = Ahora.AddHours(-1); a.AcusadaPorUsuarioId = acusador; a.AcuseNota = "Enterada, se abre expansion";
            c.AlertasClinicas.Add(a);
            c.AlertasClinicas.Add(Unidad(s.TenantId, unidad, "Vieja", Ahora.AddHours(-25)));                    // fuera de las 24 h
            c.AlertasClinicas.Add(Unidad(s.TenantId, unidad2, "Otra unidad", Ahora.AddHours(-1)));              // otra unidad
            var deEpisodio = Unidad(s.TenantId, unidad, "De episodio", Ahora.AddMinutes(-30));
            deEpisodio.EpisodioId = episodio;                                                                    // alerta de episodio
            c.AlertasClinicas.Add(deEpisodio);
            await c.SaveChangesAsync();
            acusada = a.Id;
        }
        await using (var c = fx.NewContext(otro.TenantId))
        {
            c.AlertasClinicas.Add(Unidad(otro.TenantId, unidadOtro, "Otro tenant", Ahora.AddHours(-1)));
            await c.SaveChangesAsync();
        }

        var lista = await saturacion.ListarAlertasUnidadAsync(unidad);
        var f = Assert.Single(lista);
        Assert.Equal((acusada, AlertaEstado.Acusada, "COORDINADORA S1", "Enterada, se abre expansion"),
            (f.Alerta.Id, f.Alerta.Estado, f.AcusadaPorNombre, f.Alerta.AcuseNota));
        Assert.Empty(await saturacion.ListarAlertasUnidadAsync(unidadOtro));   // la unidad del otro tenant no se ve desde este

        // Tope de filas y orden: recientes primero.
        await using (var c = fx.NewContext(s.TenantId))
        {
            for (var i = 0; i < SaturacionService.AlertasUnidadTope + 5; i++)
                c.AlertasClinicas.Add(Unidad(s.TenantId, unidad2, "Masiva " + i, Ahora.AddMinutes(-i - 1)));
            await c.SaveChangesAsync();
        }
        var masivas = await saturacion.ListarAlertasUnidadAsync(unidad2);
        Assert.Equal(SaturacionService.AlertasUnidadTope, masivas.Count);
        Assert.Equal("Masiva 0", masivas[0].Alerta.Titulo);
        Assert.Equal(masivas.Select(m => m.Alerta.CreadaEn).OrderByDescending(x => x), masivas.Select(m => m.Alerta.CreadaEn));
    }
}
