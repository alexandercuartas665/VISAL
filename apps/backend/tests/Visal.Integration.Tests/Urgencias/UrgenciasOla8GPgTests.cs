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
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 cierre de la Ola 8, 8G sobre Postgres 16 real: el triaje abreviado se registra en su transaccion (Tipo 3 en la
/// columna entera, color en jsonb), la Lista lo lee de vuelta, y cerrar el Desastre crea la alerta "triaje completo
/// pendiente" en la misma transaccion del cierre (una por episodio).
/// </summary>
public sealed class UrgenciasOla8GPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Inicio = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private const string Definicion = """
{"niveles":[{"nivel":1,"nombre":"Reanimacion","color":"#dc2626","tiempoObjetivoMin":0,"reevaluacionCadaMin":0},
{"nivel":2,"nombre":"Emergencia","color":"#ea580c","tiempoObjetivoMin":15,"reevaluacionCadaMin":15},
{"nivel":3,"nombre":"Urgencia","color":"#ca8a04","tiempoObjetivoMin":30,"reevaluacionCadaMin":30},
{"nivel":4,"nombre":"Menos urgente","color":"#16a34a","tiempoObjetivoMin":60,"reevaluacionCadaMin":60},
{"nivel":5,"nombre":"No urgente","color":"#2563eb","tiempoObjetivoMin":120,"reevaluacionCadaMin":120}],
"reglas":[{"id":"R90","nivel":5,"cuando":{"default":true},"etiqueta":"Sin discriminador"}],
"modoResolucion":"nivelMasUrgente","camposObligatorios":["fc"]}
""";

    [Fact]
    public async Task Abreviado_y_fin_del_Desastre_en_transacciones_reales()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var alertas = new AlertaClinicaService(s.Factory, tenant, audit, TimeProvider.System);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, TimeProvider.System, s.Episodios, s.Ubicaciones, s.Consecutivos, alertas, politicas);
        var protocolos = new ProtocoloTriajeService(s.Factory, tenant, audit, TimeProvider.System, aprobacion, politicas);
        var triaje = new TriajeService(s.Factory, tenant, audit, TimeProvider.System, s.Episodios, protocolos, politicas, alertas);
        var codigos = new CodigoActivacionService(s.Factory, tenant, audit, TimeProvider.System, politicas, alertas, s.Ubicaciones,
            NotificadorCodigoNulo.Instancia, NullLogger<CodigoActivacionService>.Instance);
        var (suc, unidad, _, pac) = await fx.SembrarAsync(s, 2);
        Guid prot, prof;
        await using (var ctx = fx.NewContext(s.TenantId))
        {
            var f = new FormDefinition { TenantId = s.TenantId, Codigo = "TRIAJE-PG8G", Nombre = "Triaje", Tipo = "TRIAJE" };
            ctx.FormDefinitions.Add(f);
            var p = new ProtocoloTriajeVersion
            {
                TenantId = s.TenantId, SucursalId = suc, Codigo = "SET", Version = 1, Nombre = "SET", Poblacion = PoblacionTriaje.General,
                FormDefinitionId = f.Id, DefinicionJson = Definicion, Estado = ProtocoloEstado.Activo, AprobadoEn = Inicio,
            };
            ctx.ProtocolosTriajeVersion.Add(p);
            var pr = new Profesional { TenantId = s.TenantId, NumeroDocumento = Guid.NewGuid().ToString("N")[..10], NombreCompleto = "ENFERMERA TRIAJE" };
            ctx.Profesionales.Add(pr);
            ctx.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = s.TenantId, Codigo = UrgenciasEpisodioService.CodigoDesastre, Nombre = "DESASTRE", RequiereEpisodio = false, Activo = true,
            });
            await ctx.SaveChangesAsync();
            prot = p.Id;
            prof = pr.Id;
        }
        var desastre = await codigos.ActivarUnidadAsync(unidad, UrgenciasEpisodioService.CodigoDesastre, AlertaModulo.Urgencias,
            UrgenciasAlertaTipos.CodigoActivado, "Bus accidentado", true);
        LlegadaCmd Llegada(Guid p) => new(null, suc, unidad, p, false, null, "Trauma", MecanismoLlegada.AmbulanciaBasica, null, null, null, null, false, false, null);
        var ep = (await urg.RegistrarLlegadaAsync(Llegada(pac[0]))).Episodio.Id;
        var otro = (await urg.RegistrarLlegadaAsync(Llegada(pac[1]))).Episodio.Id;

        Assert.True(await triaje.AbreviadoDisponibleAsync(ep));
        var t = await triaje.RegistrarAbreviadoAsync(new RegistrarAbreviadoCmd(ep, prot, ColorAbreviado.Amarillo, "Herida", prof, null), true);
        await triaje.RegistrarAbreviadoAsync(new RegistrarAbreviadoCmd(otro, prot, ColorAbreviado.Negro, null, prof, null), true);
        Assert.Equal(ColorAbreviado.Amarillo, TriajeAbreviado.Leer(t.Tipo, t.RespuestasJson));   // jsonb leido de vuelta
        var lista = (await urg.ListarAsync(new UrgenciasFiltro(null, unidad, null, null, null, null, null, null))).Items;
        Assert.Equal(ColorAbreviado.Amarillo, lista.Single(x => x.Episodio.Id == ep).Nivel!.Abreviado);
        Assert.Equal(3, lista.Single(x => x.Episodio.Id == ep).Nivel!.NivelFinal);

        await codigos.CerrarAsync(desastre.Id, "Evento controlado", null, EpisodiosPgFixture.Actor, true);

        await using var v = fx.NewContext(s.TenantId);
        Assert.Equal(3, await v.Triajes.Where(x => x.Id == t.Id).Select(x => (int)x.Tipo).FirstAsync());
        Assert.Equal(EpisodioEstado.Triaged, (await v.Episodios.FirstAsync(e => e.Id == ep)).Estado);
        var pendientes = await v.AlertasClinicas.Where(a => a.Tipo == UrgenciasAlertaTipos.TriajeCompletoPendiente).ToListAsync();
        Assert.Equal(2, pendientes.Count);
        Assert.Single(pendientes, a => a.EpisodioId == ep && a.Titulo.EndsWith("(abreviado AMARILLO)"));
        Assert.Single(pendientes, a => a.EpisodioId == otro && a.Titulo.EndsWith("(abreviado NEGRO)"));
        Assert.Equal(1, await v.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.triaje.abreviado" && a.EntityId == t.Id));
    }
}
