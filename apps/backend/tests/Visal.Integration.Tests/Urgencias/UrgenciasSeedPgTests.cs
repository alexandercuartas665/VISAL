using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Admin;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Tenancy.Forms;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Visal.Infrastructure.Auth;
using Visal.Infrastructure.Persistence.Etl;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 2A sobre Postgres 16 con todas las migraciones: seed <c>SeedProtocolosTriajeNoAprobados</c> (A1: SET y
/// ESI General con TRIAJE-ADULTO; TRIAJE-PEDIATRIA sin protocolo), idempotencia, Down solo sobre lo no tocado (A5),
/// onboarding de un tenant nuevo (IMP-90) y la activacion transaccional contra el UNIQUE parcial de la Ola 1.
/// </summary>
public sealed class UrgenciasSeedPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly string[] CamposAdulto =
    {
        "motivo_consulta", "fc", "fr", "pas", "pad", "spo2", "temp", "dolor_eva", "glasgow",
        "paro_cardiorrespiratorio", "sospecha_infeccion", "qsofa", "deficit_neurologico", "horas_inicio_sintomas",
    };

    [Fact]
    public async Task Seed_crea_formatos_protocolos_y_politica_por_tenant_sin_duplicar_y_sin_pisar()
    {
        var ta = await fx.NuevoTenantAsync();
        var tb = await fx.NuevoTenantAsync();
        await using (var b = fx.NewContext(tb))
        {
            // El tenant B ya usa el codigo TRIAJE-ADULTO para otra cosa: no se toca y no se siembran protocolos.
            b.FormDefinitions.Add(new FormDefinition { TenantId = tb, Codigo = "TRIAJE-ADULTO", Nombre = "Formato propio", Tipo = "GENERAL" });
            await b.SaveChangesAsync();
        }

        await using (var db = fx.NewContext(null))
            Assert.True(await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedProtocolosTriaje.Script)) >= 7); // A: 2+2+1; B: 1 form + 1 politica (otros tenants del fixture pueden estar sembrados)

        await using (var a = fx.NewContext(ta))
        {
            var forms = await a.FormDefinitions.AsNoTracking().OrderBy(f => f.Codigo).ToListAsync();
            Assert.Equal(new[] { "TRIAJE-ADULTO", "TRIAJE-PEDIATRIA" }, forms.Select(f => f.Codigo).ToArray());
            Assert.All(forms, f => { Assert.Equal("TRIAJE", f.Tipo); Assert.True(f.Activo); });
            // Misma estructura que el disenador de /formularios: el modelo lo lee y salen los campos del doc 3.
            var adulto = Nombres(forms[0].SchemaJson);
            Assert.Equal(CamposAdulto.OrderBy(x => x), adulto.OrderBy(x => x));
            var ped = Nombres(forms[1].SchemaJson);
            Assert.Equal(CamposAdulto.Concat(new[] { "peso", "triangulo_evaluacion_pediatrica" }).OrderBy(x => x), ped.OrderBy(x => x));

            var protocolos = await a.ProtocolosTriajeVersion.AsNoTracking().OrderBy(p => p.Codigo).ToListAsync();
            Assert.Equal(new[] { "ESI", "SET" }, protocolos.Select(p => p.Codigo).ToArray());
            Assert.All(protocolos, p =>
            {
                Assert.Null(p.SucursalId);
                Assert.Equal(1, p.Version);
                Assert.Equal(PoblacionTriaje.General, p.Poblacion);          // A1
                Assert.Equal(forms[0].Id, p.FormDefinitionId);               // TRIAJE-ADULTO
                Assert.Equal(ProtocoloEstado.Borrador, p.Estado);
                Assert.True(p.EsSeed);
                Assert.Null(p.AprobadoPorUsuarioId);
                Assert.Empty(TriajeRuleEngine.ValidarDefinicion(p.DefinicionJson));
            });
            Assert.DoesNotContain(protocolos, p => p.FormDefinitionId == forms[1].Id); // pediatria sin protocolo

            var pol = await a.UrgenciasPolicies.AsNoTracking().SingleAsync();
            Assert.Null(pol.SucursalId);
            Assert.Equal(ProtocoloEstado.Borrador, pol.Estado);
            Assert.True(pol.EsSeed);
            Assert.False(pol.HabilitadoProduccion);
            Assert.False(pol.PermitirProtocoloNoAprobado);
            var defaults = new UrgenciasPolicy();
            Assert.Equal((defaults.NivelCriticoMax, defaults.CriticoSinUbicacionMin, defaults.SaturacionRojaPct, defaults.TableroRefrescoSeg, "{}"),
                (pol.NivelCriticoMax, pol.CriticoSinUbicacionMin, pol.SaturacionRojaPct, pol.TableroRefrescoSeg, pol.KpiUmbralesJson.Replace(" ", "")));
            Assert.Empty(UrgenciasPolicyValidator.Validar(pol));
        }
        await using (var b = fx.NewContext(tb))
        {
            var propio = await b.FormDefinitions.AsNoTracking().SingleAsync(f => f.Codigo == "TRIAJE-ADULTO");
            Assert.Equal("Formato propio", propio.Nombre);
            Assert.Equal("GENERAL", propio.Tipo);
            Assert.Empty(await b.ProtocolosTriajeVersion.AsNoTracking().ToListAsync());
            Assert.Single(await b.UrgenciasPolicies.AsNoTracking().ToListAsync());
        }

        await using (var db = fx.NewContext(null))
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedProtocolosTriaje.Script)));
    }

    [Fact]
    public async Task Down_borra_solo_lo_sembrado_que_nadie_toco()
    {
        var t = await fx.NuevoTenantAsync();
        await using (var db = fx.NewContext(null))
            await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedProtocolosTriaje.ScriptPara(t)));
        await using (var c = fx.NewContext(t))
        {
            // La sede edita la policy sembrada y "aprueba" el SET (aprobador directo en BD para no depender del servicio).
            (await c.UrgenciasPolicies.SingleAsync()).NivelCriticoMax = 3;
            var correo = "aprob-" + t.ToString("N")[..8] + "@visal.test";
            var pu = new PlatformUser { Email = correo, Status = PlatformUserStatus.Active };
            c.PlatformUsers.Add(pu);
            var tu = new TenantUser { TenantId = t, PlatformUserId = pu.Id, Email = correo };
            c.TenantUsers.Add(tu);
            await c.SaveChangesAsync();
            var set = await c.ProtocolosTriajeVersion.SingleAsync(p => p.Codigo == "SET");
            set.AprobadoPorUsuarioId = tu.Id;
            set.Estado = ProtocoloEstado.Aprobado;
            await c.SaveChangesAsync();
        }
        await using (var db = fx.NewContext(null))
            await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ScriptDown);

        await using (var c = fx.NewContext(t))
        {
            Assert.Equal("SET", (await c.ProtocolosTriajeVersion.AsNoTracking().SingleAsync()).Codigo); // ESI (intacto) se fue
            Assert.Single(await c.UrgenciasPolicies.AsNoTracking().ToListAsync());                      // editada: se queda
            Assert.Equal(new[] { "TRIAJE-ADULTO" },                                                       // usado por SET: se queda
                await c.FormDefinitions.AsNoTracking().Select(f => f.Codigo).ToArrayAsync());
        }
    }

    [Fact]
    public async Task Onboarding_siembra_el_tenant_nuevo_y_una_segunda_siembra_no_agrega_nada()
    {
        var seeder = new UrgenciasTenantSeeder(new Factory(fx, null), NullLogger<UrgenciasTenantSeeder>.Instance);
        await using var ctx = fx.NewContext(null);
        var onboarding = new OnboardingService(ctx, new Pbkdf2PasswordHasher(), new AuditWriter(ctx), seeder,
            new HospitalizacionTenantSeeder(new Factory(fx, null), NullLogger<HospitalizacionTenantSeeder>.Instance));
        var email = "onb-" + Guid.NewGuid().ToString("N")[..8] + "@visal.test";
        var r = await onboarding.OnboardAsync(new OnboardTenantRequest("Agencia urgencias " + email[4..8], email, "Clave-de-prueba-123"), Guid.NewGuid());
        Assert.True(r.Success);
        var t = r.Result!.TenantId;

        async Task<(int Tipos, int Forms, int Protocolos, int Politicas)> ContarAsync()
        {
            await using var c = fx.NewContext(t);
            return (await c.CodigoActivacionTipos.CountAsync(), await c.FormDefinitions.CountAsync(f => f.Tipo == "TRIAJE"),
                await c.ProtocolosTriajeVersion.CountAsync(), await c.UrgenciasPolicies.CountAsync());
        }
        Assert.Equal((7, 2, 2, 1), await ContarAsync());
        await using (var c = fx.NewContext(t)) { Assert.Single(await c.HospitalizacionPolicies.AsNoTracking().ToListAsync()); }   // Capa 9
        Assert.True(await seeder.SembrarAsync(t));
        Assert.Equal((7, 2, 2, 1), await ContarAsync());
        // Ola 4A (Q12, IMP-90): solo el tenant nuevo recibe el umbral llegada -> triaje; la migracion sigue con {}.
        await using (var c = fx.NewContext(t))
        {
            var kpi = (await c.UrgenciasPolicies.AsNoTracking().SingleAsync()).KpiUmbralesJson;
            Assert.Equal(10, UrgenciasTableroService.ObjetivoKpi(kpi, "llegadaTriajeP75Min"));
        }
        Assert.Contains("'{}'::jsonb", SeedProtocolosTriaje.Script);
        Assert.DoesNotContain("llegadaTriajeP75Min", SeedProtocolosTriaje.Script);
    }

    [Fact]
    public async Task Siembra_que_falla_devuelve_false_sin_lanzar()
    {
        var seeder = new UrgenciasTenantSeeder(new FactoryRota(), NullLogger<UrgenciasTenantSeeder>.Instance);
        Assert.False(await seeder.SembrarAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task Activar_retira_la_activa_anterior_en_la_misma_transaccion_sin_violar_el_unique_parcial()
    {
        var t = await fx.NuevoTenantAsync();
        await using (var db = fx.NewContext(null))
            await db.Database.ExecuteSqlRawAsync(SeedProtocolosTriaje.ParaSqlRaw(SeedProtocolosTriaje.ScriptPara(t)));
        Guid set, esi;
        await using (var c = fx.NewContext(t))
        {
            var ps = await c.ProtocolosTriajeVersion.ToListAsync();
            set = ps.Single(p => p.Codigo == "SET").Id;
            esi = ps.Single(p => p.Codigo == "ESI").Id;
            foreach (var p in ps) { p.Estado = ProtocoloEstado.Aprobado; } // directo en BD: el gobierno se prueba en Application.Tests
            await c.SaveChangesAsync();
        }
        var svc = Protocolos(t);
        Assert.Equal(ProtocoloEstado.Activo, (await svc.ActivarAsync(set)).Estado);
        Assert.Equal(ProtocoloEstado.Activo, (await svc.ActivarAsync(esi)).Estado); // misma sede (NULL) y poblacion
        Assert.Equal(ProtocoloEstado.Retirado, (await svc.GetAsync(set))!.Estado);
        await using var v = fx.NewContext(t);
        Assert.Equal(1, await v.ProtocolosTriajeVersion.CountAsync(p => p.Estado == ProtocoloEstado.Activo));
    }

    private ProtocoloTriajeService Protocolos(Guid t)
    {
        var factory = new Factory(fx, t);
        var tenant = new Tenant(t);
        var audit = new AuditWriter(fx.NewContext(t));
        var aprobacion = new AprobacionClinicaService(factory, tenant, new UsuarioTenantActual(factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
        var politicas = new UrgenciasPolicyService(factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        return new ProtocoloTriajeService(factory, tenant, audit, TimeProvider.System, aprobacion, politicas);
    }

    private static List<string> Nombres(string schemaJson)
    {
        var schema = FormSchema.FromJson(schemaJson);
        Assert.NotEmpty(schema.Children);
        return schema.Children.SelectMany(s => s.Children ?? new List<FormNode>()).Where(n => n.Type == "field").Select(n => n.Name!).ToList();
    }

    private sealed class Factory(EpisodiosPgFixture owner, Guid? tenantId) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.NewContext(tenantId);
    }

    private sealed class FactoryRota : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => throw new InvalidOperationException("BD no disponible (prueba)");
    }

    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId { get; } = EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }
}
