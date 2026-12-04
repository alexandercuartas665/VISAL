using Microsoft.EntityFrameworkCore;
using Visal.Application.Tenancy;
using Visal.Domain.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 1 (doc 3 secciones 1-13): las 11 tablas de urgencias son TenantEntity con query filter por tenant.
/// Se siembra una fila por tabla en el tenant A y otra en el B sobre el mismo store InMemory, y cada contexto solo
/// ve la suya. Tambien fija el catalogo de permisos del grupo "Operacion Hospitalaria" de la capa.
/// </summary>
public sealed class UrgenciasAislamientoTests
{
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Ahora = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    private static readonly Type[] Entidades =
    {
        typeof(UrgenciasIngreso), typeof(ProtocoloTriajeVersion), typeof(AprobadorClinico), typeof(Triaje),
        typeof(SignoVital), typeof(ReevaluacionProgramada), typeof(AlertaClinica), typeof(CodigoActivacion),
        typeof(CodigoActivacionTipo), typeof(EventoSaturacion), typeof(UrgenciasPolicy),
    };

    private static VisalDbContext Ctx(string db, Guid? tenant) =>
        new(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(db).Options, new Tenant(tenant));

    [Fact]
    public void Las_11_entidades_son_de_tenant_y_tienen_query_filter()
    {
        using var ctx = Ctx(Guid.NewGuid().ToString(), TenantA);
        foreach (var t in Entidades)
        {
            Assert.True(typeof(TenantEntity).IsAssignableFrom(t), t.Name + " no es TenantEntity");
            var et = ctx.Model.FindEntityType(t);
            Assert.NotNull(et);
            Assert.NotNull(et!.GetQueryFilter());
        }
    }

