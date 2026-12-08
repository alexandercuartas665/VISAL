using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 5A (doc 4 seccion 3 y 5.6; D28, D35, D40; F6, F8, F10). Saturacion de una unidad de urgencias.
/// Calculo: ocupacion = boxes ocupados / boxes activos (sin Bloqueada ni Mantenimiento en el denominador); en espera =
/// Triaged sin box; nivel sugerido por los umbrales de la politica de la sede. Sin fila vigente = Verde implicito.
/// La subida puede saltar niveles (D40); la bajada es de a un escalon (D28), manual y automatica. Ola 8B-2 (D35, N6): la
/// Negra exige el codigo de Direccion Medica (IMP-34, operacion urgencias.saturacion_negra) generado por otra persona y
/// consumido en la misma transaccion con ref = id del evento nuevo; quien lo genero queda en la fila del codigo y en la
/// auditoria. Q3 (lectura de D28): bajar de Negra a Roja exige urgencias.autorizar_saturacion_negra en el actor. El worker
/// nunca declara ni levanta la Negra, solo alerta la sugerencia.
/// </summary>
public interface ISaturacionService
{
    Task<SaturacionCalculoDto> CalcularAsync(Guid unidadLocationId, CancellationToken ct = default);
    /// <summary>
    /// Declaracion manual (urgencias.saturacion). Motivo obligatorio; acciones libres sin datos de paciente (F8). Ola 8B-2:
    /// Negra con codigoAutorizacion (N6); bajar desde Negra con tienePermisoAutorizarNegra (Q3). usuarioId = quien declara
    /// (consume el codigo; no puede ser quien lo genero). Ola 8D (U15): checklistMarcados = items del checklist institucional
    /// del nivel (politica de la sede) marcados en la pantalla; se guardan con su texto literal junto a las acciones libres.
    /// </summary>
    Task<EventoSaturacionDto> DeclararAsync(Guid unidadLocationId, SaturacionNivel nivel, string? motivo, IReadOnlyList<string>? acciones, Guid usuarioId,
        bool tienePermiso, string? codigoAutorizacion = null, bool tienePermisoAutorizarNegra = false, IReadOnlyList<string>? checklistMarcados = null,
        CancellationToken ct = default);
    /// <summary>Ola 8D (U15): checklist institucional del nivel segun la politica de la sede de la unidad (vacio si no hay).</summary>
    Task<IReadOnlyList<string>> ChecklistAsync(Guid unidadLocationId, SaturacionNivel nivel, CancellationToken ct = default);
    /// <summary>null = sin declaracion (Verde implicito).</summary>
    Task<EventoSaturacionDto?> GetVigenteAsync(Guid unidadLocationId, CancellationToken ct = default);
    /// <summary>Niveles del dia (hora de Colombia) de la unidad, recientes primero, incluido el vigente aunque empezara antes.</summary>
    Task<IReadOnlyList<EventoSaturacionDto>> ListarDelDiaAsync(Guid unidadLocationId, CancellationToken ct = default);
    /// <summary>
    /// S1-fix H-S1-2: alertas de la UNIDAD (sin episodio) creadas en las ultimas 24 h, recientes primero, como mucho
    /// <see cref="SaturacionService.AlertasUnidadTope"/>. Solo lectura: estado, acuse (quien, cuando, nota) y cierre.
    /// </summary>
    Task<IReadOnlyList<AlertaUnidadDto>> ListarAlertasUnidadAsync(Guid unidadLocationId, CancellationToken ct = default);
    /// <summary>
    /// Paso 7 del worker, dentro de la transaccion del llamador: si la politica tiene SaturacionAutomatica, declara el nivel
    /// sugerido (subida hasta Roja, bajada de a un escalon). Con Negra sugerida deja la alerta de sugerencia. Devuelve 1 si declaro.
    /// </summary>
    Task<int> DeclararAutomaticoAsync(IApplicationDbContext db, Guid unidadLocationId, UrgenciasPolicyDto politica, CancellationToken ct = default);
}

