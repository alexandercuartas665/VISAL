using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Revision;

/// <summary>
/// Motor del ciclo de revision. Coordinado por transiciones explicitas (ver
/// <see cref="EsTransicionValida"/>) — cualquier accion que no encaje se
/// rechaza con <see cref="InvalidOperationException"/>. La bitacora es la
/// fuente de verdad; la cabecera solo cachea el estado agregado.
///
/// Multi-tenant es implicito por el global query filter del DbContext.
/// </summary>
// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class RevisionClinicaService : IRevisionClinicaService
{
    private readonly IApplicationDbContextFactory _dbFactory;
    private readonly ITenantContext _tenant;
    private readonly TimeProvider _clock;
    private readonly IAuditWriter? _audit;
    private readonly IRdaConsultaBuilderService? _rdaBuilder;

    public RevisionClinicaService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, TimeProvider clock)
    {
        _dbFactory = dbFactory;
        _tenant = tenant;
        _clock = clock;
    }

    /// <summary>
    /// Overload con auditoria opcional (Ola 8 RC8a). El caller que quiera
    /// que las acciones `ActorTipo=Sistema` queden trazadas en el `AuditLog`
    /// general del tenant pasa un <see cref="IAuditWriter"/>. Los tests y
    /// callers que no lo necesiten pueden seguir usando el ctor de 3 args.
    /// </summary>
    public RevisionClinicaService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, TimeProvider clock, IAuditWriter audit)
        : this(dbFactory, tenant, clock)
    {
        _audit = audit;
    }

    /// <summary>
    /// Overload con el builder de RDA Consulta. Cuando esta presente, al APROBAR una
    /// revision (humano o sistema) se genera automaticamente el RDA de la HC y se marca
    /// para envio automatico al IHCE (el worker de reintentos hace el envio). Es
    /// best-effort: un fallo generando el RDA nunca revierte la aprobacion.
    /// </summary>
    public RevisionClinicaService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, TimeProvider clock,
        IAuditWriter audit, IRdaConsultaBuilderService rdaBuilder)
        : this(dbFactory, tenant, clock, audit)
    {
        _rdaBuilder = rdaBuilder;
    }

    public async Task<RevisionClinicaDto> SolicitarAsync(SolicitarRevisionCmd cmd, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var tenantId = RequireTenant();
        // Si ya existe una revision viva para la HC (por UNIQUE index), devolverla
        // sin duplicar el evento SolicitudCreada.
        var existente = await db.RevisionesClinica
            .FirstOrDefaultAsync(x => x.HistoriaClinicaId == cmd.HistoriaClinicaId, ct);
        if (existente is not null)
        {
            return ToDto(existente);
        }

        var now = _clock.GetUtcNow();
        var revision = new RevisionClinica
        {
            TenantId = tenantId,
            HistoriaClinicaId = cmd.HistoriaClinicaId,
            EstadoAgregado = RevisionEstadoAgregado.SinRevisar,
            SolicitadaEn = now,
            SolicitadaPor = cmd.SolicitadaPor,
            UltimaAccionEn = now,
            IteracionActual = 1,
        };
        db.RevisionesClinica.Add(revision);

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.SolicitudCreada,
            Resultado = RevisionResultado.Neutral,
            ActorTipo = cmd.SolicitadaPor.HasValue ? RevisionActorTipo.Humano : RevisionActorTipo.Sistema,
            ActorUsuarioId = cmd.SolicitadaPor,
            Nota = cmd.Nota,
            OcurridoEn = now,
        });

        await db.SaveChangesAsync(ct);
        return ToDto(revision);
    }

    public async Task<RevisionClinicaDto?> GetPorHistoriaAsync(Guid historiaClinicaId, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var r = await db.RevisionesClinica.AsNoTracking()
            .FirstOrDefaultAsync(x => x.HistoriaClinicaId == historiaClinicaId, ct);
        return r is null ? null : ToDto(r);
    }

    public async Task<IReadOnlyList<RevisionEventoDto>> ListarEventosAsync(Guid revisionClinicaId, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var eventos = await db.RevisionClinicaEventos.AsNoTracking()
            .Where(x => x.RevisionClinicaId == revisionClinicaId)
            .OrderBy(x => x.OcurridoEn)
            .ThenBy(x => x.Id)
            .ToListAsync(ct);
        return eventos.Select(ToDto).ToList();
    }

    public async Task<IReadOnlyList<RevisionAgenteLogDto>> ListarAgenteLogsAsync(Guid revisionClinicaId, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        // Incluye los INTENTOS de cierre auditados en Atencion que el profesional decidio corregir
        // (log sin ciclo, misma HC): el revisor ve que dijo el agente antes de la version final.
        var hcId = await db.RevisionesClinica.AsNoTracking()
            .Where(r => r.Id == revisionClinicaId).Select(r => (Guid?)r.HistoriaClinicaId).FirstOrDefaultAsync(ct);
        var logs = await db.RevisionAgenteLogs.AsNoTracking()
            .Where(x => x.RevisionClinicaId == revisionClinicaId
                     || (hcId != null && x.RevisionClinicaId == null && x.HistoriaClinicaId == hcId))
            .OrderByDescending(x => x.CreatedAt)
            .ThenByDescending(x => x.Id)
            .ToListAsync(ct);
        var detalle = await Visal.Application.Revision.Ia.HallazgosIaDetalleStore.PorLogsAsync(
            db.RevisionHallazgosIa, logs.Select(l => l.Id).ToList(), ct);
        return logs.Select(l => new RevisionAgenteLogDto(
            l.Id, l.CreatedAt, l.AgenteCodigo, l.Proveedor, l.Modelo, l.Ok, l.Error,
            l.Resultado, l.Confianza, l.TokensIn, l.TokensOut,
            l.Nota, Visal.Application.Revision.Ia.HallazgosIa.Separar(l.HallazgosJson).Hallazgos,
            l.SystemPrompt, l.ContextoEnviado, l.CamposLegiblesJson, l.ToolsJson, l.RespuestaCruda,
            DeserializarSugerencias(l.SugerenciasJson),
            l.FeedbackUtil, l.FeedbackComentario, l.FeedbackEn, l.RevisionClinicaId is null)
        {
            Observaciones = Visal.Application.Revision.Ia.HallazgosIa.Separar(l.HallazgosJson).Observaciones,
            Detalle = detalle.TryGetValue(l.Id, out var dl) ? dl : Array.Empty<Visal.Application.Revision.Ia.HallazgoIaDetalle>(),
        })
            .ToList();
    }

    private static IReadOnlyList<Visal.Application.Revision.Ia.SugerenciaTexto> DeserializarSugerencias(string? json)
    {
        var res = new List<Visal.Application.Revision.Ia.SugerenciaTexto>();
        if (string.IsNullOrWhiteSpace(json)) { return res; }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            foreach (var it in doc.RootElement.EnumerateArray())
            {
                var campo = it.TryGetProperty("campo", out var c) ? c.GetString() : null;
                var texto = it.TryGetProperty("texto_sugerido", out var t) ? t.GetString() : null;
                if (!string.IsNullOrWhiteSpace(campo) && !string.IsNullOrWhiteSpace(texto))
                {
                    res.Add(new Visal.Application.Revision.Ia.SugerenciaTexto(campo!, texto!));
                }
            }
        }
        catch { /* JSON viejo o corrupto: sin sugerencias */ }
        return res;
    }

    public async Task<RevisionClinicaDto> AsignarRevisorAsync(AsignarRevisorCmd cmd, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        // La asignacion vuelve el estado a EnRevision. Puede llegar desde SinRevisar
        // (revisor humano toma sin pre-revision) o PreRevision (el humano toma tras el
        // veredicto del agente). Un rechazado tambien puede reasignarse — hasta que
        // el profesional autor haga Reenvio, no aplica.
        if (!EsTransicionValida(revision.EstadoAgregado, RevisionEstadoAgregado.EnRevision))
        {
            throw new InvalidOperationException(
                $"Transicion invalida: no se puede asignar revisor desde {revision.EstadoAgregado}.");
        }

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = cmd.Automatica ? RevisionTipoEvento.AsignacionAutomatica : RevisionTipoEvento.AsignacionRevisor,
            Resultado = RevisionResultado.Neutral,
            ActorTipo = cmd.Automatica ? RevisionActorTipo.Sistema : RevisionActorTipo.Humano,
            ActorUsuarioId = cmd.Automatica ? null : cmd.RevisorUsuarioId,
            Nota = cmd.Nota,
            OcurridoEn = now,
        });

        revision.EstadoAgregado = RevisionEstadoAgregado.EnRevision;
        revision.UltimaAccionEn = now;

        await db.SaveChangesAsync(ct);
        return ToDto(revision);
    }

    public async Task<RevisionClinicaDto> RegistrarVeredictoAgenteAsync(VeredictoAgenteCmd cmd, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        // El agente puede opinar en cualquier momento antes de un terminal.
        // Nunca cambia EstadoAgregado. Solo actualiza EstadoAgente. Si es la
        // primera opinion sobre un ciclo aun SinRevisar, adelanta el chip a PreRevision.
        if (revision.EstadoAgregado is RevisionEstadoAgregado.ArchivadaOk or RevisionEstadoAgregado.Inactivada)
        {
            throw new InvalidOperationException("Ciclo terminado: el agente no puede opinar sobre revisiones cerradas.");
        }

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.PreRevisionAgente,
            Resultado = cmd.Resultado,
            ActorTipo = RevisionActorTipo.Agente,
            ActorAgenteCodigo = cmd.AgenteCodigo,
            Nota = cmd.Nota,
            PayloadJson = cmd.PayloadJson,
            OcurridoEn = now,
        });

        revision.EstadoAgente = cmd.Resultado;
        if (revision.EstadoAgregado == RevisionEstadoAgregado.SinRevisar)
        {
            revision.EstadoAgregado = RevisionEstadoAgregado.PreRevision;
        }
        revision.UltimaAccionEn = now;

        await db.SaveChangesAsync(ct);
        return ToDto(revision);
    }

    public async Task<RevisionClinicaDto> AprobarAsync(AprobarCmd cmd, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        if (!EsTransicionValida(revision.EstadoAgregado, RevisionEstadoAgregado.Aprobada))
        {
            throw new InvalidOperationException(
                $"Transicion invalida: no se puede aprobar desde {revision.EstadoAgregado}.");
        }

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.Aprobado,
            Resultado = RevisionResultado.Aprobado,
            ActorTipo = RevisionActorTipo.Humano,
            ActorUsuarioId = cmd.RevisorUsuarioId,
            Nota = cmd.Nota,
            OcurridoEn = now,
        });

        revision.EstadoAgregado = RevisionEstadoAgregado.Aprobada;
        revision.UltimaAccionEn = now;

        await db.SaveChangesAsync(ct);
        await GenerarRdaConsultaBestEffortAsync(revision.HistoriaClinicaId, cmd.RevisorUsuarioId, ct);
        return ToDto(revision);
    }

    public async Task<RevisionClinicaDto> AprobarPorSistemaAsync(AprobarPorSistemaCmd cmd, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        // La adopcion automatica ocurre justo despues del veredicto del agente, cuando la revision
        // esta en PreRevision (o SinRevisar). Antes solo se aceptaba EnRevision (regla de la
        // aprobacion HUMANA) y la adopcion fallaba siempre en silencio. Se permite desde esos
        // estados solo para el sistema; la aprobacion humana sigue exigiendo EnRevision.
        var desdeAgente = revision.EstadoAgregado is RevisionEstadoAgregado.PreRevision or RevisionEstadoAgregado.SinRevisar;
        if (!desdeAgente && !EsTransicionValida(revision.EstadoAgregado, RevisionEstadoAgregado.Aprobada))
        {
            throw new InvalidOperationException(
                $"Transicion invalida: no se puede aprobar por sistema desde {revision.EstadoAgregado}.");
        }

        var payload = new
        {
            adopcion = "automatica",
            agente = cmd.AgenteCodigo,
            confianza = cmd.Confianza,
            umbral = cmd.UmbralConfianza,
        };
        var payloadJson = System.Text.Json.JsonSerializer.Serialize(payload);

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.Aprobado,
            Resultado = RevisionResultado.Aprobado,
            ActorTipo = RevisionActorTipo.Sistema,
            ActorAgenteCodigo = cmd.AgenteCodigo,
            Nota = cmd.Nota,
            PayloadJson = payloadJson,
            OcurridoEn = now,
        });

        revision.EstadoAgregado = RevisionEstadoAgregado.Aprobada;
        revision.UltimaAccionEn = now;

        // Ola 8 RC8a — traza en el AuditLog general del tenant para que las adopciones
        // automaticas aparezcan en el panel de auditoria SuperAdmin/Owner junto a las
        // acciones humanas. Guid.Empty como actorUserId porque no hay usuario humano.
        _audit?.Write(
            db,
            actorUserId: Guid.Empty,
            actionName: "revision.aprobado-sistema",
            entityName: nameof(RevisionClinica),
            entityId: revision.Id,
            previousValue: null,
            newValue: payload,
            tenantId: tenantId,
            actorType: AuditActorType.System);

        await db.SaveChangesAsync(ct);
        await GenerarRdaConsultaBestEffortAsync(revision.HistoriaClinicaId, Guid.Empty, ct);
        return ToDto(revision);
    }

    /// <summary>
    /// Genera el RDA Consulta de la HC recien aprobada y lo marca para envio automatico
    /// al IHCE. Best-effort: cualquier fallo (sin builder inyectado, HC sin datos,
    /// credenciales faltantes) se traga para no afectar la aprobacion, que ya persistio.
    /// La generacion es idempotente por hash, asi que reaprobar no duplica.
    /// </summary>
    private async Task GenerarRdaConsultaBestEffortAsync(Guid historiaClinicaId, Guid actor, CancellationToken ct)
    {
        if (_rdaBuilder is null) { return; }
        try
        {
            await _rdaBuilder.ConstruirAsync(historiaClinicaId, actor, envioAutomatico: true, ct);
        }
        catch
        {
            // Best-effort: la aprobacion no depende de que el RDA se genere. Si falla
            // (HC incompleta, sede sin credencial, etc.) el operador puede generarlo a
            // mano desde la Consola RDA.
        }
    }

    public async Task<RevisionClinicaDto> RechazarAsync(RechazarCmd cmd, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cmd.Motivo))
        {
            throw new ArgumentException("El motivo es obligatorio para rechazar.", nameof(cmd.Motivo));
        }

        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        if (!EsTransicionValida(revision.EstadoAgregado, RevisionEstadoAgregado.Rechazada))
        {
            throw new InvalidOperationException(
                $"Transicion invalida: no se puede rechazar desde {revision.EstadoAgregado}.");
        }

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.Rechazado,
            Resultado = RevisionResultado.Rechazado,
            ActorTipo = RevisionActorTipo.Humano,
            ActorUsuarioId = cmd.RevisorUsuarioId,
            Motivo = cmd.Motivo,
            Nota = cmd.Nota,
            OcurridoEn = now,
        });

        revision.EstadoAgregado = RevisionEstadoAgregado.Rechazada;
        revision.UltimaAccionEn = now;

        await db.SaveChangesAsync(ct);
        return ToDto(revision);
    }

    public async Task<RevisionClinicaDto> ReenviarAsync(ReenviarCmd cmd, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        if (revision.EstadoAgregado != RevisionEstadoAgregado.Rechazada)
        {
            throw new InvalidOperationException(
                $"Transicion invalida: solo se puede reenviar desde Rechazada (esta en {revision.EstadoAgregado}).");
        }

        revision.IteracionActual += 1;

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.Reenvio,
            Resultado = RevisionResultado.Neutral,
            ActorTipo = RevisionActorTipo.Humano,
            ActorUsuarioId = cmd.ProfesionalUsuarioId,
            Nota = cmd.Nota,
            OcurridoEn = now,
        });

        // Vuelve al inicio del ciclo — sin revisar en la iteracion nueva.
        revision.EstadoAgregado = RevisionEstadoAgregado.SinRevisar;
        // El agente debe re-opinar sobre la iteracion nueva; limpiar su veredicto anterior.
        revision.EstadoAgente = null;
        revision.UltimaAccionEn = now;

        await db.SaveChangesAsync(ct);
        return ToDto(revision);
    }

    public async Task<RevisionClinicaDto> ArchivarOkAsync(ArchivarOkCmd cmd, bool tienePermisoFinal, CancellationToken ct = default)
    {
        if (!tienePermisoFinal)
        {
            throw new UnauthorizedAccessException(
                "Se requiere permiso historias.revisar.aprobar_final para archivar.");
        }

        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        if (!EsTransicionValida(revision.EstadoAgregado, RevisionEstadoAgregado.ArchivadaOk))
        {
            throw new InvalidOperationException(
                $"Transicion invalida: no se puede archivar desde {revision.EstadoAgregado}.");
        }

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.ArchivadoOk,
            Resultado = RevisionResultado.Neutral,
            ActorTipo = RevisionActorTipo.Humano,
            ActorUsuarioId = cmd.RevisorUsuarioId,
            Nota = cmd.Nota,
            OcurridoEn = now,
        });

        revision.EstadoAgregado = RevisionEstadoAgregado.ArchivadaOk;
        revision.UltimaAccionEn = now;

        await db.SaveChangesAsync(ct);
        return ToDto(revision);
    }

    public async Task<RevisionClinicaDto> InactivarAsync(InactivarCmd cmd, bool tienePermisoFinal, CancellationToken ct = default)
    {
        if (!tienePermisoFinal)
        {
            throw new UnauthorizedAccessException(
                "Se requiere permiso historias.revisar.aprobar_final para inactivar.");
        }
        if (string.IsNullOrWhiteSpace(cmd.Motivo))
        {
            throw new ArgumentException("El motivo es obligatorio para inactivar.", nameof(cmd.Motivo));
        }

        using var db = _dbFactory.Create();
        var (revision, tenantId, now) = await LoadForMutationAsync(db, cmd.RevisionClinicaId, ct);

        if (!EsTransicionValida(revision.EstadoAgregado, RevisionEstadoAgregado.Inactivada))
        {
            throw new InvalidOperationException(
                $"Transicion invalida: no se puede inactivar desde {revision.EstadoAgregado}.");
        }

        AppendEvento(db, revision, new RevisionClinicaEvento
        {
            TenantId = tenantId,
            Tipo = RevisionTipoEvento.Inactivacion,
            Resultado = RevisionResultado.Neutral,
            ActorTipo = RevisionActorTipo.Humano,
            ActorUsuarioId = cmd.RevisorUsuarioId,
            Motivo = cmd.Motivo,
            OcurridoEn = now,
        });

        revision.EstadoAgregado = RevisionEstadoAgregado.Inactivada;
        revision.UltimaAccionEn = now;

        await db.SaveChangesAsync(ct);
        return ToDto(revision);
    }

    // ---- Internos ----

    /// <summary>
    /// Tabla explicita de transiciones validas del estado agregado.
    /// Consultar §2.b del [[2. Modelo de dominio (revision + bitacora)]].
    /// </summary>
    public static bool EsTransicionValida(RevisionEstadoAgregado from, RevisionEstadoAgregado to)
    {
        // Terminales no dejan salir.
        if (from is RevisionEstadoAgregado.ArchivadaOk or RevisionEstadoAgregado.Inactivada)
        {
            return false;
        }

        return (from, to) switch
        {
            // Un revisor puede entrar en cualquier momento del ciclo pre-terminal.
            (RevisionEstadoAgregado.SinRevisar, RevisionEstadoAgregado.EnRevision) => true,
            (RevisionEstadoAgregado.PreRevision, RevisionEstadoAgregado.EnRevision) => true,
            (RevisionEstadoAgregado.Rechazada, RevisionEstadoAgregado.EnRevision) => true,
            (RevisionEstadoAgregado.EnRevision, RevisionEstadoAgregado.EnRevision) => true,

            // Aprobar / Rechazar solo desde EnRevision.
            (RevisionEstadoAgregado.EnRevision, RevisionEstadoAgregado.Aprobada) => true,
            (RevisionEstadoAgregado.EnRevision, RevisionEstadoAgregado.Rechazada) => true,

            // Terminales solo desde Aprobada (archivar) o cualquier no-terminal (inactivar).
            (RevisionEstadoAgregado.Aprobada, RevisionEstadoAgregado.ArchivadaOk) => true,
            (_, RevisionEstadoAgregado.Inactivada) => true,

            _ => false,
        };
    }

    private Guid RequireTenant()
    {
        if (_tenant.TenantId is not { } t)
        {
            throw new InvalidOperationException("Se requiere TenantId en el contexto para operar el ciclo de revision.");
        }
        return t;
    }

    private async Task<(RevisionClinica revision, Guid tenantId, DateTimeOffset now)> LoadForMutationAsync(
        IApplicationDbContext db, Guid revisionId, CancellationToken ct)
    {
        var tenantId = RequireTenant();
        var revision = await db.RevisionesClinica.FirstOrDefaultAsync(x => x.Id == revisionId, ct)
            ?? throw new InvalidOperationException($"Revision {revisionId} no existe o pertenece a otro tenant.");
        return (revision, tenantId, _clock.GetUtcNow());
    }

    private static void AppendEvento(IApplicationDbContext db, RevisionClinica revision, RevisionClinicaEvento evento)
    {
        evento.RevisionClinicaId = revision.Id;
        evento.Iteracion = revision.IteracionActual;
        db.RevisionClinicaEventos.Add(evento);
    }

    private static RevisionClinicaDto ToDto(RevisionClinica r) => new(
        r.Id, r.TenantId, r.HistoriaClinicaId, r.EstadoAgregado, r.EstadoAgente,
        r.SolicitadaEn, r.SolicitadaPor, r.UltimaAccionEn, r.IteracionActual);

    private static RevisionEventoDto ToDto(RevisionClinicaEvento e) => new(
        e.Id, e.RevisionClinicaId, e.Tipo, e.Resultado, e.ActorTipo, e.ActorUsuarioId,
        e.ActorAgenteCodigo, e.Iteracion, e.Motivo, e.Nota, e.PayloadJson, e.OcurridoEn);
}
