using Microsoft.EntityFrameworkCore;
using Npgsql;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 1 sobre Postgres 16 con todas las migraciones: AddHospitalizacionDominio crea los indices del doc 3 y la
/// base rechaza el segundo registro vigente (solicitud por episodio, plan vigente, tarea abierta por cama, permiso
/// abierto, egreso no anulado, conteo por turno, politica por sede, checklist Activo) y admite el historico.
/// </summary>
public sealed class HospitalizacionDominioPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private static readonly DateTimeOffset Ahora = new(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("ux_hospitalizacion_ingresos_episodio", "(tenant_id, episodio_id)")]
    [InlineData("ix_hospitalizacion_ingresos_alta_prevista", "WHERE (alta_prevista_en IS NOT NULL)")]
    [InlineData("ux_solicitudes_ingreso_episodio", "(tenant_id, episodio_id)")]
    [InlineData("ix_solicitudes_ingreso_cola", "prioridad DESC, solicitada_en) WHERE (estado = ANY (ARRAY[0, 1]))")]
    [InlineData("ux_planes_cuidado_enfermeria_secuencia", "(tenant_id, episodio_id, secuencia)")]
    [InlineData("ux_planes_cuidado_enfermeria_vigente", "WHERE vigente")]
    [InlineData("ix_interconsultas_por_vencer", "WHERE (estado = ANY (ARRAY[0, 1]))")]
    [InlineData("ix_interconsultas_interconsultor", "WHERE (estado = 1)")]
    [InlineData("ux_tareas_limpieza_abierta", "(tenant_id, location_id) WHERE (estado = ANY (ARRAY[0, 1]))")]
    [InlineData("ux_permisos_salida_abierto", "WHERE (estado = ANY (ARRAY[0, 2]))")]
    [InlineData("ix_permisos_salida_por_vencer", "WHERE (estado = 0)")]
    [InlineData("ux_egresos_hospitalarios_vigente", "WHERE (NOT anulado)")]
    [InlineData("ix_egresos_hospitalarios_sin_salida", "WHERE (salida_fisica_en IS NULL)")]
    [InlineData("ix_egresos_hospitalarios_sin_cierre", "WHERE (cierre_administrativo_en IS NULL)")]
    [InlineData("ux_conteos_fisicos_camas_turno", "(tenant_id, unidad_location_id, fecha, turno)")]
    [InlineData("ix_conteos_fisicos_camas_sin_resolver", "WHERE (NOT resuelto)")]
    [InlineData("ux_hospitalizacion_policies_sede", "NULLS NOT DISTINCT")]
    [InlineData("ux_egreso_checklist_versiones_version", "NULLS NOT DISTINCT")]
    [InlineData("ux_egreso_checklist_versiones_activo", "NULLS NOT DISTINCT WHERE (estado = 2)")]
    public async Task Migracion_crea_los_indices_del_doc3(string indice, string fragmento)
    {
        await using var db = fx.NewContext(null);
        var def = await db.Database.SqlQueryRaw<string>(
            "SELECT indexdef AS \"Value\" FROM pg_indexes WHERE indexname = {0}", indice).SingleAsync();
        Assert.Contains(fragmento, def);
        Assert.Equal(indice.StartsWith("ux_", StringComparison.Ordinal), def.StartsWith("CREATE UNIQUE INDEX", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Una_solicitud_y_un_ingreso_por_episodio()
    {
        var m = await MontarAsync();
        await GuardarAsync(m, Solicitud(m));
        await ViolaAsync(m, "ux_solicitudes_ingreso_episodio", Solicitud(m));
        await GuardarAsync(m, new HospitalizacionIngreso { TenantId = m.T, EpisodioId = m.Episodio, ServicioTratante = "Medicina interna" });
        await ViolaAsync(m, "ux_hospitalizacion_ingresos_episodio", new HospitalizacionIngreso { TenantId = m.T, EpisodioId = m.Episodio, ServicioTratante = "Cirugia" });
    }

    [Fact]
    public async Task Un_plan_vigente_por_episodio_y_secuencia_sin_repetir()
    {
        var m = await MontarAsync();
        await GuardarAsync(m, Plan(m, 1, vigente: false));
        await GuardarAsync(m, Plan(m, 2, vigente: true));
        await ViolaAsync(m, "ux_planes_cuidado_enfermeria_vigente", Plan(m, 3, vigente: true));
        await ViolaAsync(m, "ux_planes_cuidado_enfermeria_secuencia", Plan(m, 2, vigente: false));
    }

    [Fact]
    public async Task Una_tarea_de_limpieza_abierta_por_cama()
    {
        var m = await MontarAsync();
        await GuardarAsync(m, Tarea(m, TareaLimpiezaEstado.Terminada));
        await GuardarAsync(m, Tarea(m, TareaLimpiezaEstado.Pendiente));
        await ViolaAsync(m, "ux_tareas_limpieza_abierta", Tarea(m, TareaLimpiezaEstado.EnCurso));
        await GuardarAsync(m, Tarea(m, TareaLimpiezaEstado.Cancelada));
    }

    [Fact]
    public async Task Un_permiso_de_salida_abierto_por_episodio()
    {
        var m = await MontarAsync();
        await GuardarAsync(m, Permiso(m, PermisoSalidaEstado.Retornado));
        await GuardarAsync(m, Permiso(m, PermisoSalidaEstado.Vencido));
        await ViolaAsync(m, "ux_permisos_salida_abierto", Permiso(m, PermisoSalidaEstado.Vigente));
    }

    [Fact]
    public async Task Un_egreso_no_anulado_por_episodio()
    {
        var m = await MontarAsync();
        await GuardarAsync(m, new EgresoHospitalario { TenantId = m.T, EpisodioId = m.Episodio, Anulado = true, AnuladoMotivo = "Reapertura" });
        await GuardarAsync(m, new EgresoHospitalario { TenantId = m.T, EpisodioId = m.Episodio });
        await ViolaAsync(m, "ux_egresos_hospitalarios_vigente", new EgresoHospitalario { TenantId = m.T, EpisodioId = m.Episodio });
    }

    [Fact]
    public async Task Un_conteo_por_unidad_fecha_y_turno()
    {
        var m = await MontarAsync();
        await GuardarAsync(m, Conteo(m, "Manana"));
        await GuardarAsync(m, Conteo(m, "Tarde"));
        await ViolaAsync(m, "ux_conteos_fisicos_camas_turno", Conteo(m, "Manana"));
    }

    [Fact]
    public async Task Politica_y_checklist_activo_unicos_tambien_con_sede_null()
    {
        var m = await MontarAsync();
        await GuardarAsync(m, new HospitalizacionPolicy { TenantId = m.T });
        await ViolaAsync(m, "ux_hospitalizacion_policies_sede", new HospitalizacionPolicy { TenantId = m.T });
        await GuardarAsync(m, new HospitalizacionPolicy { TenantId = m.T, SucursalId = m.Sucursal });

        await GuardarAsync(m, Checklist(m, 1, ProtocoloEstado.Activo));
        await GuardarAsync(m, Checklist(m, 2, ProtocoloEstado.Borrador));
        await GuardarAsync(m, Checklist(m, 1, ProtocoloEstado.Activo, "Pediatria"));
        await ViolaAsync(m, "ux_egreso_checklist_versiones_activo", Checklist(m, 3, ProtocoloEstado.Activo));
        await ViolaAsync(m, "ux_egreso_checklist_versiones_version", Checklist(m, 2, ProtocoloEstado.Borrador));
    }

    [Fact]
    public async Task Otra_empresa_no_ve_ni_choca_con_los_registros()
    {
        var a = await MontarAsync();
        var b = await MontarAsync();
        await GuardarAsync(a, new HospitalizacionPolicy { TenantId = a.T });
        await GuardarAsync(a, Solicitud(a));
        await using (var c = fx.NewContext(b.T))
        {
            Assert.False(await c.HospitalizacionPolicies.AnyAsync());
            Assert.False(await c.SolicitudesIngreso.AnyAsync());
        }
        await GuardarAsync(b, new HospitalizacionPolicy { TenantId = b.T });
        await using (var c = fx.NewContext(b.T)) Assert.Equal(b.T, (await c.HospitalizacionPolicies.SingleAsync()).TenantId);
    }

    /// <summary>Postgres solo acepta offset 0 en timestamptz: la hora real con -5 debe guardarse (InMemory no lo detecta).</summary>
    [Fact]
    public async Task Movimiento_con_hora_real_de_colombia_se_guarda_en_utc()
    {
        var m = await MontarAsync();
        await using (var c = fx.NewContext(m.T))
        {
            (await c.Episodios.SingleAsync(e => e.Id == m.Episodio)).FechaInicio = DateTimeOffset.UtcNow.AddHours(-3);
            await c.SaveChangesAsync();
        }
        var real = DateTimeOffset.UtcNow.AddHours(-1).ToOffset(TimeSpan.FromHours(-5));
        await m.S.Ubicaciones.OcuparAsync(new OcuparUbicacionCmd(m.Episodio, m.Box, UbicacionMotivo.Ingreso, "Registro tardio", real));
        await using var r = fx.NewContext(m.T);
        var fila = await r.EpisodioUbicaciones.SingleAsync(u => u.EpisodioId == m.Episodio);
        Assert.True((fila.Desde - real).Duration() < TimeSpan.FromMilliseconds(1));
    }

    private sealed record Montaje(EpisodiosPgFixture.Servicios S, Guid Sucursal, Guid Unidad, Guid Box, Guid Episodio, Guid Profesional, Guid Form)
    {
        public Guid T => S.TenantId;
    }

    private async Task<Montaje> MontarAsync()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, unidad, boxes, pacs) = await fx.SembrarAsync(s, 1);
        var ep = await s.AbrirAsync(pacs[0], suc);
        await using var c = fx.NewContext(s.TenantId);
        var prof = new Profesional { TenantId = s.TenantId, NumeroDocumento = "P1", NombreCompleto = "PROFESIONAL" };
        var form = new FormDefinition { TenantId = s.TenantId, Codigo = "PLAN-" + Guid.NewGuid().ToString("N")[..6], Nombre = "Plan", Tipo = "PLAN_CUIDADO" };
        c.Profesionales.Add(prof);
        c.FormDefinitions.Add(form);
        await c.SaveChangesAsync();
        return new Montaje(s, suc, unidad, boxes[0], ep.Id, prof.Id, form.Id);
    }

    private static SolicitudIngreso Solicitud(Montaje m) => new()
    {
        TenantId = m.T, EpisodioId = m.Episodio, PacienteId = Guid.NewGuid(), SucursalId = m.Sucursal, ServicioSolicitado = "Medicina interna",
        SolicitadaPorProfesionalId = m.Profesional, SolicitadaEn = Ahora,
    };

    private static PlanCuidadoEnfermeria Plan(Montaje m, int secuencia, bool vigente) => new()
    {
        TenantId = m.T, EpisodioId = m.Episodio, FormDefinitionId = m.Form, Secuencia = secuencia, Vigente = vigente,
        ProfesionalId = m.Profesional, OcurridoEn = Ahora,
    };

    private static TareaLimpieza Tarea(Montaje m, TareaLimpiezaEstado estado) => new()
    {
        TenantId = m.T, LocationId = m.Box, UnidadLocationId = m.Unidad, EpisodioOrigenId = m.Episodio, SolicitadaEn = Ahora, Estado = estado,
    };

    private static PermisoSalida Permiso(Montaje m, PermisoSalidaEstado estado) => new()
    {
        TenantId = m.T, EpisodioId = m.Episodio, SalidaEn = Ahora, RetornoEsperadoEn = Ahora.AddHours(4), Motivo = "Tramite",
        AutorizadoPorProfesionalId = m.Profesional, RegistradoPorUsuarioId = Guid.NewGuid(), Estado = estado,
    };

    private static ConteoFisicoCamas Conteo(Montaje m, string turno) => new()
    {
        TenantId = m.T, UnidadLocationId = m.Unidad, Turno = turno, Fecha = new(2026, 12, 16), IniciadoEn = Ahora, RealizadoPorUsuarioId = Guid.NewGuid(),
    };

    private static EgresoChecklistVersion Checklist(Montaje m, int version, ProtocoloEstado estado, string? servicio = null) => new()
    {
        TenantId = m.T, Version = version, Nombre = "Egreso v" + version, Estado = estado, ServicioTratante = servicio,
    };

    private async Task GuardarAsync(Montaje m, object fila)
    {
        await using VisalDbContext c = fx.NewContext(m.T);
        c.Add(fila);
        await c.SaveChangesAsync();
    }

    private async Task ViolaAsync(Montaje m, string constraint, object fila)
    {
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => GuardarAsync(m, fila));
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal("23505", pg.SqlState);
        Assert.Equal(constraint, pg.ConstraintName);
    }
}