public sealed record SaturacionCalculoDto(Guid UnidadLocationId, int BoxesActivos, int BoxesOcupados, decimal OcupacionPct, int PacientesEnEspera,
    SaturacionNivel NivelSugerido, DateTimeOffset CalculadoEn);

public sealed record EventoSaturacionDto(Guid Id, Guid UnidadLocationId, SaturacionNivel Nivel, DateTimeOffset Inicio, DateTimeOffset? Fin,
    decimal OcupacionPctInicio, int PacientesEnEsperaInicio, bool Automatico, Guid? DeclaradoPorUsuarioId, string? Motivo, IReadOnlyList<string> Acciones,
    // R-fix H-R-8 (opcional al final): nombre de quien declaro el nivel (null si fue automatico o no se resolvio).
    string? DeclaradoPorNombre = null);

/// <summary>S1-fix H-S1-2: alerta de unidad con el nombre de quien la acuso (null si no se acuso o no se resolvio).</summary>
public sealed record AlertaUnidadDto(AlertaClinicaDto Alerta, string? AcusadaPorNombre);

public sealed class SaturacionService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IUrgenciasPolicyService politicas,
    IAlertaClinicaService alertas,
    IAutorizacionTokenService? autorizaciones = null) : ISaturacionService
{
    /// <summary>Ola 8B-2 (N6): Negra sin codigo.</summary>
    public const string MsgNegra =
        "Declarar saturacion Negra requiere el codigo de autorizacion de Direccion Medica: pide a Direccion Medica que lo genere en Autorizaciones (operacion saturacion negra) e ingresalo.";
    /// <summary>Ola 8B-2 (Q3): bajar de Negra sin el permiso de Direccion Medica.</summary>
    public const string MsgLevantarNegra =
        "Levantar la saturacion Negra requiere el permiso urgencias.autorizar_saturacion_negra (Direccion Medica).";
    public const int MotivoMin = 5;
    public const int AccionesMax = 20;
    public const int AccionMaxLength = 300;

    public async Task<SaturacionCalculoDto> CalcularAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var unidad = await UnidadAsync(db, unidadLocationId, ct);
        var politica = await PoliticaAsync(db, unidad, ct);
        return await CalcularAsync(db, unidad.Id, politica, ct, clock.GetUtcNow());
    }

    public async Task<IReadOnlyList<string>> ChecklistAsync(Guid unidadLocationId, SaturacionNivel nivel, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var unidad = await UnidadAsync(db, unidadLocationId, ct);
        return (await PoliticaAsync(db, unidad, ct)).ChecklistSaturacion(nivel);
    }

    public async Task<EventoSaturacionDto> DeclararAsync(Guid unidadLocationId, SaturacionNivel nivel, string? motivo, IReadOnlyList<string>? acciones,
        Guid usuarioId, bool tienePermiso, string? codigoAutorizacion = null, bool tienePermisoAutorizarNegra = false,
        IReadOnlyList<string>? checklistMarcados = null, CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException("Declarar la saturacion requiere el permiso urgencias.saturacion.");
        // N6: sin codigo (o sin el servicio de Autorizaciones) la Negra se rechaza, fail-closed.
        if (nivel == SaturacionNivel.Negra && (string.IsNullOrWhiteSpace(codigoAutorizacion) || autorizaciones is null))
            throw new InvalidOperationException(MsgNegra);
        if (!Enum.IsDefined(nivel)) throw new InvalidOperationException("Nivel de saturacion invalido.");
        var m = Txt(motivo);
        if (m is null || m.Length < MotivoMin) throw new InvalidOperationException($"Indica el motivo de la declaracion (minimo {MotivoMin} caracteres).");
        AccionesJson(acciones);   // validacion temprana de las acciones libres (tope y largo)
        Guid id;
        using (var db = dbFactory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var unidad = await UnidadAsync(db, unidadLocationId, ct);
            var politica = await PoliticaAsync(db, unidad, ct);
            // Ola 8D (U15, P6): lo marcado debe ser del checklist del nivel; se guarda con el texto de la politica y cuenta en el tope.
            var marcados = ChecklistMarcados(politica, nivel, checklistMarcados);
            var accionesJson = AccionesJson([.. marcados, .. acciones ?? []]);
            var vigente = await VigenteAsync(db, unidad.Id, ct);
            var actual = vigente?.Nivel ?? SaturacionNivel.Verde;
            if (nivel == actual) throw new InvalidOperationException($"La unidad ya esta en nivel {Nombre(actual)}.");
            // D28: toda bajada es de a un escalon.
            if (nivel < actual && actual - nivel > 1)
                throw new InvalidOperationException($"La saturacion baja de a un escalon: de {Nombre(actual)} pasa a {Nombre(actual - 1)}.");
            // Q3 (D28 "Direccion Medica"): solo quien tiene el permiso de autorizar la Negra la levanta.
            if (actual == SaturacionNivel.Negra && nivel < actual && !tienePermisoAutorizarNegra) throw new InvalidOperationException(MsgLevantarNegra);
            var calculo = await CalcularAsync(db, unidad.Id, politica, ct, clock.GetUtcNow());
            id = await DeclararCoreAsync(db, unidad, vigente, nivel, m, accionesJson, automatico: false, usuarioId, calculo, ct,
                nivel == SaturacionNivel.Negra ? codigoAutorizacion : null, marcados.Count);
            await tx.CommitAsync(ct);
        }
        return (await GetAsync(id, ct))!;
    }

    public async Task<int> DeclararAutomaticoAsync(IApplicationDbContext db, Guid unidadLocationId, UrgenciasPolicyDto politica, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(politica);
        if (!politica.SaturacionAutomatica) return 0;
        var unidad = await UnidadAsync(db, unidadLocationId, ct);
        var calculo = await CalcularAsync(db, unidad.Id, politica, ct, clock.GetUtcNow());
        var vigente = await VigenteAsync(db, unidad.Id, ct);
        var actual = vigente?.Nivel ?? SaturacionNivel.Verde;
        // D28: una Negra solo la levanta quien la autorizo; el calculo automatico no la toca.
        if (actual == SaturacionNivel.Negra) return 0;
        // F10: subida automatica hasta Roja (puede saltar, D40); bajada de a un escalon (D28).
        var objetivo = calculo.NivelSugerido > SaturacionNivel.Roja ? SaturacionNivel.Roja : calculo.NivelSugerido;
        var declarado = 0;
        var vigenteId = vigente?.Id;
        if (objetivo != actual)
        {
            var nuevo = objetivo > actual ? objetivo : actual - 1;
            vigenteId = await DeclararCoreAsync(db, unidad, vigente, nuevo,
                $"Calculo automatico: ocupacion {calculo.OcupacionPct:0.##}%, {calculo.PacientesEnEspera} en espera", null, automatico: true, null, calculo, ct);
            declarado = 1;
        }
        if (calculo.NivelSugerido == SaturacionNivel.Negra)
        {
            // F6/Q7: el worker nunca declara Negra; deja la sugerencia, una por nivel vigente (se cierra al cambiar de nivel).
            await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Urgencias, UrgenciasAlertaTipos.SaturacionCambio, AlertaSeveridad.Critica,
                $"Ocupacion {calculo.OcupacionPct:0.#}% en {unidad.Nombre}: la politica sugiere saturacion Negra",
                "La saturacion Negra la declara Direccion Medica.", null, null, unidad.Id, ReferenciaSugerencia(unidad.Id, vigenteId), nameof(EventoSaturacion),
                JsonSerializer.Serialize(new { sugerido = nameof(SaturacionNivel.Negra), ocupacionPct = calculo.OcupacionPct, enEspera = calculo.PacientesEnEspera }),
                null, null), ct);
        }
        return declarado;
    }

    public async Task<EventoSaturacionDto?> GetVigenteAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var v = await db.EventosSaturacion.AsNoTracking().Where(x => x.UnidadLocationId == unidadLocationId && x.Fin == null)
            .OrderByDescending(x => x.Inicio).FirstOrDefaultAsync(ct);
        if (v is null) return null;
        var nombres = await UrgenciasNombres.UsuariosAsync(db, [v.DeclaradoPorUsuarioId], ct);   // R-fix H-R-8
        return Dto(v) with { DeclaradoPorNombre = v.DeclaradoPorUsuarioId is Guid u ? nombres.GetValueOrDefault(u) : null };
    }

    public async Task<IReadOnlyList<EventoSaturacionDto>> ListarDelDiaAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        var inicio = CodigoActivacionService.InicioDelDia(clock.GetUtcNow());
        using var db = dbFactory.Create();
        var lista = await db.EventosSaturacion.AsNoTracking()
            .Where(x => x.UnidadLocationId == unidadLocationId && (x.Fin == null || x.Fin >= inicio))
            .OrderByDescending(x => x.Inicio).ToListAsync(ct);
        // R-fix H-R-8: quien declaro cada nivel, por lote.
        var nombres = await UrgenciasNombres.UsuariosAsync(db, lista.Select(x => x.DeclaradoPorUsuarioId), ct);
        return lista.Select(x => Dto(x) with { DeclaradoPorNombre = x.DeclaradoPorUsuarioId is Guid u ? nombres.GetValueOrDefault(u) : null }).ToList();
    }

    /// <summary>S1-fix H-S1-2 (W2): tope de filas del historial de alertas de la unidad.</summary>
    public const int AlertasUnidadTope = 50;

    public async Task<IReadOnlyList<AlertaUnidadDto>> ListarAlertasUnidadAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        var desde = clock.GetUtcNow().AddHours(-24);
        using var db = dbFactory.Create();
        // Mismo criterio de "alerta de la unidad" que la banda del tablero: sin episodio y con la unidad (filtro de tenant del contexto).
        var lista = await AlertaClinicaService.DtosAsync(db, db.AlertasClinicas.AsNoTracking()
            .Where(a => a.EpisodioId == null && a.UnidadLocationId == unidadLocationId && a.CreadaEn >= desde)
            .OrderByDescending(a => a.CreadaEn).Take(AlertasUnidadTope), ct);
        var nombres = await UrgenciasNombres.UsuariosAsync(db, lista.Select(a => a.AcusadaPorUsuarioId), ct);
        return lista.OrderByDescending(a => a.CreadaEn)
            .Select(a => new AlertaUnidadDto(a, a.AcusadaPorUsuarioId is Guid u ? nombres.GetValueOrDefault(u) : null)).ToList();
    }

    // ---------- nucleo ----------

    /// <summary>Cierra la vigente (si hay) y abre la nueva en la transaccion del llamador; alerta de unidad y auditoria.</summary>
    private async Task<Guid> DeclararCoreAsync(IApplicationDbContext db, Location unidad, EventoSaturacion? vigente, SaturacionNivel nivel, string? motivo,
        string? accionesJson, bool automatico, Guid? usuarioId, SaturacionCalculoDto calculo, CancellationToken ct, string? codigoNegra = null,
        int checklistMarcados = 0)
    {
        var tenantId = EpisodiosDb.Tenant(tenant);
        var ahora = clock.GetUtcNow();
        var anterior = vigente?.Nivel ?? SaturacionNivel.Verde;
        if (vigente is not null)
        {
            vigente.Fin = ahora;
            await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Urgencias, [vigente.Id, ReferenciaSugerencia(unidad.Id, vigente.Id)],
                $"Nuevo nivel de saturacion: {Nombre(nivel)}", ct);
            // El indice ux_eventos_saturacion_vigente exige cerrar antes de insertar.
            await db.SaveChangesAsync(ct);
        }
        else
            await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Urgencias, [ReferenciaSugerencia(unidad.Id, null)], $"Nuevo nivel de saturacion: {Nombre(nivel)}", ct);
        var evento = new EventoSaturacion
        {
            TenantId = tenantId,
            UnidadLocationId = unidad.Id,
            Nivel = nivel,
            Inicio = ahora,
            OcupacionPctInicio = calculo.OcupacionPct,
            PacientesEnEsperaInicio = calculo.PacientesEnEspera,
            Automatico = automatico,
            DeclaradoPorUsuarioId = usuarioId,
            Motivo = motivo is { Length: > 2000 } ? motivo[..2000] : motivo,
            AccionesJson = accionesJson,
        };
        db.EventosSaturacion.Add(evento);
        Guid? autorizadoPor = null;
        if (codigoNegra is not null)
        {
            // N6: el codigo de Direccion Medica se consume en esta transaccion con ref = id del evento nuevo.
            var consumidor = usuarioId ?? throw new InvalidOperationException("No hay un usuario autenticado.");
            var uso = await autorizaciones!.ConsumirParaOperacionAsync(db, codigoNegra, AutorizacionOperaciones.UrgenciasSaturacionNegra, evento.Id,
                $"Saturacion Negra en {unidad.Nombre}", consumidor, await TriajeService.NombreUsuarioAsync(db, consumidor, ct), ct);
            if (!uso.Ok) throw new InvalidOperationException(uso.Mensaje);
            autorizadoPor = uso.GeneradoPorUsuarioId;
        }
        var severidad = nivel switch
        {
            SaturacionNivel.Roja or SaturacionNivel.Negra => AlertaSeveridad.Critica,
            SaturacionNivel.Amarilla => AlertaSeveridad.Advertencia,
            _ => AlertaSeveridad.Info,
        };
        await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Urgencias, UrgenciasAlertaTipos.SaturacionCambio, severidad,
            $"Saturacion {Nombre(nivel)} en {unidad.Nombre}" + (automatico ? " (calculo automatico)" : ""),
            $"De {Nombre(anterior)} a {Nombre(nivel)}. Ocupacion {calculo.OcupacionPct:0.##}%, {calculo.PacientesEnEspera} en espera.",
            null, null, unidad.Id, evento.Id, nameof(EventoSaturacion),
            JsonSerializer.Serialize(new { nivel = nivel.ToString(), anterior = anterior.ToString(), automatico, ocupacionPct = calculo.OcupacionPct }),
            null, null), ct);
        audit.Auditar(db, tenant, "urgencias.saturacion_declarar", nameof(EventoSaturacion), evento.Id, new { Nivel = anterior.ToString(), VigenteId = vigente?.Id },
            new { Nivel = nivel.ToString(), UnidadLocationId = unidad.Id, Automatico = automatico, calculo.OcupacionPct, calculo.PacientesEnEspera,
                Acciones = accionesJson is null ? 0 : JsonSerializer.Deserialize<List<string>>(accionesJson)!.Count,
                AutorizadoPor = autorizadoPor, LevantaNegra = anterior == SaturacionNivel.Negra && nivel < anterior, ChecklistMarcados = checklistMarcados },
            tenantId, evento.Motivo);
        await db.SaveChangesAsync(ct);
        return evento.Id;
    }

    internal static async Task<SaturacionCalculoDto> CalcularAsync(IApplicationDbContext db, Guid unidadId, UrgenciasPolicyDto politica, CancellationToken ct,
        DateTimeOffset? ahora = null)
    {
        var ocupables = await UrgenciasTableroService.OcupablesDeUnidadAsync(db, unidadId, ct);
        var activos = ocupables.Where(l => l.Estado is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento)).ToList();
        var ids = activos.Select(l => l.Id).ToList();
        // Ocupado = estado Ocupada, o en Aislamiento con un paciente ubicado (la 8.1 conserva Aislamiento al ocupar).
        var conPaciente = ids.Count == 0 ? new List<Guid>()
            : await db.EpisodioUbicaciones.AsNoTracking().Where(u => ids.Contains(u.LocationId) && u.Hasta == null && !u.EsReserva)
                .Select(u => u.LocationId).Distinct().ToListAsync(ct);
        var ocupados = activos.Count(l => l.Estado == LocationEstado.Ocupada || (l.Estado == LocationEstado.Aislamiento && conPaciente.Contains(l.Id)));
        var pct = activos.Count == 0 ? 0m : Math.Round(ocupados * 100m / activos.Count, 2);
        var enEspera = await db.Episodios.AsNoTracking().CountAsync(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.UnidadActualId == unidadId
            && e.Estado == EpisodioEstado.Triaged && e.UbicacionActualId == null, ct);
        var sugerido = pct >= politica.SaturacionNegraPct ? SaturacionNivel.Negra
            : pct >= politica.SaturacionRojaPct ? SaturacionNivel.Roja
            : pct >= politica.SaturacionAmarillaPct ? SaturacionNivel.Amarilla
            : SaturacionNivel.Verde;
        return new SaturacionCalculoDto(unidadId, activos.Count, ocupados, pct, enEspera, sugerido, ahora ?? DateTimeOffset.UtcNow);
    }

    // ---------- helpers ----------

    private async Task<EventoSaturacionDto?> GetAsync(Guid id, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var v = await db.EventosSaturacion.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        return v is null ? null : Dto(v);
    }

    private static Task<EventoSaturacion?> VigenteAsync(IApplicationDbContext db, Guid unidadId, CancellationToken ct) =>
        db.EventosSaturacion.Where(x => x.UnidadLocationId == unidadId && x.Fin == null).OrderByDescending(x => x.Inicio).FirstOrDefaultAsync(ct);

    private static async Task<Location> UnidadAsync(IApplicationDbContext db, Guid unidadId, CancellationToken ct)
    {
        var u = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadId, ct)
            ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
        if (!u.Activo || u.Nivel != LocationNivel.Unidad || u.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("La ubicacion elegida no es una unidad de urgencias activa.");
        return u;
    }

    private async Task<UrgenciasPolicyDto> PoliticaAsync(IApplicationDbContext db, Location unidad, CancellationToken ct) =>
        await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct) is Guid sede ? await politicas.GetAsync(sede, ct) : await politicas.GetDelTenantAsync(ct);

    public static string MsgChecklistFuera(SaturacionNivel nivel) =>
        $"Hay acciones marcadas que no estan en el checklist de {Nombre(nivel)} de la politica de la sede.";

    /// <summary>Ola 8D (U15): items marcados, validados contra el checklist del nivel y con el texto literal de la politica.</summary>
    internal static List<string> ChecklistMarcados(UrgenciasPolicyDto politica, SaturacionNivel nivel, IReadOnlyList<string>? marcados)
    {
        var pedidos = (marcados ?? []).Select(x => x?.Trim()).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (pedidos.Count == 0) return [];
        var checklist = politica.ChecklistSaturacion(nivel);
        if (pedidos.Any(p => !checklist.Contains(p, StringComparer.OrdinalIgnoreCase))) throw new InvalidOperationException(MsgChecklistFuera(nivel));
        return checklist.Where(i => pedidos.Contains(i, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>F8: lista libre de acciones (una por linea en la pantalla); sin datos de paciente. null si no hay.</summary>
    internal static string? AccionesJson(IReadOnlyList<string>? acciones)
    {
        var lista = (acciones ?? []).Select(a => a?.Trim()).Where(a => !string.IsNullOrEmpty(a)).Select(a => a!).ToList();
        if (lista.Count == 0) return null;
        if (lista.Count > AccionesMax) throw new InvalidOperationException($"Registra maximo {AccionesMax} acciones.");
        if (lista.Any(a => a.Length > AccionMaxLength)) throw new InvalidOperationException($"Cada accion admite maximo {AccionMaxLength} caracteres.");
        return JsonSerializer.Serialize(lista);
    }

    /// <summary>ReferenciaId estable de la alerta "la politica sugiere Negra" mientras dure el nivel vigente (idempotencia).</summary>
    public static Guid ReferenciaSugerencia(Guid unidadId, Guid? vigenteId) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes($"{unidadId:N}|{vigenteId?.ToString("N") ?? "verde"}|negra")));

    public static string Nombre(SaturacionNivel n) => n.ToString();

    internal static EventoSaturacionDto Dto(EventoSaturacion v) => new(v.Id, v.UnidadLocationId, v.Nivel, v.Inicio, v.Fin, v.OcupacionPctInicio,
        v.PacientesEnEsperaInicio, v.Automatico, v.DeclaradoPorUsuarioId, v.Motivo,
        string.IsNullOrWhiteSpace(v.AccionesJson) ? [] : (JsonSerializer.Deserialize<List<string>>(v.AccionesJson) ?? []));

    private static string? Txt(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
