using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <inheritdoc cref="ISolicitudIngresoCierre"/>
public sealed class SolicitudIngresoCierre(
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioService episodios,
    ILocationService locations,
    IAlertaClinicaService alertas) : ISolicitudIngresoCierre, IUrgenciasCierreHook
{
    public const string MsgYaIngreso = "El paciente ya ingreso a su cama y el episodio de urgencias quedo cerrado. Actualiza la pantalla.";

    public async Task CerrarAsync(IApplicationDbContext db, SolicitudIngreso solicitud, SolicitudEstado hacia, string motivo, CancellationToken ct)
    {
        EpisodiosDb.RequerirTransaccion(db);
        ArgumentNullException.ThrowIfNull(solicitud);
        if (SolicitudIngresoTransicionValidator.Validar(solicitud.Estado, hacia) is { } error) throw new InvalidOperationException(error);
        var antes = solicitud.Estado;
        // La 8.1 cancela el episodio y suelta su reserva; las vecinas bloqueadas por el aislamiento son de esta capa.
        await episodios.CancelarAsync(db, new CancelarEpisodioCmd(solicitud.EpisodioId, motivo), ct);
        await HospitalizacionCamas.LevantarVecinasAsync(db, locations, solicitud.EpisodioId, "Solicitud de ingreso cerrada", HospitalizacionCamas.OrigenLiberar, ct);
        solicitud.Estado = hacia;
        solicitud.CerradaEn = clock.GetUtcNow();
        solicitud.CierreMotivo = motivo;
        await alertas.CerrarPorEpisodioAsync(db, solicitud.EpisodioId, AlertaModulo.Hospitalizacion, null, "Solicitud de ingreso cerrada", ct);
        audit.Auditar(db, tenant, hacia == SolicitudEstado.Rechazada ? "hospitalizacion.solicitud_rechazar" : "hospitalizacion.solicitud_cancelar",
            nameof(SolicitudIngreso), solicitud.Id, new { Estado = antes.ToString(), CamaAsignadaId = solicitud.CamaAsignadaId },
            new { Estado = hacia.ToString() }, solicitud.TenantId, motivo);
        await db.SaveChangesAsync(ct);
    }

    public async Task AntesDeCerrarAsync(IApplicationDbContext db, Guid episodioId, EpisodioTipoEgreso tipoEgreso, CancellationToken ct)
    {
        var solicitud = await SolicitudesDb.AbiertaDeOrigenAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        // Con el episodio ya bloqueado se lee de la base: otro usuario pudo ingresarlo a la cama mientras se esperaba.
        if (await db.Episodios.AsNoTracking().AnyAsync(e => e.Id == episodioId && e.Estado == EpisodioEstado.Finished, ct))
            throw new InvalidOperationException(MsgYaIngreso);
        if (solicitud is null) return;
        await CerrarAsync(db, solicitud, SolicitudEstado.Cancelada, $"Egreso de urgencias: {Egreso(tipoEgreso)}", ct);
    }

    private static string Egreso(EpisodioTipoEgreso tipo) => tipo switch
    {
        EpisodioTipoEgreso.AltaMedica => "alta medica",
        EpisodioTipoEgreso.AltaVoluntaria => "alta voluntaria",
        _ => tipo.ToString().ToLowerInvariant(),
    };
}

/// <summary>
/// Carga de solicitudes para modificarlas. El orden de los bloqueos es siempre el mismo (episodio de origen y despues la
/// solicitud): asi el egreso de urgencias y el ingreso a cama del mismo paciente se esperan uno al otro sin interbloqueo.
/// </summary>
internal static class SolicitudesDb
{
    internal const string MsgNoExiste = "La solicitud de ingreso no existe.";

    internal static async Task<SolicitudIngreso> BloquearAsync(IApplicationDbContext db, Guid solicitudId, Guid tenantId, CancellationToken ct)
    {
        var origen = await db.SolicitudesIngreso.AsNoTracking().Where(s => s.Id == solicitudId).Select(s => new { s.EpisodioOrigenId }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException(MsgNoExiste);
        if (origen.EpisodioOrigenId is Guid padre) await BloquearEpisodioAsync(db, padre, tenantId, ct);
        if (db.Database.IsRelational())
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM solicitudes_ingreso WHERE id = {solicitudId} AND tenant_id = {tenantId} FOR UPDATE", ct);
        return await db.SolicitudesIngreso.FirstAsync(s => s.Id == solicitudId, ct);
    }

    internal static async Task<SolicitudIngreso?> AbiertaDeOrigenAsync(IApplicationDbContext db, Guid episodioOrigenId, Guid tenantId, CancellationToken ct)
    {
        await BloquearEpisodioAsync(db, episodioOrigenId, tenantId, ct);
        var id = await db.SolicitudesIngreso.AsNoTracking().Where(s => s.EpisodioOrigenId == episodioOrigenId
            && (s.Estado == SolicitudEstado.Pendiente || s.Estado == SolicitudEstado.CamaAsignada)).Select(s => (Guid?)s.Id).FirstOrDefaultAsync(ct);
        return id is Guid solicitud ? await BloquearAsync(db, solicitud, tenantId, ct) : null;
    }

    /// <summary>Suelta la cama reservada y sus vecinas. El estado de la solicitud lo cambia quien llama.</summary>
    internal static async Task SoltarReservaAsync(IApplicationDbContext db, IEpisodioUbicacionService ubicaciones, ILocationService locations, SolicitudIngreso s,
        string motivo, CancellationToken ct)
    {
        await ubicaciones.CancelarReservaAsync(db, new CancelarReservaCmd(s.EpisodioId, motivo), ct);
        await HospitalizacionCamas.LevantarVecinasAsync(db, locations, s.EpisodioId, "Reserva liberada", HospitalizacionCamas.OrigenLiberar, ct);
        (s.CamaAsignadaId, s.CamaAsignadaEn, s.CamaAsignadaPorUsuarioId) = (null, null, null);
    }

    /// <summary>NO KEY: no frena a quien solo referencia el episodio (notas, signos, alertas).</summary>
    internal static async Task BloquearEpisodioAsync(IApplicationDbContext db, Guid episodioId, Guid tenantId, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM episodios WHERE id = {episodioId} AND tenant_id = {tenantId} FOR NO KEY UPDATE", ct);
    }

    /// <summary>
    /// Unidad o habitacion mientras se decide una cama. NO KEY por la misma razon: los episodios referencian su unidad.
    /// Siempre unidad, luego habitaciones por id y al final las camas (que bloquea la 8.1).
    /// </summary>
    internal static async Task BloquearNodoAsync(IApplicationDbContext db, Guid locationId, Guid tenantId, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM locations WHERE id = {locationId} AND tenant_id = {tenantId} FOR NO KEY UPDATE", ct);
    }

    internal static async Task BloquearPacienteAsync(IApplicationDbContext db, Guid pacienteId, Guid tenantId, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return;
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM pacientes WHERE id = {pacienteId} AND tenant_id = {tenantId} FOR NO KEY UPDATE", ct);
    }
}
