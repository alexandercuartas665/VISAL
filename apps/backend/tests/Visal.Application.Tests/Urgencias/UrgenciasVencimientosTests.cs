using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 4A: pasos 1-6 del worker (doc 4 seccion 4) con reloj falso (KitClock), politica por sede (ninguna
/// constante en C#), idempotencia (URG-CA-04), trazabilidad vencida -> alerta -> escalamiento (URG-CA-03) y el ciclo
/// del worker (tenant con error no detiene al resto, apagado por defecto, C2).
/// </summary>
public sealed class UrgenciasVencimientosTests
{
    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Protocolo, Guid Profesional);

    private static async Task<Montaje> MontarAsync()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s);
        return new Montaje(k, s, u, b, k.Protocolo(s.Id), k.Profesional("ENFERMERA").Id);
    }

    private static List<AlertaClinica> DeTipo(Kit k, Guid ep, string tipo) => k.AlertasDb(ep).Where(a => a.Tipo == tipo).ToList();

    [Fact]
    public async Task Reevaluacion_vencida_crea_una_sola_alerta_y_queda_anclada()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));   // N3: 30 min

        m.K.Clock.Now = Kit.Ahora.AddMinutes(29);
        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).ReevaluacionesVencidas);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(31);
        var r = await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal((1, 0, 60), (r.ReevaluacionesVencidas, r.PasosConError, r.IntervaloSeg));
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);

        var a = Assert.Single(DeTipo(m.K, ep, UrgenciasAlertaTipos.ReevaluacionVencida));
        Assert.Equal(AlertaSeveridad.Advertencia, a.Severidad);   // N3 no es critico con NivelCriticoMax = 2
        var reev = m.K.ReevaluacionesDb(ep).Single();
        Assert.Equal((ReevaluacionEstado.Vencida, a.Id, Kit.Ahora.AddMinutes(31)), (reev.Estado, reev.AlertaId!.Value, reev.VencidaDetectadaEn!.Value));
        Assert.Equal((reev.Id, m.Unidad), (a.ReferenciaId!.Value, a.UnidadLocationId!.Value));
    }

    [Fact]
    public async Task Severidad_critica_segun_NivelCriticoMax_y_orden_de_la_politica_de_la_sede()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(spo2: 85));   // N2: 15 min
        m.K.Clock.Now = Kit.Ahora.AddMinutes(16);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal(AlertaSeveridad.Critica, DeTipo(m.K, ep, UrgenciasAlertaTipos.ReevaluacionVencida).Single().Severidad);

        // Misma situacion con la politica de la sede en NivelCriticoMax = 1: N2 ya no es critico.
        var m2 = await MontarAsync();
        await m2.K.PoliticaAsync(m2.Suc.Id, p => p with { NivelCriticoMax = 1 });
        var ep2 = await m2.K.LlegadoAsync(m2.Suc.Id, m2.Unidad);
        await m2.K.TriarAsync(ep2, m2.Protocolo, m2.Profesional, Kit.Respuestas(spo2: 85));
        m2.K.Clock.Now = Kit.Ahora.AddMinutes(16);
        await m2.K.Vencimientos.ProcesarUnidadAsync(m2.Unidad);
        Assert.Equal(AlertaSeveridad.Advertencia, DeTipo(m2.K, ep2, UrgenciasAlertaTipos.ReevaluacionVencida).Single().Severidad);
        Assert.Empty(DeTipo(m2.K, ep2, UrgenciasAlertaTipos.CriticoSinUbicacion));
        Assert.True(UrgenciasVencimientosService.EsCritico(4, UrgenciasPolicyDto.Defaults() with { OrdenNivelesAscendente = false, NivelCriticoMax = 4 }));
        Assert.False(UrgenciasVencimientosService.EsCritico(3, UrgenciasPolicyDto.Defaults() with { OrdenNivelesAscendente = false, NivelCriticoMax = 4 }));
    }

    [Fact]
    public async Task Critico_sin_ubicacion_usa_el_umbral_de_la_politica_de_cada_sede()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var cali = k.Sucursal("SCL", "CALI");
        var pal = k.Sucursal("PAL", "PALMIRA");
        var (uCali, _) = await k.UnidadAsync(cali, "UCA");
        var (uPal, _) = await k.UnidadAsync(pal, "UPA");
        var pCali = k.Protocolo(cali.Id);
        var pPal = k.Protocolo(pal.Id);
        await k.PoliticaAsync(cali.Id, p => p with { CriticoSinUbicacionMin = 5 });
        await k.PoliticaAsync(pal.Id, p => p with { CriticoSinUbicacionMin = 30 });
        var prof = k.Profesional().Id;
        var eCali = await k.LlegadoAsync(cali.Id, uCali, "1001");
        var ePal = await k.LlegadoAsync(pal.Id, uPal, "1002");
        await k.TriarAsync(eCali, pCali, prof, Kit.Respuestas(glasgow: 7));   // N1
        await k.TriarAsync(ePal, pPal, prof, Kit.Respuestas(glasgow: 7));

        k.Clock.Now = Kit.Ahora.AddMinutes(10);
        await k.Vencimientos.ProcesarUnidadAsync(uCali);
        await k.Vencimientos.ProcesarUnidadAsync(uPal);

        Assert.Equal(AlertaSeveridad.Critica, DeTipo(k, eCali, UrgenciasAlertaTipos.CriticoSinUbicacion).Single().Severidad);
        Assert.Empty(DeTipo(k, ePal, UrgenciasAlertaTipos.CriticoSinUbicacion));
        // N1 tiene tiempo objetivo 0: el paso 2 tambien lo marca, en las dos sedes.
        Assert.Single(DeTipo(k, ePal, UrgenciasAlertaTipos.TiempoObjetivoExcedido));
        k.Clock.Now = Kit.Ahora.AddMinutes(31);
        await k.Vencimientos.ProcesarUnidadAsync(uPal);
        Assert.Single(DeTipo(k, ePal, UrgenciasAlertaTipos.CriticoSinUbicacion));
    }

    [Fact]
    public async Task Tiempo_objetivo_excedido_solo_para_Triaged_sin_box()
    {
        var m = await MontarAsync();
        var enEspera = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "1001");
        var enBox = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad, "1002");
        await m.K.TriarAsync(enEspera, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));   // N3: 30 min
        await m.K.TriarAsync(enBox, m.Protocolo, m.Profesional, Kit.Respuestas(eva: 8));
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(enBox, m.Boxes[0], null));

        m.K.Clock.Now = Kit.Ahora.AddMinutes(31);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);

        var a = DeTipo(m.K, enEspera, UrgenciasAlertaTipos.TiempoObjetivoExcedido).Single();
        Assert.Contains("N3", a.Titulo);
        Assert.Empty(DeTipo(m.K, enBox, UrgenciasAlertaTipos.TiempoObjetivoExcedido));
    }

    [Fact]
    public async Task NN_prolongado_y_prealerta_sin_llegada_segun_la_politica()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { NnProlongadoHoras = 6, PrealertaSinLlegadaMin = 20 });
        var nn = (await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, null, esNn: true)).Episodio.Id;
        var pac5000 = m.K.Paciente("5000").Id;
        var pre = (await m.K.PrealertaAsync(m.Suc.Id, m.Unidad, pac5000)).Episodio.Id;   // ETA 15

        m.K.Clock.Now = Kit.Ahora.AddMinutes(34);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Empty(DeTipo(m.K, pre, UrgenciasAlertaTipos.PrealertaSinLlegada));
        m.K.Clock.Now = Kit.Ahora.AddMinutes(36);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Single(DeTipo(m.K, pre, UrgenciasAlertaTipos.PrealertaSinLlegada));
        Assert.Empty(DeTipo(m.K, nn, UrgenciasAlertaTipos.NnProlongado));

        m.K.Clock.Now = Kit.Ahora.AddHours(6).AddMinutes(1);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal(AlertaSeveridad.Info, DeTipo(m.K, nn, UrgenciasAlertaTipos.NnProlongado).Single().Severidad);

        // La llegada de la prealerta cierra su alerta.
        await m.K.LlegadaAsync(m.Suc.Id, m.Unidad, pac5000, pre);
        Assert.Equal(AlertaEstado.Cerrada, DeTipo(m.K, pre, UrgenciasAlertaTipos.PrealertaSinLlegada).Single().Estado);
    }

    [Fact]
    public async Task Vencida_alerta_y_escalamiento_quedan_trazados_URG_CA_03()
    {
        var m = await MontarAsync();
        Guid rolId;
        using (var db = m.K.Nuevo())
        {
            var rol = new Rol { TenantId = Kit.TenantA, Nombre = "Jefe de urgencias" };
            db.Roles.Add(rol);
            await db.SaveChangesAsync();
            rolId = rol.Id;
        }
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { EscalarAlertaSinAcuseMin = 10, EscalarAlertaARolId = rolId });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(spo2: 85));   // N2: 15 min

        m.K.Clock.Now = Kit.Ahora.AddMinutes(16);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        var a = DeTipo(m.K, ep, UrgenciasAlertaTipos.ReevaluacionVencida).Single();
        m.K.Clock.Now = Kit.Ahora.AddMinutes(25);
        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).Escaladas);   // 9 min sin acuse
        m.K.Clock.Now = Kit.Ahora.AddMinutes(27);
        Assert.True((await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).Escaladas >= 1);

        a = m.K.AlertasDb(ep).Single(x => x.Id == a.Id);
        Assert.Equal((AlertaEstado.Escalada, "Jefe de urgencias", Kit.Ahora.AddMinutes(27)), (a.Estado, a.EscaladaA, a.EscaladaEn!.Value));
        Assert.Contains(rolId.ToString(), a.PayloadJson);
        Assert.Equal(a.Id, m.K.ReevaluacionesDb(ep).Single().AlertaId);
        Assert.Equal(1, m.K.Auditorias("urgencias.alerta.escalar", a.Id));
        Assert.Equal(1, m.K.Auditorias("urgencias.triaje.registrar"));
        // Acusada ya no escala ni se vuelve a escalar.
        await m.K.Alertas.AcusarAsync(a.Id, Kit.UsuarioA, "Reevaluando");
        m.K.Clock.Now = Kit.Ahora.AddMinutes(60);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        Assert.Equal(AlertaEstado.Acusada, m.K.AlertasDb(ep).Single(x => x.Id == a.Id).Estado);
    }

    [Fact]
    public async Task Sin_rol_de_escalamiento_o_con_rol_inexistente_no_escala()
    {
        var m = await MontarAsync();
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { EscalarAlertaSinAcuseMin = 1 });
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(spo2: 85));
        m.K.Clock.Now = Kit.Ahora.AddMinutes(16);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(30);
        Assert.Equal(0, (await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad)).Escaladas);
        Assert.All(m.K.AlertasDb(ep), a => Assert.Equal(AlertaEstado.Abierta, a.Estado));
    }

    [Fact]
    public async Task Reinicio_del_worker_no_duplica_alertas_URG_CA_04()
    {
        var m = await MontarAsync();
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Protocolo, m.Profesional, Kit.Respuestas(glasgow: 7));   // N1: critico, objetivo 0
        m.K.Clock.Now = Kit.Ahora.AddMinutes(30);
        await m.K.Vencimientos.ProcesarUnidadAsync(m.Unidad);
        var antes = m.K.AlertasDb(ep).Count;
        Assert.True(antes >= 2);

        // "Reinicio": otro servicio (otro proceso) sobre la misma BD, mismo reloj y mas tarde.
        var reiniciado = new UrgenciasVencimientosService(m.K.Factory, m.K.Clock, m.K.Politicas, m.K.Alertas,
            NullLogger<UrgenciasVencimientosService>.Instance);
        var r = await reiniciado.ProcesarUnidadAsync(m.Unidad);
        m.K.Clock.Now = Kit.Ahora.AddMinutes(45);
        r = await reiniciado.ProcesarUnidadAsync(m.Unidad);

        Assert.Equal(0, r.AlertasCreadas);
        Assert.Equal(antes, m.K.AlertasDb(ep).Count);
    }

    [Fact]
    public async Task Aislamiento_las_unidades_y_alertas_son_del_tenant_ambiente()
    {
        var db = Guid.NewGuid().ToString();
        var a = new Kit(Kit.TenantA, db);
        var (ua, _) = await a.UnidadAsync(a.Sucursal());
        var b = new Kit(Kit.TenantB, db);
        var (ub, _) = await b.UnidadAsync(b.Sucursal("BBB"));

        Assert.Equal(new[] { ua }, (await a.Vencimientos.ListarUnidadesAsync()).ToArray());
        Assert.Equal(new[] { ub }, (await b.Vencimientos.ListarUnidadesAsync()).ToArray());
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Vencimientos.ProcesarUnidadAsync(ua));
    }

    // ---------- ciclo del worker (Infrastructure) ----------

    private sealed class TenantAmbiente : ITenantContext
    {
        public Guid? TenantId => TenantAmbient.TenantId;
        public Guid? UserId => TenantAmbient.UserId;
        public Guid? SucursalId => TenantAmbient.SucursalId;
    }

    /// <summary>Procesador falso: el tenant "malo" falla al listar; el resto registra sus unidades procesadas.</summary>
    private sealed class ProcesadorFalso(Guid tenantMalo, List<(Guid Tenant, Guid Unidad)> procesadas) : IUrgenciasVencimientosService
    {
        public Task<IReadOnlyList<Guid>> ListarUnidadesAsync(CancellationToken ct = default) =>
            TenantAmbient.TenantId == tenantMalo
                ? throw new InvalidOperationException("falla simulada")
                : Task.FromResult<IReadOnlyList<Guid>>([Guid.NewGuid()]);

        public Task<VencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default)
        {
            lock (procesadas) procesadas.Add((TenantAmbient.TenantId!.Value, unidadLocationId));
            return Task.FromResult(new VencimientosResultado(0, 0, 0, 0, 0, 0, 0, 60));
        }
    }

    [Fact]
    public async Task Worker_un_tenant_con_error_no_detiene_a_los_demas_y_esta_apagado_por_defecto()
    {
        var dbName = Guid.NewGuid().ToString();
        Guid malo = Guid.NewGuid(), bueno = Guid.NewGuid();
        var raiz = new InMemoryDatabaseRoot();
        foreach (var t in new[] { malo, bueno })
        {
            // Un contexto por tenant: SaveChanges sella el TenantId del contexto.
            using var seed = new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(dbName, raiz).Options,
                new Kit.KitTenant { TenantId = t });
            seed.Locations.Add(new Location { TenantId = t, Nombre = "U", Nivel = LocationNivel.Unidad, Servicio = LocationServicio.Urgencias, Activo = true });
            await seed.SaveChangesAsync();
        }
        var procesadas = new List<(Guid, Guid)>();
        var services = new ServiceCollection();
        services.AddScoped<ITenantContext, TenantAmbiente>();
        services.AddDbContext<VisalDbContext>(o => o.UseInMemoryDatabase(dbName, raiz).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        services.AddScoped<IUrgenciasVencimientosService>(_ => new ProcesadorFalso(malo, procesadas));
        using var sp = services.BuildServiceProvider();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        using var worker = new UrgenciasVencimientosWorker(sp.GetRequiredService<IServiceScopeFactory>(), config, new Kit.KitClock(Kit.Ahora),
            NullLogger<UrgenciasVencimientosWorker>.Instance);

        Assert.Equal(1, await worker.EjecutarCicloAsync(CancellationToken.None));
        Assert.Equal(bueno, Assert.Single(procesadas).Item1);
        // Segundo ciclo con el mismo reloj: la unidad no vuelve a correr antes de WorkerIntervaloSeg (C1).
        // (El falso devuelve una unidad nueva por llamada, asi que aqui solo se verifica que el ciclo sigue vivo.)
        await worker.EjecutarCicloAsync(CancellationToken.None);

        // C2: sin Urgencias:Worker:Habilitado el servicio arranca y termina sin hacer nada.
        await worker.StartAsync(CancellationToken.None);
        await worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(worker.ExecuteTask.IsCompletedSuccessfully);
        Assert.Equal(2, procesadas.Count);
    }
}
