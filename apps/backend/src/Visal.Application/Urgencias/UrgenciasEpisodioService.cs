using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 3A. Cada accion abre UNA transaccion (contexto corto de la factory) y compone la Fase 8.1 con sus
/// sobrecargas db (doc 4 seccion 3, D16). La 8.1 no se modifica (B7): esta capa escribe sobre Episodio solo lo que
/// el alcance aprobado le asigna (P1 identificar la prealerta NN, P2 UnidadActualId al abrir, motivo de consulta).
/// </summary>
public sealed partial class UrgenciasEpisodioService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioService episodios,
    IEpisodioUbicacionService ubicaciones,
    IConsecutivoService consecutivos,
    IAlertaClinicaService alertas,
    IUrgenciasPolicyService politicas,
    IEnumerable<IUrgenciasEgresoListener>? egresoListeners = null,
    ILogger<UrgenciasEpisodioService>? log = null,
    IEnumerable<IUrgenciasCierreHook>? cierreHooks = null,
    Tenancy.IAutorizacionTokenService? autorizaciones = null) : IUrgenciasEpisodioService
{
    public const string ClaveReconciliacion = "reconciliacionPendiente";
    private const int MotivoConsultaMin = 3;
    private const int NotaMin = 5;

    private static readonly TimeZoneInfo Bogota = ResolverBogota();

    private static TimeZoneInfo ResolverBogota()
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById("America/Bogota"); }
        catch (TimeZoneNotFoundException) { return TimeZoneInfo.FindSystemTimeZoneById("SA Pacific Standard Time"); }
    }

    private async Task<T> EnTransaccion<T>(Func<IApplicationDbContext, Task<T>> accion, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await accion(db);
        await tx.CommitAsync(ct);
        return r;
    }

    // ---------- prealerta ----------

    public async Task<UrgenciasEpisodioDto> PrealertarAsync(PrealertaCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (cmd.EtaMinutos is < 0) throw new InvalidOperationException("El tiempo estimado de llegada no puede ser negativo.");
        if (cmd.PacienteId is not null && cmd.EsNn)
            throw new InvalidOperationException("Una prealerta NN no lleva paciente: se crea el paciente provisional.");
        var id = await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            await ValidarUnidadAsync(db, cmd.UnidadLocationId, cmd.SucursalId, ct);
            // P1: sin paciente identificado la prealerta nace sobre un NN provisional (Episodio.PacienteId no es nulable).
            var esNn = cmd.PacienteId is null;
            var pacienteId = cmd.PacienteId ?? await CrearPacienteNnAsync(db, tenantId, cmd.NnDescripcion, ct);
            var ahora = clock.GetUtcNow();
            var ep = await episodios.AbrirAsync(db, new AbrirEpisodioCmd(pacienteId, EpisodioTipo.Urgencias, cmd.SucursalId,
                EpisodioEstado.Planned, EpisodioPrioridad.Urgente, null, TipoIngresoDe(cmd.Mecanismo), null, null, esNn, null, null, null), ct);
            var entidad = await db.Episodios.FirstAsync(e => e.Id == ep.Id, ct);
            entidad.UnidadActualId = cmd.UnidadLocationId;   // P2 (a)
            var ingreso = new UrgenciasIngreso
            {
                TenantId = tenantId,
                EpisodioId = ep.Id,
                MecanismoLlegada = cmd.Mecanismo,
                AmbulanciaEmpresa = Txt(cmd.AmbulanciaEmpresa),
                AmbulanciaPlaca = Txt(cmd.AmbulanciaPlaca)?.ToUpperInvariant(),
                InstitucionRemitente = Txt(cmd.InstitucionRemitente),
                PrealertaEn = ahora,
                EtaMinutos = cmd.EtaMinutos,
                PrealertaResumen = Txt(cmd.PrealertaResumen),
            };
            db.UrgenciasIngresos.Add(ingreso);
            audit.Auditar(db, tenant, "urgencias.prealerta.crear", nameof(Episodio), ep.Id, null,
                new { ep.Numero, PacienteId = pacienteId, EsNn = esNn, cmd.UnidadLocationId, Mecanismo = cmd.Mecanismo.ToString(), cmd.EtaMinutos }, tenantId);
            await db.SaveChangesAsync(ct);
            return ep.Id;
        }, ct);
        return (await GetAsync(id, ct))!;
    }

    // ---------- llegada ----------

    public async Task<UrgenciasEpisodioDto> RegistrarLlegadaAsync(LlegadaCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ValidarCasosSensibles(cmd.SospechaViolencia, cmd.ConductaSuicida, cmd.PermisoCasosSensibles, cmd.ViolenciaTipo);
        var motivo = Txt(cmd.MotivoConsulta);
        if (motivo is null || motivo.Length < MotivoConsultaMin)
            throw new InvalidOperationException($"Indica el motivo de consulta (minimo {MotivoConsultaMin} caracteres).");
        if (cmd.PacienteId is not null && cmd.EsNn)
            throw new InvalidOperationException("Una llegada NN no lleva paciente: se crea el paciente provisional.");
        if (cmd.PacienteId is null && !cmd.EsNn && cmd.EpisodioPrealertaId is null)
            throw new InvalidOperationException("Selecciona el paciente o marca la llegada como NN.");
        var ahora = clock.GetUtcNow();
        var llegadaEn = (cmd.LlegadaEn ?? ahora).ToUniversalTime();
        if (llegadaEn > ahora.AddMinutes(1)) throw new InvalidOperationException("La hora de llegada no puede ser futura.");

        var id = await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            await ValidarUnidadAsync(db, cmd.UnidadLocationId, cmd.SucursalId, ct);
            Guid episodioId;
            UrgenciasIngreso ingreso;
            if (cmd.EpisodioPrealertaId is Guid prealertaId)
            {
                var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == prealertaId, ct)
                    ?? throw new InvalidOperationException("La prealerta no existe.");
                if (e.Tipo != EpisodioTipo.Urgencias || e.Estado != EpisodioEstado.Planned)
                    throw new InvalidOperationException("El episodio no es una prealerta pendiente de urgencias.");
                if (e.SucursalId != cmd.SucursalId) throw new InvalidOperationException("La prealerta es de otra sede.");
                ingreso = await db.UrgenciasIngresos.FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct)
                    ?? throw new InvalidOperationException("La prealerta no tiene datos de ingreso.");
                if (ingreso.PrealertaEn is DateTimeOffset pre && llegadaEn < pre)
                    throw new InvalidOperationException("La hora de llegada no puede ser anterior a la prealerta.");
                await IdentificarSiCorrespondeAsync(db, e, cmd, tenantId, ct);
                e.MotivoConsulta = motivo;
                e.UnidadActualId = cmd.UnidadLocationId;
                await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Arrived, "Llegada de la prealerta"), ct);
                if (cmd.AdmisorProfesionalId is Guid adm)
                    await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, adm, ParticipanteRol.Admisor, llegadaEn), ct);
                // D29 (Ola 5A, F4): la llegada ocupa el box reservado por el codigo de la prealerta (8.1 OcuparAsync, misma fila).
                if (await ReservaAbiertaAsync(db, e.Id, ct) is Guid boxReservado)
                    await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(e.Id, boxReservado, UbicacionMotivo.Ingreso, "Llegada al box reservado por el codigo"), ct);
                episodioId = e.Id;
            }
            else
            {
                var pacienteId = cmd.PacienteId ?? await CrearPacienteNnAsync(db, tenantId, cmd.NnDescripcion, ct);
                var ep = await episodios.AbrirAsync(db, new AbrirEpisodioCmd(pacienteId, EpisodioTipo.Urgencias, cmd.SucursalId,
                    EpisodioEstado.Arrived, EpisodioPrioridad.Urgente, motivo, TipoIngresoDe(cmd.Mecanismo), null, null, cmd.EsNn, null, null,
                    cmd.AdmisorProfesionalId), ct);
                var e = await db.Episodios.FirstAsync(x => x.Id == ep.Id, ct);
                e.UnidadActualId = cmd.UnidadLocationId;   // P2 (a)
                ingreso = new UrgenciasIngreso { TenantId = tenantId, EpisodioId = ep.Id };
                db.UrgenciasIngresos.Add(ingreso);
                episodioId = ep.Id;
            }

            ingreso.MecanismoLlegada = cmd.Mecanismo;
            ingreso.LlegadaEn = llegadaEn;
            ingreso.AcompananteNombre = Txt(cmd.AcompananteNombre);
            ingreso.AcompananteParentesco = Txt(cmd.AcompananteParentesco);
            ingreso.AcompananteTelefono = Txt(cmd.AcompananteTelefono);
            ingreso.MenorSinAcompanante = cmd.MenorSinAcompanante;
            ingreso.PacientePrivadoLibertad = cmd.PacientePrivadoLibertad;
            ingreso.CustodiaEntidad = Txt(cmd.CustodiaEntidad);
            var sensiblesAntes = Sensibles(ingreso);
            AplicarCasosSensibles(ingreso, cmd.SospechaViolencia, cmd.ConductaSuicida, cmd.PermisoCasosSensibles, cmd.ViolenciaTipo);
            // Los datos de la ambulancia y la remision de la prealerta se conservan si la llegada no los trae.
            ingreso.AmbulanciaEmpresa = Txt(cmd.AmbulanciaEmpresa) ?? ingreso.AmbulanciaEmpresa;
            ingreso.AmbulanciaPlaca = Txt(cmd.AmbulanciaPlaca)?.ToUpperInvariant() ?? ingreso.AmbulanciaPlaca;
            ingreso.InstitucionRemitente = Txt(cmd.InstitucionRemitente) ?? ingreso.InstitucionRemitente;
            ingreso.NumeroRemision = Txt(cmd.NumeroRemision) ?? ingreso.NumeroRemision;
            // Ola 4A (Q9): la prealerta llego; alertas por flags del ingreso.
            var llegado = await db.Episodios.FirstAsync(x => x.Id == episodioId, ct);
            await UrgenciasAlertas.CerrarAsync(alertas, db, episodioId, "El paciente llego", ct, UrgenciasAlertaTipos.PrealertaSinLlegada);
            await UrgenciasAlertas.SincronizarIngresoAsync(alertas, db, llegado, ingreso, ct);
            // Ola 6A (G11, D41): reconsulta en menos de 72 h (misma transaccion, alerta idempotente).
            await DetectarReconsultaAsync(db, llegado, llegadaEn, ct);
            // Ola 8B-2 (D39 parcial, N8): con un codigo Desastre activo en la unidad la llegada queda vinculada al evento.
            var desastre = await DesastreActivoAsync(db, cmd.UnidadLocationId, ct);
            if (desastre is Guid codigoDesastre)
                await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(episodioId, UrgenciasDatosExtra.Merge((UrgenciasDatosExtra.Desastre,
                    new JsonObject { ["codigoActivacionId"] = codigoDesastre.ToString(), ["vinculadoEn"] = UrgenciasDatosExtra.Iso(ahora) }))), ct);
            audit.Auditar(db, tenant, "urgencias.llegada", nameof(Episodio), episodioId,
                cmd.EpisodioPrealertaId is null ? null : new { Estado = nameof(EpisodioEstado.Planned) },
                new { Estado = nameof(EpisodioEstado.Arrived), LlegadaEn = llegadaEn, Mecanismo = cmd.Mecanismo.ToString(), cmd.UnidadLocationId,
                    cmd.MenorSinAcompanante, cmd.PacientePrivadoLibertad, DesdePrealerta = cmd.EpisodioPrealertaId is not null, Desastre = desastre },
                tenantId);
            AuditarCasosSensibles(db, ingreso, sensiblesAntes, tenantId);
            await db.SaveChangesAsync(ct);
            return episodioId;
        }, ct);
        return (await GetAsync(id, ct))!;
    }

    /// <summary>
    /// P1: la prealerta NN llega identificada (aun Planned, sin datos clinicos): el episodio pasa al paciente real y el
    /// provisional queda inactivo. Una prealerta ya identificada no cambia de paciente.
    /// </summary>
    private async Task IdentificarSiCorrespondeAsync(IApplicationDbContext db, Episodio e, LlegadaCmd cmd, Guid tenantId, CancellationToken ct)
    {
        if (!e.EsNn)
        {
            if (cmd.EsNn) throw new InvalidOperationException("La prealerta ya tiene un paciente identificado.");
            if (cmd.PacienteId is Guid otro && otro != e.PacienteId)
                throw new InvalidOperationException("La prealerta ya tiene un paciente identificado; no se cambia al registrar la llegada.");
            return;
        }
        if (cmd.PacienteId is not Guid realId) return;   // sigue NN: la identidad se reconcilia despues (P4)
        if (realId == e.PacienteId) throw new InvalidOperationException("El paciente real debe ser distinto del provisional.");
        var real = await db.Pacientes.FirstOrDefaultAsync(p => p.Id == realId, ct)
            ?? throw new InvalidOperationException("El paciente no existe.");
        if (!real.Activo) throw new InvalidOperationException("El paciente esta inactivo.");
        if (PacienteNn.Es(real.TipoDocumento))
            throw new InvalidOperationException("Selecciona un paciente identificado, no otro NN.");
        if (await db.Episodios.AnyAsync(x => x.PacienteId == realId && x.Tipo == EpisodioTipo.Urgencias && x.SucursalId == e.SucursalId
                && x.Activo && x.Id != e.Id && x.Estado != EpisodioEstado.Finished && x.Estado != EpisodioEstado.Cancelled
                && x.Estado != EpisodioEstado.EnteredInError, ct))
            throw new InvalidOperationException("El paciente ya tiene un episodio de urgencias abierto en esta sede.");
        var provisional = await db.Pacientes.FirstAsync(p => p.Id == e.PacienteId, ct);
        var antes = new { PacienteId = provisional.Id, e.EsNn, e.NnTemporalId };
        e.PacienteId = real.Id;
        e.EsNn = false;
        e.NnTemporalId = null;
        provisional.Activo = false;
        audit.Auditar(db, tenant, "urgencias.prealerta.identificar", nameof(Episodio), e.Id, antes,
            new { PacienteId = real.Id, EsNn = false, ProvisionalInactivado = provisional.Id }, tenantId);
    }

    // ---------- datos de ingreso ----------

    public async Task<UrgenciasEpisodioDto> ActualizarDatosIngresoAsync(DatosIngresoCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ValidarCasosSensibles(cmd.SospechaViolencia, cmd.ConductaSuicida, cmd.PermisoCasosSensibles, cmd.ViolenciaTipo);
        var nota = Obligatorio(cmd.Nota, NotaMin, "corregir los datos de ingreso");
        var motivo = Txt(cmd.MotivoConsulta);
        if (motivo is not null && motivo.Length < MotivoConsultaMin)
            throw new InvalidOperationException($"El motivo de consulta debe tener minimo {MotivoConsultaMin} caracteres.");
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, cmd.EpisodioId, ct);
            if (EpisodioTransicionValidator.EsTerminal(e.Estado))
                throw new InvalidOperationException("El episodio esta cerrado; sus datos de ingreso ya no se editan.");
            var i = await db.UrgenciasIngresos.FirstAsync(x => x.EpisodioId == e.Id, ct);
            var antes = Datos(e, i);
            e.MotivoConsulta = motivo ?? e.MotivoConsulta;
            i.MecanismoLlegada = cmd.MecanismoLlegada;
            i.AmbulanciaEmpresa = Txt(cmd.AmbulanciaEmpresa);
            i.AmbulanciaPlaca = Txt(cmd.AmbulanciaPlaca)?.ToUpperInvariant();
            i.InstitucionRemitente = Txt(cmd.InstitucionRemitente);
            i.NumeroRemision = Txt(cmd.NumeroRemision);
            i.AcompananteNombre = Txt(cmd.AcompananteNombre);
            i.AcompananteParentesco = Txt(cmd.AcompananteParentesco);
            i.AcompananteTelefono = Txt(cmd.AcompananteTelefono);
            i.MenorSinAcompanante = cmd.MenorSinAcompanante;
            i.PacientePrivadoLibertad = cmd.PacientePrivadoLibertad;
            i.CustodiaEntidad = Txt(cmd.CustodiaEntidad);
            if (!cmd.ConservarObservaciones) i.Observaciones = Txt(cmd.Observaciones);
            var sensiblesAntes = Sensibles(i);
            AplicarCasosSensibles(i, cmd.SospechaViolencia, cmd.ConductaSuicida, cmd.PermisoCasosSensibles, cmd.ViolenciaTipo);
            var despues = Datos(e, i);
            var sensiblesCambian = sensiblesAntes != Sensibles(i);
            if (Equals(antes, despues) && !sensiblesCambian) return true;
            if (e.Estado != EpisodioEstado.Planned) await UrgenciasAlertas.SincronizarIngresoAsync(alertas, db, e, i, ct);
            if (!Equals(antes, despues))
                audit.Auditar(db, tenant, "urgencias.datos_ingreso", nameof(UrgenciasIngreso), i.Id, antes, despues, tenantId, nota);
            AuditarCasosSensibles(db, i, sensiblesAntes, tenantId, nota);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(cmd.EpisodioId, ct))!;
    }

    /// <summary>
    /// O3 / Q1 (Ola 4B): null = no cambia; con valor exige el permiso de casos sensibles (fail-closed). R-fix H-R-12: con la
    /// sospecha de violencia en el comando, el tipo se toma del comando (null = sin especificar); desmarcarla limpia el tipo.
    /// </summary>
    private static void AplicarCasosSensibles(UrgenciasIngreso i, bool? sospechaViolencia, bool? conductaSuicida, bool permiso,
        ViolenciaTipo? violenciaTipo = null)
    {
        ValidarCasosSensibles(sospechaViolencia, conductaSuicida, permiso, violenciaTipo);
        if (sospechaViolencia is bool v)
        {
            i.SospechaViolencia = v;
            i.ViolenciaTipo = v ? violenciaTipo : null;
        }
        if (conductaSuicida is bool c) i.ConductaSuicida = c;
    }

    /// <summary>Se llama tambien al inicio del comando, antes de abrir la transaccion (falla sin escribir nada).</summary>
    private static void ValidarCasosSensibles(bool? sospechaViolencia, bool? conductaSuicida, bool permiso, ViolenciaTipo? violenciaTipo = null)
    {
        if ((sospechaViolencia is not null || conductaSuicida is not null || violenciaTipo is not null) && !permiso)
            throw new InvalidOperationException("Marcar o desmarcar un caso de notificacion obligatoria requiere el permiso urgencias.ver_casos_sensibles.");
        if (violenciaTipo is ViolenciaTipo t)
        {
            if (!Enum.IsDefined(t)) throw new InvalidOperationException("El tipo de violencia no es valido.");
            if (sospechaViolencia != true) throw new InvalidOperationException(MsgViolenciaTipoSinSospecha);
        }
    }

    public const string MsgViolenciaTipoSinSospecha = "El tipo de violencia solo se registra con la sospecha de violencia marcada.";

    private static (bool Violencia, ViolenciaTipo? Tipo, bool Suicida) Sensibles(UrgenciasIngreso i) => (i.SospechaViolencia, i.ViolenciaTipo, i.ConductaSuicida);

    /// <summary>Auditoria propia del cambio de casos sensibles (fuera del bloque general de datos de ingreso). R-fix H-R-12: con el tipo (solo el enum).</summary>
    private void AuditarCasosSensibles(IApplicationDbContext db, UrgenciasIngreso i, (bool Violencia, ViolenciaTipo? Tipo, bool Suicida) antes, Guid tenantId,
        string? nota = null)
    {
        if (antes == Sensibles(i)) return;
        audit.Auditar(db, tenant, "urgencias.casos_sensibles", nameof(UrgenciasIngreso), i.Id,
            new { SospechaViolencia = antes.Violencia, ViolenciaTipo = antes.Tipo?.ToString(), ConductaSuicida = antes.Suicida },
            new { i.SospechaViolencia, ViolenciaTipo = i.ViolenciaTipo?.ToString(), i.ConductaSuicida }, tenantId, nota);
    }

    private static DatosIngresoAuditados Datos(Episodio e, UrgenciasIngreso i) => new(e.MotivoConsulta, i.MecanismoLlegada.ToString(),
        i.AmbulanciaEmpresa, i.AmbulanciaPlaca, i.InstitucionRemitente, i.NumeroRemision, i.AcompananteNombre, i.AcompananteParentesco,
        i.AcompananteTelefono, i.MenorSinAcompanante, i.PacientePrivadoLibertad, i.CustodiaEntidad, i.Observaciones);

    private sealed record DatosIngresoAuditados(string? MotivoConsulta, string Mecanismo, string? AmbulanciaEmpresa, string? AmbulanciaPlaca,
        string? InstitucionRemitente, string? NumeroRemision, string? AcompananteNombre, string? AcompananteParentesco, string? AcompananteTelefono,
        bool MenorSinAcompanante, bool PacientePrivadoLibertad, string? CustodiaEntidad, string? Observaciones);

    // ---------- box ----------

    public async Task<UrgenciasEpisodioDto> UbicarAsync(UbicarCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, cmd.EpisodioId, ct);
            if (e.Estado == EpisodioEstado.Planned) throw new InvalidOperationException("Registra la llegada antes de ubicar al paciente.");
            await ValidarBoxAsync(db, cmd.BoxLocationId, e.SucursalId, ct);
            var antes = new { e.UnidadActualId, e.UbicacionActualId };
            await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(e.Id, cmd.BoxLocationId, UbicacionMotivo.Ingreso, Txt(cmd.Nota)), ct);
            await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, "Paciente ubicado en box", ct,
                UrgenciasAlertaTipos.CriticoSinUbicacion, UrgenciasAlertaTipos.TiempoObjetivoExcedido, UrgenciasAlertaTipos.IngresoAnulado);
            audit.Auditar(db, tenant, "urgencias.ubicar", nameof(Episodio), e.Id, antes, new { e.UnidadActualId, e.UbicacionActualId }, tenantId, Txt(cmd.Nota));
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(cmd.EpisodioId, ct))!;
    }

    public async Task<UrgenciasEpisodioDto> MoverAsync(MoverBoxCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, cmd.EpisodioId, ct);
            await ValidarBoxAsync(db, cmd.BoxDestinoId, e.SucursalId, ct);
            var antes = new { e.UnidadActualId, e.UbicacionActualId };
            // El box de origen pasa a Limpieza (8.1); saltar la limpieza no se ofrece desde urgencias.
            await ubicaciones.MoverAsync(db, new MoverUbicacionCmd(e.Id, cmd.BoxDestinoId, cmd.Motivo, Txt(cmd.Nota), false), false, ct);
            audit.Auditar(db, tenant, "urgencias.mover", nameof(Episodio), e.Id, antes,
                new { e.UnidadActualId, e.UbicacionActualId, Motivo = cmd.Motivo.ToString() }, tenantId, Txt(cmd.Nota));
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(cmd.EpisodioId, ct))!;
    }

    public async Task<UrgenciasEpisodioDto> LiberarASalaAsync(Guid episodioId, string? nota, CancellationToken ct = default)
    {
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            if (EpisodioTransicionValidator.EsTerminal(e.Estado)) throw new InvalidOperationException("El episodio esta cerrado.");
            var antes = new { e.UnidadActualId, e.UbicacionActualId };
            await ubicaciones.LiberarAsync(db, new LiberarUbicacionCmd(e.Id, UbicacionMotivo.Traslado, Txt(nota), false), false, ct);
            // D5 + P2: vuelve a la sala de espera de la misma unidad (8.1 solo anula UbicacionActualId).
            audit.Auditar(db, tenant, "urgencias.liberar", nameof(Episodio), e.Id, antes, new { e.UnidadActualId, UbicacionActualId = (Guid?)null }, tenantId, Txt(nota));
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    // ---------- atencion (Ola 5A) ----------

    public const string MsgSinProfesional = "Tu usuario no esta vinculado a un profesional: no puedes iniciar la atencion.";

    public async Task<UrgenciasEpisodioDto> IniciarAtencionAsync(Guid episodioId, Guid profesionalId, bool tienePermiso, CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException("Iniciar la atencion requiere el permiso urgencias.atender.");
        if (profesionalId == Guid.Empty) throw new InvalidOperationException(MsgSinProfesional);
        Guid sede;
        using (var db0 = dbFactory.Create())
            sede = await SedeDelEpisodioAsync(db0, await EpisodioUrgenciasAsync(db0, episodioId, ct), ct);
        var politica = await politicas.GetAsync(sede, ct);

        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            if (e.Estado is not (EpisodioEstado.Arrived or EpisodioEstado.Triaged))
                throw new InvalidOperationException(e.Estado switch
                {
                    EpisodioEstado.Planned => "Registra la llegada antes de iniciar la atencion.",
                    EpisodioEstado.InProgress => "El paciente ya esta en atencion medica.",
                    _ => "El episodio esta cerrado.",
                });
            var antes = e.Estado;
            // F1: D46 permite atender al critico sin triaje (Arrived) y sin box (Q2).
            var sinTriaje = antes == EpisodioEstado.Arrived;
            var conBox = e.UbicacionActualId is not null;
            await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress,
                sinTriaje ? "Inicio de la atencion medica sin triaje" : "Inicio de la atencion medica"), ct);
            await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, profesionalId, ParticipanteRol.MedicoTratante, clock.GetUtcNow()), ct);
            var canceladas = 0;
            if (!politica.SeguirReevaluandoEnAtencion)
            {
                foreach (var r in await db.ReevaluacionesProgramadas.Where(x => x.EpisodioId == e.Id && x.Estado == ReevaluacionEstado.Pendiente).ToListAsync(ct))
                {
                    r.Estado = ReevaluacionEstado.Cancelada;
                    r.CanceladaMotivo = "Paciente en atencion medica";
                    canceladas++;
                }
                await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, "Paciente en atencion medica", ct, UrgenciasAlertaTipos.ReevaluacionVencida);
            }
            await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, "Paciente en atencion medica", ct,
                UrgenciasAlertaTipos.TiempoObjetivoExcedido, UrgenciasAlertaTipos.CriticoSinUbicacion);
            audit.Auditar(db, tenant, "urgencias.atencion_iniciar", nameof(Episodio), e.Id, new { Estado = antes.ToString() },
                new { Estado = nameof(EpisodioEstado.InProgress), ProfesionalId = profesionalId, ConBox = conBox, SinTriaje = sinTriaje,
                    ReevaluacionesCanceladas = canceladas }, tenantId);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    // ---------- cancelar ----------

    public async Task<UrgenciasEpisodioDto> CancelarAsync(Guid episodioId, string motivo, CancellationToken ct = default)
    {
        Guid? provisional;
        Guid? boxReservado;
        using (var db = dbFactory.Create())
        {
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            provisional = e.EsNn ? e.PacienteId : null;
            boxReservado = await ReservaAbiertaAsync(db, e.Id, ct);
        }
        // 8.1 valida la transicion (Planned/Arrived -> Cancelled), exige el motivo (B3), libera el box y audita "episodio.cancelar".
        await episodios.CancelarAsync(new CancelarEpisodioCmd(episodioId, motivo), ct);
        // Ola 4A (Q9, C9): al cancelar se cierran todas sus alertas de urgencias y se cancelan las reevaluaciones pendientes.
        // Segunda transaccion por la misma razon que el NN de abajo (CancelarAsync de la 8.1 no tiene sobrecarga db).
        // R-fix H-R-11: el motivo del usuario viaja a alertas, reevaluaciones y codigos (recortado al largo de las columnas).
        var motivoCierre = MotivoEpisodioCancelado(motivo);
        await EnTransaccion(async db =>
        {
            await UrgenciasAlertas.CerrarAsync(alertas, db, episodioId, motivoCierre, ct);
            // D29 (F4): la 8.1 ya libero la reserva al cancelar; queda en la bitacora de urgencias.
            if (boxReservado is Guid box)
                audit.Auditar(db, tenant, "urgencias.reserva_liberada", nameof(Episodio), episodioId, new { BoxReservado = box }, new { BoxReservado = (Guid?)null },
                    EpisodiosDb.Tenant(tenant), "Prealerta cancelada");
            foreach (var r in await db.ReevaluacionesProgramadas.Where(x => x.EpisodioId == episodioId && x.Estado == ReevaluacionEstado.Pendiente).ToListAsync(ct))
            {
                r.Estado = ReevaluacionEstado.Cancelada;
                r.CanceladaMotivo = motivoCierre;
            }
            // Ola 5A: los codigos activos del episodio cancelado se cancelan (sus alertas ya cerraron arriba).
            foreach (var c in await db.CodigosActivacion.Where(x => x.EpisodioId == episodioId && x.CanceladoEn == null && x.CerradoEn == null).ToListAsync(ct))
            {
                c.CanceladoEn = clock.GetUtcNow();
                c.CanceladoPorUsuarioId = tenant.UserId;
                c.MotivoCancelacion = motivoCierre;
                audit.Auditar(db, tenant, "urgencias.codigo_cancelar", nameof(CodigoActivacion), c.Id, new { Activo = true },
                    new { Activo = false, c.CanceladoEn, PorEpisodio = true }, EpisodiosDb.Tenant(tenant), c.MotivoCancelacion);
            }
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        if (provisional is Guid nnId)
        {
            // P8: el NN provisional de un episodio cancelado no queda vivo si no tiene otro episodio. Segunda transaccion
            // porque CancelarAsync de la 8.1 no tiene sobrecarga db (B7); si fallara, el paciente solo queda activo.
            await EnTransaccion(async db =>
            {
                var tenantId = EpisodiosDb.Tenant(tenant);
                var otros = await db.Episodios.AnyAsync(x => x.PacienteId == nnId && x.Id != episodioId && x.Activo
                    && x.Estado != EpisodioEstado.Cancelled && x.Estado != EpisodioEstado.EnteredInError, ct);
                var p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == nnId, ct);
                if (otros || p is null || !p.Activo) return true;
                p.Activo = false;
                audit.Auditar(db, tenant, "urgencias.nn.inactivar_provisional", nameof(Paciente), p.Id,
                    new { Activo = true }, new { Activo = false, EpisodioId = episodioId }, tenantId, "Episodio de urgencias cancelado");
                await db.SaveChangesAsync(ct);
                return true;
            }, ct);
        }
        return (await GetAsync(episodioId, ct))!;
    }

    /// <summary>R-fix H-R-11: "Episodio cancelado: [motivo]" recortado a 1000 (el menor largo de las columnas que lo reciben).</summary>
    public static string MotivoEpisodioCancelado(string? motivo)
    {
        var m = Txt(motivo);
        var texto = m is null ? "Episodio cancelado" : $"Episodio cancelado: {m}";
        return texto.Length <= MotivoCierreMax ? texto : texto[..MotivoCierreMax];
    }

    internal const int MotivoCierreMax = 1000;

    // ---------- desvio (Ola 8B-2, U10/D36) ----------

    public async Task<UrgenciasEpisodioDto> DesviarPrealertaAsync(Guid episodioId, string hospital, bool tienePermiso, CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException("Desviar una prealerta requiere el permiso urgencias.admitir.");
        var nombre = Txt(hospital) ?? throw new InvalidOperationException("Elige el hospital de desvio.");
        var actor = Actor();
        string elegido;
        using (var db = dbFactory.Create())
        {
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            if (e.Estado != EpisodioEstado.Planned) throw new InvalidOperationException("Solo se desvia una prealerta que aun no llega.");
            if (e.UnidadActualId is not Guid unidad || !await NegraVigenteAsync(db, unidad, ct))
                throw new InvalidOperationException(MsgDesvioSinNegra);
            var politica = await politicas.GetAsync(await SedeDelEpisodioAsync(db, e, ct), ct);
            elegido = politica.HospitalesDesvio.FirstOrDefault(h => string.Equals(h, nombre, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("El hospital no esta en la lista de desvio de la sede (configuracion de urgencias).");
        }
        // La 8.1 cancela (Planned -> Cancelled), libera la reserva y audita episodio.cancelar; el NN provisional como en CancelarAsync.
        await CancelarAsync(episodioId, MotivoDesvio(elegido), ct);
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var en = clock.GetUtcNow();
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(episodioId, UrgenciasDatosExtra.Merge((UrgenciasDatosExtra.Desvio,
                new JsonObject { ["hospital"] = elegido, ["en"] = UrgenciasDatosExtra.Iso(en), ["porUsuarioId"] = actor.ToString() }))), ct);
            audit.Auditar(db, tenant, "urgencias.prealerta.desviar", nameof(Episodio), episodioId, new { Estado = nameof(EpisodioEstado.Planned) },
                new { Estado = nameof(EpisodioEstado.Cancelled), Hospital = elegido, En = en }, tenantId, MotivoDesvio(elegido));
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    public const string MsgDesvioSinNegra =
        "El desvio solo aplica con saturacion Negra vigente en la unidad (servicio cerrado a ambulancias nuevas).";

    public static string MotivoDesvio(string hospital) => "Desviada a " + hospital;

    internal static Task<bool> NegraVigenteAsync(IApplicationDbContext db, Guid unidadId, CancellationToken ct) =>
        db.EventosSaturacion.AsNoTracking().AnyAsync(x => x.UnidadLocationId == unidadId && x.Fin == null && x.Nivel == SaturacionNivel.Negra, ct);

    /// <summary>D39: codigo Desastre de unidad activo (sin cancelar ni cerrar), el mas reciente; null si no hay.</summary>
    internal static Task<Guid?> DesastreActivoAsync(IApplicationDbContext db, Guid unidadId, CancellationToken ct) =>
        db.CodigosActivacion.AsNoTracking()
            .Where(c => c.UnidadLocationId == unidadId && c.Tipo == CodigoDesastre && c.CanceladoEn == null && c.CerradoEn == null)
            .OrderByDescending(c => c.ActivadoEn).Select(c => (Guid?)c.Id).FirstOrDefaultAsync(ct);

    /// <summary>Clave del catalogo de codigos para el evento con multiples victimas (CodigoActivacionTipo.Codigo).</summary>
    public const string CodigoDesastre = "Desastre";

    // ---------- reconciliacion NN (P4) ----------

    public async Task<UrgenciasEpisodioDto> SolicitarReconciliacionAsync(Guid episodioId, Guid pacienteRealId, string motivo, bool tienePermisoReconciliar,
        CancellationToken ct = default)
    {
        if (!tienePermisoReconciliar)
            throw new InvalidOperationException("Solicitar la reconciliacion de un NN requiere el permiso episodios.reconciliar_nn.");
        var m = Obligatorio(motivo, NotaMin, "reconciliar el paciente NN");
        var actor = Actor();
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            ValidarReconciliable(e);
            if (e.Estado == EpisodioEstado.Planned)
                throw new InvalidOperationException("La prealerta aun no llega: identifica al paciente al registrar la llegada.");
            if (LeerSolicitud(e.DatosExtraJson) is not null)
                throw new InvalidOperationException("Ya hay una solicitud de reconciliacion pendiente; confirmala o cancelala.");
            if (pacienteRealId == e.PacienteId) throw new InvalidOperationException("El paciente real debe ser distinto del provisional.");
            var real = await db.Pacientes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == pacienteRealId, ct)
                ?? throw new InvalidOperationException("El paciente real no existe.");
            if (!real.Activo) throw new InvalidOperationException("El paciente real esta inactivo.");
            if (PacienteNn.Es(real.TipoDocumento))
                throw new InvalidOperationException("Selecciona un paciente identificado, no otro NN.");
            var solicitud = new JsonObject
            {
                ["pacienteRealId"] = pacienteRealId.ToString(),
                ["motivo"] = m,
                ["solicitadoPor"] = actor.ToString(),
                ["solicitadoEn"] = clock.GetUtcNow().ToString("O"),
            };
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, new JsonObject { [ClaveReconciliacion] = solicitud }.ToJsonString()), ct);
            audit.Auditar(db, tenant, "urgencias.nn.solicitar_reconciliacion", nameof(Episodio), e.Id, null,
                new { PacienteProvisionalId = e.PacienteId, PacienteRealId = pacienteRealId }, tenantId, m);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    public async Task<UrgenciasEpisodioDto> ConfirmarReconciliacionAsync(Guid episodioId, bool tienePermisoAutorizar, CancellationToken ct = default)
    {
        if (!tienePermisoAutorizar)
            throw new InvalidOperationException("Confirmar la reconciliacion de un NN requiere el permiso episodios.autorizar_reconciliar_nn.");
        var actor = Actor();
        SolicitudReconciliacion solicitud;
        Guid provisionalId;
        using (var db = dbFactory.Create())
        {
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            ValidarReconciliable(e);
            solicitud = LeerSolicitud(e.DatosExtraJson) ?? throw new InvalidOperationException("No hay una solicitud de reconciliacion pendiente.");
            if (solicitud.SolicitadoPor == actor)
                throw new InvalidOperationException("Quien solicita la reconciliacion no puede confirmarla: debe hacerlo un segundo usuario.");
            provisionalId = e.PacienteId;
        }
        // D17: el actor de la 8.1 es quien confirma; el validador es quien solicito (distinto). Transaccion propia de la 8.1.
        await episodios.ReconciliarNnAsync(new ReconciliarNnCmd(episodioId, solicitud.PacienteRealId, solicitud.Motivo, solicitud.SolicitadoPor), true, ct);
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(episodioId, $"{{\"{ClaveReconciliacion}\":null}}"), ct);
            await UrgenciasAlertas.CerrarAsync(alertas, db, episodioId, "Identidad reconciliada", ct, UrgenciasAlertaTipos.NnProlongado);
            // Ola 8A (O4 de la 6A): con el paciente real, la reconsulta de 72 h se cruza contra la hora de llegada. Una prealerta
            // sin llegada la cruza al llegar.
            var reconciliado = await EpisodioUrgenciasAsync(db, episodioId, ct);
            if (await db.UrgenciasIngresos.Where(i => i.EpisodioId == episodioId).Select(i => i.LlegadaEn).FirstOrDefaultAsync(ct) is DateTimeOffset llegadaEn)
                await DetectarReconsultaAsync(db, reconciliado, llegadaEn, ct);
            audit.Auditar(db, tenant, "urgencias.nn.confirmar_reconciliacion", nameof(Episodio), episodioId,
                new { PacienteId = provisionalId, SolicitadoPor = solicitud.SolicitadoPor },
                new { PacienteId = solicitud.PacienteRealId, ConfirmadoPor = actor }, tenantId, solicitud.Motivo);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    public async Task<UrgenciasEpisodioDto> CancelarSolicitudReconciliacionAsync(Guid episodioId, string motivo, bool tienePermiso, CancellationToken ct = default)
    {
        if (!tienePermiso)
            throw new InvalidOperationException("Cancelar la solicitud de reconciliacion requiere episodios.reconciliar_nn o episodios.autorizar_reconciliar_nn.");
        var m = Obligatorio(motivo, NotaMin, "cancelar la solicitud de reconciliacion");
        await EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var e = await EpisodioUrgenciasAsync(db, episodioId, ct);
            var s = LeerSolicitud(e.DatosExtraJson) ?? throw new InvalidOperationException("No hay una solicitud de reconciliacion pendiente.");
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(e.Id, $"{{\"{ClaveReconciliacion}\":null}}"), ct);
            audit.Auditar(db, tenant, "urgencias.nn.cancelar_reconciliacion", nameof(Episodio), e.Id,
                new { s.PacienteRealId, s.SolicitadoPor }, null, tenantId, m);
            await db.SaveChangesAsync(ct);
            return true;
        }, ct);
        return (await GetAsync(episodioId, ct))!;
    }

    private static void ValidarReconciliable(Episodio e)
    {
        if (!e.EsNn) throw new InvalidOperationException("El episodio no es de un paciente sin identificar.");
        if (e.NnReconciliadoEn is not null) throw new InvalidOperationException("El episodio ya fue reconciliado.");
        if (EpisodioTransicionValidator.EsTerminal(e.Estado))
            throw new InvalidOperationException("El episodio esta cerrado; la solicitud de reconciliacion no sobrevive al cierre.");
    }

    internal sealed record SolicitudReconciliacion(Guid PacienteRealId, string Motivo, Guid SolicitadoPor, DateTimeOffset SolicitadoEn);

    internal static SolicitudReconciliacion? LeerSolicitud(string? datosExtraJson)
    {
        try
        {
            var n = JsonNode.Parse(string.IsNullOrWhiteSpace(datosExtraJson) ? "{}" : datosExtraJson)?[ClaveReconciliacion];
            if (n is not JsonObject o) return null;
            return Guid.TryParse(o["pacienteRealId"]?.ToString(), out var real) && Guid.TryParse(o["solicitadoPor"]?.ToString(), out var por)
                && DateTimeOffset.TryParse(o["solicitadoEn"]?.ToString(), out var en)
                ? new SolicitudReconciliacion(real, o["motivo"]?.ToString() ?? "", por, en)
                : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    // ---------- lecturas ----------

    public Task<UrgenciasEpisodioDto?> GetAsync(Guid episodioId, CancellationToken ct = default) => GetAsync(episodioId, null, ct);

    /// <summary>
    /// R-fix (fail-closed en el DTO): tipo de violencia solo con urgencias.ver_casos_sensibles (H-R-12, C-RF-5); nombre y
    /// documento de quien recibe la comunicacion o el cuerpo solo con urgencias.atender (C-RF-3). Sin permisos = sin esos datos.
    /// Con el detalle de un episodio viaja tambien el resumen del episodio anterior de la reconsulta (H-R-13).
    /// </summary>
    public async Task<UrgenciasEpisodioDto?> GetAsync(Guid episodioId, UrgenciasPermisos? permisos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Urgencias, ct);
        return e is null ? null : (await DtosAsync(db, [e], ct, permisos?.VerCasosSensibles == true, permisos?.Atender == true, conResumen: true,
            verMotivo: permisos?.VerMotivoReservado == true))[0];
    }

    public Task<PaginaDto<UrgenciasEpisodioDto>> ListarAsync(UrgenciasFiltro filtro, CancellationToken ct = default) => ListarAsync(filtro, null, ct);

    public async Task<PaginaDto<UrgenciasEpisodioDto>> ListarAsync(UrgenciasFiltro filtro, UrgenciasPermisos? permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filtro);
        var pagina = Math.Max(1, filtro.Pagina);
        var tamano = Math.Clamp(filtro.Tamano, 1, 200);
        using var db = dbFactory.Create();
        var q = db.Episodios.AsNoTracking().Where(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo);
        if (filtro.SucursalId is Guid suc) q = q.Where(e => e.SucursalId == suc);
        if (filtro.UnidadLocationId is Guid uni)
        {
            // Ola 6B: la unidad incluye las unidades de Observacion de su sede (D-6A-12; el tablero ya las muestra como columna),
            // asi el paciente en observacion y el que se cerro desde alli siguen en la lista de la unidad.
            var ids = new List<Guid> { uni };
            if (await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == uni, ct) is { } unidad)
                ids.AddRange((await UrgenciasTableroService.UnidadesObservacionAsync(db, await SedeDeAsync(db, unidad, ct), ct)).Select(u => u.Id));
            q = q.Where(e => e.UnidadActualId != null && ids.Contains(e.UnidadActualId.Value));
        }
        if (filtro.Estados is { Length: > 0 } estados) q = q.Where(e => estados.Contains(e.Estado));
        if (filtro.SoloAbiertos)
            q = q.Where(e => e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError);
        if (filtro.Desde is DateTimeOffset desde) { var d = desde.ToUniversalTime(); q = q.Where(e => e.FechaInicio >= d); }
        if (filtro.Hasta is DateTimeOffset hasta) { var h = hasta.ToUniversalTime(); q = q.Where(e => e.FechaInicio < h); }
        // Ola 8B-2 (N8): clave desastre del jsonb (jsonb_extract_path_text), nunca LIKE sobre el texto.
        if (filtro.SoloDesastre) q = q.Where(e => JsonbDb.Texto(e.DatosExtraJson, UrgenciasDatosExtra.Desastre) != null);
        // Ola 4A: nivel del triaje vigente (ultimo por Secuencia).
        if (filtro.NivelMin is int nmin)
            q = q.Where(e => db.Triajes.Where(t => t.EpisodioId == e.Id).OrderByDescending(t => t.Secuencia).Select(t => (int?)t.NivelFinal).FirstOrDefault() >= nmin);
        if (filtro.NivelMax is int nmax)
            q = q.Where(e => db.Triajes.Where(t => t.EpisodioId == e.Id).OrderByDescending(t => t.Secuencia).Select(t => (int?)t.NivelFinal).FirstOrDefault() <= nmax);
        if (!string.IsNullOrWhiteSpace(filtro.Texto))
        {
            var t = filtro.Texto.Trim().ToUpperInvariant();
            q = q.Where(e => e.Numero.Contains(t) || (e.NnTemporalId != null && e.NnTemporalId.Contains(t))
                || db.Pacientes.Any(p => p.Id == e.PacienteId && (p.NombreCompleto.ToUpper().Contains(t) || p.NumeroDocumento.ToUpper().Contains(t))));
        }
        var total = await q.LongCountAsync(ct);
        var filas = await q.OrderByDescending(e => e.FechaInicio).ThenBy(e => e.Numero)
            .Skip((pagina - 1) * tamano).Take(tamano).ToListAsync(ct);
        return new PaginaDto<UrgenciasEpisodioDto>(await DtosAsync(db, filas, ct, verMotivo: permisos?.VerMotivoReservado == true), pagina, tamano, total);
    }

    /// <summary>DTOs por lote con un numero fijo de consultas (sin N+1, patron 8.1 Ola 5).</summary>
    private async Task<IReadOnlyList<UrgenciasEpisodioDto>> DtosAsync(IApplicationDbContext db, IReadOnlyList<Episodio> lista, CancellationToken ct,
        bool verCasosSensibles = false, bool verReceptores = false, bool conResumen = false, bool verMotivo = false)
    {
        if (lista.Count == 0) return Array.Empty<UrgenciasEpisodioDto>();
        var basicos = await EpisodiosDb.EpisodioDtosAsync(db, lista, ct);
        var ids = lista.Select(e => e.Id).ToList();
        var pacIds = lista.Select(e => e.PacienteId).ToList();
        foreach (var e in lista)
            if (LeerSolicitud(e.DatosExtraJson) is { } s) pacIds.Add(s.PacienteRealId);
        pacIds = pacIds.Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto, p.TipoDocumento, p.NumeroDocumento, p.FechaNacimiento, p.Sexo,
                Aseguradora = p.Aseguradora != null ? p.Aseguradora.Nombre : null })
            .ToDictionaryAsync(p => p.Id, ct);
        var ingresos = await db.UrgenciasIngresos.AsNoTracking().Where(i => ids.Contains(i.EpisodioId)).ToDictionaryAsync(i => i.EpisodioId, ct);
        var enBox = await db.EpisodioUbicaciones.AsNoTracking().Where(u => ids.Contains(u.EpisodioId) && u.Hasta == null && !u.EsReserva)
            .Select(u => new { u.EpisodioId, u.LocationId, u.Desde }).ToListAsync(ct);
        var enBoxPor = enBox.GroupBy(u => u.EpisodioId).ToDictionary(g => g.Key, g => g.First());
        var niveles = await NivelesVigentesAsync(db, ids, ct);
        var alertasPor = (await db.AlertasClinicas.AsNoTracking()
                .Where(a => a.EpisodioId != null && ids.Contains(a.EpisodioId.Value) && a.Modulo == AlertaModulo.Urgencias
                    && (a.Estado == AlertaEstado.Abierta || a.Estado == AlertaEstado.Escalada))
                .Select(a => a.EpisodioId!.Value).ToListAsync(ct))
            .GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
        var atencion = await AtencionDeEpisodiosAsync(db, ids, ct);
        var esperaCama = await EsperaCamaAsync(db, ids, ct);
        // R-fix H-R-2: en episodios terminales se muestra el ultimo medico tratante (la 8.1 cierra el participante al egresar).
        var terminales = lista.Where(e => EpisodioTransicionValidator.EsTerminal(e.Estado)).Select(e => e.Id).ToList();
        var tratanteAlEgreso = await UltimoTratanteAsync(db, terminales, ct);
        // Ola 6A (G14): certificantes del fallecimiento y unidades de observacion (dos consultas por lote). R-fix: tambien quien
        // comunico a la familia (profesional) y los usuarios de avisos, evaluacion, marca de reconsulta, comunicacion y entrega.
        var aNombrar = lista.Select(e => UrgenciasDatosExtra.IdsANombrar(UrgenciasDatosExtra.Leer(e.DatosExtraJson))).ToList();
        var certIds = aNombrar.SelectMany(x => x.Profesionales).OfType<Guid>().Distinct().ToList();
        var usuarios = await UrgenciasNombres.UsuariosAsync(db, aNombrar.SelectMany(x => x.Usuarios), ct);
        var certificantes = certIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Profesionales.AsNoTracking().Where(p => certIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        var unidadIds = lista.Where(e => e.UnidadActualId != null).Select(e => e.UnidadActualId!.Value).Distinct().ToList();
        var unidadesObs = unidadIds.Count == 0 ? new HashSet<Guid>()
            : (await db.Locations.AsNoTracking().Where(l => unidadIds.Contains(l.Id) && l.Servicio == LocationServicio.Observacion)
                .Select(l => l.Id).ToListAsync(ct)).ToHashSet();
        // R-fix H-R-13: resumen del episodio anterior de la reconsulta, solo en el detalle de un episodio.
        var anteriores = conResumen
            ? lista.Select(e => UrgenciasDatosExtra.Reconsulta(UrgenciasDatosExtra.Leer(e.DatosExtraJson))?.EpisodioId).OfType<Guid>().Distinct().ToList()
            : [];
        var resumenes = await ResumenesAnterioresAsync(db, anteriores, ct, verMotivo);
        var ahora = clock.GetUtcNow();
        return lista.Select((e, idx) =>
        {
            var b = basicos[idx];
            var p = pacs.GetValueOrDefault(e.PacienteId);
            var i = ingresos.GetValueOrDefault(e.Id);
            if (!verMotivo && EsMotivoSensible(i)) b = b with { MotivoConsulta = null };   // IMP-159
            var box = enBoxPor.GetValueOrDefault(e.Id);
            UrgenciasReconciliacionPendienteDto? pendiente = null;
            if (e.EsNn && e.NnReconciliadoEn is null && !EpisodioTransicionValidator.EsTerminal(e.Estado) && LeerSolicitud(e.DatosExtraJson) is { } s)
            {
                var real = pacs.GetValueOrDefault(s.PacienteRealId);
                pendiente = new UrgenciasReconciliacionPendienteDto(s.PacienteRealId, real?.NombreCompleto ?? "",
                    real is null ? null : $"{real.TipoDocumento} {real.NumeroDocumento}", s.Motivo, s.SolicitadoPor, s.SolicitadoEn);
            }
            return new UrgenciasEpisodioDto(b, e.PacienteId, p?.NombreCompleto ?? "", p?.TipoDocumento, p?.NumeroDocumento,
                Edad(p?.FechaNacimiento, ahora), p?.Sexo, p?.Aseguradora,
                IngresoDto(i, e.MotivoConsulta, verCasosSensibles, verMotivo),
                box is null ? null : b.UbicacionActualCodigo, box?.LocationId, box?.Desde,
                pendiente,
                (e.FechaFin ?? ahora) - e.FechaInicio,
                niveles.GetValueOrDefault(e.Id),
                alertasPor.GetValueOrDefault(e.Id),
                atencion.GetValueOrDefault(e.Id)?.MedicoTratanteNombre ?? tratanteAlEgreso.GetValueOrDefault(e.Id),
                atencion.GetValueOrDefault(e.Id)?.HistoriaAbiertaId,
                atencion.GetValueOrDefault(e.Id)?.CodigosActivos ?? [],
                UrgenciasDatosExtra.EgresoDto(e, i, atencion.GetValueOrDefault(e.Id)?.HistoriaAbiertaId, certificantes, usuarios, verReceptores),
                ConResumen(UrgenciasDatosExtra.Reconsulta(UrgenciasDatosExtra.Leer(e.DatosExtraJson), usuarios), resumenes),
                e.UnidadActualId is Guid un && unidadesObs.Contains(un),
                e.Estado == EpisodioEstado.Cancelled ? UrgenciasDatosExtra.DesviadaA(UrgenciasDatosExtra.Leer(e.DatosExtraJson)) : null,
                UrgenciasDatosExtra.DesastreCodigoId(UrgenciasDatosExtra.Leer(e.DatosExtraJson)),
                e.NnReconciliadoEn, esperaCama.GetValueOrDefault(e.Id));
        }).ToList();
    }

    private static UrgenciasReconsultaDto? ConResumen(UrgenciasReconsultaDto? r, IReadOnlyDictionary<Guid, UrgenciasResumenAnteriorDto> resumenes) =>
        r is null ? null : resumenes.TryGetValue(r.EpisodioId, out var res) ? r with { Resumen = res } : r;

    /// <summary>
    /// R-fix H-R-13 (USUARIO 2026-12-07 "Sumarlo a la R-fix"): resumen de solo lectura de los episodios anteriores, con datos
    /// que ya existen (llegada, egreso, nivel final, motivo, egreso y destino, tratante al egreso, codigos, sede). Ni HC ni
    /// diagnosticos. Consultas por lote; el query filter acota al tenant.
    /// </summary>
    /// <summary>S1-fix (menor): marca del codigo cancelado en el resumen de la reconsulta.</summary>
    public const string SufijoCodigoCancelado = " (cancelado)";

    internal static async Task<IReadOnlyDictionary<Guid, UrgenciasResumenAnteriorDto>> ResumenesAnterioresAsync(IApplicationDbContext db,
        IReadOnlyCollection<Guid> ids, CancellationToken ct, bool verMotivo = false)
    {
        if (ids.Count == 0) return new Dictionary<Guid, UrgenciasResumenAnteriorDto>();
        var eps = await db.Episodios.AsNoTracking().Where(e => ids.Contains(e.Id) && e.Tipo == EpisodioTipo.Urgencias)
            .Select(e => new { e.Id, e.FechaFin, e.MotivoConsulta, e.TipoEgreso, e.DestinoEgreso, e.SucursalId }).ToListAsync(ct);
        var llegadas = await db.UrgenciasIngresos.AsNoTracking().Where(i => ids.Contains(i.EpisodioId))
            .Select(i => new { i.EpisodioId, i.LlegadaEn, Sensible = i.SospechaViolencia || i.ConductaSuicida }).ToDictionaryAsync(i => i.EpisodioId, ct);
        var niveles = await NivelesVigentesAsync(db, ids, ct);
        var tratantes = await UltimoTratanteAsync(db, ids, ct);
        var codigos = await db.CodigosActivacion.AsNoTracking().Where(c => c.EpisodioId != null && ids.Contains(c.EpisodioId.Value))
            .Select(c => new { EpisodioId = c.EpisodioId!.Value, c.Tipo, c.ActivadoEn, c.CanceladoEn }).ToListAsync(ct);
        var claves = codigos.Select(c => c.Tipo).Distinct().ToList();
        var nombresCodigo = await db.CodigoActivacionTipos.AsNoTracking().Where(t => claves.Contains(t.Codigo)).ToDictionaryAsync(t => t.Codigo, t => t.Nombre, ct);
        var sedeIds = eps.Select(e => e.SucursalId).Distinct().ToList();
        var sedes = await db.Sucursales.AsNoTracking().Where(s => sedeIds.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Nombre, ct);
        return eps.ToDictionary(e => e.Id, e =>
        {
            var n = niveles.GetValueOrDefault(e.Id);
            var ing = llegadas.GetValueOrDefault(e.Id);
            var reservado = !verMotivo && ing?.Sensible == true && e.MotivoConsulta is not null;   // IMP-159
            return new UrgenciasResumenAnteriorDto(ing?.LlegadaEn, e.FechaFin, n?.NivelFinal, n?.Nombre, n?.Color, reservado ? null : e.MotivoConsulta,
                e.TipoEgreso, e.DestinoEgreso, tratantes.GetValueOrDefault(e.Id),
                // S1-fix (menor, Q-S1F-3): el cancelado se lista marcado, no se omite (trazabilidad).
                codigos.Where(c => c.EpisodioId == e.Id).OrderBy(c => c.ActivadoEn)
                    .Select(c => (nombresCodigo.GetValueOrDefault(c.Tipo) ?? c.Tipo) + (c.CanceladoEn is null ? "" : SufijoCodigoCancelado)).ToList(),
                sedes.GetValueOrDefault(e.SucursalId), reservado);
        });
    }

    /// <summary>
    /// R-fix H-R-2: ultimo MedicoTratante de cada episodio (con o sin Hasta), por lote. Solo para mostrar; el ruteo de la
    /// alerta de reconsulta (G11) usa su propia consulta.
    /// </summary>
    internal static async Task<Dictionary<Guid, string>> UltimoTratanteAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var filas = await (from p in db.EpisodioParticipantes.AsNoTracking()
                           join pr in db.Profesionales.AsNoTracking() on p.ProfesionalId equals pr.Id
                           where ids.Contains(p.EpisodioId) && p.Rol == ParticipanteRol.MedicoTratante
                           select new { p.EpisodioId, pr.NombreCompleto, p.Desde }).ToListAsync(ct);
        return filas.GroupBy(f => f.EpisodioId).ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.Desde).First().NombreCompleto);
    }

    /// <summary>Ola 5A (item 11): medico tratante vigente, HC abierta del episodio y codigos activos, por lote (sin N+1).</summary>
    internal sealed record AtencionResumen(Guid? MedicoTratanteId, string? MedicoTratanteNombre, Guid? HistoriaAbiertaId, IReadOnlyList<string> CodigosActivos,
        IReadOnlyList<DateTimeOffset>? CodigosActivosDesde = null);

    internal static async Task<Dictionary<Guid, AtencionResumen>> AtencionDeEpisodiosAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> ids,
        CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var medicos = await (from p in db.EpisodioParticipantes.AsNoTracking()
                             join pr in db.Profesionales.AsNoTracking() on p.ProfesionalId equals pr.Id
                             where ids.Contains(p.EpisodioId) && p.Rol == ParticipanteRol.MedicoTratante && p.Hasta == null
                             select new { p.EpisodioId, p.ProfesionalId, pr.NombreCompleto, p.Desde }).ToListAsync(ct);
        var hcs = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.EpisodioId != null && ids.Contains(h.EpisodioId.Value) && h.Estado == HistoriaClinicaEstado.Abierta)
            .Select(h => new { EpisodioId = h.EpisodioId!.Value, h.Id, h.FechaApertura }).ToListAsync(ct);
        var codigos = await db.CodigosActivacion.AsNoTracking()
            .Where(c => c.EpisodioId != null && ids.Contains(c.EpisodioId.Value) && c.CanceladoEn == null && c.CerradoEn == null)
            .Select(c => new { EpisodioId = c.EpisodioId!.Value, c.Tipo, c.ActivadoEn }).ToListAsync(ct);
        return ids.ToDictionary(id => id, id =>
        {
            var m = medicos.Where(x => x.EpisodioId == id).OrderByDescending(x => x.Desde).FirstOrDefault();
            var h = hcs.Where(x => x.EpisodioId == id).OrderByDescending(x => x.FechaApertura).FirstOrDefault();
            var activos = codigos.Where(x => x.EpisodioId == id).OrderBy(x => x.ActivadoEn).ToList();
            return new AtencionResumen(m?.ProfesionalId, m?.NombreCompleto, h?.Id, activos.Select(x => x.Tipo).ToList(),
                activos.Select(x => x.ActivadoEn).ToList());   // R-fix H-R-4
        });
    }

    /// <summary>
    /// Ola 4A: nivel del triaje vigente (ultimo por Secuencia) por lote, con nombre y color de la version del protocolo
    /// (C17). Dos consultas, sin N+1.
    /// </summary>
    internal static async Task<Dictionary<Guid, UrgenciasNivelDto>> NivelesVigentesAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> episodioIds,
        CancellationToken ct)
    {
        if (episodioIds.Count == 0) return new Dictionary<Guid, UrgenciasNivelDto>();
        var filas = await db.Triajes.AsNoTracking().Where(t => episodioIds.Contains(t.EpisodioId))
            .Select(t => new { t.EpisodioId, t.Secuencia, t.NivelFinal, t.OcurridoEn, t.TiempoObjetivoMin, t.EsOverride, t.ProtocoloVersionId,
                t.Tipo, t.RespuestasJson })
            .ToListAsync(ct);
        if (filas.Count == 0) return new Dictionary<Guid, UrgenciasNivelDto>();
        var vigentes = filas.GroupBy(t => t.EpisodioId).Select(g => g.OrderByDescending(t => t.Secuencia).First()).ToList();
        var verIds = vigentes.Select(t => t.ProtocoloVersionId).Distinct().ToList();
        var defs = await db.ProtocolosTriajeVersion.AsNoTracking().Where(p => verIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.DefinicionJson, ct);
        return vigentes.ToDictionary(t => t.EpisodioId, t =>
        {
            var n = ProtocoloDefinicion.NivelDe(defs.GetValueOrDefault(t.ProtocoloVersionId), t.NivelFinal);
            return new UrgenciasNivelDto(t.NivelFinal, n?.Nombre, n?.Color, t.OcurridoEn, t.TiempoObjetivoMin, t.EsOverride,
                TriajeAbreviado.Leer(t.Tipo, t.RespuestasJson));
        });
    }

    /// <summary>IMP-159: marcas que reservan el motivo de consulta (las mismas de la notificacion obligatoria, D33).</summary>
    internal static bool EsMotivoSensible(UrgenciasIngreso? i) => i is not null && (i.SospechaViolencia || i.ConductaSuicida);

    internal static bool Reservado(UrgenciasIngreso? i, string? texto, bool ver) => !ver && texto is not null && EsMotivoSensible(i);
    internal static string? Visible(UrgenciasIngreso? i, string? texto, bool ver) => Reservado(i, texto, ver) ? null : texto;

    /// <summary>IMP-159: de estos episodios, los de urgencias marcados (el motivo de la hospitalizacion se copia de alli).</summary>
    internal static async Task<HashSet<Guid>> SensiblesAsync(IApplicationDbContext db, IEnumerable<Guid?> episodios, CancellationToken ct)
    {
        var ids = episodios.OfType<Guid>().Distinct().ToList();
        return ids.Count == 0 ? [] : (await db.UrgenciasIngresos.AsNoTracking()
            .Where(i => ids.Contains(i.EpisodioId) && (i.SospechaViolencia || i.ConductaSuicida)).Select(i => i.EpisodioId).ToListAsync(ct)).ToHashSet();
    }

    internal static UrgenciasIngresoDto IngresoDto(UrgenciasIngreso? i, string? motivoConsulta, bool verCasosSensibles = false, bool verMotivo = false) => i is null
        ? new UrgenciasIngresoDto(MecanismoLlegada.Espontaneo, null, null, null, null, null, null, null, null, motivoConsulta,
            null, null, null, false, false, null, false, null, false, null, null)
        : new UrgenciasIngresoDto(i.MecanismoLlegada, i.AmbulanciaEmpresa, i.AmbulanciaPlaca, i.InstitucionRemitente, i.NumeroRemision,
            i.PrealertaEn, i.EtaMinutos, Visible(i, i.PrealertaResumen, verMotivo), i.LlegadaEn, Visible(i, motivoConsulta, verMotivo), i.AcompananteNombre, i.AcompananteParentesco,
            i.AcompananteTelefono, i.MenorSinAcompanante, i.PacientePrivadoLibertad, i.CustodiaEntidad, i.SospechaViolencia,
            verCasosSensibles ? i.ViolenciaTipo : null,
            i.ConductaSuicida, i.Circuito, Visible(i, i.Observaciones, verMotivo), Reservado(i, motivoConsulta, verMotivo),
            Reservado(i, i.Observaciones, verMotivo), Reservado(i, i.PrealertaResumen, verMotivo));

    /// <summary>IMP-133: solicitudes de cama abiertas por episodio de urgencias.</summary>
    internal static async Task<Dictionary<Guid, UrgenciasEsperaCamaDto>> EsperaCamaAsync(IApplicationDbContext db, IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return [];
        var filas = await db.SolicitudesIngreso.AsNoTracking()
            .Where(s => s.EpisodioOrigenId != null && ids.Contains(s.EpisodioOrigenId.Value) && (s.Estado == SolicitudEstado.Pendiente || s.Estado == SolicitudEstado.CamaAsignada))
            .Select(s => new { Id = s.EpisodioOrigenId!.Value, s.SolicitadaEn,
                Cama = db.Locations.Where(l => l.Id == s.CamaAsignadaId).Select(l => l.Codigo ?? l.Nombre).FirstOrDefault() }).ToListAsync(ct);
        return filas.GroupBy(f => f.Id).ToDictionary(g => g.Key, g => new UrgenciasEsperaCamaDto(g.First().SolicitadaEn, g.First().Cama));
    }

    internal static int? Edad(DateOnly? nacimiento, DateTimeOffset ahora)
    {
        if (nacimiento is not DateOnly n) return null;
        var hoy = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(ahora, Bogota).DateTime);
        var edad = hoy.Year - n.Year;
        if (hoy < n.AddYears(edad)) edad--;
        return edad < 0 ? null : edad;
    }

    // ---------- helpers ----------

    private Guid Actor() => tenant.UserId is Guid u && u != Guid.Empty ? u : throw new InvalidOperationException("No hay un usuario autenticado.");

    /// <summary>Box de la reserva abierta del episodio (D29), o null.</summary>
    internal static Task<Guid?> ReservaAbiertaAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        db.EpisodioUbicaciones.Where(u => u.EpisodioId == episodioId && u.Hasta == null && u.EsReserva)
            .Select(u => (Guid?)u.LocationId).FirstOrDefaultAsync(ct);

    /// <summary>Sede de la politica: la de la unidad actual del episodio o, sin unidad, la del episodio.</summary>
    internal static async Task<Guid> SedeDelEpisodioAsync(IApplicationDbContext db, Episodio e, CancellationToken ct)
    {
        if (e.UnidadActualId is Guid u && await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == u, ct) is { } unidad
            && await SedeDeAsync(db, unidad, ct) is Guid s)
            return s;
        return e.SucursalId;
    }

    internal static async Task<Episodio> EpisodioUrgenciasAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct)
    {
        var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == episodioId, ct)
            ?? throw new InvalidOperationException("El episodio no existe.");
        if (e.Tipo != EpisodioTipo.Urgencias || !e.Activo) throw new InvalidOperationException("El episodio no es de urgencias.");
        return e;
    }

    /// <summary>P2: la unidad es una Location activa de nivel Unidad, servicio Urgencias, de la sede del comando.</summary>
    private static async Task ValidarUnidadAsync(IApplicationDbContext db, Guid unidadId, Guid sucursalId, CancellationToken ct)
    {
        var u = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadId, ct)
            ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
        if (!u.Activo || u.Nivel != LocationNivel.Unidad || u.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("La ubicacion elegida no es una unidad de urgencias activa.");
        if (await SedeDeAsync(db, u, ct) != sucursalId)
            throw new InvalidOperationException("La unidad de urgencias no pertenece a la sede.");
    }

    /// <summary>El box debe colgar de una unidad de urgencias de la sede del episodio.</summary>
    private static async Task ValidarBoxAsync(IApplicationDbContext db, Guid boxId, Guid sucursalId, CancellationToken ct)
    {
        var box = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == boxId, ct)
            ?? throw new InvalidOperationException("El box no existe.");
        var unidad = await EpisodiosDb.UnidadDeAsync(db, box, ct);
        if (unidad is null || unidad.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("El recurso no pertenece a una unidad de urgencias.");
        if (await SedeDeAsync(db, unidad, ct) != sucursalId)
            throw new InvalidOperationException("El box es de otra sede.");
    }

    /// <summary>SucursalId de la location o del primer ancestro que la tenga (las unidades y boxes heredan la de su Sede).</summary>
    internal static async Task<Guid?> SedeDeAsync(IApplicationDbContext db, Location l, CancellationToken ct)
    {
        var actual = l;
        for (var i = 0; i < 8 && actual is not null; i++)
        {
            if (actual.SucursalId is Guid s) return s;
            if (actual.ParentId is null) return null;
            actual = await db.Locations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == actual.ParentId, ct);
        }
        return null;
    }

    /// <summary>P8: paciente provisional NN-yyyy-nnnnn (consecutivo por tenant y anio, en la transaccion del llamador).</summary>
    private async Task<Guid> CrearPacienteNnAsync(IApplicationDbContext db, Guid tenantId, string? descripcion, CancellationToken ct)
    {
        var anio = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), Bogota).Year;
        var n = await consecutivos.SiguienteAsync(db, $"NN-{anio}", ct);
        var numero = $"NN-{anio}-{n:00000}";
        var desc = Txt(descripcion);
        if (desc is { Length: > 80 }) desc = desc[..80];
        var p = new Paciente
        {
            TenantId = tenantId,
            TipoDocumento = PacienteNn.Tipo,
            NumeroDocumento = numero,
            NombreCompleto = desc is null ? $"NN {numero}" : $"NN {desc}",
        };
        db.Pacientes.Add(p);
        await db.SaveChangesAsync(ct);
        audit.Auditar(db, tenant, "urgencias.nn.crear_provisional", nameof(Paciente), p.Id, null, new { numero }, tenantId);
        return p.Id;
    }

    private static EpisodioTipoIngreso TipoIngresoDe(MecanismoLlegada m) => m switch
    {
        MecanismoLlegada.Remitido => EpisodioTipoIngreso.Referido,
        MecanismoLlegada.TrasladoInterno => EpisodioTipoIngreso.Traslado,
        MecanismoLlegada.NacidoEnLaUnidad => EpisodioTipoIngreso.RecienNacido,
        _ => EpisodioTipoIngreso.Urgencias,
    };

    private static string? Txt(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static string Obligatorio(string? s, int min, string accion)
    {
        var t = Txt(s);
        if (t is null || t.Length < min) throw new InvalidOperationException($"Indica el motivo para {accion} (minimo {min} caracteres).");
        return t;
    }
}
