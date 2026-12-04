using Microsoft.EntityFrameworkCore;
using Npgsql;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence.Etl;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 1 (doc 3 secciones 1-13) sobre Postgres 16 con todas las migraciones: AddUrgenciasDominio crea los
/// indices parciales y los UNIQUE con NULLS NOT DISTINCT; una sola version Activo por sede y poblacion (tambien con
/// sede NULL); un nivel de saturacion vigente por unidad; el seed deja los 7 tipos de codigo por tenant y no duplica
/// al correr de nuevo; la FK compuesta (tenant_id, tipo) rechaza un tipo que el tenant no tiene.
/// </summary>
public sealed class UrgenciasDominioPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Ahora = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("ux_protocolos_triaje_version_activo", "NULLS NOT DISTINCT WHERE (estado = 2)")]
    [InlineData("ux_protocolos_triaje_version_version", "NULLS NOT DISTINCT")]
    [InlineData("ux_aprobadores_clinicos_usuario_ambito_sede", "NULLS NOT DISTINCT")]
    [InlineData("ux_urgencias_policies_sede", "NULLS NOT DISTINCT")]
    [InlineData("ux_codigos_activacion_activo", "WHERE ((cancelado_en IS NULL) AND (cerrado_en IS NULL))")]
    [InlineData("ux_eventos_saturacion_vigente", "WHERE (fin IS NULL)")]
    [InlineData("ix_reevaluaciones_programadas_pendientes", "WHERE (estado = 0)")]
    [InlineData("ix_urgencias_ingresos_prealertas_pendientes", "WHERE (llegada_en IS NULL)")]
    [InlineData("ix_aprobadores_clinicos_activos", "WHERE activo")]
    public async Task Migracion_crea_los_indices_del_doc3(string indice, string fragmento)
    {
        await using var db = fx.NewContext(null);
        var def = await db.Database.SqlQueryRaw<string>(
            "SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = {0}", indice).SingleAsync();
        Assert.Contains(fragmento, def);
        if (indice.StartsWith("ux_", StringComparison.Ordinal)) Assert.StartsWith("CREATE UNIQUE INDEX", def);
    }

    [Fact]
    public async Task Una_sola_version_activa_por_sede_y_poblacion_incluida_sede_null()
    {
        var t = await fx.NuevoTenantAsync();
        var form = await FormAsync(t);
        await using (var c = fx.NewContext(t))
        {
            c.ProtocolosTriajeVersion.AddRange(
                Protocolo(t, form, "MTS", 1, ProtocoloEstado.Activo),
                Protocolo(t, form, "MTS", 2, ProtocoloEstado.Borrador),
                Protocolo(t, form, "MTS", 3, ProtocoloEstado.Borrador),
                Protocolo(t, form, "ESI", 1, ProtocoloEstado.Activo, PoblacionTriaje.Pediatria));
            await c.SaveChangesAsync();
        }
        // Otra Activo en la misma sede (NULL = todas) y poblacion, aunque sea otro Codigo: rechazada.
        await AssertViolaAsync("23505", "ux_protocolos_triaje_version_activo", async () =>
        {
            await using var c = fx.NewContext(t);
            c.ProtocolosTriajeVersion.Add(Protocolo(t, form, "ESI", 2, ProtocoloEstado.Activo));
            await c.SaveChangesAsync();
        });
        // Misma (codigo, poblacion, version) con sede NULL: rechazada por NULLS NOT DISTINCT.
        await AssertViolaAsync("23505", "ux_protocolos_triaje_version_version", async () =>
        {
            await using var c = fx.NewContext(t);
            c.ProtocolosTriajeVersion.Add(Protocolo(t, form, "MTS", 2, ProtocoloEstado.Borrador));
            await c.SaveChangesAsync();
        });
        // Retirar la activa libera el lugar.
        await using (var c = fx.NewContext(t))
        {
            var activa = await c.ProtocolosTriajeVersion.SingleAsync(p => p.Codigo == "MTS" && p.Version == 1);
            activa.Estado = ProtocoloEstado.Retirado;
            c.ProtocolosTriajeVersion.Add(Protocolo(t, form, "ESI", 2, ProtocoloEstado.Activo));
            await c.SaveChangesAsync();
            Assert.Equal(2, await c.ProtocolosTriajeVersion.CountAsync(p => p.Estado == ProtocoloEstado.Activo));
        }
    }

    [Fact]
    public async Task Un_nivel_de_saturacion_vigente_por_unidad()
    {
        var t = await fx.NuevoTenantAsync();
        var unidad = Guid.NewGuid();
        await using (var c = fx.NewContext(t))
        {
            c.EventosSaturacion.Add(new EventoSaturacion { TenantId = t, UnidadLocationId = unidad, Nivel = SaturacionNivel.Amarilla, Inicio = Ahora, Fin = Ahora.AddHours(1), OcupacionPctInicio = 71.5m });
            c.EventosSaturacion.Add(new EventoSaturacion { TenantId = t, UnidadLocationId = unidad, Nivel = SaturacionNivel.Roja, Inicio = Ahora.AddHours(1), OcupacionPctInicio = 86 });
            await c.SaveChangesAsync();
        }
        await AssertViolaAsync("23505", "ux_eventos_saturacion_vigente", async () =>
        {
            await using var c = fx.NewContext(t);
            c.EventosSaturacion.Add(new EventoSaturacion { TenantId = t, UnidadLocationId = unidad, Nivel = SaturacionNivel.Negra, Inicio = Ahora.AddHours(2), OcupacionPctInicio = 96 });
            await c.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task Seed_deja_7_tipos_por_tenant_y_no_duplica()
    {
        var ta = await fx.NuevoTenantAsync();
        var tb = await fx.NuevoTenantAsync();
        await using (var b = fx.NewContext(tb))
        {
            // El tenant B ya personalizo el Azul: el seed no lo toca ni lo duplica.
            b.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = tb, Codigo = "Azul", Nombre = "Azul propio", Color = "#0000FF", Orden = 9 });
            await b.SaveChangesAsync();
        }

        await using (var db = fx.NewContext(null))
            Assert.True(await db.Database.ExecuteSqlRawAsync(SeedCodigoActivacionTipos.Script) >= 13);

        await using (var a = fx.NewContext(ta))
        {
            var tipos = await a.CodigoActivacionTipos.AsNoTracking().OrderBy(x => x.Orden).ToListAsync();
            Assert.Equal(new[] { "Azul", "Ictus", "Iam", "Sepsis", "Trauma", "Obstetrico", "Desastre" }, tipos.Select(x => x.Codigo).ToArray());
            Assert.All(tipos, x =>
            {
                Assert.True(x.EsSeed);
                Assert.True(x.Activo);
                Assert.Null(x.Color);
                Assert.Equal(x.Codigo != "Desastre", x.RequiereEpisodio);
            });
        }
        await using (var b = fx.NewContext(tb))
        {
            var tipos = await b.CodigoActivacionTipos.AsNoTracking().ToListAsync();
            Assert.Equal(7, tipos.Count);
            var azul = Assert.Single(tipos, x => x.Codigo == "Azul");
            Assert.Equal("Azul propio", azul.Nombre);
            Assert.False(azul.EsSeed);
        }

        await using (var db = fx.NewContext(null))
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync(SeedCodigoActivacionTipos.Script));
    }

    [Fact]
    public async Task Fk_compuesta_rechaza_tipo_que_el_tenant_no_tiene()
    {
        var ta = await fx.NuevoTenantAsync();
        var tb = await fx.NuevoTenantAsync();
        await using (var b = fx.NewContext(tb))
        {
            b.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = tb, Codigo = "Quemado", Nombre = "Codigo quemado", Orden = 1 });
            await b.SaveChangesAsync();
        }
        await using (var a = fx.NewContext(ta))
        {
            a.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = ta, Codigo = "Azul", Nombre = "Codigo azul", Orden = 1 });
            await a.SaveChangesAsync();
            a.CodigosActivacion.Add(Codigo(ta, "Azul"));
            await a.SaveChangesAsync();
        }
        // "Quemado" existe, pero en otro tenant: la FK es por (tenant_id, codigo).
        await AssertViolaAsync("23503", "fk_codigos_activacion_tipo", async () =>
        {
            await using var a = fx.NewContext(ta);
            a.CodigosActivacion.Add(Codigo(ta, "Quemado"));
            await a.SaveChangesAsync();
        });
    }

    private static CodigoActivacion Codigo(Guid t, string tipo) => new()
    {
        TenantId = t, UnidadLocationId = Guid.NewGuid(), Tipo = tipo, Modulo = AlertaModulo.Urgencias,
        ActivadoEn = Ahora, ActivadoPorUsuarioId = Guid.NewGuid(),
    };

    private static ProtocoloTriajeVersion Protocolo(Guid t, Guid form, string codigo, int version, ProtocoloEstado estado,
        PoblacionTriaje poblacion = PoblacionTriaje.General) => new()
    {
        TenantId = t, Codigo = codigo, Version = version, Nombre = codigo + " v" + version, Poblacion = poblacion,
        FormDefinitionId = form, Estado = estado,
    };

    private async Task<Guid> FormAsync(Guid t)
    {
        await using var c = fx.NewContext(t);
        var f = new FormDefinition { TenantId = t, Codigo = "TRIAJE-" + Guid.NewGuid().ToString("N")[..6], Nombre = "Triaje", Tipo = "TRIAJE" };
        c.FormDefinitions.Add(f);
        await c.SaveChangesAsync();
        return f.Id;
    }

    private static async Task AssertViolaAsync(string sqlState, string constraint, Func<Task> accion)
    {
        var ex = await Assert.ThrowsAsync<DbUpdateException>(accion);
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(sqlState, pg.SqlState);
        Assert.Equal(constraint, pg.ConstraintName);
    }
}
