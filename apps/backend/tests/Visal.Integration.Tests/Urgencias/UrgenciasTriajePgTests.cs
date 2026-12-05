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
/// Capa 8 Ola 4A sobre Postgres 16 real: triaje inicial dentro de la transaccion del servicio (Arrived -> Triaged +
/// triador + reevaluacion), los pasos del worker con su reloj (reevaluacion vencida -> alerta, sin duplicar al repetir),
/// la reevaluacion que cierra la alerta, el tablero y el filtro por nivel traducidos a SQL en Npgsql, y el aislamiento:
/// otro tenant no ve la unidad ni puede procesarla.
/// </summary>
public sealed class UrgenciasTriajePgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Inicio = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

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

    private const string Definicion = """
{"niveles":[{"nivel":1,"nombre":"Reanimacion","color":"#dc2626","tiempoObjetivoMin":0,"reevaluacionCadaMin":0,"circuito":"Reanimacion"},
{"nivel":2,"nombre":"Emergencia","color":"#ea580c","tiempoObjetivoMin":15,"reevaluacionCadaMin":15,"circuito":"Reanimacion"},
{"nivel":5,"nombre":"No urgente","color":"#2563eb","tiempoObjetivoMin":120,"reevaluacionCadaMin":120,"circuito":"Rapido"}],
"reglas":[{"id":"R10","nivel":2,"cuando":{"campo":"spo2","op":"<","valor":90},"etiqueta":"SpO2 < 90"},
{"id":"R90","nivel":5,"cuando":{"default":true},"etiqueta":"Sin discriminador"}],
"modoResolucion":"nivelMasUrgente","camposObligatorios":["fc"]}
""";

    private sealed record Montaje(EpisodiosPgFixture.Servicios S, Reloj Reloj, UrgenciasEpisodioService Urgencias, TriajeService Triaje,
        UrgenciasVencimientosService Vencimientos, UrgenciasTableroService Tablero, CodigoActivacionService Codigos, SaturacionService Saturacion,
        UrgenciasPolicyService Politicas);

    private async Task<Montaje> MontarAsync(Guid? tenantId = null)
    {
        var reloj = new Reloj(Inicio);
        var s = fx.Para(tenantId ?? await fx.NuevoTenantAsync(), reloj);
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var alertas = new AlertaClinicaService(s.Factory, tenant, audit, reloj);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, reloj);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, reloj, s.Episodios, s.Ubicaciones, s.Consecutivos, alertas, politicas);
        var protocolos = new ProtocoloTriajeService(s.Factory, tenant, audit, reloj, aprobacion, politicas);
        var triaje = new TriajeService(s.Factory, tenant, audit, reloj, s.Episodios, protocolos, politicas, alertas);
        var codigos = new CodigoActivacionService(s.Factory, tenant, audit, reloj, politicas, alertas, s.Ubicaciones,
            new CodigoActivacionNotifierPendiente(NullLogger<CodigoActivacionNotifierPendiente>.Instance), NullLogger<CodigoActivacionService>.Instance);
        var saturacion = new SaturacionService(s.Factory, tenant, audit, reloj, politicas, alertas);
        var venc = new UrgenciasVencimientosService(s.Factory, reloj, politicas, alertas, NullLogger<UrgenciasVencimientosService>.Instance,
            s.Ubicaciones, audit, tenant, saturacion);
        return new Montaje(s, reloj, urg, triaje, venc, new UrgenciasTableroService(s.Factory, reloj, politicas), codigos, saturacion, politicas);
    }

    private async Task<(Guid Protocolo, Guid Profesional)> SembrarProtocoloAsync(Guid tenantId, Guid sucursalId)
    {
        await using var ctx = fx.NewContext(tenantId);
        var f = new FormDefinition { TenantId = tenantId, Codigo = "TRIAJE-PG", Nombre = "Triaje", Tipo = "TRIAJE" };
        ctx.FormDefinitions.Add(f);
        var p = new ProtocoloTriajeVersion
        {
            TenantId = tenantId, SucursalId = sucursalId, Codigo = "SET", Version = 1, Nombre = "SET", Poblacion = PoblacionTriaje.General,
            FormDefinitionId = f.Id, DefinicionJson = Definicion, Estado = ProtocoloEstado.Activo, AprobadoEn = Inicio,
        };
        ctx.ProtocolosTriajeVersion.Add(p);
        var prof = new Profesional { TenantId = tenantId, NumeroDocumento = Guid.NewGuid().ToString("N")[..10], NombreCompleto = "ENFERMERA TRIAJE" };
        ctx.Profesionales.Add(prof);
        await ctx.SaveChangesAsync();
        return (p.Id, prof.Id);
    }

    private static string Resp(int spo2) => $"{{\"fc\":\"90\",\"spo2\":\"{spo2}\",\"motivo_consulta\":\"disnea\"}}";

    [Fact]
    public async Task Triaje_vencimiento_y_reevaluacion_en_transacciones_reales_con_aislamiento()
    {
        var m = await MontarAsync();
        var (suc, unidad, _, pac) = await fx.SembrarAsync(m.S, 2);
        var (prot, prof) = await SembrarProtocoloAsync(m.S.TenantId, suc);

        var ep = (await m.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, suc, unidad, pac[0], false, null, "Disnea",
            MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null))).Episodio.Id;
        var leve = (await m.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, suc, unidad, pac[1], false, null, "Tos",
            MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null))).Episodio.Id;
        var t1 = await m.Triaje.RegistrarAsync(new RegistrarTriajeCmd(ep, prot, Resp(85), prof, null, TriajeTipo.Inicial), true);
        await m.Triaje.RegistrarAsync(new RegistrarTriajeCmd(leve, prot, Resp(97), prof, null, TriajeTipo.Inicial), true);
        Assert.Equal((2, 2), (t1.NivelFinal, t1.NivelCalculado));

        await using (var c = fx.NewContext(m.S.TenantId))
        {
            var e = await c.Episodios.AsNoTracking().SingleAsync(x => x.Id == ep);
            Assert.Equal(EpisodioEstado.Triaged, e.Estado);
            Assert.True(await c.EpisodioParticipantes.AnyAsync(p => p.EpisodioId == ep && p.Rol == ParticipanteRol.Triador));
            Assert.Equal(2, await c.SignosVitales.CountAsync(s => s.EpisodioId == ep));   // fc + spo2
            Assert.Equal(Inicio.AddMinutes(15), (await c.ReevaluacionesProgramadas.SingleAsync(r => r.EpisodioId == ep)).VenceEn);
        }

        // Tablero y filtro por nivel en SQL (Npgsql).
        var tablero = await m.Tablero.GetTableroAsync(unidad);
        Assert.Equal(new[] { 2, 5 }, tablero.EnEspera.Select(g => g.Nivel).ToArray());
        var criticos = await m.Urgencias.ListarAsync(new UrgenciasFiltro(suc, null, null, null, 2, null, null, null));
        Assert.Equal(ep, Assert.Single(criticos.Items).Episodio.Id);

        // Worker: a los 16 min la reevaluacion del N2 vence -> una alerta; repetir no duplica.
        m.Reloj.Now = Inicio.AddMinutes(16);
        var r = await m.Vencimientos.ProcesarUnidadAsync(unidad);
        Assert.Equal((1, 0), (r.ReevaluacionesVencidas, r.PasosConError));
        Assert.Equal(0, (await m.Vencimientos.ProcesarUnidadAsync(unidad)).AlertasCreadas);
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            var alerta = await c.AlertasClinicas.AsNoTracking().SingleAsync(a => a.EpisodioId == ep && a.Tipo == UrgenciasAlertaTipos.ReevaluacionVencida);
            Assert.Equal((AlertaEstado.Abierta, AlertaSeveridad.Critica), (alerta.Estado, alerta.Severidad));
            Assert.Equal(alerta.Id, (await c.ReevaluacionesProgramadas.AsNoTracking().SingleAsync(x => x.EpisodioId == ep)).AlertaId);
        }

        // Reevaluacion tardia: cierra la alerta y programa la siguiente.
        m.Reloj.Now = Inicio.AddMinutes(18);
        await m.Triaje.RegistrarAsync(new RegistrarTriajeCmd(ep, prot, Resp(95), prof, null, TriajeTipo.Reevaluacion), true);
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            Assert.Equal(AlertaEstado.Cerrada, (await c.AlertasClinicas.AsNoTracking().SingleAsync(a => a.EpisodioId == ep && a.Tipo == UrgenciasAlertaTipos.ReevaluacionVencida)).Estado);
            Assert.Equal(1, await c.ReevaluacionesProgramadas.CountAsync(x => x.EpisodioId == ep && x.Estado == ReevaluacionEstado.Pendiente));
        }

        // Aislamiento: otro tenant no lista la unidad ni puede procesarla.
        var otro = await MontarAsync();
        Assert.DoesNotContain(unidad, await TenantAmbientUnidadesAsync(otro));
        await Assert.ThrowsAsync<InvalidOperationException>(() => otro.Vencimientos.ProcesarUnidadAsync(unidad));
    }

    private static Task<IReadOnlyList<Guid>> TenantAmbientUnidadesAsync(Montaje m) => m.Vencimientos.ListarUnidadesAsync();

    /// <summary>
    /// Ola 5A sobre Postgres real (F11, F4, F10, F1): indice unico ux_codigos_activacion_activo, reserva D29 que la llegada
    /// ocupa y que el worker libera al vencer la prealerta, saturacion con ux_eventos_saturacion_vigente (cerrar antes de
    /// abrir) y atencion sin triaje (Arrived -> InProgress) dentro de la transaccion del servicio.
    /// </summary>
    [Fact]
    public async Task Ola5A_codigos_reserva_saturacion_y_atencion_en_transacciones_reales()
    {
        var m = await MontarAsync();
        var (suc, unidad, boxes, pac) = await fx.SembrarAsync(m.S, 3);
        var (_, prof) = await SembrarProtocoloAsync(m.S.TenantId, suc);
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            c.CodigoActivacionTipos.AddRange(
                new CodigoActivacionTipo { TenantId = m.S.TenantId, Codigo = "Sepsis", Nombre = "SEPSIS" },
                new CodigoActivacionTipo { TenantId = m.S.TenantId, Codigo = "Trauma", Nombre = "TRAUMA" });
            await c.SaveChangesAsync();
        }
        await m.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults(suc) with
        {
            CodigosChecklistJson = "{\"Sepsis\":[{\"hito\":\"toma_lactato\",\"objetivoMin\":60,\"obligatorio\":true}]}",
        });

        // F1 (D46): critico sin triaje Arrived -> InProgress con medico tratante.
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, suc, unidad, pac[0], false, null, "Paro",
            MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null))).Episodio.Id;
        var atendido = await m.Urgencias.IniciarAtencionAsync(ep, prof, true);
        Assert.Equal(EpisodioEstado.InProgress, atendido.Episodio.Estado);

        // F11: codigo activo unico; el indice real rechaza un segundo activo del mismo tipo.
        var sepsis = await m.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, "Sepsis", null, AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true);
        Assert.Single(sepsis.Checklist);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, "Sepsis", null, AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true));
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            c.CodigosActivacion.Add(new CodigoActivacion { TenantId = m.S.TenantId, EpisodioId = ep, UnidadLocationId = unidad, Tipo = "Sepsis",
                Modulo = AlertaModulo.Urgencias, ActivadoEn = Inicio, ActivadoPorUsuarioId = EpisodiosPgFixture.Actor });
            var ex = await Assert.ThrowsAsync<DbUpdateException>(() => c.SaveChangesAsync());
            Assert.Contains("ux_codigos_activacion_activo", ex.InnerException?.Message ?? ex.Message);
        }
        await m.Codigos.RegistrarHitoAsync(sepsis.Id, "toma_lactato", Inicio.AddMinutes(-0), EpisodiosPgFixture.Actor, true);
        var cerrado = await m.Codigos.CerrarAsync(sepsis.Id, "Bundle completo", null, EpisodiosPgFixture.Actor, true);
        Assert.False(cerrado.Activo);

        // F4 (D29): prealerta + Trauma con box -> Reservada; la llegada ocupa; otra prealerta vence y el worker libera.
        var pre = await m.Urgencias.PrealertarAsync(new PrealertaCmd(suc, unidad, pac[1], false, "Moto", 10, MecanismoLlegada.AmbulanciaBasica,
            null, null, null));
        await m.Codigos.ActivarAsync(new ActivarCodigoCmd(pre.Episodio.Id, "Trauma", boxes[0], AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true);
        var llegada = await m.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(pre.Episodio.Id, suc, unidad, null, false, null, "Trauma craneal",
            MecanismoLlegada.AmbulanciaBasica, null, null, null, null, false, false, null));
        Assert.Equal(boxes[0], llegada.BoxLocationId);
        var pre2 = await m.Urgencias.PrealertarAsync(new PrealertaCmd(suc, unidad, pac[2], false, "Caida", 5, MecanismoLlegada.AmbulanciaBasica,
            null, null, null));
        await m.Codigos.ActivarAsync(new ActivarCodigoCmd(pre2.Episodio.Id, "Trauma", boxes[1], AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true);
        m.Reloj.Now = Inicio.AddMinutes(5 + 60 + 1);
        var r = await m.Vencimientos.ProcesarUnidadAsync(unidad);
        Assert.Equal(0, r.PasosConError);
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            Assert.Equal(LocationEstado.Ocupada, (await c.Locations.AsNoTracking().SingleAsync(l => l.Id == boxes[0])).Estado);
            Assert.Equal(LocationEstado.Disponible, (await c.Locations.AsNoTracking().SingleAsync(l => l.Id == boxes[1])).Estado);
            Assert.Equal(1, await c.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.reserva_trauma_vencida" && a.EntityId == pre2.Episodio.Id));
        }

        // F10: dos declaraciones seguidas respetan el indice del vigente (se cierra antes de abrir).
        await m.Saturacion.DeclararAsync(unidad, SaturacionNivel.Amarilla, "Demanda alta", ["Abrir consultorio 2"], EpisodiosPgFixture.Actor, true);
        m.Reloj.Now = m.Reloj.Now.AddMinutes(10);
        await m.Saturacion.DeclararAsync(unidad, SaturacionNivel.Verde, "Normalidad", null, EpisodiosPgFixture.Actor, true);
        await using (var c = fx.NewContext(m.S.TenantId))
            Assert.Equal(1, await c.EventosSaturacion.CountAsync(e => e.UnidadLocationId == unidad && e.Fin == null));
        var tablero = await m.Tablero.GetTableroAsync(unidad);
        Assert.Equal(SaturacionNivel.Verde, tablero.SaturacionVigente!.Nivel);
        Assert.Equal(1, tablero.SaturacionCalculo!.BoxesOcupados);   // el de la reserva ocupada (el critico se atiende sin box)
    }
}
