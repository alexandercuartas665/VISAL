using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8E sobre Postgres 16 real (R1, R4, R10): la tabla triaje_muestras_concordancia con su indice unico y sus FK
/// Restrict, el aislamiento con un segundo tenant (L10: B no ve, no evalua ni cuenta las muestras de A) y la carrera de
/// dos registros sobre la misma muestra (update condicionado a nivel_ciego IS NULL: gana uno).
/// </summary>
public sealed class UrgenciasOla8EPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Llegada = new(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);   // 09:00 en Colombia
    private static readonly DateOnly Dia = new(2026, 12, 4);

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

    private sealed class AuditorNulo : IClinicalReadAuditor
    {
        public int Lecturas;
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) { Interlocked.Increment(ref Lecturas); return Task.CompletedTask; }
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed record Montaje(Guid TenantId, Guid Unidad, List<(Guid Episodio, Guid Triaje)> Episodios, TriajeConcordanciaService Svc,
        UrgenciasKpiService Kpi, AuditorNulo Auditor);

    private async Task<Montaje> MontarAsync(int episodios)
    {
        var reloj = new Reloj(new DateTimeOffset(2026, 12, 6, 15, 0, 0, TimeSpan.Zero));
        var s = fx.Para(await fx.NuevoTenantAsync(), reloj);
        var tenant = new Tenant(s.TenantId);
        var (suc, unidad, _, pacientes) = await fx.SembrarAsync(s, 1);
        var lista = new List<(Guid, Guid)>();
        await using (var c = fx.NewContext(s.TenantId))
        {
            var enf = new Profesional { TenantId = s.TenantId, NumeroDocumento = "8E-ENF", NombreCompleto = "ENFERMERA 8E" };
            var form = new FormDefinition { TenantId = s.TenantId, Codigo = "TRIAJE-8E", Nombre = "Triaje", Tipo = "TRIAJE" };
            var prot = new ProtocoloTriajeVersion
            {
                TenantId = s.TenantId, SucursalId = suc, Codigo = "SET", Version = 1, Nombre = "SET", Poblacion = PoblacionTriaje.General,
                FormDefinitionId = form.Id, DefinicionJson = "{}", Estado = ProtocoloEstado.Activo, AprobadoEn = Llegada.AddDays(-30),
            };
            c.AddRange(enf, form, prot);
            for (var i = 0; i < episodios; i++)
            {
                var ep = new Episodio
                {
                    TenantId = s.TenantId, PacienteId = pacientes[0], Tipo = EpisodioTipo.Urgencias, SucursalId = suc, UnidadActualId = unidad,
                    Estado = EpisodioEstado.Finished, Prioridad = EpisodioPrioridad.Urgente, TipoIngreso = EpisodioTipoIngreso.Urgencias,
                    FechaInicio = Llegada, FechaFin = Llegada.AddHours(3), TipoEgreso = EpisodioTipoEgreso.AltaMedica,
                    Numero = "URG-8E-" + Guid.NewGuid().ToString("N")[..8],
                };
                var t = new Triaje
                {
                    TenantId = s.TenantId, EpisodioId = ep.Id, ProtocoloVersionId = prot.Id, Secuencia = 1, Tipo = TriajeTipo.Inicial,
                    NivelCalculado = 1 + i % 5, NivelFinal = 1 + i % 5, ProfesionalId = enf.Id, OcurridoEn = Llegada.AddMinutes(5), TiempoObjetivoMin = 30,
                };
                c.Add(ep);
                c.Add(new UrgenciasIngreso { TenantId = s.TenantId, EpisodioId = ep.Id, MecanismoLlegada = MecanismoLlegada.Espontaneo, LlegadaEn = Llegada });
                c.Add(t);
                lista.Add((ep.Id, t.Id));
            }
            await c.SaveChangesAsync();
        }
        var audit = new AuditWriter(s.Factory.Create());
        var auditor = new AuditorNulo();
        var svc = new TriajeConcordanciaService(s.Factory, tenant, audit, reloj, auditor);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, reloj);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, reloj, s.Episodios, s.Ubicaciones, s.Consecutivos,
            new AlertaClinicaService(s.Factory, tenant, audit, reloj), politicas);
        var kpi = new UrgenciasKpiService(s.Factory, tenant, reloj, new MemoryCache(new MemoryCacheOptions()), politicas, urg, auditor);
        return new Montaje(s.TenantId, unidad, lista, svc, kpi, auditor);
    }

    [Fact]
    public async Task R1_indice_unico_por_triaje_FK_Restrict_y_nivel_original_solo_al_registrar()
    {
        var m = await MontarAsync(2);
        Assert.Equal(2, (await m.Svc.GenerarMuestraAsync(m.Unidad, Dia, Dia, 10, true)).Creadas);
        await using (var c = fx.NewContext(m.TenantId))
        {
            Assert.All(await c.TriajeMuestrasConcordancia.AsNoTracking().ToListAsync(), x => Assert.Null(x.NivelOriginal));
            var una = await c.TriajeMuestrasConcordancia.AsNoTracking().FirstAsync();
            c.TriajeMuestrasConcordancia.Add(new TriajeMuestraConcordancia
            {
                TenantId = m.TenantId, EpisodioId = una.EpisodioId, TriajeId = una.TriajeId, UnidadLocationId = m.Unidad,
                MuestreadaEn = DateTimeOffset.UtcNow, MuestreadaPorUsuarioId = EpisodiosPgFixture.Actor,
            });
            var dup = await Assert.ThrowsAsync<DbUpdateException>(() => c.SaveChangesAsync());
            Assert.Contains("ux_triaje_muestras_concordancia_triaje", dup.InnerException?.Message ?? dup.Message);
        }
        await using (var c = fx.NewContext(m.TenantId))
        {
            c.Triajes.Remove(await c.Triajes.FirstAsync(t => t.Id == m.Episodios[0].Triaje));
            var fk = await Assert.ThrowsAsync<DbUpdateException>(() => c.SaveChangesAsync());
            Assert.Contains("fk_triaje_muestras_concordancia_triajes_triaje_id", fk.InnerException?.Message ?? fk.Message);
        }
        var id = (await m.Svc.PanelAsync(m.Unidad, true)).Pendientes[0].Id;
        await m.Svc.RegistrarAsync(id, 4, true);
        await using (var c = fx.NewContext(m.TenantId))
        {
            var x = await c.TriajeMuestrasConcordancia.AsNoTracking().SingleAsync(z => z.Id == id);
            var original = await c.Triajes.AsNoTracking().Where(t => t.Id == x.TriajeId).Select(t => t.NivelFinal).SingleAsync();
            Assert.Equal((4, original), (x.NivelCiego!.Value, x.NivelOriginal!.Value));
            Assert.Equal(1, await c.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.kappa_evaluar" && a.EntityId == id));
        }
    }

    [Fact]
    public async Task L10_aislamiento_el_tenant_B_no_ve_no_evalua_ni_cuenta_las_muestras_de_A()
    {
        var a = await MontarAsync(3);
        var b = await MontarAsync(1);
        await a.Svc.GenerarMuestraAsync(a.Unidad, Dia, Dia, 10, true);
        var ids = (await a.Svc.PanelAsync(a.Unidad, true)).Pendientes.Select(p => p.Id).ToList();
        await a.Svc.RegistrarAsync(ids[0], 2, true);

        await using (var c = fx.NewContext(b.TenantId))
            Assert.Empty(await c.TriajeMuestrasConcordancia.AsNoTracking().ToListAsync());
        Assert.Empty((await b.Svc.PanelAsync(a.Unidad, true)).Pendientes);
        Assert.Equal(TriajeConcordanciaService.MsgNoExiste,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => b.Svc.ParaEvaluarAsync(ids[1], true))).Message);
        Assert.Equal(TriajeConcordanciaService.MsgNoExiste,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => b.Svc.RegistrarAsync(ids[1], 3, true))).Message);
        Assert.Equal(TriajeConcordanciaService.MsgNoExiste,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => b.Svc.DescartarAsync(ids[1], "intento", true))).Message);
        Assert.Equal(0, b.Auditor.Lecturas);

        // El kappa de B no cuenta las muestras de A; el de A si.
        var kb = (await b.Kpi.GetResumenAsync(b.Unidad, Dia, Dia, true, true)).Calidad.Concordancia!;
        Assert.Equal((0, 0), (kb.Kappa.N, kb.Pendientes));
        var ka = (await a.Kpi.GetResumenAsync(a.Unidad, Dia, Dia, true, true)).Calidad.Concordancia!;
        Assert.Equal((1, 2), (ka.Kappa.N, ka.Pendientes));
        await using (var c = fx.NewContext(a.TenantId))
            Assert.Null((await c.TriajeMuestrasConcordancia.AsNoTracking().SingleAsync(x => x.Id == ids[1])).NivelCiego);
    }

    [Fact]
    public async Task R4_carrera_de_dos_registros_sobre_la_misma_muestra_gana_uno()
    {
        var m = await MontarAsync(1);
        await m.Svc.GenerarMuestraAsync(m.Unidad, Dia, Dia, 1, true);
        var id = (await m.Svc.PanelAsync(m.Unidad, true)).Pendientes.Single().Id;

        using var salida = new Barrier(2);
        async Task<(bool Ok, string? Error, int Nivel)> Intento(int nivel)
        {
            await Task.Yield();
            salida.SignalAndWait(TimeSpan.FromSeconds(10));
            try { await m.Svc.RegistrarAsync(id, nivel, true); return (true, null, nivel); }
            catch (InvalidOperationException ex) { return (false, ex.Message, nivel); }
        }
        var r = await Task.WhenAll(Task.Run(() => Intento(2)), Task.Run(() => Intento(4)));

        var ganador = Assert.Single(r, x => x.Ok);
        var perdedor = Assert.Single(r, x => !x.Ok);
        Assert.Equal(TriajeConcordanciaService.MsgYaEvaluada, perdedor.Error);
        await using var c = fx.NewContext(m.TenantId);
        Assert.Equal(ganador.Nivel, (await c.TriajeMuestrasConcordancia.AsNoTracking().SingleAsync(x => x.Id == id)).NivelCiego);
        Assert.Equal(1, await c.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.kappa_evaluar" && a.EntityId == id));
    }
}
