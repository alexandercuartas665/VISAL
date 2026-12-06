using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 4A (doc 4 seccion 4, pasos 1-6; C1, C3, C10, C16). Lo que hace el worker en UNA unidad del tenant
/// ambiente, con la politica de la sede de esa unidad: ninguna constante clinica vive aqui. Cada paso corre en su
/// propio contexto y transaccion, con try/catch: un paso con error no detiene a los demas. Idempotente: un segundo
/// tick (o un reinicio) no duplica alertas (CrearSiNoExisteAsync + ReevaluacionProgramada.AlertaId).
/// Ola 5A: paso 5 ampliado (D29/F4: la prealerta vencida libera la reserva del box), paso 7 (saturacion automatica, F10)
/// y paso 8 (hitos de codigos vencidos segun la foto del checklist, F11).
/// </summary>
public interface IUrgenciasVencimientosService
{
    /// <summary>
    /// Unidades activas nivel Unidad, servicio Urgencias, del tenant ambiente. Ola 6A (G10): tambien las de servicio
    /// Observacion, donde siguen los episodios de urgencias pasados a observacion sin hijo (reevaluaciones, NN, barrido).
    /// </summary>
    Task<IReadOnlyList<Guid>> ListarUnidadesAsync(CancellationToken ct = default);
    Task<VencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default);
}

/// <param name="IntervaloSeg">WorkerIntervaloSeg de la politica de la sede de la unidad (cuando volver a correrla).</param>
public sealed record VencimientosResultado(int ReevaluacionesVencidas, int TiempoObjetivo, int CriticosSinUbicacion, int NnProlongados,
    int PrealertasSinLlegada, int Escaladas, int PasosConError, int IntervaloSeg, int SaturacionDeclarada = 0, int HitosVencidos = 0,
    int TerminalesBarridos = 0, int ReservasVencidas = 0)
{
    public int AlertasCreadas => ReevaluacionesVencidas + TiempoObjetivo + CriticosSinUbicacion + NnProlongados + PrealertasSinLlegada + HitosVencidos;
}

