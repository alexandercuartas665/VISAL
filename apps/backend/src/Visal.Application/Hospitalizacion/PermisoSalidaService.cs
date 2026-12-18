using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Permiso de salida con hora de regreso (Capa 9 doc 4 seccion 3, D32). La cama se conserva, salvo que la sede permita
/// liberarla. El "no retorno" llega con el egreso.
/// </summary>
public interface IPermisoSalidaService
{
    Task<PermisoSalidaDto> RegistrarSalidaAsync(RegistrarPermisoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<PermisoSalidaDto> RegistrarRetornoAsync(RegistrarRetornoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Solo antes de la hora de salida.</summary>
    Task<PermisoSalidaDto> CancelarAsync(Guid permisoId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<IReadOnlyList<PermisoSalidaDto>> ListarPorEpisodioAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Lo que la pantalla debe pedir para este paciente.</summary>
    Task<PermisoSalidaRequisitosDto> GetRequisitosAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>
    /// El paciente no regreso: el permiso pasa a NoRetorno y el episodio se cierra como fuga o abandono sin alta medica
    /// (excepcion explicita del egreso, doc 3 seccion 7). Exige hospitalizacion.egreso_no_retorno y el motivo; avisa hos.fuga.
    /// </summary>
    Task<EgresoHospitalarioDto> MarcarNoRetornoAsync(MarcarNoRetornoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
}

/// <param name="TipoEgreso">Fuga o Abandono.</param>
/// <param name="ProfesionalId">Medico que declara el no retorno.</param>
public sealed record MarcarNoRetornoCmd(Guid PermisoId, EpisodioTipoEgreso TipoEgreso, Guid ProfesionalId, string Motivo);

/// <param name="SalidaEn">null = ahora.</param>
/// <param name="AvalPsiquiatriaProfesionalId">Obligatorio con la marca de conducta suicida.</param>
public sealed record RegistrarPermisoCmd(Guid EpisodioId, DateTimeOffset? SalidaEn, DateTimeOffset RetornoEsperadoEn, string Motivo, Guid AutorizadoPorProfesionalId,
    string? AcompananteNombre, string? AcompananteDocumento, string? AcompananteParentesco, Guid? ConsentimientoDocumentoId, Guid? AvalPsiquiatriaProfesionalId = null,
    bool LiberarCama = false, string? Nota = null);

/// <param name="RetornoEn">null = ahora.</param>
/// <param name="CamaLocationId">Solo si el permiso libero la cama.</param>
public sealed record RegistrarRetornoCmd(Guid PermisoId, DateTimeOffset? RetornoEn = null, Guid? CamaLocationId = null, string? Nota = null, bool ForzarContingencia = false);

public sealed record PermisoSalidaDto(Guid Id, Guid EpisodioId, DateTimeOffset SalidaEn, DateTimeOffset RetornoEsperadoEn, DateTimeOffset? RetornoRealEn, string Motivo,
    string? AutorizadoPorNombre, string? AcompananteNombre, string? AcompananteDocumento, string? AcompananteParentesco, string? AvalPsiquiatriaPorNombre,
    bool TieneConsentimiento, PermisoSalidaEstado Estado, bool Vencido, bool CamaLiberada, string? Nota)
{
    public bool Abierto => Estado is PermisoSalidaEstado.Vigente or PermisoSalidaEstado.Vencido;
}

/// <param name="Bloqueo">Por que hoy no se puede autorizar; null = se puede.</param>
public sealed record PermisoSalidaRequisitosDto(string? Bloqueo, bool ExigeConsentimiento, bool ExigeAcompanante, bool ExigeAvalPsiquiatria, bool PuedeLiberarCama,
    int MaxHoras, IReadOnlyList<UrgenciasDocumentoFirmadoDto> Consentimientos);

public sealed class PermisoSalidaService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit, TimeProvider clock,
    IEpisodioService episodios, IEpisodioUbicacionService ubicaciones, ILocationService locations, IAlertaClinicaService alertas,
    IHospitalizacionPolicyService politicas, EgresoHospitalarioService egresos) : IPermisoSalidaService
{
    public const string MsgEvaluacionPendiente = "Falta la evaluacion de Psiquiatria; mientras este pendiente no se autoriza el permiso de salida.";
    public const int MinutosAntesDeSalir = 15;
    private const string MsgElegirCama = "La cama se libero durante el permiso: elige la cama a la que regresa.";

    public async Task<PermisoSalidaDto> RegistrarSalidaAsync(RegistrarPermisoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        Exigir(permisos, "Registrar un permiso de salida");
        var motivo = SolicitudIngresoService.Obligatorio(cmd.Motivo, 2000, "Escribe el motivo del permiso.", "El motivo");
        var nota = SolicitudIngresoService.Opcional(cmd.Nota, 2000, "La nota");
        var nombre = SolicitudIngresoService.Opcional(cmd.AcompananteNombre, 200, "El nombre del acompanante");
        var documento = SolicitudIngresoService.Opcional(cmd.AcompananteDocumento, 60, "El documento del acompanante");
        var parentesco = SolicitudIngresoService.Opcional(cmd.AcompananteParentesco, 60, "El parentesco");
        var acompanado = nombre is not null && documento is not null && parentesco is not null;
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (e, ingreso) = await EstanciaDb.BloquearAsync(db, cmd.EpisodioId, EpisodiosDb.Tenant(tenant), ct);
        if (e.Estado != EpisodioEstado.InProgress)
            throw new InvalidOperationException(e.Estado == EpisodioEstado.OnLeave ? "El paciente ya esta de permiso." : "Enfermeria todavia no ha recibido al paciente.");
        if (await EstanciaDb.TrasladoAbiertoAsync(db, e.Id, ct) is not null) throw new InvalidOperationException(HospitalizacionEstanciaService.MsgTrasladoAbierto);

        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var ahora = clock.GetUtcNow();
        var salida = cmd.SalidaEn?.ToUniversalTime() ?? ahora;
        var regreso = cmd.RetornoEsperadoEn.ToUniversalTime();
        if (salida < await EstanciaDb.IngresoEnAsync(db, e, ct)) throw new InvalidOperationException("La salida no puede ser anterior al ingreso.");
        // O6 (ola 4): el permiso pone al paciente de permiso de inmediato; se registra cuando va a salir, no antes.
        if (salida > ahora.AddMinutes(MinutosAntesDeSalir))
            throw new InvalidOperationException($"Registra el permiso cuando el paciente vaya a salir (maximo {MinutosAntesDeSalir} minutos antes).");
        if (regreso <= salida || regreso <= ahora) throw new InvalidOperationException("La hora de regreso debe ser posterior a la salida y a la hora actual.");
        if (regreso > salida.AddHours(politica.PermisoSalidaMaxHoras))
            throw new InvalidOperationException($"El permiso admite maximo {politica.PermisoSalidaMaxHoras} horas.");
        if (cmd.LiberarCama && !politica.PermisoSalidaLiberaCama) throw new InvalidOperationException("En esta sede la cama se conserva durante el permiso.");
        if (cmd.LiberarCama && salida > ahora) throw new InvalidOperationException("La cama se libera cuando el paciente sale, no antes.");
        await SolicitudIngresoService.ValidarProfesionalAsync(db, cmd.AutorizadoPorProfesionalId, "Quien autoriza", ct);
        if (cmd.AvalPsiquiatriaProfesionalId is Guid aval) await SolicitudIngresoService.ValidarProfesionalAsync(db, aval, "Quien da el aval de Psiquiatria", ct);

        var (suicida, pendiente) = await SaludMentalAsync(db, e, ct);
        var errores = PermisoSalidaValidator.Validar(new PermisoSalidaContexto(suicida, pendiente, acompanado, cmd.AvalPsiquiatriaProfesionalId is not null));
        if (errores.Count > 0) throw new InvalidOperationException(string.Join(" ", errores));
        if ((ingreso.RiesgoFuga || ingreso.RequiereAcompanantePermanente) && !acompanado)
            throw new InvalidOperationException("Este paciente sale acompanado: identifica al acompanante con nombre, documento y parentesco.");
        if (cmd.ConsentimientoDocumentoId is Guid doc) await UrgenciasEpisodioService.ValidarDocumentoFirmadoAsync(db, doc, e.PacienteId, "El permiso de salida", ct);
        else if (politica.PermisoSalidaExigeConsentimiento) throw new InvalidOperationException("Falta el consentimiento firmado del permiso de salida.");

        var permiso = new PermisoSalida
        {
            TenantId = e.TenantId,
            EpisodioId = e.Id,
            SalidaEn = salida,
            RetornoEsperadoEn = regreso,
            Motivo = motivo,
            AutorizadoPorProfesionalId = cmd.AutorizadoPorProfesionalId,
            RegistradoPorUsuarioId = tenant.UserId ?? Guid.Empty,
            AcompananteNombre = nombre,
            AcompananteDocumento = documento,
            AcompananteParentesco = parentesco,
            AvalPsiquiatriaPorProfesionalId = cmd.AvalPsiquiatriaProfesionalId,
            AvalPsiquiatriaEn = cmd.AvalPsiquiatriaProfesionalId is null ? null : ahora,
            ConsentimientoDocumentoId = cmd.ConsentimientoDocumentoId,
            CamaLiberada = cmd.LiberarCama,
            Nota = nota,
        };
        db.PermisosSalida.Add(permiso);
        if (cmd.LiberarCama)
        {
            await ubicaciones.LiberarAsync(db, new LiberarUbicacionCmd(e.Id, UbicacionMotivo.Egreso, "Permiso de salida", false), false, ct);
            await HospitalizacionCamas.LevantarVecinasAsync(db, locations, e.Id, "Permiso de salida", HospitalizacionCamas.OrigenPermiso, ct);
            await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Permiso de salida", ct, HospitalizacionAlertaTipos.ContingenciaActiva);
        }
        await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.OnLeave, "Permiso de salida"), ct);
        audit.Auditar(db, tenant, "hospitalizacion.permiso_salida", nameof(PermisoSalida), permiso.Id, null,
            new { permiso.EpisodioId, permiso.SalidaEn, permiso.RetornoEsperadoEn, permiso.CamaLiberada, Acompanado = acompanado,
                AvalPsiquiatria = permiso.AvalPsiquiatriaPorProfesionalId is not null }, e.TenantId);
        await EpisodiosDb.GuardarAsync(db, ct, "El paciente ya tiene un permiso abierto. Actualiza la pantalla.");
        var dto = (await DtosAsync(db, [permiso], ct))[0];
        await tx.CommitAsync(ct);
        return dto;
    }

    public async Task<EgresoHospitalarioDto> MarcarNoRetornoAsync(MarcarNoRetornoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.EgresoNoRetorno, "Cerrar por fuga o abandono", HospitalizacionPermisos.PermEgresoNoRetorno);
        if (!EgresoValidator.EsFugaOAbandono(cmd.TipoEgreso)) throw new InvalidOperationException("El no retorno se cierra como fuga o abandono.");
        var motivo = SolicitudIngresoService.Motivo(cmd.Motivo, "cerrar por fuga o abandono");
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var episodioId = await db.PermisosSalida.Where(p => p.Id == cmd.PermisoId).Select(p => (Guid?)p.EpisodioId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El permiso de salida no existe.");
        var (e, ingreso) = await EstanciaDb.BloquearAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        var permiso = await db.PermisosSalida.FirstAsync(p => p.Id == cmd.PermisoId, ct);
        var ahora = clock.GetUtcNow();
        if (!(permiso.Estado == PermisoSalidaEstado.Vencido || (permiso.Estado == PermisoSalidaEstado.Vigente && permiso.RetornoEsperadoEn < ahora)))
            throw new InvalidOperationException("El no retorno se registra cuando el permiso ya vencio sin que el paciente regresara.");
        var dto = await egresos.SalidaAsync(db, e, ingreso, new SalidaFisicaCmd(e.Id, Nota: motivo, TipoEgresoNoRetorno: cmd.TipoEgreso,
            ProfesionalNoRetornoId: cmd.ProfesionalId), permisos, permiso, ct);
        await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "No retorno registrado", ct, HospitalizacionAlertaTipos.PermisoSalidaVencido);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        await egresos.AvisarAsync(dto, e, ct);
        return dto;
    }

