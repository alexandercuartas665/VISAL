using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Episodios;

/// <summary>Utilidades internas compartidas por los servicios de la Fase 8.1.</summary>
internal static class EpisodiosDb
{
    internal const string MensajeRecursoOcupado = "El recurso acaba de ser ocupado por otro usuario. Actualiza el tablero.";

    /// <summary>
    /// Contrato D16: la sobrecarga con db exige una transaccion abierta por el llamador. EF InMemory no
    /// tiene transacciones (CurrentTransaction siempre es null), asi que alli no se exige; el caso real lo
    /// cubren los tests de integracion con Postgres.
    /// </summary>
    internal static void RequerirTransaccion(IApplicationDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (db.Database.CurrentTransaction is null && db.Database.IsRelational())
            throw new InvalidOperationException("Se requiere una transaccion abierta por el llamador.");
    }

    /// <summary>
    /// Auditoria de la fase con el actor del scope: sin usuario (workers como el cierre diario D15) se registra
    /// como Sistema con actor vacio; con usuario, como Humano.
    /// </summary>
    internal static void Auditar(this IAuditWriter audit, IApplicationDbContext db, ITenantContext tenant, string accion,
        string entidad, Guid? entidadId, object? previo, object? nuevo, Guid? tenantId, string? motivo = null)
    {
        var usuario = tenant.UserId is { } u && u != Guid.Empty ? u : (Guid?)null;
        audit.Write(db, usuario ?? Guid.Empty, accion, entidad, entidadId, previo, nuevo, tenantId, motivo,
            usuario is null ? Visal.Domain.Enums.AuditActorType.System : Visal.Domain.Enums.AuditActorType.Human);
    }

    internal static Guid Tenant(ITenantContext tenant) =>
        tenant.TenantId ?? throw new InvalidOperationException("No hay una entidad activa.");

    /// <summary>SELECT ... FOR UPDATE sobre la fila de locations (solo en Postgres; en InMemory es no-op).</summary>
    internal static async Task BloquearLocationAsync(IApplicationDbContext db, Guid locationId, Guid tenantId, CancellationToken ct)
    {
        if (!db.Database.IsRelational()) return;
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM locations WHERE id = {locationId} AND tenant_id = {tenantId} FOR UPDATE", ct);
    }

