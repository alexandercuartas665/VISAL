using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Tenancy;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8B-2 sobre Postgres 16 real (N10): el codigo de segunda persona se consume en la transaccion del override y de
/// la Negra, asi que una falla despues de usarlo revierte todo y el codigo sigue Activo; y las consultas jsonb (filtro "Evento
/// Desastre" de la Lista e indicador de prealertas desviadas) traducidas a SQL por Npgsql con jsonb_extract_path_text.
/// </summary>
public sealed class UrgenciasOla8B2PgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Inicio = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);
    private const string MsgFalla = "Falla simulada despues de usar el codigo.";
    private static readonly Guid DireccionMedica = Guid.Parse("e5555555-5555-5555-5555-555555555555");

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

    /// <summary>Falla simulada DESPUES de escribir (dentro de la transaccion del servicio) el SaveChanges que marca un codigo usado.</summary>
    private sealed class FallaTrasUsarCodigo : SaveChangesInterceptor
    {
        public bool Armada { get; set; } = true;
        private bool _conCodigo;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            _conCodigo = eventData.Context!.ChangeTracker.Entries<AutorizacionToken>().Any(e => e.State == EntityState.Modified);
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (Armada && _conCodigo)
            {
                Armada = false;
                throw new InvalidOperationException(MsgFalla);
            }
            return base.SavedChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class FactoryConFalla(EpisodiosPgFixture owner, Guid tenantId, IInterceptor falla) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.NewContext(tenantId, falla);
    }

    private sealed class AuditorFalso : IClinicalReadAuditor
    {
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private sealed record Montaje(EpisodiosPgFixture.Servicios S, Reloj Reloj, Tenant Tenant, AuditWriter Audit, AlertaClinicaService Alertas,
        UrgenciasPolicyService Politicas, UrgenciasEpisodioService Urgencias, ProtocoloTriajeService Protocolos, AutorizacionTokenService Autorizaciones,
        TriajeService Triaje, SaturacionService Saturacion, CodigoActivacionService Codigos, FallaTrasUsarCodigo Falla);

    /// <summary>Triaje y saturacion trabajan con la factory que falla una vez despues de usar un codigo.</summary>
    private async Task<Montaje> MontarAsync()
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
        var protocolos = new ProtocoloTriajeService(s.Factory, tenant, audit, reloj, aprobacion, politicas);
        var autorizaciones = new AutorizacionTokenService(s.Factory, tenant, audit, reloj);
        var falla = new FallaTrasUsarCodigo { Armada = false };
        var conFalla = new FactoryConFalla(fx, s.TenantId, falla);
        var triaje = new TriajeService(conFalla, tenant, audit, reloj, s.Episodios, protocolos, politicas, alertas, autorizaciones);
        var saturacion = new SaturacionService(conFalla, tenant, audit, reloj, politicas, alertas, autorizaciones);
        var codigos = new CodigoActivacionService(s.Factory, tenant, audit, reloj, politicas, alertas, s.Ubicaciones,
            new CodigoActivacionNotifierPendiente(NullLogger<CodigoActivacionNotifierPendiente>.Instance), NullLogger<CodigoActivacionService>.Instance);
        return new Montaje(s, reloj, tenant, audit, alertas, politicas, urg, protocolos, autorizaciones, triaje, saturacion, codigos, falla);
    }

    private const string Definicion = """
{"niveles":[{"nivel":2,"nombre":"Emergencia","color":"#ea580c","tiempoObjetivoMin":15,"reevaluacionCadaMin":15,"circuito":"Reanimacion"},
{"nivel":5,"nombre":"No urgente","color":"#2563eb","tiempoObjetivoMin":120,"reevaluacionCadaMin":120,"circuito":"Rapido"}],
"reglas":[{"id":"R10","nivel":2,"cuando":{"campo":"spo2","op":"<","valor":90},"etiqueta":"SpO2 < 90"},
{"id":"R90","nivel":5,"cuando":{"default":true},"etiqueta":"Sin discriminador"}],
"modoResolucion":"nivelMasUrgente","camposObligatorios":["fc"]}
""";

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

    private static LlegadaCmd Llegada(Guid? prealerta, Guid suc, Guid unidad, Guid paciente) =>
        new(prealerta, suc, unidad, paciente, false, null, "Disnea", MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null);

    private async Task<AutorizacionToken> TokenAsync(Guid tenantId, string codigo)
    {
        await using var c = fx.NewContext(tenantId);
        return await c.AutorizacionTokens.AsNoTracking().SingleAsync(t => t.Codigo == codigo);
    }

    [Fact]
    public async Task Override_que_falla_despues_de_usar_el_codigo_revierte_y_el_codigo_sigue_activo()
    {
        var m = await MontarAsync();
        var (suc, unidad, _, pac) = await fx.SembrarAsync(m.S, 1);
        var (prot, prof) = await SembrarProtocoloAsync(m.S.TenantId, suc);
        await m.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults(suc) with { OverrideRequiereSegundoUsuario = true });
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(Llegada(null, suc, unidad, pac[0]))).Episodio.Id;
        await m.Triaje.RegistrarAsync(new RegistrarTriajeCmd(ep, prot, "{\"fc\":\"90\",\"spo2\":\"97\"}", prof, null, TriajeTipo.Inicial), true);
        var codigo = await m.Autorizaciones.GenerarAsync("Aval", "DIRECCION MEDICA", DireccionMedica, AutorizacionOperaciones.UrgenciasOverrideTriaje, true);
        var cmd = new OverrideTriajeCmd(ep, 2, "Reclasificado por el medico tratante", prof, null, codigo);

        m.Falla.Armada = true;
        Assert.Equal(MsgFalla, (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Triaje.OverrideAsync(cmd, true))).Message);

        var t = await TokenAsync(m.S.TenantId, codigo);
        Assert.Equal(AutorizacionTokenEstado.Activo, t.Estado);
        Assert.Null(t.OperacionRef);
        Assert.Single(await m.Triaje.ListarPorEpisodioAsync(ep));

        // Sin la falla, el mismo codigo se usa: ref = triaje nuevo y el autorizante es la Direccion Medica.
        var o = await m.Triaje.OverrideAsync(cmd, true);
        Assert.Equal(DireccionMedica, o.OverrideAutorizadoPorUsuarioId);
        t = await TokenAsync(m.S.TenantId, codigo);
        Assert.Equal(AutorizacionTokenEstado.Usado, t.Estado);
        Assert.Equal(o.Id, t.OperacionRef);
    }

    [Fact]
    public async Task Negra_que_falla_despues_de_usar_el_codigo_revierte_el_cierre_de_la_Roja_y_el_codigo_sigue_activo()
    {
        var m = await MontarAsync();
        var (_, unidad, _, _) = await fx.SembrarAsync(m.S, 0);
        var roja = await m.Saturacion.DeclararAsync(unidad, SaturacionNivel.Roja, "Llegada masiva de pacientes", null, EpisodiosPgFixture.Actor, true);
        var codigo = await m.Autorizaciones.GenerarAsync("Aval", "DIRECCION MEDICA", DireccionMedica, AutorizacionOperaciones.UrgenciasSaturacionNegra, true);

        m.Falla.Armada = true;
        Assert.Equal(MsgFalla, (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            m.Saturacion.DeclararAsync(unidad, SaturacionNivel.Negra, "Colapso total del servicio", null, EpisodiosPgFixture.Actor, true, codigo))).Message);

        Assert.Equal(AutorizacionTokenEstado.Activo, (await TokenAsync(m.S.TenantId, codigo)).Estado);
        var vigente = await m.Saturacion.GetVigenteAsync(unidad);
        Assert.Equal((roja.Id, SaturacionNivel.Roja), (vigente!.Id, vigente.Nivel));   // el cierre de la Roja tambien se revirtio

        var negra = await m.Saturacion.DeclararAsync(unidad, SaturacionNivel.Negra, "Colapso total del servicio", null, EpisodiosPgFixture.Actor, true, codigo);
        var t = await TokenAsync(m.S.TenantId, codigo);
        Assert.Equal(AutorizacionTokenEstado.Usado, t.Estado);
        Assert.Equal(negra.Id, t.OperacionRef);
    }

    [Fact]
    public async Task Filtro_Evento_Desastre_e_indicador_de_desviadas_en_SQL_con_jsonb()
    {
        var m = await MontarAsync();
        var (suc, unidad, _, pac) = await fx.SembrarAsync(m.S, 2);
        await m.Politicas.SaveAsync(UrgenciasPolicyDto.Defaults(suc) with { HospitalesDesvioJson = "[\"HOSPITAL SAN JUAN\"]" });
        await using (var ctx = fx.NewContext(m.S.TenantId))
        {
            ctx.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = m.S.TenantId, Codigo = UrgenciasEpisodioService.CodigoDesastre, Nombre = "DESASTRE", RequiereEpisodio = false, Activo = true,
            });
            await ctx.SaveChangesAsync();
        }

        var antes = (await m.Urgencias.RegistrarLlegadaAsync(Llegada(null, suc, unidad, pac[0]))).Episodio.Id;
        var codigo = await m.Codigos.ActivarUnidadAsync(unidad, UrgenciasEpisodioService.CodigoDesastre, AlertaModulo.Urgencias,
            UrgenciasAlertaTipos.CodigoActivado, "Bus accidentado en la via", true);
        var dentro = (await m.Urgencias.RegistrarLlegadaAsync(Llegada(null, suc, unidad, pac[1]))).Episodio.Id;

        var filtro = new UrgenciasFiltro(suc, null, null, null, null, null, null, null, SoloAbiertos: false);
        var solo = await m.Urgencias.ListarAsync(filtro with { SoloDesastre = true });
        var item = Assert.Single(solo.Items);
        Assert.Equal((dentro, codigo.Id), (item.Episodio.Id, item.DesastreCodigoId));
        Assert.Contains((await m.Urgencias.ListarAsync(filtro)).Items, x => x.Episodio.Id == antes && x.DesastreCodigoId == null);

        // Desvio con Negra vigente (sembrada directo) y conteo en SQL.
        var pre = await m.Urgencias.PrealertarAsync(new PrealertaCmd(suc, unidad, null, true, "Politraumatizado", 15, MecanismoLlegada.AmbulanciaMedicalizada,
            "AMBULANCIAS DEL VALLE", "abc123", null, "Hombre de unos 30 anos"));
        await using (var ctx = fx.NewContext(m.S.TenantId))
        {
            ctx.EventosSaturacion.Add(new EventoSaturacion { TenantId = m.S.TenantId, UnidadLocationId = unidad, Nivel = SaturacionNivel.Negra, Inicio = Inicio });
            await ctx.SaveChangesAsync();
        }
        var d = await m.Urgencias.DesviarPrealertaAsync(pre.Episodio.Id, "HOSPITAL SAN JUAN", true);
        Assert.Equal(("HOSPITAL SAN JUAN", EpisodioEstado.Cancelled), (d.DesviadaA, d.Episodio.Estado));

        var kpi = new UrgenciasKpiService(m.S.Factory, m.Tenant, m.Reloj, new MemoryCache(new MemoryCacheOptions()), m.Politicas, m.Urgencias, new AuditorFalso());
        var resumen = await kpi.GetResumenAsync(unidad, new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 5), true);
        Assert.Equal(new UrgenciasKpiDesvioDto(1, 1), resumen.Desvio);
    }
}
