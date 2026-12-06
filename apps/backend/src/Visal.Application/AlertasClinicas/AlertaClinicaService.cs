using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.AlertasClinicas;

/// <summary>
/// Capa 8 Ola 4A: implementacion del servicio compartido (ver <see cref="IAlertaClinicaService"/>). Contexto corto por
/// operacion; el query filter del contexto acota al tenant. Sin borrado fisico: cerrar es un cambio de estado.
/// </summary>
public sealed class AlertaClinicaService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock) : IAlertaClinicaService
{
    private const int TituloMax = 300;
    private const int DetalleMax = 4000;

    // ---------- crear ----------

    public async Task<AlertaClinicaDto?> CrearSiNoExisteAsync(CrearAlertaCmd cmd, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await CrearSiNoExisteAsync(db, cmd, ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        if (!r.Creada) return null;
        return (await DtosAsync(db, db.AlertasClinicas.AsNoTracking().Where(a => a.Id == r.AlertaId), ct)).Single();
    }

    public async Task<AlertaCreacion> CrearSiNoExisteAsync(IApplicationDbContext db, CrearAlertaCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(cmd);
        var tipo = (cmd.Tipo ?? "").Trim();
        if (tipo.Length == 0) throw new InvalidOperationException("La alerta necesita un tipo.");
        var titulo = (cmd.Titulo ?? "").Trim();
        if (titulo.Length == 0) throw new InvalidOperationException("La alerta necesita un titulo.");
        if (titulo.Length > TituloMax) titulo = titulo[..TituloMax];
        var detalle = string.IsNullOrWhiteSpace(cmd.Detalle) ? null : cmd.Detalle.Trim();
        if (detalle is { Length: > DetalleMax }) detalle = detalle[..DetalleMax];
        var tenantId = tenant.TenantId ?? throw new InvalidOperationException("No hay una entidad activa.");

        // Busca primero lo que la transaccion ya agrego (dos eventos en la misma accion) y luego la BD.
        var local = db.AlertasClinicas.Local.FirstOrDefault(a => a.Estado != AlertaEstado.Cerrada && Misma(a, cmd.Modulo, tipo, cmd));
        if (local is not null) return new AlertaCreacion(local.Id, false);
        var q = db.AlertasClinicas.Where(a => a.Modulo == cmd.Modulo && a.Tipo == tipo && a.Estado != AlertaEstado.Cerrada
            && a.EpisodioId == cmd.EpisodioId && a.ReferenciaId == cmd.ReferenciaId);
        if (cmd.EpisodioId is null) q = q.Where(a => a.UnidadLocationId == cmd.UnidadLocationId);
        var existente = await q.Select(a => a.Id).FirstOrDefaultAsync(ct);
        if (existente != Guid.Empty) return new AlertaCreacion(existente, false);

        var a = new AlertaClinica
        {
            TenantId = tenantId,
            Modulo = cmd.Modulo,
            Tipo = tipo,
            Severidad = cmd.Severidad,
            Titulo = titulo,
            Detalle = detalle,
            EpisodioId = cmd.EpisodioId,
            PacienteId = cmd.PacienteId,
            UnidadLocationId = cmd.UnidadLocationId,
            ReferenciaId = cmd.ReferenciaId,
            ReferenciaTipo = cmd.ReferenciaTipo,
            PayloadJson = string.IsNullOrWhiteSpace(cmd.PayloadJson) ? null : cmd.PayloadJson,
            DestinatarioRol = cmd.DestinatarioRol,
            DestinatarioUsuarioId = cmd.DestinatarioUsuarioId,
            CreadaEn = clock.GetUtcNow(),
            Estado = AlertaEstado.Abierta,
        };
        db.AlertasClinicas.Add(a);
        return new AlertaCreacion(a.Id, true);
    }

    private static bool Misma(AlertaClinica a, AlertaModulo modulo, string tipo, CrearAlertaCmd cmd) =>
        a.Modulo == modulo && a.Tipo == tipo && a.EpisodioId == cmd.EpisodioId && a.ReferenciaId == cmd.ReferenciaId
        && (cmd.EpisodioId is not null || a.UnidadLocationId == cmd.UnidadLocationId);

    // ---------- acuse ----------

    public async Task<AlertaClinicaDto> AcusarAsync(Guid alertaId, Guid usuarioId, string? nota, CancellationToken ct = default)
    {
        if (await AcusarVariosAsync([alertaId], usuarioId, nota, ct) == 0)
            throw new InvalidOperationException("La alerta ya fue acusada o cerrada.");
        using var db = dbFactory.Create();
        return (await DtosAsync(db, db.AlertasClinicas.AsNoTracking().Where(a => a.Id == alertaId), ct)).Single();
    }

    public async Task<int> AcusarVariosAsync(IReadOnlyList<Guid> alertaIds, Guid usuarioId, string? nota, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(alertaIds);
        if (usuarioId == Guid.Empty) throw new InvalidOperationException("No hay un usuario para acusar la alerta.");
        var ids = alertaIds.Distinct().ToList();
        if (ids.Count == 0) return 0;
        var n = string.IsNullOrWhiteSpace(nota) ? null : nota.Trim();
        if (n is { Length: > 2000 }) n = n[..2000];
        using var db = dbFactory.Create();
        var alertas = await db.AlertasClinicas.Where(a => ids.Contains(a.Id)).ToListAsync(ct);
        if (alertas.Count == 0) throw new InvalidOperationException("La alerta no existe.");
        var ahora = clock.GetUtcNow();
        var acusadas = 0;
        foreach (var a in alertas.Where(a => a.Estado is AlertaEstado.Abierta or AlertaEstado.Escalada))
        {
            var antes = a.Estado;
            a.Estado = AlertaEstado.Acusada;
            a.AcusadaPorUsuarioId = usuarioId;
            a.AcusadaEn = ahora;
            a.AcuseNota = n;
            Auditar(db, a, "acusar", new { Estado = antes.ToString() }, new { Estado = a.Estado.ToString(), AcusadaPor = usuarioId }, n);
            acusadas++;
        }
        await db.SaveChangesAsync(ct);
        return acusadas;
    }

    // ---------- escalar ----------

    public async Task<AlertaClinicaDto> EscalarAsync(Guid alertaId, string escaladaA, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (!await EscalarAsync(db, alertaId, escaladaA, null, ct))
            throw new InvalidOperationException("Solo se escala una alerta abierta sin acuse.");
        await db.SaveChangesAsync(ct);
        return (await DtosAsync(db, db.AlertasClinicas.AsNoTracking().Where(a => a.Id == alertaId), ct)).Single();
    }

    public async Task<bool> EscalarAsync(IApplicationDbContext db, Guid alertaId, string escaladaA, Guid? escaladaARolId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var destino = (escaladaA ?? "").Trim();
        if (destino.Length == 0) throw new InvalidOperationException("Indica a quien se escala la alerta.");
        if (destino.Length > 200) destino = destino[..200];
        var a = await db.AlertasClinicas.FirstOrDefaultAsync(x => x.Id == alertaId, ct)
            ?? throw new InvalidOperationException("La alerta no existe.");
        if (a.Estado != AlertaEstado.Abierta) return false;
        a.Estado = AlertaEstado.Escalada;
        a.EscaladaEn = clock.GetUtcNow();
        a.EscaladaA = destino;
        if (escaladaARolId is Guid rol)
        {
            var payload = ParsearObjeto(a.PayloadJson);
            payload["escaladaARolId"] = rol.ToString();
            a.PayloadJson = payload.ToJsonString();
        }
        Auditar(db, a, "escalar", new { Estado = nameof(AlertaEstado.Abierta) }, new { Estado = a.Estado.ToString(), EscaladaA = destino, EscaladaARolId = escaladaARolId }, null);
        return true;
    }

    public async Task<bool> ActualizarPayloadAsync(IApplicationDbContext db, Guid alertaId, string? payloadJson, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var a = await db.AlertasClinicas.FirstOrDefaultAsync(x => x.Id == alertaId, ct)
            ?? throw new InvalidOperationException("La alerta no existe.");
        if (a.Estado == AlertaEstado.Cerrada) return false;
        // Mezcla: las claves nuevas pisan, las demas (p. ej. escaladaARolId) se conservan.
        var actual = ParsearObjeto(a.PayloadJson);
        foreach (var (k, v) in ParsearObjeto(payloadJson)) actual[k] = v?.DeepClone();
        var nuevo = actual.ToJsonString();
        if (string.Equals(a.PayloadJson, nuevo, StringComparison.Ordinal)) return false;
        a.PayloadJson = nuevo;
        Auditar(db, a, "actualizar", null, new { PayloadActualizado = true }, null);
        return true;
    }

    // ---------- cerrar ----------

    public async Task CerrarAsync(Guid alertaId, string? motivo, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var a = await db.AlertasClinicas.FirstOrDefaultAsync(x => x.Id == alertaId, ct)
            ?? throw new InvalidOperationException("La alerta no existe.");
        if (a.Estado == AlertaEstado.Cerrada) return;
        Cerrar(db, a, motivo);
        await db.SaveChangesAsync(ct);
    }

    public async Task CerrarPorEpisodioAsync(Guid episodioId, AlertaModulo? modulo, string? tipo, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        await CerrarPorEpisodioAsync(db, episodioId, modulo, tipo is null ? null : [tipo], null, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> CerrarPorEpisodioAsync(IApplicationDbContext db, Guid episodioId, AlertaModulo? modulo, IReadOnlyCollection<string>? tipos,
        string? motivo, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var q = db.AlertasClinicas.Where(a => a.EpisodioId == episodioId && a.Estado != AlertaEstado.Cerrada);
        if (modulo is AlertaModulo m) q = q.Where(a => a.Modulo == m);
        if (tipos is { Count: > 0 }) q = q.Where(a => tipos.Contains(a.Tipo));
        var vivas = await q.ToListAsync(ct);
        // IMP-94 (Capa 8 Ola 8A, O2 de la 6A): la consulta va a la base, pero devuelve la instancia ya rastreada; una alerta
        // cerrada antes en esta misma transaccion y aun no guardada sigue "abierta" en la base y no se vuelve a cerrar (no se
        // pisa su motivo ni su hora, ni se audita dos veces).
        vivas.RemoveAll(a => a.Estado == AlertaEstado.Cerrada);
        // Tambien las agregadas en esta misma transaccion y aun no guardadas.
        foreach (var l in db.AlertasClinicas.Local.Where(a => a.EpisodioId == episodioId && a.Estado != AlertaEstado.Cerrada
                     && (modulo is null || a.Modulo == modulo) && (tipos is not { Count: > 0 } || tipos.Contains(a.Tipo))))
            if (!vivas.Contains(l)) vivas.Add(l);
        foreach (var a in vivas) Cerrar(db, a, motivo);
        return vivas.Count;
    }

    public async Task<int> CerrarPorReferenciaAsync(IApplicationDbContext db, AlertaModulo modulo, IReadOnlyCollection<Guid> referenciaIds, string? motivo,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(referenciaIds);
        if (referenciaIds.Count == 0) return 0;
        var ids = referenciaIds.Distinct().ToList();
        var vivas = await db.AlertasClinicas.Where(a => a.Modulo == modulo && a.Estado != AlertaEstado.Cerrada
            && a.ReferenciaId != null && ids.Contains(a.ReferenciaId.Value)).ToListAsync(ct);
        vivas.RemoveAll(a => a.Estado == AlertaEstado.Cerrada);   // IMP-94: ya cerrada en memoria en esta transaccion
        foreach (var l in db.AlertasClinicas.Local.Where(a => a.Modulo == modulo && a.Estado != AlertaEstado.Cerrada
                     && a.ReferenciaId is Guid r && ids.Contains(r)))
            if (!vivas.Contains(l)) vivas.Add(l);
        foreach (var a in vivas) Cerrar(db, a, motivo);
        return vivas.Count;
    }

    private void Cerrar(IApplicationDbContext db, AlertaClinica a, string? motivo)
    {
        var m = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        if (m is { Length: > 1000 }) m = m[..1000];
        var antes = a.Estado;
        a.Estado = AlertaEstado.Cerrada;
        a.CerradaEn = clock.GetUtcNow();
        a.CerradaMotivo = m;
        Auditar(db, a, "cerrar", new { Estado = antes.ToString() }, new { Estado = a.Estado.ToString() }, m);
    }

    // ---------- lecturas ----------

    public async Task<IReadOnlyList<AlertaClinicaDto>> ListarAbiertasAsync(AlertaModulo? modulo, Guid? unidadLocationId, Guid? episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.AlertasClinicas.AsNoTracking().Where(a => a.Estado == AlertaEstado.Abierta || a.Estado == AlertaEstado.Escalada);
        if (modulo is AlertaModulo m) q = q.Where(a => a.Modulo == m);
        if (unidadLocationId is Guid u) q = q.Where(a => a.UnidadLocationId == u);
        if (episodioId is Guid e) q = q.Where(a => a.EpisodioId == e);
        return Ordenar(await DtosAsync(db, q, ct));
    }

    public async Task<IReadOnlyList<AlertaClinicaDto>> ListarSinAcuseAsync(TimeSpan antiguedadMinima, CancellationToken ct = default)
    {
        var limite = clock.GetUtcNow() - antiguedadMinima;
        using var db = dbFactory.Create();
        return await DtosAsync(db, db.AlertasClinicas.AsNoTracking()
            .Where(a => a.Estado == AlertaEstado.Abierta && a.CreadaEn <= limite).OrderBy(a => a.CreadaEn), ct);
    }

    public async Task<IReadOnlyList<AlertaClinicaDto>> ListarPorEpisodioAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await DtosAsync(db, db.AlertasClinicas.AsNoTracking().Where(a => a.EpisodioId == episodioId).OrderByDescending(a => a.CreadaEn), ct);
    }

    public async Task<IReadOnlyList<AlertaClinicaDto>> ListarPorRangoAsync(AlertaModulo? modulo, Guid? unidadLocationId, DateTimeOffset desde, DateTimeOffset hasta,
        CancellationToken ct = default)
    {
        var d = desde.ToUniversalTime();
        var h = hasta.ToUniversalTime();
        using var db = dbFactory.Create();
        var q = db.AlertasClinicas.AsNoTracking().Where(a => a.CreadaEn >= d && a.CreadaEn < h);
        if (modulo is AlertaModulo m) q = q.Where(a => a.Modulo == m);
        if (unidadLocationId is Guid u) q = q.Where(a => a.UnidadLocationId == u);
        return await DtosAsync(db, q.OrderBy(a => a.CreadaEn), ct);
    }

    /// <summary>Criticas primero, luego advertencias e informativas; dentro, la mas antigua primero.</summary>
    internal static IReadOnlyList<AlertaClinicaDto> Ordenar(IEnumerable<AlertaClinicaDto> alertas) =>
        alertas.OrderByDescending(a => a.Severidad).ThenBy(a => a.CreadaEn).ToList();

    /// <summary>DTOs con el numero del episodio en una segunda consulta (sin N+1).</summary>
    internal static async Task<IReadOnlyList<AlertaClinicaDto>> DtosAsync(IApplicationDbContext db, IQueryable<AlertaClinica> q, CancellationToken ct)
    {
        var filas = await q.ToListAsync(ct);
        var epIds = filas.Where(a => a.EpisodioId != null).Select(a => a.EpisodioId!.Value).Distinct().ToList();
        var numeros = epIds.Count == 0 ? new Dictionary<Guid, string>()
            : await db.Episodios.AsNoTracking().Where(e => epIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.Numero, ct);
        return filas.Select(a => Dto(a, a.EpisodioId is Guid e ? numeros.GetValueOrDefault(e) : null)).ToList();
    }

    internal static AlertaClinicaDto Dto(AlertaClinica a, string? episodioNumero) => new(a.Id, a.Modulo, a.Tipo, a.Severidad, a.Titulo, a.Detalle,
        a.EpisodioId, episodioNumero, a.PacienteId, a.UnidadLocationId, a.ReferenciaId, a.ReferenciaTipo, a.PayloadJson, a.CreadaEn, a.Estado,
        a.DestinatarioRol, a.DestinatarioUsuarioId, a.AcusadaPorUsuarioId, a.AcusadaEn, a.AcuseNota, a.EscaladaEn, a.EscaladaA, a.CerradaEn, a.CerradaMotivo);

    // ---------- helpers ----------

    /// <summary>Accion de auditoria por modulo: "urgencias.alerta.acusar", "hospitalizacion.alerta.cerrar", ...</summary>
    internal static string Accion(AlertaModulo modulo, string verbo) => $"{modulo.ToString().ToLowerInvariant()}.alerta.{verbo}";

    private void Auditar(IApplicationDbContext db, AlertaClinica a, string verbo, object? antes, object? despues, string? motivo)
    {
        var usuario = tenant.UserId is { } u && u != Guid.Empty ? u : (Guid?)null;
        // Sin PHI: solo tipo, estado e ids; nunca el PayloadJson.
        audit.Write(db, usuario ?? Guid.Empty, Accion(a.Modulo, verbo), nameof(AlertaClinica), a.Id, antes,
            despues is null ? null : new { a.Tipo, a.EpisodioId, Cambio = despues }, a.TenantId, motivo,
            usuario is null ? AuditActorType.System : AuditActorType.Human);
    }

    private static JsonObject ParsearObjeto(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
        try { return JsonNode.Parse(json) as JsonObject ?? new JsonObject(); }
        catch (System.Text.Json.JsonException) { return new JsonObject(); }
    }
}
