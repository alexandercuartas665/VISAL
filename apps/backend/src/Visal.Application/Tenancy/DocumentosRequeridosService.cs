using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

public sealed class DocumentosRequeridosService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock) : IDocumentosRequeridosService
{
    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    // ---- Configuracion por formulario ----

    public async Task<IReadOnlyList<DocumentoRequeridoDto>> ListarPorFormularioAsync(Guid formDefinitionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await (
            from r in db.FormDocumentosRequeridos.AsNoTracking()
            join t in db.TipologiaArchivos.AsNoTracking() on r.TipologiaArchivoId equals t.Id
            where r.FormDefinitionId == formDefinitionId
            orderby r.CreatedAt, r.Id
            select new { r.Id, r.TipologiaArchivoId, t.Nombre, r.SubcategoriaIdsJson, r.Momento }).ToListAsync(ct);
        return filas.Select(f => new DocumentoRequeridoDto(
            f.Id, f.TipologiaArchivoId, f.Nombre, LeerIds(f.SubcategoriaIdsJson), f.Momento)).ToList();
    }

    public async Task GuardarPorFormularioAsync(Guid formDefinitionId, IReadOnlyList<GuardarDocumentoRequeridoRequest> items, Guid actor, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        using var db = dbFactory.Create();
        if (!await db.FormDefinitions.AnyAsync(f => f.Id == formDefinitionId, ct))
        {
            throw new InvalidOperationException("El formulario no existe.");
        }
        if (items.GroupBy(i => (i.TipologiaArchivoId, i.Momento)).Any(g => g.Count() > 1))
        {
            throw new InvalidOperationException("Hay un documento repetido: misma categoria y mismo momento. Deja un solo renglon con todas sus subcategorias.");
        }
        var tipIds = items.Select(i => i.TipologiaArchivoId).Distinct().ToList();
        if (await db.TipologiaArchivos.CountAsync(t => tipIds.Contains(t.Id), ct) != tipIds.Count)
        {
            throw new InvalidOperationException("Elige la categoria de cada documento.");
        }
        var subs = await db.TipologiaArchivoSubcategorias.AsNoTracking()
            .Where(s => tipIds.Contains(s.TipologiaArchivoId))
            .Select(s => new { s.Id, s.TipologiaArchivoId }).ToListAsync(ct);

        var actuales = await db.FormDocumentosRequeridos.Where(r => r.FormDefinitionId == formDefinitionId)
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id).ToListAsync(ct);
        var previo = actuales.Select(Resumen).ToList();
        var finales = new List<FormDocumentoRequerido>();
        foreach (var i in items)
        {
            var e = i.Id is Guid id ? actuales.FirstOrDefault(a => a.Id == id) : null;
            if (e is null)
            {
                e = new FormDocumentoRequerido { TenantId = tid, FormDefinitionId = formDefinitionId };
                db.FormDocumentosRequeridos.Add(e);
            }
            var validas = i.SubcategoriaIds.Distinct()
                .Where(s => subs.Any(x => x.Id == s && x.TipologiaArchivoId == i.TipologiaArchivoId)).ToList();
            e.TipologiaArchivoId = i.TipologiaArchivoId;
            e.SubcategoriaIdsJson = validas.Count == 0 ? null : JsonSerializer.Serialize(validas);
            e.Momento = i.Momento;
            finales.Add(e);
        }
        db.FormDocumentosRequeridos.RemoveRange(actuales.Except(finales));
        var nuevo = finales.Select(Resumen).ToList();
        if (previo.SequenceEqual(nuevo)) { return; }
        audit.Write(db, actor, "formulario.documentos-requeridos", nameof(FormDefinition), formDefinitionId,
            previousValue: previo, newValue: nuevo, tenantId: tid);
        await db.SaveChangesAsync(ct);
    }

    private sealed record ResumenRequisito(Guid TipologiaArchivoId, string? SubcategoriaIds, string Momento);

    private static ResumenRequisito Resumen(FormDocumentoRequerido r)
        => new(r.TipologiaArchivoId, r.SubcategoriaIdsJson, r.Momento.ToString());

    private static IReadOnlyList<Guid> LeerIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return Array.Empty<Guid>(); }
        try { return JsonSerializer.Deserialize<List<Guid>>(json) ?? new List<Guid>(); }
        catch (JsonException) { return Array.Empty<Guid>(); }
    }

    // ---- Deuda ----

    public async Task<DeudaDocumentosDto> GetDeudaAsync(Guid platformUserId, int? anio, int? mes, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var config = await CargarConfigAsync(db, ct);
        if (config.Count == 0) { return DeudaDocumentosDto.Vacia; }
        var vacia = DeudaDocumentosDto.Vacia with { HayConfiguracion = true };
        if (await AtencionAlcance.ResolverAsync(db, platformUserId, ct) is not AtencionAlcance alcance) { return vacia; }

        var turnos = db.AsignacionTurnos.AsNoTracking().AsQueryable();
        if (!alcance.EsAdmin)
        {
            if (alcance.ProfesionalId is not Guid profId) { return vacia; }
            turnos = turnos.Where(t => t.ProfesionalId == profId);
        }
        var hoy = DateOnly.FromDateTime(clock.GetUtcNow().ToOffset(Bogota).DateTime);
        var desde = new DateOnly(hoy.Year, hoy.Month, 1).AddMonths(-11);
        var hasta = DateOnly.MaxValue;
        if (anio is int a && mes is int m)
        {
            desde = new DateOnly(a, m, 1);
            hasta = desde.AddMonths(1);
        }
        turnos = turnos.Where(t => t.Asignacion!.FechaInicio >= desde && t.Asignacion.FechaInicio < hasta);

        var grupos = await CargarGruposAsync(db, turnos, config, ct);
        var celdas = new Dictionary<(Guid, int), DocumentoSesionCelda>();
        var pendientes = new List<(Grupo G, Pendiente P)>();
        foreach (var g in grupos)
        {
            foreach (var r in g.Requisitos) { Evaluar(g, r, hoy, celdas, pendientes); }
        }

        var pacIds = pendientes.Select(x => x.G.PacienteId).Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto, p.TipoDocumento, p.NumeroDocumento })
            .ToDictionaryAsync(p => p.Id, ct);
        var profIds = pendientes.Select(x => x.G.ProfesionalId).Distinct().ToList();
        var profs = await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id))
            .Select(p => new { p.Id, p.PrimerNombre, p.PrimerApellido })
            .ToDictionaryAsync(p => p.Id, p => ((p.PrimerNombre ?? "") + " " + (p.PrimerApellido ?? "")).Trim(), ct);

        var ahora = clock.GetUtcNow();
        var lista = pendientes.Select(x =>
        {
            pacs.TryGetValue(x.G.PacienteId, out var pac);
            return new DocumentoPendienteDto(
                x.G.AsignacionId, x.G.Consecutivo, x.G.PacienteId, pac?.NombreCompleto ?? "", pac?.TipoDocumento ?? "", pac?.NumeroDocumento ?? "",
                x.G.NombreServicio, x.G.ProfesionalId, profs.GetValueOrDefault(x.G.ProfesionalId) ?? "",
                x.G.Atendidas, x.G.Sesiones.Count,
                x.P.Req.Categoria, x.P.Req.Subcategorias, x.P.Req.Momento, x.P.Estado,
                x.P.Hc?.Id, x.P.Hc?.Consecutivo, x.P.Desde,
                x.P.Desde is DateTimeOffset d ? Math.Max(0, (int)(ahora - d).TotalDays) : null,
                x.P.Incompleto, x.P.OtraSubcategoria);
        })
        .OrderByDescending(x => x.Estado).ThenByDescending(x => x.Dias ?? 0).ThenBy(x => x.NombrePaciente)
        .ToList();
        return new DeudaDocumentosDto(true, lista, celdas);
    }

    public async Task<IReadOnlyList<DocumentoFaltanteCierreDto>> FaltantesAlCerrarAsync(Guid historiaClinicaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var config = await CargarConfigAsync(db, ct);
        if (config.Count == 0) { return Array.Empty<DocumentoFaltanteCierreDto>(); }
        var claves = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join s in db.AsignacionTurnoSesiones.AsNoTracking() on p.SesionId equals s.Id
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            where p.HistoriaClinicaId == historiaClinicaId
            select new { t.AsignacionId, t.ProfesionalId }).Distinct().ToListAsync(ct);

        var faltan = new List<DocumentoFaltanteCierreDto>();
        foreach (var c in claves) // en la practica una sola
        {
            var turnos = db.AsignacionTurnos.AsNoTracking()
                .Where(t => t.AsignacionId == c.AsignacionId && t.ProfesionalId == c.ProfesionalId);
            foreach (var g in await CargarGruposAsync(db, turnos, config, ct))
            {
                // Como quedaria el servicio si esta historia se cierra.
                var propias = g.Sesiones.Where(s => s.Hcs.Any(h => h.Id == historiaClinicaId)).ToList();
                foreach (var s in propias) { s.Atendida = true; }
                foreach (var r in g.Requisitos)
                {
                    var toca = r.Momento switch
                    {
                        MomentoDocumentoRequerido.AlTerminar => g.Atendidas == g.Sesiones.Count,
                        MomentoDocumentoRequerido.PrimeraSesion => propias.Contains(g.Sesiones[0]),
                        _ => true,
                    };
                    if (!toca) { continue; }
                    var donde = r.Momento == MomentoDocumentoRequerido.CadaSesion ? propias : g.Sesiones;
                    var (cumple, otras) = Buscar(r, donde.SelectMany(s => s.Hcs));
                    if (!cumple && faltan.All(f => f.RequisitoId != r.Id))
                    {
                        faltan.Add(new DocumentoFaltanteCierreDto(r.Id, r.Categoria, r.Subcategorias, r.Momento, otras));
                    }
                }
            }
        }
        // Una historia que ya estuvo cerrada y se reabrio para corregirla no se bloquea por esto:
        // el documento sigue apareciendo como deuda.
        if (faltan.Count > 0 && await db.SuperAdminAuditLogs.AsNoTracking()
                .AnyAsync(a => a.EntityId == historiaClinicaId && a.ActionName == "historia-clinica.reabrir", ct))
        {
            return Array.Empty<DocumentoFaltanteCierreDto>();
        }
        return faltan;
    }

    public async Task<bool> PuedeCerrarSinDocumentosAsync(Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await PermisosUsuario.TieneAsync(db, actor, PermisosUsuario.CerrarSinFirmas, ct);
    }

    // ---- Modelo interno ----

    private sealed record Requisito(Guid Id, string Categoria, IReadOnlyList<string> Subcategorias, MomentoDocumentoRequerido Momento);

    private sealed record Doc(string? Categoria, string? Subcategoria);

    private sealed class HcG
    {
        public Guid Id { get; init; }
        public long Consecutivo { get; init; }
        public DateTimeOffset? FechaCierre { get; init; }
        public Guid FormId { get; init; }
        public List<Doc> Docs { get; } = new();
    }

    private sealed class SesionG
    {
        public Guid TurnoId { get; init; }
        public int SessionNo { get; init; }
        public bool Atendida { get; set; }
        public List<HcG> Hcs { get; init; } = new();
    }

    /// <summary>Las sesiones de UN profesional en UN servicio: la unidad que debe el documento.</summary>
    private sealed class Grupo
    {
        public Guid AsignacionId { get; init; }
        public long Consecutivo { get; init; }
        public Guid PacienteId { get; init; }
        public string NombreServicio { get; init; } = "";
        public Guid ProfesionalId { get; init; }
        /// <summary>Ultimo dia del periodo del servicio.</summary>
        public DateOnly Vence { get; init; }
        public List<SesionG> Sesiones { get; init; } = new();
        public IReadOnlyList<Requisito> Requisitos { get; init; } = Array.Empty<Requisito>();
        public int Atendidas => Sesiones.Count(s => s.Atendida);
    }

    private sealed record Pendiente(Requisito Req, EstadoDocumentoRequerido Estado, HcG? Hc, DateTimeOffset? Desde, bool Incompleto, int OtraSubcategoria);

    /// <summary>Requisitos por codigo de formulario. Un formato base sin configuracion propia usa la
    /// de su formato de evolucion (por si se configuro alli).</summary>
    private static async Task<Dictionary<string, IReadOnlyList<Requisito>>> CargarConfigAsync(IApplicationDbContext db, CancellationToken ct)
    {
        var res = new Dictionary<string, IReadOnlyList<Requisito>>(StringComparer.OrdinalIgnoreCase);
        var filas = await (
            from r in db.FormDocumentosRequeridos.AsNoTracking()
            join f in db.FormDefinitions.AsNoTracking() on r.FormDefinitionId equals f.Id
            join t in db.TipologiaArchivos.AsNoTracking() on r.TipologiaArchivoId equals t.Id
            orderby r.CreatedAt, r.Id
            select new { r.Id, f.Codigo, t.Nombre, r.SubcategoriaIdsJson, r.Momento }).ToListAsync(ct);
        if (filas.Count == 0) { return res; }

        var subIds = filas.SelectMany(f => LeerIds(f.SubcategoriaIdsJson)).Distinct().ToList();
        var subs = await db.TipologiaArchivoSubcategorias.AsNoTracking().Where(s => subIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.Nombre, ct);
        foreach (var g in filas.GroupBy(f => f.Codigo.Trim(), StringComparer.OrdinalIgnoreCase))
        {
            res[g.Key] = g.Select(f => new Requisito(f.Id, f.Nombre,
                LeerIds(f.SubcategoriaIdsJson).Where(subs.ContainsKey).Select(i => subs[i]).ToList(), f.Momento)).ToList();
        }
        var bases = await db.FormDefinitions.AsNoTracking()
            .Where(f => f.FormatoEvolucionCodigo != null && f.FormatoEvolucionCodigo != "")
            .Select(f => new { f.Codigo, f.FormatoEvolucionCodigo }).ToListAsync(ct);
        foreach (var b in bases.Where(b => !res.ContainsKey(b.Codigo.Trim())).ToList())
        {
            if (res.TryGetValue(b.FormatoEvolucionCodigo!.Trim(), out var heredados)) { res[b.Codigo.Trim()] = heredados; }
        }
        return res;
    }

    private static async Task<List<Grupo>> CargarGruposAsync(IApplicationDbContext db, IQueryable<AsignacionTurno> turnosQ,
        Dictionary<string, IReadOnlyList<Requisito>> config, CancellationToken ct)
    {
        var turnos = await turnosQ.Select(t => new
        {
            t.Id, t.AsignacionId, t.ProfesionalId, t.Cantidad, t.NumeroSesion, t.CreatedAt, t.CierrePeriodoId,
            t.Asignacion!.Consecutivo, t.Asignacion.PacienteId, t.Asignacion.NombreServicio, t.Asignacion.ServicioId,
            t.Asignacion.FormatoHistoria, t.Asignacion.FechaInicio, t.Asignacion.FechaFinal,
        }).ToListAsync(ct);

        // Formato base: el de la asignacion; si quedo vacio, el vigente del servicio del contrato
        // (misma regla que la parrilla de Atencion).
        var sinFormato = turnos.Where(t => string.IsNullOrWhiteSpace(t.FormatoHistoria))
            .Select(t => Guid.TryParse(t.ServicioId, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        var historiaServicio = sinFormato.Count == 0 ? new Dictionary<Guid, string?>()
            : await db.ServiciosContrato.AsNoTracking().Where(s => sinFormato.Contains(s.Id))
                .Select(s => new { s.Id, s.Historia }).ToDictionaryAsync(s => s.Id, s => (string?)s.Historia, ct);
        string? FormatoDe(string? propio, string servicioId) => !string.IsNullOrWhiteSpace(propio) ? propio.Trim()
            : Guid.TryParse(servicioId, out var g) ? historiaServicio.GetValueOrDefault(g)?.Trim() : null;

        var candidatos = turnos
            .Select(t => (T: t, Formato: FormatoDe(t.FormatoHistoria, t.ServicioId)))
            .Where(x => string.IsNullOrEmpty(x.Formato) || config.ContainsKey(x.Formato)).ToList();
        if (candidatos.Count == 0) { return new(); }

        var turnoIds = candidatos.Select(x => x.T.Id).ToList();
        var sesiones = await db.AsignacionTurnoSesiones.AsNoTracking().Where(s => turnoIds.Contains(s.AsignacionTurnoId))
            .Select(s => new { s.Id, s.AsignacionTurnoId, s.SessionNo, s.Completado }).ToListAsync(ct);
        var sesIds = sesiones.Select(s => s.Id).ToList();
        var pivotes = await (
            from p in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join h in db.HistoriasClinicas.AsNoTracking() on p.HistoriaClinicaId equals h.Id
            where sesIds.Contains(p.SesionId) && h.Estado != HistoriaClinicaEstado.Inactiva
            select new { p.SesionId, h.Id, h.Consecutivo, h.FechaCierre, h.FormDefinitionId }).ToListAsync(ct);
        var hcs = pivotes.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => new HcG
        {
            Id = g.Key, Consecutivo = g.First().Consecutivo, FechaCierre = g.First().FechaCierre, FormId = g.First().FormDefinitionId,
        });
        var hcIds = hcs.Keys.ToList();

        // Archivos de esas historias: directos o anexados por una nota de la historia.
        var directos = await db.NotaMedicaDocumentos.AsNoTracking()
            .Where(d => d.HistoriaClinicaId != null && hcIds.Contains(d.HistoriaClinicaId.Value) && d.Categoria != null)
            .Select(d => new { HcId = d.HistoriaClinicaId!.Value, d.Categoria, d.Subcategoria }).ToListAsync(ct);
        var porNota = await (
            from d in db.NotaMedicaDocumentos.AsNoTracking()
            join n in db.NotasMedicas.AsNoTracking() on d.NotaMedicaId equals n.Id
            where d.HistoriaClinicaId == null && d.Categoria != null
                  && hcIds.Contains(n.HistoriaClinicaId)
            select new { HcId = n.HistoriaClinicaId, d.Categoria, d.Subcategoria }).ToListAsync(ct);
        foreach (var d in directos.Concat(porNota)) { hcs[d.HcId].Docs.Add(new Doc(d.Categoria, d.Subcategoria)); }

        var sesPorTurno = sesiones.ToLookup(s => s.AsignacionTurnoId);
        var hcPorSesion = pivotes.ToLookup(p => p.SesionId, p => hcs[p.Id]);

        // Servicios sin ningun formato configurado: se usa el de la historia realmente diligenciada.
        var formIds = hcs.Values.Select(h => h.FormId).Distinct().ToList();
        var codigoForm = candidatos.All(x => !string.IsNullOrEmpty(x.Formato)) ? new Dictionary<Guid, string>()
            : await db.FormDefinitions.AsNoTracking().Where(f => formIds.Contains(f.Id))
                .Select(f => new { f.Id, f.Codigo }).ToDictionaryAsync(f => f.Id, f => f.Codigo.Trim(), ct);

        var grupos = new List<Grupo>();
        foreach (var g in candidatos.GroupBy(x => (x.T.AsignacionId, x.T.ProfesionalId)))
        {
            var lista = new List<SesionG>();
            foreach (var (t, _) in g.OrderBy(x => x.T.NumeroSesion ?? int.MaxValue).ThenBy(x => x.T.CreatedAt).ThenBy(x => x.T.Id))
            {
                for (var n = 1; n <= Math.Max(1, t.Cantidad); n++)
                {
                    var filas = sesPorTurno[t.Id].Where(s => s.SessionNo == n).ToList();
                    var atendida = filas.Any(s => s.Completado);
                    // Turno anulado por un cierre de periodo: lo que no se atendio ya no cuenta.
                    if (t.CierrePeriodoId is not null && !atendida) { continue; }
                    lista.Add(new SesionG
                    {
                        TurnoId = t.Id, SessionNo = n, Atendida = atendida,
                        Hcs = filas.SelectMany(s => hcPorSesion[s.Id]).DistinctBy(h => h.Id).ToList(),
                    });
                }
            }
            if (lista.Count == 0) { continue; }
            var (a, formato) = g.First();
            if (string.IsNullOrEmpty(formato))
            {
                formato = lista.SelectMany(s => s.Hcs).Select(h => codigoForm.GetValueOrDefault(h.FormId)).FirstOrDefault(c => c is not null);
            }
            if (formato is null || !config.TryGetValue(formato, out var reqs)) { continue; }
            var finMes = new DateOnly(a.FechaInicio.Year, a.FechaInicio.Month, 1).AddMonths(1).AddDays(-1);
            grupos.Add(new Grupo
            {
                AsignacionId = a.AsignacionId, Consecutivo = a.Consecutivo, PacienteId = a.PacienteId, NombreServicio = a.NombreServicio,
                ProfesionalId = a.ProfesionalId, Vence = a.FechaFinal is DateOnly ff && ff > finMes ? ff : finMes,
                Sesiones = lista, Requisitos = reqs,
            });
        }
        return grupos;
    }

    /// <summary>Estado de un requisito en el servicio: llena las celdas de sus sesiones y los pendientes.</summary>
    private static void Evaluar(Grupo g, Requisito r, DateOnly hoy,
        Dictionary<(Guid, int), DocumentoSesionCelda> celdas, List<(Grupo, Pendiente)> pendientes)
    {
        void Celda(SesionG s, EstadoDocumentoRequerido e, string texto, string detalle)
        {
            // Con varios documentos por sesion se muestra el mas urgente y el detalle de todos.
            var k = (s.TurnoId, s.SessionNo);
            var linea = r.Categoria + ": " + detalle;
            if (!celdas.TryGetValue(k, out var prev)) { celdas[k] = new(e, texto, linea); return; }
            var todo = prev.Detalle + "\n" + linea;
            celdas[k] = e > prev.Estado ? new(e, texto, todo) : prev with { Detalle = todo };
        }

        if (r.Momento == MomentoDocumentoRequerido.CadaSesion) { EvaluarCadaSesion(g, r, hoy, Celda, pendientes); return; }

        var (cumple, otra) = Buscar(r, g.Sesiones.SelectMany(s => s.Hcs));
        if (cumple)
        {
            foreach (var s in g.Sesiones) { Celda(s, EstadoDocumentoRequerido.Entregado, "Entregada", "entregada"); }
            return;
        }
        var total = g.Sesiones.Count;
        var atendidas = g.Atendidas;
        var alTerminar = r.Momento == MomentoDocumentoRequerido.AlTerminar;
        var completo = atendidas == total;
        // Quedo a medias: el periodo termino con sesiones sin hacer; se debe lo de las atendidas.
        var incompleto = alTerminar && !completo && atendidas > 0 && hoy > g.Vence;
        if (alTerminar ? completo || incompleto : g.Sesiones[0].Atendida)
        {
            var deDonde = alTerminar ? g.Sesiones.Where(s => s.Atendida) : g.Sesiones.Take(1);
            var hc = deDonde.SelectMany(s => s.Hcs).Where(h => h.FechaCierre is not null).OrderBy(h => h.FechaCierre).LastOrDefault();
            DateTimeOffset? desde = incompleto
                ? new DateTimeOffset(g.Vence.AddDays(1).ToDateTime(TimeOnly.MinValue), Bogota).ToUniversalTime()
                : hc?.FechaCierre;
            var detalle = incompleto ? $"el periodo termino con {atendidas} de {total} sesiones; falta el archivo de las atendidas"
                : alTerminar ? "servicio terminado sin el archivo" : "falta desde la primera sesion";
            foreach (var s in g.Sesiones) { Celda(s, EstadoDocumentoRequerido.Debe, "Debe", detalle); }
            pendientes.Add((g, new Pendiente(r, EstadoDocumentoRequerido.Debe, hc, desde, incompleto, otra)));
            return;
        }

        // Aun no se debe: la sesion donde toca va en ambar y el resto en gris.
        var dondeToca = alTerminar ? (atendidas == total - 1 ? g.Sesiones.First(s => !s.Atendida) : null) : g.Sesiones[0];
        foreach (var s in g.Sesiones)
        {
            if (ReferenceEquals(s, dondeToca))
            {
                Celda(s, EstadoDocumentoRequerido.EnEstaVisita, "Firmar en esta visita",
                    alTerminar ? "es la ultima sesion, llevar la hoja" : "se exige en la primera sesion");
            }
            else if (alTerminar) { Celda(s, EstadoDocumentoRequerido.AlFinal, $"Al final ({atendidas}/{total})", "se entrega al terminar las sesiones"); }
        }
        if (dondeToca is not null && hoy <= g.Vence)
        {
            pendientes.Add((g, new Pendiente(r, EstadoDocumentoRequerido.EnEstaVisita, null, null, false, otra)));
        }
    }

    private static void EvaluarCadaSesion(Grupo g, Requisito r, DateOnly hoy,
        Action<SesionG, EstadoDocumentoRequerido, string, string> celda, List<(Grupo, Pendiente)> pendientes)
    {
        var proxima = g.Sesiones.FirstOrDefault(s => !s.Atendida);
        foreach (var s in g.Sesiones)
        {
            var (ok, otras) = Buscar(r, s.Hcs);
            if (ok) { celda(s, EstadoDocumentoRequerido.Entregado, "Entregada", "entregada"); continue; }
            if (s.Atendida)
            {
                var hc = s.Hcs.Where(h => h.FechaCierre is not null).OrderBy(h => h.FechaCierre).LastOrDefault();
                celda(s, EstadoDocumentoRequerido.Debe, "Debe", "falta el archivo de esta sesion");
                pendientes.Add((g, new Pendiente(r, EstadoDocumentoRequerido.Debe, hc, hc?.FechaCierre, false, otras)));
                continue;
            }
            celda(s, EstadoDocumentoRequerido.EnEstaVisita, "Firmar en esta visita", "se exige en cada sesion");
            if (ReferenceEquals(s, proxima) && hoy <= g.Vence)
            {
                pendientes.Add((g, new Pendiente(r, EstadoDocumentoRequerido.EnEstaVisita, null, null, false, otras)));
            }
        }
    }

    /// <summary>Busca el documento en las historias. Devuelve tambien cuantos hay de la misma categoria
    /// que no cuentan por su subcategoria.</summary>
    private static (bool Cumple, int OtraSubcategoria) Buscar(Requisito r, IEnumerable<HcG> hcs)
    {
        static bool Igual(string? a, string? b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
        var deCategoria = hcs.DistinctBy(h => h.Id).SelectMany(h => h.Docs).Where(d => Igual(d.Categoria, r.Categoria)).ToList();
        return deCategoria.Any(d => r.Subcategorias.Count == 0 || r.Subcategorias.Any(s => Igual(s, d.Subcategoria)))
            ? (true, 0)
            : (false, deCategoria.Count);
    }
}