    /// <summary>true si la excepcion viene de un UNIQUE de Postgres (SqlState 23505).</summary>
    internal static bool EsViolacionUnica(DbUpdateException ex)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            var sqlState = e.GetType().GetProperty("SqlState")?.GetValue(e) as string;
            if (sqlState == "23505") return true;
        }
        return false;
    }

    /// <summary>SaveChanges traduciendo la violacion de R1/R2 al mensaje operativo del doc 4 seccion 3.</summary>
    internal static async Task GuardarAsync(IApplicationDbContext db, CancellationToken ct, string? mensajeUnico = null)
    {
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (EsViolacionUnica(ex))
        {
            throw new InvalidOperationException(mensajeUnico ?? MensajeRecursoOcupado, ex);
        }
    }

    internal static LocationDto ToDto(Location l) => new(l.Id, l.ParentId, l.Nivel, l.Nombre, l.Codigo,
        l.SucursalId, l.Servicio, l.Estado, l.AislamientoTipo, l.SexoCohorte, l.Capacidad, l.EsContingencia,
        l.Orden, l.Activo, l.EstadoDesde, l.EstadoMotivo, l.AtributosJson);

    /// <summary>Sube por el arbol hasta el ancestro de nivel Unidad (o null).</summary>
    internal static async Task<Location?> UnidadDeAsync(IApplicationDbContext db, Location location, CancellationToken ct)
    {
        var actual = location;
        for (var i = 0; i < 8 && actual is not null; i++)
        {
            if (actual.Nivel == LocationNivel.Unidad) return actual;
            if (actual.ParentId is null) return null;
            actual = await db.Locations.FirstOrDefaultAsync(x => x.Id == actual.ParentId, ct);
        }
        return null;
    }

    internal static async Task<EpisodioDto> EpisodioDtoAsync(IApplicationDbContext db, Episodio e, CancellationToken ct,
        bool incluirDatosExtra = false) =>
        (await EpisodioDtosAsync(db, new[] { e }, ct, incluirDatosExtra))[0];

    /// <summary>
    /// Arma los DTO de una lista de episodios con un numero fijo de consultas (pacientes + ubicaciones), sin
    /// N+1 (Fase 8.1 Ola 5): lo usan las listas por paciente, por sede y la ocupacion de una unidad.
    /// Conserva el orden de la lista.
    /// </summary>
    internal static async Task<IReadOnlyList<EpisodioDto>> EpisodioDtosAsync(IApplicationDbContext db, IReadOnlyList<Episodio> lista, CancellationToken ct,
        bool incluirDatosExtra = false)
    {
        if (lista.Count == 0) return Array.Empty<EpisodioDto>();
        var pacIds = lista.Select(e => e.PacienteId).Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking()
            .Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto, p.TipoDocumento, p.NumeroDocumento })
            .ToDictionaryAsync(p => p.Id, ct);
        var locIds = lista.SelectMany(e => new[] { e.UnidadActualId, e.UbicacionActualId })
            .Where(id => id is not null).Select(id => id!.Value).Distinct().ToList();
        var locs = locIds.Count == 0
            ? new Dictionary<Guid, (string Nombre, string Codigo)>()
            : (await db.Locations.AsNoTracking()
                .Where(l => locIds.Contains(l.Id))
                .Select(l => new { l.Id, l.Nombre, l.Codigo })
                .ToListAsync(ct))
                .ToDictionary(l => l.Id, l => (Nombre: l.Nombre, Codigo: l.Codigo ?? l.Nombre));
        return lista.Select(e =>
        {
            var pac = pacs.GetValueOrDefault(e.PacienteId);
            string? unidadNombre = e.UnidadActualId is Guid u && locs.TryGetValue(u, out var lu) ? lu.Nombre : null;
            string? ubicCodigo = e.UbicacionActualId is Guid b && locs.TryGetValue(b, out var lb) ? lb.Codigo : null;
            return ToDto(e, pac?.NombreCompleto ?? "", pac is null ? "" : $"{pac.TipoDocumento} {pac.NumeroDocumento}", unidadNombre, ubicCodigo,
                incluirDatosExtra);
        }).ToList();
    }

    /// <summary>IMP-96 (Capa 8 Ola 8C, U6): sin <paramref name="incluirDatosExtra"/> el DTO lleva "{}" en DatosExtraJson.</summary>
    internal static EpisodioDto ToDto(Episodio e, string pacienteNombre, string pacienteDocumento, string? unidadNombre, string? ubicacionCodigo,
        bool incluirDatosExtra = false) =>
        new(e.Id, e.PacienteId, pacienteNombre, pacienteDocumento, e.Tipo, e.Estado, e.Prioridad, e.SucursalId,
            e.UnidadActualId, unidadNombre, e.UbicacionActualId, ubicacionCodigo, e.FechaInicio, e.FechaFin,
            e.MotivoConsulta, e.TipoIngreso, e.TipoEgreso, e.DestinoEgreso, e.EpisodioPadreId, e.AsignacionId,
            e.Numero, e.EsNn, e.NnTemporalId, incluirDatosExtra ? e.DatosExtraJson : SinDatosExtra);

    internal const string SinDatosExtra = "{}";

    /// <summary>Lee DatosExtraJson.aislamiento ("Contacto", "Gotas", ...) si existe.</summary>
    internal static LocationAislamiento? AislamientoDeEpisodio(Episodio e)
    {
        try
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(string.IsNullOrWhiteSpace(e.DatosExtraJson) ? "{}" : e.DatosExtraJson);
            var v = node?["aislamiento"]?.ToString();
            return Enum.TryParse<LocationAislamiento>(v, ignoreCase: true, out var a) ? a : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Tipos con la regla "un abierto por paciente, tipo y sede" (D14: no aplica a Domiciliario ni ConsultaExterna).</summary>
    internal static bool EsIntrahospitalario(EpisodioTipo tipo) =>
        tipo is not (EpisodioTipo.Domiciliario or EpisodioTipo.ConsultaExterna);
}
