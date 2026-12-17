using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Episodios;

/// <summary>
/// Movimientos del episodio por recursos ocupables (Fase 8.1 doc 3 seccion 4 y doc 4 seccion 3).
/// Pasos: transaccion del llamador, FOR UPDATE sobre el recurso, validacion (estado, R4, R5), cierre de
/// la ubicacion abierta, insercion, estado del recurso y caches del episodio. R1/R2 son UNIQUE parciales
/// en SQL: si saltan se traduce al mensaje operativo.
/// </summary>
public sealed class EpisodioUbicacionService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock) : IEpisodioUbicacionService
{
    // ---------- metodos sin db: contexto y transaccion propios ----------

    public Task<EpisodioUbicacionDto> ReservarAsync(ReservarUbicacionCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(db => ReservarAsync(db, cmd, ct), ct);

    public Task<EpisodioUbicacionDto> OcuparAsync(OcuparUbicacionCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(db => OcuparAsync(db, cmd, ct), ct);

    public Task<EpisodioUbicacionDto> MoverAsync(MoverUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default) =>
        EnTransaccion(db => MoverAsync(db, cmd, tienePermisoSaltarLimpieza, ct), ct);

    public Task LiberarAsync(LiberarUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default) =>
        EnTransaccion(async db => { await LiberarAsync(db, cmd, tienePermisoSaltarLimpieza, ct); return true; }, ct);

    public Task CancelarReservaAsync(CancelarReservaCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(async db => { await CancelarReservaAsync(db, cmd, ct); return true; }, ct);

    private async Task<T> EnTransaccion<T>(Func<IApplicationDbContext, Task<T>> accion, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await accion(db);
        await tx.CommitAsync(ct);
        return r;
    }

    // ---------- sobrecargas con db (D16) ----------

    public async Task<EpisodioUbicacionDto> ReservarAsync(IApplicationDbContext db, ReservarUbicacionCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var episodio = await EpisodioVivoAsync(db, cmd.EpisodioId, ct);
        if (await AbiertaAsync(db, episodio.Id, ct) is not null)
            throw new InvalidOperationException("El episodio ya tiene una ubicacion o una reserva; usa mover o cancela la reserva.");
        var destino = await DestinoValidadoAsync(db, episodio, cmd.LocationId, tenantId, ct);
        if (destino.Estado != LocationEstado.Disponible)
            throw new InvalidOperationException($"No se puede reservar: el recurso esta {LocationTransicionValidator.Nombre(destino.Estado)}.");

        var fila = Nueva(tenantId, episodio.Id, destino.Id, UbicacionMotivo.Reserva, cmd.Nota, esReserva: true);
        db.EpisodioUbicaciones.Add(fila);
        CambiarEstadoInterno(destino, LocationEstado.Reservada);
        await ActualizarCachesAsync(db, episodio, destino, ct);
        await EpisodiosDb.GuardarAsync(db, ct);
        return await DtoAsync(db, fila, destino, ct);
    }

    public async Task<EpisodioUbicacionDto> OcuparAsync(IApplicationDbContext db, OcuparUbicacionCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var episodio = await EpisodioVivoAsync(db, cmd.EpisodioId, ct);
        var abierta = await AbiertaAsync(db, episodio.Id, ct);
        var cuando = Cuando(cmd.HoraReal, episodio.FechaInicio, cmd.Nota);

        if (abierta is not null && abierta.EsReserva && abierta.LocationId == cmd.LocationId)
        {
            // D5: llega el paciente a su reserva; se actualiza la misma fila.
            await EpisodiosDb.BloquearLocationAsync(db, cmd.LocationId, tenantId, ct);
            var reservado = await db.Locations.FirstAsync(l => l.Id == cmd.LocationId, ct);
            await ValidarSinCruceAsync(db, cmd.HoraReal, episodio.Id, cmd.LocationId, ct);
            var reservadaDesde = abierta.Desde;
            abierta.EsReserva = false;
            abierta.Motivo = cmd.Motivo;
            abierta.Desde = cuando;
            if (!string.IsNullOrWhiteSpace(cmd.Nota)) abierta.Nota = cmd.Nota.Trim();
            abierta.ResponsableUsuarioId = tenant.UserId;
            CambiarEstadoInterno(reservado, LocationEstado.Ocupada, cuando: cuando);
            await ActualizarCachesAsync(db, episodio, reservado, ct);
            // La fila conserva su Id; la hora de la reserva queda en la auditoria (O1 Ola 2).
            audit.Auditar(db, tenant, "ubicacion.ocupar_reserva", nameof(EpisodioUbicacion), abierta.Id,
                new { ReservadaDesde = reservadaDesde, EsReserva = true },
                new { abierta.Desde, Motivo = abierta.Motivo.ToString() },
                tenantId, null);
            AuditarHoraReal(db, abierta.Id, "ocupar", cmd.HoraReal, cmd.Nota, tenantId);
            await EpisodiosDb.GuardarAsync(db, ct);
            return await DtoAsync(db, abierta, reservado, ct);
        }
        if (abierta is not null)
            throw new InvalidOperationException("El episodio ya esta ubicado en otro recurso; usa mover.");

        var destino = await DestinoValidadoAsync(db, episodio, cmd.LocationId, tenantId, ct);
        if (destino.Estado != LocationEstado.Disponible && destino.Estado != LocationEstado.Aislamiento)
            throw new InvalidOperationException($"No se puede ocupar: el recurso esta {LocationTransicionValidator.Nombre(destino.Estado)}.");
        await ValidarSinCruceAsync(db, cmd.HoraReal, episodio.Id, destino.Id, ct);
        var fila = Nueva(tenantId, episodio.Id, destino.Id, cmd.Motivo, cmd.Nota, esReserva: false, cuando);
        db.EpisodioUbicaciones.Add(fila);
        if (destino.Estado == LocationEstado.Disponible) CambiarEstadoInterno(destino, LocationEstado.Ocupada, cuando: cuando);
        AuditarHoraReal(db, fila.Id, "ocupar", cmd.HoraReal, cmd.Nota, tenantId);
        await ActualizarCachesAsync(db, episodio, destino, ct);
        if (cmd.Motivo == UbicacionMotivo.Correccion)
            audit.Auditar(db, tenant, "ubicacion.correccion", nameof(EpisodioUbicacion), fila.Id,
                null, new { episodio.Id, LocationId = destino.Id }, tenantId, cmd.Nota);
        await EpisodiosDb.GuardarAsync(db, ct);
        return await DtoAsync(db, fila, destino, ct);
    }

    public async Task<EpisodioUbicacionDto> MoverAsync(IApplicationDbContext db, MoverUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var episodio = await EpisodioVivoAsync(db, cmd.EpisodioId, ct);
        var abierta = await AbiertaAsync(db, episodio.Id, ct)
            ?? throw new InvalidOperationException("El episodio no esta ubicado; usa ocupar.");
        if (abierta.EsReserva)
            throw new InvalidOperationException("El episodio solo tiene una reserva; cancelala u ocupa el recurso reservado.");
        if (abierta.LocationId == cmd.LocationDestinoId)
            throw new InvalidOperationException("El episodio ya esta en ese recurso.");
        if (cmd.SaltarLimpiezaOrigen && !tienePermisoSaltarLimpieza)
            throw new InvalidOperationException("Liberar el recurso de origen sin limpieza requiere el permiso de saltar limpieza.");
        var cuando = Cuando(cmd.HoraReal, abierta.Desde, cmd.Nota);

        // Bloquear ambos recursos en orden fijo para evitar interbloqueos entre dos traslados cruzados.
        foreach (var id in new[] { abierta.LocationId, cmd.LocationDestinoId }.OrderBy(x => x))
            await EpisodiosDb.BloquearLocationAsync(db, id, tenantId, ct);

        var destino = await DestinoValidadoAsync(db, episodio, cmd.LocationDestinoId, tenantId, ct, yaBloqueado: true);
        if (destino.Estado != LocationEstado.Disponible && destino.Estado != LocationEstado.Aislamiento)
            throw new InvalidOperationException($"No se puede mover: el recurso destino esta {LocationTransicionValidator.Nombre(destino.Estado)}.");

        await ValidarSinCruceAsync(db, cmd.HoraReal, episodio.Id, destino.Id, ct);
        await CerrarAbiertaAsync(db, abierta, cmd.SaltarLimpiezaOrigen, cmd.Nota, tenantId, ct, cuando);
        // R2: la fila de origen debe quedar cerrada en BD antes de insertar la nueva.
        await EpisodiosDb.GuardarAsync(db, ct);

        var fila = Nueva(tenantId, episodio.Id, destino.Id, cmd.Motivo, cmd.Nota, esReserva: false, cuando);
        db.EpisodioUbicaciones.Add(fila);
        if (destino.Estado == LocationEstado.Disponible) CambiarEstadoInterno(destino, LocationEstado.Ocupada, cuando: cuando);
        AuditarHoraReal(db, fila.Id, "mover", cmd.HoraReal, cmd.Nota, tenantId);
        await ActualizarCachesAsync(db, episodio, destino, ct);
        if (cmd.Motivo == UbicacionMotivo.Correccion)
            audit.Auditar(db, tenant, "ubicacion.correccion", nameof(EpisodioUbicacion), fila.Id,
                new { abierta.LocationId }, new { LocationId = destino.Id }, tenantId, cmd.Nota);
        await EpisodiosDb.GuardarAsync(db, ct);
        return await DtoAsync(db, fila, destino, ct);
    }

    public async Task LiberarAsync(IApplicationDbContext db, LiberarUbicacionCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        if (cmd.SaltarLimpieza && !tienePermisoSaltarLimpieza)
            throw new InvalidOperationException("Liberar el recurso sin limpieza requiere el permiso de saltar limpieza.");
        var episodio = await db.Episodios.FirstOrDefaultAsync(e => e.Id == cmd.EpisodioId, ct)
            ?? throw new InvalidOperationException("El episodio no existe.");
        var abierta = await AbiertaAsync(db, episodio.Id, ct)
            ?? throw new InvalidOperationException("El episodio no esta ubicado.");
        // Una reserva no es una estancia: se cierra con el reloj aunque el cierre traiga hora real.
        var cuando = abierta.EsReserva ? clock.GetUtcNow() : Cuando(cmd.HoraReal, abierta.Desde, cmd.Nota);
        await EpisodiosDb.BloquearLocationAsync(db, abierta.LocationId, tenantId, ct);
        await CerrarAbiertaAsync(db, abierta, cmd.SaltarLimpieza, cmd.Nota, tenantId, ct, cuando);
        if (!abierta.EsReserva) AuditarHoraReal(db, abierta.Id, "liberar", cmd.HoraReal, cmd.Nota, tenantId);
        episodio.UbicacionActualId = null;
        await EpisodiosDb.GuardarAsync(db, ct);
    }

    public async Task CancelarReservaAsync(IApplicationDbContext db, CancelarReservaCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var episodio = await db.Episodios.FirstOrDefaultAsync(e => e.Id == cmd.EpisodioId, ct)
            ?? throw new InvalidOperationException("El episodio no existe.");
        var abierta = await AbiertaAsync(db, episodio.Id, ct);
        if (abierta is null || !abierta.EsReserva)
            throw new InvalidOperationException("El episodio no tiene una reserva vigente.");
        await EpisodiosDb.BloquearLocationAsync(db, abierta.LocationId, tenantId, ct);
        await CerrarAbiertaAsync(db, abierta, saltarLimpieza: false, cmd.Nota, tenantId, ct);
        episodio.UbicacionActualId = null;
        await EpisodiosDb.GuardarAsync(db, ct);
    }

    /// <summary>
    /// Cierra la ubicacion abierta y transiciona el recurso (R3): reserva -> Disponible; ocupado o en
    /// aislamiento -> Limpieza, o Disponible si se salta la limpieza (auditado). Lo reusa EpisodioService.
    /// </summary>
    internal async Task CerrarAbiertaAsync(IApplicationDbContext db, EpisodioUbicacion abierta, bool saltarLimpieza, string? nota, Guid tenantId, CancellationToken ct,
        DateTimeOffset? cuando = null)
    {
        var origen = await db.Locations.FirstAsync(l => l.Id == abierta.LocationId, ct);
        abierta.Hasta = cuando ?? clock.GetUtcNow();
        if (abierta.EsReserva)
        {
            if (origen.Estado == LocationEstado.Reservada) CambiarEstadoInterno(origen, LocationEstado.Disponible);
            return;
        }
        if (saltarLimpieza)
        {
            CambiarEstadoInterno(origen, LocationEstado.Disponible, nota, cuando);
            audit.Auditar(db, tenant, "ubicacion.saltar_limpieza", nameof(Location), origen.Id,
                new { Estado = LocationEstado.Ocupada.ToString() }, new { Estado = LocationEstado.Disponible.ToString(), abierta.EpisodioId },
                tenantId, nota);
        }
        else if (origen.Estado is LocationEstado.Ocupada or LocationEstado.Aislamiento)
        {
            CambiarEstadoInterno(origen, LocationEstado.Limpieza, cuando: cuando);
        }
    }

    // ---------- lecturas ----------

    public async Task<EpisodioUbicacionDto?> GetActualAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var u = await db.EpisodioUbicaciones.AsNoTracking().FirstOrDefaultAsync(x => x.EpisodioId == episodioId && x.Hasta == null, ct);
        if (u is null) return null;
        var l = await db.Locations.AsNoTracking().FirstAsync(x => x.Id == u.LocationId, ct);
        return await DtoAsync(db, u, l, ct);
    }

    public async Task<IReadOnlyList<EpisodioUbicacionDto>> ListarHistorialAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await db.EpisodioUbicaciones.AsNoTracking().Where(x => x.EpisodioId == episodioId).OrderBy(x => x.Desde).ToListAsync(ct);
        if (filas.Count == 0) return Array.Empty<EpisodioUbicacionDto>();
        // Sin N+1 (Fase 8.1 Ola 5): recursos y ancestros se cargan por nivel (una consulta por nivel del arbol, no
        // por fila) y la unidad se resuelve en memoria.
        var arbol = new Dictionary<Guid, Location>();
        var pendientes = filas.Select(f => f.LocationId).Distinct().ToList();
        for (var nivel = 0; nivel < 8 && pendientes.Count > 0; nivel++)
        {
            var ids = pendientes;
            var cargados = await db.Locations.AsNoTracking().Where(l => ids.Contains(l.Id)).ToListAsync(ct);
            foreach (var l in cargados) arbol[l.Id] = l;
            pendientes = cargados.Where(l => l.Nivel != LocationNivel.Unidad && l.ParentId is not null && !arbol.ContainsKey(l.ParentId.Value))
                .Select(l => l.ParentId!.Value).Distinct().ToList();
        }
        return filas.Select(f =>
        {
            var l = arbol[f.LocationId];
            var unidad = UnidadEnMemoria(arbol, l);
            return new EpisodioUbicacionDto(f.Id, l.Id, l.Codigo ?? l.Nombre, l.Nombre, unidad?.Nombre, f.Desde, f.Hasta,
                f.Motivo, f.EsReserva, f.Nota, f.ResponsableUsuarioId);
        }).ToList();
    }

    public async Task<IReadOnlyDictionary<Guid, EpisodioDto?>> GetOcupacionUnidadAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var hijos = await db.Locations.AsNoTracking().Where(l => l.ParentId == unidadLocationId && l.Activo).ToListAsync(ct);
        var habIds = hijos.Where(h => h.Nivel == LocationNivel.Habitacion).Select(h => h.Id).ToList();
        var nietos = habIds.Count == 0 ? new List<Location>()
            : await db.Locations.AsNoTracking().Where(l => l.ParentId != null && habIds.Contains(l.ParentId.Value) && l.Activo).ToListAsync(ct);
        var ocupables = hijos.Concat(nietos).Where(l => LocationTransicionValidator.EsOcupable(l.Nivel)).Select(l => l.Id).ToList();

        var abiertas = await db.EpisodioUbicaciones.AsNoTracking()
            .Where(u => u.Hasta == null && ocupables.Contains(u.LocationId))
            .Select(u => new { u.LocationId, u.EpisodioId })
            .ToListAsync(ct);
        var res = ocupables.ToDictionary(id => id, _ => (EpisodioDto?)null);
        if (abiertas.Count == 0) return res;
        // Sin N+1 (Fase 8.1 Ola 5): una consulta de episodios y los DTO por lote.
        var epIds = abiertas.Select(a => a.EpisodioId).Distinct().ToList();
        var episodios = await db.Episodios.AsNoTracking().Where(x => epIds.Contains(x.Id)).ToListAsync(ct);
        var dtos = (await EpisodiosDb.EpisodioDtosAsync(db, episodios, ct)).ToDictionary(d => d.Id);
        foreach (var a in abiertas)
            res[a.LocationId] = dtos.GetValueOrDefault(a.EpisodioId);
        return res;
    }