    private static void Exigir(HospitalizacionPermisos permisos, string accion)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.PermisoSalida, accion, HospitalizacionPermisos.PermPermisoSalida);
    }

    /// <summary>D32: la marca de conducta suicida y su evaluacion estan en el episodio de urgencias del que viene.</summary>
    internal static async Task<(bool Suicida, bool EvaluacionPendiente)> SaludMentalAsync(IApplicationDbContext db, Episodio e, CancellationToken ct)
    {
        if (e.EpisodioPadreId is not Guid padre || !await db.UrgenciasIngresos.AnyAsync(i => i.EpisodioId == padre && i.ConductaSuicida, ct)) return (false, false);
        var datos = await db.Episodios.AsNoTracking().Where(p => p.Id == padre).Select(p => p.DatosExtraJson).FirstAsync(ct);
        return (true, UrgenciasDatosExtra.Evaluacion(UrgenciasDatosExtra.Leer(datos)) is null);
    }

    private async Task<T> ConPermisoAsync<T>(Guid permisoId, Func<IApplicationDbContext, Episodio, HospitalizacionIngreso, PermisoSalida, Task<T>> accion, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var episodioId = await db.PermisosSalida.Where(p => p.Id == permisoId).Select(p => (Guid?)p.EpisodioId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El permiso de salida no existe.");
        var (e, ingreso) = await EstanciaDb.BloquearAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        var permiso = await db.PermisosSalida.FirstAsync(p => p.Id == permisoId, ct);
        if (permiso.Estado is not (PermisoSalidaEstado.Vigente or PermisoSalidaEstado.Vencido)) throw new InvalidOperationException("El permiso de salida ya se cerro.");
        var r = await accion(db, e, ingreso, permiso);
        await tx.CommitAsync(ct);
        return r;
    }

    public Task<PermisoSalidaDto> RegistrarRetornoAsync(RegistrarRetornoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        Exigir(permisos, "Registrar el regreso");
        var nota = SolicitudIngresoService.Opcional(cmd.Nota, 2000, "La nota");
        return ConPermisoAsync(cmd.PermisoId, async (db, e, ingreso, permiso) =>
        {
            var ahora = clock.GetUtcNow();
            if (permiso.SalidaEn > ahora) throw new InvalidOperationException("El paciente todavia no ha salido; si ya no va a salir, cancela el permiso.");
            var regreso = cmd.RetornoEn?.ToUniversalTime() ?? ahora;
            if (regreso > ahora.AddMinutes(1)) throw new InvalidOperationException("La hora de regreso no puede ser futura.");
            if (regreso < permiso.SalidaEn.AddMinutes(-1)) throw new InvalidOperationException("El regreso no puede ser anterior a la salida.");
            if (permiso.CamaLiberada && cmd.CamaLocationId is null) throw new InvalidOperationException(MsgElegirCama);
            var antes = permiso.Estado;
            await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, "Regreso del permiso de salida"), ct);
            if (permiso.CamaLiberada) await VolverACamaAsync(db, e, ingreso, cmd, ct);
            (permiso.Estado, permiso.RetornoRealEn) = (PermisoSalidaEstado.Retornado, regreso);
            if (nota is not null) permiso.Nota = SolicitudIngresoService.Opcional(permiso.Nota is null ? nota : $"{permiso.Nota}\nRegreso: {nota}", 2000, "La nota");
            await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "El paciente regreso", ct, HospitalizacionAlertaTipos.PermisoSalidaVencido);
            audit.Auditar(db, tenant, "hospitalizacion.permiso_retorno", nameof(PermisoSalida), permiso.Id, new { Estado = antes.ToString() },
                new { Estado = permiso.Estado.ToString(), permiso.RetornoRealEn, cmd.CamaLocationId }, e.TenantId);
            await EpisodiosDb.GuardarAsync(db, ct);
            return (await DtosAsync(db, [permiso], ct))[0];
        }, ct);
    }

    private async Task VolverACamaAsync(IApplicationDbContext db, Episodio e, HospitalizacionIngreso ingreso, RegistrarRetornoCmd cmd, CancellationToken ct)
    {
        var camaId = cmd.CamaLocationId!.Value;
        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var cama = await HospitalizacionCamas.ValidarDestinoAsync(db, NecesidadCama.De(e, ingreso), camaId, politica, politica.PermitirContingencia, null, ct);
        if (cama.Cama.EsContingencia && !cmd.ForzarContingencia) throw new InvalidOperationException(SolicitudIngresoService.MsgContingenciaSinConfirmar);
        await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(e.Id, camaId, UbicacionMotivo.Retorno, "Regreso del permiso de salida"), ct);
        if (ingreso.AislamientoRequerido is { } aislamiento)
            await HospitalizacionCamas.AislarAsync(db, locations, cama, e.Id, aislamiento, politica.AislamientoBloqueaHermanas, HospitalizacionCamas.OrigenPermiso, ct);
        if (cama.Cama.EsContingencia) await HospitalizacionAlertas.ContingenciaAsync(alertas, db, e.Id, e.PacienteId, cama.Unidad.Id, cama.Cama, ct);
    }

    public Task<PermisoSalidaDto> CancelarAsync(Guid permisoId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        Exigir(permisos, "Cancelar el permiso de salida");
        var texto = SolicitudIngresoService.Motivo(motivo, "cancelar el permiso de salida");
        return ConPermisoAsync(permisoId, async (db, e, _, permiso) =>
        {
            if (permiso.SalidaEn <= clock.GetUtcNow()) throw new InvalidOperationException("El paciente ya salio: registra su regreso.");
            permiso.Estado = PermisoSalidaEstado.Cancelado;
            await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, "Permiso de salida cancelado"), ct);
            audit.Auditar(db, tenant, "hospitalizacion.permiso_cancelar", nameof(PermisoSalida), permiso.Id, new { Estado = nameof(PermisoSalidaEstado.Vigente) },
                new { Estado = permiso.Estado.ToString() }, e.TenantId, texto);
            await db.SaveChangesAsync(ct);
            return (await DtosAsync(db, [permiso], ct))[0];
        }, ct);
    }

    public async Task<IReadOnlyList<PermisoSalidaDto>> ListarPorEpisodioAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EstanciaDb.LeerAsync(db, episodioId, permisos, ct);
        return await DtosAsync(db, await db.PermisosSalida.AsNoTracking().Where(p => p.EpisodioId == e.Id).OrderByDescending(p => p.SalidaEn).ToListAsync(ct), ct);
    }

    private async Task<List<PermisoSalidaDto>> DtosAsync(IApplicationDbContext db, List<PermisoSalida> lista, CancellationToken ct)
    {
        var ahora = clock.GetUtcNow();
        var ids = lista.Select(p => p.AutorizadoPorProfesionalId).Concat(lista.Select(p => p.AvalPsiquiatriaPorProfesionalId).OfType<Guid>()).Distinct().ToList();
        var nombres = await db.Profesionales.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        return lista.Select(p => new PermisoSalidaDto(p.Id, p.EpisodioId, p.SalidaEn, p.RetornoEsperadoEn, p.RetornoRealEn, p.Motivo,
            nombres.GetValueOrDefault(p.AutorizadoPorProfesionalId), p.AcompananteNombre, p.AcompananteDocumento, p.AcompananteParentesco,
            p.AvalPsiquiatriaPorProfesionalId is Guid a ? nombres.GetValueOrDefault(a) : null, p.ConsentimientoDocumentoId is not null, p.Estado,
            p.Estado == PermisoSalidaEstado.Vencido || (p.Estado == PermisoSalidaEstado.Vigente && p.RetornoEsperadoEn < ahora), p.CamaLiberada, p.Nota)).ToList();
    }

    public async Task<PermisoSalidaRequisitosDto> GetRequisitosAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        Exigir(permisos, "Registrar un permiso de salida");
        using var db = dbFactory.Create();
        var e = await EstanciaDb.LeerAsync(db, episodioId, permisos, ct);
        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var (suicida, pendiente) = await SaludMentalAsync(db, e, ct);
        var acompanante = await db.HospitalizacionIngresos.AsNoTracking().AnyAsync(i => i.EpisodioId == e.Id && (i.RiesgoFuga || i.RequiereAcompanantePermanente), ct);
        var consentimientos = await DocumentosFirmadosAsync(db, e, ct);
        return new PermisoSalidaRequisitosDto(suicida && pendiente ? MsgEvaluacionPendiente : null, politica.PermisoSalidaExigeConsentimiento, suicida || acompanante, suicida,
            politica.PermisoSalidaLiberaCama, politica.PermisoSalidaMaxHoras, consentimientos);
    }

    /// <summary>Consentimientos firmados (cerrados) del paciente, los de este episodio marcados; tambien los usa el egreso.</summary>
    internal static Task<List<UrgenciasDocumentoFirmadoDto>> DocumentosFirmadosAsync(IApplicationDbContext db, Episodio e, CancellationToken ct) =>
        (from d in db.HistoriaClinicaDocumentos.AsNoTracking()
         join h in db.HistoriasClinicas.AsNoTracking() on d.HistoriaClinicaId equals h.Id
         join f in db.FormDefinitions.AsNoTracking() on d.FormDefinitionId equals f.Id into fs
         from f in fs.DefaultIfEmpty()
         where h.PacienteId == e.PacienteId && d.Tipo == "CONSENTIMIENTO" && d.Estado == HistoriaClinicaEstado.Cerrada
         orderby d.FechaCierre descending
         select new UrgenciasDocumentoFirmadoDto(d.Id, d.Consecutivo, f == null ? "Consentimiento" : f.Nombre, d.FechaCierre, h.EpisodioId == e.Id))
        .Take(50).ToListAsync(ct);
}
