using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <inheritdoc cref="IHospitalizacionEstanciaService"/>
public sealed partial class HospitalizacionEstanciaService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioService episodios,
    IEpisodioUbicacionService ubicaciones,
    ILocationService locations,
    IAlertaClinicaService alertas,
    IHospitalizacionPolicyService politicas,
    IUrgenciasEpisodioService urgencias) : IHospitalizacionEstanciaService
{
    public const string MsgYaRecibido = "Enfermeria ya recibio al paciente: el ingreso no se anula. Si corresponde, se traslada o se egresa.";
    public const string MsgTrasladoAbierto = "El paciente ya tiene un traslado por recibir; confirmalo o cancelalo primero.";

    private async Task<HospitalizacionEpisodioDto> EnTransaccion(Guid episodioId, HospitalizacionPermisos permisos,
        Func<IApplicationDbContext, Episodio, HospitalizacionIngreso, Task> accion, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (e, ingreso) = await EstanciaDb.BloquearAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        await accion(db, e, ingreso);
        await EpisodiosDb.GuardarAsync(db, ct, "Otro usuario acaba de mover al paciente. Actualiza la pantalla.");
        var dto = await EstanciaDb.DtoAsync(db, e, permisos, politicas, clock.GetUtcNow(), ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    // ---------- traslado (D27) ----------

    public async Task<IReadOnlyList<CamaPropuestaDto>> ProponerCamasAsync(Guid episodioId, Guid? unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        // Tambien la enfermera que registra el regreso de un permiso que libero la cama.
        HospitalizacionPermisos.Exigir(permisos.Trasladar || permisos.PermisoSalida, "Elegir otra cama", HospitalizacionPermisos.PermTrasladar);
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Hospitalizacion, ct)
            ?? throw new InvalidOperationException(HospitalizacionService.MsgNoExiste);
        var ingreso = await db.HospitalizacionIngresos.AsNoTracking().FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct)
            ?? throw new InvalidOperationException(HospitalizacionService.MsgSinIngreso);
        var actual = (await EstanciaDb.CamaActualAsync(db, e.Id, ct))?.LocationId;
        var unidades = await HospitalizacionCamas.UnidadesAsync(db, e.SucursalId, ct);
        if (unidadLocationId is Guid u) unidades = unidades.Where(x => x.Id == u).ToList();
        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var evaluadas = await HospitalizacionCamas.EvaluarParaAsync(db, unidades, NecesidadCama.De(e, ingreso), politica, politica.PermitirContingencia, ct);
        return HospitalizacionCamas.Propuestas(evaluadas.Where(x => x.Cama.Cama.Id != actual));
    }

    public Task<HospitalizacionEpisodioDto> TrasladarAsync(TrasladarCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.Trasladar, "Trasladar al paciente", HospitalizacionPermisos.PermTrasladar);
        var justificacion = SolicitudIngresoService.Motivo(cmd.Justificacion, "trasladar al paciente");
        if (cmd.Motivo is not (UbicacionMotivo.Traslado or UbicacionMotivo.CambioCama or UbicacionMotivo.Aislamiento or UbicacionMotivo.Correccion))
            throw new InvalidOperationException("El motivo del traslado no es valido.");
        var correccion = cmd.Motivo == UbicacionMotivo.Correccion;
        if (cmd.HoraReal is not null && !correccion)
            throw new InvalidOperationException("La hora real se registra al recibir el traslado o al corregir la cama.");
        return EnTransaccion(cmd.EpisodioId, permisos, async (db, e, ingreso) =>
        {
            if (e.Estado is not (EpisodioEstado.Arrived or EpisodioEstado.InProgress))
                throw new InvalidOperationException("El paciente esta de permiso; registra su regreso antes de trasladarlo.");
            var actual = await EstanciaDb.CamaActualAsync(db, e.Id, ct) ?? throw new InvalidOperationException("El paciente no esta en una cama.");
            if (actual.LocationId == cmd.CamaDestinoId) throw new InvalidOperationException("El paciente ya esta en esa cama.");
            if (await EstanciaDb.TrasladoAbiertoAsync(db, e.Id, ct) is not null) throw new InvalidOperationException(MsgTrasladoAbierto);
            var politica = await politicas.GetAsync(e.SucursalId, ct);
            var destino = await HospitalizacionCamas.ValidarDestinoAsync(db, NecesidadCama.De(e, ingreso), cmd.CamaDestinoId, politica, politica.PermitirContingencia,
                actual.LocationId, ct);
            if (destino.Cama.EsContingencia && !cmd.ForzarContingencia) throw new InvalidOperationException(SolicitudIngresoService.MsgContingenciaSinConfirmar);

            var ahora = clock.GetUtcNow();
            var t = new TrasladoPendiente
            {
                TenantId = e.TenantId,
                EpisodioId = e.Id,
                LocationOrigenId = actual.LocationId,
                LocationDestinoId = destino.Cama.Id,
                UnidadDestinoId = destino.Unidad.Id,
                Motivo = cmd.Motivo,
                Justificacion = justificacion,
                SolicitadoEn = ahora,
                SolicitadoPorUsuarioId = tenant.UserId ?? Guid.Empty,
                IniciadoEn = ahora,
                VenceEn = ahora.AddMinutes(politica.TrasladoSinRecibirMin),
            };
            if (correccion)
            {
                await MoverAsync(db, e, ingreso, actual.LocationId, destino, cmd.Motivo, justificacion, cmd.HoraReal, politica, ct);
                Recibido(t, cmd.HoraReal, justificacion, ahora);
            }
            else
            {
                await CambiarEstadoAsync(db, destino.Cama.Id, LocationEstado.Reservada, "Paciente en traslado", HospitalizacionCamas.OrigenTraslado, ct);
                if (ingreso.AislamientoRequerido is not null && politica.AislamientoBloqueaHermanas)
                    await HospitalizacionCamas.BloquearVecinasAsync(db, locations, destino, e.Id, HospitalizacionCamas.OrigenTraslado, ct);
            }
            db.TrasladosPendientes.Add(t);
            audit.Auditar(db, tenant, "hospitalizacion.trasladar", nameof(Episodio), e.Id, new { CamaLocationId = actual.LocationId, e.UnidadActualId },
                new { CamaLocationId = destino.Cama.Id, UnidadLocationId = destino.Unidad.Id, Motivo = cmd.Motivo.ToString(), PorRecibir = !correccion,
                    Contingencia = destino.Cama.EsContingencia, cmd.HoraReal }, e.TenantId, justificacion);
        }, ct);
    }

    public Task<HospitalizacionEpisodioDto> ConfirmarRecepcionAsync(RecibirTrasladoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        // La enfermera de la unidad destino recibe con el mismo permiso con que recibe un ingreso.
        HospitalizacionPermisos.Exigir(permisos.Ingresar, "Recibir el traslado", HospitalizacionPermisos.PermIngresar);
        var tarde = cmd.RecibidoEn is null ? null : SolicitudIngresoService.Motivo(cmd.Motivo, "registrar la recepcion con otra hora");
        return EnTransaccion(cmd.EpisodioId, permisos, async (db, e, ingreso) =>
        {
            var t = await EstanciaDb.TrasladoAbiertoAsync(db, e.Id, ct) ?? throw new InvalidOperationException("El paciente no tiene un traslado por recibir.");
            if (TrasladoPendienteTransicionValidator.Validar(t.Estado, TrasladoPendienteEstado.Recibido) is { } err) throw new InvalidOperationException(err);
            if (cmd.RecibidoEn is DateTimeOffset hora && hora.ToUniversalTime() < t.SolicitadoEn.AddMinutes(-1))
                throw new InvalidOperationException("El paciente no pudo llegar antes de pedirse el traslado.");
            var politica = await politicas.GetAsync(e.SucursalId, ct);
            // Se vuelve a mirar la habitacion: pudo cambiar el aislamiento del paciente o el de un vecino mientras llegaba.
            var destino = await HospitalizacionCamas.ValidarDestinoAsync(db, NecesidadCama.De(e, ingreso), t.LocationDestinoId, politica, true, t.LocationOrigenId, ct);
            await CambiarEstadoAsync(db, destino.Cama.Id, LocationEstado.Disponible, null, HospitalizacionCamas.OrigenTraslado, ct);
            await MoverAsync(db, e, ingreso, t.LocationOrigenId, destino, t.Motivo, tarde ?? t.Justificacion, cmd.RecibidoEn, politica, ct);
            Recibido(t, cmd.RecibidoEn, tarde, clock.GetUtcNow());
            await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Traslado recibido", ct, HospitalizacionAlertaTipos.TrasladoSinRecibir);
            audit.Auditar(db, tenant, "hospitalizacion.traslado_recibir", nameof(TrasladoPendiente), t.Id, new { Estado = nameof(TrasladoPendienteEstado.EnTraslado) },
                new { Estado = t.Estado.ToString(), CamaLocationId = t.LocationDestinoId, t.RecibidoEn, t.RecibidoRegistradoEn }, e.TenantId, tarde);
        }, ct);
    }

    public Task<HospitalizacionEpisodioDto> CancelarTrasladoAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Trasladar || permisos.Ingresar, "Cancelar el traslado", HospitalizacionPermisos.PermTrasladar);
        var texto = SolicitudIngresoService.Motivo(motivo, "cancelar el traslado");
        return EnTransaccion(episodioId, permisos, async (db, e, _) =>
        {
            var t = await EstanciaDb.TrasladoAbiertoAsync(db, e.Id, ct) ?? throw new InvalidOperationException("El paciente no tiene un traslado por recibir.");
            await CancelarAsync(db, t, texto, ct);
        }, ct);
    }

    private async Task CancelarAsync(IApplicationDbContext db, TrasladoPendiente t, string motivo, CancellationToken ct)
    {
        if (TrasladoPendienteTransicionValidator.Validar(t.Estado, TrasladoPendienteEstado.Cancelado, motivo) is { } err) throw new InvalidOperationException(err);
        var antes = t.Estado;
        (t.Estado, t.CerradoMotivo) = (TrasladoPendienteEstado.Cancelado, motivo);
        await CambiarEstadoAsync(db, t.LocationDestinoId, LocationEstado.Disponible, null, HospitalizacionCamas.OrigenTraslado, ct);
        await HospitalizacionCamas.LevantarVecinasAsync(db, locations, t.EpisodioId, "Traslado cancelado", HospitalizacionCamas.OrigenTraslado, ct, t.LocationDestinoId);
        await HospitalizacionAlertas.CerrarAsync(alertas, db, t.EpisodioId, "Traslado cancelado", ct, HospitalizacionAlertaTipos.TrasladoSinRecibir);
        audit.Auditar(db, tenant, "hospitalizacion.traslado_cancelar", nameof(TrasladoPendiente), t.Id, new { Estado = antes.ToString(), CamaLocationId = t.LocationDestinoId },
            new { Estado = t.Estado.ToString() }, t.TenantId, motivo);
    }

    private void Recibido(TrasladoPendiente t, DateTimeOffset? horaReal, string? motivo, DateTimeOffset ahora)
    {
        t.Estado = TrasladoPendienteEstado.Recibido;
        t.RecibidoEn = horaReal?.ToUniversalTime() ?? ahora;
        t.RecibidoPorUsuarioId = tenant.UserId;
        if (horaReal is not null) (t.RecibidoRegistradoEn, t.RecibidoTardeMotivo) = (ahora, motivo);
    }

    /// <summary>Pasa al paciente a la cama destino: origen a limpieza, aislamiento y vecinas en su sitio, aviso de contingencia al dia.</summary>
    private async Task MoverAsync(IApplicationDbContext db, Episodio e, HospitalizacionIngreso ingreso, Guid origenId, CamaUbicada destino, UbicacionMotivo motivo,
        string nota, DateTimeOffset? horaReal, HospitalizacionPolicyDto politica, CancellationToken ct)
    {
        await ubicaciones.MoverAsync(db, new MoverUbicacionCmd(e.Id, destino.Cama.Id, motivo, nota, false, horaReal), false, ct);
        if (ingreso.AislamientoRequerido is { } aislamiento)
        {
            await HospitalizacionCamas.AislarAsync(db, locations, destino, e.Id, aislamiento, politica.AislamientoBloqueaHermanas, HospitalizacionCamas.OrigenTraslado, ct);
            await HospitalizacionCamas.LevantarVecinasAsync(db, locations, e.Id, "El paciente aislado cambio de cama", HospitalizacionCamas.OrigenTraslado, ct, origenId);
        }
        await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Cambio de cama", ct, HospitalizacionAlertaTipos.ContingenciaActiva);
        await db.SaveChangesAsync(ct);   // antes de crear otra del mismo tipo: la busqueda va a la base
        if (destino.Cama.EsContingencia) await HospitalizacionAlertas.ContingenciaAsync(alertas, db, e.Id, e.PacienteId, destino.Unidad.Id, destino.Cama, ct);
    }

    private Task CambiarEstadoAsync(IApplicationDbContext db, Guid camaId, LocationEstado estado, string? motivo, string origen, CancellationToken ct) =>
        locations.CambiarEstadoAsync(db, new CambiarEstadoLocationCmd(camaId, estado, motivo), new LocationOperacionContexto(false, false, origen), ct);

    // ---------- aislamiento (D25, D30) ----------

    public Task<HospitalizacionEpisodioDto> DeclararAislamientoAsync(DeclararAislamientoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.Ingresar || permisos.PlanCuidado, "Declarar un aislamiento", HospitalizacionPermisos.PermPlanCuidado);
        var motivo = SolicitudIngresoService.Motivo(cmd.Motivo, "declarar el aislamiento");
        if (motivo.Length > 500) throw new InvalidOperationException("El motivo admite maximo 500 caracteres.");
        return EnTransaccion(cmd.EpisodioId, permisos, async (db, e, ingreso) =>
        {
            if (ingreso.AislamientoRequerido == cmd.Tipo) throw new InvalidOperationException("El paciente ya esta en ese aislamiento.");
            var antes = ingreso.AislamientoRequerido;
            var politica = await politicas.GetAsync(e.SucursalId, ct);
            (ingreso.AislamientoRequerido, ingreso.AislamientoMotivo) = (cmd.Tipo, motivo);
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, JsonSerializer.Serialize(new { aislamiento = cmd.Tipo.ToString() })), ct);

            var companeros = 0;
            if (await EstanciaDb.CamaActualAsync(db, e.Id, ct) is { } actual && await HospitalizacionCamas.UbicadaAsync(db, actual.LocationId, ct) is { } cama)
            {
                if (cama.Habitacion is not null) await SolicitudesDb.BloquearNodoAsync(db, cama.Habitacion.Id, e.TenantId, ct);
                if (cama.Cama.Estado == LocationEstado.Ocupada)
                    await HospitalizacionCamas.AislarAsync(db, locations, cama, e.Id, cmd.Tipo, politica.AislamientoBloqueaHermanas, HospitalizacionCamas.OrigenAislamiento, ct);
                if (cama.Habitacion is not null)
                    companeros = await db.EpisodioUbicaciones.CountAsync(u => u.Hasta == null && !u.EsReserva && u.EpisodioId != e.Id
                        && db.Locations.Any(l => l.Id == u.LocationId && l.ParentId == cama.Habitacion.Id), ct);
            }
            await AvisarAislamientoAsync(alertas, db, e, ingreso, politica, companeros, ct);
            audit.Auditar(db, tenant, "hospitalizacion.aislamiento_declarar", nameof(HospitalizacionIngreso), ingreso.Id, new { Aislamiento = antes?.ToString() },
                new { Aislamiento = cmd.Tipo.ToString(), PacientesEnLaHabitacion = companeros }, e.TenantId, motivo);
        }, ct);
    }

    /// <summary>Aviso al comite de infecciones. Si cambia el tipo, el aviso anterior se reemplaza.</summary>
    internal static async Task AvisarAislamientoAsync(IAlertaClinicaService alertas, IApplicationDbContext db, Episodio e, HospitalizacionIngreso ingreso,
        HospitalizacionPolicyDto politica, int companeros, CancellationToken ct)
    {
        await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Cambio el aislamiento", ct, HospitalizacionAlertaTipos.AislamientoDeclarado);
        await db.SaveChangesAsync(ct);
        var tipo = CamaCompatibilidad.NombreAislamiento(ingreso.AislamientoRequerido!.Value);
        await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.AislamientoDeclarado, AlertaSeveridad.Advertencia,
            $"Aislamiento {tipo} declarado - {e.Numero}",
            companeros == 0 ? "Aviso al comite de infecciones."
                : $"Aviso al comite de infecciones. {(companeros == 1 ? "Hay otro paciente" : $"Hay {companeros} pacientes mas")} en la habitacion.",
            e, ingreso.Id, nameof(HospitalizacionIngreso), new { aislamiento = ingreso.AislamientoRequerido.ToString(), companeros },
            rol: await HospitalizacionAlertas.RolAsync(db, politica.RolComiteInfeccionesId, ct)), ct);
    }

    public Task<HospitalizacionEpisodioDto> LevantarAislamientoAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.LevantarAislamiento, "Levantar un aislamiento", HospitalizacionPermisos.PermLevantarAislamiento);
        var texto = SolicitudIngresoService.Motivo(motivo, "levantar el aislamiento");
        return EnTransaccion(episodioId, permisos, async (db, e, ingreso) =>
        {
            if (ingreso.AislamientoRequerido is not { } tipo) throw new InvalidOperationException("El paciente no esta en aislamiento.");
            (ingreso.AislamientoRequerido, ingreso.AislamientoMotivo) = (null, null);
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, """{"aislamiento":null}"""), ct);
            if (await EstanciaDb.CamaActualAsync(db, e.Id, ct) is { } actual
                && await db.Locations.AsNoTracking().AnyAsync(l => l.Id == actual.LocationId && l.Estado == LocationEstado.Aislamiento, ct))
                await CambiarEstadoAsync(db, actual.LocationId, LocationEstado.Ocupada, texto, HospitalizacionCamas.OrigenAislamiento, ct);
            await HospitalizacionCamas.LevantarVecinasAsync(db, locations, e.Id, "Aislamiento levantado", HospitalizacionCamas.OrigenAislamiento, ct);
            await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Aislamiento levantado", ct, HospitalizacionAlertaTipos.AislamientoDeclarado);
            audit.Auditar(db, tenant, "hospitalizacion.aislamiento_levantar", nameof(HospitalizacionIngreso), ingreso.Id, new { Aislamiento = tipo.ToString() },
                new { Aislamiento = (string?)null }, e.TenantId, texto);
        }, ct);
    }

    // ---------- responsables y alta prevista ----------

    public Task<HospitalizacionEpisodioDto> CambiarMedicoTratanteAsync(Guid episodioId, Guid profesionalId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.CambiarTratante, "Cambiar el medico tratante", HospitalizacionPermisos.PermCambiarTratante);
        var texto = SolicitudIngresoService.Motivo(motivo, "cambiar el medico tratante");
        return EnTransaccion(episodioId, permisos, async (db, e, _) =>
        {
            await SolicitudIngresoService.ValidarProfesionalAsync(db, profesionalId, "El medico tratante", ct);
            var anterior = await db.EpisodioParticipantes.AsNoTracking().Where(p => p.EpisodioId == e.Id && p.Rol == ParticipanteRol.MedicoTratante && p.Hasta == null)
                .Select(p => (Guid?)p.ProfesionalId).FirstOrDefaultAsync(ct);
            if (anterior == profesionalId) throw new InvalidOperationException("Ese ya es el medico tratante.");
            await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, profesionalId, ParticipanteRol.MedicoTratante, clock.GetUtcNow()), ct);
            audit.Auditar(db, tenant, "hospitalizacion.cambiar_tratante", nameof(Episodio), e.Id, new { ProfesionalId = anterior }, new { ProfesionalId = profesionalId }, e.TenantId, texto);
        }, ct);
    }

    public Task<HospitalizacionEpisodioDto> CambiarServicioTratanteAsync(Guid episodioId, string servicio, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.CambiarTratante, "Cambiar el servicio tratante", HospitalizacionPermisos.PermCambiarTratante);
        var nuevo = SolicitudIngresoService.Obligatorio(servicio, 200, "Indica el servicio tratante.", "El servicio");
        var texto = SolicitudIngresoService.Motivo(motivo, "cambiar el servicio tratante");
        return EnTransaccion(episodioId, permisos, async (db, e, ingreso) =>
        {
            if (string.Equals(ingreso.ServicioTratante, nuevo, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ese ya es el servicio tratante.");
            var antes = ingreso.ServicioTratante;
            ingreso.ServicioTratante = nuevo;
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, JsonSerializer.Serialize(new { servicioTratante = nuevo })), ct);
            audit.Auditar(db, tenant, "hospitalizacion.cambiar_servicio", nameof(HospitalizacionIngreso), ingreso.Id, new { ServicioTratante = antes },
                new { ServicioTratante = nuevo }, e.TenantId, texto);
        }, ct);
    }

    public Task<HospitalizacionEpisodioDto> RegistrarAltaPrevistaAsync(Guid episodioId, DateTimeOffset? altaPrevistaEn, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Ingresar || permisos.CambiarTratante, "Registrar el alta prevista", HospitalizacionPermisos.PermIngresar);
        var texto = SolicitudIngresoService.Opcional(nota, 1000, "La nota");
        if (altaPrevistaEn is DateTimeOffset a && HospitalizacionHora.Local(a).Date < HospitalizacionHora.Local(clock.GetUtcNow()).Date)
            throw new InvalidOperationException("El alta prevista no puede ser anterior a hoy.");
        return EnTransaccion(episodioId, permisos, (db, e, ingreso) =>
        {
            var antes = ingreso.AltaPrevistaEn;
            (ingreso.AltaPrevistaEn, ingreso.AltaPrevistaNota) = (altaPrevistaEn?.ToUniversalTime(), altaPrevistaEn is null ? null : texto);
            audit.Auditar(db, tenant, "hospitalizacion.alta_prevista", nameof(HospitalizacionIngreso), ingreso.Id, new { AltaPrevistaEn = antes },
                new { ingreso.AltaPrevistaEn }, e.TenantId);
            return Task.CompletedTask;
        }, ct);
    }

    // ---------- anular el ingreso (usuario, 2026-12-17) ----------

    public async Task<IngresoAnuladoDto> AnularIngresoAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Ingresar, "Anular el ingreso", HospitalizacionPermisos.PermIngresar);
        var texto = SolicitudIngresoService.Motivo(motivo, "anular el ingreso");
        var tenantId = EpisodiosDb.Tenant(tenant);
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Mismo orden que el ingreso: episodio de origen, solicitud y despues el de hospitalizacion.
        var solicitudId = await db.SolicitudesIngreso.AsNoTracking().Where(x => x.EpisodioId == episodioId).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException(SolicitudesDb.MsgNoExiste);
        var s = await SolicitudesDb.BloquearAsync(db, solicitudId, tenantId, ct);
        if (SolicitudIngresoTransicionValidator.ValidarAnulacion(s.Estado) is { } err) throw new InvalidOperationException(err);
        var (e, _) = await EstanciaDb.BloquearAsync(db, episodioId, tenantId, ct);
        if (e.Estado != EpisodioEstado.Arrived) throw new InvalidOperationException(MsgYaRecibido);

        if (await EstanciaDb.TrasladoAbiertoAsync(db, e.Id, ct) is { } traslado) await CancelarAsync(db, traslado, texto, ct);
        foreach (var plan in await db.PlanesCuidadoEnfermeria.Where(p => p.EpisodioId == e.Id && !p.Anulado).ToListAsync(ct))
            (plan.Vigente, plan.Anulado, plan.AnuladoMotivo) = (false, true, "Ingreso anulado");
        await episodios.CancelarAsync(db, new CancelarEpisodioCmd(e.Id, texto), ct);   // la cama pasa a limpieza
        await HospitalizacionCamas.LevantarVecinasAsync(db, locations, e.Id, "Ingreso anulado", HospitalizacionCamas.OrigenLiberar, ct);
        (s.Estado, s.CerradaEn, s.CierreMotivo) = (SolicitudEstado.Cancelada, clock.GetUtcNow(), texto);
        await alertas.CerrarPorEpisodioAsync(db, e.Id, AlertaModulo.Hospitalizacion, null, "Ingreso anulado", ct);
        await db.SaveChangesAsync(ct);

        var reabierta = s.EpisodioOrigenId is Guid origen && await ReabrirUrgenciasAsync(db, origen, e, texto, ct);
        audit.Auditar(db, tenant, "hospitalizacion.ingreso_anular", nameof(SolicitudIngreso), s.Id, new { Estado = nameof(SolicitudEstado.Ingresada), s.CamaAsignadaId },
            new { Estado = s.Estado.ToString(), s.EpisodioId, UrgenciasReabierta = reabierta }, tenantId, texto);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new IngresoAnuladoDto(e.Numero, reabierta);
    }

    /// <summary>Solo si este ingreso fue el que cerro urgencias y el paciente no volvio a entrar alli por su cuenta.</summary>
    private async Task<bool> ReabrirUrgenciasAsync(IApplicationDbContext db, Guid origenId, Episodio hijo, string motivo, CancellationToken ct)
    {
        var o = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == origenId, ct);
        if (o is not { Tipo: EpisodioTipo.Urgencias, Estado: EpisodioEstado.Finished, TipoEgreso: EpisodioTipoEgreso.Hospitalizacion } || o.DestinoEgreso != hijo.Numero)
            return false;
        if (await db.Episodios.AnyAsync(x => x.PacienteId == o.PacienteId && x.Tipo == EpisodioTipo.Urgencias && x.SucursalId == o.SucursalId && x.Activo && x.Id != o.Id
                && x.Estado != EpisodioEstado.Finished && x.Estado != EpisodioEstado.Cancelled && x.Estado != EpisodioEstado.EnteredInError, ct))
            return false;
        await urgencias.ReabrirPorIngresoAnuladoAsync(db, o.Id, hijo.Id, motivo, ct);
        return true;
    }
}