    // ---------- helpers ----------

    private static async Task<Episodio> EpisodioVivoAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct)
    {
        var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == episodioId, ct)
            ?? throw new InvalidOperationException("El episodio no existe.");
        if (EpisodioTransicionValidator.EsTerminal(e.Estado) || !e.Activo)
            throw new InvalidOperationException($"El episodio esta {EpisodioTransicionValidator.Nombre(e.Estado)}; no se puede ubicar.");
        return e;
    }

    private static Task<EpisodioUbicacion?> AbiertaAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        db.EpisodioUbicaciones.FirstOrDefaultAsync(u => u.EpisodioId == episodioId && u.Hasta == null, ct);

    /// <summary>FOR UPDATE + ocupable + activo + R1 (sin fila abierta) + R4 (estado/aislamiento) + R5 (cohorte por sexo).</summary>
    private static async Task<Location> DestinoValidadoAsync(IApplicationDbContext db, Episodio episodio, Guid locationId, Guid tenantId, CancellationToken ct, bool yaBloqueado = false)
    {
        if (!yaBloqueado) await EpisodiosDb.BloquearLocationAsync(db, locationId, tenantId, ct);
        var l = await db.Locations.FirstOrDefaultAsync(x => x.Id == locationId, ct)
            ?? throw new InvalidOperationException("El recurso no existe.");
        if (!l.Activo) throw new InvalidOperationException("El recurso esta desactivado.");
        if (!LocationTransicionValidator.EsOcupable(l.Nivel))
            throw new InvalidOperationException("Solo se ubica un paciente en una cama, box, quirofano, consultorio o salon.");
        if (l.Estado is LocationEstado.Mantenimiento or LocationEstado.Bloqueada or LocationEstado.Limpieza)
            throw new InvalidOperationException($"El recurso esta {LocationTransicionValidator.Nombre(l.Estado)}; no se puede usar.");
        if (await db.EpisodioUbicaciones.AnyAsync(u => u.LocationId == l.Id && u.Hasta == null, ct))
            throw new InvalidOperationException(EpisodiosDb.MensajeRecursoOcupado);
        if (l.Estado == LocationEstado.Aislamiento && EpisodiosDb.AislamientoDeEpisodio(episodio) != l.AislamientoTipo)
            throw new InvalidOperationException("El recurso esta en aislamiento y el episodio no tiene ese mismo tipo de aislamiento.");

        var sexo = await db.Pacientes.AsNoTracking().Where(p => p.Id == episodio.PacienteId).Select(p => p.Sexo).FirstOrDefaultAsync(ct);
        var cohorteHab = l.ParentId is null ? null : await db.Locations.AsNoTracking()
            .Where(p => p.Id == l.ParentId && p.Nivel == LocationNivel.Habitacion).Select(p => p.SexoCohorte).FirstOrDefaultAsync(ct);
        if (!SexoNormalizer.CumpleCohorte(cohorteHab, sexo) || !SexoNormalizer.CumpleCohorte(l.SexoCohorte, sexo))
            throw new InvalidOperationException("La habitacion es de cohorte de otro sexo.");
        return l;
    }

    private EpisodioUbicacion Nueva(Guid tenantId, Guid episodioId, Guid locationId, UbicacionMotivo motivo, string? nota, bool esReserva,
        DateTimeOffset? cuando = null) => new()
    {
        TenantId = tenantId,
        EpisodioId = episodioId,
        LocationId = locationId,
        Desde = cuando ?? clock.GetUtcNow(),
        Motivo = motivo,
        Nota = string.IsNullOrWhiteSpace(nota) ? null : nota.Trim(),
        ResponsableUsuarioId = tenant.UserId,
        EsReserva = esReserva,
    };

    /// <summary>Hora del movimiento: el reloj, o la hora real validada (Capa 9 D39).</summary>
    private DateTimeOffset Cuando(DateTimeOffset? horaReal, DateTimeOffset noAntesDe, string? nota)
    {
        var ahora = clock.GetUtcNow();
        var err = HoraRealRegla.Validar(horaReal, ahora, noAntesDe, nota);
        if (err is not null) throw new InvalidOperationException(err);
        return horaReal?.ToUniversalTime() ?? ahora; // Npgsql solo acepta offset 0 en timestamptz
    }

    /// <summary>Con hora real, la estancia nueva no puede empezar antes de que termine otra del mismo recurso o episodio.</summary>
    private static async Task ValidarSinCruceAsync(IApplicationDbContext db, DateTimeOffset? horaReal, Guid episodioId, Guid locationId, CancellationToken ct)
    {
        if (horaReal is null) return;
        var hora = horaReal.Value.ToUniversalTime();
        if (await db.EpisodioUbicaciones.AnyAsync(u => (u.LocationId == locationId || u.EpisodioId == episodioId)
                && !u.EsReserva && u.Hasta != null && u.Hasta > hora, ct))
            throw new InvalidOperationException(MsgHoraRealCruzada);
    }

    public const string MsgHoraRealCruzada = "A esa hora la cama o el paciente tenian otra ubicacion registrada.";

    private void AuditarHoraReal(IApplicationDbContext db, Guid ubicacionId, string operacion, DateTimeOffset? horaReal, string? nota, Guid tenantId)
    {
        if (horaReal is null) return;
        audit.Auditar(db, tenant, "ubicacion.hora_real", nameof(EpisodioUbicacion), ubicacionId,
            null, new { Operacion = operacion, HoraReal = horaReal.Value.ToUniversalTime(), RegistradoEn = clock.GetUtcNow() }, tenantId, nota);
    }

    private void CambiarEstadoInterno(Location l, LocationEstado nuevo, string? motivo = null, DateTimeOffset? cuando = null)
    {
        l.Estado = nuevo;
        l.EstadoDesde = cuando ?? clock.GetUtcNow();
        l.EstadoMotivo = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        l.EstadoPorUsuarioId = tenant.UserId;
    }

    private static async Task ActualizarCachesAsync(IApplicationDbContext db, Episodio episodio, Location destino, CancellationToken ct)
    {
        episodio.UbicacionActualId = destino.Id;
        episodio.UnidadActualId = (await EpisodiosDb.UnidadDeAsync(db, destino, ct))?.Id;
    }

    /// <summary>Igual que EpisodiosDb.UnidadDeAsync pero sobre el arbol ya cargado.</summary>
    private static Location? UnidadEnMemoria(IReadOnlyDictionary<Guid, Location> arbol, Location location)
    {
        Location? actual = location;
        for (var i = 0; i < 8 && actual is not null; i++)
        {
            if (actual.Nivel == LocationNivel.Unidad) return actual;
            if (actual.ParentId is not Guid padre) return null;
            actual = arbol.GetValueOrDefault(padre);
        }
        return null;
    }

    private static async Task<EpisodioUbicacionDto> DtoAsync(IApplicationDbContext db, EpisodioUbicacion u, Location l, CancellationToken ct)
    {
        var unidad = await EpisodiosDb.UnidadDeAsync(db, l, ct);
        return new EpisodioUbicacionDto(u.Id, l.Id, l.Codigo ?? l.Nombre, l.Nombre, unidad?.Nombre, u.Desde, u.Hasta,
            u.Motivo, u.EsReserva, u.Nota, u.ResponsableUsuarioId);
    }
}
