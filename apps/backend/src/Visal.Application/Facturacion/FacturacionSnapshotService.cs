using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Facturacion;

/// <summary>
/// Motor generico de snapshots. Ver <see cref="IFacturacionSnapshotService"/>
/// para el contrato. Los builders por tipo se inyectan como
/// <c>IEnumerable&lt;ISnapshotBuilder&gt;</c>; el servicio elige por
/// <see cref="ISnapshotBuilder.TipoAplicable"/>.
/// </summary>
// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class FacturacionSnapshotService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IEnumerable<ISnapshotBuilder> builders,
    ISnapshotColumnaConfigService columnaConfig,
    Visal.Application.Facturacion.Rips.IRipsJsonBuilder ripsBuilder) : IFacturacionSnapshotService
{
    /// <summary>Tamano de lote para persistir filas del builder. Balance memoria vs. round-trips.</summary>
    private const int BatchSize = 500;

    /// <summary>Longitud minima del motivo de archivado. Fuerza al operador a justificar.</summary>
    private const int MotivoMinLen = 10;

    /// <summary>Serializacion estable — sin escapado unicode innecesario, permite jsonb query luego.</summary>
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<Guid> GenerarAsync(GenerarSnapshotCmd cmd, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }

        var builder = builders.FirstOrDefault(b => b.TipoAplicable == cmd.Tipo)
            ?? throw new InvalidOperationException($"No hay builder registrado para el tipo {cmd.Tipo}.");

        var ahora = DateTimeOffset.UtcNow;
        var nombre = string.IsNullOrWhiteSpace(cmd.Nombre)
            ? $"{cmd.Tipo} - {ahora:yyyy-MM-dd HH:mm:ss}"
            : cmd.Nombre.Trim();

        // El campo estructurado aseguradora_id se hidrata del JSON de filtros
        // para no tener que parsearlo en cada listado / filtro de la UI.
        var aseguradoraId = ExtraerAseguradoraIdDeFiltros(cmd.FiltrosJson);

        var snap = new FacturacionSnapshot
        {
            TenantId = tid,
            Nombre = nombre,
            Tipo = cmd.Tipo,
            AseguradoraId = aseguradoraId,
            FiltrosJson = string.IsNullOrWhiteSpace(cmd.FiltrosJson) ? "{}" : cmd.FiltrosJson,
            Estado = EstadoSnapshot.Ejecutando,
            FechaEjecucionInicio = ahora,
            VersionApp = string.IsNullOrWhiteSpace(cmd.VersionApp) ? null : cmd.VersionApp.Trim(),
            CreatedBy = actor
        };
        db.FacturacionSnapshots.Add(snap);
        await db.SaveChangesAsync(ct);

        var sw = Stopwatch.StartNew();
        try
        {
            var numero = 0;
            var buffer = new List<FacturacionSnapshotFila>(BatchSize);
            await foreach (var fila in builder.ConstruirAsync(snap.FiltrosJson, ct).WithCancellation(ct))
            {
                numero++;
                buffer.Add(new FacturacionSnapshotFila
                {
                    TenantId = tid,
                    SnapshotId = snap.Id,
                    NumeroFila = numero,
                    DatosJson = JsonSerializer.Serialize(fila, JsonOpts)
                });
                if (buffer.Count >= BatchSize)
                {
                    db.FacturacionSnapshotFilas.AddRange(buffer);
                    await db.SaveChangesAsync(ct);
                    buffer.Clear();
                }
            }
            if (buffer.Count > 0)
            {
                db.FacturacionSnapshotFilas.AddRange(buffer);
                await db.SaveChangesAsync(ct);
            }

            sw.Stop();
            // Politica "no basura": snapshots sin filas no se persisten. Evita
            // llenar el listado con combinaciones (EPS x sede) que no facturan.
            // El caller multi-EPS reintenta con otra EPS y esta simplemente no
            // deja rastro.
            if (numero == 0)
            {
                db.FacturacionSnapshots.Remove(snap);
                await db.SaveChangesAsync(ct);
                return Guid.Empty;
            }
            snap.Estado = EstadoSnapshot.Vigente;
            snap.FechaEjecucionFin = DateTimeOffset.UtcNow;
            snap.DuracionMs = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds);
            snap.TotalFilas = numero;
            snap.UpdatedBy = actor;
            await db.SaveChangesAsync(ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            snap.Estado = EstadoSnapshot.Fallido;
            snap.FechaEjecucionFin = DateTimeOffset.UtcNow;
            snap.DuracionMs = (int)Math.Min(int.MaxValue, sw.ElapsedMilliseconds);
            snap.ErrorMensaje = Truncate(ex.Message, 4000);
            snap.UpdatedBy = actor;
            await db.SaveChangesAsync(CancellationToken.None);
        }

        return snap.Id;
    }

    public async Task<CompletarCodigosResultado> CompletarCodigosSnapshotAsync(Guid snapshotId, Guid actor, CancellationToken ct = default)
    {
        const string ColHc = "HC N°";
        const string ColAsig = "Cód. Asignación";
        const string ColDoc = "Identificación";
        const string ColFecha = "Fecha suministro de tecnologia";

        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.FirstOrDefaultAsync(s => s.Id == snapshotId, ct);
        if (snap is null) { return new(false, "Snapshot no encontrado.", 0, 0); }

        var builder = builders.FirstOrDefault(b => b.TipoAplicable == snap.Tipo);
        if (builder is null) { return new(false, $"No hay builder para el tipo {snap.Tipo}.", 0, snap.TotalFilas); }
        if (!builder.Columnas.Contains(ColHc) || !builder.Columnas.Contains(ColAsig))
        {
            return new(false, "Este tipo de snapshot no maneja los codigos HC N° / Cod. Asignacion.", 0, snap.TotalFilas);
        }

        // Reconstruye con los MISMOS filtros -> mismos dicts en el mismo orden que al generar.
        var dicts = new List<IReadOnlyDictionary<string, object?>>();
        await foreach (var d in builder.ConstruirAsync(snap.FiltrosJson, ct).WithCancellation(ct))
        {
            dicts.Add(d);
        }

        var filas = await db.FacturacionSnapshotFilas
            .Where(f => f.SnapshotId == snapshotId)
            .OrderBy(f => f.NumeroFila)
            .ToListAsync(ct);

        if (dicts.Count != filas.Count)
        {
            return new(false,
                $"No se puede reparar con seguridad: la reconstruccion da {dicts.Count} filas y el snapshot tiene {filas.Count}. Los datos cambiaron desde que se genero — hay que regenerarlo.",
                0, filas.Count);
        }

        // Verificacion de alineacion fila por fila: mismo documento y misma fecha de
        // suministro. Cualquier desalineacion aborta sin tocar nada (seguridad).
        for (int i = 0; i < filas.Count; i++)
        {
            using var doc = JsonDocument.Parse(filas[i].DatosJson);
            var docSnap = LeerString(doc.RootElement, ColDoc);
            var fechaSnap = LeerString(doc.RootElement, ColFecha);
            var docNuevo = ValorString(dicts[i], ColDoc);
            var fechaNuevo = ValorString(dicts[i], ColFecha);
            if (!string.Equals(docSnap, docNuevo, StringComparison.Ordinal)
                || !string.Equals(fechaSnap, fechaNuevo, StringComparison.Ordinal))
            {
                return new(false,
                    $"No se puede reparar con seguridad: la fila {filas[i].NumeroFila} no alinea (doc/fecha del snapshot no coincide con la reconstruccion). Los datos cambiaron — hay que regenerar el snapshot.",
                    0, filas.Count);
            }
        }

        // Alineado: escribe los codigos que falten en cada fila (no sobrescribe existentes).
        int reparadas = 0;
        for (int i = 0; i < filas.Count; i++)
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(filas[i].DatosJson) is not System.Text.Json.Nodes.JsonObject node) { continue; }
            var tieneHc = node[ColHc] is System.Text.Json.Nodes.JsonValue vh && vh.TryGetValue<string>(out var sh) && !string.IsNullOrWhiteSpace(sh);
            var tieneAsig = node[ColAsig] is System.Text.Json.Nodes.JsonValue va && va.TryGetValue<string>(out var sa) && !string.IsNullOrWhiteSpace(sa);
            if (tieneHc && tieneAsig) { continue; }

            node[ColHc] = ValorString(dicts[i], ColHc);
            node[ColAsig] = ValorString(dicts[i], ColAsig);
            filas[i].DatosJson = node.ToJsonString(JsonOpts);
            reparadas++;
        }

        if (reparadas > 0)
        {
            snap.UpdatedBy = actor;
            await db.SaveChangesAsync(ct);
        }
        return new(true,
            reparadas > 0 ? $"Listo: {reparadas} de {filas.Count} filas completadas con HC N° y Cod. Asignacion."
                          : "El snapshot ya tenia los codigos en todas sus filas.",
            reparadas, filas.Count);

        static string? LeerString(JsonElement root, string key)
            => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static string? ValorString(IReadOnlyDictionary<string, object?> d, string key)
            => d.TryGetValue(key, out var v) ? v?.ToString() : null;
    }

    public async Task<IReadOnlyList<FacturacionSnapshotDto>> ListarAsync(
        EstadoSnapshot estado,
        TipoSnapshot? tipo = null,
        FiltrosListaSnapshotDto? filtros = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.FacturacionSnapshots.AsNoTracking().Where(x => x.Estado == estado);
        if (tipo is TipoSnapshot t) { q = q.Where(x => x.Tipo == t); }
        if (filtros?.UsuarioId is Guid u) { q = q.Where(x => x.CreatedBy == u); }
        if (filtros?.AseguradoraId is Guid ase) { q = q.Where(x => x.AseguradoraId == ase); }
        // Limites del rango en hora LOCAL de Colombia (UTC-5), no UTC: el usuario filtra
        // por fecha local de generacion; con limites UTC un snapshot generado 19:00-23:59
        // local caeria en el dia siguiente.
        var bogota = TimeSpan.FromHours(-5);
        if (filtros?.FechaInicio is DateOnly fi)
        {
            var d = new DateTimeOffset(fi.ToDateTime(TimeOnly.MinValue), bogota).ToUniversalTime();
            q = q.Where(x => x.CreatedAt >= d);
        }
        if (filtros?.FechaFin is DateOnly ff)
        {
            var d = new DateTimeOffset(ff.ToDateTime(TimeOnly.MaxValue), bogota).ToUniversalTime();
            q = q.Where(x => x.CreatedAt <= d);
        }
        // Lookup en memoria: cargamos los snapshots y luego traducimos
        // AseguradoraId -> Nombre desde un dict prefetched. Evita GroupJoin
        // que EF no traduce limpio (patron heredado del selector).
        var rows = await q.OrderByDescending(x => x.CreatedAt).ToListAsync(ct);
        var asegIds = rows.Where(r => r.AseguradoraId is not null).Select(r => r.AseguradoraId!.Value).Distinct().ToList();
        var aseguradoras = asegIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Aseguradoras.AsNoTracking()
                .Where(a => asegIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, a => a.Nombre, ct);
        // NOMBRE del usuario creador (no el correo) por CreatedBy (platform_user_id).
        var creadorIds = rows.Where(r => r.CreatedBy is not null).Select(r => r.CreatedBy!.Value).Distinct().ToList();
        var creadores = new Dictionary<Guid, string>();
        if (creadorIds.Count > 0)
        {
            var pus = await db.PlatformUsers.AsNoTracking()
                .Where(u => creadorIds.Contains(u.Id))
                .Select(u => new { u.Id, u.DisplayName, u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido, u.Username, u.Email })
                .ToListAsync(ct);
            foreach (var pu in pus)
            {
                creadores[pu.Id] = NombreUsuario(pu.DisplayName, pu.PrimerNombre, pu.SegundoNombre, pu.PrimerApellido, pu.SegundoApellido, pu.Username, pu.Email);
            }
        }
        // SEDE(S) del snapshot: derivadas de FiltrosJson.sucursalIds (las sucursales
        // que se eligieron al generar). Vacio = "Todas". Se resuelven los nombres en
        // bloque desde db.Sucursales (incluye inactivas, por si una sede quedo desactivada).
        var sedeIdsPorRow = rows.ToDictionary(r => r.Id, r => ExtraerSucursalIdsDeFiltros(r.FiltrosJson));
        var allSedeIds = sedeIdsPorRow.Values.SelectMany(x => x).Distinct().ToList();
        var sedeNombres = allSedeIds.Count == 0
            ? new Dictionary<Guid, string>()
            : await db.Sucursales.AsNoTracking()
                .Where(su => allSedeIds.Contains(su.Id))
                .ToDictionaryAsync(su => su.Id, su => su.Nombre, ct);

        // Filtro por sede (derivado, en memoria): pasan los snapshots que incluyen esa
        // sede; los de "Todas" (sin sucursales) cubren cualquier sede y tambien pasan.
        if (filtros?.SucursalId is Guid sedeFiltro)
        {
            rows = rows.Where(r =>
            {
                var ids = sedeIdsPorRow[r.Id];
                return ids.Count == 0 || ids.Contains(sedeFiltro);
            }).ToList();
        }
        return rows.Select(r =>
        {
            var (sedeNom, sedeDet) = DescribirSedes(sedeIdsPorRow[r.Id], sedeNombres);
            // Nombre de aseguradora para el listado: una EPS -> su nombre; snapshot
            // unificado (varias EPS) -> "Varias (N)"; sin EPS parseable -> null ("-").
            string? asegLabel = r.AseguradoraId is Guid ai && aseguradoras.TryGetValue(ai, out var n) ? n : null;
            if (asegLabel is null)
            {
                var multi = ExtraerAseguradoraIdsCountDeFiltros(r.FiltrosJson);
                if (multi > 1) { asegLabel = $"Varias ({multi})"; }
            }
            return Map(
                r,
                asegLabel,
                r.CreatedBy is Guid cb && creadores.TryGetValue(cb, out var em) ? em : null,
                sedeNom, sedeDet);
        }).ToList();
    }

    public async Task<FacturacionSnapshotDetalleDto?> ObtenerAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (snap is null) { return null; }
        var builder = builders.FirstOrDefault(b => b.TipoAplicable == snap.Tipo);
        // El "Ver" muestra las columnas en el MISMO orden configurado por el
        // tenant en "Configurar columnas" (igual que el archivo exportado). Sin
        // config, queda el orden natural del builder.
        var columnasCanonicas = builder?.Columnas ?? Array.Empty<string>();
        var columnas = await columnaConfig.ObtenerOrdenAsync(snap.Tipo, columnasCanonicas, ct);
        string? asegNombre = null;
        if (snap.AseguradoraId is Guid aid)
        {
            asegNombre = await db.Aseguradoras.AsNoTracking()
                .Where(a => a.Id == aid).Select(a => a.Nombre).FirstOrDefaultAsync(ct);
        }
        else
        {
            // Snapshot unificado (varias EPS en uno): rotular "Varias (N)".
            var multi = ExtraerAseguradoraIdsCountDeFiltros(snap.FiltrosJson);
            if (multi > 1) { asegNombre = $"Varias ({multi})"; }
        }
        string? creadoPorNombre = null;
        if (snap.CreatedBy is Guid cb)
        {
            var pu = await db.PlatformUsers.AsNoTracking()
                .Where(u => u.Id == cb)
                .Select(u => new { u.DisplayName, u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido, u.Username, u.Email })
                .FirstOrDefaultAsync(ct);
            if (pu is not null)
            {
                creadoPorNombre = NombreUsuario(pu.DisplayName, pu.PrimerNombre, pu.SegundoNombre, pu.PrimerApellido, pu.SegundoApellido, pu.Username, pu.Email);
            }
        }
        return new FacturacionSnapshotDetalleDto(Map(snap, asegNombre), columnas, snap.FiltrosJson, creadoPorNombre);
    }

    public async Task<PagedResult<IReadOnlyDictionary<string, object?>>> ListarFilasAsync(
        Guid snapshotId,
        int pagina,
        int tamanoPagina,
        string? ordenColumna = null,
        bool ordenDesc = false,
        string? buscar = null,
        IReadOnlyList<FiltroColumna>? filtros = null,
        string? colorFiltro = null,
        string? observacionFiltro = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (pagina < 1) { pagina = 1; }
        if (tamanoPagina < 1) { tamanoPagina = 50; }
        if (tamanoPagina > 500) { tamanoPagina = 500; }

        // Filtros por columna (cascada, AND). Se resuelven server-side con extraccion
        // jsonb (datos_json->>columna ILIKE %valor%). La columna se valida contra el
        // catalogo del builder (whitelist) para poder interpolarla sin riesgo de inyeccion;
        // los valores van parametrizados.
        var filtrosValidos = filtros?
            .Where(f => f is not null && !string.IsNullOrWhiteSpace(f.Columna)
                        && (!string.IsNullOrWhiteSpace(f.Valor) || SnapshotFiltroOperador.SinValor(f.Operador)))
            .ToList() ?? new List<FiltroColumna>();

        IQueryable<FacturacionSnapshotFila> q;
        if (filtrosValidos.Count > 0)
        {
            var tipo = await db.FacturacionSnapshots.AsNoTracking()
                .Where(s => s.Id == snapshotId).Select(s => (TipoSnapshot?)s.Tipo).FirstOrDefaultAsync(ct);
            var builder = tipo is null ? null : builders.FirstOrDefault(b => b.TipoAplicable == tipo.Value);
            var colsValidas = builder?.Columnas.ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>();

            var sql = new StringBuilder("SELECT * FROM facturacion_snapshot_filas WHERE snapshot_id = {0}");
            var vals = new List<object> { snapshotId };
            foreach (var f in filtrosValidos)
            {
                if (!colsValidas.Contains(f.Columna)) { continue; } // ignora columnas desconocidas
                var col = f.Columna.Replace("'", "''");
                // Operadores: contiene, no contiene, igual, distinto, empieza por, mayor/menor
                // (numero o fecha), vacio / no vacio. Ver SnapshotFiltroOperador.
                var cond = SnapshotFiltroOperador.ConstruirCondicion($"(datos_json->>'{col}')", f.Operador, f.Valor, vals);
                if (cond is not null) { sql.Append(" AND ").Append(cond); }
            }
            q = db.FacturacionSnapshotFilas.FromSqlRaw(sql.ToString(), vals.ToArray()).AsNoTracking();
        }
        else
        {
            q = db.FacturacionSnapshotFilas.AsNoTracking().Where(x => x.SnapshotId == snapshotId);
        }

        // Filtro por color de resaltado (componible sobre cualquiera de las dos ramas):
        //   "__sin__" -> filas sin color; un hex -> filas con ese color exacto.
        if (!string.IsNullOrWhiteSpace(colorFiltro))
        {
            if (string.Equals(colorFiltro, "__sin__", StringComparison.Ordinal))
            {
                q = q.Where(x => x.Color == null);
            }
            else
            {
                var cf = colorFiltro.Trim().ToLower();
                q = q.Where(x => x.Color != null && x.Color.ToLower() == cf);
            }
        }

        // Filtro por observacion: "__con__" -> filas con nota; "__sin__" -> sin nota.
        if (!string.IsNullOrWhiteSpace(observacionFiltro))
        {
            if (string.Equals(observacionFiltro, "__sin__", StringComparison.Ordinal))
            {
                q = q.Where(x => x.Observacion == null || x.Observacion == "");
            }
            else // "__con__" (o cualquier otro valor) -> filas con observacion
            {
                q = q.Where(x => x.Observacion != null && x.Observacion != "");
            }
        }

        if (!string.IsNullOrWhiteSpace(buscar))
        {
            var b = buscar.Trim().ToLower();
            // Contains sobre el json crudo. Suficiente para tamanos esperados; los
            // indices gin-jsonb quedan para una fase posterior si hace falta.
            q = q.Where(x => x.DatosJson.ToLower().Contains(b));
        }

        var total = await q.CountAsync(ct);
        var filas = await q.OrderBy(x => x.NumeroFila)
            .Skip((pagina - 1) * tamanoPagina)
            .Take(tamanoPagina)
            .Select(x => new { x.Id, x.DatosJson, x.Color, x.Observacion, x.NumeroFila })
            .ToListAsync(ct);

        // Enriquecemos cada dict con __filaId (para ubicar la fila al editar celdas),
        // __color (marca de resaltado persistente) y __numeroFila (contador de fila
        // 1..N). Claves con doble underscore para no chocar con columnas del builder.
        var items = filas.Select(f =>
        {
            var dict = new Dictionary<string, object?>(Deserializar(f.DatosJson), StringComparer.Ordinal);
            dict["__filaId"] = f.Id;
            dict["__color"] = f.Color;
            dict["__observacion"] = f.Observacion;
            dict["__numeroFila"] = f.NumeroFila;
            return (IReadOnlyDictionary<string, object?>)dict;
        }).ToList();

        // TODO Fase 2/3: ordenar server-side por columna arbitraria (requiere
        // extraer campo del jsonb). Por ahora ordenamos client-side dentro de la
        // pagina actual — util para snapshots pequenos y no bloquea la UI.
        if (!string.IsNullOrWhiteSpace(ordenColumna))
        {
            IEnumerable<IReadOnlyDictionary<string, object?>> ordenados = items.OrderBy(x =>
                x.TryGetValue(ordenColumna, out var v) ? v?.ToString() ?? string.Empty : string.Empty);
            if (ordenDesc) { ordenados = ordenados.Reverse(); }
            items = ordenados.ToList();
        }

        return new PagedResult<IReadOnlyDictionary<string, object?>>(items, total, pagina, tamanoPagina);
    }

    public async Task ArchivarAsync(Guid id, string motivo, Guid actor, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(motivo) || motivo.Trim().Length < MotivoMinLen)
        {
            throw new InvalidOperationException(
                $"El motivo del archivado es obligatorio y debe tener al menos {MotivoMinLen} caracteres.");
        }

        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new InvalidOperationException("Snapshot no encontrado.");

        if (snap.Estado != EstadoSnapshot.Vigente)
        {
            throw new InvalidOperationException(
                $"Solo se pueden archivar snapshots en estado Vigente. Estado actual: {snap.Estado}.");
        }

        snap.Estado = EstadoSnapshot.Archivado;
        snap.MotivoArchivado = motivo.Trim();
        snap.FechaArchivado = DateTimeOffset.UtcNow;
        snap.ArchivadoPor = actor;
        snap.UpdatedBy = actor;
        await db.SaveChangesAsync(ct);
    }

    public async Task FacturarAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new InvalidOperationException("Snapshot no encontrado.");

        if (snap.Estado != EstadoSnapshot.Vigente)
        {
            throw new InvalidOperationException(
                $"Solo se pueden enviar a facturado snapshots en estado Vigente. Estado actual: {snap.Estado}.");
        }

        snap.Estado = EstadoSnapshot.Facturado;
        // Reutilizamos FechaArchivado/ArchivadoPor como "fecha/usuario del cambio de estado"
        // (sirve para archivar y para facturar). Facturar NO exige motivo -> queda null.
        snap.FechaArchivado = DateTimeOffset.UtcNow;
        snap.ArchivadoPor = actor;
        snap.MotivoArchivado = null;
        snap.UpdatedBy = actor;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Nombre legible del usuario para la UI (no el correo): DisplayName,
    /// si no la concatenacion de nombres/apellidos, si no el username, y por ultimo el correo.</summary>
    private static string NombreUsuario(
        string? displayName, string? primerNombre, string? segundoNombre,
        string? primerApellido, string? segundoApellido, string? username, string email)
    {
        if (!string.IsNullOrWhiteSpace(displayName)) { return displayName.Trim(); }
        var full = string.Join(" ", new[] { primerNombre, segundoNombre, primerApellido, segundoApellido }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
        if (!string.IsNullOrWhiteSpace(full)) { return full; }
        if (!string.IsNullOrWhiteSpace(username)) { return username.Trim(); }
        return email;
    }

    public async Task<bool> ActualizarValorCeldaAsync(
        Guid snapshotId,
        Guid filaId,
        string columna,
        string? valorNuevo,
        Guid actor,
        string? motivo = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(columna)) { throw new ArgumentException("Columna requerida.", nameof(columna)); }
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }

        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.FirstOrDefaultAsync(x => x.Id == snapshotId, ct)
            ?? throw new InvalidOperationException("Snapshot no encontrado.");
        if (snap.Estado != EstadoSnapshot.Vigente)
        {
            throw new InvalidOperationException(
                $"Solo se pueden editar celdas de snapshots Vigentes. Estado actual: {snap.Estado}.");
        }

        var fila = await db.FacturacionSnapshotFilas.FirstOrDefaultAsync(
            x => x.Id == filaId && x.SnapshotId == snapshotId, ct)
            ?? throw new InvalidOperationException("Fila no encontrada en el snapshot.");

        // Deserializamos, actualizamos y reserializamos con las mismas opciones
        // que usa el motor de escritura para mantener el formato coherente.
        var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(fila.DatosJson) ?? new();
        string? valorAntesStr = null;
        if (dict.TryGetValue(columna, out var jeAntes))
        {
            valorAntesStr = jeAntes.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => jeAntes.GetString(),
                _ => jeAntes.GetRawText()
            };
        }

        // Normalizacion: string vacio se guarda como null para consistencia con
        // "columna sin valor".
        var valorLimpio = string.IsNullOrWhiteSpace(valorNuevo) ? null : valorNuevo.Trim();

        if (string.Equals(valorAntesStr, valorLimpio, StringComparison.Ordinal))
        {
            // Sin cambio real — no ensuciamos la auditoria con no-ops.
            return false;
        }

        // Regeneramos el dict con el nuevo valor y guardamos.
        var nuevo = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in dict)
        {
            nuevo[kv.Key] = kv.Key == columna ? ValorTipado(kv.Value, valorLimpio) : ExtraerValor(kv.Value);
        }
        // Si la columna no existia en la fila original, la agregamos ahora.
        if (!nuevo.ContainsKey(columna)) { nuevo[columna] = valorLimpio; }

        fila.DatosJson = JsonSerializer.Serialize(nuevo, JsonOpts);
        fila.UpdatedBy = actor;

        db.FacturacionSnapshotFilaCambios.Add(new FacturacionSnapshotFilaCambio
        {
            TenantId = tid,
            SnapshotId = snapshotId,
            FilaId = filaId,
            NumeroFila = fila.NumeroFila,
            ColumnaOriginal = columna,
            ValorAntes = Truncate(valorAntesStr, 4000),
            ValorDespues = Truncate(valorLimpio, 4000),
            ActorUserId = actor,
            Motivo = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim(),
            CreatedBy = actor
        });

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task SetColorFilaAsync(
        Guid snapshotId,
        Guid filaId,
        string? color,
        Guid actor,
        CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid) { throw new InvalidOperationException("Sin tenant activo."); }

        using var db = dbFactory.Create();
        var fila = await db.FacturacionSnapshotFilas.FirstOrDefaultAsync(
            x => x.Id == filaId && x.SnapshotId == snapshotId, ct)
            ?? throw new InvalidOperationException("Fila no encontrada en el snapshot.");

        // Normalizamos: solo aceptamos un hex corto (#rgb / #rrggbb); cualquier otra
        // cosa (o vacio) borra el color. Es una marca visual, no toca los datos ni la
        // auditoria de celdas. Se permite en cualquier estado del snapshot.
        var limpio = string.IsNullOrWhiteSpace(color) ? null : color.Trim();
        if (limpio is not null && !System.Text.RegularExpressions.Regex.IsMatch(limpio, "^#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{6})$"))
        {
            limpio = null;
        }
        if (string.Equals(fila.Color, limpio, StringComparison.OrdinalIgnoreCase)) { return; }

        fila.Color = limpio;
        fila.UpdatedBy = actor;
        await db.SaveChangesAsync(ct);
    }

    public async Task SetObservacionFilaAsync(
        Guid snapshotId,
        Guid filaId,
        string? observacion,
        Guid actor,
        CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid) { throw new InvalidOperationException("Sin tenant activo."); }

        using var db = dbFactory.Create();
        var fila = await db.FacturacionSnapshotFilas.FirstOrDefaultAsync(
            x => x.Id == filaId && x.SnapshotId == snapshotId, ct)
            ?? throw new InvalidOperationException("Fila no encontrada en el snapshot.");

        // Nota manual de la fila. Vacio/null borra la observacion. Es una marca
        // operativa (no toca datos ni auditoria de celdas). Se permite en cualquier
        // estado del snapshot. Tope de longitud defensivo.
        var limpio = string.IsNullOrWhiteSpace(observacion) ? null : observacion.Trim();
        if (limpio is { Length: > 1000 }) { limpio = limpio[..1000]; }
        if (string.Equals(fila.Observacion, limpio, StringComparison.Ordinal)) { return; }

        fila.Observacion = limpio;
        fila.UpdatedBy = actor;
        await db.SaveChangesAsync(ct);
    }

    public async Task<int> ActualizarColumnaEnLoteAsync(
        Guid snapshotId,
        string columna,
        string? valorNuevo,
        Guid actor,
        string? motivo = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(columna)) { throw new ArgumentException("Columna requerida.", nameof(columna)); }
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }

        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.FirstOrDefaultAsync(x => x.Id == snapshotId, ct)
            ?? throw new InvalidOperationException("Snapshot no encontrado.");
        if (snap.Estado != EstadoSnapshot.Vigente)
        {
            throw new InvalidOperationException(
                $"Solo se pueden editar celdas de snapshots Vigentes. Estado actual: {snap.Estado}.");
        }

        var valorLimpio = string.IsNullOrWhiteSpace(valorNuevo) ? null : valorNuevo.Trim();
        var motivoLimpio = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();

        // Recorremos todas las filas del snapshot; regeneramos el JSON con la
        // columna sustituida y creamos un cambio de auditoria por cada fila que
        // efectivamente cambio (no ensuciamos la trazabilidad con no-ops).
        var filas = await db.FacturacionSnapshotFilas
            .Where(f => f.SnapshotId == snapshotId)
            .ToListAsync(ct);

        var cambiadas = 0;
        foreach (var fila in filas)
        {
            var dict = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(fila.DatosJson) ?? new();
            string? valorAntesStr = null;
            if (dict.TryGetValue(columna, out var jeAntes))
            {
                valorAntesStr = jeAntes.ValueKind switch
                {
                    JsonValueKind.Null => null,
                    JsonValueKind.String => jeAntes.GetString(),
                    _ => jeAntes.GetRawText()
                };
            }
            if (string.Equals(valorAntesStr, valorLimpio, StringComparison.Ordinal)) { continue; }

            var nuevo = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var kv in dict)
            {
                nuevo[kv.Key] = kv.Key == columna ? ValorTipado(kv.Value, valorLimpio) : ExtraerValor(kv.Value);
            }
            if (!nuevo.ContainsKey(columna)) { nuevo[columna] = valorLimpio; }

            fila.DatosJson = JsonSerializer.Serialize(nuevo, JsonOpts);
            fila.UpdatedBy = actor;

            db.FacturacionSnapshotFilaCambios.Add(new FacturacionSnapshotFilaCambio
            {
                TenantId = tid,
                SnapshotId = snapshotId,
                FilaId = fila.Id,
                NumeroFila = fila.NumeroFila,
                ColumnaOriginal = columna,
                ValorAntes = Truncate(valorAntesStr, 4000),
                ValorDespues = Truncate(valorLimpio, 4000),
                ActorUserId = actor,
                Motivo = motivoLimpio,
                CreatedBy = actor
            });
            cambiadas++;
        }

        if (cambiadas > 0) { await db.SaveChangesAsync(ct); }
        return cambiadas;
    }

    public async Task<IReadOnlyList<CambioCeldaDto>> ListarCambiosAsync(Guid snapshotId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.FacturacionSnapshotFilaCambios.AsNoTracking()
            .Where(x => x.SnapshotId == snapshotId)
            .OrderByDescending(x => x.CreatedAt)
            .Select(x => new CambioCeldaDto(
                x.Id, x.FilaId, x.NumeroFila, x.ColumnaOriginal,
                x.ValorAntes, x.ValorDespues, x.ActorUserId, x.CreatedAt, x.Motivo))
            .ToListAsync(ct);
    }

    private static FacturacionSnapshotDto Map(FacturacionSnapshot x, string? aseguradoraNombre = null, string? creadoPorNombre = null, string? sedeNombre = null, string? sedeDetalle = null) => new(
        x.Id, x.Nombre, x.Tipo, x.Estado,
        x.FechaEjecucionInicio, x.FechaEjecucionFin, x.DuracionMs, x.TotalFilas,
        x.CreatedBy, x.ArchivadoPor, x.MotivoArchivado, x.FechaArchivado, x.ErrorMensaje,
        x.AseguradoraId, aseguradoraNombre, x.VersionApp, creadoPorNombre, sedeNombre, sedeDetalle);

    /// <summary>
    /// Extrae la lista de <c>sucursalIds</c> del JSON de filtros. Lista vacia si el
    /// filtro no trae el campo, esta vacio o no es parseable (= "Todas las sedes").
    /// </summary>
    private static List<Guid> ExtraerSucursalIdsDeFiltros(string? filtrosJson)
    {
        var res = new List<Guid>();
        if (string.IsNullOrWhiteSpace(filtrosJson)) { return res; }
        try
        {
            using var doc = JsonDocument.Parse(filtrosJson);
            if (doc.RootElement.TryGetProperty("sucursalIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.String && Guid.TryParse(el.GetString(), out var g)) { res.Add(g); }
                }
            }
        }
        catch { /* filtros mal formados -> lista vacia (= Todas) */ }
        return res;
    }

    /// <summary>
    /// Texto para la columna/tooltip de Sede: sin sedes = "Todas"; una = su nombre;
    /// varias = "Varias (N)" con el detalle completo para el tooltip.
    /// </summary>
    private static (string nombre, string detalle) DescribirSedes(IReadOnlyList<Guid> ids, IReadOnlyDictionary<Guid, string> nombres)
    {
        if (ids.Count == 0) { return ("Todas", "Todas las sedes"); }
        var resueltos = ids.Select(id => nombres.TryGetValue(id, out var n) ? n : "(sede desconocida)").ToList();
        if (ids.Count == 1) { return (resueltos[0], resueltos[0]); }
        return ($"Varias ({ids.Count})", string.Join(", ", resueltos));
    }

    /// <summary>
    /// Extrae <c>aseguradoraId</c> del JSON de filtros para poder guardarlo en
    /// una columna estructurada. Devuelve null si el filtro no lo trae o no es
    /// parseable — el snapshot se persiste con AseguradoraId NULL.
    /// </summary>
    // ---------------------------------------------------------------------------------------------
    // IMP-146: agregar / quitar filas (servidor MCP). Solo snapshots Vigentes; traza por fila.
    // ---------------------------------------------------------------------------------------------

    /// <summary>Columna "ficticia" de la traza para las filas agregadas / quitadas.</summary>
    public const string ColumnaFilaAgregada = "(fila agregada)";
    public const string ColumnaFilaQuitada = "(fila quitada)";

    public async Task<AgregarFilasResultado> AgregarFilasDesdeHcAsync(
        Guid snapshotId, IReadOnlyList<Guid> historiaClinicaIds, Guid actor, string motivo,
        bool permitirDuplicadas = false, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        if (string.IsNullOrWhiteSpace(motivo)) { throw new InvalidOperationException("El motivo es obligatorio."); }
        var ids = historiaClinicaIds.Where(i => i != Guid.Empty).Distinct().ToList();
        if (ids.Count == 0) { throw new InvalidOperationException("Indica al menos una historia clinica."); }
        if (ids.Count > 200) { throw new InvalidOperationException("Maximo 200 historias por llamada."); }

        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.FirstOrDefaultAsync(x => x.Id == snapshotId, ct)
            ?? throw new InvalidOperationException("Snapshot no encontrado.");
        if (snap.Estado != EstadoSnapshot.Vigente)
        {
            throw new InvalidOperationException($"Solo se pueden agregar filas a snapshots Vigentes. Estado actual: {snap.Estado}.");
        }
        var builder = builders.FirstOrDefault(b => b.TipoAplicable == snap.Tipo)
            ?? throw new InvalidOperationException($"No hay builder registrado para el tipo {snap.Tipo}.");

        // Filtros del snapshot reducidos a lo que define la fila (EPS y origen de los datos de contacto)
        // + las HC puntuales. Sin periodo, sedes, contratos ni pacientes: la HC ya se eligio a mano.
        var filtros = new Dictionary<string, object?>();
        using (var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(snap.FiltrosJson) ? "{}" : snap.FiltrosJson))
        {
            foreach (var key in new[] { "aseguradoraIds", "aseguradoraId", "usarDatosPaciente" })
            {
                if (doc.RootElement.TryGetProperty(key, out var v)) { filtros[key] = v.Clone(); }
            }
        }
        filtros["historiaClinicaIds"] = ids.Select(i => i.ToString()).ToList();
        var filtrosJson = JsonSerializer.Serialize(filtros);

        // HC ya presentes en el snapshot (columna "HC No.").
        var existentes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!permitirDuplicadas)
        {
            var datos = await db.FacturacionSnapshotFilas.AsNoTracking()
                .Where(f => f.SnapshotId == snapshotId).Select(f => f.DatosJson).ToListAsync(ct);
            foreach (var d in datos)
            {
                if (LeerTexto(d, "HC N\u00b0") is string hcExistente) { existentes.Add(hcExistente); }
            }
        }

        var maxNumero = await db.FacturacionSnapshotFilas.Where(f => f.SnapshotId == snapshotId)
            .Select(f => (int?)f.NumeroFila).MaxAsync(ct) ?? 0;
        var agregadas = new List<FilaAgregadaDto>();
        var omitidas = new List<string>();
        var hcConFila = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var motivoLimpio = Truncate(motivo.Trim(), 1000);

        await foreach (var fila in builder.ConstruirAsync(filtrosJson, ct).WithCancellation(ct))
        {
            var hc = fila.TryGetValue("HC N\u00b0", out var hv) ? hv?.ToString() : null;
            if (hc is not null) { hcConFila.Add(hc); }
            if (hc is not null && existentes.Contains(hc))
            {
                omitidas.Add($"{hc}: ya tiene fila en el snapshot (usa permitir_duplicadas si de verdad va dos veces).");
                continue;
            }
            maxNumero++;
            var nueva = new FacturacionSnapshotFila
            {
                TenantId = tid,
                SnapshotId = snapshotId,
                NumeroFila = maxNumero,
                DatosJson = JsonSerializer.Serialize(fila, JsonOpts),
                CreatedBy = actor
            };
            db.FacturacionSnapshotFilas.Add(nueva);
            var asig = fila.TryGetValue("C\u00f3d. Asignaci\u00f3n", out var av) ? av?.ToString() : null;
            db.FacturacionSnapshotFilaCambios.Add(new FacturacionSnapshotFilaCambio
            {
                TenantId = tid,
                SnapshotId = snapshotId,
                FilaId = nueva.Id,
                NumeroFila = nueva.NumeroFila,
                ColumnaOriginal = ColumnaFilaAgregada,
                ValorAntes = null,
                ValorDespues = Truncate($"{hc} {asig}".Trim(), 4000),
                ActorUserId = actor,
                Motivo = motivoLimpio,
                CreatedBy = actor
            });
            agregadas.Add(new FilaAgregadaDto(nueva.Id, nueva.NumeroFila, hc, asig,
                fila.TryGetValue("Descripci\u00f3n del procedimiento (Factura)", out var sv) ? sv?.ToString() : null,
                fila.TryGetValue("Valor Total", out var vt) ? vt : null));
        }

        // HC pedidas que no produjeron ninguna fila: el builder las descarto por las reglas del snapshot.
        var pedidas = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => ids.Contains(h.Id)).Select(h => new { h.Id, h.Consecutivo, h.Estado }).ToListAsync(ct);
        foreach (var id in ids)
        {
            var h = pedidas.FirstOrDefault(x => x.Id == id);
            if (h is null) { omitidas.Add($"{id}: la historia no existe en esta entidad."); continue; }
            var codigo = CodigoPublico.Hc(h.Consecutivo);
            if (hcConFila.Contains(codigo)) { continue; }
            omitidas.Add(h.Estado != HistoriaClinicaEstado.Cerrada
                ? $"{codigo}: la historia no esta cerrada."
                : $"{codigo}: no entra con las reglas del snapshot (otra EPS o contrato, sede que exige revision aprobada, o sin contrato resoluble).");
        }

        if (agregadas.Count > 0)
        {
            snap.TotalFilas += agregadas.Count;
            snap.UpdatedBy = actor;
            await db.SaveChangesAsync(ct);
        }
        return new AgregarFilasResultado(agregadas, omitidas);
    }

    public async Task<string> QuitarFilaAsync(Guid snapshotId, Guid filaId, Guid actor, string motivo, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        if (string.IsNullOrWhiteSpace(motivo) || motivo.Trim().Length < 10)
        {
            throw new InvalidOperationException("El motivo es obligatorio (minimo 10 caracteres).");
        }
        using var db = dbFactory.Create();
        var snap = await db.FacturacionSnapshots.FirstOrDefaultAsync(x => x.Id == snapshotId, ct)
            ?? throw new InvalidOperationException("Snapshot no encontrado.");
        if (snap.Estado != EstadoSnapshot.Vigente)
        {
            throw new InvalidOperationException($"Solo se pueden quitar filas de snapshots Vigentes. Estado actual: {snap.Estado}.");
        }
        var fila = await db.FacturacionSnapshotFilas.FirstOrDefaultAsync(x => x.Id == filaId && x.SnapshotId == snapshotId, ct)
            ?? throw new InvalidOperationException("Fila no encontrada en el snapshot.");

        db.FacturacionSnapshotFilaCambios.Add(new FacturacionSnapshotFilaCambio
        {
            TenantId = tid,
            SnapshotId = snapshotId,
            FilaId = fila.Id,
            NumeroFila = fila.NumeroFila,
            ColumnaOriginal = ColumnaFilaQuitada,
            ValorAntes = Truncate(fila.DatosJson, 4000),
            ValorDespues = null,
            ActorUserId = actor,
            Motivo = Truncate(motivo.Trim(), 1000),
            CreatedBy = actor
        });
        db.FacturacionSnapshotFilas.Remove(fila);
        snap.TotalFilas = Math.Max(0, snap.TotalFilas - 1);
        snap.UpdatedBy = actor;
        await db.SaveChangesAsync(ct);
        return fila.DatosJson;
    }

    /// <summary>IMP-146: si la celda era numerica y el valor nuevo es un numero (punto decimal, sin separador de
    /// miles), se guarda como numero para no romper totales ni el Excel. Si no, se guarda como texto (como antes).</summary>
    private static object? ValorTipado(JsonElement antes, string? limpio)
        => limpio is not null && antes.ValueKind == JsonValueKind.Number
           && decimal.TryParse(limpio, System.Globalization.NumberStyles.AllowDecimalPoint | System.Globalization.NumberStyles.AllowLeadingSign,
               System.Globalization.CultureInfo.InvariantCulture, out var d)
            ? d
            : limpio;

    private static string? LeerTexto(string datosJson, string columna)
    {
        try
        {
            using var doc = JsonDocument.Parse(datosJson);
            return doc.RootElement.TryGetProperty(columna, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private static Guid? ExtraerAseguradoraIdDeFiltros(string? filtrosJson)
    {
        if (string.IsNullOrWhiteSpace(filtrosJson)) { return null; }
        try
        {
            using var doc = JsonDocument.Parse(filtrosJson);
            if (doc.RootElement.TryGetProperty("aseguradoraId", out var ae)
                && ae.ValueKind == JsonValueKind.String
                && Guid.TryParse(ae.GetString(), out var g))
            {
                return g;
            }
        }
        catch { /* filtros mal formados -> null */ }
        return null;
    }

    /// <summary>
    /// Cantidad de aseguradoras del campo <c>aseguradoraIds</c> (snapshot unificado,
    /// "Unir todo en un solo snapshot"). 0 si no trae ese campo (snapshot por EPS o
    /// filtros mal formados). Sirve para rotular el listado como "Varias (N)".
    /// </summary>
    private static int ExtraerAseguradoraIdsCountDeFiltros(string? filtrosJson)
    {
        if (string.IsNullOrWhiteSpace(filtrosJson)) { return 0; }
        try
        {
            using var doc = JsonDocument.Parse(filtrosJson);
            if (doc.RootElement.TryGetProperty("aseguradoraIds", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                var n = 0;
                foreach (var el in arr.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.String && Guid.TryParse(el.GetString(), out _)) { n++; }
                }
                return n;
            }
        }
        catch { /* filtros mal formados -> 0 */ }
        return 0;
    }

    public async Task<IReadOnlyList<PacienteSnapshotDto>> ListarPacientesSnapshotAsync(
        Guid snapshotId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var jsons = await db.FacturacionSnapshotFilas.AsNoTracking()
            .Where(x => x.SnapshotId == snapshotId)
            .OrderBy(x => x.NumeroFila)
            .Select(x => x.DatosJson)
            .ToListAsync(ct);
        if (jsons.Count == 0) { return Array.Empty<PacienteSnapshotDto>(); }

        // Agrupa por documento (Identificación). Cada fila es un servicio; se
        // acumulan servicios y autorizaciones distintas por paciente.
        var acc = new Dictionary<string, PacAcc>(StringComparer.OrdinalIgnoreCase);
        var orden = new List<string>();
        foreach (var json in jsons)
        {
            var d = Deserializar(json);
            string S(string k) => d.TryGetValue(k, out var v) ? (v?.ToString() ?? "").Trim() : "";
            // La columna del codigo de habilitacion viene con espacio final ("codigo
            // habilitacion ") en el builder; la buscamos tolerante (trim + lower).
            string SHab()
            {
                foreach (var kv in d)
                {
                    if (string.Equals(kv.Key?.Trim(), "codigo habilitacion", StringComparison.OrdinalIgnoreCase))
                    {
                        return (kv.Value?.ToString() ?? "").Trim();
                    }
                }
                return "";
            }
            var doc = S("Identificación");
            if (string.IsNullOrWhiteSpace(doc)) { doc = "(sin documento)"; }
            var nombre = string.Join(" ", new[]
            {
                S("Primer Nombre"), S("Segundo Nombre"),
                S("Primer Apellido"), S("Segundo Apellido"),
            }.Where(x => !string.IsNullOrWhiteSpace(x)));

            if (!acc.TryGetValue(doc, out var cur))
            {
                cur = new PacAcc { Tipo = S("Tipo_Id"), Nombre = nombre };
                acc[doc] = cur;
                orden.Add(doc);
            }
            cur.Servicios++;
            if (string.IsNullOrWhiteSpace(cur.Nombre) && !string.IsNullOrWhiteSpace(nombre)) { cur.Nombre = nombre; }
            if (string.IsNullOrWhiteSpace(cur.CodHab)) { var hab = SHab(); if (!string.IsNullOrWhiteSpace(hab)) { cur.CodHab = hab; } }
            var aut = S("Autorizacion");
            if (!string.IsNullOrWhiteSpace(aut)) { cur.Auts.Add(aut); }
        }

        return orden.Select(doc =>
        {
            var c = acc[doc];
            return new PacienteSnapshotDto(doc, c.Tipo, c.Nombre,
                c.Auts.OrderBy(x => x).ToList(), c.Servicios, c.CodHab);
        }).ToList();
    }

    private sealed class PacAcc
    {
        public string Tipo = "";
        public string Nombre = "";
        public string CodHab = "";
        public HashSet<string> Auts = new(StringComparer.OrdinalIgnoreCase);
        public int Servicios;
    }

    private static IReadOnlyDictionary<string, object?> Deserializar(string json)
    {
        // Al deserializar de jsonb los valores llegan como JsonElement. Los
        // aplanamos a tipos .NET simples (string/int/decimal/bool/null) para
        // que el consumidor de la fila no dependa de System.Text.Json.
        var doc = JsonDocument.Parse(json);
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            dict[prop.Name] = ExtraerValor(prop.Value);
        }
        return dict;
    }

    private static object? ExtraerValor(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString(),
        JsonValueKind.Number => el.TryGetInt64(out var i) ? i : el.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null => null,
        _ => el.GetRawText()
    };

    private static string? Truncate(string? s, int max) =>
        string.IsNullOrEmpty(s) || s!.Length <= max ? s : s[..max];

    // ---- Export ----

    public async Task<ArchivoExportado?> ExportarExcelAsync(Guid id, SnapshotVistaOrden? vista = null, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var ctx = await CargarParaExportAsync(db, id, ct);
        if (ctx is null) { return null; }

        using var wb = new XLWorkbook();
        // Nombre de hoja: limpiar chars invalidos + tope 31 chars (limite Excel).
        var hoja = wb.Worksheets.Add(SanitizarNombreHoja(ctx.Snapshot.Nombre));

        // Columna 1 = contador de fila (Nº). El resto de columnas se corre +1.
        var hdrN = hoja.Cell(1, 1);
        hdrN.Value = "Nº";
        hdrN.Style.Font.Bold = true;
        hdrN.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");

        // Headers: usa alias del tenant si esta configurado, sino el header canonico
        // del builder. La clave interna (ColumnaOriginal) es la que busca el dict de la fila.
        for (var c = 0; c < ctx.Columnas.Count; c++)
        {
            var cell = hoja.Cell(1, c + 2);
            cell.Value = ctx.Columnas[c].HeaderExport;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#dbeafe");
            cell.Style.Alignment.WrapText = false;
        }

        var row = 2;
        var contador = 1;

        // Orden/agrupacion de la vista "Ver". Las columnas se validan contra el catalogo
        // del snapshot (clave interna del dict) para ignorar criterios obsoletos.
        var cols = new HashSet<string>(ctx.Columnas.Select(x => x.ColumnaOriginal), StringComparer.Ordinal);
        var orden = (vista?.Orden ?? Array.Empty<SnapshotOrdenCrit>())
            .Where(o => o is not null && cols.Contains(o.Col)).ToList();
        var grupos = (vista?.Grupos ?? Array.Empty<string>())
            .Where(g => !string.IsNullOrWhiteSpace(g) && cols.Contains(g)).Distinct(StringComparer.Ordinal).ToList();

        if (orden.Count == 0 && grupos.Count == 0)
        {
            // Sin vista: streaming en orden natural (NumeroFila), sin cargar todo en memoria.
            await foreach (var fila in IterarFilasAsync(db, id, ct))
            {
                EscribirFilaExcel(hoja, row, contador, ctx, fila);
                row++;
                contador++;
            }
        }
        else
        {
            // Con orden/agrupacion: cargamos todas las filas y replicamos la pantalla "Ver"
            // (misma logica de BuildVerItems: cabeceras de grupo con conteo + orden en cascada).
            var todas = new List<IReadOnlyDictionary<string, object?>>();
            await foreach (var fila in IterarFilasAsync(db, id, ct)) { todas.Add(fila); }

            var items = new List<VistaItem>();
            ConstruirItemsVista(todas, 0, orden, grupos, items);

            var totalCols = ctx.Columnas.Count + 1;
            foreach (var it in items)
            {
                if (it.Fila is null)
                {
                    // Cabecera de grupo: label + conteo, fila combinada a lo ancho. El sangrado
                    // por nivel refleja la anidacion de grupos que se ve en pantalla.
                    hoja.Range(row, 1, row, totalCols).Merge();
                    var cell = hoja.Cell(row, 1);
                    cell.Value = new string(' ', it.Level * 4) + it.Label + $" ({it.Count} filas)";
                    cell.Style.Font.Bold = true;
                    cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#eef2ff");
                }
                else
                {
                    EscribirFilaExcel(hoja, row, contador, ctx, it.Fila);
                    contador++;
                }
                row++;
            }
        }

        // Ajuste automatico de ancho — comodo para el usuario que abre el .xlsx.
        hoja.Columns().AdjustToContents(1, Math.Max(1, row - 1));

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return new ArchivoExportado(
            ms.ToArray(),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            SanitizarNombreArchivo(ctx.Snapshot.Nombre) + ".xlsx");
    }

    /// <summary>Escribe una fila de datos (contador Nº + columnas formateadas) en la hoja.</summary>
    private static void EscribirFilaExcel(
        ClosedXML.Excel.IXLWorksheet hoja, int row, int contador, CtxExport ctx,
        IReadOnlyDictionary<string, object?> fila)
    {
        hoja.Cell(row, 1).Value = contador;
        for (var c = 0; c < ctx.Columnas.Count; c++)
        {
            var colInfo = ctx.Columnas[c];
            if (!fila.TryGetValue(colInfo.ColumnaOriginal, out var val) || val is null) { continue; }
            var cell = hoja.Cell(row, c + 2);
            AplicarValorFormato(cell, val, colInfo.FormatoTipo, colInfo.FormatoPatron);
        }
    }

    /// <summary>Item aplanado de la vista: o una cabecera de grupo (<see cref="Fila"/> null)
    /// o una fila de datos.</summary>
    private sealed record VistaItem(int Level, string? Label, int Count, IReadOnlyDictionary<string, object?>? Fila);

    /// <summary>
    /// Replica EXACTA del armado de la vista "Ver" (SnapshotsFacturacion.BuildVerItems):
    /// agrupa por nivel (GroupBy ordenado por clave, case-insensitive) insertando una
    /// cabecera con conteo, y en la hoja mas profunda ordena en cascada por <paramref name="orden"/>.
    /// </summary>
    private static void ConstruirItemsVista(
        List<IReadOnlyDictionary<string, object?>> rows,
        int level,
        IReadOnlyList<SnapshotOrdenCrit> orden,
        IReadOnlyList<string> grupos,
        List<VistaItem> outl)
    {
        if (level >= grupos.Count)
        {
            foreach (var r in OrdenarFilasVista(rows, orden)) { outl.Add(new VistaItem(level, null, 0, r)); }
            return;
        }
        var col = grupos[level];
        var gs = rows.GroupBy(r => TextoGrupoVista(col, r)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var g in gs)
        {
            var gl = g.ToList();
            outl.Add(new VistaItem(level, $"{col}: {g.Key}", gl.Count, null));
            ConstruirItemsVista(gl, level + 1, orden, grupos, outl);
        }
    }

    private static string TextoGrupoVista(string col, IReadOnlyDictionary<string, object?> f)
    {
        var s = f.TryGetValue(col, out var v) ? (v?.ToString() ?? "").Trim() : "";
        return string.IsNullOrWhiteSpace(s) ? "(sin dato)" : s;
    }

    private static IEnumerable<IReadOnlyDictionary<string, object?>> OrdenarFilasVista(
        IEnumerable<IReadOnlyDictionary<string, object?>> src, IReadOnlyList<SnapshotOrdenCrit> orden)
    {
        if (orden.Count == 0) { return src; }
        IOrderedEnumerable<IReadOnlyDictionary<string, object?>>? o = null;
        foreach (var s in orden)
        {
            var sc = s;
            Func<IReadOnlyDictionary<string, object?>, object> k = f => ClaveOrdenVista(sc.Col, f);
            o = o is null
                ? (sc.Desc ? src.OrderByDescending(k, VistaCmp.I) : src.OrderBy(k, VistaCmp.I))
                : (sc.Desc ? o.ThenByDescending(k, VistaCmp.I) : o.ThenBy(k, VistaCmp.I));
        }
        return o!;
    }

    // Clave de orden: intenta numero y fecha (para ordenar bien montos/fechas), si no texto.
    private static object ClaveOrdenVista(string col, IReadOnlyDictionary<string, object?> f)
    {
        var s = f.TryGetValue(col, out var v) ? (v?.ToString() ?? "").Trim() : "";
        if (decimal.TryParse(s, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var n)) { return n; }
        if (DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d)) { return d; }
        return s;
    }

    private sealed class VistaCmp : IComparer<object?>
    {
        public static readonly VistaCmp I = new();
        public int Compare(object? a, object? b)
        {
            if (a is decimal da && b is decimal db) { return da.CompareTo(db); }
            if (a is DateTime ta && b is DateTime tb) { return ta.CompareTo(tb); }
            return string.Compare(a?.ToString(), b?.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Escribe una celda Excel aplicando el formato configurado por el tenant. General mantiene el
    /// comportamiento historico (tipar el valor tal cual). Los demas parsean el valor a numero/fecha
    /// y le ponen el patron Excel; si el parseo falla, escriben el texto crudo sin patron.
    /// </summary>
    private static void AplicarValorFormato(ClosedXML.Excel.IXLCell cell, object val, SnapshotColumnaFormato tipo, string? patron)
    {
        if (tipo == SnapshotColumnaFormato.General)
        {
            switch (val)
            {
                case long lv: cell.Value = lv; break;
                case int iv: cell.Value = iv; break;
                case decimal dv: cell.Value = dv; break;
                case double dbl: cell.Value = dbl; break;
                case bool bv: cell.Value = bv; break;
                default: cell.Value = val.ToString(); break;
            }
            return;
        }

        var patronExcel = SnapshotColumnaFormatter.ExcelPattern(tipo, patron);
        switch (tipo)
        {
            case SnapshotColumnaFormato.Texto:
                cell.Value = val.ToString();
                break;
            case SnapshotColumnaFormato.NumeroEntero:
            case SnapshotColumnaFormato.NumeroPlano:
            case SnapshotColumnaFormato.NumeroDecimal:
            case SnapshotColumnaFormato.Moneda:
            case SnapshotColumnaFormato.Porcentaje:
                if (SnapshotColumnaFormatter.TryNumero(val, out var num)) { cell.Value = num; }
                else { cell.Value = val.ToString(); patronExcel = null; }
                break;
            case SnapshotColumnaFormato.Fecha:
            case SnapshotColumnaFormato.FechaHora:
            case SnapshotColumnaFormato.FechaIso:
            case SnapshotColumnaFormato.FechaHoraIso:
                // Guarda: ClosedXML tira OverflowException "Not a legal OleAut date" si la
                // fecha cae fuera del rango Excel (< 1900). Un valor que TryFecha parsea a
                // una fecha rara (p. ej. un documento o una hora suelta) reventaba TODO el
                // export; si no es fecha valida de Excel, se escribe como texto.
                if (SnapshotColumnaFormatter.TryFecha(val, out var fecha) && EsFechaExcel(fecha)) { cell.Value = fecha; }
                else { cell.Value = val.ToString(); patronExcel = null; }
                break;
            case SnapshotColumnaFormato.Personalizado:
                if (SnapshotColumnaFormatter.TryNumero(val, out var pn)) { cell.Value = pn; }
                else if (SnapshotColumnaFormatter.TryFecha(val, out var pf) && EsFechaExcel(pf)) { cell.Value = pf; }
                else { cell.Value = val.ToString(); }
                break;
            default:
                cell.Value = val.ToString();
                break;
        }
        if (!string.IsNullOrWhiteSpace(patronExcel))
        {
            cell.Style.NumberFormat.Format = patronExcel;
        }
    }

    /// <summary>Rango de fecha que Excel/OADate acepta (evita OverflowException al escribir la celda).</summary>
    private static bool EsFechaExcel(DateTime d) => d.Year is >= 1900 and <= 9999;

    public async Task<RipsExportResult> ExportarJsonRipsAsync(Guid id, bool ignorarValidacion = false, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // ObtenerAsync y ListarFilasAsync son metodos publicos que abren su propio contexto corto;
        // aqui se invocan secuencialmente (await), sin solapamiento con este `db` -> sin "second operation".
        var detalle = await ObtenerAsync(id, ct);
        if (detalle is null) { return new RipsExportResult(null, Array.Empty<string>()); }

        // NIT del obligado: lee Tenant.TaxId del tenant activo. Sin global query filter
        // en Tenants (es entidad global), tid ya vino resuelto por ITenantContext.
        if (tenant.TenantId is not Guid tid) { return new RipsExportResult(null, new[] { "Sin tenant activo." }); }
        var taxId = await db.Tenants.AsNoTracking()
            .Where(t => t.Id == tid)
            .Select(t => t.TaxId)
            .FirstOrDefaultAsync(ct);

        // Una sola pagina grande — R1/R2 solo necesitan usuarios+transaccion.
        // Olas siguientes iteraran por bloques cuando emitan servicios[].
        var page = await ListarFilasAsync(id, pagina: 1, tamanoPagina: int.MaxValue, ct: ct);

        // R7: precargar el catalogo de Medicamentos del tenant una sola vez y armar
        // el lookup por 2 llaves (CUM compuesto + expediente base) para que el
        // builder pueda enriquecer cada medicamento con datos oficiales sin tocar el DbContext.
        var meds = await db.Medicamentos.AsNoTracking().ToListAsync(ct);
        var medDict = new Dictionary<string, Visal.Application.Facturacion.Rips.MedicamentoCatalogoInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in meds)
        {
            var cumCompuesto = (!string.IsNullOrWhiteSpace(m.ExpedienteCum) && !string.IsNullOrWhiteSpace(m.ConsecutivoCum))
                ? $"{m.ExpedienteCum}-{m.ConsecutivoCum}"
                : null;
            var info = new Visal.Application.Facturacion.Rips.MedicamentoCatalogoInfo(
                CumInvima: cumCompuesto,
                Nombre: m.Producto ?? m.DescripcionComercial,
                Concentracion: m.Concentracion,
                UnidadMedida: m.UnidadMedida,
                FormaFarmaceutica: m.FormaFarmaceutica,
                // Heuristica POS/PBS: si Modalidad contiene "NO" -> No PBS (02);
                // en cualquier otro caso (incluido null) -> asumimos POS/PBS (01).
                EsPos: !(m.Modalidad?.Contains("NO", StringComparison.OrdinalIgnoreCase) ?? false));
            if (cumCompuesto is not null) { medDict[cumCompuesto] = info; }
            if (!string.IsNullOrWhiteSpace(m.Expediente)) { medDict.TryAdd(m.Expediente, info); }
        }
        // R8: precargar los codigos CIE-10 habilitados para validar los diagnosticos
        // que trae el snapshot. Case-insensitive. Set vacio si el tenant no ha cargado
        // el catalogo (el builder no valida en ese caso).
        var cieCodigos = await db.Diagnosticos.AsNoTracking()
            .Where(d => d.Habilitado)
            .Select(d => d.Codigo)
            .ToListAsync(ct);
        var cieSet = new HashSet<string>(cieCodigos, StringComparer.OrdinalIgnoreCase);

        var catalogos = new Visal.Application.Facturacion.Rips.RipsCatalogos(
            MedicamentosPorCodigo: medDict,
            CodigosCie10Validos: cieSet);

        var payload = ripsBuilder.Build(detalle, page.Items, taxId ?? string.Empty, catalogos);

        // R8: usar el overload ValidateWith que verifica los CIE-10 contra el catalogo.
        // Downcasting seguro: solo la implementacion concreta expone ValidateWith.
        var errores = ripsBuilder is Visal.Application.Facturacion.Rips.RipsJsonBuilder rb
            ? rb.ValidateWith(payload, catalogos)
            : ripsBuilder.Validate(payload);
        // Modo estricto (default): si hay errores, no se genera archivo. Modo tolerante
        // (ignorarValidacion=true, para depuracion): se genera igualmente y se devuelven
        // ambos — el consumidor decide que hacer con los warnings.
        if (errores.Count > 0 && !ignorarValidacion)
        {
            return new RipsExportResult(null, errores);
        }

        // UTF-8 PURO SIN BOM (Res. 2275 seccion 1.1). SerializeToUtf8Bytes ya
        // no incluye preamble; NamingPolicy=CamelCase emite las llaves como
        // "numFactura", "codSexo", etc. IgnoreNull omite opcionales vacios.
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, opts);

        // R5: total neto expuesto en el nombre de archivo para trazabilidad basica
        // (operador puede comparar contra el <PayableAmount> del FEV sin abrir el JSON).
        // El nombre queda: "{snapshot}-neto-{total}.rips.json".
        var (_, _, neto) = Visal.Application.Facturacion.Rips.RipsJsonBuilder.TotalNeto(payload);
        var netoStr = neto.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        var archivo = new ArchivoExportado(
            bytes,
            "application/json; charset=utf-8",
            $"{SanitizarNombreArchivo(detalle.Metadata.Nombre)}-neto-{netoStr}.rips.json");
        // En modo tolerante devolvemos el archivo Y los errores (si los hubo) para que
        // el operador tenga trazabilidad de la validacion aunque haya forzado la descarga.
        return new RipsExportResult(archivo, errores);
    }

    public async Task<ArchivoExportado?> ExportarCsvAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var ctx = await CargarParaExportAsync(db, id, ct);
        if (ctx is null) { return null; }

        var sb = new StringBuilder();
        // Cabecera: contador "Nº" + alias del tenant (o header canonico del builder).
        sb.AppendLine("Nº;" + string.Join(';', ctx.Columnas.Select(c => EscaparCsv(c.HeaderExport))));

        var contador = 1;
        await foreach (var fila in IterarFilasAsync(db, id, ct))
        {
            var partes = new string[ctx.Columnas.Count];
            for (var c = 0; c < ctx.Columnas.Count; c++)
            {
                var colInfo = ctx.Columnas[c];
                var raw = fila.TryGetValue(colInfo.ColumnaOriginal, out var v) ? v : null;
                var val = SnapshotColumnaFormatter.FormatoCsv(raw, colInfo.FormatoTipo, colInfo.FormatoPatron);
                partes[c] = EscaparCsv(val);
            }
            sb.AppendLine(contador + ";" + string.Join(';', partes));
            contador++;
        }

        // UTF-8 con BOM para que Excel Colombia lo abra bien de un doble-click.
        // Encoding.UTF8.GetBytes NO emite el preamble; hay que anteponerlo a mano.
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var preamble = utf8.GetPreamble();
        var cuerpo = utf8.GetBytes(sb.ToString());
        var bytes = new byte[preamble.Length + cuerpo.Length];
        Buffer.BlockCopy(preamble, 0, bytes, 0, preamble.Length);
        Buffer.BlockCopy(cuerpo, 0, bytes, preamble.Length, cuerpo.Length);
        return new ArchivoExportado(
            bytes,
            "text/csv; charset=utf-8",
            SanitizarNombreArchivo(ctx.Snapshot.Nombre) + ".csv");
    }

    /// <summary>Contexto compartido de los dos exportadores. Cada entrada de <see cref="Columnas"/>
    /// lleva la clave interna (para leer del dict de la fila) y el header que se escribe
    /// en el archivo (respetando alias del tenant si existe).</summary>
    private sealed record CtxExport(FacturacionSnapshot Snapshot, IReadOnlyList<ColumnaExportInfo> Columnas);

    private async Task<CtxExport?> CargarParaExportAsync(IApplicationDbContext db, Guid id, CancellationToken ct)
    {
        var snap = await db.FacturacionSnapshots.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (snap is null) { return null; }

        // El builder puede haber dejado de estar registrado (upgrade sin rebuild):
        // en ese caso caemos a inferir columnas desde la primera fila. Cubre
        // snapshots historicos con nuevas versiones del builder.
        var builder = builders.FirstOrDefault(b => b.TipoAplicable == snap.Tipo);
        IReadOnlyList<string> canonicas = builder?.Columnas ?? Array.Empty<string>();
        if (canonicas.Count == 0)
        {
            var primera = await db.FacturacionSnapshotFilas.AsNoTracking()
                .Where(x => x.SnapshotId == id)
                .OrderBy(x => x.NumeroFila)
                .Select(x => x.DatosJson).FirstOrDefaultAsync(ct);
            if (primera is not null)
            {
                using var doc = JsonDocument.Parse(primera);
                canonicas = doc.RootElement.EnumerateObject().Select(p => p.Name).ToList();
            }
        }

        // Aplica preferencia del tenant (orden, visibilidad, alias). Si el tenant
        // no configuro nada, obtenemos las mismas columnas del builder tal cual.
        var columnas = await columnaConfig.ObtenerParaExportAsync(snap.Tipo, canonicas, ct);
        return new CtxExport(snap, columnas);
    }

    /// <summary>Streamea las filas del snapshot en orden natural para no cargarlas todas en memoria.</summary>
    private async IAsyncEnumerable<IReadOnlyDictionary<string, object?>> IterarFilasAsync(
        IApplicationDbContext db,
        Guid id,
        [EnumeratorCancellation] CancellationToken ct)
    {
        const int Batch = 500;
        var offset = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var lote = await db.FacturacionSnapshotFilas.AsNoTracking()
                .Where(x => x.SnapshotId == id)
                .OrderBy(x => x.NumeroFila)
                .Skip(offset).Take(Batch)
                .Select(x => x.DatosJson).ToListAsync(ct);
            if (lote.Count == 0) { yield break; }
            foreach (var json in lote) { yield return Deserializar(json); }
            offset += lote.Count;
            if (lote.Count < Batch) { yield break; }
        }
    }

    /// <summary>Escape RFC 4180-ish para el separador ; y encoding CO.</summary>
    private static string EscaparCsv(string s)
    {
        if (s is null) { return string.Empty; }
        var necesita = s.Contains(';') || s.Contains('"') || s.Contains('\n') || s.Contains('\r');
        if (!necesita) { return s; }
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }

    private static string SanitizarNombreArchivo(string s)
    {
        var invalidos = Path.GetInvalidFileNameChars();
        var limpio = new StringBuilder(s.Length);
        foreach (var ch in s) { limpio.Append(invalidos.Contains(ch) ? '_' : ch); }
        var r = limpio.ToString().Trim();
        return string.IsNullOrWhiteSpace(r) ? "snapshot" : r;
    }

    private static string SanitizarNombreHoja(string s)
    {
        // Excel: 31 chars max, sin  : \ / ? * [ ]
        var proh = new[] { ':', '\\', '/', '?', '*', '[', ']' };
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s) { sb.Append(proh.Contains(ch) ? '_' : ch); }
        var r = sb.ToString().Trim();
        if (string.IsNullOrEmpty(r)) { r = "snapshot"; }
        return r.Length > 31 ? r[..31] : r;
    }
}
