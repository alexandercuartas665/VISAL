using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Visal.Infrastructure.Persistence.Etl;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8D sobre Postgres 16 real (P9): la FK Restrict de los roles destino de la politica (no se borra un rol
/// referenciado), la reserva de un codigo que vence por su propio tiempo y deja el box Disponible, y el sembrado del
/// tenant nuevo (KPI de la seccion 15 y checklist 12.5) que pasa el validador.
/// </summary>
public sealed class UrgenciasOla8DPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Inicio = new(2026, 12, 6, 15, 0, 0, TimeSpan.Zero);

    private sealed class Reloj(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    [Fact]
    public async Task FK_Restrict_no_deja_borrar_un_rol_referenciado_por_la_politica()
    {
        var t = await fx.NuevoTenantAsync();
        Guid rolUsado, rolLibre;
        await using (var c = fx.NewContext(t))
        {
            var usado = new Rol { TenantId = t, Nombre = "TRABAJO SOCIAL" };
            var libre = new Rol { TenantId = t, Nombre = "SIN USO" };
            c.Roles.AddRange(usado, libre);
            await c.SaveChangesAsync();
            c.UrgenciasPolicies.Add(new UrgenciasPolicy { TenantId = t, RolTrabajoSocialId = usado.Id, RolPsiquiatriaId = usado.Id, RolCalidadId = usado.Id });
            await c.SaveChangesAsync();
            (rolUsado, rolLibre) = (usado.Id, libre.Id);
        }
        await using (var c = fx.NewContext(t))
        {
            c.Roles.Remove(await c.Roles.SingleAsync(r => r.Id == rolUsado));
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => c.SaveChangesAsync());
            Assert.Contains("fk_urgencias_policies_roles_rol_", ex.InnerException?.Message ?? ex.Message);
        }
        await using (var c = fx.NewContext(t))
        {
            c.Roles.Remove(await c.Roles.SingleAsync(r => r.Id == rolLibre));
            await c.SaveChangesAsync();
            Assert.True(await c.Roles.AnyAsync(r => r.Id == rolUsado));
        }
    }

    [Fact]
    public async Task U8_la_reserva_vence_por_su_tiempo_y_deja_el_box_Disponible()
    {
        var reloj = new Reloj(Inicio);
        var s = fx.Para(await fx.NuevoTenantAsync(), reloj);
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var alertas = new AlertaClinicaService(s.Factory, tenant, audit, reloj);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, reloj);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, reloj, s.Episodios, s.Ubicaciones, s.Consecutivos, alertas, politicas);
        var codigos = new CodigoActivacionService(s.Factory, tenant, audit, reloj, politicas, alertas, s.Ubicaciones,
            NotificadorCodigoNulo.Instancia, NullLogger<CodigoActivacionService>.Instance);
        var saturacion = new SaturacionService(s.Factory, tenant, audit, reloj, politicas, alertas);
        var venc = new UrgenciasVencimientosService(s.Factory, reloj, politicas, alertas, NullLogger<UrgenciasVencimientosService>.Instance,
            s.Ubicaciones, audit, tenant, saturacion);

        var (suc, unidad, boxes, pac) = await fx.SembrarAsync(s, 1);
        await using (var c = fx.NewContext(s.TenantId))
        {
            c.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = s.TenantId, Codigo = "Trauma", Nombre = "TRAUMA" });
            await c.SaveChangesAsync();
        }
        await politicas.SaveAsync(UrgenciasPolicyDto.Defaults(suc) with { ReservaTraumaMin = 10 });
        var pre = await urg.PrealertarAsync(new PrealertaCmd(suc, unidad, pac[0], false, "Moto", 30, MecanismoLlegada.AmbulanciaBasica, null, null, null));
        await codigos.ActivarAsync(new ActivarCodigoCmd(pre.Episodio.Id, "Trauma", boxes[0], AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true);

        reloj.Now = Inicio.AddMinutes(11);   // la prealerta (30 + 60) sigue en tiempo
        var r = await venc.ProcesarUnidadAsync(unidad);
        Assert.Equal((1, 0, 0), (r.ReservasVencidas, r.PrealertasSinLlegada, r.PasosConError));
        Assert.Equal(0, (await venc.ProcesarUnidadAsync(unidad)).ReservasVencidas);
        await using (var c = fx.NewContext(s.TenantId))
        {
            Assert.Equal(LocationEstado.Disponible, (await c.Locations.AsNoTracking().SingleAsync(l => l.Id == boxes[0])).Estado);
            Assert.Equal(EpisodioEstado.Planned, (await c.Episodios.AsNoTracking().SingleAsync(e => e.Id == pre.Episodio.Id)).Estado);
            Assert.Equal(1, await c.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.reserva_trauma_vencida" && a.EntityId == pre.Episodio.Id));
            var alerta = await c.AlertasClinicas.AsNoTracking().SingleAsync(a => a.EpisodioId == pre.Episodio.Id && a.Tipo == UrgenciasAlertaTipos.PrealertaSinLlegada);
            Assert.Contains("reservaLiberada", alerta.PayloadJson);
        }
    }

    [Fact]
    public async Task U7_U15_el_tenant_nuevo_nace_con_los_KPI_y_el_checklist_y_pasa_el_validador()
    {
        var t = await fx.NuevoTenantAsync();
        await using (var db = fx.NewContext(null))
        {
            await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedProtocolosTriaje.ScriptPara(t)));
            await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedProtocolosTriaje.ScriptPara(t)));   // idempotente
        }
        await using var c = fx.NewContext(t);
        var p = await c.UrgenciasPolicies.AsNoTracking().SingleAsync();
        Assert.Empty(UrgenciasPolicyValidator.Validar(p));

        using var kpi = JsonDocument.Parse(p.KpiUmbralesJson);
        var esperado = new Dictionary<string, (decimal Objetivo, decimal Alerta)>
        {
            ["llegadaTriajeP75Min"] = (10, 15), ["triajeMedicoAlertaPct"] = (0, 50), ["reevaluacionesATiempoPct"] = (95, 90),
            ["abandonoPct"] = (2, 5), ["ocupacionBoxP95Pct"] = (85, 95), ["reingreso72hPct"] = (3, 5), ["overridesDesviaciones"] = (2, 2),
            ["saturacionNegraMin"] = (0, 0), ["saturacionVerdePct"] = (90, 90), ["saturacionRojaPct"] = (2, 2),
            ["concordanciaKappa"] = (0.70m, 0.70m),   // Ola 8E (Q-8E-6, IMP-90 ampliada otra vez)
        };
        Assert.Equal(esperado.Keys.Order(), kpi.RootElement.EnumerateObject().Select(x => x.Name).Order());
        foreach (var (clave, (objetivo, alerta)) in esperado)
        {
            Assert.Equal(objetivo, kpi.RootElement.GetProperty(clave).GetProperty("objetivo").GetDecimal());
            Assert.Equal(alerta, kpi.RootElement.GetProperty(clave).GetProperty("alerta").GetDecimal());
        }

        var checklist = UrgenciasPolicyValidator.LeerSaturacionChecklist(p.SaturacionChecklistJson)!;
        Assert.Equal(new[] { "Amarilla", "Negra", "Roja" }, checklist.Keys.Order());
        Assert.Equal(new[] { "Alertar al coordinador de urgencias", "Revisar altas pendientes" }, checklist["Amarilla"]);
        Assert.Equal(new[] { "Suspender electivos de urgencias", "Activar refuerzo de personal" }, checklist["Roja"]);
        Assert.Equal(new[] { "Cerrar a ambulancias nuevas (con Direccion Medica)", "Desviar a hospital de red" }, checklist["Negra"]);
        Assert.Equal(ProtocoloEstado.Borrador, p.Estado);
        Assert.Null(p.ReservaTraumaMin);
        Assert.Null(p.CodigosWhatsAppDestinatariosJson);

        // La migracion (tenants existentes) no trae ni el checklist ni los KPI nuevos.
        Assert.DoesNotContain("saturacion_checklist_json", SeedProtocolosTriaje.Script);
        Assert.DoesNotContain("reevaluacionesATiempoPct", SeedProtocolosTriaje.Script);
    }
}
