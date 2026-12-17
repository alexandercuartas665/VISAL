using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// IMP-117: limpiar un paciente de prueba cuyas atenciones ya tienen episodio. Antes reventaba con
/// 23503 fk_episodios_asignaciones_asignacion_id.
/// </summary>
public sealed class PacientePruebaLimpiezaPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private sealed class Tenant(Guid id) : ITenantContext
    {
        public Guid? TenantId => id;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private async Task<(Guid Asig, Guid Episodio)> SembrarAtencionAsync(EpisodiosPgFixture.Servicios s, Guid pacienteId, Guid sucursalId, bool conHc = true)
    {
        Guid asigId;
        await using (var db = fx.NewContext(s.TenantId))
        {
            var lote = new AsignacionLote { TenantId = s.TenantId, PacienteId = pacienteId, Sucursal = "SANTIAGO DE CALI", ContratoCodigo = "C1" };
            db.AsignacionLotes.Add(lote);
            await db.SaveChangesAsync();
            var asig = new Asignacion
            {
                TenantId = s.TenantId, LoteId = lote.Id, PacienteId = pacienteId, Sucursal = "SANTIAGO DE CALI", ServicioId = "S1",
                NombreServicio = "TERAPIA", TipoServicio = "TERAPIA", ContratoCodigo = "C1", Cantidad = 1,
                FechaInicio = new(2026, 11, 1), FechaFinal = new(2026, 11, 30),
            };
            db.Asignaciones.Add(asig);
            await db.SaveChangesAsync();
            asigId = asig.Id;
        }
        var ep = await s.Episodios.AbrirAsync(new AbrirEpisodioCmd(pacienteId, EpisodioTipo.Domiciliario, sucursalId, EpisodioEstado.InProgress,
            EpisodioPrioridad.Electivo, null, EpisodioTipoIngreso.Domiciliario, null, asigId, false, null, null, null));
        if (conHc)
        {
            await using var db = fx.NewContext(s.TenantId);
            var form = new FormDefinition { Codigo = "HC-" + Guid.NewGuid().ToString("N")[..6], Nombre = "HC", Tipo = "HC" };
            db.FormDefinitions.Add(form);
            var hc = new HistoriaClinica { TenantId = s.TenantId, PacienteId = pacienteId, FormDefinitionId = form.Id, EpisodioId = ep.Id, FechaApertura = DateTimeOffset.UtcNow };
            db.HistoriasClinicas.Add(hc);
            await db.SaveChangesAsync();
            db.NotasMedicas.Add(new NotaMedica { TenantId = s.TenantId, PacienteId = pacienteId, HistoriaClinicaId = hc.Id, EpisodioId = ep.Id, FechaNota = new(2026, 11, 2) });
            await db.SaveChangesAsync();
        }
        return (asigId, ep.Id);
    }

    [Fact]
    public async Task Limpia_al_paciente_de_prueba_con_episodios_y_no_toca_al_otro()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, boxes, pacs) = await fx.SembrarAsync(s, 2);
        var (prueba, real) = (pacs[0], pacs[1]);
        await SembrarAtencionAsync(s, prueba, suc);
        await SembrarAtencionAsync(s, prueba, suc);
        var ajeno = await SembrarAtencionAsync(s, real, suc);
        await s.AbrirAsync(prueba, suc, location: boxes[0]); // urgencias: deja EpisodioUbicacion colgando
        var svc = new PacientePruebaService(s.Factory, new Tenant(s.TenantId));

        // Sin la marca no se limpia nada.
        await Assert.ThrowsAsync<InvalidOperationException>(() => svc.LimpiarAsync(prueba, EpisodiosPgFixture.Actor));
        await svc.MarcarAsync(prueba, true, EpisodiosPgFixture.Actor);
        var r = await svc.LimpiarAsync(prueba, EpisodiosPgFixture.Actor);

        Assert.Equal(2, r.Historias);
        await using var db = fx.NewContext(s.TenantId);
        Assert.True(await db.Pacientes.AnyAsync(p => p.Id == prueba));
        Assert.False(await db.Asignaciones.AnyAsync(a => a.PacienteId == prueba));
        Assert.False(await db.Episodios.AnyAsync(e => e.PacienteId == prueba));
        Assert.False(await db.HistoriasClinicas.AnyAsync(h => h.PacienteId == prueba));
        var asigAjena = await db.Asignaciones.AsNoTracking().SingleAsync(a => a.PacienteId == real);
        Assert.Equal(ajeno.Episodio, asigAjena.EpisodioId);
        Assert.Equal(ajeno.Asig, (await db.Episodios.AsNoTracking().SingleAsync(e => e.PacienteId == real)).AsignacionId);
        Assert.Equal(1, await db.HistoriasClinicas.CountAsync(h => h.PacienteId == real));
    }

    /// <summary>Capa 9: las tablas de hospitalizacion del paciente se van; la tarea de limpieza (de la cama) se conserva.</summary>
    [Fact]
    public async Task Limpia_tambien_los_registros_de_hospitalizacion()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, unidad, boxes, pacs) = await fx.SembrarAsync(s, 2);
        foreach (var pac in pacs)
        {
            var ep = (await s.AbrirAsync(pac, suc)).Id;
            await using var c = fx.NewContext(s.TenantId);
            var prof = new Profesional { TenantId = s.TenantId, NumeroDocumento = Guid.NewGuid().ToString("N")[..8], NombreCompleto = "PROFESIONAL" };
            var form = new FormDefinition { TenantId = s.TenantId, Codigo = "PC-" + Guid.NewGuid().ToString("N")[..6], Nombre = "Plan", Tipo = "PLAN_CUIDADO" };
            c.AddRange(prof, form);
            await c.SaveChangesAsync();
            var ahora = DateTimeOffset.UtcNow;
            var sol = new SolicitudIngreso { TenantId = s.TenantId, EpisodioId = ep, PacienteId = pac, SucursalId = suc, ServicioSolicitado = "MI", SolicitadaPorProfesionalId = prof.Id, SolicitadaEn = ahora };
            var plan1 = new PlanCuidadoEnfermeria { TenantId = s.TenantId, EpisodioId = ep, FormDefinitionId = form.Id, Secuencia = 1, Vigente = false, ProfesionalId = prof.Id, OcurridoEn = ahora };
            c.AddRange(sol, plan1,
                new PlanCuidadoEnfermeria { TenantId = s.TenantId, EpisodioId = ep, FormDefinitionId = form.Id, Secuencia = 2, PlanPrevioId = plan1.Id, ProfesionalId = prof.Id, OcurridoEn = ahora },
                new HospitalizacionIngreso { TenantId = s.TenantId, EpisodioId = ep, SolicitudIngresoId = sol.Id, ServicioTratante = "MI" },
                new Interconsulta { TenantId = s.TenantId, EpisodioId = ep, EspecialidadNombre = "Cardiologia", Motivo = "Concepto", SolicitadaPorProfesionalId = prof.Id, SolicitadaEn = ahora, VenceEn = ahora },
                new PermisoSalida { TenantId = s.TenantId, EpisodioId = ep, SalidaEn = ahora, RetornoEsperadoEn = ahora, Motivo = "Tramite", AutorizadoPorProfesionalId = prof.Id, RegistradoPorUsuarioId = EpisodiosPgFixture.Actor },
                new EgresoHospitalario { TenantId = s.TenantId, EpisodioId = ep },
                new TrasladoPendiente { TenantId = s.TenantId, EpisodioId = ep, LocationOrigenId = boxes[0], LocationDestinoId = boxes[1], UnidadDestinoId = unidad, Justificacion = "Cambio", Estado = TrasladoPendienteEstado.Recibido, SolicitadoEn = ahora, SolicitadoPorUsuarioId = EpisodiosPgFixture.Actor },
                new LocationBloqueo { TenantId = s.TenantId, LocationId = boxes[0], Tipo = LocationBloqueoTipo.AislamientoVecino, EpisodioOrigenId = ep, Motivo = "Aislamiento en habitacion", Desde = ahora, Hasta = ahora },
                new TareaLimpieza { TenantId = s.TenantId, LocationId = boxes[0], UnidadLocationId = unidad, EpisodioOrigenId = ep, SolicitadaEn = ahora, Estado = TareaLimpiezaEstado.Terminada });
            var aviso = new EpisodioBitacora { TenantId = s.TenantId, EpisodioId = ep, Detalle = "Aviso", OcurridoEn = ahora, RegistradoPorUsuarioId = EpisodiosPgFixture.Actor };
            c.AddRange(aviso, new EpisodioBitacora { TenantId = s.TenantId, EpisodioId = ep, Detalle = "Correccion", OcurridoEn = ahora, RegistradoPorUsuarioId = EpisodiosPgFixture.Actor, CorrigeId = aviso.Id });
            await c.SaveChangesAsync();
        }
        var svc = new PacientePruebaService(s.Factory, new Tenant(s.TenantId));
        await svc.MarcarAsync(pacs[0], true, EpisodiosPgFixture.Actor);
        await svc.LimpiarAsync(pacs[0], EpisodiosPgFixture.Actor);

        await using var db = fx.NewContext(s.TenantId);
        Assert.Equal(2, await db.EpisodioBitacoras.CountAsync());
        Assert.Equal(1, await db.TrasladosPendientes.CountAsync());
        Assert.Equal(2, await db.LocationBloqueos.CountAsync());
        Assert.Equal(1, await db.LocationBloqueos.CountAsync(b => b.EpisodioOrigenId == null));
        Assert.Equal(pacs[1], (await db.Episodios.SingleAsync()).PacienteId);
        Assert.Equal(pacs[1], (await db.SolicitudesIngreso.SingleAsync()).PacienteId);
        Assert.Equal(2, await db.PlanesCuidadoEnfermeria.CountAsync());
        Assert.Equal(1, await db.HospitalizacionIngresos.CountAsync());
        Assert.Equal(1, await db.Interconsultas.CountAsync());
        Assert.Equal(1, await db.PermisosSalida.CountAsync());
        Assert.Equal(1, await db.EgresosHospitalarios.CountAsync());
        Assert.Equal(2, await db.TareasLimpieza.CountAsync());
        Assert.Equal(1, await db.TareasLimpieza.CountAsync(t => t.EpisodioOrigenId == null));
    }

    /// <summary>Borrar una asignacion real con episodio: antes 23503. El episodio queda, desligado y anulado.</summary>
    [Theory]
    [InlineData("asignacion", EpisodioEstado.InProgress)]
    [InlineData("asignacion", EpisodioEstado.Finished)]
    [InlineData("coordinacion", EpisodioEstado.InProgress)]
    [InlineData("profesional", EpisodioEstado.InProgress)]
    [InlineData("profesionales", EpisodioEstado.InProgress)]
    [InlineData("cita", EpisodioEstado.InProgress)]
    public async Task Eliminar_una_asignacion_con_episodio_lo_anula_y_lo_conserva(string via, EpisodioEstado estado)
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, _, pacs) = await fx.SembrarAsync(s, 1);
        var (asigId, epId) = await SembrarAtencionAsync(s, pacs[0], suc, conHc: false);
        Guid profId, turnoId = Guid.Empty;
        await using (var db = fx.NewContext(s.TenantId))
        {
            (await db.Episodios.SingleAsync(e => e.Id == epId)).Estado = estado;
            var prof = new Profesional { TenantId = s.TenantId, NumeroDocumento = "P1", NombreCompleto = "PROFESIONAL" };
            db.Profesionales.Add(prof);
            await db.SaveChangesAsync();
            profId = prof.Id;
            if (via != "asignacion")
            {
                var turno = new AsignacionTurno { TenantId = s.TenantId, AsignacionId = asigId, ProfesionalId = profId, Cantidad = 1 };
                db.AsignacionTurnos.Add(turno);
                await db.SaveChangesAsync();
                turnoId = turno.Id;
            }
        }
        // El audit del scope no se guarda aqui (su contexto es aparte, como en el resto de la fixture).
        var svc = new AsignacionService(new Tenant(s.TenantId), new AuditWriter(s.Factory.Create()), s.Factory);
        var actor = EpisodiosPgFixture.Actor;

        var ok = via switch
        {
            "asignacion" => await svc.EliminarAsignacionAsync(asigId, actor),
            "coordinacion" => await svc.EliminarCoordinacionAsync(asigId, actor),
            "profesional" => await svc.EliminarProfesionalDeCoordinacionAsync(asigId, profId, actor),
            "profesionales" => await svc.EliminarProfesionalesDeCoordinacionAsync(asigId, [profId], actor),
            _ => await new Visal.Application.Tenancy.Agendas.AsignacionAgendasService(s.Factory, null!, svc).CancelarCitaAsync(turnoId, actor),
        };

        Assert.True(ok);
        await using var r = fx.NewContext(s.TenantId);
        Assert.False(await r.Asignaciones.AnyAsync(a => a.Id == asigId));
        Assert.False(await r.AsignacionTurnos.AnyAsync(t => t.AsignacionId == asigId));
        var ep = await r.Episodios.AsNoTracking().SingleAsync(e => e.Id == epId);
        Assert.Null(ep.AsignacionId);
        Assert.Equal(EpisodioEstado.EnteredInError, ep.Estado);
        Assert.False(string.IsNullOrWhiteSpace(ep.MotivoCancelacion));
    }

    /// <summary>Si una ola nueva cuelga otra tabla de episodios, hay que agregarla a LimpiarAsync.</summary>
    [Fact]
    public async Task Toda_tabla_que_cuelga_de_episodios_esta_contemplada_en_la_limpieza()
    {
        string[] contempladas =
        [
            "alertas_clinicas", "asignaciones", "codigos_activacion", "episodio_participantes", "episodio_ubicaciones", "episodios",
            "historias_clinicas", "notas_medicas", "reevaluaciones_programadas", "signos_vitales", "triaje_muestras_concordancia",
            "triajes", "urgencias_ingresos",
            // Capa 9 Hospitalizacion.
            "egresos_hospitalarios", "hospitalizacion_ingresos", "interconsultas", "permisos_salida", "planes_cuidado_enfermeria",
            "solicitudes_ingreso", "tareas_limpieza", "episodio_bitacora", "location_bloqueos", "traslados_pendientes",
        ];
        await using var db = fx.NewContext(null);
        var reales = await db.Database.SqlQueryRaw<string>(
            "SELECT DISTINCT conrelid::regclass::text AS \"Value\" FROM pg_constraint WHERE contype = 'f' AND confrelid = 'episodios'::regclass").ToListAsync();
        Assert.Equal(contempladas.Order(), reales.Order());
    }
}