public sealed class UrgenciasVencimientosService(
    IApplicationDbContextFactory dbFactory,
    TimeProvider clock,
    IUrgenciasPolicyService politicas,
    IAlertaClinicaService alertas,
    ILogger<UrgenciasVencimientosService> log,
    IEpisodioUbicacionService ubicaciones,
    IAuditWriter audit,
    ITenantContext tenant,
    ISaturacionService saturacion) : IUrgenciasVencimientosService
{
    public async Task<IReadOnlyList<Guid>> ListarUnidadesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Ola 8A (O6 de la 6A): las unidades de Observacion solo cuentan en sedes con una unidad de urgencias activa
        // (sede resuelta por la jerarquia de ubicaciones, como en el tablero).
        var unidades = await db.Locations.AsNoTracking()
            .Where(l => l.Activo && l.Nivel == LocationNivel.Unidad
                && (l.Servicio == LocationServicio.Urgencias || l.Servicio == LocationServicio.Observacion))
            .OrderBy(l => l.Id).ToListAsync(ct);
        var sedesConUrgencias = new HashSet<Guid>();
        foreach (var u in unidades.Where(u => u.Servicio == LocationServicio.Urgencias))
            if (await UrgenciasEpisodioService.SedeDeAsync(db, u, ct) is Guid s) sedesConUrgencias.Add(s);
        var r = new List<Guid>();
        foreach (var u in unidades)
            if (u.Servicio == LocationServicio.Urgencias
                || (await UrgenciasEpisodioService.SedeDeAsync(db, u, ct) is Guid s && sedesConUrgencias.Contains(s)))
                r.Add(u.Id);
        return r;
    }

    public async Task<VencimientosResultado> ProcesarUnidadAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        UrgenciasPolicyDto politica;
        bool esUrgencias;
        using (var db = dbFactory.Create())
        {
            var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId, ct)
                ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
            esUrgencias = unidad.Servicio == LocationServicio.Urgencias;
            var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct)
                ?? throw new InvalidOperationException("La unidad de urgencias no tiene sede.");
            politica = await politicas.GetAsync(sede, ct);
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
                // Sin PHI (C16): solo el paso y la unidad.
                log.LogWarning(ex, "UrgenciasVencimientos paso {Paso} fallo en unidad {Unidad} (ignorado).", nombre, unidadLocationId);
                return 0;
            }
        }

        var r1 = await Paso("reevaluaciones", db => ReevaluacionesVencidasAsync(db, unidadLocationId, politica, ct));
        var r2 = await Paso("tiempo_objetivo", db => TiempoObjetivoAsync(db, unidadLocationId, ct));
        var r3 = await Paso("critico_sin_ubicacion", db => CriticoSinUbicacionAsync(db, unidadLocationId, politica, ct));
        var r4 = await Paso("nn_prolongado", db => NnProlongadoAsync(db, unidadLocationId, politica, ct));
        var r5 = await Paso("prealerta_sin_llegada", db => PrealertaSinLlegadaAsync(db, unidadLocationId, politica, ct));
        var r6 = await Paso("escalamiento", db => EscalarAsync(db, unidadLocationId, politica, ct));
        // La saturacion es de la unidad de urgencias; una unidad de observacion no la declara (Ola 6A, G10).
        var r7 = esUrgencias ? await Paso("saturacion", db => saturacion.DeclararAutomaticoAsync(db, unidadLocationId, politica, ct)) : 0;
        var r8 = await Paso("hitos_codigos", db => HitosVencidosAsync(db, unidadLocationId, ct));
        var r9 = await Paso("barrido_terminales", db => BarrerTerminalesAsync(db, unidadLocationId, ct));
        // Ola 8D (U8, P2): solo con ReservaTraumaMin configurado (si no, la reserva vence con la prealerta, paso 5).
        var r10 = politica.ReservaTraumaMin is int reservaMin
            ? await Paso("reserva_vencida", db => ReservasVencidasAsync(db, unidadLocationId, reservaMin, ct)) : 0;
        return new VencimientosResultado(r1, r2, r3, r4, r5, r6, errores, politica.WorkerIntervaloSeg, r7, r8, r9, r10);
    }

    // ---------- pasos ----------

    /// <summary>Paso 1: pendiente vencida -> Vencida + alerta (Critica si el nivel vigente es critico segun la politica).</summary>
    private async Task<int> ReevaluacionesVencidasAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var abiertos = AbiertosDeUnidad(db, unidad);
        var vencidas = await db.ReevaluacionesProgramadas
            .Where(r => r.Estado == ReevaluacionEstado.Pendiente && r.VenceEn < ahora && abiertos.Any(e => e.Id == r.EpisodioId))
            .ToListAsync(ct);
        if (vencidas.Count == 0) return 0;
        var epIds = vencidas.Select(r => r.EpisodioId).Distinct().ToList();
        var eps = await db.Episodios.Where(e => epIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        var niveles = await NivelesVigentesAsync(db, epIds, ct);
        var creadas = 0;
        foreach (var r in vencidas)
        {
            var e = eps[r.EpisodioId];
            r.Estado = ReevaluacionEstado.Vencida;
            r.VencidaDetectadaEn = ahora;
            if (r.AlertaId is not null) continue;   // ancla C3
            var nivel = niveles.GetValueOrDefault(e.Id);
            var critico = nivel is int n && EsCritico(n, politica);
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.ReevaluacionVencida,
                critico ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia,
                $"Reevaluacion vencida - {e.Numero}" + (nivel is int nv ? $" N{nv}" : ""), null, e, r.Id, nameof(ReevaluacionProgramada),
                new { venceEn = r.VenceEn, nivel, minutosExcedidos = (int)Math.Floor((ahora - r.VenceEn).TotalMinutes) }), ct);
            r.AlertaId = a.AlertaId;
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 2: Triaged sin box con el tiempo objetivo del triaje vigente excedido.</summary>
    private async Task<int> TiempoObjetivoAsync(IApplicationDbContext db, Guid unidad, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var creadas = 0;
        foreach (var (e, t) in await EnEsperaConTriajeAsync(db, unidad, ct))
        {
            if (t.SinObjetivo) continue;   // 8G V1: el abreviado negro no tiene tiempo objetivo
            var minutos = (ahora - t.OcurridoEn).TotalMinutes;
            if (minutos <= t.TiempoObjetivoMin) continue;
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.TiempoObjetivoExcedido, AlertaSeveridad.Advertencia,
                $"Tiempo objetivo excedido - {e.Numero} N{t.NivelFinal}", null, e,
                payload: new { nivel = t.NivelFinal, t.TiempoObjetivoMin, minutosEspera = (int)Math.Floor(minutos) }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 3: Triaged con nivel critico (politica) sin box por mas de CriticoSinUbicacionMin.</summary>
    private async Task<int> CriticoSinUbicacionAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var creadas = 0;
        foreach (var (e, t) in await EnEsperaConTriajeAsync(db, unidad, ct))
        {
            if (!EsCritico(t.NivelFinal, politica) || (ahora - t.OcurridoEn).TotalMinutes <= politica.CriticoSinUbicacionMin) continue;
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.CriticoSinUbicacion, AlertaSeveridad.Critica,
                $"Critico sin box - {e.Numero} N{t.NivelFinal}", null, e,
                payload: new { nivel = t.NivelFinal, politica.CriticoSinUbicacionMin }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>Paso 4: NN abierto (llegado) por mas de NnProlongadoHoras desde el inicio del episodio.</summary>
    private async Task<int> NnProlongadoAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var limite = clock.GetUtcNow().AddHours(-politica.NnProlongadoHoras);
        var nn = await AbiertosDeUnidad(db, unidad).Where(e => e.EsNn && e.Estado != EpisodioEstado.Planned && e.FechaInicio < limite).ToListAsync(ct);
        var creadas = 0;
        foreach (var e in nn)
        {
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.NnProlongado, AlertaSeveridad.Info,
                $"NN sin identificar > {politica.NnProlongadoHoras} h - {e.Numero}", null, e, payload: new { politica.NnProlongadoHoras }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    /// <summary>
    /// Paso 5: prealerta Planned con PrealertaEn + ETA + PrealertaSinLlegadaMin vencido. D29 (F4): si tiene box reservado por
    /// un codigo, en la misma transaccion se libera (8.1) con auditoria urgencias.reserva_trauma_vencida y la alerta lleva
    /// PayloadJson.reservaLiberada = true. Ola 8D (U8, Q-8D-1): con ReservaTraumaMin configurado este paso solo alerta; la
    /// reserva la libera su propio tiempo (paso reserva_vencida).
    /// </summary>
    private async Task<int> PrealertaSinLlegadaAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var pre = await (from e in AbiertosDeUnidad(db, unidad).Where(e => e.Estado == EpisodioEstado.Planned)
                         join i in db.UrgenciasIngresos on e.Id equals i.EpisodioId
                         where i.PrealertaEn != null
                         select new { e, i.PrealertaEn, i.EtaMinutos }).ToListAsync(ct);
        var creadas = 0;
        foreach (var p in pre)
        {
            var limite = p.PrealertaEn!.Value.AddMinutes((p.EtaMinutos ?? 0) + politica.PrealertaSinLlegadaMin);
            if (limite >= ahora) continue;
            var reserva = politica.ReservaTraumaMin is null ? await UrgenciasEpisodioService.ReservaAbiertaAsync(db, p.e.Id, ct) : null;
            var cmd = reserva is null
                ? UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.PrealertaSinLlegada, AlertaSeveridad.Advertencia,
                    $"Prealerta sin llegada - {p.e.Numero}", null, p.e, payload: new { p.PrealertaEn, p.EtaMinutos, politica.PrealertaSinLlegadaMin })
                : UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.PrealertaSinLlegada, AlertaSeveridad.Advertencia,
                    $"Prealerta sin llegada - {p.e.Numero}", "Se libero el box reservado.", p.e,
                    payload: new { p.PrealertaEn, p.EtaMinutos, politica.PrealertaSinLlegadaMin, reservaLiberada = true });
            var a = await alertas.CrearSiNoExisteAsync(db, cmd, ct);
            if (a.Creada) creadas++;
            if (reserva is Guid box)
            {
                if (!a.Creada) await alertas.ActualizarPayloadAsync(db, a.AlertaId, cmd.PayloadJson, ct);
                await ubicaciones.CancelarReservaAsync(db, new CancelarReservaCmd(p.e.Id, "Vencio el tiempo de la prealerta"), ct);
                audit.Auditar(db, tenant, "urgencias.reserva_trauma_vencida", nameof(Episodio), p.e.Id, new { BoxReservado = box },
                    new { BoxReservado = (Guid?)null }, p.e.TenantId, "Vencio el tiempo de la prealerta");
            }
        }
        return creadas;
    }

    public const string MotivoReservaVencida = "Vencio el tiempo de la reserva";

    /// <summary>
    /// Ola 8D (U8, P2): reserva abierta de un codigo sobre una prealerta Planned cuyo inicio (EpisodioUbicacion.Desde) +
    /// ReservaTraumaMin ya paso -> se libera (8.1 CancelarReservaAsync) con la auditoria existente
    /// urgencias.reserva_trauma_vencida y la alerta PrealertaSinLlegada con reservaLiberada = true (o su payload
    /// actualizado si ya existia). Idempotente: liberada la reserva, el siguiente tick no la encuentra.
    /// </summary>
    private async Task<int> ReservasVencidasAsync(IApplicationDbContext db, Guid unidad, int reservaMin, CancellationToken ct)
    {
        var limite = clock.GetUtcNow().AddMinutes(-reservaMin);
        var vencidas = await (from e in AbiertosDeUnidad(db, unidad).Where(e => e.Estado == EpisodioEstado.Planned)
                              join u in db.EpisodioUbicaciones on e.Id equals u.EpisodioId
                              where u.EsReserva && u.Hasta == null && u.Desde < limite
                              select new { e, u.LocationId, u.Desde }).ToListAsync(ct);
        var liberadas = 0;
        foreach (var v in vencidas)
        {
            var cmd = UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.PrealertaSinLlegada, AlertaSeveridad.Advertencia,
                $"Prealerta sin llegada - {v.e.Numero}", "Se libero el box reservado: vencio el tiempo de la reserva.", v.e,
                payload: new { reservaDesde = v.Desde, reservaTraumaMin = reservaMin, reservaLiberada = true });
            var a = await alertas.CrearSiNoExisteAsync(db, cmd, ct);
            if (!a.Creada) await alertas.ActualizarPayloadAsync(db, a.AlertaId, cmd.PayloadJson, ct);
            await ubicaciones.CancelarReservaAsync(db, new CancelarReservaCmd(v.e.Id, MotivoReservaVencida), ct);
            audit.Auditar(db, tenant, "urgencias.reserva_trauma_vencida", nameof(Episodio), v.e.Id, new { BoxReservado = v.LocationId },
                new { BoxReservado = (Guid?)null }, v.e.TenantId, MotivoReservaVencida);
            liberadas++;
        }
        return liberadas;
    }

    /// <summary>Paso 6 (C10): alertas de urgencias de la unidad sin acuse en EscalarAlertaSinAcuseMin -> rol de la politica.</summary>
    private async Task<int> EscalarAsync(IApplicationDbContext db, Guid unidad, UrgenciasPolicyDto politica, CancellationToken ct)
    {
        if (politica.EscalarAlertaARolId is not Guid rolId) return 0;
        var limite = clock.GetUtcNow().AddMinutes(-politica.EscalarAlertaSinAcuseMin);
        var ids = await db.AlertasClinicas.Where(a => a.Modulo == AlertaModulo.Urgencias && a.Estado == AlertaEstado.Abierta
                && a.UnidadLocationId == unidad && a.CreadaEn < limite).Select(a => a.Id).ToListAsync(ct);
        if (ids.Count == 0) return 0;
        var rol = await db.Roles.AsNoTracking().Where(r => r.Id == rolId && r.Activo).Select(r => r.Nombre).FirstOrDefaultAsync(ct);
        if (rol is null)
        {
            log.LogWarning("UrgenciasVencimientos: el rol de escalamiento {Rol} no existe o esta inactivo; {N} alertas sin escalar en unidad {Unidad}.",
                rolId, ids.Count, unidad);
            return 0;
        }
        var n = 0;
        foreach (var id in ids)
            if (await alertas.EscalarAsync(db, id, rol, rolId, ct)) n++;
        return n;
    }

    /// <summary>
    /// Paso 8 (F11): codigos activos de la unidad con un hito del checklist (foto) sin marcar y objetivoMin vencido desde la
    /// activacion -> alerta CodigoActivado con PayloadJson.hitoVencido; idempotente por codigo e hito (ReferenciaId estable).
    /// </summary>
    private async Task<int> HitosVencidosAsync(IApplicationDbContext db, Guid unidad, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var activos = await db.CodigosActivacion.AsNoTracking()
            .Where(c => c.UnidadLocationId == unidad && c.CanceladoEn == null && c.CerradoEn == null && c.ChecklistJson != null).ToListAsync(ct);
        if (activos.Count == 0) return 0;
        var epIds = activos.Where(c => c.EpisodioId != null).Select(c => c.EpisodioId!.Value).Distinct().ToList();
        var eps = await db.Episodios.AsNoTracking().Where(e => epIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, ct);
        var creadas = 0;
        foreach (var c in activos)
        {
            var hitos = CodigoActivacionService.LeerHitos(c.HitosJson);
            foreach (var i in CodigoActivacionService.LeerChecklist(c.ChecklistJson))
            {
                if (i.ObjetivoMin is not int min || c.ActivadoEn.AddMinutes(min) >= ahora) continue;
                if (hitos.Any(h => string.Equals(h.Hito, i.Hito, StringComparison.OrdinalIgnoreCase))) continue;
                var e = c.EpisodioId is Guid ep ? eps.GetValueOrDefault(ep) : null;
                var a = await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado,
                    i.Obligatorio ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia,
                    $"Codigo {c.Tipo}: hito {i.Hito} vencido" + (e is null ? "" : $" - {e.Numero}"), $"Objetivo {min} min desde la activacion.",
                    e?.Id, e?.PacienteId, unidad, CodigoActivacionService.ReferenciaHito(c.Id, i.Hito), CodigoActivacionService.ReferenciaTipoCodigo,
                    System.Text.Json.JsonSerializer.Serialize(new { codigoId = c.Id, tipo = c.Tipo, hitoVencido = i.Hito, objetivoMin = min }), null, null), ct);
                if (a.Creada) creadas++;
            }
        }
        return creadas;
    }

    // ---------- helpers ----------

    public static bool EsCritico(int nivel, UrgenciasPolicyDto politica) =>
        politica.OrdenNivelesAscendente ? nivel <= politica.NivelCriticoMax : nivel >= politica.NivelCriticoMax;

    /// <summary>
    /// Paso 9 (Ola 6A, Q11, resuelve la O3 de la 5A): episodios de urgencias TERMINALES de la unidad que quedaron con
    /// codigos activos, reevaluaciones pendientes o alertas abiertas (p. ej. si fallo la 2a transaccion de CancelarAsync,
    /// o el episodio se cerro/anulo por fuera de urgencias). Los cierra con "Episodio terminado" y auditoria. Respeta las
    /// alertas que sobreviven al cierre (G12). Nunca toca HC ni la 8.1. Idempotente: la segunda pasada no encuentra nada.
    /// </summary>
    private async Task<int> BarrerTerminalesAsync(IApplicationDbContext db, Guid unidad, CancellationToken ct)
    {
        const string motivo = "Episodio terminado";
        var terminales = db.Episodios.Where(e => e.Tipo == EpisodioTipo.Urgencias && e.UnidadActualId == unidad
            && (e.Estado == EpisodioEstado.Finished || e.Estado == EpisodioEstado.Cancelled || e.Estado == EpisodioEstado.EnteredInError));
        var tenantId = EpisodiosDb.Tenant(tenant);
        var ahora = clock.GetUtcNow();
        var n = 0;
        var codigos = await db.CodigosActivacion
            .Where(c => c.EpisodioId != null && c.CanceladoEn == null && c.CerradoEn == null && terminales.Any(e => e.Id == c.EpisodioId)).ToListAsync(ct);
        foreach (var c in codigos)
        {
            c.CanceladoEn = ahora;
            c.MotivoCancelacion = motivo;
            audit.Auditar(db, tenant, "urgencias.codigo_cancelar", nameof(CodigoActivacion), c.Id, new { Activo = true },
                new { Activo = false, c.CanceladoEn, PorBarrido = true }, tenantId);
            n++;
        }
        foreach (var r in await db.ReevaluacionesProgramadas
                     .Where(r => r.Estado == ReevaluacionEstado.Pendiente && terminales.Any(e => e.Id == r.EpisodioId)).ToListAsync(ct))
        {
            r.Estado = ReevaluacionEstado.Cancelada;
            r.CanceladaMotivo = motivo;
            n++;
        }
        if (codigos.Count > 0)
        {
            await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Urgencias, codigos.Select(c => c.Id).ToList(), motivo, ct);
            await db.SaveChangesAsync(ct);   // D-6A-10: paliativo que se queda; desde IMP-94 el servicio de alertas ya no re-cierra lo cerrado en memoria
        }
        var vivas = await db.AlertasClinicas
            .Where(a => a.Modulo == AlertaModulo.Urgencias && a.Estado != AlertaEstado.Cerrada && a.EpisodioId != null
                && terminales.Any(e => e.Id == a.EpisodioId))
            .Select(a => new { a.EpisodioId, a.Tipo }).ToListAsync(ct);
        if (vivas.Count > 0)
        {
            var epIds = vivas.Select(a => a.EpisodioId!.Value).Distinct().ToList();
            var extras = await db.Episodios.AsNoTracking().Where(e => epIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.DatosExtraJson, ct);
            foreach (var g in vivas.GroupBy(a => a.EpisodioId!.Value))
            {
                var sobreviven = UrgenciasDatosExtra.TiposQueSobreviven(extras.GetValueOrDefault(g.Key));
                var tipos = g.Select(a => a.Tipo).Distinct().Where(t => !sobreviven.Contains(t)).ToList();
                if (tipos.Count > 0) n += await alertas.CerrarPorEpisodioAsync(db, g.Key, AlertaModulo.Urgencias, tipos, motivo, ct);
            }
        }
        return n;
    }

    private static IQueryable<Episodio> AbiertosDeUnidad(IApplicationDbContext db, Guid unidad) =>
        db.Episodios.Where(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.UnidadActualId == unidad
            && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError);

    /// <summary>8G (V1): SinObjetivo = abreviado NEGRO (decidido por el color, nunca por TiempoObjetivoMin = 0).</summary>
    private sealed record TriajeVigente(Guid EpisodioId, int NivelFinal, DateTimeOffset OcurridoEn, int TiempoObjetivoMin, bool SinObjetivo = false);

    /// <summary>Triaged sin box de la unidad con su triaje vigente (dos consultas).</summary>
    private static async Task<IReadOnlyList<(Episodio E, TriajeVigente T)>> EnEsperaConTriajeAsync(IApplicationDbContext db, Guid unidad, CancellationToken ct)
    {
        var eps = await AbiertosDeUnidad(db, unidad).Where(e => e.Estado == EpisodioEstado.Triaged && e.UbicacionActualId == null).ToListAsync(ct);
        if (eps.Count == 0) return [];
        var vig = await VigentesAsync(db, eps.Select(e => e.Id).ToList(), ct);
        return eps.Where(e => vig.ContainsKey(e.Id)).Select(e => (e, vig[e.Id])).ToList();
    }

    private static async Task<Dictionary<Guid, TriajeVigente>> VigentesAsync(IApplicationDbContext db, List<Guid> epIds, CancellationToken ct)
    {
        var filas = await db.Triajes.AsNoTracking().Where(t => epIds.Contains(t.EpisodioId))
            .Select(t => new { t.EpisodioId, t.Secuencia, t.NivelFinal, t.OcurridoEn, t.TiempoObjetivoMin, t.Tipo, t.RespuestasJson }).ToListAsync(ct);
        return filas.GroupBy(t => t.EpisodioId).ToDictionary(g => g.Key, g =>
        {
            var v = g.OrderByDescending(t => t.Secuencia).First();
            return new TriajeVigente(v.EpisodioId, v.NivelFinal, v.OcurridoEn, v.TiempoObjetivoMin, TriajeAbreviado.EsNegro(v.Tipo, v.RespuestasJson));
        });
    }

    private static async Task<Dictionary<Guid, int>> NivelesVigentesAsync(IApplicationDbContext db, List<Guid> epIds, CancellationToken ct) =>
        (await VigentesAsync(db, epIds, ct)).ToDictionary(k => k.Key, v => v.Value.NivelFinal);
}
