using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Episodios;

/// <summary>
/// Ciclo de vida del Episodio (Fase 8.1 doc 3 seccion 2, doc 4 secciones 2.3, 3 y 5). Los permisos llegan
/// como bool desde el llamador; la regla de estados la decide EpisodioTransicionValidator.
/// </summary>
public sealed class EpisodioService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioNumeroService numeros,
    IEpisodioUbicacionService ubicaciones,
    IEnumerable<IReconciliacionNnListener> listeners) : IEpisodioService
{
    private const int MotivoMin = 5;

    /// <summary>
    /// IMP-95 (Capa 8 Ola 8C, U2): margen para abrir un hijo por traspaso con el padre ya cerrado, contado desde la
    /// hora real del cierre (fila episodio.cerrar sellada por el interceptor con el mismo TimeProvider), no desde
    /// FechaFin, que puede ser retroactiva. Sin politica ni esquema.
    /// </summary>
    public static readonly TimeSpan TraspasoMargen = TimeSpan.FromMinutes(10);

    private async Task<T> EnTransaccion<T>(Func<IApplicationDbContext, Task<T>> accion, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await accion(db);
        await tx.CommitAsync(ct);
        return r;
    }

    // ---------- abrir ----------

    public Task<EpisodioDto> AbrirAsync(AbrirEpisodioCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(db => AbrirAsync(db, cmd, ct), ct);

    public async Task<EpisodioDto> AbrirAsync(IApplicationDbContext db, AbrirEpisodioCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        ArgumentNullException.ThrowIfNull(cmd);
        var tenantId = EpisodiosDb.Tenant(tenant);

        var inicialValido = cmd.Tipo == EpisodioTipo.Domiciliario
            ? cmd.EstadoInicial is EpisodioEstado.Planned or EpisodioEstado.InProgress
            : cmd.EstadoInicial is EpisodioEstado.Planned or EpisodioEstado.Arrived;
        if (!inicialValido)
            throw new InvalidOperationException($"Un episodio de {EpisodioTransicionValidator.NombreTipo(cmd.Tipo)} no puede iniciar en estado {EpisodioTransicionValidator.Nombre(cmd.EstadoInicial)}.");

        var paciente = await db.Pacientes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == cmd.PacienteId, ct)
            ?? throw new InvalidOperationException("El paciente no existe.");
        if (!paciente.Activo)
            throw new InvalidOperationException("El paciente esta inactivo.");
        if (!await db.Sucursales.AnyAsync(s => s.Id == cmd.SucursalId, ct))
            throw new InvalidOperationException("La sede del episodio no existe.");
        if (cmd.EsNn && !string.Equals(paciente.TipoDocumento, "NN", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Un episodio NN debe abrirse sobre un paciente provisional con tipo de documento NN.");

        Episodio? padreTraspaso = null;
        TraspasoCierre? cierrePadre = null;
        if (cmd.EpisodioPadreId is not null)
        {
            var padre = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(e => e.Id == cmd.EpisodioPadreId, ct)
                ?? throw new InvalidOperationException("El episodio padre no existe.");
            if (EpisodioTransicionValidator.EsTerminal(padre.Estado))
            {
                if (!cmd.EsTraspaso)
                    throw new InvalidOperationException("El episodio padre ya esta cerrado.");
                cierrePadre = await ValidarTraspasoAsync(db, cmd, padre, tenantId, ct);
                padreTraspaso = padre;
            }
            else if (cmd.EsTraspaso)
                throw new InvalidOperationException("El traspaso solo aplica a un episodio padre cerrado.");
        }
        else if (cmd.EsTraspaso)
            throw new InvalidOperationException("Un traspaso requiere el episodio padre.");
        if (cmd.AsignacionId is not null)
        {
            if (!await db.Asignaciones.AnyAsync(a => a.Id == cmd.AsignacionId, ct))
                throw new InvalidOperationException("La asignacion no existe.");
            if (await db.Episodios.AnyAsync(e => e.AsignacionId == cmd.AsignacionId, ct))
                throw new InvalidOperationException("La asignacion ya tiene un episodio.");
        }
        await ValidarUnicoAbiertoAsync(db, cmd.PacienteId, cmd.Tipo, cmd.SucursalId, null, ct);

        var datosExtra = NormalizarJsonObjeto(cmd.DatosExtraJson);
        var ahora = clock.GetUtcNow();
        var anio = TimeZoneInfo.ConvertTime(ahora, Bogota).Year;
        var episodio = new Episodio
        {
            TenantId = tenantId,
            PacienteId = cmd.PacienteId,
            Tipo = cmd.Tipo,
            Estado = cmd.EstadoInicial,
            Prioridad = cmd.Prioridad,
            SucursalId = cmd.SucursalId,
            FechaInicio = ahora,
            MotivoConsulta = string.IsNullOrWhiteSpace(cmd.MotivoConsulta) ? null : cmd.MotivoConsulta.Trim(),
            TipoIngreso = cmd.TipoIngreso,
            EpisodioPadreId = cmd.EpisodioPadreId,
            AsignacionId = cmd.AsignacionId,
            Numero = await numeros.SiguienteAsync(db, cmd.Tipo, cmd.SucursalId, anio, ct),
            EsNn = cmd.EsNn,
            NnTemporalId = cmd.EsNn ? paciente.NumeroDocumento : null,
            DatosExtraJson = datosExtra,
        };
        db.Episodios.Add(episodio);
        await EpisodiosDb.GuardarAsync(db, ct, "Ya existe un episodio con ese numero, esa asignacion o ese identificador NN.");
        if (padreTraspaso is not null)
        {
            // IMP-95 / M5: sin PHI; margen usado y hora del cierre del padre (null = misma transaccion, aun sin sellar).
            audit.Auditar(db, tenant, "episodio.abrir_traspaso", nameof(Episodio), episodio.Id, null,
                new
                {
                    EpisodioPadreId = padreTraspaso.Id, Tipo = episodio.Tipo.ToString(), PadreTipo = padreTraspaso.Tipo.ToString(),
                    PadreTipoEgreso = padreTraspaso.TipoEgreso?.ToString(), PadreFechaFin = padreTraspaso.FechaFin,
                    MargenMinutos = (int)TraspasoMargen.TotalMinutes, CierreRegistradoEn = cierrePadre!.RegistradoEn,
                    MismaTransaccion = cierrePadre.MismaTransaccion,
                },
                tenantId);
            await db.SaveChangesAsync(ct);
        }
        if (cmd.AsignacionId is not null)
        {
            // Ola 3 (doc 3 seccion 5): la asignacion apunta a su episodio, igual que lo deja el ETL homecare.
            var asignacion = await db.Asignaciones.FirstAsync(a => a.Id == cmd.AsignacionId, ct);
            asignacion.EpisodioId = episodio.Id;
            await EpisodiosDb.GuardarAsync(db, ct, "La asignacion ya tiene un episodio.");
        }

        if (cmd.ProfesionalAdmisorId is not null)
            await AgregarParticipanteAsync(db, new AgregarParticipanteCmd(episodio.Id, cmd.ProfesionalAdmisorId.Value, ParticipanteRol.Admisor, ahora), ct);

        if (cmd.LocationInicialId is not null)
        {
            if (cmd.EstadoInicial == EpisodioEstado.Planned)
                await ubicaciones.ReservarAsync(db, new ReservarUbicacionCmd(episodio.Id, cmd.LocationInicialId.Value, null), ct);
            else
                await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(episodio.Id, cmd.LocationInicialId.Value, UbicacionMotivo.Ingreso, null), ct);
        }
        return await EpisodiosDb.EpisodioDtoAsync(db, episodio, ct);
    }

    private static readonly TimeZoneInfo Bogota = Visal.Domain.Hospitalizacion.HospitalizacionHora.Bogota;

    /// <summary>Doc 3 seccion 2 + D14: un abierto por paciente/tipo/sede solo en tipos intrahospitalarios.</summary>
    private static async Task ValidarUnicoAbiertoAsync(IApplicationDbContext db, Guid pacienteId, EpisodioTipo tipo, Guid sucursalId, Guid? excluirId, CancellationToken ct)
    {
        if (!EpisodiosDb.EsIntrahospitalario(tipo)) return;
        var existe = await db.Episodios.AnyAsync(e => e.PacienteId == pacienteId && e.Tipo == tipo && e.SucursalId == sucursalId
            && e.Activo && e.Id != excluirId
            && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError, ct);
        if (existe)
            throw new InvalidOperationException($"El paciente ya tiene un episodio de {EpisodioTransicionValidator.NombreTipo(tipo)} abierto en esta sede.");
    }

    // ---------- lecturas ----------

    public async Task<EpisodioDto?> GetAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == episodioId, ct);
        return e is null ? null : await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
    }

    public async Task<EpisodioDto?> BuscarPorNumeroAsync(string numero, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(numero)) return null;
        var n = numero.Trim().ToUpperInvariant();
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Numero == n, ct);
        return e is null ? null : await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
    }

    public async Task<IReadOnlyList<EpisodioDto>> ListarPorPacienteAsync(Guid pacienteId, bool soloAbiertos = false, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.Episodios.AsNoTracking().Where(e => e.PacienteId == pacienteId);
        if (soloAbiertos)
            q = q.Where(e => e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError);
        return await ADtosAsync(db, await q.OrderByDescending(e => e.FechaInicio).ToListAsync(ct), ct);
    }

    public async Task<IReadOnlyList<EpisodioDto>> ListarAbiertosAsync(Guid sucursalId, EpisodioTipo? tipo, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.Episodios.AsNoTracking().Where(e => e.SucursalId == sucursalId && e.Activo && e.FechaFin == null
            && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError);
        if (tipo is not null) q = q.Where(e => e.Tipo == tipo);
        return await ADtosAsync(db, await q.OrderBy(e => e.FechaInicio).ToListAsync(ct), ct);
    }

    private static Task<IReadOnlyList<EpisodioDto>> ADtosAsync(IApplicationDbContext db, List<Episodio> lista, CancellationToken ct) =>
        EpisodiosDb.EpisodioDtosAsync(db, lista, ct);

    // ---------- transiciones ----------

    public Task<EpisodioDto> CambiarEstadoAsync(CambiarEstadoEpisodioCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(db => CambiarEstadoAsync(db, cmd, ct), ct);

    /// <summary>Transiciones operativas (Arrived, Triaged, InProgress, OnLeave). Cerrar, cancelar, anular y reabrir tienen su metodo.</summary>
    public async Task<EpisodioDto> CambiarEstadoAsync(IApplicationDbContext db, CambiarEstadoEpisodioCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var e = await CargarAsync(db, cmd.EpisodioId, ct);
        if (cmd.NuevoEstado is EpisodioEstado.Finished or EpisodioEstado.Cancelled or EpisodioEstado.EnteredInError
            || EpisodioTransicionValidator.EsTerminal(e.Estado))
            throw new InvalidOperationException("Para cerrar, cancelar, anular o reabrir un episodio usa la accion correspondiente.");
        Validar(e, cmd.NuevoEstado);
        var previo = e.Estado;
        e.Estado = cmd.NuevoEstado;
        // Cada transicion operativa queda en la auditoria: de ahi sale la linea de tiempo (O2 Ola 2).
        audit.Auditar(db, tenant, "episodio.estado", nameof(Episodio), e.Id,
            new { Estado = previo.ToString() }, new { Estado = cmd.NuevoEstado.ToString() },
            EpisodiosDb.Tenant(tenant), string.IsNullOrWhiteSpace(cmd.Motivo) ? null : cmd.Motivo.Trim());
        await db.SaveChangesAsync(ct);
        return await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
    }

    public Task<EpisodioDto> CerrarAsync(CerrarEpisodioCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default) =>
        EnTransaccion(db => CerrarAsync(db, cmd, tienePermisoSaltarLimpieza, ct), ct);

    public const string MsgHospitalizacionSoloIngresoCama =
        "El egreso a hospitalizacion lo registra el ingreso a cama del paciente; no se cierra con un egreso comun.";
    /// <summary>Cierre de la Ola 8, C2 (O-C1-1): el ingreso a cama solo cierra con el egreso Hospitalizacion.</summary>
    public const string MsgIngresoCamaSoloHospitalizacion = "El cierre por ingreso a cama usa el egreso Hospitalizacion.";
    /// <summary>IMP-100 (D50): conservar el box al cerrar es solo para el fallecimiento.</summary>
    public const string MsgConservarUbicacionSoloFallecimiento = "Conservar la ubicacion al cerrar solo aplica al egreso por fallecimiento.";
    public const string MsgConservarUbicacionSinLimpieza = "Si se conserva la ubicacion no se puede pedir dejarla disponible sin limpieza.";
    /// <summary>Capa 9 (D39): liberar la ubicacion con la hora del cierre necesita esa hora.</summary>
    public const string MsgUbicacionHastaCierreSinFecha = "Indica la fecha y hora real de la salida.";
    public const string MsgIngresoCamaHijoInvalido =
        "El episodio de hospitalizacion indicado no es un hijo abierto de este episodio de urgencias.";

    public Task<EpisodioDto> CerrarAsync(IApplicationDbContext db, CerrarEpisodioCmd cmd, bool tienePermisoSaltarLimpieza, CancellationToken ct = default) =>
        CerrarNucleoAsync(db, cmd, tienePermisoSaltarLimpieza, null, ct);

    public Task<EpisodioDto> CerrarPorIngresoCamaAsync(IApplicationDbContext db, CerrarEpisodioCmd cmd, Guid episodioHijoId, CancellationToken ct = default) =>
        CerrarNucleoAsync(db, cmd, false, episodioHijoId, ct);

    private async Task<EpisodioDto> CerrarNucleoAsync(IApplicationDbContext db, CerrarEpisodioCmd cmd, bool tienePermisoSaltarLimpieza,
        Guid? hijoIngresoCamaId, CancellationToken ct)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var e = await CargarAsync(db, cmd.EpisodioId, ct);
        Validar(e, EpisodioEstado.Finished);
        // IMP-98: el egreso Hospitalizacion va solo por el ingreso a cama, y el ingreso a cama solo con ese egreso.
        if (cmd.TipoEgreso == EpisodioTipoEgreso.Hospitalizacion && hijoIngresoCamaId is null)
            throw new InvalidOperationException(MsgHospitalizacionSoloIngresoCama);
        if (hijoIngresoCamaId is not null && cmd.TipoEgreso != EpisodioTipoEgreso.Hospitalizacion)
            throw new InvalidOperationException(MsgIngresoCamaSoloHospitalizacion);
        var errEgreso = EpisodioTransicionValidator.ValidarEgreso(e.Tipo, e.Estado, cmd.TipoEgreso, cmd.DestinoEgreso);
        if (errEgreso is not null) throw new InvalidOperationException(errEgreso);
        // Capa 9 (decision 4): cerrar una hospitalizacion antes de recibir al paciente exige el motivo.
        if (e.Tipo == EpisodioTipo.Hospitalizacion && e.Estado == EpisodioEstado.Arrived)
            MotivoObligatorio(cmd.Nota, "cerrar el episodio antes de recibir al paciente");
        if (cmd.UbicacionHastaCierre && cmd.FechaFin is null)
            throw new InvalidOperationException(MsgUbicacionHastaCierreSinFecha);
        if (cmd.SaltarLimpieza && !tienePermisoSaltarLimpieza)
            throw new InvalidOperationException("Liberar el recurso sin limpieza requiere el permiso de saltar limpieza.");
        // IMP-100 (D50): la guarda de la tercera excepcion vive en la 8.1.
        if (cmd.ConservarUbicacion && cmd.TipoEgreso != EpisodioTipoEgreso.Fallecimiento)
            throw new InvalidOperationException(MsgConservarUbicacionSoloFallecimiento);
        if (cmd.ConservarUbicacion && cmd.SaltarLimpieza) throw new InvalidOperationException(MsgConservarUbicacionSinLimpieza);
        if (hijoIngresoCamaId is Guid hijoId) await ValidarExcepcionIngresoCamaAsync(db, e, hijoId, ct);
        else await ValidarSinHijosAbiertosAsync(db, e.Id, ct);

        var fin = (cmd.FechaFin ?? clock.GetUtcNow()).ToUniversalTime(); // Npgsql solo acepta offset 0 en timestamptz
        if (fin < e.FechaInicio)
            throw new InvalidOperationException("La fecha de cierre no puede ser anterior al inicio del episodio.");
        var anterior = e.Estado;
        // IMP-100 (D50): con ConservarUbicacion el box ocupado (no una reserva) queda Ocupada y la ubicacion abierta; sin box
        // ocupado no hay nada que conservar y el cierre sigue como siempre.
        Guid? conservada = cmd.ConservarUbicacion
            ? await db.EpisodioUbicaciones.Where(u => u.EpisodioId == e.Id && u.Hasta == null && !u.EsReserva).Select(u => (Guid?)u.LocationId).FirstOrDefaultAsync(ct)
            : null;
        if (conservada is null)
            await LiberarSiUbicadoAsync(db, e, UbicacionMotivo.Egreso, cmd.Nota, cmd.SaltarLimpieza, tienePermisoSaltarLimpieza, ct,
                cmd.UbicacionHastaCierre ? fin : null);
        await CerrarParticipantesAsync(db, e.Id, fin, ct);
        e.Estado = EpisodioEstado.Finished;
        e.FechaFin = fin;
        e.TipoEgreso = cmd.TipoEgreso;
        e.DestinoEgreso = string.IsNullOrWhiteSpace(cmd.DestinoEgreso) ? null : cmd.DestinoEgreso.Trim();
        // IMP-98: la excepcion queda en la misma fila (sin PHI: solo el id del hijo). El cierre comun no cambia de forma.
        // IMP-100: si se conservo el box queda en la misma fila (solo el id del recurso).
        object nuevo = hijoIngresoCamaId is Guid hijo
            ? new { Estado = e.Estado.ToString(), TipoEgreso = cmd.TipoEgreso.ToString(), e.DestinoEgreso, FechaFin = fin, ExcepcionIngresoCama = true, EpisodioHijoId = hijo }
            : conservada is Guid box
                ? new { Estado = e.Estado.ToString(), TipoEgreso = cmd.TipoEgreso.ToString(), e.DestinoEgreso, FechaFin = fin, ConservaUbicacion = true, LocationId = box }
                : new { Estado = e.Estado.ToString(), TipoEgreso = cmd.TipoEgreso.ToString(), e.DestinoEgreso, FechaFin = fin };
        audit.Auditar(db, tenant, "episodio.cerrar", nameof(Episodio), e.Id,
            new { Estado = anterior.ToString() }, nuevo, tenantId, cmd.Nota);
        await db.SaveChangesAsync(ct);
        return await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
    }

    public Task<EpisodioDto> CancelarAsync(CancelarEpisodioCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(db => CancelarAsync(db, cmd, ct), ct);

    public async Task<EpisodioDto> CancelarAsync(IApplicationDbContext db, CancelarEpisodioCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var motivo = MotivoObligatorio(cmd.Motivo, "cancelar el episodio");
        var e = await CargarAsync(db, cmd.EpisodioId, ct);
        Validar(e, EpisodioEstado.Cancelled);
        await ValidarSinHijosAbiertosAsync(db, e.Id, ct);
        var anterior = e.Estado;
        await LiberarSiUbicadoAsync(db, e, UbicacionMotivo.Egreso, motivo, false, false, ct);
        await CerrarParticipantesAsync(db, e.Id, clock.GetUtcNow(), ct);
        e.Estado = EpisodioEstado.Cancelled;
        e.MotivoCancelacion = motivo;
        audit.Auditar(db, tenant, "episodio.cancelar", nameof(Episodio), e.Id,
            new { Estado = anterior.ToString() }, new { Estado = e.Estado.ToString() }, tenantId, motivo);
        await db.SaveChangesAsync(ct);
        return await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
    }

    public Task<EpisodioDto> AnularAsync(AnularEpisodioCmd cmd, bool tienePermisoAnular, CancellationToken ct = default) =>
        EnTransaccion(async db =>
        {
            if (!tienePermisoAnular)
                throw new InvalidOperationException("Anular un episodio requiere el permiso episodios.anular.");
            var tenantId = EpisodiosDb.Tenant(tenant);
            var motivo = MotivoObligatorio(cmd.Motivo, "anular el episodio");
            var e = await CargarAsync(db, cmd.EpisodioId, ct);
            Validar(e, EpisodioEstado.EnteredInError);
            await ValidarSinHijosAbiertosAsync(db, e.Id, ct);
            var anterior = e.Estado;
            await LiberarSiUbicadoAsync(db, e, UbicacionMotivo.Correccion, motivo, false, false, ct);
            await CerrarParticipantesAsync(db, e.Id, clock.GetUtcNow(), ct);
            e.Estado = EpisodioEstado.EnteredInError;
            e.MotivoCancelacion = motivo;
            audit.Auditar(db, tenant, "episodio.anular", nameof(Episodio), e.Id,
                new { Estado = anterior.ToString() }, new { Estado = e.Estado.ToString() }, tenantId, motivo);
            await db.SaveChangesAsync(ct);
            return await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
        }, ct);

    public Task<EpisodioDto> ReabrirAsync(ReabrirEpisodioCmd cmd, bool tienePermisoReabrir, CancellationToken ct = default) =>
        EnTransaccion(async db =>
        {
            if (!tienePermisoReabrir)
                throw new InvalidOperationException("Reabrir un episodio requiere el permiso episodios.reabrir.");
            return await ReabrirNucleoAsync(db, cmd, null, ct);
        }, ct);

    public async Task<EpisodioDto> ReabrirPorIngresoAnuladoAsync(IApplicationDbContext db, ReabrirEpisodioCmd cmd, Guid episodioHijoId, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var e = await CargarAsync(db, cmd.EpisodioId, ct);
        if (e.TipoEgreso != EpisodioTipoEgreso.Hospitalizacion
            || !await db.Episodios.AnyAsync(h => h.Id == episodioHijoId && h.EpisodioPadreId == e.Id && h.Estado == EpisodioEstado.Cancelled, ct))
            throw new InvalidOperationException("El episodio no se cerro por un ingreso a cama que se haya anulado.");
        return await ReabrirNucleoAsync(db, cmd, episodioHijoId, ct);
    }

    private async Task<EpisodioDto> ReabrirNucleoAsync(IApplicationDbContext db, ReabrirEpisodioCmd cmd, Guid? hijoAnuladoId, CancellationToken ct)
    {
        var tenantId = EpisodiosDb.Tenant(tenant);
        var motivo = MotivoObligatorio(cmd.Motivo, "reabrir el episodio");
        var e = await CargarAsync(db, cmd.EpisodioId, ct);
        if (e.Estado != EpisodioEstado.Finished)
            throw new InvalidOperationException("Solo se puede reabrir un episodio cerrado.");
        Validar(e, EpisodioEstado.InProgress);
        await ValidarUnicoAbiertoAsync(db, e.PacienteId, e.Tipo, e.SucursalId, e.Id, ct);
        var previo = new { Estado = e.Estado.ToString(), e.FechaFin, TipoEgreso = e.TipoEgreso?.ToString(), e.DestinoEgreso };
        e.Estado = EpisodioEstado.InProgress;
        e.FechaFin = null;
        e.TipoEgreso = null;
        e.DestinoEgreso = null;
        // IMP-138 (Capa 9 doc 3 seccion 7): reabrir una hospitalizacion anula su egreso vigente (nunca se borra).
        if (e.Tipo == EpisodioTipo.Hospitalizacion)
        {
            var anulado = $"Episodio reabierto: {motivo}";
            foreach (var egreso in await db.EgresosHospitalarios.Where(x => x.EpisodioId == e.Id && !x.Anulado).ToListAsync(ct))
                (egreso.Anulado, egreso.AnuladoMotivo) = (true, anulado.Length > 1000 ? anulado[..1000] : anulado);
        }
        audit.Auditar(db, tenant, "episodio.reabrir", nameof(Episodio), e.Id, previo,
            hijoAnuladoId is Guid hijo ? new { Estado = e.Estado.ToString(), IngresoAnulado = true, EpisodioHijoId = hijo } : (object)new { Estado = e.Estado.ToString() },
            tenantId, motivo);
        await db.SaveChangesAsync(ct);
        return await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
    }

    /// <summary>
    /// ADT A40: mueve los episodios, HC y notas del paciente provisional al real, desactiva el provisional
    /// (nunca DELETE) e invoca los IReconciliacionNnListener en la misma transaccion. D17: doble validacion.
    /// </summary>
    public Task<EpisodioDto> ReconciliarNnAsync(ReconciliarNnCmd cmd, bool tienePermisoReconciliar, CancellationToken ct = default) =>
        EnTransaccion(async db =>
        {
            if (!tienePermisoReconciliar)
                throw new InvalidOperationException("Reconciliar un NN requiere el permiso episodios.reconciliar_nn.");
            var tenantId = EpisodiosDb.Tenant(tenant);
            var actor = tenant.UserId ?? throw new InvalidOperationException("No hay un usuario autenticado.");
            if (cmd.ValidadorUsuarioId == Guid.Empty || cmd.ValidadorUsuarioId == actor)
                throw new InvalidOperationException("La reconciliacion necesita la validacion de un segundo usuario distinto de quien la ejecuta.");
            var motivo = MotivoObligatorio(cmd.Motivo, "reconciliar el paciente NN");
            var e = await CargarAsync(db, cmd.EpisodioId, ct);
            if (!e.EsNn) throw new InvalidOperationException("El episodio no es de un paciente sin identificar.");
            if (e.NnReconciliadoEn is not null) throw new InvalidOperationException("El episodio ya fue reconciliado.");
            if (e.Estado == EpisodioEstado.EnteredInError) throw new InvalidOperationException("El episodio esta anulado.");
            var provisionalId = e.PacienteId;
            if (cmd.PacienteRealId == provisionalId) throw new InvalidOperationException("El paciente real debe ser distinto del provisional.");
            var real = await db.Pacientes.FirstOrDefaultAsync(p => p.Id == cmd.PacienteRealId, ct)
                ?? throw new InvalidOperationException("El paciente real no existe.");
            if (!real.Activo) throw new InvalidOperationException("El paciente real esta inactivo.");
            var provisional = await db.Pacientes.FirstAsync(p => p.Id == provisionalId, ct);

            var ahora = clock.GetUtcNow();
            var episodios = await db.Episodios.Where(x => x.PacienteId == provisionalId).ToListAsync(ct);
            foreach (var ep in episodios)
            {
                ep.PacienteId = real.Id;
                ep.NnReconciliadoDesdePacienteId = provisionalId;
                ep.NnReconciliadoEn = ahora;
                ep.NnReconciliadoPorUsuarioId = actor;
            }
            var hcs = await db.HistoriasClinicas.Where(h => h.PacienteId == provisionalId).ToListAsync(ct);
            foreach (var h in hcs) h.PacienteId = real.Id;
            var notas = await db.NotasMedicas.Where(n => n.PacienteId == provisionalId).ToListAsync(ct);
            foreach (var n in notas) n.PacienteId = real.Id;
            provisional.Activo = false;

            foreach (var l in listeners)
                await l.OnPacienteReconciliadoAsync(db, e.Id, provisionalId, real.Id, ct);

            audit.Write(db, actor, "episodio.reconciliar_nn", nameof(Episodio), e.Id,
                new { PacienteId = provisionalId, e.NnTemporalId },
                new { PacienteId = real.Id, ValidadorUsuarioId = cmd.ValidadorUsuarioId, Episodios = episodios.Count, Hc = hcs.Count, Notas = notas.Count },
                tenantId, motivo);
            await db.SaveChangesAsync(ct);
            return await EpisodiosDb.EpisodioDtoAsync(db, e, ct);
        }, ct);

    // ---------- participantes ----------

    public Task<EpisodioParticipanteDto> AgregarParticipanteAsync(AgregarParticipanteCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(db => AgregarParticipanteAsync(db, cmd, ct), ct);

    public async Task<EpisodioParticipanteDto> AgregarParticipanteAsync(IApplicationDbContext db, AgregarParticipanteCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var e = await CargarAsync(db, cmd.EpisodioId, ct);
        if (EpisodioTransicionValidator.EsTerminal(e.Estado))
            throw new InvalidOperationException("El episodio esta cerrado; no admite participantes nuevos.");
        var prof = await db.Profesionales.AsNoTracking().Where(p => p.Id == cmd.ProfesionalId).Select(p => new { p.NombreCompleto }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El profesional no existe.");
        var desde = (cmd.Desde ?? clock.GetUtcNow()).ToUniversalTime();

        if (cmd.Rol == ParticipanteRol.MedicoTratante)
        {
            // Un solo medico tratante activo: cambiarlo cierra el anterior en la misma transaccion.
            var activos = await db.EpisodioParticipantes
                .Where(p => p.EpisodioId == e.Id && p.Rol == ParticipanteRol.MedicoTratante && p.Hasta == null).ToListAsync(ct);
            foreach (var a in activos) a.Hasta = desde;
        }
        if (await db.EpisodioParticipantes.AnyAsync(p => p.EpisodioId == e.Id && p.ProfesionalId == cmd.ProfesionalId && p.Rol == cmd.Rol && p.Hasta == null, ct))
            throw new InvalidOperationException("El profesional ya participa en el episodio con ese rol.");

        var part = new EpisodioParticipante
        {
            TenantId = tenantId,
            EpisodioId = e.Id,
            ProfesionalId = cmd.ProfesionalId,
            Rol = cmd.Rol,
            Desde = desde,
        };
        db.EpisodioParticipantes.Add(part);
        await EpisodiosDb.GuardarAsync(db, ct, "El profesional ya participa en el episodio con ese rol desde esa hora.");
        return new EpisodioParticipanteDto(part.Id, part.ProfesionalId, prof.NombreCompleto, part.Rol, part.Desde, part.Hasta);
    }

    public Task CerrarParticipacionAsync(CerrarParticipacionCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(async db => { await CerrarParticipacionAsync(db, cmd, ct); return true; }, ct);

    public async Task CerrarParticipacionAsync(IApplicationDbContext db, CerrarParticipacionCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var p = await db.EpisodioParticipantes.FirstOrDefaultAsync(x => x.Id == cmd.ParticipanteId && x.EpisodioId == cmd.EpisodioId, ct)
            ?? throw new InvalidOperationException("La participacion no existe.");
        if (p.Hasta is not null) throw new InvalidOperationException("La participacion ya estaba cerrada.");
        var hasta = (cmd.Hasta ?? clock.GetUtcNow()).ToUniversalTime();
        if (hasta < p.Desde) throw new InvalidOperationException("La hora de fin no puede ser anterior al inicio de la participacion.");
        p.Hasta = hasta;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<EpisodioParticipanteDto>> ListarParticipantesAsync(Guid episodioId, bool soloActivos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.EpisodioParticipantes.AsNoTracking().Where(p => p.EpisodioId == episodioId);
        if (soloActivos) q = q.Where(p => p.Hasta == null);
        var filas = await q.OrderBy(p => p.Desde).ToListAsync(ct);
        var ids = filas.Select(f => f.ProfesionalId).Distinct().ToList();
        var nombres = await db.Profesionales.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        return filas.Select(f => new EpisodioParticipanteDto(f.Id, f.ProfesionalId, nombres.GetValueOrDefault(f.ProfesionalId, ""), f.Rol, f.Desde, f.Hasta)).ToList();
    }

    // ---------- datos extra ----------

    public Task<EpisodioDto> ActualizarDatosExtraAsync(ActualizarDatosExtraCmd cmd, CancellationToken ct = default) =>
        EnTransaccion(db => ActualizarDatosExtraAsync(db, cmd, ct), ct);

    public async Task<EpisodioDto> ActualizarDatosExtraAsync(IApplicationDbContext db, ActualizarDatosExtraCmd cmd, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var e = await CargarAsync(db, cmd.EpisodioId, ct);
        var actual = JsonNode.Parse(NormalizarJsonObjeto(e.DatosExtraJson))!.AsObject();
        var cambios = JsonNode.Parse(NormalizarJsonObjeto(cmd.DatosExtraJsonMerge))!.AsObject();
        foreach (var (k, v) in cambios.ToList())
        {
            if (v is null) actual.Remove(k);
            else actual[k] = v.DeepClone();
        }
        e.DatosExtraJson = actual.ToJsonString();
        await db.SaveChangesAsync(ct);
        // IMP-96: unico DTO con el JSON completo (eco de lo que el llamador acaba de escribir).
        return await EpisodiosDb.EpisodioDtoAsync(db, e, ct, incluirDatosExtra: true);
    }

    private static string NormalizarJsonObjeto(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return "{}";
        try
        {
            var node = JsonNode.Parse(json);
            if (node is not JsonObject) throw new InvalidOperationException("Los datos extra del episodio deben ser un objeto JSON.");
            return node.ToJsonString();
        }
        catch (System.Text.Json.JsonException)
        {
            throw new InvalidOperationException("Los datos extra del episodio no son un JSON valido.");
        }
    }

    // ---------- linea de tiempo ----------

    /// <summary>IMP-159: detalle del inicio cuando el motivo es de un caso sensible y quien consulta no puede verlo.</summary>
    public const string MotivoReservado = "Motivo de consulta reservado";

    public Task<IReadOnlyList<EpisodioTimelineItemDto>> GetTimelineAsync(Guid episodioId, CancellationToken ct = default) =>
        GetTimelineAsync(episodioId, false, ct);

    public async Task<IReadOnlyList<EpisodioTimelineItemDto>> GetTimelineAsync(Guid episodioId, bool verMotivoReservado, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == episodioId, ct);
        if (e is null) return Array.Empty<EpisodioTimelineItemDto>();
        var reservado = !verMotivoReservado && e.MotivoConsulta is not null
            && await db.UrgenciasIngresos.AsNoTracking().AnyAsync(i => i.EpisodioId == e.Id && (i.SospechaViolencia || i.ConductaSuicida), ct);
        var items = new List<EpisodioTimelineItemDto>
        {
            new(e.FechaInicio, "estado", $"Inicio del episodio {e.Numero}", reservado ? MotivoReservado : e.MotivoConsulta, e.CreatedBy),
        };

        var ubic = await db.EpisodioUbicaciones.AsNoTracking().Where(u => u.EpisodioId == e.Id).ToListAsync(ct);
        var locIds = ubic.Select(u => u.LocationId).Distinct().ToList();
        var locs = await db.Locations.AsNoTracking().Where(l => locIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, ct);
        foreach (var u in ubic)
        {
            var nombre = locs.TryGetValue(u.LocationId, out var l) ? (l.Codigo ?? l.Nombre) : "";
            items.Add(new(u.Desde, "movimiento", u.EsReserva ? $"Reserva de {nombre}" : $"{MotivoNombre(u.Motivo)}: {nombre}", u.Nota, u.ResponsableUsuarioId));
            if (u.Hasta is not null)
                items.Add(new(u.Hasta.Value, "movimiento", $"Sale de {nombre}", null, u.ResponsableUsuarioId));
        }

        var parts = await db.EpisodioParticipantes.AsNoTracking().Where(p => p.EpisodioId == e.Id).ToListAsync(ct);
        var profIds = parts.Select(p => p.ProfesionalId).Distinct().ToList();
        var profs = await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        foreach (var p in parts)
        {
            var nombre = profs.GetValueOrDefault(p.ProfesionalId, "");
            items.Add(new(p.Desde, "participante", $"{RolNombre(p.Rol)}: {nombre}", null, p.CreatedBy));
            if (p.Hasta is not null) items.Add(new(p.Hasta.Value, "participante", $"Termina {RolNombre(p.Rol)}: {nombre}", null, p.UpdatedBy));
        }

        // Cambios de estado operativos y acciones sensibles auditadas (cerrar, cancelar, anular, reabrir, reconciliar).
        var tenantId = e.TenantId;
        var logs = await db.SuperAdminAuditLogs.AsNoTracking()
            .Where(a => a.TenantId == tenantId && a.EntityName == nameof(Episodio) && a.EntityId == e.Id)
            .ToListAsync(ct);
        foreach (var a in logs)
            items.Add(new(a.CreatedAt, "estado", TituloAccion(a.ActionName, a.NewValue), a.Reason, a.ActorUserId));

        // IMP-141 (punto 17): la decision de hospitalizar y la reserva de cama se auditan sobre la solicitud de ingreso,
        // no sobre el episodio de origen; se suman aqui para que el historial de urgencias no termine en la atencion.
        var solicitudes = await db.SolicitudesIngreso.AsNoTracking().Where(x => x.EpisodioOrigenId == e.Id).Select(x => x.Id).ToListAsync(ct);
        if (solicitudes.Count > 0)
        {
            var solLogs = await db.SuperAdminAuditLogs.AsNoTracking()
                .Where(x => x.TenantId == tenantId && x.EntityName == nameof(SolicitudIngreso) && x.EntityId != null && solicitudes.Contains(x.EntityId.Value))
                .ToListAsync(ct);
            var camaIds = solLogs.Select(x => CamaAuditada(x.NewValue) ?? CamaAuditada(x.PreviousValue)).OfType<Guid>().Distinct().ToList();
            var camas = await db.Locations.AsNoTracking().Where(l => camaIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Codigo ?? l.Nombre, ct);
            foreach (var x in solLogs)
            {
                var cama = (CamaAuditada(x.NewValue) ?? CamaAuditada(x.PreviousValue)) is Guid c && camas.TryGetValue(c, out var cod) ? "Cama " + cod : null;
                var detalle = string.Join(" - ", new[] { cama, x.Reason }.Where(t => !string.IsNullOrWhiteSpace(t)));
                items.Add(new(x.CreatedAt, "estado", x.ActionName, detalle.Length == 0 ? null : detalle, x.ActorUserId));
            }
        }

        // Episodios cerrados sin auditoria de cierre (los que creo el ETL homecare ya cerrados): el cierre se
        // deduce de FechaFin y TipoEgreso para que la linea de tiempo no termine en el inicio.
        if (e.FechaFin is { } fin && !logs.Any(a => a.ActionName == "episodio.cerrar"))
            items.Add(new(fin, "estado", "Episodio cerrado",
                string.Join(" - ", new[] { EgresoNombre(e.TipoEgreso), e.DestinoEgreso }.Where(s => !string.IsNullOrWhiteSpace(s))),
                null));

        return items.OrderBy(i => i.En).ToList();
    }

    /// <summary>Nombre del tipo de egreso para la linea de tiempo y la pestana Episodios (una sola tabla, T1 del cierre de la Ola 8).</summary>
    public static string? EgresoNombre(EpisodioTipoEgreso? egreso) => egreso switch
    {
        null => null,
        EpisodioTipoEgreso.AltaMedica => "Alta medica",
        EpisodioTipoEgreso.AltaVoluntaria => "Alta voluntaria",
        EpisodioTipoEgreso.CierreContractual => "Cierre contractual",
        EpisodioTipoEgreso.Hospitalizacion => "Hospitalizacion (ingreso a cama)",
        _ => egreso.ToString(),
    };

    /// <summary>IMP-141: rol del participante en la linea de tiempo con nombre para el usuario, no el nombre interno.</summary>
    public static string RolNombre(ParticipanteRol rol) => rol switch
    {
        ParticipanteRol.Admisor => "Admisor",
        ParticipanteRol.Triador => "Triador",
        ParticipanteRol.MedicoTratante => "Medico tratante",
        ParticipanteRol.MedicoInterconsultor => "Medico interconsultor",
        ParticipanteRol.EnfermeraJefe => "Enfermera jefe",
        ParticipanteRol.Auxiliar => "Auxiliar",
        ParticipanteRol.Anestesiologo => "Anestesiologo",
        ParticipanteRol.Cirujano => "Cirujano",
        ParticipanteRol.Instrumentador => "Instrumentador",
        ParticipanteRol.TerapiaRespiratoria => "Terapia respiratoria",
        ParticipanteRol.Camillero => "Camillero",
        ParticipanteRol.Otro => "Otro participante",
        _ => rol.ToString(),
    };

    /// <summary>IMP-141: motivo del movimiento de ubicacion con nombre para el usuario ("CambioCama" -> "Cambio de cama").</summary>
    public static string MotivoNombre(UbicacionMotivo motivo) => motivo switch
    {
        UbicacionMotivo.Ingreso => "Ingreso",
        UbicacionMotivo.Traslado => "Traslado",
        UbicacionMotivo.Reserva => "Reserva",
        UbicacionMotivo.CambioCama => "Cambio de cama",
        UbicacionMotivo.Aislamiento => "Aislamiento",
        UbicacionMotivo.Procedimiento => "Procedimiento",
        UbicacionMotivo.Retorno => "Retorno",
        UbicacionMotivo.Egreso => "Egreso",
        UbicacionMotivo.Correccion => "Correccion",
        _ => motivo.ToString(),
    };

    private static string TituloAccion(string accion, string? valorNuevo) => accion switch
    {
        "episodio.estado" => EstadoAuditado(valorNuevo) is { } estado
            ? $"Pasa a {EpisodioTransicionValidator.Nombre(estado)}"
            : "Cambio de estado",
        "episodio.cerrar" => "Episodio cerrado",
        "episodio.cancelar" => "Episodio cancelado",
        "episodio.anular" => "Episodio anulado",
        "episodio.reabrir" => "Episodio reabierto",
        "episodio.reconciliar_nn" => "Identidad NN reconciliada",
        "episodio.abrir_traspaso" => "Episodio abierto por traspaso",
        _ => accion,
    };

    /// <summary>IMP-141: CamaLocationId de la auditoria de una solicitud de ingreso (JSON web, sin distinguir mayusculas).</summary>
    private static Guid? CamaAuditada(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject o) return null;
            foreach (var kv in o)
                if (string.Equals(kv.Key, "CamaLocationId", StringComparison.OrdinalIgnoreCase)
                    && kv.Value is JsonValue v && v.TryGetValue<string>(out var t) && Guid.TryParse(t, out var g))
                    return g;
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    /// <summary>Lee el Estado del valor nuevo de una auditoria "episodio.estado" (JSON web, sin distinguir mayusculas).</summary>
    private static EpisodioEstado? EstadoAuditado(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            foreach (var p in doc.RootElement.EnumerateObject())
                if (string.Equals(p.Name, "Estado", StringComparison.OrdinalIgnoreCase)
                    && Enum.TryParse<EpisodioEstado>(p.Value.GetString(), out var estado))
                    return estado;
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    // ---------- helpers ----------

    private static async Task<Episodio> CargarAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        await db.Episodios.FirstOrDefaultAsync(x => x.Id == episodioId, ct)
            ?? throw new InvalidOperationException("El episodio no existe.");

    private static void Validar(Episodio e, EpisodioEstado hacia)
    {
        var err = EpisodioTransicionValidator.Validar(e.Tipo, e.Estado, hacia);
        if (err is not null) throw new InvalidOperationException(err);
    }

    private static string MotivoObligatorio(string? motivo, string accion)
    {
        if (string.IsNullOrWhiteSpace(motivo) || motivo.Trim().Length < MotivoMin)
            throw new InvalidOperationException($"Indica el motivo para {accion} (minimo {MotivoMin} caracteres).");
        return motivo.Trim();
    }

    private sealed record TraspasoCierre(bool MismaTransaccion, DateTimeOffset? RegistradoEn);

    /// <summary>
    /// IMP-95 (U2, revision nivel4 M1-M5): reglas del hijo con padre terminal. Padre Finished, mismo paciente y
    /// tenant, de urgencias a observacion / hospitalizacion / UCI, cierre del padre en esta transaccion (fila
    /// episodio.cerrar aun en el contexto) o registrado hace a lo sumo TraspasoMargen, y sin otro hijo abierto.
    /// </summary>
    private async Task<TraspasoCierre> ValidarTraspasoAsync(IApplicationDbContext db, AbrirEpisodioCmd cmd, Episodio padre,
        Guid tenantId, CancellationToken ct)
    {
        if (padre.Estado != EpisodioEstado.Finished)
            throw new InvalidOperationException("El episodio padre fue cancelado o anulado; no admite traspaso.");
        if (padre.TenantId != tenantId)
            throw new InvalidOperationException("El episodio padre no pertenece a esta entidad.");
        if (padre.PacienteId != cmd.PacienteId)
            throw new InvalidOperationException("El traspaso debe ser del mismo paciente del episodio padre.");
        if (padre.Tipo != EpisodioTipo.Urgencias || cmd.Tipo is not (EpisodioTipo.Observacion or EpisodioTipo.Hospitalizacion or EpisodioTipo.Uci))
            throw new InvalidOperationException("Un traspaso solo va de urgencias a observacion, hospitalizacion o UCI.");

        TraspasoCierre? cierre = null;
        // M1: el cierre compuesto en la misma transaccion deja su fila en el contexto (Added sin sellar o ya guardada).
        if (db.SuperAdminAuditLogs.Local.Any(a => a.ActionName == "episodio.cerrar" && a.EntityId == padre.Id))
            cierre = new TraspasoCierre(true, null);
        else
        {
            var limite = clock.GetUtcNow() - TraspasoMargen;   // M2: mismo TimeProvider que sella CreatedAt
            var registrado = await db.SuperAdminAuditLogs.AsNoTracking()
                .Where(a => a.ActionName == "episodio.cerrar" && a.EntityId == padre.Id && a.TenantId == tenantId && a.CreatedAt >= limite)
                .OrderByDescending(a => a.CreatedAt).Select(a => (DateTimeOffset?)a.CreatedAt).FirstOrDefaultAsync(ct);
            if (registrado is not null) cierre = new TraspasoCierre(false, registrado);
        }
        if (cierre is null)
            throw new InvalidOperationException(
                $"El traspaso debe hacerse dentro de los {(int)TraspasoMargen.TotalMinutes} minutos del cierre del episodio padre.");

        if (await db.Episodios.AnyAsync(h => h.EpisodioPadreId == padre.Id && h.Activo
                && h.Estado != EpisodioEstado.Finished && h.Estado != EpisodioEstado.Cancelled && h.Estado != EpisodioEstado.EnteredInError, ct))
            throw new InvalidOperationException("El episodio padre ya tiene un episodio hijo abierto.");
        return cierre;
    }

    /// <summary>
    /// IMP-98 (D21): el padre es de urgencias y su UNICO hijo abierto es <paramref name="hijoId"/>, de hospitalizacion, del
    /// mismo paciente (el query filter ya deja solo el tenant). Otro hijo abierto: mismo rechazo que el cierre comun.
    /// </summary>
    private static async Task ValidarExcepcionIngresoCamaAsync(IApplicationDbContext db, Episodio padre, Guid hijoId, CancellationToken ct)
    {
        if (padre.Tipo != EpisodioTipo.Urgencias)
            throw new InvalidOperationException("El cierre por ingreso a cama solo aplica a un episodio de urgencias.");
        var abiertos = await db.Episodios.AsNoTracking().Where(h => h.EpisodioPadreId == padre.Id && h.Activo
                && h.Estado != EpisodioEstado.Finished && h.Estado != EpisodioEstado.Cancelled && h.Estado != EpisodioEstado.EnteredInError)
            .Select(h => new { h.Id, h.Tipo, h.PacienteId, h.TenantId }).ToListAsync(ct);
        var hijo = abiertos.FirstOrDefault(h => h.Id == hijoId);
        if (hijo is null || hijo.Tipo != EpisodioTipo.Hospitalizacion || hijo.PacienteId != padre.PacienteId || hijo.TenantId != padre.TenantId)
            throw new InvalidOperationException(MsgIngresoCamaHijoInvalido);
        if (abiertos.Count > 1)
            throw new InvalidOperationException("El episodio tiene episodios hijos abiertos; cierralos primero.");
    }

    private static async Task ValidarSinHijosAbiertosAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct)
    {
        var hijos = await db.Episodios.AnyAsync(h => h.EpisodioPadreId == episodioId && h.Activo
            && h.Estado != EpisodioEstado.Finished && h.Estado != EpisodioEstado.Cancelled && h.Estado != EpisodioEstado.EnteredInError, ct);
        if (hijos) throw new InvalidOperationException("El episodio tiene episodios hijos abiertos; cierralos primero.");
    }

    private async Task LiberarSiUbicadoAsync(IApplicationDbContext db, Episodio e, UbicacionMotivo motivo, string? nota,
        bool saltarLimpieza, bool tienePermisoSaltarLimpieza, CancellationToken ct, DateTimeOffset? horaReal = null)
    {
        if (!await db.EpisodioUbicaciones.AnyAsync(u => u.EpisodioId == e.Id && u.Hasta == null, ct)) return;
        await ubicaciones.LiberarAsync(db, new LiberarUbicacionCmd(e.Id, motivo, nota, saltarLimpieza, horaReal), tienePermisoSaltarLimpieza, ct);
    }

    private static async Task CerrarParticipantesAsync(IApplicationDbContext db, Guid episodioId, DateTimeOffset hasta, CancellationToken ct)
    {
        var activos = await db.EpisodioParticipantes.Where(p => p.EpisodioId == episodioId && p.Hasta == null).ToListAsync(ct);
        foreach (var p in activos) p.Hasta = hasta < p.Desde ? p.Desde : hasta;
    }
}
