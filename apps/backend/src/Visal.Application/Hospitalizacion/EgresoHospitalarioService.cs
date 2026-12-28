using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tenancy;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <inheritdoc cref="IEgresoHospitalarioService"/>
public sealed class EgresoHospitalarioService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioService episodios,
    ILocationService locations,
    IAlertaClinicaService alertas,
    IHospitalizacionPolicyService politicas,
    IAutorizacionTokenService autorizaciones,
    IEnumerable<IHospitalizacionEgresoListener> listeners,
    IHospitalizacionAltaNotifier notificador,
    ILogger<EgresoHospitalarioService> log) : IEgresoHospitalarioService
{
    public const string MsgSinAlta = "El paciente no tiene alta medica registrada.";
    public const string MsgYaSalio = "El paciente ya salio: el egreso solo admite la epicrisis pendiente y el cierre administrativo.";
    public const string TipoEpicrisis = HospitalizacionFormatos.Epicrisis;
    private const int TextoMax = 2000;
    private const int MaxFilas = 30;

    /// <summary>Las que siguen abiertas despues de la salida: son de lo que queda pendiente del egreso.</summary>
    internal static readonly string[] PosterioresALaSalida =
        [HospitalizacionAlertaTipos.Fuga, HospitalizacionAlertaTipos.EpicrisisPendiente, HospitalizacionAlertaTipos.EgresoSinCierreAdministrativo];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---------- lectura ----------

    public async Task<EgresoVistaDto> GetAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EstanciaDb.LeerAsync(db, episodioId, permisos, ct);
        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var ingreso = await db.HospitalizacionIngresos.AsNoTracking().FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct);
        var egreso = await VigenteAsync(db, e.Id, tracking: false, ct);
        var dto = egreso is null ? null : await DtoAsync(db, egreso, ct);
        var faltantes = egreso is { SalidaFisicaEn: null, AltaMedicaEn: not null } && dto is not null
            ? await FaltantesAsync(db, e, egreso, dto, politica, ct) : (IReadOnlyList<string>)[];
        string? lista = null;
        if (egreso is null && ingreso is not null && await politicas.ResolverChecklistActivoAsync(e.SucursalId, ingreso.ServicioTratante, ct) is { } v)
            lista = $"{v.Nombre} (v{v.Version})";
        else if (dto?.ChecklistVersionNombre is { } congelada) lista = congelada;
        var (suicida, _) = await PermisoSalidaService.SaludMentalAsync(db, e, ct);
        var hijo = await HijoAbiertoAsync(db, e.Id, ct);
        return new EgresoVistaDto(e.Id, dto, faltantes, lista, Condiciones(politica.CondicionesEgresoJson), await EpicrisisAsync(db, e.Id, ct),
            await EpicrisisFormatoAsync(db, politica, ct), await PermisoSalidaService.DocumentosFirmadosAsync(db, e, ct), await EsMenorAsync(db, e, clock.GetUtcNow(), ct),
            suicida, await PermisoAbiertoAsync(db, e.Id, ct) is not null, hijo?.Numero, politica.ExigirEpicrisisParaSalida, politica.ExigirConciliacionParaSalida,
            politica.ExigirCierreHcParaSalida, politica.EgresoMenorExigeDocumento);
    }

    public async Task<IReadOnlyList<string>> ValidarSalidaAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EstanciaDb.LeerAsync(db, episodioId, permisos, ct);
        var egreso = await VigenteAsync(db, e.Id, tracking: false, ct);
        if (egreso is null || egreso.AltaMedicaEn is null) return [MsgSinAlta];
        if (egreso.SalidaFisicaEn is not null) return [];
        return await FaltantesAsync(db, e, egreso, await DtoAsync(db, egreso, ct), await politicas.GetAsync(e.SucursalId, ct), ct);
    }

    public async Task<IReadOnlyList<AltaPrevistaDto>> ListarAltasPrevistasAsync(Guid sucursalId, Guid? unidadLocationId, DateOnly dia,
        HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Ver, "Ver las altas previstas", HospitalizacionPermisos.PermVer);
        var desde = new DateTimeOffset(dia.ToDateTime(TimeOnly.MinValue), HospitalizacionHora.Bogota.GetUtcOffset(dia.ToDateTime(TimeOnly.MinValue))).ToUniversalTime();
        var hasta = desde.AddDays(1);
        using var db = dbFactory.Create();
        var conAlta = db.EgresosHospitalarios.AsNoTracking()
            .Where(x => !x.Anulado && x.SalidaFisicaEn == null && x.AltaMedicaEn >= desde && x.AltaMedicaEn < hasta).Select(x => x.EpisodioId);
        var previstas = db.HospitalizacionIngresos.AsNoTracking().Where(i => i.AltaPrevistaEn >= desde && i.AltaPrevistaEn < hasta).Select(i => i.EpisodioId);
        var lista = await db.Episodios.AsNoTracking()
            .Where(e => e.Tipo == EpisodioTipo.Hospitalizacion && e.SucursalId == sucursalId
                && (e.Estado == EpisodioEstado.Arrived || e.Estado == EpisodioEstado.InProgress || e.Estado == EpisodioEstado.OnLeave)
                && (unidadLocationId == null || e.UnidadActualId == unidadLocationId)
                && (conAlta.Contains(e.Id) || previstas.Contains(e.Id)))
            .ToListAsync(ct);
        if (lista.Count == 0) return [];
        var ahora = clock.GetUtcNow();
        var politica = await politicas.GetAsync(sucursalId, ct);
        var dtos = await HospitalizacionLectura.DtosAsync(db, lista, permisos, new Dictionary<Guid, HospitalizacionPolicyDto> { [sucursalId] = politica }, ahora, ct);
        var ids = lista.Select(e => e.Id).ToList();
        var egresos = await db.EgresosHospitalarios.AsNoTracking().Where(x => ids.Contains(x.EpisodioId) && !x.Anulado).ToDictionaryAsync(x => x.EpisodioId, ct);
        var r = new List<AltaPrevistaDto>();
        foreach (var d in dtos)
        {
            var eg = egresos.GetValueOrDefault(d.Episodio.Id);
            IReadOnlyList<string> faltantes = [];
            int hechos = 0, total = 0;
            if (eg is not null)
            {
                var items = EgresoChecklist.Evaluar(EgresoChecklist.Leer(eg.ChecklistJson), await HechosAsync(db, d.Episodio.Id, eg, ct));
                (hechos, total) = (items.Count(i => i.Cumplido), items.Count);
                faltantes = await FaltantesAsync(db, lista.First(e => e.Id == d.Episodio.Id), eg, await DtoAsync(db, eg, ct), politica, ct);
            }
            r.Add(new AltaPrevistaDto(d, d.Ingreso?.AltaPrevistaEn, eg?.AltaMedicaEn, hechos, total, faltantes));
        }
        return r.OrderBy(x => x.AltaMedicaEn ?? x.AltaPrevistaEn).ToList();
    }

    // ---------- alta medica ----------

    public const string MsgMotivoCorreccion = "Indica el motivo de la correccion del alta.";
    public const string MsgNotaSinRecibir = "Enfermeria no habia recibido al paciente: escribe en la nota de la salida lo ocurrido (minimo 5 caracteres).";

    /// <summary>Todo lo que registra el alta medica: la auditoria de una correccion guarda el estado anterior completo (O1).</summary>
    internal static object EstadoAlta(EgresoHospitalario g) => new
    {
        g.AltaMedicaEn, TipoEgreso = g.TipoEgreso.ToString(), g.MedicoAltaProfesionalId, g.DestinoEgreso, g.DiagnosticoEgresoCodigo, g.DiagnosticoEgresoNombre,
        g.CondicionEgreso, g.CausaMuerteCodigo, g.CausaMuerteNombre, g.MedicoCertificanteProfesionalId, g.CertificadoDefuncionNumero, g.RequiereMedicinaLegal,
        g.FallecidoEn, g.RegistroTardioMotivo, g.AltaVoluntariaDocumentoId, AltaVoluntariaFirmante = g.AltaVoluntariaFirmante?.ToString(),
        CapacidadDecidir = g.CapacidadDecidir?.ToString(), g.CapacidadValoradaPorProfesionalId, g.CapacidadValoradaEn, g.IncapacidadDocumentoId,
        g.RepresentantesEnDesacuerdo, g.PendientesJson,
    };

    public async Task<EgresoHospitalarioDto> RegistrarAltaMedicaAsync(AltaMedicaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.AltaMedica, "Registrar el alta medica", HospitalizacionPermisos.PermAltaMedica);
        var codigo = SolicitudIngresoService.Opcional(cmd.DiagnosticoEgresoCodigo, 40, "El codigo del diagnostico");
        var nombre = SolicitudIngresoService.Opcional(cmd.DiagnosticoEgresoNombre, 500, "El diagnostico");
        var destino = SolicitudIngresoService.Opcional(cmd.DestinoEgreso, 300, "El destino");
        var condicion = SolicitudIngresoService.Opcional(cmd.CondicionEgreso, 60, "La condicion de egreso");
        var causaCodigo = SolicitudIngresoService.Opcional(cmd.CausaMuerteCodigo, 40, "El codigo de la causa de muerte");
        var causaNombre = SolicitudIngresoService.Opcional(cmd.CausaMuerteNombre, 500, "La causa de muerte");
        var certificado = SolicitudIngresoService.Opcional(cmd.CertificadoDefuncionNumero, 60, "El numero del certificado");
        var motivo = SolicitudIngresoService.Opcional(cmd.Motivo, 1000, "El motivo");
        var pendientes = SolicitudIngresoService.Opcional(cmd.Pendientes, TextoMax, "Los pendientes");
        var fallecimiento = cmd.TipoEgreso == EpisodioTipoEgreso.Fallecimiento;
        var voluntaria = cmd.TipoEgreso == EpisodioTipoEgreso.AltaVoluntaria;

        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (e, ingreso) = await BloquearAsync(db, cmd.EpisodioId, ct);
        if (!(e.Estado == EpisodioEstado.InProgress || (e.Estado == EpisodioEstado.Arrived && fallecimiento)))
            throw new InvalidOperationException(e.Estado switch
            {
                EpisodioEstado.OnLeave => "El paciente esta de permiso: registra su regreso o el no retorno.",
                EpisodioEstado.Arrived => "Enfermeria todavia no ha recibido al paciente.",
                _ => "El episodio ya esta cerrado.",
            });
        var politica = await politicas.GetAsync(e.SucursalId, ct);
        if (condicion is not null && !Condiciones(politica.CondicionesEgresoJson).Contains(condicion, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("La condicion de egreso no esta en la lista de la sede.");
        var egreso = await VigenteAsync(db, e.Id, tracking: true, ct);
        if (egreso?.SalidaFisicaEn is not null) throw new InvalidOperationException(MsgYaSalio);

        await SolicitudIngresoService.ValidarProfesionalAsync(db, cmd.MedicoAltaProfesionalId, "El medico que da el alta", ct);
        if (fallecimiento && cmd.MedicoCertificanteProfesionalId is Guid cert)
            await SolicitudIngresoService.ValidarProfesionalAsync(db, cert, "El medico que certifica", ct);
        if (voluntaria && cmd.CapacidadValoradaPorProfesionalId is Guid cap)
            await SolicitudIngresoService.ValidarProfesionalAsync(db, cap, "El medico que valoro la capacidad", ct);
        if (voluntaria && cmd.AltaVoluntariaDocumentoId is Guid docAlta)
            await UrgenciasEpisodioService.ValidarDocumentoFirmadoAsync(db, docAlta, e.PacienteId, "El alta voluntaria", ct);
        if (voluntaria && cmd.IncapacidadDocumentoId is Guid docInc)
            await UrgenciasEpisodioService.ValidarDocumentoFirmadoAsync(db, docInc, e.PacienteId, "El soporte de la incapacidad", ct);

        var ahora = clock.GetUtcNow();
        var ingresoEn = await EstanciaDb.IngresoEnAsync(db, e, ct);
        // O1 (veredicto ola 6): corregir el alta exige motivo y, sin hora nueva, conserva la hora registrada.
        if (egreso is not null && motivo is null) throw new InvalidOperationException(MsgMotivoCorreccion);
        if (cmd.AltaMedicaEn is not null && motivo is null) throw new InvalidOperationException("Indica por que el alta se registra con otra hora.");
        var alta = egreso?.AltaMedicaEn is DateTimeOffset registrada && cmd.AltaMedicaEn is null ? registrada : EstanciaDb.Hora(cmd.AltaMedicaEn, ahora, ingresoEn, "el alta");
        DateTimeOffset? fallecido = fallecimiento ? EstanciaDb.Hora(cmd.FallecidoEn, ahora, ingresoEn, "la muerte") : null;
        var tardio = fallecido is DateTimeOffset f && HospitalizacionPlazos.FallecimientoEsTardio(f, ahora, politica.FallecimientoTardioHoras);
        var (suicida, _) = await PermisoSalidaService.SaludMentalAsync(db, e, ct);
        var ctx = new EgresoContexto(TipoEgreso: cmd.TipoEgreso, TieneDiagnosticoEgreso: codigo is not null && nombre is not null, TieneMedicoAlta: true,
            TieneDestino: destino is not null, TieneCausaMuerte: causaCodigo is not null && causaNombre is not null,
            TieneCertificante: cmd.MedicoCertificanteProfesionalId is not null, TieneAltaVoluntariaFirmada: cmd.AltaVoluntariaDocumentoId is not null,
            EsMenor: await EsMenorAsync(db, e, ahora, ct), Capacidad: cmd.Capacidad, TieneMedicoCapacidad: cmd.CapacidadValoradaPorProfesionalId is not null,
            Firmante: cmd.Firmante, TieneSoporteIncapacidad: cmd.IncapacidadDocumentoId is not null, EsSaludMental: suicida,
            FallecimientoTardio: tardio, TieneMotivoTardio: motivo is not null);
        var errores = EgresoValidator.ValidarAltaMedica(ctx);
        if (errores.Count > 0) throw new InvalidOperationException(string.Join(" ", errores));

        var nuevo = egreso is null;
        if (egreso is null)
        {
            egreso = new EgresoHospitalario { TenantId = e.TenantId, EpisodioId = e.Id };
            var version = await politicas.ResolverChecklistActivoAsync(e.SucursalId, ingreso.ServicioTratante, ct);
            egreso.ChecklistVersionId = version?.Id;
            egreso.ChecklistJson = EgresoChecklist.Escribir(EgresoChecklist.Congelar(ChecklistItems.Leer(version?.ItemsJson) ?? []));
            db.EgresosHospitalarios.Add(egreso);
        }
        var previo = nuevo ? null : EstadoAlta(egreso);
        var tardioPrevio = egreso.RegistroTardioMotivo;
        egreso.AltaMedicaEn = alta;
        egreso.MedicoAltaProfesionalId = cmd.MedicoAltaProfesionalId;
        egreso.TipoEgreso = cmd.TipoEgreso;
        egreso.DestinoEgreso = destino;
        egreso.DiagnosticoEgresoCodigo = codigo;
        egreso.DiagnosticoEgresoNombre = nombre;
        egreso.CondicionEgreso = condicion;
        egreso.CausaMuerteCodigo = fallecimiento ? causaCodigo : null;
        egreso.CausaMuerteNombre = fallecimiento ? causaNombre : null;
        egreso.MedicoCertificanteProfesionalId = fallecimiento ? cmd.MedicoCertificanteProfesionalId : null;
        egreso.CertificadoDefuncionNumero = fallecimiento ? certificado : null;
        egreso.RequiereMedicinaLegal = fallecimiento && cmd.RequiereMedicinaLegal;
        egreso.FallecidoEn = fallecido;
        // El motivo de una correccion va a la auditoria; el del registro tardio solo cambia si cambia la hora o la muerte es tardia.
        egreso.RegistroTardioMotivo = nuevo || cmd.AltaMedicaEn is not null || tardio ? motivo : tardioPrevio;
        egreso.AltaVoluntariaDocumentoId = voluntaria ? cmd.AltaVoluntariaDocumentoId : null;
        egreso.AltaVoluntariaFirmante = voluntaria ? cmd.Firmante : null;
        egreso.CapacidadDecidir = voluntaria ? cmd.Capacidad : null;
        egreso.CapacidadValoradaPorProfesionalId = voluntaria ? cmd.CapacidadValoradaPorProfesionalId : null;
        egreso.CapacidadValoradaEn = voluntaria && cmd.Capacidad is not null ? ahora : null;
        egreso.IncapacidadDocumentoId = voluntaria ? cmd.IncapacidadDocumentoId : null;
        egreso.RepresentantesEnDesacuerdo = voluntaria && cmd.RepresentantesEnDesacuerdo;
        egreso.PendientesJson = pendientes is null ? null : JsonSerializer.Serialize(new[] { pendientes });
        audit.Auditar(db, tenant, nuevo ? "hospitalizacion.alta_medica" : "hospitalizacion.alta_medica_corregir", nameof(EgresoHospitalario), egreso.Id, previo,
            new { egreso.EpisodioId, egreso.ChecklistVersionId, Alta = EstadoAlta(egreso) }, e.TenantId, motivo);
        await db.SaveChangesAsync(ct);
        var dto = await DtoAsync(db, egreso, ct);
        await tx.CommitAsync(ct);
        if (nuevo && !fallecimiento && politica.NotificarAltaWhatsApp)
            await notificador.NotificarAltaAsync(new HospitalizacionAltaNotificacion(e.TenantId, e.SucursalId, e.Id, alta), ct);
        return dto;
    }

    public async Task<EgresoHospitalarioDto> AnularAltaMedicaAsync(Guid episodioId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.AltaMedica, "Anular el alta medica", HospitalizacionPermisos.PermAltaMedica);
        var texto = SolicitudIngresoService.Motivo(motivo, "anular el alta medica");
        return await ConEgresoAsync(episodioId, async (db, e, egreso) =>
        {
            if (egreso.AltaMedicaEn is null) throw new InvalidOperationException(MsgSinAlta);
            if (egreso.SalidaFisicaEn is not null) throw new InvalidOperationException("El paciente ya salio: el alta no se anula; si regresa, se reabre el episodio.");
            (egreso.Anulado, egreso.AnuladoMotivo) = (true, SolicitudIngresoService.Opcional(texto, 1000, "El motivo"));
            await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Alta medica anulada", ct, HospitalizacionAlertaTipos.AltaSinSalida);
            audit.Auditar(db, tenant, "hospitalizacion.alta_medica_anular", nameof(EgresoHospitalario), egreso.Id, new { egreso.AltaMedicaEn },
                new { Anulado = true }, e.TenantId, texto);
        }, permitirSalida: false, ct);
    }

    // ---------- lista, epicrisis y documentos ----------

    public async Task<EgresoHospitalarioDto> ActualizarChecklistAsync(Guid episodioId, string clave, bool cumplido, string? nota, HospitalizacionPermisos permisos,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Egresar, "Marcar la lista de egreso", HospitalizacionPermisos.PermEgresar);
        var texto = SolicitudIngresoService.Opcional(nota, 500, "La nota");
        return await ConEgresoAsync(episodioId, async (db, e, egreso) =>
        {
            var items = EgresoChecklist.Leer(egreso.ChecklistJson);
            var i = items.FindIndex(x => string.Equals(x.Clave, clave?.Trim(), StringComparison.Ordinal));
            if (i < 0) throw new InvalidOperationException("Ese item no esta en la lista de egreso del paciente.");
            var item = items[i];
            if (!EgresoChecklist.SeMarcaAMano(item)) throw new InvalidOperationException($"\"{item.Etiqueta}\" se marca solo cuando se registra en el egreso.");
            switch (item.Automatico)
            {
                case "EducacionPacienteRegistrada": egreso.EducacionPacienteRegistrada = cumplido; break;
                case "DispositivosRetirados": egreso.DispositivosRetirados = cumplido; break;
            }
            var por = tenant.UserId is Guid u ? await TriajeService.NombreUsuarioAsync(db, u, ct) : null;
            items[i] = item with { Cumplido = cumplido, En = cumplido ? clock.GetUtcNow() : null, Por = cumplido ? por : null, Nota = texto };
            egreso.ChecklistJson = EgresoChecklist.Escribir(items);
            audit.Auditar(db, tenant, "hospitalizacion.egreso_checklist", nameof(EgresoHospitalario), egreso.Id, new { Clave = item.Clave, item.Cumplido },
                new { Clave = item.Clave, Cumplido = cumplido }, e.TenantId);
        }, permitirSalida: false, ct);
    }

    public async Task<EgresoHospitalarioDto> VincularEpicrisisAsync(Guid episodioId, Guid documentoId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.AltaMedica, "Vincular la epicrisis", HospitalizacionPermisos.PermAltaMedica);
        return await ConEgresoAsync(episodioId, async (db, e, egreso) =>
        {
            if (!(await EpicrisisAsync(db, e.Id, ct)).Any(x => x.DocumentoId == documentoId))
                throw new InvalidOperationException("La epicrisis debe ser una historia EPICRISIS cerrada de este episodio.");
            var antes = egreso.EpicrisisDocumentoId;
            egreso.EpicrisisDocumentoId = documentoId;
            if (egreso.SalidaFisicaEn is not null)
            {
                await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Epicrisis registrada", ct, HospitalizacionAlertaTipos.EpicrisisPendiente);
                egreso.PendientesJson = null;
            }
            audit.Auditar(db, tenant, "hospitalizacion.epicrisis_vincular", nameof(EgresoHospitalario), egreso.Id, new { EpicrisisDocumentoId = antes },
                new { EpicrisisDocumentoId = documentoId }, e.TenantId);
        }, permitirSalida: true, ct);
    }

    public async Task<EgresoHospitalarioDto> ConfirmarConciliacionAsync(Guid episodioId, bool confirmada, string? nota, HospitalizacionPermisos permisos,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Egresar, "Confirmar la conciliacion de medicamentos", HospitalizacionPermisos.PermEgresar);
        var texto = SolicitudIngresoService.Opcional(nota, TextoMax, "La nota de la conciliacion");
        return await ConEgresoAsync(episodioId, (db, e, egreso) =>
        {
            (egreso.ConciliacionMedicamentosConfirmada, egreso.ConciliacionMedicamentosNota) = (confirmada, texto);
            audit.Auditar(db, tenant, "hospitalizacion.egreso_conciliacion", nameof(EgresoHospitalario), egreso.Id, null,
                new { Confirmada = confirmada }, e.TenantId);
            return Task.CompletedTask;
        }, permitirSalida: false, ct);
    }

    public async Task<EgresoHospitalarioDto> RegistrarCitasControlAsync(Guid episodioId, IReadOnlyList<CitaControlDto> citas, HospitalizacionPermisos permisos,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(citas);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Egresar, "Registrar las citas de control", HospitalizacionPermisos.PermEgresar);
        if (citas.Count > MaxFilas) throw new InvalidOperationException($"Maximo {MaxFilas} citas de control.");
        var limpias = citas.Select(c => new CitaControlDto(
            SolicitudIngresoService.Obligatorio(c.Especialidad, 200, "Indica la especialidad de cada cita.", "La especialidad"),
            c.PlazoDias is int p && (p < 0 || p > 365) ? throw new InvalidOperationException("El plazo de la cita va de 0 a 365 dias.") : c.PlazoDias,
            c.Agendada, SolicitudIngresoService.Opcional(c.Nota, 500, "La nota de la cita"))).ToList();
        return await ConEgresoAsync(episodioId, (db, e, egreso) =>
        {
            // O7 (veredicto ola 6): la lista se reemplaza; la auditoria guarda la anterior y la nueva completas.
            var anterior = egreso.CitasControlJson;
            egreso.CitasControlJson = limpias.Count == 0 ? null : JsonSerializer.Serialize(limpias, Json);
            audit.Auditar(db, tenant, "hospitalizacion.egreso_citas", nameof(EgresoHospitalario), egreso.Id, new { Citas = anterior },
                new { Citas = egreso.CitasControlJson }, e.TenantId);
            return Task.CompletedTask;
        }, permitirSalida: false, ct);
    }

    public async Task<EgresoHospitalarioDto> RegistrarEntregaDocumentosAsync(Guid episodioId, IReadOnlyList<DocumentoEntregaCmd> documentos,
        HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(documentos);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Egresar, "Registrar la entrega de documentos", HospitalizacionPermisos.PermEgresar);
        if (documentos.Count == 0) throw new InvalidOperationException("Indica que documento se entrego.");
        var limpios = documentos.Select(d => (Documento: SolicitudIngresoService.Obligatorio(d.Documento, 200, "Indica que documento se entrego.", "El documento"),
            A: SolicitudIngresoService.Obligatorio(d.EntregadoA, 200, "Indica a quien se entrego.", "Quien recibe"),
            Parentesco: SolicitudIngresoService.Opcional(d.Parentesco, 60, "El parentesco"))).ToList();
        return await ConEgresoAsync(episodioId, async (db, e, egreso) =>
        {
            var lista = Documentos(egreso.DocumentosEntregadosJson).ToList();
            if (lista.Count + limpios.Count > MaxFilas) throw new InvalidOperationException($"Maximo {MaxFilas} documentos entregados.");
            var por = tenant.UserId is Guid u ? await TriajeService.NombreUsuarioAsync(db, u, ct) : null;
            var ahora = clock.GetUtcNow();
            lista.AddRange(limpios.Select(d => new DocumentoEntregadoDto(d.Documento, d.A, d.Parentesco, ahora, por)));
            egreso.DocumentosEntregadosJson = JsonSerializer.Serialize(lista, Json);
            audit.Auditar(db, tenant, "hospitalizacion.egreso_documentos", nameof(EgresoHospitalario), egreso.Id, null, new { Documentos = lista.Count }, e.TenantId);
        }, permitirSalida: false, ct);
    }

    // ---------- salida fisica ----------

    public async Task<EgresoHospitalarioDto> RegistrarSalidaFisicaAsync(SalidaFisicaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(permisos);
        var noRetorno = cmd.TipoEgresoNoRetorno is not null;
        if (noRetorno && !EgresoValidator.EsFugaOAbandono(cmd.TipoEgresoNoRetorno))
            throw new InvalidOperationException("Sin alta medica la salida solo se registra como fuga o abandono.");
        if (noRetorno) HospitalizacionPermisos.Exigir(permisos.EgresoNoRetorno, "Cerrar por fuga o abandono", HospitalizacionPermisos.PermEgresoNoRetorno);
        else HospitalizacionPermisos.Exigir(permisos.Egresar, "Registrar la salida fisica", HospitalizacionPermisos.PermEgresar);
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Antes del bloqueo, que rechaza el episodio cerrado: si ya salio, se dice eso.
        if ((await VigenteAsync(db, cmd.EpisodioId, tracking: false, ct))?.SalidaFisicaEn is not null) throw new InvalidOperationException(MsgYaSalio);
        var (e, ingreso) = await BloquearAsync(db, cmd.EpisodioId, ct);
        var r = await SalidaAsync(db, e, ingreso, cmd, permisos, null, ct);
        await tx.CommitAsync(ct);
        await AvisarAsync(r, e, ct);
        return r;
    }

    /// <summary>La usa tambien <see cref="PermisoSalidaService"/> para el no retorno, dentro de su transaccion.</summary>
    internal async Task<EgresoHospitalarioDto> SalidaAsync(IApplicationDbContext db, Episodio e, HospitalizacionIngreso ingreso, SalidaFisicaCmd cmd,
        HospitalizacionPermisos permisos, PermisoSalida? permisoNoRetorno, CancellationToken ct)
    {
        var noRetorno = cmd.TipoEgresoNoRetorno is not null;
        var nota = SolicitudIngresoService.Opcional(cmd.Nota, TextoMax, noRetorno ? "El motivo" : "La nota");
        var medio = SolicitudIngresoService.Opcional(cmd.MedioSalida, 100, "El medio de salida");
        var tardio = SolicitudIngresoService.Opcional(cmd.MotivoTardio, 1000, "El motivo del registro tardio");
        var saltoMotivo = SolicitudIngresoService.Opcional(cmd.SaltoLimpiezaMotivo, 1000, "El motivo para no limpiar");
        var acudiente = (Nombre: SolicitudIngresoService.Opcional(cmd.AcudienteNombre, 200, "El nombre del acudiente"),
            Documento: SolicitudIngresoService.Opcional(cmd.AcudienteDocumento, 60, "El documento del acudiente"),
            Parentesco: SolicitudIngresoService.Opcional(cmd.AcudienteParentesco, 60, "El parentesco del acudiente"));
        var codigoMenor = string.IsNullOrWhiteSpace(cmd.CodigoAutorizacionMenor) ? null : cmd.CodigoAutorizacionMenor.Trim();
        if (cmd.SaltarLimpieza && !permisos.SaltarLimpieza)
            throw new InvalidOperationException("Dejar la cama disponible sin limpieza requiere el permiso ubicaciones.saltar_limpieza.");
        if (cmd.SaltarLimpieza && saltoMotivo is null) throw new InvalidOperationException("Indica por que la cama queda disponible sin limpieza.");
        if (cmd.SalidaEn is not null && tardio is null) throw new InvalidOperationException("Indica por que la salida se registra con otra hora.");
        var egreso = await VigenteAsync(db, e.Id, tracking: true, ct);
        if (egreso?.SalidaFisicaEn is not null) throw new InvalidOperationException(MsgYaSalio);
        if (e.Estado is not (EpisodioEstado.Arrived or EpisodioEstado.InProgress or EpisodioEstado.OnLeave))
            throw new InvalidOperationException("El episodio ya esta cerrado.");
        if (!noRetorno && e.Estado == EpisodioEstado.OnLeave)
            throw new InvalidOperationException("El paciente esta de permiso: registra su regreso o el no retorno.");
        if (await EstanciaDb.TrasladoAbiertoAsync(db, e.Id, ct) is not null) throw new InvalidOperationException(HospitalizacionEstanciaService.MsgTrasladoAbierto);

        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var ahora = clock.GetUtcNow();
        var salida = EstanciaDb.Hora(cmd.SalidaEn, ahora, await EstanciaDb.IngresoEnAsync(db, e, ct), "la salida");
        if (noRetorno)
        {
            if (egreso?.AltaMedicaEn is not null)
                throw new InvalidOperationException("El paciente tiene alta medica: anulala si se fue sin ella, o registra su salida.");
            if (cmd.ProfesionalNoRetornoId is not Guid medico) throw new InvalidOperationException("Indica el medico que declara el no retorno.");
            await SolicitudIngresoService.ValidarProfesionalAsync(db, medico, "El medico que declara el no retorno", ct);
        }
        else if (egreso?.AltaMedicaEn is null) throw new InvalidOperationException(MsgSinAlta);
        if (egreso?.AltaMedicaEn is DateTimeOffset altaEn && salida < altaEn.AddMinutes(-1))
            throw new InvalidOperationException("La salida no puede ser anterior al alta medica.");

        var esMenor = await EsMenorAsync(db, e, ahora, ct);
        var conAcudiente = acudiente.Nombre is not null && acudiente.Documento is not null && acudiente.Parentesco is not null;
        var tipo = noRetorno ? cmd.TipoEgresoNoRetorno!.Value : egreso!.TipoEgreso;
        EgresoContexto ctx;
        IReadOnlyList<string> faltantesLista = [];
        if (noRetorno)
        {
            ctx = new EgresoContexto(TipoEgreso: tipo, EsNoRetorno: true, TienePermisoNoRetorno: permisos.EgresoNoRetorno, TieneMotivoNoRetorno: nota is not null,
                TieneHijosAbiertos: await HijoAbiertoAsync(db, e.Id, ct) is not null);
        }
        else
        {
            var dtoPrevio = await DtoAsync(db, egreso!, ct);
            ctx = (await ContextoAsync(db, e, egreso!, dtoPrevio, ct)) with
            {
                EsMenor = esMenor, TieneAcudiente = conAcudiente, TieneAutorizacionMenor = codigoMenor is not null,
                TieneDocumentoMenor = cmd.AutorizacionMenorDocumentoId is not null,
            };
            faltantesLista = dtoPrevio.Checklist.Where(i => i.Obligatorio && !i.Cumplido).Select(i => i.Etiqueta).ToList();
        }
        var errores = Detallar(EgresoValidator.ValidarSalidaFisica(ctx, EgresoExigencias.Desde(Entidad(politica))), faltantesLista);
        if (errores.Count > 0) throw new InvalidOperationException(string.Join(" ", errores));
        // O4 (veredicto ola 6): cerrar antes de que enfermeria reciba al paciente (fallecimiento en Arrived) exige la nota de la salida; se dice aqui y no en el cierre del episodio.
        if (e.Estado == EpisodioEstado.Arrived && (nota ?? tardio) is not { Length: >= 5 })
            throw new InvalidOperationException(MsgNotaSinRecibir);

        if (egreso is null)
        {
            egreso = new EgresoHospitalario { TenantId = e.TenantId, EpisodioId = e.Id, TipoEgreso = tipo, MedicoAltaProfesionalId = cmd.ProfesionalNoRetornoId };
            db.EgresosHospitalarios.Add(egreso);
        }
        if (!noRetorno && esMenor && tipo != EpisodioTipoEgreso.Fallecimiento && !conAcudiente)
        {
            if (cmd.AutorizacionMenorDocumentoId is Guid docMenor)
            {
                await UrgenciasEpisodioService.ValidarDocumentoFirmadoAsync(db, docMenor, e.PacienteId, "La autorizacion de salida del menor", ct);
                egreso.AutorizacionMenorDocumentoId = docMenor;
            }
            var uso = await autorizaciones.ConsumirParaOperacionAsync(db, codigoMenor!, Tenancy.AutorizacionOperaciones.HospitalizacionEgresoMenor, egreso.Id,
                "Egreso de un menor sin acudiente", tenant.UserId ?? Guid.Empty, null, ct);
            if (!uso.Ok) throw new InvalidOperationException(uso.Mensaje ?? "El codigo de autorizacion no es valido.");
            egreso.AutorizacionMenorId = uso.TokenId;
        }
        if (permisoNoRetorno is not null) permisoNoRetorno.Estado = PermisoSalidaEstado.NoRetorno;

        await episodios.CerrarAsync(db, new CerrarEpisodioCmd(e.Id, tipo, egreso.DestinoEgreso, salida, nota ?? tardio, cmd.SaltarLimpieza,
            UbicacionHastaCierre: cmd.SalidaEn is not null), permisos.SaltarLimpieza, ct);
        await HospitalizacionCamas.LevantarVecinasAsync(db, locations, e.Id, "Salida del paciente", HospitalizacionCamas.OrigenEgreso, ct);
        egreso.SalidaFisicaEn = salida;
        egreso.SalidaRegistradaEn = cmd.SalidaEn is null ? null : ahora;
        if (tardio is not null) egreso.RegistroTardioMotivo = tardio;
        egreso.SalidaRegistradaPorUsuarioId = tenant.UserId;
        egreso.MedioSalida = medio;
        egreso.SalidaNota = nota;
        (egreso.SaltoLimpieza, egreso.SaltoLimpiezaMotivo) = (cmd.SaltarLimpieza, cmd.SaltarLimpieza ? saltoMotivo : null);
        if (conAcudiente) (egreso.AcudienteNombre, egreso.AcudienteDocumento, egreso.AcudienteParentesco) = acudiente;
        egreso.ChecklistCompleto = !noRetorno;
        if (egreso.EpicrisisDocumentoId is null) egreso.PendientesJson = JsonSerializer.Serialize(new[] { "Epicrisis" });

        var abiertas = await db.AlertasClinicas.AsNoTracking()
            .Where(a => a.EpisodioId == e.Id && a.Modulo == AlertaModulo.Hospitalizacion && a.Estado != AlertaEstado.Cerrada)
            .Select(a => a.Tipo).Distinct().ToListAsync(ct);
        var cerrar = abiertas.Except(PosterioresALaSalida).ToList();
        if (cerrar.Count > 0) await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Salida del paciente", ct, [.. cerrar]);
        if (noRetorno)
        {
            var fuga = tipo == EpisodioTipoEgreso.Fuga;
            await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.Fuga,
                ingreso.RiesgoFuga ? AlertaSeveridad.Critica : AlertaSeveridad.Advertencia, fuga ? "Fuga del paciente" : "Abandono del paciente",
                $"Episodio {e.Numero}: cerrado por {(fuga ? "fuga" : "abandono")}; el motivo esta en el egreso.", e, egreso.Id, nameof(EgresoHospitalario)), ct);
        }
        audit.Auditar(db, tenant, noRetorno ? "hospitalizacion.no_retorno" : "hospitalizacion.salida_fisica", nameof(EgresoHospitalario), egreso.Id, null,
            new { egreso.EpisodioId, egreso.SalidaFisicaEn, TipoEgreso = tipo.ToString(), egreso.SalidaRegistradaEn, egreso.SaltoLimpieza,
                Acudiente = conAcudiente, AutorizacionMenor = egreso.AutorizacionMenorId is not null,
                egreso.AutorizacionMenorDocumentoId, PermisoId = permisoNoRetorno?.Id },
            e.TenantId, noRetorno ? null : tardio);
        if (cmd.SaltarLimpieza)
            audit.Auditar(db, tenant, "hospitalizacion.saltar_limpieza", nameof(EgresoHospitalario), egreso.Id, null, new { egreso.EpisodioId }, e.TenantId, saltoMotivo);
        await EpisodiosDb.GuardarAsync(db, ct, "Otro usuario acaba de cambiar el egreso. Actualiza la pantalla.");
        await TareaLimpiezaService.SincronizarAsync(db, tenant, e.SucursalId, ahora, ct);
        await db.SaveChangesAsync(ct);
        return await DtoAsync(db, egreso, ct);
    }

    /// <summary>Despues del commit: los ganchos de salida. Uno que falla se loguea y no deshace nada.</summary>
    internal async Task AvisarAsync(EgresoHospitalarioDto egreso, Episodio e, CancellationToken ct)
    {
        foreach (var l in listeners)
        {
            try { await l.OnSalidaFisicaAsync(egreso, e.Id, e.SucursalId, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Un gancho de salida ({Gancho}) fallo para el episodio {EpisodioId}: {Error}", l.GetType().Name, e.Id, ex.GetType().Name);
            }
        }
    }

    // ---------- cierre administrativo ----------

    public async Task<EgresoHospitalarioDto> CierreAdministrativoAsync(Guid episodioId, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.CierreAdministrativo, "Hacer el cierre administrativo", HospitalizacionPermisos.PermCierreAdministrativo);
        var texto = SolicitudIngresoService.Opcional(nota, TextoMax, "La nota");
        return await ConEgresoAsync(episodioId, async (db, e, egreso) =>
        {
            if (egreso.SalidaFisicaEn is null) throw new InvalidOperationException("Primero se registra la salida fisica del paciente.");
            if (egreso.CierreAdministrativoEn is not null) throw new InvalidOperationException("El egreso ya tiene cierre administrativo.");
            (egreso.CierreAdministrativoEn, egreso.CierreAdministrativoPorUsuarioId, egreso.CierreAdministrativoNota) = (clock.GetUtcNow(), tenant.UserId, texto);
            await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Cierre administrativo", ct, HospitalizacionAlertaTipos.EgresoSinCierreAdministrativo);
            audit.Auditar(db, tenant, "hospitalizacion.cierre_administrativo", nameof(EgresoHospitalario), egreso.Id, null,
                new { egreso.EpisodioId, egreso.CierreAdministrativoEn }, e.TenantId);
        }, permitirSalida: true, ct);
    }

    // ---------- piezas ----------

    private async Task<EgresoHospitalarioDto> ConEgresoAsync(Guid episodioId, Func<IApplicationDbContext, Episodio, EgresoHospitalario, Task> accion,
        bool permitirSalida, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await SolicitudesDb.BloquearEpisodioAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Hospitalizacion, ct)
            ?? throw new InvalidOperationException(HospitalizacionService.MsgNoExiste);
        var egreso = await VigenteAsync(db, e.Id, tracking: true, ct) ?? throw new InvalidOperationException(MsgSinAlta);
        if (!permitirSalida && egreso.SalidaFisicaEn is not null) throw new InvalidOperationException(MsgYaSalio);
        await accion(db, e, egreso);
        egreso.ChecklistCompleto = egreso.SalidaFisicaEn is not null
            || EgresoChecklist.Faltantes(EgresoChecklist.Evaluar(EgresoChecklist.Leer(egreso.ChecklistJson), await HechosAsync(db, e.Id, egreso, ct))).Count == 0;
        await EpisodiosDb.GuardarAsync(db, ct, "Otro usuario acaba de cambiar el egreso. Actualiza la pantalla.");
        var dto = await DtoAsync(db, egreso, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    private async Task<(Episodio, HospitalizacionIngreso)> BloquearAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        await EstanciaDb.BloquearAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);

    internal static Task<EgresoHospitalario?> VigenteAsync(IApplicationDbContext db, Guid episodioId, bool tracking, CancellationToken ct) =>
        (tracking ? db.EgresosHospitalarios : db.EgresosHospitalarios.AsNoTracking()).FirstOrDefaultAsync(x => x.EpisodioId == episodioId && !x.Anulado, ct);

    internal static Task<Episodio?> HijoAbiertoAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        db.Episodios.AsNoTracking().FirstOrDefaultAsync(h => h.EpisodioPadreId == episodioId
            && (h.Tipo == EpisodioTipo.Uci || h.Tipo == EpisodioTipo.Quirofano)
            && h.Estado != EpisodioEstado.Finished && h.Estado != EpisodioEstado.Cancelled && h.Estado != EpisodioEstado.EnteredInError, ct);

    private static Task<PermisoSalida?> PermisoAbiertoAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        db.PermisosSalida.AsNoTracking().FirstOrDefaultAsync(p => p.EpisodioId == episodioId
            && (p.Estado == PermisoSalidaEstado.Vigente || p.Estado == PermisoSalidaEstado.Vencido), ct);

    private static async Task<bool> EsMenorAsync(IApplicationDbContext db, Episodio e, DateTimeOffset ahora, CancellationToken ct)
    {
        var nacimiento = await db.Pacientes.AsNoTracking().Where(p => p.Id == e.PacienteId).Select(p => p.FechaNacimiento).FirstOrDefaultAsync(ct);
        return UrgenciasEpisodioService.Edad(nacimiento, ahora) is int edad && edad < 18;
    }

    /// <summary>Historia de ingreso = la primera historia del episodio.</summary>
    private static async Task<EgresoHechos> HechosAsync(IApplicationDbContext db, Guid episodioId, EgresoHospitalario egreso, CancellationToken ct)
    {
        var hc = await db.HistoriasClinicas.AsNoTracking().Where(h => h.EpisodioId == episodioId).OrderBy(h => h.FechaApertura)
            .Select(h => (HistoriaClinicaEstado?)h.Estado).FirstOrDefaultAsync(ct);
        return new EgresoHechos(egreso.EpicrisisDocumentoId is not null, hc == HistoriaClinicaEstado.Cerrada, egreso.ConciliacionMedicamentosConfirmada,
            Citas(egreso.CitasControlJson).Count > 0, egreso.EducacionPacienteRegistrada, egreso.DispositivosRetirados,
            Documentos(egreso.DocumentosEntregadosJson).Count > 0);
    }

    private async Task<EgresoContexto> ContextoAsync(IApplicationDbContext db, Episodio e, EgresoHospitalario egreso, EgresoHospitalarioDto dto, CancellationToken ct)
    {
        var (suicida, _) = await PermisoSalidaService.SaludMentalAsync(db, e, ct);
        var hechos = await HechosAsync(db, e.Id, egreso, ct);
        return new EgresoContexto(TipoEgreso: egreso.TipoEgreso, AltaMedicaRegistrada: egreso.AltaMedicaEn is not null,
            TieneDiagnosticoEgreso: egreso.DiagnosticoEgresoCodigo is not null, TieneMedicoAlta: egreso.MedicoAltaProfesionalId is not null,
            EpicrisisCerrada: hechos.Epicrisis, HcIngresoCerrada: hechos.HcCerrada, ConciliacionConfirmada: hechos.Conciliacion,
            ChecklistObligatorioCompleto: dto.Checklist.All(i => !i.Obligatorio || i.Cumplido),
            TieneHijosAbiertos: await HijoAbiertoAsync(db, e.Id, ct) is not null,
            TienePermisoSalidaVigente: await PermisoAbiertoAsync(db, e.Id, ct) is not null,
            TieneDestino: egreso.DestinoEgreso is not null, TieneCausaMuerte: egreso.CausaMuerteCodigo is not null,
            TieneCertificante: egreso.MedicoCertificanteProfesionalId is not null, TieneAltaVoluntariaFirmada: egreso.AltaVoluntariaDocumentoId is not null,
            EsMenor: false, Capacidad: egreso.CapacidadDecidir, TieneMedicoCapacidad: egreso.CapacidadValoradaPorProfesionalId is not null,
            Firmante: egreso.AltaVoluntariaFirmante, TieneSoporteIncapacidad: egreso.IncapacidadDocumentoId is not null, EsSaludMental: suicida,
            FallecimientoTardio: false, TieneMotivoTardio: true);
    }

    /// <summary>Faltantes de la salida para la pantalla (sin el menor: su acudiente se pide al registrar la salida).</summary>
    private async Task<IReadOnlyList<string>> FaltantesAsync(IApplicationDbContext db, Episodio e, EgresoHospitalario egreso, EgresoHospitalarioDto dto,
        HospitalizacionPolicyDto politica, CancellationToken ct)
    {
        var ctx = await ContextoAsync(db, e, egreso, dto, ct);
        return Detallar(EgresoValidator.ValidarSalidaFisica(ctx, EgresoExigencias.Desde(Entidad(politica))),
            dto.Checklist.Where(i => i.Obligatorio && !i.Cumplido).Select(i => i.Etiqueta).ToList());
    }

    /// <summary>Cambia el aviso generico de la lista por los items que faltan.</summary>
    private static IReadOnlyList<string> Detallar(IReadOnlyList<string> errores, IReadOnlyList<string> faltantes) =>
        errores.Select(m => m == EgresoValidator.MsgChecklist && faltantes.Count > 0
            ? $"Faltan items obligatorios de la lista de egreso: {string.Join(", ", faltantes)}." : m).ToList();

    private static HospitalizacionPolicy Entidad(HospitalizacionPolicyDto p) => new()
    {
        ExigirEpicrisisParaSalida = p.ExigirEpicrisisParaSalida,
        ExigirCierreHcParaSalida = p.ExigirCierreHcParaSalida,
        ExigirConciliacionParaSalida = p.ExigirConciliacionParaSalida,
        EgresoMenorExigeDocumento = p.EgresoMenorExigeDocumento,
    };

    internal static IReadOnlyList<string> Condiciones(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<string>>(json)?.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim()).ToList() ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<CitaControlDto> Citas(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<CitaControlDto>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    private static List<DocumentoEntregadoDto> Documentos(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<List<DocumentoEntregadoDto>>(json, Json) ?? []; }
        catch (JsonException) { return []; }
    }

    /// <summary>Historias con formato EPICRISIS y documentos EPICRISIS, cerrados, del episodio.</summary>
    private static async Task<IReadOnlyList<EpicrisisCandidataDto>> EpicrisisAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct)
    {
        var historias = await (from h in db.HistoriasClinicas.AsNoTracking()
                               join f in db.FormDefinitions.AsNoTracking() on h.FormDefinitionId equals f.Id
                               where h.EpisodioId == episodioId && h.Estado == HistoriaClinicaEstado.Cerrada && f.Tipo != null && f.Tipo.Trim().ToUpper() == TipoEpicrisis
                               select new { h.Id, h.Consecutivo, h.FechaCierre, h.ProfesionalId }).ToListAsync(ct);
        var documentos = await (from d in db.HistoriaClinicaDocumentos.AsNoTracking()
                                join h in db.HistoriasClinicas.AsNoTracking() on d.HistoriaClinicaId equals h.Id
                                where h.EpisodioId == episodioId && d.Estado == HistoriaClinicaEstado.Cerrada && d.Tipo.Trim().ToUpper() == TipoEpicrisis
                                select new { d.Id, d.Consecutivo, d.FechaCierre, h.ProfesionalId }).ToListAsync(ct);
        var todos = historias.Concat(documentos).ToList();
        var ids = todos.Select(x => x.ProfesionalId).OfType<Guid>().Distinct().ToList();
        var nombres = await db.Profesionales.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        return todos.OrderByDescending(x => x.FechaCierre)
            .Select(x => new EpicrisisCandidataDto(x.Id, x.Consecutivo, x.FechaCierre, x.ProfesionalId is Guid p ? nombres.GetValueOrDefault(p) : null)).ToList();
    }

    /// <summary>El formato EPICRISIS aprobado por la sede; si no hay, el primero activo con ese tipo.</summary>
    private static async Task<string?> EpicrisisFormatoAsync(IApplicationDbContext db, HospitalizacionPolicyDto politica, CancellationToken ct)
    {
        if (HospitalizacionFormatos.Leer(politica.FormatosAprobadosJson).GetValueOrDefault(TipoEpicrisis) is { } aprobado)
            return aprobado.Codigo;
        return await db.FormDefinitions.AsNoTracking().Where(f => f.Activo && f.Tipo != null && f.Tipo.Trim().ToUpper() == TipoEpicrisis)
            .OrderBy(f => f.Codigo).Select(f => f.Codigo).FirstOrDefaultAsync(ct);
    }

    internal static async Task<EgresoHospitalarioDto> DtoAsync(IApplicationDbContext db, EgresoHospitalario x, CancellationToken ct)
    {
        var ids = new[] { x.MedicoAltaProfesionalId, x.MedicoCertificanteProfesionalId }.OfType<Guid>().ToList();
        var nombres = await db.Profesionales.AsNoTracking().Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        var version = x.ChecklistVersionId is Guid v
            ? await db.EgresoChecklistVersiones.AsNoTracking().Where(c => c.Id == v).Select(c => c.Nombre + " (v" + c.Version + ")").FirstOrDefaultAsync(ct)
            : null;
        var items = EgresoChecklist.Evaluar(EgresoChecklist.Leer(x.ChecklistJson), await HechosAsync(db, x.EpisodioId, x, ct));
        string? pendientes = null;
        if (!string.IsNullOrWhiteSpace(x.PendientesJson))
        {
            try { pendientes = string.Join("; ", JsonSerializer.Deserialize<List<string>>(x.PendientesJson) ?? []); }
            catch (JsonException) { pendientes = null; }
        }
        return new EgresoHospitalarioDto(x.Id, x.EpisodioId, x.AltaMedicaEn, x.MedicoAltaProfesionalId,
            x.MedicoAltaProfesionalId is Guid m ? nombres.GetValueOrDefault(m) : null, x.TipoEgreso, x.DestinoEgreso,
            x.DiagnosticoEgresoCodigo, x.DiagnosticoEgresoNombre, x.CondicionEgreso, x.CausaMuerteCodigo, x.CausaMuerteNombre,
            x.MedicoCertificanteProfesionalId is Guid c ? nombres.GetValueOrDefault(c) : null, x.CertificadoDefuncionNumero, x.RequiereMedicinaLegal,
            x.FallecidoEn, x.AltaVoluntariaDocumentoId is not null, x.CapacidadDecidir, x.AltaVoluntariaFirmante, x.RepresentantesEnDesacuerdo,
            x.EpicrisisDocumentoId, x.ConciliacionMedicamentosConfirmada, x.ConciliacionMedicamentosNota, Citas(x.CitasControlJson), Documentos(x.DocumentosEntregadosJson),
            x.ChecklistVersionId, version, items, x.SalidaFisicaEn is not null ? x.ChecklistCompleto : EgresoChecklist.Faltantes(items).Count == 0,
            x.SalidaFisicaEn, x.SalidaRegistradaEn, x.RegistroTardioMotivo, x.MedioSalida, x.SalidaNota, x.SaltoLimpieza, x.AcudienteNombre,
            x.AutorizacionMenorId is not null, x.CierreAdministrativoEn, x.CierreAdministrativoNota, pendientes,
            x.AutorizacionMenorDocumentoId is not null);
    }
}
