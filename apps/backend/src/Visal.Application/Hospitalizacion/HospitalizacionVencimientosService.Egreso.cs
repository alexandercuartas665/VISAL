using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>Pasos 8, 9, 10 y 16 del vigilante (Capa 9 doc 4 seccion 4), ola 6.</summary>
public sealed partial class HospitalizacionVencimientosService
{
    /// <summary>O6 (veredicto ola 6): referencia estable del reporte diario de una unidad, sin depender del dia-cama.</summary>
    public static Guid ReferenciaReporte(Guid unidadId, DateOnly fecha) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"reporte|{unidadId:N}|{fecha:yyyy-MM-dd}")));

    /// <summary>Paso 8: alta medica sin salida fisica pasadas SalidaTrasAltaHoras.</summary>
    private async Task<int> AltaSinSalidaAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var limite = c.Ahora.AddHours(-c.Politica.SalidaTrasAltaHoras);
        var vencidas = await (from g in db.EgresosHospitalarios.AsNoTracking()
                              join e in EnUnidad(db, c, EpisodioEstado.Arrived, EpisodioEstado.InProgress) on g.EpisodioId equals e.Id
                              where !g.Anulado && g.SalidaFisicaEn == null && g.AltaMedicaEn != null && g.AltaMedicaEn < limite
                              select new { g.Id, Alta = g.AltaMedicaEn!.Value, e }).ToListAsync(ct);
        await CerrarLosQueYaNoAsync(db, c, HospitalizacionAlertaTipos.AltaSinSalida, vencidas.Select(x => x.e.Id), "Ya salio o se anulo el alta", ct);
        if (vencidas.Count == 0) return 0;
        var rol = await HospitalizacionAlertas.RolAsync(db, c.Politica.RolCoordinacionCamasId, ct);
        var n = 0;
        foreach (var x in vencidas)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.AltaSinSalida, AlertaSeveridad.Info,
                $"Alta sin salida - {x.e.Numero}", $"Alta medica desde las {HospitalizacionHora.Local(x.Alta):dd/MM HH:mm}; la cama sigue ocupada.", x.e, x.Id,
                nameof(EgresoHospitalario), rol: rol), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    /// <summary>
    /// Paso 9: fallecimiento, fuga o abandono sin epicrisis pasadas HorasEpicrisisVencida. D40: el plazo cuenta desde que se
    /// registro la salida (la hora real puede ser anterior).
    /// </summary>
    private async Task<int> EpicrisisPendienteAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var limite = c.Ahora.AddHours(-c.Politica.HorasEpicrisisVencida);
        var tipos = new EpisodioTipoEgreso?[] { EpisodioTipoEgreso.Fallecimiento, EpisodioTipoEgreso.Fuga, EpisodioTipoEgreso.Abandono };
        var pendientes = await (from g in db.EgresosHospitalarios.AsNoTracking()
                                join e in EnUnidad(db, c, EpisodioEstado.Finished) on g.EpisodioId equals e.Id
                                where !g.Anulado && g.EpicrisisDocumentoId == null && g.SalidaFisicaEn != null && tipos.Contains(e.TipoEgreso)
                                    && (g.SalidaRegistradaEn ?? g.SalidaFisicaEn) < limite
                                select new { g.Id, e }).ToListAsync(ct);
        var n = 0;
        foreach (var x in pendientes)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.EpicrisisPendiente, AlertaSeveridad.Advertencia,
                $"Epicrisis pendiente - {x.e.Numero}", "El paciente salio sin epicrisis y el plazo de la sede ya paso.", x.e, x.Id, nameof(EgresoHospitalario)), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    /// <summary>Paso 10: salida fisica sin cierre administrativo pasadas HorasCierreAdministrativoVencido.</summary>
    private async Task<int> SinCierreAdministrativoAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var limite = c.Ahora.AddHours(-c.Politica.HorasCierreAdministrativoVencido);
        var pendientes = await (from g in db.EgresosHospitalarios.AsNoTracking()
                                join e in EnUnidad(db, c, EpisodioEstado.Finished) on g.EpisodioId equals e.Id
                                where !g.Anulado && g.CierreAdministrativoEn == null && g.SalidaFisicaEn != null && g.SalidaFisicaEn < limite
                                select new { g.Id, e }).ToListAsync(ct);
        var n = 0;
        foreach (var x in pendientes)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.EgresoSinCierreAdministrativo, AlertaSeveridad.Info,
                $"Egreso sin cierre administrativo - {x.e.Numero}", "La estancia no pasa a facturacion hasta el cierre administrativo.", x.e, x.Id,
                nameof(EgresoHospitalario)), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    /// <summary>
    /// Paso 16: reporte diario de la unidad al rol de escalamiento, una vez al dia pasada HoraReporteDiario (hora local).
    /// El del dia anterior se cierra al crear el nuevo. Sin HoraReporteDiario no corre.
    /// </summary>
    private async Task<int> ReporteDiarioAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        if (c.Politica.HoraReporteDiario is not TimeOnly hora) return 0;
        var local = HospitalizacionHora.Local(c.Ahora);
        if (TimeOnly.FromDateTime(local.DateTime) < hora) return 0;
        var hoy = DateOnly.FromDateTime(local.DateTime);
        var inicioHoy = new DateTimeOffset(hoy.ToDateTime(TimeOnly.MinValue), local.Offset).ToUniversalTime();
        var delUnidad = db.AlertasClinicas.Where(a => a.Modulo == AlertaModulo.Hospitalizacion && a.Tipo == HospitalizacionAlertaTipos.ReporteDiario
            && a.UnidadLocationId == c.UnidadId);
        if (await delUnidad.AnyAsync(a => a.CreadaEn >= inicioHoy, ct)) return 0;
        // Cada reporte lleva su propia referencia (unidad y fecha): el de ayer se cierra sin tocar otras alertas de la unidad.
        var viejos = await delUnidad.Where(a => a.Estado != AlertaEstado.Cerrada && a.ReferenciaId != null).Select(a => a.ReferenciaId!.Value).ToListAsync(ct);
        if (viejos.Count > 0) await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Hospitalizacion, viejos, "Reemplazado por el reporte de hoy", ct);

        var unidad = await db.Locations.AsNoTracking().FirstAsync(l => l.Id == c.UnidadId, ct);
        var camas = (await HospitalizacionCamas.CamasAsync(db, [unidad], ct)).Select(x => x.Cama).ToList();
        var camaIds = camas.Select(x => x.Id).ToList();
        var ocupadasContingencia = await db.EpisodioUbicaciones.AsNoTracking()
            .CountAsync(u => u.Hasta == null && !u.EsReserva && camaIds.Contains(u.LocationId) && db.Locations.Any(l => l.Id == u.LocationId && l.EsContingencia), ct);
        var payload = new
        {
            contingenciasOcupadas = ocupadasContingencia,
            bloqueadas = camas.Count(x => x.Estado == LocationEstado.Bloqueada),
            mantenimiento = camas.Count(x => x.Estado == LocationEstado.Mantenimiento),
            solicitudesSinCama = await db.SolicitudesIngreso.AsNoTracking().CountAsync(s => s.Estado == SolicitudEstado.Pendiente
                && (s.UnidadSolicitadaId == c.UnidadId || (s.UnidadSolicitadaId == null && c.PrimeraDeLaSede && s.SucursalId == c.SedeId)), ct),
            altasMedicasSinSalida = await (from g in db.EgresosHospitalarios.AsNoTracking()
                                           join e in EnUnidad(db, c, EpisodioEstado.Arrived, EpisodioEstado.InProgress) on g.EpisodioId equals e.Id
                                           where !g.Anulado && g.AltaMedicaEn != null && g.SalidaFisicaEn == null
                                           select g.Id).CountAsync(ct),
            limpiezasAbiertas = await db.TareasLimpieza.AsNoTracking().CountAsync(t => camaIds.Contains(t.LocationId)
                && (t.Estado == TareaLimpiezaEstado.Pendiente || t.Estado == TareaLimpiezaEstado.EnCurso), ct),
            discrepanciasSinResolver = await db.ConteosFisicosCamas.AsNoTracking().CountAsync(x => x.UnidadLocationId == c.UnidadId && !x.Resuelto && x.Discrepancias > 0, ct),
        };
        var rol = await HospitalizacionAlertas.RolAsync(db, c.Politica.EscalarAlertaARolId, ct);
        var a = await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.ReporteDiario, AlertaSeveridad.Info,
            $"Reporte diario - {unidad.Nombre} {hoy:dd/MM}",
            $"Contingencia {payload.contingenciasOcupadas}, bloqueadas {payload.bloqueadas}, mantenimiento {payload.mantenimiento}, solicitudes sin cama "
            + $"{payload.solicitudesSinCama}, altas sin salida {payload.altasMedicasSinSalida}, limpiezas abiertas {payload.limpiezasAbiertas}, "
            + $"conteos con diferencias {payload.discrepanciasSinResolver}.",
            null, null, c.UnidadId, ReferenciaReporte(c.UnidadId, hoy), "ReporteDiario", JsonSerializer.Serialize(payload), rol, null), ct);
        return a.Creada ? 1 : 0;
    }
}
