using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Plazos de una unidad de hospitalizacion (Capa 9 doc 4 seccion 4). Todos salen de la politica de la sede. Cada paso corre
/// en su propia transaccion: uno con error no detiene a los demas. Repetirlo no duplica avisos, y los que dejan de aplicar
/// se cierran solos. Los titulos no llevan datos del paciente.
/// </summary>
public interface IHospitalizacionVencimientosService
{
    /// <summary>
    /// Unidades activas de hospitalizacion de las sedes habilitadas para produccion en su politica. Las sedes en piloto solo
    /// entran con <paramref name="incluirSedesPiloto"/> (Hospitalizacion:Worker:IncluirSedesPiloto, solo en desarrollo).
    /// </summary>
    Task<IReadOnlyList<Guid>> ListarUnidadesAsync(bool incluirSedesPiloto = false, CancellationToken ct = default);
    Task<HospitalizacionVencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default);
}

/// <param name="IntervaloSeg">Cuando volver a procesar la unidad, segun la politica de su sede.</param>
public sealed record HospitalizacionVencimientosResultado(int AlertasCreadas, int ReservasLiberadas, int Escaladas, int PasosConError, int IntervaloSeg);

public sealed partial class HospitalizacionVencimientosService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioUbicacionService ubicaciones,
    ILocationService locations,
    IAlertaClinicaService alertas,
    IHospitalizacionPolicyService politicas,
    ILogger<HospitalizacionVencimientosService> log) : IHospitalizacionVencimientosService
{
    private sealed record Contexto(Guid UnidadId, Guid SedeId, bool PrimeraDeLaSede, HospitalizacionPolicyDto Politica, DateTimeOffset Ahora);

    public async Task<IReadOnlyList<Guid>> ListarUnidadesAsync(bool incluirSedesPiloto = false, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var unidades = await db.Locations.AsNoTracking().Where(l => l.Activo && l.Nivel == LocationNivel.Unidad && l.Servicio == LocationServicio.Hospitalizacion)
            .OrderBy(l => l.Id).ToListAsync(ct);
        if (incluirSedesPiloto) return unidades.Select(u => u.Id).ToList();
        // O1 (ola 4): una sede en piloto o sin aprobar no recibe avisos ni liberaciones automaticas.
        var habilitada = new Dictionary<Guid, bool>();
        var r = new List<Guid>();
        foreach (var u in unidades)
        {
            if (await UrgenciasEpisodioService.SedeDeAsync(db, u, ct) is not Guid sede) continue;
            if (!habilitada.TryGetValue(sede, out var si)) habilitada[sede] = si = (await politicas.GetAsync(sede, ct)).HabilitadoProduccion;
            if (si) r.Add(u.Id);
        }
        return r;
    }

    public async Task<HospitalizacionVencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        Contexto c;
        using (var db = dbFactory.Create())
        {
            var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId, ct) ?? throw new InvalidOperationException("La unidad no existe.");
            var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct) ?? throw new InvalidOperationException("La unidad no tiene sede.");
            var primera = (await HospitalizacionCamas.UnidadesAsync(db, sede, ct)).FirstOrDefault()?.Id == unidadLocationId;
            c = new Contexto(unidadLocationId, sede, primera, await politicas.GetAsync(sede, ct), clock.GetUtcNow());
        }
        var errores = 0;
        async Task<int> Paso(string nombre, Func<IApplicationDbContext, Task<int>> paso)
        {
            try
            {
                using var db = dbFactory.Create();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                var n = await paso(db);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return n;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                errores++;
                log.LogWarning(ex, "HospitalizacionVencimientos paso {Paso} fallo en unidad {Unidad} (ignorado).", nombre, unidadLocationId);
                return 0;
            }
        }

        var creadas = await Paso("solicitud_sin_cama", db => SolicitudSinCamaAsync(db, c, ct));
        creadas += await Paso("reserva_por_vencer", db => ReservaPorVencerAsync(db, c, ct));
        var liberadas = 0;
        foreach (var id in await ReservasVencidasAsync(c, ct))
            liberadas += await Paso("reserva_vencida", db => LiberarReservaAsync(db, id, c, ct));
        creadas += await Paso("estancia", db => EstanciaAsync(db, c, ct));
        creadas += await Paso("permiso_vencido", db => PermisoVencidoAsync(db, c, ct));
        creadas += await Paso("sin_evolucion", db => SinEvolucionAsync(db, c, ct));
        creadas += await Paso("interconsulta", db => InterconsultaAsync(db, c, ct));
        creadas += await Paso("autorizacion", db => AutorizacionAsync(db, c, ct));
        creadas += await Paso("contingencia", db => ContingenciaAsync(db, c, ct));
        creadas += await Paso("plan_cuidado", db => PlanCuidadoAsync(db, c, ct));
        creadas += await Paso("traslado", db => TrasladoAsync(db, c, ct));
        // Ola 6: pasos 8, 9, 10 y 16.
        creadas += await Paso("alta_sin_salida", db => AltaSinSalidaAsync(db, c, ct));
        creadas += await Paso("epicrisis_pendiente", db => EpicrisisPendienteAsync(db, c, ct));
        creadas += await Paso("sin_cierre_administrativo", db => SinCierreAdministrativoAsync(db, c, ct));
        creadas += await Paso("reporte_diario", db => ReporteDiarioAsync(db, c, ct));
        // Limpieza (pasos 4 y 5): la cola es de la sede (camas y boxes), la vigila su primera unidad para no repetir.
        if (c.PrimeraDeLaSede)
        {
            await Paso("limpieza_sin_tarea", db => TareaLimpiezaService.SincronizarAsync(db, tenant, c.SedeId, c.Ahora, ct));
            creadas += await Paso("limpieza_demorada", db => TareaLimpiezaService.DemoradasAsync(db, alertas, c.SedeId, c.Politica.LimpiezaAlertaMin, c.Ahora, ct));
        }
        creadas += await Paso("conteo_fisico", async db => await ConteoFisicoService.PendientesAsync(db, alertas,
            await db.Locations.AsNoTracking().FirstAsync(l => l.Id == c.UnidadId, ct), c.Politica, c.Ahora, ct));
        var escaladas = await Paso("escalamiento", db => EscalarAsync(db, c, ct));
        return new HospitalizacionVencimientosResultado(creadas, liberadas, escaladas, errores, c.Politica.WorkerIntervaloSeg);
    }

    // ---------- cola ----------

    private async Task<int> SolicitudSinCamaAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var limite = c.Ahora.AddMinutes(-c.Politica.SolicitudSinCamaAlertaMin);
        // Las que no piden una unidad las vigila la primera de la sede, para que las vea alguien y no salgan dos veces.
        var pendientes = await (from s in db.SolicitudesIngreso
                                join e in db.Episodios on s.EpisodioId equals e.Id
                                where s.SucursalId == c.SedeId && s.Estado == SolicitudEstado.Pendiente && (s.ProgramadaPara ?? s.SolicitadaEn) < limite
                                    && (s.UnidadSolicitadaId == c.UnidadId || (s.UnidadSolicitadaId == null && c.PrimeraDeLaSede))
                                select new { s, e }).ToListAsync(ct);
        if (pendientes.Count == 0) return 0;
        var rol = await HospitalizacionAlertas.RolAsync(db, c.Politica.RolCoordinacionCamasId, ct);
        var n = 0;
        foreach (var x in pendientes)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.SolicitudSinCama,
                x.s.Prioridad == SolicitudPrioridad.Inmediata ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia, $"Solicitud sin cama - {x.e.Numero}",
                $"Espera cama hace mas de {Duracion(c.Politica.SolicitudSinCamaAlertaMin)}.", x.e, x.s.Id, nameof(SolicitudIngreso),
                new { solicitadaEn = x.s.SolicitadaEn, prioridad = x.s.Prioridad.ToString() }, c.UnidadId, rol), ct);
            x.s.AlertaSinCamaId = a.AlertaId;
            if (a.Creada) n++;
        }
        return n;
    }

    /// <summary>
    /// Desde cuando espera la cama: al reservarla o renovarla. En un ingreso programado el plazo empieza a la hora
    /// programada, porque la cama se aparta con anticipacion.
    /// </summary>
    private static DateTimeOffset EsperaDesde(SolicitudIngreso s) =>
        s.ProgramadaPara is DateTimeOffset p && p > s.CamaAsignadaEn ? p : s.CamaAsignadaEn ?? s.SolicitadaEn;

    private static async Task<List<SolicitudIngreso>> ReservadasAsync(IApplicationDbContext db, Contexto c, int minutos, CancellationToken ct)
    {
        var limite = c.Ahora.AddMinutes(-minutos);
        var candidatas = await db.SolicitudesIngreso.AsNoTracking().Where(s => s.SucursalId == c.SedeId && s.Estado == SolicitudEstado.CamaAsignada
            && s.CamaAsignadaId != null && s.CamaAsignadaEn < limite).OrderBy(s => s.Id).ToListAsync(ct);
        if (candidatas.Count == 0) return [];
        var unidad = await db.Locations.AsNoTracking().Where(l => l.Id == c.UnidadId).ToListAsync(ct);
        var camas = (await HospitalizacionCamas.CamasAsync(db, unidad, ct)).Select(x => x.Cama.Id).ToHashSet();
        return candidatas.Where(s => camas.Contains(s.CamaAsignadaId!.Value) && EsperaDesde(s) < limite).ToList();
    }

    private async Task<int> ReservaPorVencerAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var n = 0;
        foreach (var s in await ReservadasAsync(db, c, c.Politica.ReservaAvisoMin, ct))
        {
            var e = await db.Episodios.AsNoTracking().FirstAsync(x => x.Id == s.EpisodioId, ct);
            var libera = EsperaDesde(s).AddMinutes(c.Politica.ReservaLiberaMin);
            if (libera <= c.Ahora) continue;   // la libera el paso siguiente
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.ReservaVencida, AlertaSeveridad.Advertencia,
                $"Cama reservada sin ocupar - {e.Numero}", $"Si el paciente no llega ni se renueva la reserva, la cama se libera a las {HospitalizacionHora.Local(libera):HH:mm}.",
                e, s.Id, nameof(SolicitudIngreso), new { s.CamaAsignadaEn, liberaEn = libera }, c.UnidadId,
                await HospitalizacionAlertas.RolAsync(db, c.Politica.RolCoordinacionCamasId, ct)), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    private async Task<IReadOnlyList<Guid>> ReservasVencidasAsync(Contexto c, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        return (await ReservadasAsync(db, c, c.Politica.ReservaLiberaMin, ct)).Select(s => s.Id).ToList();
    }

    /// <summary>Segundo plazo (usuario, 2026-12-17): la cama queda libre y la solicitud vuelve a la cola.</summary>
    private async Task<int> LiberarReservaAsync(IApplicationDbContext db, Guid solicitudId, Contexto c, CancellationToken ct)
    {
        var s = await SolicitudesDb.BloquearAsync(db, solicitudId, EpisodiosDb.Tenant(tenant), ct);
        // Mientras esperaba el bloqueo pudo ingresar, renovarse o cambiar de cama.
        if (s.Estado != SolicitudEstado.CamaAsignada || s.CamaAsignadaId is not Guid camaId || EsperaDesde(s).AddMinutes(c.Politica.ReservaLiberaMin) > c.Ahora) return 0;
        var e = await db.Episodios.FirstAsync(x => x.Id == s.EpisodioId, ct);
        var cama = await db.Locations.AsNoTracking().FirstAsync(l => l.Id == camaId, ct);
        await SolicitudesDb.SoltarReservaAsync(db, ubicaciones, locations, s, "La reserva vencio", ct);
        s.Estado = SolicitudEstado.Pendiente;
        await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "La reserva se libero", ct, HospitalizacionAlertaTipos.ReservaVencida);
        await db.SaveChangesAsync(ct);
        await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.ReservaVencida, AlertaSeveridad.Info,
            $"Reserva liberada - {e.Numero}", $"La cama {cama.Codigo ?? cama.Nombre} quedo libre y la solicitud volvio a la cola.", e, camaId, nameof(Location),
            unidadId: c.UnidadId, rol: await HospitalizacionAlertas.RolAsync(db, c.Politica.RolCoordinacionCamasId, ct)), ct);
        audit.Auditar(db, tenant, "hospitalizacion.reserva_vencida", nameof(SolicitudIngreso), s.Id, new { Estado = nameof(SolicitudEstado.CamaAsignada), CamaLocationId = camaId },
            new { Estado = s.Estado.ToString() }, s.TenantId, $"Sin ocupar en {Duracion(c.Politica.ReservaLiberaMin)}");
        return 1;
    }

    // ---------- estancia ----------

    private static IQueryable<Episodio> EnUnidad(IApplicationDbContext db, Contexto c, params EpisodioEstado[] estados) =>
        db.Episodios.Where(e => e.Tipo == EpisodioTipo.Hospitalizacion && e.Activo && e.UnidadActualId == c.UnidadId && estados.Contains(e.Estado));

    /// <summary>Llegada a la primera cama de cada episodio.</summary>
    private static async Task<Dictionary<Guid, DateTimeOffset>> IngresosEnAsync(IApplicationDbContext db, List<Guid> ids, CancellationToken ct) =>
        (await db.EpisodioUbicaciones.AsNoTracking().Where(u => ids.Contains(u.EpisodioId) && !u.EsReserva).Select(u => new { u.EpisodioId, u.Desde }).ToListAsync(ct))
            .GroupBy(u => u.EpisodioId).ToDictionary(g => g.Key, g => g.Min(u => u.Desde));

    /// <summary>Cierra los avisos de la unidad que dejaron de aplicar.</summary>
    private async Task CerrarLosQueYaNoAsync(IApplicationDbContext db, Contexto c, string tipo, IEnumerable<Guid> siguen, string motivo, CancellationToken ct)
    {
        var aplican = siguen.ToHashSet();
        var abiertos = await db.AlertasClinicas.AsNoTracking().Where(a => a.Modulo == AlertaModulo.Hospitalizacion && a.Tipo == tipo && a.Estado != AlertaEstado.Cerrada
            && a.EpisodioId != null && db.Episodios.Any(e => e.Id == a.EpisodioId && e.UnidadActualId == c.UnidadId)).Select(a => a.EpisodioId!.Value).Distinct().ToListAsync(ct);
        foreach (var id in abiertos.Where(id => !aplican.Contains(id))) await HospitalizacionAlertas.CerrarAsync(alertas, db, id, motivo, ct, tipo);
    }

    private async Task<int> EstanciaAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var eps = await EnUnidad(db, c, EpisodioEstado.Arrived, EpisodioEstado.InProgress, EpisodioEstado.OnLeave).ToListAsync(ct);
        var ids = eps.Select(e => e.Id).ToList();
        var desde = await IngresosEnAsync(db, ids, ct);
        var ingresos = await db.HospitalizacionIngresos.AsNoTracking().Where(i => ids.Contains(i.EpisodioId)).ToDictionaryAsync(i => i.EpisodioId, i => i.Id, ct);
        var n = 0;
        foreach (var e in eps)
        {
            if (!desde.TryGetValue(e.Id, out var llegada) || !ingresos.TryGetValue(e.Id, out var ingresoId)) continue;
            var dias = HospitalizacionLectura.Dias(llegada, c.Ahora);
            if (dias < c.Politica.EstanciaProlongadaDias) continue;
            var critica = dias >= c.Politica.EstanciaCriticaDias;
            // Dos avisos distintos: al pasar a critica el primero se cierra, asi el segundo avisa aunque el primero tuviera acuse.
            if (critica && !await db.AlertasClinicas.AnyAsync(a => a.EpisodioId == e.Id && a.Tipo == HospitalizacionAlertaTipos.EstanciaProlongada
                    && a.ReferenciaId == e.Id && a.Estado != AlertaEstado.Cerrada, ct))
                await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "La estancia paso a critica", ct, HospitalizacionAlertaTipos.EstanciaProlongada);
            var aviso = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.EstanciaProlongada,
                critica ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia, $"Estancia {(critica ? "critica" : "prolongada")} - {e.Numero}", $"Lleva {dias} dias hospitalizado.",
                e, critica ? e.Id : ingresoId, critica ? nameof(Episodio) : nameof(HospitalizacionIngreso), new { dias }), ct);
            if (aviso.Creada) n++;
        }
        return n;
    }

    private async Task<int> PermisoVencidoAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var vencidos = await (from p in db.PermisosSalida
                              join e in EnUnidad(db, c, EpisodioEstado.OnLeave) on p.EpisodioId equals e.Id
                              join i in db.HospitalizacionIngresos on e.Id equals i.EpisodioId
                              where p.Estado == PermisoSalidaEstado.Vigente && p.RetornoEsperadoEn < c.Ahora
                              select new { p, e, i.RiesgoFuga }).ToListAsync(ct);
        var n = 0;
        foreach (var x in vencidos)
        {
            x.p.Estado = PermisoSalidaEstado.Vencido;
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.PermisoSalidaVencido,
                x.RiesgoFuga ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia, $"No ha regresado del permiso - {x.e.Numero}",
                $"Debia regresar a las {HospitalizacionHora.Local(x.p.RetornoEsperadoEn):HH:mm}.", x.e, x.p.Id, nameof(PermisoSalida), new { x.p.RetornoEsperadoEn }), ct);
            x.p.AlertaVencidoId = a.AlertaId;
            if (a.Creada) n++;
        }
        return n;
    }

    private async Task<int> SinEvolucionAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var eps = await EnUnidad(db, c, EpisodioEstado.InProgress).ToListAsync(ct);
        var ids = eps.Select(e => e.Id).ToList();
        var ultimas = await HospitalizacionLectura.UltimasEvolucionesAsync(db, ids, ct);
        var desde = await IngresosEnAsync(db, ids, ct);
        var limite = c.Ahora.AddHours(-c.Politica.EvolucionSinRegistroHoras);
        var sin = eps.Where(e => (ultimas.TryGetValue(e.Id, out var u) ? u : desde.GetValueOrDefault(e.Id, e.FechaInicio)) < limite).ToList();
        await CerrarLosQueYaNoAsync(db, c, HospitalizacionAlertaTipos.SinEvolucion24h, sin.Select(e => e.Id), "Ya tiene evolucion", ct);
        var n = 0;
        foreach (var e in sin)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.SinEvolucion24h, AlertaSeveridad.Advertencia,
                $"Sin evolucion medica - {e.Numero}", $"Mas de {c.Politica.EvolucionSinRegistroHoras} horas sin registro.", e), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    private async Task<int> InterconsultaAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var vencidas = await (from i in db.Interconsultas
                              join e in EnUnidad(db, c, EpisodioEstado.InProgress, EpisodioEstado.OnLeave) on i.EpisodioId equals e.Id
                              where (i.Estado == InterconsultaEstado.Solicitada || i.Estado == InterconsultaEstado.Aceptada) && i.VenceEn < c.Ahora
                              select new { i, e }).ToListAsync(ct);
        var n = 0;
        foreach (var x in vencidas)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.InterconsultaSinRespuesta,
                x.i.Prioridad == InterconsultaPrioridad.Urgente ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia, $"Interconsulta sin respuesta - {x.e.Numero}",
                x.i.EspecialidadNombre, x.e, x.i.Id, nameof(Interconsulta), new { x.i.VenceEn, prioridad = x.i.Prioridad.ToString() }), ct);
            x.i.AlertaId = a.AlertaId;
            if (a.Creada) n++;
        }
        return n;
    }

    private async Task<int> AutorizacionAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var limite = c.Ahora.AddHours(c.Politica.HorasAvisoAutorizacionVence);
        var porVencer = await (from i in db.HospitalizacionIngresos.AsNoTracking()
                               join e in EnUnidad(db, c, EpisodioEstado.Arrived, EpisodioEstado.InProgress, EpisodioEstado.OnLeave) on i.EpisodioId equals e.Id
                               where i.AutorizacionVenceEn != null && i.AutorizacionVenceEn < limite
                               select new { Vence = i.AutorizacionVenceEn!.Value, i.Id, e }).ToListAsync(ct);
        await CerrarLosQueYaNoAsync(db, c, HospitalizacionAlertaTipos.AutorizacionVencida, porVencer.Select(x => x.e.Id), "Se actualizo la autorizacion", ct);
        var n = 0;
        foreach (var x in porVencer)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.AutorizacionVencida, AlertaSeveridad.Info,
                $"Autorizacion por vencer - {x.e.Numero}", $"Vence el {HospitalizacionHora.Local(x.Vence):dd/MM/yyyy HH:mm}.", x.e, x.Id, nameof(HospitalizacionIngreso)), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    private async Task<int> ContingenciaAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var enContingencia = await (from u in db.EpisodioUbicaciones.AsNoTracking()
                                    join l in db.Locations.AsNoTracking() on u.LocationId equals l.Id
                                    join e in EnUnidad(db, c, EpisodioEstado.Arrived, EpisodioEstado.InProgress, EpisodioEstado.OnLeave) on u.EpisodioId equals e.Id
                                    where u.Hasta == null && !u.EsReserva && l.EsContingencia
                                    select new { e, l }).ToListAsync(ct);
        var n = 0;
        foreach (var x in enContingencia)
            if ((await HospitalizacionAlertas.ContingenciaAsync(alertas, db, x.e.Id, x.e.PacienteId, c.UnidadId, x.l, ct)).Creada) n++;
        if (enContingencia.Count <= c.Politica.MaxContingenciaPorUnidad)
        {
            await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Hospitalizacion, [c.UnidadId], "La contingencia bajo del maximo", ct);
            return n;
        }
        var a = await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.ContingenciaActiva, AlertaSeveridad.Critica,
            "La unidad supera su maximo de contingencia", $"Hay {enContingencia.Count} pacientes en contingencia; el maximo es {c.Politica.MaxContingenciaPorUnidad}.", null, null,
            c.UnidadId, c.UnidadId, nameof(Location), null, await HospitalizacionAlertas.RolAsync(db, c.Politica.RolCoordinacionCamasId, ct), null), ct);
        return a.Creada ? n + 1 : n;
    }

    private async Task<int> PlanCuidadoAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var limite = c.Ahora.AddHours(-c.Politica.HorasPlanCuidadoVencido);
        var vencidos = await (from p in db.PlanesCuidadoEnfermeria.AsNoTracking()
                              join e in EnUnidad(db, c, EpisodioEstado.InProgress) on p.EpisodioId equals e.Id
                              where p.Vigente && !p.Anulado && p.OcurridoEn < limite
                              select new { p.Id, e }).ToListAsync(ct);
        // O3 (ola 4): de permiso no hay valoracion que hacer; el aviso se cierra y vuelve si regresa sin plan nuevo.
        await CerrarLosQueYaNoAsync(db, c, HospitalizacionAlertaTipos.PlanCuidadoVencido, vencidos.Select(x => x.e.Id), "Ya no aplica", ct);
        var n = 0;
        foreach (var x in vencidos)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.PlanCuidadoVencido, AlertaSeveridad.Advertencia,
                $"Plan de cuidados vencido - {x.e.Numero}", $"Mas de {c.Politica.HorasPlanCuidadoVencido} horas sin una nueva valoracion.", x.e, x.Id, nameof(PlanCuidadoEnfermeria)), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    /// <summary>Le avisa a la unidad que debe recibir, no a la que entrega.</summary>
    private async Task<int> TrasladoAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        var vencidos = await (from t in db.TrasladosPendientes.AsNoTracking()
                              join e in db.Episodios.AsNoTracking() on t.EpisodioId equals e.Id
                              where t.UnidadDestinoId == c.UnidadId && (t.Estado == TrasladoPendienteEstado.EnCola || t.Estado == TrasladoPendienteEstado.EnTraslado)
                                  && t.VenceEn != null && t.VenceEn < c.Ahora
                              select new { t.Id, t.SolicitadoEn, e }).ToListAsync(ct);
        var n = 0;
        foreach (var x in vencidos)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.TrasladoSinRecibir, AlertaSeveridad.Advertencia,
                $"Traslado sin recibir - {x.e.Numero}", $"Se pidio a las {HospitalizacionHora.Local(x.SolicitadoEn):HH:mm}. Recibelo o cancelalo.", x.e, x.Id, nameof(TrasladoPendiente),
                unidadId: c.UnidadId), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    private async Task<int> EscalarAsync(IApplicationDbContext db, Contexto c, CancellationToken ct)
    {
        if (c.Politica.EscalarAlertaARolId is not Guid rolId) return 0;
        var limite = c.Ahora.AddMinutes(-c.Politica.EscalarAlertaSinAcuseMin);
        var ids = await db.AlertasClinicas.Where(a => a.Modulo == AlertaModulo.Hospitalizacion && a.Estado == AlertaEstado.Abierta && a.UnidadLocationId == c.UnidadId
            && a.CreadaEn < limite).Select(a => a.Id).ToListAsync(ct);
        if (ids.Count == 0) return 0;
        var rol = await db.Roles.AsNoTracking().Where(r => r.Id == rolId && r.Activo).Select(r => r.Nombre).FirstOrDefaultAsync(ct);
        if (rol is null)
        {
            log.LogWarning("HospitalizacionVencimientos: el rol de escalamiento {Rol} no existe o esta inactivo; {N} alertas sin escalar en unidad {Unidad}.", rolId, ids.Count, c.UnidadId);
            return 0;
        }
        var n = 0;
        foreach (var id in ids)
            if (await alertas.EscalarAsync(db, id, rol, rolId, ct)) n++;
        return n;
    }

    private static string Duracion(int minutos) => minutos % 60 == 0 ? minutos == 60 ? "1 hora" : $"{minutos / 60} horas" : $"{minutos} minutos";
}
