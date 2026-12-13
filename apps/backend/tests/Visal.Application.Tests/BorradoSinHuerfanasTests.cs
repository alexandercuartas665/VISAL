using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Agendas;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// Refuerzo 5 + IMP-119: borrar turnos/sesiones/asignaciones (coordinacion, quitar profesionales,
/// cancelar cita) NUNCA borra una historia clinica. Una HC Abierta/Cerrada ligada BLOQUEA el borrado
/// nombrando su consecutivo; si todas estan Inactivas se desligan (solo se quita el pivote y el
/// enlace de sus notas con el turno) y se conservan Inactivas, con motivo y auditoria. El backstop
/// de BD (FK sesion_id ON DELETE RESTRICT) se valida aparte contra postgres.
/// </summary>
public sealed class BorradoSinHuerfanasTests
{
    private static readonly Guid Tenant = Guid.Parse("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class CapturaAudit : IAuditWriter
    {
        public List<(string Accion, Guid? Id)> Acciones { get; } = new();
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Acciones.Add((actionName, entityId));
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Acciones.Add((actionName, entityId));
    }

    private sealed class FakeFestivos : IFestivosColombiaService
    {
        public IReadOnlyList<FestivoColombiaDto> DeAnio(int anio) => Array.Empty<FestivoColombiaDto>();
        public IReadOnlyDictionary<DateOnly, string> MapaDeAnio(int anio) => new Dictionary<DateOnly, string>();
    }

    private readonly CapturaAudit _audit = new();

    private static VisalDbContext NewCtx() =>
        new(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FakeTenantContext { TenantId = Tenant });

    private AsignacionService Svc(VisalDbContext ctx) =>
        new(new FakeTenantContext { TenantId = Tenant }, _audit,
            new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }));

    private AsignacionAgendasService Agendas(VisalDbContext ctx) =>
        new(new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }), new FakeFestivos(), Svc(ctx), _audit);

    // Siembra 1 asignacion (AS-000777) + 1 turno + 1 sesion + 1 HC (HC-014183, con el estado dado) + pivote.
    private static async Task<(Guid asigId, Guid turnoId, Guid hcId, Guid profId)> SembrarConHcAsync(
        VisalDbContext ctx, HistoriaClinicaEstado estado, string? motivo = null)
    {
        var asig = new Asignacion
        {
            TenantId = Tenant, LoteId = Guid.NewGuid(), PacienteId = Guid.NewGuid(), Consecutivo = 777,
            Sucursal = "CALI", ServicioId = "SV1", NombreServicio = "X", TipoServicio = "ENFERMERIA",
            Cantidad = 1, ContratoCodigo = "C1", MesVigencia = 8, FechaInicio = new DateOnly(2026, 8, 1),
            Estado = AsignacionEstado.Asignado
        };
        ctx.Asignaciones.Add(asig);
        var turno = new AsignacionTurno
        {
            TenantId = Tenant, AsignacionId = asig.Id, ProfesionalId = Guid.NewGuid(),
            Cantidad = 1, CreatedAt = new DateTimeOffset(2026, 8, 1, 8, 0, 0, TimeSpan.Zero)
        };
        ctx.AsignacionTurnos.Add(turno);
        var ses = new AsignacionTurnoSesion
        {
            TenantId = Tenant, AsignacionTurnoId = turno.Id, SessionNo = 1,
            FechaAtencion = new DateOnly(2026, 8, 1), Completado = true
        };
        ctx.AsignacionTurnoSesiones.Add(ses);
        var hc = NuevaHc(asig.PacienteId, estado, 14183, motivo);
        ctx.HistoriasClinicas.Add(hc);
        ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc
        {
            TenantId = Tenant, SesionId = ses.Id, HistoriaClinicaId = hc.Id
        });
        await ctx.SaveChangesAsync();
        return (asig.Id, turno.Id, hc.Id, turno.ProfesionalId);
    }

    private static HistoriaClinica NuevaHc(Guid pacienteId, HistoriaClinicaEstado estado, long consecutivo, string? motivo = null) => new()
    {
        TenantId = Tenant, PacienteId = pacienteId, FormDefinitionId = Guid.NewGuid(), Consecutivo = consecutivo,
        Estado = estado, ValoresJson = "{}", MotivoInactivacion = motivo,
        FechaApertura = new DateTimeOffset(2026, 8, 1, 9, 0, 0, TimeSpan.Zero)
    };

    private static async Task<Guid> NotaEnTurnoAsync(VisalDbContext ctx, Guid turnoId, Guid hcId, Guid pacienteId)
    {
        var n = new NotaMedica
        {
            TenantId = Tenant, HistoriaClinicaId = hcId, PacienteId = pacienteId, AsignacionTurnoId = turnoId,
            FechaNota = new DateOnly(2026, 8, 1), Contenido = "nota"
        };
        ctx.NotasMedicas.Add(n);
        await ctx.SaveChangesAsync();
        return n.Id;
    }

    [Theory]
    [InlineData(HistoriaClinicaEstado.Cerrada)]
    [InlineData(HistoriaClinicaEstado.Abierta)]
    public async Task EliminarCoordinacion_con_HC_activa_se_rechaza_nombrando_la_HC_y_no_borra_nada(HistoriaClinicaEstado estado)
    {
        await using var ctx = NewCtx();
        var (asigId, turnoId, hcId, _) = await SembrarConHcAsync(ctx, estado);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(ctx).EliminarCoordinacionAsync(asigId, Guid.NewGuid()));

        Assert.Contains("HC-014183", ex.Message);
        Assert.Contains("Descartala", ex.Message);
        Assert.Equal(estado, (await ctx.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == hcId)).Estado);
        Assert.True(await ctx.AsignacionTurnoSesionHcs.AnyAsync(pv => pv.HistoriaClinicaId == hcId));
        Assert.True(await ctx.AsignacionTurnos.AnyAsync(t => t.Id == turnoId));
        Assert.True(await ctx.Asignaciones.AnyAsync(a => a.Id == asigId));
        Assert.Empty(_audit.Acciones);
    }

    [Fact]
    public async Task EliminarCoordinacion_con_HC_inactiva_borra_la_coordinacion_y_conserva_la_HC_desligada()
    {
        await using var ctx = NewCtx();
        var (asigId, turnoId, hcId, _) = await SembrarConHcAsync(ctx, HistoriaClinicaEstado.Inactiva, motivo: "Error de digitacion");

        Assert.True(await Svc(ctx).EliminarCoordinacionAsync(asigId, Guid.NewGuid()));

        var hc = await ctx.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == hcId);
        Assert.Equal(HistoriaClinicaEstado.Inactiva, hc.Estado);
        Assert.Equal("Error de digitacion | Desligada al eliminar la coordinacion AS-000777", hc.MotivoInactivacion);
        Assert.NotNull(hc.FechaCierre);
        Assert.False(await ctx.AsignacionTurnoSesionHcs.AnyAsync(pv => pv.HistoriaClinicaId == hcId));
        Assert.False(await ctx.AsignacionTurnoSesiones.AnyAsync(s => s.AsignacionTurnoId == turnoId));
        Assert.False(await ctx.AsignacionTurnos.AnyAsync(t => t.Id == turnoId));
        Assert.False(await ctx.Asignaciones.AnyAsync(a => a.Id == asigId));
        Assert.Contains(_audit.Acciones, a => a.Accion == "historia-clinica.inactivar-coordinacion" && a.Id == hcId);
        Assert.Contains(_audit.Acciones, a => a.Accion == "coordinacion.delete");
    }

    [Fact]
    public async Task Nota_del_turno_con_HC_activa_bloquea_aunque_la_HC_no_este_en_la_sesion()
    {
        await using var ctx = NewCtx();
        var (asigId, turnoId, _, _) = await SembrarConHcAsync(ctx, HistoriaClinicaEstado.Inactiva);
        var pac = (await ctx.Asignaciones.SingleAsync()).PacienteId;
        var otra = NuevaHc(pac, HistoriaClinicaEstado.Cerrada, 15000);
        ctx.HistoriasClinicas.Add(otra);
        await ctx.SaveChangesAsync();
        await NotaEnTurnoAsync(ctx, turnoId, otra.Id, pac);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(ctx).EliminarCoordinacionAsync(asigId, Guid.NewGuid()));
        Assert.Contains("HC-015000", ex.Message);
        Assert.DoesNotContain("HC-014183", ex.Message);
        Assert.True(await ctx.Asignaciones.AnyAsync(a => a.Id == asigId));
    }

    [Fact]
    public async Task Nota_de_HC_descartada_se_conserva_sin_el_enlace_al_turno()
    {
        await using var ctx = NewCtx();
        var (asigId, turnoId, hcId, _) = await SembrarConHcAsync(ctx, HistoriaClinicaEstado.Inactiva);
        var pac = (await ctx.Asignaciones.SingleAsync()).PacienteId;
        var notaId = await NotaEnTurnoAsync(ctx, turnoId, hcId, pac);

        Assert.True(await Svc(ctx).EliminarCoordinacionAsync(asigId, Guid.NewGuid()));

        var nota = await ctx.NotasMedicas.AsNoTracking().SingleAsync(n => n.Id == notaId);
        Assert.Null(nota.AsignacionTurnoId);
        Assert.Equal(hcId, nota.HistoriaClinicaId);
        Assert.True(await ctx.HistoriasClinicas.AnyAsync(h => h.Id == hcId));
    }

    [Fact]
    public async Task Quitar_profesional_con_HC_activa_se_rechaza_y_con_inactiva_conserva_la_HC()
    {
        await using var ctx = NewCtx();
        var (asigId, _, hcId, profId) = await SembrarConHcAsync(ctx, HistoriaClinicaEstado.Cerrada);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(ctx).EliminarProfesionalesDeCoordinacionAsync(asigId, [profId], Guid.NewGuid()));
        Assert.Contains("HC-014183", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => Svc(ctx).EliminarProfesionalDeCoordinacionAsync(asigId, profId, Guid.NewGuid()));

        var hc = await ctx.HistoriasClinicas.SingleAsync(h => h.Id == hcId);
        hc.Estado = HistoriaClinicaEstado.Inactiva;
        await ctx.SaveChangesAsync();
        Assert.True(await Svc(ctx).EliminarProfesionalDeCoordinacionAsync(asigId, profId, Guid.NewGuid()));
        Assert.True(await ctx.HistoriasClinicas.AnyAsync(h => h.Id == hcId));
        Assert.False(await ctx.Asignaciones.AnyAsync(a => a.Id == asigId));
    }

    [Fact]
    public async Task Listar_HC_ligadas_dice_cuales_estan_activas()
    {
        await using var ctx = NewCtx();
        var (asigId, _, _, profId) = await SembrarConHcAsync(ctx, HistoriaClinicaEstado.Cerrada);

        var h = Assert.Single(await Svc(ctx).ListarHcsLigadasCoordinacionAsync(asigId));
        Assert.Equal(("HC-014183", true, profId), (h.Codigo, h.Activa, h.ProfesionalId));
    }

    [Fact]
    public async Task CancelarCita_con_HC_cerrada_se_rechaza_y_no_borra()
    {
        await using var ctx = NewCtx();
        var (_, turnoId, hcId, _) = await SembrarConHcAsync(ctx, HistoriaClinicaEstado.Cerrada);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => Agendas(ctx).CancelarCitaAsync(turnoId, Guid.NewGuid()));

        Assert.Contains("HC-014183", ex.Message);
        Assert.True(await ctx.HistoriasClinicas.AnyAsync(h => h.Id == hcId));
        Assert.True(await ctx.AsignacionTurnos.AnyAsync(t => t.Id == turnoId));
    }

    [Fact]
    public async Task CancelarCita_con_HC_inactiva_borra_el_turno_y_conserva_la_HC()
    {
        await using var ctx = NewCtx();
        var (_, turnoId, hcId, _) = await SembrarConHcAsync(ctx, HistoriaClinicaEstado.Inactiva);

        Assert.True(await Agendas(ctx).CancelarCitaAsync(turnoId, Guid.NewGuid()));

        var hc = await ctx.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == hcId);
        Assert.Equal(HistoriaClinicaEstado.Inactiva, hc.Estado);
        Assert.Equal("Desligada al cancelar la cita de la coordinacion AS-000777", hc.MotivoInactivacion);
        Assert.False(await ctx.AsignacionTurnoSesionHcs.AnyAsync(pv => pv.HistoriaClinicaId == hcId));
        Assert.False(await ctx.AsignacionTurnos.AnyAsync(t => t.Id == turnoId));
        Assert.Contains(_audit.Acciones, a => a.Accion == "historia-clinica.inactivar-coordinacion" && a.Id == hcId);
    }
}
