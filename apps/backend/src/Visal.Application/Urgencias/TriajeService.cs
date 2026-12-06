using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Episodios;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 4A (doc 3 secciones 3-5, doc 4 secciones 2-3, C4-C8, C11, C18). Una transaccion por accion con las
/// sobrecargas db de la 8.1 (estado y participante); la 8.1 no se modifica (B7). Ninguna constante clinica: niveles,
/// tiempos y cadencias salen del protocolo; orden de niveles, minimos de override y la regla de no aprobado, de la
/// politica de la sede de la unidad.
/// </summary>
public sealed class TriajeService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioService episodios,
    IProtocoloTriajeService protocolos,
    IUrgenciasPolicyService politicas,
    IAlertaClinicaService alertas,
    IAutorizacionTokenService? autorizaciones = null) : ITriajeService
{
    /// <summary>Ola 8B-2 (N5): con OverrideRequiereSegundoUsuario y sin codigo.</summary>
    public const string MsgOverrideSegundoUsuario =
        "La politica de la sede exige que otra persona autorice el cambio de nivel: ingresa el codigo que esa persona genero en Autorizaciones (operacion cambio de nivel de triaje).";
    public const string MotivoReprogramada = "Reprogramada por override";
    /// <summary>8G (cierre de la Ola 8): mensajes del triaje abreviado.</summary>
    public const string MsgAbreviadoSinDesastre = "El triaje abreviado solo se usa con el codigo Desastre activo en la unidad.";
    public const string MsgAbreviadoSoloInicial = "El triaje abreviado solo reemplaza al triaje inicial.";
    public const string MsgAbreviadoProtocolo =
        "El triaje abreviado necesita un protocolo con los niveles 1, 3 y 4 en orden ascendente; usa el triaje completo.";
    public const string MsgAbreviadoOverride = "Un triaje abreviado se corrige con el triaje completo, no con cambio de nivel.";
    public const string MsgAbreviadoPorRegistrar = "El triaje abreviado se registra con su opcion propia.";
    private static readonly TimeSpan ToleranciaReloj = TimeSpan.FromMinutes(1);
    /// <summary>Hora de Colombia fija (UTC-5, sin horario de verano), igual que la UI.</summary>
    private static readonly TimeSpan HoraColombia = TimeSpan.FromHours(-5);
    private const int MotivoAnularMin = 5;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ---------- registrar (inicial / reevaluacion) ----------

    public async Task<TriajeDto> RegistrarAsync(RegistrarTriajeCmd cmd, bool tienePermisoTriaje, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermisoTriaje) throw new InvalidOperationException("Registrar el triaje requiere el permiso urgencias.triaje.");
        if (cmd.Tipo == TriajeTipo.Override) throw new InvalidOperationException("El cambio de nivel se registra con la opcion de override.");
        if (cmd.Tipo == TriajeTipo.Abreviado) throw new InvalidOperationException(MsgAbreviadoPorRegistrar);
        var respuestas = string.IsNullOrWhiteSpace(cmd.RespuestasJson) ? "{}" : cmd.RespuestasJson;

        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var e = await EpisodioAsync(db, cmd.EpisodioId, ct);
        var previos = await db.Triajes.Where(t => t.EpisodioId == e.Id).OrderByDescending(t => t.Secuencia)
            .Select(t => new { t.Id, t.Secuencia, t.OcurridoEn, t.Tipo }).ToListAsync(ct);
        var vigente = previos.FirstOrDefault();
        var sede = await SedeAsync(db, e, ct);
        var politica = await politicas.GetAsync(sede, ct);

        if (cmd.Tipo == TriajeTipo.Inicial)
        {
            if (vigente is not null) throw new InvalidOperationException("El paciente ya tiene triaje: registra una reevaluacion.");
            // F9 (Ola 5A, D46): el critico atendido sin triaje (InProgress sin triaje) registra su inicial despues.
            if (e.Estado is not (EpisodioEstado.Arrived or EpisodioEstado.InProgress)) throw new InvalidOperationException(EstadoNoTriable(e.Estado));
        }
        else
        {
            if (vigente is null) throw new InvalidOperationException("El paciente aun no tiene triaje inicial.");
            // 8G: el triaje completo de un vigente abreviado se admite en atencion aunque la politica no siga reevaluando.
            var permitido = e.Estado == EpisodioEstado.Triaged || (e.Estado == EpisodioEstado.InProgress
                && (politica.SeguirReevaluandoEnAtencion || vigente.Tipo == TriajeTipo.Abreviado));
            if (!permitido) throw new InvalidOperationException(EstadoNoTriable(e.Estado));
        }

        var version = await VersionValidaAsync(db, cmd.ProtocoloVersionId, sede, politica, ct);
        var eval = TriajeRuleEngine.Evaluar(version.DefinicionJson, respuestas, politica.OrdenNivelesAscendente);
        if (eval.CamposFaltantes.Count > 0)
            throw new InvalidOperationException("Faltan campos obligatorios del triaje: " + string.Join(", ", eval.CamposFaltantes) + ".");

        var ahora = clock.GetUtcNow();
        var ocurrido = (cmd.OcurridoEn ?? ahora).ToUniversalTime();
        var ingreso = await db.UrgenciasIngresos.AsNoTracking().FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct);
        ValidarHora(ocurrido, ahora, ingreso?.LlegadaEn, "del triaje");
        if (vigente is not null && ocurrido < vigente.OcurridoEn)
            throw new InvalidOperationException("La hora de la reevaluacion no puede ser anterior al triaje previo.");
        await ValidarProfesionalAsync(db, cmd.ProfesionalId, ct);

        var t = new Triaje
        {
            TenantId = tenantId,
            EpisodioId = e.Id,
            ProtocoloVersionId = version.Id,
            Secuencia = (vigente?.Secuencia ?? 0) + 1,
            TriajePrevioId = vigente?.Id,
            Tipo = cmd.Tipo,
            RespuestasJson = respuestas,
            NivelCalculado = eval.Nivel,
            ReglasDisparadasJson = JsonSerializer.Serialize(eval.Reglas, Json),
            NivelFinal = eval.Nivel,
            ProfesionalId = cmd.ProfesionalId,
            OcurridoEn = ocurrido,
            TiempoObjetivoMin = eval.TiempoObjetivoMin,
            Circuito = eval.Circuito,
            CodigosSugeridosJson = eval.CodigosSugeridos.Count == 0 ? null : JsonSerializer.Serialize(eval.CodigosSugeridos, Json),
        };
        db.Triajes.Add(t);

        // Signos extraidos (doc 5 Ola 4): mapaSignos del protocolo o nombres estandar; EVA 0 cuenta (C11).
        foreach (var (tipo, valor) in ProtocoloDefinicion.ExtraerSignos(version.DefinicionJson, respuestas))
            db.SignosVitales.Add(new SignoVital
            {
                TenantId = tenantId, EpisodioId = e.Id, TriajeId = t.Id, Tipo = tipo, Valor = valor, Unidad = ProtocoloDefinicion.Unidad(tipo)!,
                TomadoEn = ocurrido, Fuente = SignoVitalFuente.Manual, ProfesionalId = cmd.ProfesionalId,
            });

        // La reevaluacion pendiente se cumple con este triaje; una ya vencida queda Vencida pero registra con que se cumplio.
        var abiertas = await db.ReevaluacionesProgramadas.Where(r => r.EpisodioId == e.Id
            && (r.Estado == ReevaluacionEstado.Pendiente || (r.Estado == ReevaluacionEstado.Vencida && r.CumplidaConTriajeId == null))).ToListAsync(ct);
        foreach (var r in abiertas)
        {
            if (r.Estado == ReevaluacionEstado.Pendiente) r.Estado = ReevaluacionEstado.Cumplida;
            r.CumplidaConTriajeId = t.Id;
            r.CumplidaEn = ocurrido;
        }
        // F9: en atencion solo se programa la siguiente reevaluacion si la politica sigue reevaluando.
        if (e.Estado != EpisodioEstado.InProgress || politica.SeguirReevaluandoEnAtencion)
            Programar(db, tenantId, e.Id, t.Id, ocurrido, eval.ReevaluacionCadaMin);
        await UrgenciasAlertas.CerrarAsync(alertas, db, e.Id, "Reevaluacion registrada", ct, UrgenciasAlertaTipos.ReevaluacionVencida,
            UrgenciasAlertaTipos.TriajeCompletoPendiente);

        if (cmd.Tipo == TriajeTipo.Inicial)
        {
            // F9: InProgress no vuelve a Triaged. O1 (Ola 4B): la transicion lleva la hora del triaje (hora de Colombia).
            if (e.Estado == EpisodioEstado.Arrived)
                await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Triaged,
                    $"Triaje inicial (hora del triaje {ocurrido.ToOffset(HoraColombia):HH:mm})"), ct);
            await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, cmd.ProfesionalId, ParticipanteRol.Triador, ocurrido), ct);
        }
        audit.Auditar(db, tenant, cmd.Tipo == TriajeTipo.Inicial ? "urgencias.triaje.registrar" : "urgencias.triaje.reevaluar", nameof(Triaje), t.Id,
            vigente is null ? null : new { TriajePrevioId = vigente.Id },
            new { t.EpisodioId, t.Secuencia, Protocolo = version.Codigo, version.Version, t.NivelCalculado, t.NivelFinal, t.OcurridoEn,
                Reglas = eval.Reglas.Select(r => r.Id).ToList() }, tenantId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await GetAsync(t.Id, ct))!;
    }

    // ---------- override ----------

    public async Task<TriajeDto> OverrideAsync(OverrideTriajeCmd cmd, bool tienePermisoOverride, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermisoOverride) throw new InvalidOperationException("Cambiar el nivel de triaje requiere el permiso urgencias.override.");

        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var e = await EpisodioAsync(db, cmd.EpisodioId, ct);
        var sede = await SedeAsync(db, e, ct);
        var politica = await politicas.GetAsync(sede, ct);
        // N5: con la regla de segundo usuario el codigo es obligatorio; sin el servicio de Autorizaciones, fail-closed.
        var conCodigo = politica.OverrideRequiereSegundoUsuario;
        if (conCodigo && (string.IsNullOrWhiteSpace(cmd.CodigoAutorizacion) || autorizaciones is null))
            throw new InvalidOperationException(MsgOverrideSegundoUsuario);
        var motivo = (cmd.Motivo ?? "").Trim();
        if (motivo.Length < politica.OverrideMinChars)
            throw new InvalidOperationException($"Justifica el cambio de nivel (minimo {politica.OverrideMinChars} caracteres).");
        if (motivo.Length > 2000) throw new InvalidOperationException("La justificacion admite maximo 2000 caracteres.");
        if (e.Estado is not (EpisodioEstado.Triaged or EpisodioEstado.InProgress)) throw new InvalidOperationException(EstadoNoTriable(e.Estado));
        var vigente = await db.Triajes.AsNoTracking().Where(t => t.EpisodioId == e.Id).OrderByDescending(t => t.Secuencia).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El paciente aun no tiene triaje.");
        if (vigente.Tipo == TriajeTipo.Abreviado) throw new InvalidOperationException(MsgAbreviadoOverride);   // Q-8G-3 (a)
        var definicion = await db.ProtocolosTriajeVersion.AsNoTracking().Where(p => p.Id == vigente.ProtocoloVersionId)
            .Select(p => p.DefinicionJson).FirstAsync(ct);
        var nivel = ProtocoloDefinicion.NivelDe(definicion, cmd.NivelFinal)
            ?? throw new InvalidOperationException("El nivel elegido no existe en el protocolo del triaje.");
        if (cmd.NivelFinal == vigente.NivelFinal) throw new InvalidOperationException("El nivel elegido es igual al vigente.");
        await ValidarProfesionalAsync(db, cmd.ProfesionalId, ct);
        var ahora = clock.GetUtcNow();

        var t = new Triaje
        {
            TenantId = tenantId,
            EpisodioId = e.Id,
            ProtocoloVersionId = vigente.ProtocoloVersionId,
            Secuencia = vigente.Secuencia + 1,
            TriajePrevioId = vigente.Id,
            Tipo = TriajeTipo.Override,
            RespuestasJson = vigente.RespuestasJson,          // URG-RN-02: se copian las respuestas
            NivelCalculado = vigente.NivelCalculado,          // y lo que dijo el motor
            ReglasDisparadasJson = vigente.ReglasDisparadasJson,
            NivelFinal = cmd.NivelFinal,
            EsOverride = true,
            OverrideMotivo = motivo,
            OverrideAutorizadoPorUsuarioId = conCodigo ? null : cmd.AutorizadoPorUsuarioId,
            ProfesionalId = cmd.ProfesionalId,
            OcurridoEn = ahora,
            TiempoObjetivoMin = nivel.TiempoObjetivoMin,
            Circuito = nivel.Circuito,
            CodigosSugeridosJson = vigente.CodigosSugeridosJson,
        };
        db.Triajes.Add(t);
        if (conCodigo)
        {
            // N5: el codigo se consume en ESTA transaccion (ref = id del triaje nuevo); quien lo genero es el autorizante.
            var consumidor = tenant.UserId ?? throw new InvalidOperationException("No hay un usuario autenticado.");
            var uso = await autorizaciones!.ConsumirParaOperacionAsync(db, cmd.CodigoAutorizacion!, AutorizacionOperaciones.UrgenciasOverrideTriaje,
                t.Id, $"Cambio de nivel de triaje del episodio {e.Numero}: N{vigente.NivelFinal} a N{cmd.NivelFinal}", consumidor,
                await NombreUsuarioAsync(db, consumidor, ct), ct);
            if (!uso.Ok) throw new InvalidOperationException(uso.Mensaje);
            t.OverrideAutorizadoPorUsuarioId = uso.GeneradoPorUsuarioId;
        }

        // C7: el override no es una reevaluacion clinica: la pendiente se cancela y se reprograma con el NivelFinal.
        var pendientes = await db.ReevaluacionesProgramadas.Where(r => r.EpisodioId == e.Id && r.Estado == ReevaluacionEstado.Pendiente).ToListAsync(ct);
        foreach (var r in pendientes)
        {
            r.Estado = ReevaluacionEstado.Cancelada;
            r.CanceladaMotivo = MotivoReprogramada;
        }
        // O2 (Ola 4B): en atencion solo se reprograma si la politica sigue reevaluando (igual que RegistrarAsync).
        if (e.Estado == EpisodioEstado.Triaged || politica.SeguirReevaluandoEnAtencion)
            Programar(db, tenantId, e.Id, t.Id, ahora, nivel.ReevaluacionCadaMin);

        audit.Auditar(db, tenant, "urgencias.triaje.override", nameof(Triaje), t.Id,
            new { vigente.NivelCalculado, vigente.NivelFinal, TriajePrevioId = vigente.Id },
            new { t.NivelCalculado, t.NivelFinal, Motivo = motivo, t.Secuencia, t.EpisodioId, AutorizadoPor = t.OverrideAutorizadoPorUsuarioId,
                ConCodigo = conCodigo }, tenantId, motivo);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await GetAsync(t.Id, ct))!;
    }

    // ---------- abreviado (8G) ----------

    public async Task<TriajeDto> RegistrarAbreviadoAsync(RegistrarAbreviadoCmd cmd, bool tienePermisoTriaje, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermisoTriaje) throw new InvalidOperationException("Registrar el triaje requiere el permiso urgencias.triaje.");
        if (!Enum.IsDefined(cmd.Color)) throw new InvalidOperationException("Elige el color del triaje abreviado.");
        var nota = string.IsNullOrWhiteSpace(cmd.Nota) ? null : cmd.Nota.Trim();
        if (nota is { Length: > TriajeAbreviado.NotaMax })
            throw new InvalidOperationException($"La nota del triaje abreviado admite maximo {TriajeAbreviado.NotaMax} caracteres.");

        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var e = await EpisodioAsync(db, cmd.EpisodioId, ct);
        // V2: el Desastre activo se busca por la unidad del episodio (query filter del tenant).
        var desastre = e.UnidadActualId is Guid unidad ? await UrgenciasEpisodioService.DesastreActivoAsync(db, unidad, ct) : null;
        if (desastre is not Guid codigoDesastre) throw new InvalidOperationException(MsgAbreviadoSinDesastre);
        if (await db.Triajes.AnyAsync(t => t.EpisodioId == e.Id, ct)) throw new InvalidOperationException(MsgAbreviadoSoloInicial);
        if (e.Estado is not (EpisodioEstado.Arrived or EpisodioEstado.InProgress)) throw new InvalidOperationException(EstadoNoTriable(e.Estado));
        var sede = await SedeAsync(db, e, ct);
        var politica = await politicas.GetAsync(sede, ct);
        var version = await VersionValidaAsync(db, cmd.ProtocoloVersionId, sede, politica, ct);
        // Q-8G-1 (a): el mapeo rojo 1 / amarillo 3 / verde 4 / negro 5 supone orden ascendente y esos niveles en el protocolo.
        if (!politica.OrdenNivelesAscendente || TriajeAbreviado.NivelesRequeridos.Any(n => ProtocoloDefinicion.NivelDe(version.DefinicionJson, n) is null))
            throw new InvalidOperationException(MsgAbreviadoProtocolo);

        var ahora = clock.GetUtcNow();
        var ocurrido = (cmd.OcurridoEn ?? ahora).ToUniversalTime();
        var ingreso = await db.UrgenciasIngresos.AsNoTracking().FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct);
        ValidarHora(ocurrido, ahora, ingreso?.LlegadaEn, "del triaje");
        await ValidarProfesionalAsync(db, cmd.ProfesionalId, ct);

        var nivel = TriajeAbreviado.Nivel(cmd.Color);
        var negro = cmd.Color == ColorAbreviado.Negro;
        var definido = ProtocoloDefinicion.NivelDe(version.DefinicionJson, nivel);
        var t = new Triaje
        {
            TenantId = tenantId,
            EpisodioId = e.Id,
            ProtocoloVersionId = version.Id,
            Secuencia = 1,
            Tipo = TriajeTipo.Abreviado,
            RespuestasJson = TriajeAbreviado.Respuestas(cmd.Color, codigoDesastre, nota),
            NivelCalculado = nivel,
            ReglasDisparadasJson = "[]",
            NivelFinal = nivel,
            ProfesionalId = cmd.ProfesionalId,
            OcurridoEn = ocurrido,
            // Q-C-6: el tiempo objetivo del nivel mapeado; negro sin objetivo (0, y V1: nadie lo compara por ser negro).
            TiempoObjetivoMin = negro ? 0 : definido?.TiempoObjetivoMin ?? 0,
        };
        db.Triajes.Add(t);
        // Q-8G-2 (a): cadencia del nivel mapeado (rojo 0 = no se programa); negro no programa.
        if (!negro && (e.Estado != EpisodioEstado.InProgress || politica.SeguirReevaluandoEnAtencion))
            Programar(db, tenantId, e.Id, t.Id, ocurrido, definido?.ReevaluacionCadaMin ?? 0);
        if (e.Estado == EpisodioEstado.Arrived)
            await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.Triaged,
                $"Triaje abreviado {TriajeAbreviado.Etiqueta(cmd.Color)} (hora del triaje {ocurrido.ToOffset(HoraColombia):HH:mm})"), ct);
        await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, cmd.ProfesionalId, ParticipanteRol.Triador, ocurrido), ct);
        // V6: la auditoria no lleva la nota ni datos del paciente.
        audit.Auditar(db, tenant, "urgencias.triaje.abreviado", nameof(Triaje), t.Id, null,
            new { t.EpisodioId, Color = TriajeAbreviado.Codigo(cmd.Color), t.NivelFinal, CodigoDesastreId = codigoDesastre, t.OcurridoEn,
                Protocolo = version.Codigo, version.Version }, tenantId);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await GetAsync(t.Id, ct))!;
    }

    public async Task<bool> AbreviadoDisponibleAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().Where(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Urgencias && x.Activo)
            .Select(x => new { x.Estado, x.UnidadActualId }).FirstOrDefaultAsync(ct);
        if (e?.UnidadActualId is not Guid unidad || e.Estado is not (EpisodioEstado.Arrived or EpisodioEstado.InProgress)) return false;
        if (await db.Triajes.AnyAsync(t => t.EpisodioId == episodioId, ct)) return false;
        return await UrgenciasEpisodioService.DesastreActivoAsync(db, unidad, ct) is not null;
    }

    // ---------- lecturas ----------

    public async Task<IReadOnlyList<TriajeDto>> ListarPorEpisodioAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await DtosAsync(db, db.Triajes.AsNoTracking().Where(t => t.EpisodioId == episodioId).OrderByDescending(t => t.Secuencia), ct);
    }

    public async Task<TriajeDto?> GetVigenteAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return (await DtosAsync(db, db.Triajes.AsNoTracking().Where(t => t.EpisodioId == episodioId).OrderByDescending(t => t.Secuencia).Take(1), ct))
            .FirstOrDefault();
    }

    private async Task<TriajeDto?> GetAsync(Guid triajeId, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        return (await DtosAsync(db, db.Triajes.AsNoTracking().Where(t => t.Id == triajeId), ct)).FirstOrDefault();
    }

    public async Task<TriajeEvaluacion> PrevisualizarAsync(Guid protocoloVersionId, string respuestasJson, bool tienePermisoTriaje, CancellationToken ct = default)
    {
        if (!tienePermisoTriaje) throw new InvalidOperationException("Ver el nivel calculado requiere el permiso urgencias.triaje.");
        using var db = dbFactory.Create();
        var v = await db.ProtocolosTriajeVersion.AsNoTracking().Where(p => p.Id == protocoloVersionId)
            .Select(p => new { p.DefinicionJson, p.SucursalId }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El protocolo no existe.");
        var politica = v.SucursalId is Guid s ? await politicas.GetAsync(s, ct) : await politicas.GetDelTenantAsync(ct);
        return TriajeRuleEngine.Evaluar(v.DefinicionJson, string.IsNullOrWhiteSpace(respuestasJson) ? "{}" : respuestasJson, politica.OrdenNivelesAscendente);
    }

    public async Task<TriajeEvaluacion> PrevisualizarAsync(Guid episodioId, Guid protocoloVersionId, string respuestasJson, bool tienePermisoTriaje,
        CancellationToken ct = default)
    {
        if (!tienePermisoTriaje) throw new InvalidOperationException("Ver el nivel calculado requiere el permiso urgencias.triaje.");
        var (definicion, politica) = await DefinicionYPoliticaDeUnidadAsync(episodioId, protocoloVersionId, ct);
        return TriajeRuleEngine.Evaluar(definicion, string.IsNullOrWhiteSpace(respuestasJson) ? "{}" : respuestasJson, politica.OrdenNivelesAscendente);
    }

    public async Task<IReadOnlyList<TriajeNivelDto>> NivelesAsync(Guid episodioId, Guid protocoloVersionId, CancellationToken ct = default)
    {
        var (definicion, politica) = await DefinicionYPoliticaDeUnidadAsync(episodioId, protocoloVersionId, ct);
        var niveles = ProtocoloDefinicion.Niveles(definicion)
            .Select(n => new TriajeNivelDto(n.Numero, n.Nombre, n.Color, n.TiempoObjetivoMin, n.ReevaluacionCadaMin, n.Circuito));
        return (politica.OrdenNivelesAscendente ? niveles.OrderBy(n => n.Nivel) : niveles.OrderByDescending(n => n.Nivel)).ToList();
    }

    private async Task<(string Definicion, UrgenciasPolicyDto Politica)> DefinicionYPoliticaDeUnidadAsync(Guid episodioId, Guid protocoloVersionId,
        CancellationToken ct)
    {
        Guid sede;
        string definicion;
        using (var db = dbFactory.Create())
        {
            var e = await EpisodioAsync(db, episodioId, ct);
            sede = await SedeAsync(db, e, ct);
            definicion = await db.ProtocolosTriajeVersion.AsNoTracking().Where(p => p.Id == protocoloVersionId).Select(p => p.DefinicionJson)
                .FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException("El protocolo no existe.");
        }
        return (definicion, await politicas.GetAsync(sede, ct));
    }

    public async Task<IReadOnlyList<ProtocoloTriajeVersionDto>> ProtocolosDisponiblesAsync(Guid episodioId, CancellationToken ct = default)
    {
        Guid sede;
        using (var db = dbFactory.Create())
        {
            var e = await EpisodioAsync(db, episodioId, ct);
            sede = await SedeAsync(db, e, ct);
        }
        var r = new List<ProtocoloTriajeVersionDto>();
        foreach (var pob in Enum.GetValues<PoblacionTriaje>())
        {
            var v = await protocolos.ResolverActivoAsync(sede, pob, ct);
            // Solo la version propia de la poblacion (si cae a General, General ya esta en la lista).
            if (v is not null && v.Poblacion == pob && r.All(x => x.Id != v.Id)) r.Add(v);
        }
        return r;
    }

    // ---------- signos sueltos ----------

    public async Task<IReadOnlyList<SignoVitalDto>> ListarSignosAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await db.SignosVitales.AsNoTracking().Where(s => s.EpisodioId == episodioId)
            .OrderByDescending(s => s.TomadoEn).ThenBy(s => s.Tipo).ToListAsync(ct);
        var profIds = filas.Where(s => s.ProfesionalId != null).Select(s => s.ProfesionalId!.Value).Distinct().ToList();
        var nombres = profIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        return filas.Select(s => new SignoVitalDto(s.Id, s.EpisodioId, s.TriajeId, s.Tipo, s.Valor, s.Unidad, s.TomadoEn, s.Fuente, s.ProfesionalId,
            s.ProfesionalId is Guid p ? nombres.GetValueOrDefault(p) : null, s.Anulado, s.AnuladoMotivo)).ToList();
    }

    public async Task<SignoVitalDto> RegistrarSignoAsync(RegistrarSignoCmd cmd, bool tienePermisoTriaje, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermisoTriaje) throw new InvalidOperationException("Registrar signos vitales requiere el permiso urgencias.triaje.");
        var unidad = ProtocoloDefinicion.Unidad(cmd.Tipo) ?? throw new InvalidOperationException("Elige el tipo de signo vital.");
        if (cmd.Valor < 0) throw new InvalidOperationException("El valor del signo vital no puede ser negativo.");
        using var db = dbFactory.Create();
        var tenantId = EpisodiosDb.Tenant(tenant);
        var e = await EpisodioAsync(db, cmd.EpisodioId, ct);
        if (e.Estado == EpisodioEstado.Planned || EpisodioTransicionValidator.EsTerminal(e.Estado))
            throw new InvalidOperationException("Solo se registran signos de un paciente que llego y sigue en urgencias.");
        var ahora = clock.GetUtcNow();
        var tomado = (cmd.TomadoEn ?? ahora).ToUniversalTime();
        var llegada = await db.UrgenciasIngresos.AsNoTracking().Where(i => i.EpisodioId == e.Id).Select(i => i.LlegadaEn).FirstOrDefaultAsync(ct);
        ValidarHora(tomado, ahora, llegada, "de la toma");
        await ValidarProfesionalAsync(db, cmd.ProfesionalId, ct);
        var s = new SignoVital
        {
            TenantId = tenantId, EpisodioId = e.Id, Tipo = cmd.Tipo, Valor = decimal.Round(cmd.Valor, 2), Unidad = unidad, TomadoEn = tomado,
            Fuente = SignoVitalFuente.Manual, ProfesionalId = cmd.ProfesionalId,
        };
        db.SignosVitales.Add(s);
        audit.Auditar(db, tenant, "urgencias.signo.registrar", nameof(SignoVital), s.Id, null,
            new { s.EpisodioId, Tipo = s.Tipo.ToString(), s.Valor, s.Unidad, s.TomadoEn }, tenantId);
        await db.SaveChangesAsync(ct);
        return (await ListarSignosAsync(e.Id, ct)).First(x => x.Id == s.Id);
    }

    public async Task AnularSignoAsync(Guid signoId, string motivo, bool tienePermisoTriaje, CancellationToken ct = default)
    {
        if (!tienePermisoTriaje) throw new InvalidOperationException("Anular signos vitales requiere el permiso urgencias.triaje.");
        var m = (motivo ?? "").Trim();
        if (m.Length < MotivoAnularMin) throw new InvalidOperationException($"Indica el motivo para anular el signo (minimo {MotivoAnularMin} caracteres).");
        if (m.Length > 1000) m = m[..1000];
        using var db = dbFactory.Create();
        var tenantId = EpisodiosDb.Tenant(tenant);
        var s = await db.SignosVitales.FirstOrDefaultAsync(x => x.Id == signoId, ct) ?? throw new InvalidOperationException("El signo vital no existe.");
        if (s.Anulado) throw new InvalidOperationException("El signo vital ya esta anulado.");
        var e = await EpisodioAsync(db, s.EpisodioId, ct);
        if (EpisodioTransicionValidator.EsTerminal(e.Estado)) throw new InvalidOperationException("El episodio esta cerrado.");
        s.Anulado = true;
        s.AnuladoMotivo = m;
        audit.Auditar(db, tenant, "urgencias.signo.anular", nameof(SignoVital), s.Id, new { Anulado = false, s.Valor },
            new { Anulado = true, s.EpisodioId, Tipo = s.Tipo.ToString() }, tenantId, m);
        await db.SaveChangesAsync(ct);
    }

    // ---------- helpers ----------

    /// <summary>Nombre visible del usuario de plataforma (UsadoPorNombre del codigo); null si no se encuentra.</summary>
    internal static Task<string?> NombreUsuarioAsync(IApplicationDbContext db, Guid platformUserId, CancellationToken ct) =>
        db.PlatformUsers.AsNoTracking().Where(p => p.Id == platformUserId).Select(p => (string?)p.DisplayName).FirstOrDefaultAsync(ct);

    private static void Programar(IApplicationDbContext db, Guid tenantId, Guid episodioId, Guid triajeId, DateTimeOffset desde, int cadaMin)
    {
        if (cadaMin <= 0) return;   // cadencia 0 (p. ej. nivel de reanimacion): no se programa
        db.ReevaluacionesProgramadas.Add(new ReevaluacionProgramada
        {
            TenantId = tenantId, EpisodioId = episodioId, TriajeOrigenId = triajeId, VenceEn = desde.AddMinutes(cadaMin),
            Estado = ReevaluacionEstado.Pendiente,
        });
    }

    /// <summary>C4: la version debe ser la activa que resuelve la sede de la unidad para su poblacion; C5: aprobada o permitida.</summary>
    private async Task<ProtocoloTriajeVersion> VersionValidaAsync(IApplicationDbContext db, Guid versionId, Guid sede, UrgenciasPolicyDto politica,
        CancellationToken ct)
    {
        var v = await db.ProtocolosTriajeVersion.AsNoTracking().FirstOrDefaultAsync(p => p.Id == versionId, ct)
            ?? throw new InvalidOperationException("El protocolo de triaje no existe.");
        if (v.Estado != ProtocoloEstado.Activo) throw new InvalidOperationException("El protocolo de triaje no esta activo.");
        var resuelto = await protocolos.ResolverActivoAsync(sede, v.Poblacion, ct);
        if (resuelto?.Id != v.Id)
            throw new InvalidOperationException("El protocolo elegido no es el vigente de la sede de la unidad para esa poblacion. Recarga el triaje.");
        if (v.AprobadoEn is null && !politica.PermitirProtocoloNoAprobado)
            throw new InvalidOperationException("El protocolo de triaje no esta aprobado y la politica de la sede no permite usarlo.");
        return v;
    }

    private static async Task<Episodio> EpisodioAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct)
    {
        var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == episodioId, ct) ?? throw new InvalidOperationException("El episodio no existe.");
        if (e.Tipo != EpisodioTipo.Urgencias || !e.Activo) throw new InvalidOperationException("El episodio no es de urgencias.");
        return e;
    }

    /// <summary>Sede de la unidad donde esta el paciente (P2a); si no hay unidad, la del episodio.</summary>
    private static Task<Guid> SedeAsync(IApplicationDbContext db, Episodio e, CancellationToken ct) =>
        UrgenciasEpisodioService.SedeDelEpisodioAsync(db, e, ct);

    private static void ValidarHora(DateTimeOffset hora, DateTimeOffset ahora, DateTimeOffset? llegada, string que)
    {
        if (hora > ahora + ToleranciaReloj) throw new InvalidOperationException($"La hora {que} no puede ser futura.");
        if (llegada is DateTimeOffset l && hora < l) throw new InvalidOperationException($"La hora {que} no puede ser anterior a la llegada.");
    }

    private static async Task ValidarProfesionalAsync(IApplicationDbContext db, Guid profesionalId, CancellationToken ct)
    {
        if (profesionalId == Guid.Empty || !await db.Profesionales.AnyAsync(p => p.Id == profesionalId, ct))
            throw new InvalidOperationException("Tu usuario no esta asociado a un profesional de la salud: no puede registrar el triaje.");
    }

    private static string EstadoNoTriable(EpisodioEstado estado) => estado switch
    {
        EpisodioEstado.Planned => "La prealerta aun no llega: registra la llegada antes del triaje.",
        EpisodioEstado.Arrived => "El paciente aun no tiene triaje inicial.",
        EpisodioEstado.InProgress => "El paciente ya esta en atencion medica; la politica no pide seguir reevaluando.",
        _ when EpisodioTransicionValidator.EsTerminal(estado) => "El episodio esta cerrado.",
        _ => "El estado del episodio no permite registrar triaje.",
    };

    /// <summary>DTOs por lote: versiones y profesionales en dos consultas (sin N+1).</summary>
    private static async Task<IReadOnlyList<TriajeDto>> DtosAsync(IApplicationDbContext db, IQueryable<Triaje> q, CancellationToken ct)
    {
        var filas = await q.ToListAsync(ct);
        if (filas.Count == 0) return Array.Empty<TriajeDto>();
        var verIds = filas.Select(t => t.ProtocoloVersionId).Distinct().ToList();
        var versiones = await db.ProtocolosTriajeVersion.AsNoTracking().Where(p => verIds.Contains(p.Id))
            .Select(p => new { p.Id, p.Codigo, p.Version, p.Poblacion, p.DefinicionJson }).ToDictionaryAsync(p => p.Id, ct);
        var profIds = filas.Select(t => t.ProfesionalId).Distinct().ToList();
        var nombres = await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        return filas.Select(t =>
        {
            var v = versiones[t.ProtocoloVersionId];
            var nivel = ProtocoloDefinicion.NivelDe(v.DefinicionJson, t.NivelFinal);
            return new TriajeDto(t.Id, t.EpisodioId, t.ProtocoloVersionId, v.Codigo, v.Version, v.Poblacion, t.Secuencia, t.TriajePrevioId, t.Tipo,
                t.RespuestasJson, t.NivelCalculado, Leer<List<ReglaDisparada>>(t.ReglasDisparadasJson) ?? [], t.NivelFinal, nivel?.Nombre, nivel?.Color,
                t.EsOverride, t.OverrideMotivo, t.OverrideAutorizadoPorUsuarioId, t.ProfesionalId, nombres.GetValueOrDefault(t.ProfesionalId),
                t.OcurridoEn, t.TiempoObjetivoMin, t.Circuito, Leer<List<string>>(t.CodigosSugeridosJson) ?? []);
        }).ToList();
    }

    private static T? Leer<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }
}
