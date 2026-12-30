using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;
using Visal.Domain.Urgencias;

namespace Visal.Application.Hospitalizacion;

/// <inheritdoc cref="ISolicitudIngresoService"/>
public sealed partial class SolicitudIngresoService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioService episodios,
    IEpisodioUbicacionService ubicaciones,
    ILocationService locations,
    IAlertaClinicaService alertas,
    IHospitalizacionPolicyService politicas,
    IUrgenciasEpisodioService urgencias,
    ISolicitudIngresoCierre cierre) : ISolicitudIngresoService
{
    public const string MsgSedeNoHabilitada = "Hospitalizacion no esta habilitada en esta sede: todavia no se pueden ingresar pacientes.";
    public const string MsgContingenciaSinConfirmar = "La cama es un espacio de contingencia: confirma que quieres usarla.";
    public const string MsgContingenciaSinReserva = "Un espacio de contingencia se reserva primero, con su confirmacion.";
    public const string MsgSoloPendiente = "Los requisitos solo se cambian con la solicitud pendiente; si ya tiene cama, libera primero la reserva.";

    private const int MotivoMin = 5;
    private const int MotivoMax = 1000;
    private const int NotaMax = 2000;

    private async Task<T> EnTransaccion<T>(Func<IApplicationDbContext, Task<T>> accion, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await accion(db);
        await tx.CommitAsync(ct);
        return r;
    }

    // ---------- crear y editar ----------

    public Task<SolicitudIngresoDto> CrearAsync(CrearSolicitudCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Solicitar, "Pedir una cama de hospitalizacion", HospitalizacionPermisos.PermSolicitar);
        return EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var ahora = clock.GetUtcNow();
            var solicitadaEn = (cmd.SolicitadaEn ?? ahora).ToUniversalTime();
            if (solicitadaEn > ahora.AddMinutes(1)) throw new InvalidOperationException("La hora de la solicitud no puede ser futura.");
            if (cmd.ProgramadaPara is not null && cmd.Origen != SolicitudOrigen.Programado)
                throw new InvalidOperationException("La fecha programada solo aplica a un ingreso programado.");
            if (cmd.ProgramadaPara is DateTimeOffset prog && HospitalizacionHora.Local(prog).Date < HospitalizacionHora.Local(ahora).Date)
                throw new InvalidOperationException("La fecha programada no puede ser anterior a hoy.");
            if (SolicitudIngresoTransicionValidator.ValidarPrioridad(cmd.Origen, cmd.Prioridad) is { } errPrioridad) throw new InvalidOperationException(errPrioridad);
            var referencia = Opcional(cmd.ReferenciaExterna, 300, "La institucion o numero de remision");
            if (cmd.Origen == SolicitudOrigen.Referencia && referencia is null)
                throw new InvalidOperationException("Indica la institucion que remite o el numero de la remision.");
            var servicio = Obligatorio(cmd.ServicioSolicitado, 200, "Indica el servicio que recibira al paciente.", "El servicio");
            var motivo = Opcional(cmd.MotivoIngreso, NotaMax, "El motivo de ingreso");
            var dxCodigo = Opcional(cmd.DiagnosticoCodigo, 40, "El codigo del diagnostico");
            var dxNombre = Opcional(cmd.DiagnosticoNombre, 500, "El diagnostico");
            var nota = Opcional(cmd.Nota, NotaMax, "La nota");
            if (!await db.Sucursales.AnyAsync(s => s.Id == cmd.SucursalId && s.Activo, ct)) throw new InvalidOperationException("La sede no existe o esta inactiva.");
            await ValidarProfesionalAsync(db, cmd.SolicitadaPorProfesionalId, "El profesional que solicita", ct);
            await ValidarUnidadAsync(db, cmd.UnidadSolicitadaId, cmd.SucursalId, ct);

            // Dos solicitudes simultaneas del mismo paciente se hacen una detras de otra: la segunda ve la primera.
            await SolicitudesDb.BloquearPacienteAsync(db, cmd.PacienteId, tenantId, ct);
            var paciente = await db.Pacientes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == cmd.PacienteId, ct)
                ?? throw new InvalidOperationException("El paciente no existe.");
            if (!paciente.Activo) throw new InvalidOperationException("El paciente esta inactivo.");

            var existente = await db.Episodios.Where(e => e.PacienteId == cmd.PacienteId && e.SucursalId == cmd.SucursalId && e.Tipo == EpisodioTipo.Hospitalizacion
                && e.Activo && (e.Estado == EpisodioEstado.Planned || e.Estado == EpisodioEstado.Arrived || e.Estado == EpisodioEstado.Triaged
                    || e.Estado == EpisodioEstado.InProgress || e.Estado == EpisodioEstado.OnLeave)).FirstOrDefaultAsync(ct);
            if (existente is not null)
            {
                if (existente.Estado != EpisodioEstado.Planned) throw new InvalidOperationException($"El paciente ya esta hospitalizado ({existente.Numero}).");
                if (await db.SolicitudesIngreso.AnyAsync(s => s.EpisodioId == existente.Id, ct))
                    throw new InvalidOperationException($"Ya existe una solicitud de ingreso pendiente para el paciente ({existente.Numero}).");
                if (cmd.EpisodioOrigenId is Guid pedido && existente.EpisodioPadreId is Guid padre && padre != pedido)
                    throw new InvalidOperationException($"El episodio {existente.Numero} ya viene de otro episodio.");
            }
            var origenId = cmd.EpisodioOrigenId ?? existente?.EpisodioPadreId;
            await ValidarOrigenAsync(db, cmd, origenId, yaEnlazado: existente?.EpisodioPadreId is not null, permisos, tenantId, ct);

            Guid episodioId;
            if (existente is null)
            {
                var abierto = await episodios.AbrirAsync(db, new AbrirEpisodioCmd(cmd.PacienteId, EpisodioTipo.Hospitalizacion, cmd.SucursalId, EpisodioEstado.Planned,
                    Prioridad(cmd.Prioridad), motivo, TipoIngreso(cmd.Origen), origenId, null, false, null, null, null), ct);
                episodioId = abierto.Id;
            }
            else
            {
                episodioId = existente.Id;
                existente.EpisodioPadreId ??= origenId;
                existente.Prioridad = Prioridad(cmd.Prioridad);
                existente.MotivoConsulta ??= motivo;
            }
            // El episodio adoptado pudo llegar con la cama ya reservada por otra via.
            var reserva = existente is null ? null
                : await db.EpisodioUbicaciones.AsNoTracking().FirstOrDefaultAsync(u => u.EpisodioId == episodioId && u.Hasta == null && u.EsReserva, ct);

            var s = new SolicitudIngreso
            {
                TenantId = tenantId,
                EpisodioId = episodioId,
                PacienteId = cmd.PacienteId,
                SucursalId = cmd.SucursalId,
                Origen = cmd.Origen,
                EpisodioOrigenId = origenId,
                ReferenciaExterna = referencia,
                Prioridad = cmd.Prioridad,
                ServicioSolicitado = servicio,
                UnidadSolicitadaId = cmd.UnidadSolicitadaId,
                AislamientoRequerido = cmd.AislamientoRequerido,
                SexoPaciente = paciente.Sexo is { Length: > 20 } largo ? largo[..20] : paciente.Sexo,
                RequiereMonitoreo = cmd.RequiereMonitoreo,
                MotivoIngreso = motivo,
                DiagnosticoCodigo = dxCodigo,
                DiagnosticoNombre = dxNombre,
                SolicitadaPorProfesionalId = cmd.SolicitadaPorProfesionalId,
                SolicitadaEn = solicitadaEn,
                ProgramadaPara = cmd.ProgramadaPara?.ToUniversalTime(),
                Estado = reserva is null ? SolicitudEstado.Pendiente : SolicitudEstado.CamaAsignada,
                CamaAsignadaId = reserva?.LocationId,
                CamaAsignadaEn = reserva?.Desde,
                CamaAsignadaPorUsuarioId = reserva?.ResponsableUsuarioId,
                Nota = nota,
            };
            db.SolicitudesIngreso.Add(s);
            audit.Auditar(db, tenant, "hospitalizacion.solicitar", nameof(SolicitudIngreso), s.Id, null,
                new { s.EpisodioId, Origen = s.Origen.ToString(), s.EpisodioOrigenId, Prioridad = s.Prioridad.ToString(), s.ServicioSolicitado, s.UnidadSolicitadaId,
                    Aislamiento = s.AislamientoRequerido?.ToString(), s.RequiereMonitoreo, EpisodioAdoptado = existente is not null }, tenantId);
            if (origenId is Guid og)
                await alertas.CerrarPorEpisodioAsync(db, og, AlertaModulo.Urgencias, [UrgenciasAlertaTipos.IngresoDevuelto], "Se pidio cama de nuevo", ct);
            await EpisodiosDb.GuardarAsync(db, ct, "Ya existe una solicitud de ingreso pendiente para el paciente. Actualiza la pantalla.");
            return await DtoAsync(db, s, permisos, ct);
        }, ct);
    }

    private static async Task ValidarOrigenAsync(IApplicationDbContext db, CrearSolicitudCmd cmd, Guid? origenId, bool yaEnlazado, HospitalizacionPermisos permisos,
        Guid tenantId, CancellationToken ct)
    {
        EpisodioTipo? esperado = cmd.Origen switch
        {
            SolicitudOrigen.Urgencias => EpisodioTipo.Urgencias,
            SolicitudOrigen.Quirofano => EpisodioTipo.Quirofano,
            SolicitudOrigen.Uci => EpisodioTipo.Uci,
            _ => null,
        };
        if (origenId is not Guid id)
        {
            if (esperado is not null) throw new InvalidOperationException("Elige el episodio de origen del paciente.");
            return;
        }
        await SolicitudesDb.BloquearEpisodioAsync(db, id, tenantId, ct);
        var origen = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct) ?? throw new InvalidOperationException("El episodio de origen no existe.");
        if (esperado is null || origen.Tipo != esperado) throw new InvalidOperationException($"El episodio {origen.Numero} no corresponde al origen elegido.");
        if (origen.PacienteId != cmd.PacienteId) throw new InvalidOperationException("El episodio de origen es de otro paciente.");
        if (origen.SucursalId != cmd.SucursalId) throw new InvalidOperationException("El episodio de origen es de otra sede; registra la solicitud como referencia.");
        if (EpisodioTransicionValidator.EsTerminal(origen.Estado))
        {
            // Solo se acepta si el episodio de hospitalizacion ya habia nacido de el.
            if (!yaEnlazado) throw new InvalidOperationException($"El episodio {origen.Numero} ya esta cerrado.");
            return;
        }
        if (origen.Tipo != EpisodioTipo.Urgencias) return;
        HospitalizacionPermisos.Exigir(permisos.AtenderUrgencias, "Pedir cama para un paciente de urgencias", "urgencias.atender");
        if (origen.Estado != EpisodioEstado.InProgress)
            throw new InvalidOperationException("Para pedir cama, el medico debe haber iniciado la atencion en urgencias.");
    }

    public Task<SolicitudIngresoDto> CambiarPrioridadAsync(Guid solicitudId, SolicitudPrioridad prioridad, string nota, HospitalizacionPermisos permisos,
        CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.Solicitar, "Cambiar la prioridad", HospitalizacionPermisos.PermSolicitar);
        var motivo = Motivo(nota, "cambiar la prioridad");
        return EnTransaccion(async db =>
        {
            var s = await SolicitudesDb.BloquearAsync(db, solicitudId, EpisodiosDb.Tenant(tenant), ct);
            ExigirAbierta(s);
            if (SolicitudIngresoTransicionValidator.ValidarPrioridad(s.Origen, prioridad) is { } err) throw new InvalidOperationException(err);
            if (s.Prioridad == prioridad) throw new InvalidOperationException("La solicitud ya tiene esa prioridad.");
            var antes = s.Prioridad;
            s.Prioridad = prioridad;
            (await db.Episodios.FirstAsync(e => e.Id == s.EpisodioId, ct)).Prioridad = Prioridad(prioridad);
            audit.Auditar(db, tenant, "hospitalizacion.solicitud_prioridad", nameof(SolicitudIngreso), s.Id, new { Prioridad = antes.ToString() },
                new { Prioridad = prioridad.ToString() }, s.TenantId, motivo);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(db, s, permisos, ct);
        }, ct);
    }

    public Task<SolicitudIngresoDto> ActualizarRequisitosAsync(ActualizarRequisitosCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.Solicitar, "Cambiar los requisitos", HospitalizacionPermisos.PermSolicitar);
        var motivo = Motivo(cmd.Nota, "cambiar los requisitos");
        var servicio = Obligatorio(cmd.ServicioSolicitado, 200, "Indica el servicio que recibira al paciente.", "El servicio");
        return EnTransaccion(async db =>
        {
            var s = await SolicitudesDb.BloquearAsync(db, cmd.SolicitudId, EpisodiosDb.Tenant(tenant), ct);
            if (s.Estado != SolicitudEstado.Pendiente) throw new InvalidOperationException(MsgSoloPendiente);
            await ValidarUnidadAsync(db, cmd.UnidadSolicitadaId, s.SucursalId, ct);
            var antes = Requisitos(s);
            s.ServicioSolicitado = servicio;
            s.UnidadSolicitadaId = cmd.UnidadSolicitadaId;
            s.AislamientoRequerido = cmd.AislamientoRequerido;
            s.RequiereMonitoreo = cmd.RequiereMonitoreo;
            audit.Auditar(db, tenant, "hospitalizacion.solicitud_requisitos", nameof(SolicitudIngreso), s.Id, antes, Requisitos(s), s.TenantId, motivo);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(db, s, permisos, ct);
        }, ct);
    }

    private static object Requisitos(SolicitudIngreso s) =>
        new { s.ServicioSolicitado, s.UnidadSolicitadaId, Aislamiento = s.AislamientoRequerido?.ToString(), s.RequiereMonitoreo };

    // ---------- cerrar sin ingreso ----------

    public Task<SolicitudIngresoDto> CancelarAsync(Guid solicitudId, string motivo, HospitalizacionPermisos permisos, bool desdeUrgencias = false, CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.Solicitar, "Cancelar la solicitud", HospitalizacionPermisos.PermSolicitar);
        if (desdeUrgencias) HospitalizacionPermisos.Exigir(permisos.AtenderUrgencias, "Revertir la decision de hospitalizar", "urgencias.atender");
        return CerrarAsync(solicitudId, SolicitudEstado.Cancelada, Motivo(motivo, "cancelar la solicitud"), permisos, avisar: !desdeUrgencias, ct);
    }

    public Task<SolicitudIngresoDto> RechazarAsync(Guid solicitudId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.AsignarCama, "Rechazar la solicitud", HospitalizacionPermisos.PermAsignarCama);
        return CerrarAsync(solicitudId, SolicitudEstado.Rechazada, Motivo(motivo, "rechazar la solicitud"), permisos, avisar: true, ct);
    }

    private Task<SolicitudIngresoDto> CerrarAsync(Guid solicitudId, SolicitudEstado hacia, string motivo, HospitalizacionPermisos permisos, bool avisar, CancellationToken ct) =>
        EnTransaccion(async db =>
        {
            var s = await SolicitudesDb.BloquearAsync(db, solicitudId, EpisodiosDb.Tenant(tenant), ct);
            await cierre.CerrarAsync(db, s, hacia, motivo, ct);
            var origen = s.EpisodioOrigenId is Guid id ? await db.Episodios.AsNoTracking().FirstOrDefaultAsync(e => e.Id == id, ct) : null;
            if (avisar && origen is { Tipo: EpisodioTipo.Urgencias } && !EpisodioTransicionValidator.EsTerminal(origen.Estado))
                await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.IngresoDevuelto, AlertaSeveridad.Advertencia,
                    hacia == SolicitudEstado.Rechazada ? "Hospitalizacion rechazo la solicitud de cama" : "Se cancelo la solicitud de cama",
                    $"El paciente sigue en atencion en urgencias. Motivo: {motivo}", origen, s.Id, nameof(SolicitudIngreso)), ct);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(db, s, permisos, ct);
        }, ct);

    // ---------- lectura ----------

    public async Task<SolicitudIngresoDto?> GetAsync(Guid solicitudId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirLectura(permisos);
        using var db = dbFactory.Create();
        var s = await db.SolicitudesIngreso.AsNoTracking().FirstOrDefaultAsync(x => x.Id == solicitudId, ct);
        return s is null ? null : await DtoAsync(db, s, permisos, ct);
    }

    public async Task<SolicitudIngresoDto?> GetPorOrigenAsync(Guid episodioOrigenId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirLectura(permisos);
        using var db = dbFactory.Create();
        var s = await db.SolicitudesIngreso.AsNoTracking().Where(x => x.EpisodioOrigenId == episodioOrigenId)
            .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
        return s is null ? null : await DtoAsync(db, s, permisos, ct);
    }

    public async Task<IReadOnlyList<SolicitudIngresoDto>> ListarColaAsync(Guid sucursalId, Guid? unidadLocationId, bool incluirCerradasHoy,
        HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirLectura(permisos);
        var ahora = clock.GetUtcNow();
        using var db = dbFactory.Create();
        var lista = await Cola(db, sucursalId, unidadLocationId, incluirCerradasHoy ? HospitalizacionCamas.InicioDelDia(ahora) : null).ToListAsync(ct);
        var politica = await politicas.GetAsync(sucursalId, ct);
        return await SolicitudesLectura.DtosAsync(db, lista, permisos, politica.SolicitudSinCamaAlertaMin, ahora, ct);
    }

    /// <summary>
    /// Cola de la sede. Con unidad: las que la pidieron, las que aceptan cualquiera y las que ya tienen cama alli. Abiertas
    /// primero, por prioridad y despues por antiguedad.
    /// </summary>
    internal static IQueryable<SolicitudIngreso> Cola(IApplicationDbContext db, Guid sucursalId, Guid? unidadLocationId, DateTimeOffset? cerradasDesde) =>
        db.SolicitudesIngreso.AsNoTracking()
            .Where(s => s.SucursalId == sucursalId && (s.Estado == SolicitudEstado.Pendiente || s.Estado == SolicitudEstado.CamaAsignada
                || (cerradasDesde != null && s.CerradaEn >= cerradasDesde)))
            .Where(s => unidadLocationId == null
                || (s.CamaAsignadaId == null && (s.UnidadSolicitadaId == null || s.UnidadSolicitadaId == unidadLocationId))
                || db.Episodios.Any(e => e.Id == s.EpisodioId && e.UnidadActualId == unidadLocationId))
            .OrderBy(s => s.CerradaEn != null).ThenByDescending(s => s.Prioridad).ThenBy(s => s.SolicitadaEn);

    public async Task<IReadOnlyList<EpisodioDto>> ListarHuerfanosAsync(HuerfanosFiltro filtro, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        ExigirLectura(permisos);
        using var db = dbFactory.Create();
        var lista = await db.Episodios.AsNoTracking()
            .Where(e => e.Tipo == EpisodioTipo.Hospitalizacion && e.Estado == EpisodioEstado.Planned && e.Activo && e.SucursalId == filtro.SucursalId
                && (filtro.UnidadLocationId == null || e.UnidadActualId == null || e.UnidadActualId == filtro.UnidadLocationId)
                && (filtro.Desde == null || e.FechaInicio >= filtro.Desde) && !db.SolicitudesIngreso.Any(s => s.EpisodioId == e.Id))
            .OrderBy(e => e.FechaInicio).Take(Math.Clamp(filtro.Max, 1, 500)).ToListAsync(ct);
        var dtos = await EpisodiosDb.EpisodioDtosAsync(db, lista, ct);
        if (!permisos.VerMotivoReservado)   // IMP-159
        {
            var reservados = await UrgenciasEpisodioService.SensiblesAsync(db, lista.Select(e => e.EpisodioPadreId), ct);
            dtos = dtos.Select(d => d.EpisodioPadreId is Guid p && reservados.Contains(p) ? d with { MotivoConsulta = null } : d).ToList();
        }
        return permisos.VerNombre ? dtos
            : dtos.Select(d => d with { PacienteNombre = SolicitudesLectura.Iniciales(d.PacienteNombre), PacienteDocumento = "", MotivoConsulta = null }).ToList();
    }

    public async Task<IReadOnlyList<ProfesionalOpcionDto>> ListarProfesionalesAsync(Guid sucursalId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var deSede = await db.Profesionales.AsNoTracking().Where(p => db.ProfesionalAgencias.Any(a => a.ProfesionalId == p.Id
                && db.Sucursales.Any(s => s.Id == sucursalId && a.Agencia.Trim().ToUpper() == s.Nombre.Trim().ToUpper())))
            .OrderBy(p => p.NombreCompleto).Select(p => new ProfesionalOpcionDto(p.Id, p.NombreCompleto)).ToListAsync(ct);
        return deSede.Count > 0 ? deSede
            : await db.Profesionales.AsNoTracking().OrderBy(p => p.NombreCompleto)
                .Select(p => new ProfesionalOpcionDto(p.Id, p.NombreCompleto)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<LocationDto>> ListarUnidadesAsync(Guid sucursalId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return (await HospitalizacionCamas.UnidadesAsync(db, sucursalId, ct)).Select(EpisodiosDb.ToDto).ToList();
    }

    private async Task<SolicitudIngresoDto> DtoAsync(IApplicationDbContext db, SolicitudIngreso s, HospitalizacionPermisos permisos, CancellationToken ct)
    {
        var politica = await politicas.GetAsync(s.SucursalId, ct);
        return (await SolicitudesLectura.DtosAsync(db, [s], permisos, politica.SolicitudSinCamaAlertaMin, clock.GetUtcNow(), ct))[0];
    }

    // ---------- reglas comunes ----------

    private static void ExigirLectura(HospitalizacionPermisos permisos)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        // La ficha de urgencias tambien muestra en que va su solicitud.
        HospitalizacionPermisos.Exigir(permisos.Ver || permisos.Solicitar || permisos.VerUrgencias, "Consultar las solicitudes de ingreso", HospitalizacionPermisos.PermVer);
    }

    private static void ExigirAbierta(SolicitudIngreso s)
    {
        if (SolicitudIngresoTransicionValidator.EsTerminal(s.Estado))
            throw new InvalidOperationException($"La solicitud esta {SolicitudIngresoTransicionValidator.Nombre(s.Estado)} y no admite cambios.");
    }

    internal static async Task ValidarProfesionalAsync(IApplicationDbContext db, Guid id, string quien, CancellationToken ct)
    {
        if (id == Guid.Empty || !await db.Profesionales.AnyAsync(p => p.Id == id, ct))
            throw new InvalidOperationException($"{quien} no existe.");
    }

    private static async Task ValidarUnidadAsync(IApplicationDbContext db, Guid? unidadId, Guid sucursalId, CancellationToken ct)
    {
        if (unidadId is Guid id && !(await HospitalizacionCamas.UnidadesAsync(db, sucursalId, ct)).Any(u => u.Id == id))
            throw new InvalidOperationException("La unidad no es de hospitalizacion en esta sede o esta inactiva.");
    }

    internal static string Motivo(string? texto, string accion)
    {
        var t = texto?.Trim() ?? "";
        if (t.Length < MotivoMin) throw new InvalidOperationException($"Indica el motivo para {accion} (minimo {MotivoMin} caracteres).");
        return t.Length <= MotivoMax ? t : throw new InvalidOperationException($"El motivo admite maximo {MotivoMax} caracteres.");
    }

    internal static string? Opcional(string? texto, int max, string campo)
    {
        var t = string.IsNullOrWhiteSpace(texto) ? null : texto.Trim();
        return t is null || t.Length <= max ? t : throw new InvalidOperationException($"{campo} admite maximo {max} caracteres.");
    }

    internal static string Obligatorio(string? texto, int max, string mensaje, string campo) =>
        Opcional(texto, max, campo) ?? throw new InvalidOperationException(mensaje);

    private static EpisodioPrioridad Prioridad(SolicitudPrioridad p) => p switch
    {
        SolicitudPrioridad.Inmediata => EpisodioPrioridad.Emergencia,
        SolicitudPrioridad.Prioritaria => EpisodioPrioridad.Urgente,
        _ => EpisodioPrioridad.Electivo,
    };

    private static EpisodioTipoIngreso TipoIngreso(SolicitudOrigen o) => o switch
    {
        SolicitudOrigen.Urgencias => EpisodioTipoIngreso.Urgencias,
        SolicitudOrigen.Referencia => EpisodioTipoIngreso.Referido,
        SolicitudOrigen.Quirofano or SolicitudOrigen.Uci => EpisodioTipoIngreso.Traslado,
        _ => EpisodioTipoIngreso.Planeado,
    };
}
