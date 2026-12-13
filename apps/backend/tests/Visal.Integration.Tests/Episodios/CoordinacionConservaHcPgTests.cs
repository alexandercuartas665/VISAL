using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// IMP-119 contra PostgreSQL real (FK RESTRICT del pivote y CASCADE de la HC activas): eliminar una
/// coordinacion nunca ejecuta DELETE sobre historias_clinicas. Caso real: HC-014183 borrada en cascada.
/// </summary>
public sealed class CoordinacionConservaHcPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private sealed class Tenant(Guid id) : ITenantContext
    {
        public Guid? TenantId => id;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private async Task<(Guid Asig, Guid Turno, Guid Hc, Guid Nota)> SembrarAsync(EpisodiosPgFixture.Servicios s, Guid pacienteId, HistoriaClinicaEstado estado)
    {
        await using var db = fx.NewContext(s.TenantId);
        var lote = new AsignacionLote { TenantId = s.TenantId, PacienteId = pacienteId, Sucursal = "SANTIAGO DE CALI", ContratoCodigo = "C1" };
        db.AsignacionLotes.Add(lote);
        await db.SaveChangesAsync();
        var asig = new Asignacion
        {
            TenantId = s.TenantId, LoteId = lote.Id, PacienteId = pacienteId, Sucursal = "SANTIAGO DE CALI", ServicioId = "890201",
            NombreServicio = "MEDICINA GENERAL", TipoServicio = "CONSULTA", ContratoCodigo = "C1", Cantidad = 1,
            FechaInicio = new(2026, 10, 16), FechaFinal = new(2026, 10, 31),
        };
        db.Asignaciones.Add(asig);
        var prof = new Profesional { TenantId = s.TenantId, NumeroDocumento = "P" + Guid.NewGuid().ToString("N")[..6], NombreCompleto = "PROFESIONAL" };
        db.Profesionales.Add(prof);
        await db.SaveChangesAsync();
        var turno = new AsignacionTurno { TenantId = s.TenantId, AsignacionId = asig.Id, ProfesionalId = prof.Id, Cantidad = 1 };
        db.AsignacionTurnos.Add(turno);
        await db.SaveChangesAsync();
        var ses = new AsignacionTurnoSesion { TenantId = s.TenantId, AsignacionTurnoId = turno.Id, SessionNo = 1, FechaAtencion = new(2026, 10, 16), Completado = true };
        db.AsignacionTurnoSesiones.Add(ses);
        var form = new FormDefinition { Codigo = "HC-" + Guid.NewGuid().ToString("N")[..6], Nombre = "HC", Tipo = "HC" };
        db.FormDefinitions.Add(form);
        var hc = new HistoriaClinica { TenantId = s.TenantId, PacienteId = pacienteId, FormDefinitionId = form.Id, Estado = estado, FechaApertura = DateTimeOffset.UtcNow };
        db.HistoriasClinicas.Add(hc);
        await db.SaveChangesAsync();
        db.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = s.TenantId, SesionId = ses.Id, HistoriaClinicaId = hc.Id });
        var nota = new NotaMedica { TenantId = s.TenantId, PacienteId = pacienteId, HistoriaClinicaId = hc.Id, AsignacionTurnoId = turno.Id, FechaNota = new(2026, 10, 16) };
        db.NotasMedicas.Add(nota);
        await db.SaveChangesAsync();
        return (asig.Id, turno.Id, hc.Id, nota.Id);
    }

    private AsignacionService Svc(EpisodiosPgFixture.Servicios s, IApplicationDbContext auditDb) =>
        new(new Tenant(s.TenantId), new AuditWriter(auditDb), s.Factory);

    [Fact]
    public async Task Con_HC_cerrada_se_rechaza_y_no_borra_nada()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (_, _, _, pacs) = await fx.SembrarAsync(s, 1);
        var (asig, turno, hc, nota) = await SembrarAsync(s, pacs[0], HistoriaClinicaEstado.Cerrada);

        await using var auditDb = fx.NewContext(s.TenantId);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(s, auditDb).EliminarCoordinacionAsync(asig, EpisodiosPgFixture.Actor));

        await using var r = fx.NewContext(s.TenantId);
        var consecutivo = (await r.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == hc)).Consecutivo;
        Assert.Contains($"HC-{consecutivo:D6}", ex.Message);
        Assert.True(await r.AsignacionTurnoSesionHcs.AnyAsync(p => p.HistoriaClinicaId == hc));
        Assert.True(await r.NotasMedicas.AnyAsync(n => n.Id == nota && n.AsignacionTurnoId == turno));
        Assert.True(await r.Asignaciones.AnyAsync(a => a.Id == asig));
    }

    [Fact]
    public async Task Con_HC_inactiva_borra_la_coordinacion_y_la_HC_con_su_nota_sobreviven()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (_, _, _, pacs) = await fx.SembrarAsync(s, 1);
        var (asig, turno, hc, nota) = await SembrarAsync(s, pacs[0], HistoriaClinicaEstado.Inactiva);

        await using var auditDb = fx.NewContext(s.TenantId);
        Assert.True(await Svc(s, auditDb).EliminarCoordinacionAsync(asig, EpisodiosPgFixture.Actor));

        await using var r = fx.NewContext(s.TenantId);
        var h = await r.HistoriasClinicas.AsNoTracking().SingleAsync(x => x.Id == hc);
        Assert.Equal(HistoriaClinicaEstado.Inactiva, h.Estado);
        Assert.StartsWith("Desligada al eliminar la coordinacion AS-", h.MotivoInactivacion);
        var n = await r.NotasMedicas.AsNoTracking().SingleAsync(x => x.Id == nota);
        Assert.Null(n.AsignacionTurnoId);
        Assert.False(await r.AsignacionTurnoSesionHcs.AnyAsync(p => p.HistoriaClinicaId == hc));
        Assert.False(await r.AsignacionTurnoSesiones.AnyAsync(x => x.AsignacionTurnoId == turno));
        Assert.False(await r.AsignacionTurnos.AnyAsync(x => x.Id == turno));
        Assert.False(await r.Asignaciones.AnyAsync(a => a.Id == asig));
        Assert.True(await r.SuperAdminAuditLogs.AnyAsync(l => l.ActionName == "historia-clinica.inactivar-coordinacion" && l.EntityId == hc));
    }
}