    [Fact]
    public async Task Cada_tenant_ve_solo_sus_filas_en_las_11_tablas()
    {
        var db = Guid.NewGuid().ToString();
        await SembrarAsync(db, TenantA, "A");
        await SembrarAsync(db, TenantB, "B");

        foreach (var (tenant, marca) in new[] { (TenantA, "A"), (TenantB, "B") })
        {
            await using var c = Ctx(db, tenant);
            Assert.Equal(marca, (await c.UrgenciasIngresos.SingleAsync()).AcompananteNombre);
            Assert.Equal("PROT-" + marca, (await c.ProtocolosTriajeVersion.SingleAsync()).Codigo);
            Assert.Equal("Urgencias-" + marca, (await c.AprobadoresClinicos.SingleAsync()).Ambito);
            Assert.Equal("{\"m\":\"" + marca + "\"}", (await c.Triajes.SingleAsync()).RespuestasJson);
            Assert.Equal("u" + marca, (await c.SignosVitales.SingleAsync()).Unidad);
            Assert.Single(await c.ReevaluacionesProgramadas.ToListAsync());
            Assert.Equal("Alerta " + marca, (await c.AlertasClinicas.SingleAsync()).Titulo);
            Assert.Equal("Tipo" + marca, (await c.CodigosActivacion.SingleAsync()).Tipo);
            Assert.Equal("Tipo" + marca, (await c.CodigoActivacionTipos.SingleAsync()).Codigo);
            Assert.Single(await c.EventosSaturacion.ToListAsync());
            Assert.Equal(tenant, (await c.UrgenciasPolicies.SingleAsync()).TenantId);
            Assert.All(new[]
            {
                await c.UrgenciasIngresos.Select(x => x.TenantId).SingleAsync(),
                await c.Triajes.Select(x => x.TenantId).SingleAsync(),
                await c.ReevaluacionesProgramadas.Select(x => x.TenantId).SingleAsync(),
                await c.EventosSaturacion.Select(x => x.TenantId).SingleAsync(),
            }, x => Assert.Equal(tenant, x));
        }

        // Sin tenant activo no se ve nada (fail-closed del filtro).
        await using var sin = Ctx(db, null);
        Assert.Equal(0, await sin.UrgenciasIngresos.CountAsync());
        Assert.Equal(0, await sin.AlertasClinicas.CountAsync());
        Assert.Equal(0, await sin.CodigoActivacionTipos.CountAsync());
        // IgnoreQueryFilters confirma que las 22 filas existen en el store.
        Assert.Equal(2, await sin.UrgenciasPolicies.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public void Catalogo_trae_los_17_permisos_de_urgencias_en_operacion_hospitalaria()
    {
        var esperados = new[]
        {
            "urgencias", "urgencias.admitir", "urgencias.triaje", "urgencias.override", "urgencias.ubicar",
            "urgencias.atender", "urgencias.codigos", "urgencias.saturacion", "urgencias.cerrar", "urgencias.alertas",
            "urgencias.kpis", "urgencias.protocolo_aprobar", "urgencias.egreso_menor_autorizar",
            "urgencias.ver_casos_sensibles", "urgencias.autorizar_saturacion_negra",
            "cfg-urgencias", "cfg-aprobadores-clinicos",
        };
        foreach (var key in esperados)
        {
            var m = Assert.Single(ModuloCatalogo.Todos, x => x.Key == key);
            Assert.Equal("Operacion Hospitalaria", m.Grupo);
        }
        Assert.Equal(ModuloCatalogo.Todos.Count, ModuloCatalogo.Todos.Select(x => x.Key).Distinct().Count());
    }

    private static async Task SembrarAsync(string db, Guid t, string m)
    {
        await using var c = Ctx(db, t);
        var episodio = Guid.NewGuid();
        var protocolo = Guid.NewGuid();
        var triaje = Guid.NewGuid();
        c.UrgenciasIngresos.Add(new UrgenciasIngreso { TenantId = t, EpisodioId = episodio, MecanismoLlegada = MecanismoLlegada.AmbulanciaBasica, AcompananteNombre = m });
        c.ProtocolosTriajeVersion.Add(new ProtocoloTriajeVersion { Id = protocolo, TenantId = t, Codigo = "PROT-" + m, Version = 1, Nombre = "Protocolo " + m, FormDefinitionId = Guid.NewGuid() });
        c.AprobadoresClinicos.Add(new AprobadorClinico { TenantId = t, UsuarioId = Guid.NewGuid(), Ambito = "Urgencias-" + m });
        c.Triajes.Add(new Triaje { Id = triaje, TenantId = t, EpisodioId = episodio, ProtocoloVersionId = protocolo, Secuencia = 1, RespuestasJson = "{\"m\":\"" + m + "\"}", NivelCalculado = 3, NivelFinal = 3, ProfesionalId = Guid.NewGuid(), OcurridoEn = Ahora, TiempoObjetivoMin = 30 });
        c.SignosVitales.Add(new SignoVital { TenantId = t, EpisodioId = episodio, Valor = 80, Unidad = "u" + m, TomadoEn = Ahora });
        c.ReevaluacionesProgramadas.Add(new ReevaluacionProgramada { TenantId = t, EpisodioId = episodio, TriajeOrigenId = triaje, VenceEn = Ahora.AddMinutes(30) });
        c.AlertasClinicas.Add(new AlertaClinica { TenantId = t, Modulo = AlertaModulo.Urgencias, Tipo = "TEST", Severidad = AlertaSeveridad.Critica, Titulo = "Alerta " + m, CreadaEn = Ahora });
        c.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = t, Codigo = "Tipo" + m, Nombre = "Tipo " + m, Orden = 1 });
        c.CodigosActivacion.Add(new CodigoActivacion { TenantId = t, UnidadLocationId = Guid.NewGuid(), Tipo = "Tipo" + m, Modulo = AlertaModulo.Urgencias, ActivadoEn = Ahora, ActivadoPorUsuarioId = Guid.NewGuid() });
        c.EventosSaturacion.Add(new EventoSaturacion { TenantId = t, UnidadLocationId = Guid.NewGuid(), Nivel = SaturacionNivel.Amarilla, Inicio = Ahora, OcupacionPctInicio = 72 });
        c.UrgenciasPolicies.Add(new UrgenciasPolicy { TenantId = t });
        await c.SaveChangesAsync();
    }

    private sealed class Tenant(Guid? tenantId) : Visal.Application.Common.ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }
}
