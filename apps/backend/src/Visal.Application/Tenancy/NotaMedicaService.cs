using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class NotaMedicaService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IConfiguracionClinicaService clinica,
    IAuditWriter audit) : INotaMedicaService
{
    public async Task<IReadOnlyList<NotaMedicaDto>> ListarPorHistoriaAsync(
        Guid historiaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.NotasMedicas.AsNoTracking()
            .Where(n => n.HistoriaClinicaId == historiaId)
            .OrderByDescending(n => n.FechaNota).ThenByDescending(n => n.HoraNota)
            .Select(n => Map(n))
            .ToListAsync(ct);
    }

    public async Task<NotaConteoDto> ContarPorHistoriaAsync(
        Guid historiaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var defs = await db.NotasMedicas
            .CountAsync(n => n.HistoriaClinicaId == historiaId && n.Estado == NotaMedicaEstado.Definitivo, ct);
        var parc = await db.NotasMedicas
            .CountAsync(n => n.HistoriaClinicaId == historiaId && n.Estado == NotaMedicaEstado.Parcial, ct);
        return new NotaConteoDto(defs, parc);
    }

    public async Task<IReadOnlyList<NotaMedicaTarjetaDto>> ListarHistorialPacienteAsync(
        Guid pacienteId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.NotasMedicas.AsNoTracking()
            .Where(n => n.PacienteId == pacienteId)
            .OrderByDescending(n => n.FechaNota).ThenByDescending(n => n.HoraNota)
            .Join(db.HistoriasClinicas.AsNoTracking(),
                  n => n.HistoriaClinicaId, h => h.Id,
                  (n, h) => new { n, h })
            .Join(db.FormDefinitions.AsNoTracking(),
                  x => x.h.FormDefinitionId, f => f.Id,
                  (x, f) => new { x.n, x.h, f })
            .Select(x => new NotaMedicaTarjetaDto(
                x.n.Id, x.n.CodigoUnico, x.n.FechaNota, x.n.HoraNota, x.n.SessionNo,
                x.n.Contenido.Length > 200 ? x.n.Contenido.Substring(0, 200) + "..." : x.n.Contenido,
                x.n.EspecialistaNombre, x.n.Estado.ToString(), x.n.Criticidad.ToString(),
                x.f.Codigo, x.f.Nombre))
            .Take(200)
            .ToListAsync(ct);
    }

    public async Task<NotaMedicaDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.NotasMedicas.AsNoTracking()
            .Where(n => n.Id == id)
            .Select(n => Map(n))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<NotaMedicaDto>> ListarNotasCompletasPorPacienteAsync(
        Guid pacienteId, string? formatoCodigo, DateOnly? desde, DateOnly? hasta,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Base query: notas Definitivas del paciente. Join opcional con HC +
        // FormDefinition solo cuando hay filtro por formato.
        var q = db.NotasMedicas.AsNoTracking()
            .Where(n => n.PacienteId == pacienteId && n.Estado == NotaMedicaEstado.Definitivo);

        if (desde is DateOnly d1) { q = q.Where(n => n.FechaNota >= d1); }
        if (hasta is DateOnly d2) { q = q.Where(n => n.FechaNota <= d2); }

        if (!string.IsNullOrWhiteSpace(formatoCodigo))
        {
            var code = formatoCodigo.Trim();
            var hcIds = db.HistoriasClinicas.AsNoTracking()
                .Join(db.FormDefinitions.AsNoTracking(),
                      h => h.FormDefinitionId, f => f.Id,
                      (h, f) => new { h.Id, f.Codigo, f.CodigoSecundario })
                .Where(x => x.Codigo == code || x.CodigoSecundario == code)
                .Select(x => x.Id);
            q = q.Where(n => hcIds.Contains(n.HistoriaClinicaId));
        }

        return await q
            .OrderByDescending(n => n.FechaNota).ThenByDescending(n => n.HoraNota)
            .Select(n => Map(n))
            .ToListAsync(ct);
    }

    public async Task<ValidarHcParaNotaResult> ValidarHcParaNotaAsync(
        Guid pacienteId, string? formatoCodigo, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Regla: el profesional no puede crear notas de un servicio si el paciente
        // no tiene una Historia Clinica del formato que pide el servicio, y si esa
        // historia no esta dentro de la ventana de validez configurada por la
        // empresa (Config Empresa > Validez de Historia Clinica en meses).

        // 1) Buscar la HC mas reciente NO inactiva del paciente que ademas matchee
        //    el formato exigido (por Codigo o CodigoSecundario del FormDefinition).
        //    Si el servicio no trae formato configurado, dejamos pasar — no podemos
        //    forzar una regla sin saber que formato exigir.
        if (string.IsNullOrWhiteSpace(formatoCodigo))
        {
            // Falta data en el servicio. Buscamos cualquier HC activa como fallback.
            var hcAny = await db.HistoriasClinicas.AsNoTracking()
                .Where(h => h.PacienteId == pacienteId && h.Estado != HistoriaClinicaEstado.Inactiva)
                .OrderByDescending(h => h.FechaApertura)
                .FirstOrDefaultAsync(ct);
            if (hcAny is null)
            {
                return new ValidarHcParaNotaResult(false,
                    "El paciente no tiene historia clinica creada. Crea una historia clinica antes de registrar notas.",
                    null);
            }
            return await VerificarVigenciaAsync(hcAny, ct);
        }

        var codigo = formatoCodigo.Trim();
        var hc = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.PacienteId == pacienteId && h.Estado != HistoriaClinicaEstado.Inactiva)
            .Join(db.FormDefinitions.AsNoTracking(),
                  h => h.FormDefinitionId, f => f.Id,
                  (h, f) => new { h, f })
            .Where(x => x.f.Codigo == codigo || x.f.CodigoSecundario == codigo)
            .OrderByDescending(x => x.h.FechaApertura)
            .Select(x => x.h)
            .FirstOrDefaultAsync(ct);

        if (hc is null)
        {
            return new ValidarHcParaNotaResult(false,
                $"El servicio requiere una historia clinica con formato '{codigo}'. " +
                "El paciente no tiene una. Crea la historia clinica primero desde el modulo Historia Medica.",
                null);
        }

        return await VerificarVigenciaAsync(hc, ct);
    }

    private async Task<ValidarHcParaNotaResult> VerificarVigenciaAsync(
        HistoriaClinica hc, CancellationToken ct)
    {
        var meses = await clinica.GetMesesValidezHistoriaClinicaAsync(ct);
        if (meses <= 0) { return new ValidarHcParaNotaResult(true, "OK", hc.Id); }
        var corte = DateTimeOffset.UtcNow.AddMonths(-meses);
        if (hc.FechaApertura < corte)
        {
            var antig = (DateTimeOffset.UtcNow - hc.FechaApertura).TotalDays / 30.0;
            return new ValidarHcParaNotaResult(false,
                $"La historia clinica del paciente esta vencida (abierta hace {antig:N1} meses, " +
                $"validez configurada: {meses} mes(es)). Crea una historia clinica nueva antes de registrar notas.",
                hc.Id);
        }
        return new ValidarHcParaNotaResult(true, "OK", hc.Id);
    }

    public async Task<NotaMedicaDto> GuardarAsync(
        GuardarNotaRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }

        NotaMedica entity;
        if (req.Id is Guid id)
        {
            entity = await db.NotasMedicas.FirstOrDefaultAsync(n => n.Id == id, ct)
                ?? throw new InvalidOperationException("Nota no encontrada.");
            // No se puede modificar una nota ya marcada como Definitivo.
            if (entity.Estado == NotaMedicaEstado.Definitivo)
            {
                throw new InvalidOperationException("La nota ya fue guardada como definitiva y no se puede modificar.");
            }
        }
        else
        {
            // Defensa en backend: aunque la UI ya valida al abrir el modal, comprobamos
            // de nuevo aqui que la HC objetivo este vigente. Esto bloquea el guardado si
            // alguien intenta postear sin pasar por el flujo. Solo aplica al crear.
            var hcCheck = await db.HistoriasClinicas.AsNoTracking()
                .FirstOrDefaultAsync(h => h.Id == req.HistoriaClinicaId, ct);
            if (hcCheck is null)
            {
                throw new InvalidOperationException(
                    "La historia clinica de destino no existe. Crea una historia clinica antes de registrar notas.");
            }
            if (hcCheck.Estado == HistoriaClinicaEstado.Inactiva)
            {
                throw new InvalidOperationException(
                    "La historia clinica esta inactiva. No se pueden agregar notas a una HC inactiva.");
            }
            var meses = await clinica.GetMesesValidezHistoriaClinicaAsync(ct);
            if (meses > 0 && hcCheck.FechaApertura < DateTimeOffset.UtcNow.AddMonths(-meses))
            {
                throw new InvalidOperationException(
                    $"La historia clinica esta vencida (validez: {meses} mes(es)). Crea una nueva HC antes de registrar notas.");
            }
            entity = new NotaMedica
            {
                TenantId = tid,
                HistoriaClinicaId = req.HistoriaClinicaId,
                PacienteId = req.PacienteId,
                AsignacionTurnoId = req.AsignacionTurnoId,
                SessionNo = req.SessionNo
            };
            db.NotasMedicas.Add(entity);
        }

        entity.FechaNota = req.FechaNota;
        entity.HoraNota = req.HoraNota;
        entity.Contenido = req.Contenido ?? "";
        entity.Estado = ParseEstado(req.Estado);
        entity.Criticidad = ParseCriticidad(req.Criticidad);
        entity.FirmaDataUrl = string.IsNullOrWhiteSpace(req.FirmaDataUrl) ? entity.FirmaDataUrl : req.FirmaDataUrl;
        entity.FirmaPacienteDataUrl = string.IsNullOrWhiteSpace(req.FirmaPacienteDataUrl) ? entity.FirmaPacienteDataUrl : req.FirmaPacienteDataUrl;
        // Solo seteamos el especialista en la creacion, no lo sobreescribimos
        // despues - el primer guardado marca quien hizo la nota.
        if (string.IsNullOrWhiteSpace(entity.EspecialistaNombre) && !string.IsNullOrWhiteSpace(req.EspecialistaNombre))
        {
            entity.EspecialistaNombre = req.EspecialistaNombre.Trim();
        }

        await db.SaveChangesAsync(ct);

        if (string.IsNullOrEmpty(entity.CodigoUnico))
        {
            // Id COMPLETO, no el prefijo de 8 hex del UUID v7: dos notas creadas en el mismo
            // milisegundo comparten los primeros 8 hex y colisionarian como "la misma nota".
            // Las notas no tienen consecutivo publico propio, asi que el respaldo es el id entero.
            entity.CodigoUnico = entity.Id.ToString();
            await db.SaveChangesAsync(ct);
        }
        return Map(entity);
    }

    public async Task<bool> EliminarAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.NotasMedicas.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (e is null) { return false; }
        if (e.Estado == NotaMedicaEstado.Definitivo)
        {
            throw new InvalidOperationException("No se puede eliminar una nota ya definitiva.");
        }
        db.NotasMedicas.Remove(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ActualizarCriticidadAsync(
        Guid id, string criticidad, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.NotasMedicas.FirstOrDefaultAsync(n => n.Id == id, ct);
        if (e is null) { return false; }
        e.Criticidad = ParseCriticidad(criticidad);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<NotaDocumentoDto>> ListarDocumentosAsync(
        Guid notaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.NotaMedicaDocumentos.AsNoTracking()
            .Where(d => d.NotaMedicaId == notaId)
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new NotaDocumentoDto(
                d.Id, d.NotaMedicaId, d.NombreOriginal, d.RutaArchivo,
                d.TipoMime, d.Tamano, d.Categoria, d.TipoTerapia, d.Mes,
                d.Anotaciones, d.CreatedAt, d.Subcategoria,
                db.PlatformUsers.Where(u => u.Id == d.CreatedBy).Select(u => u.DisplayName).FirstOrDefault(),
                d.FechaDocumento))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<DocumentoPacienteDto>> ListarDocumentosPorPacienteAsync(
        Guid pacienteId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await ProyectarDocumentosAsync(db,
            db.NotaMedicaDocumentos.AsNoTracking().Where(d => d.PacienteId == pacienteId),
            skip: null, take: null, incluirPaciente: false, ct);
    }

    public async Task<DocumentosGlobalPagina> ListarDocumentosGlobalAsync(
        DocumentosGlobalFiltro f, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // El filtro global de tenant (query filter) acota al tenant activo.
        var q = db.NotaMedicaDocumentos.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(f.Categoria))
        {
            if (f.Categoria == DocumentosGlobalFiltro.SinCategoria)
            {
                q = q.Where(d => d.Categoria == null || d.Categoria == "");
            }
            else
            {
                var cat = f.Categoria.Trim().ToLower();
                q = q.Where(d => d.Categoria != null && d.Categoria.ToLower() == cat);
            }
        }
        if (!string.IsNullOrWhiteSpace(f.Subcategoria))
        {
            var sub = f.Subcategoria.Trim().ToLower();
            q = q.Where(d => d.Subcategoria != null && d.Subcategoria.ToLower() == sub);
        }
        if (!string.IsNullOrWhiteSpace(f.Paciente))
        {
            var pac = f.Paciente.Trim().ToLower();
            var pacIds = db.Pacientes.AsNoTracking()
                .Where(p => p.NombreCompleto.ToLower().Contains(pac) || p.NumeroDocumento.ToLower().Contains(pac))
                .Select(p => p.Id);
            q = q.Where(d => pacIds.Contains(d.PacienteId));
        }
        if (!string.IsNullOrWhiteSpace(f.Texto))
        {
            var t = f.Texto.Trim().ToLower();
            q = q.Where(d => d.NombreOriginal.ToLower().Contains(t)
                             || (d.Anotaciones != null && d.Anotaciones.ToLower().Contains(t)));
        }
        // Con / sin historia de origen: un anexo de nota medica siempre cuelga de la HC de la nota.
        if (string.Equals(f.Historia, "con", StringComparison.OrdinalIgnoreCase))
        {
            q = q.Where(d => d.HistoriaClinicaId != null || d.NotaMedicaId != null);
        }
        else if (string.Equals(f.Historia, "sin", StringComparison.OrdinalIgnoreCase))
        {
            q = q.Where(d => d.HistoriaClinicaId == null && d.NotaMedicaId == null);
        }
        // Rango de fechas por dia de Bogota (UTC-5) -> limites en UTC.
        var bog = TimeSpan.FromHours(-5);
        var porFechaDoc = string.Equals(f.CampoFecha, "doc", StringComparison.OrdinalIgnoreCase);
        if (f.Desde is DateOnly d0)
        {
            var desde = new DateTimeOffset(d0.Year, d0.Month, d0.Day, 0, 0, 0, bog).ToUniversalTime();
            q = porFechaDoc ? q.Where(d => d.FechaDocumento >= desde) : q.Where(d => d.CreatedAt >= desde);
        }
        if (f.Hasta is DateOnly d1)
        {
            var hasta = new DateTimeOffset(d1.Year, d1.Month, d1.Day, 0, 0, 0, bog).AddDays(1).ToUniversalTime();
            q = porFechaDoc ? q.Where(d => d.FechaDocumento < hasta) : q.Where(d => d.CreatedAt < hasta);
        }

        var total = await q.CountAsync(ct);
        var tam = Math.Clamp(f.TamanoPagina, 10, 200);
        var pag = Math.Max(1, f.Pagina);
        var items = await ProyectarDocumentosAsync(db, q, (pag - 1) * tam, tam, incluirPaciente: true, ct);
        return new DocumentosGlobalPagina(items, total);
    }

    /// <summary>
    /// Proyeccion comun del listado de documentos (tab Documentos de Admision y modulo global):
    /// datos de la nota origen, usuario que subio y la HC de origen (consecutivo, fecha de
    /// atencion, formato). Orden: mas recientes primero.
    /// </summary>
    private static async Task<List<DocumentoPacienteDto>> ProyectarDocumentosAsync(
        IApplicationDbContext db, IQueryable<NotaMedicaDocumento> baseQ,
        int? skip, int? take, bool incluirPaciente, CancellationToken ct)
    {
        // EF Core 9 NO traduce .ToString() sobre un enum dentro de la proyeccion
        // (igual que el caso de Escalas en task #135). Materializamos primero los
        // datos primitivos + el enum tal cual, despues proyectamos al DTO en memoria.
        // LEFT JOIN via SelectMany + DefaultIfEmpty para incluir documentos "libres"
        // que no tienen NotaMedicaId (ej. firmas remotas capturadas desde el chat
        // WhatsApp del paciente sin nota especifica).
        var q = baseQ
            .GroupJoin(db.NotasMedicas.AsNoTracking(),
                  d => d.NotaMedicaId,
                  n => n.Id,
                  (d, ns) => new { d, ns })
            .SelectMany(x => x.ns.DefaultIfEmpty(),
                        (x, n) => new
                        {
                            x.d.Id, x.d.NotaMedicaId, x.d.HistoriaClinicaId, x.d.PacienteId, x.d.NombreOriginal, x.d.RutaArchivo,
                            x.d.TipoMime, x.d.Tamano, x.d.Categoria, x.d.Subcategoria, x.d.TipoTerapia, x.d.Mes,
                            x.d.Anotaciones, x.d.CreatedAt, x.d.FechaDocumento,
                            SubidoPor = db.PlatformUsers.Where(u => u.Id == x.d.CreatedBy).Select(u => u.DisplayName).FirstOrDefault(),
                            FechaNota = (DateOnly?)(n != null ? n.FechaNota : null),
                            CodigoUnico = n != null ? n.CodigoUnico : null,
                            EstadoNota = n != null ? (int?)n.Estado : null,
                            // HC de origen: la directa del documento o la de su nota medica.
                            HcOrigenId = x.d.HistoriaClinicaId ?? (n != null ? (Guid?)n.HistoriaClinicaId : null)
                        })
            .OrderByDescending(x => x.CreatedAt).ThenBy(x => x.Id);
        var paged = skip is int sk && take is int tk ? q.Skip(sk).Take(tk) : q;
        var raw = await paged.ToListAsync(ct);

        // Datos de la HC de origen (consecutivo, fecha de atencion, formato) en una sola consulta.
        var hcIds = raw.Where(x => x.HcOrigenId.HasValue).Select(x => x.HcOrigenId!.Value).Distinct().ToList();
        var hcs = hcIds.Count == 0
            ? new Dictionary<Guid, (long Consecutivo, DateTimeOffset? FechaAtencion, string? Formato, Guid? ProfesionalId)>()
            : (await db.HistoriasClinicas.AsNoTracking()
                .Where(h => hcIds.Contains(h.Id))
                .Select(h => new
                {
                    h.Id, h.Consecutivo, h.FechaAtencion, h.ProfesionalId,
                    Formato = h.FormDefinition != null ? h.FormDefinition.Codigo + " - " + h.FormDefinition.Nombre : null
                })
                .ToListAsync(ct))
              .ToDictionary(h => h.Id, h => (h.Consecutivo, h.FechaAtencion, h.Formato, h.ProfesionalId));

        // IMP-76: profesional de la HC de origen + sus subcategorias (modulo Profesionales).
        var profIds = hcs.Values.Where(v => v.ProfesionalId is Guid g && g != Guid.Empty)
            .Select(v => v.ProfesionalId!.Value).Distinct().ToList();
        var profNombres = new Dictionary<Guid, string>();
        var profSubcats = new Dictionary<Guid, string>();
        if (profIds.Count > 0)
        {
            profNombres = (await db.Profesionales.AsNoTracking()
                    .Where(p => profIds.Contains(p.Id))
                    .Select(p => new { p.Id, p.NombreCompleto })
                    .ToListAsync(ct))
                .ToDictionary(p => p.Id, p => p.NombreCompleto);
            profSubcats = (await db.ProfesionalSubCategorias.AsNoTracking()
                    .Where(ps => profIds.Contains(ps.ProfesionalId) && ps.SubCategoria != null)
                    .Select(ps => new { ps.ProfesionalId, ps.SubCategoria!.Nombre, ps.SubCategoria.Orden })
                    .ToListAsync(ct))
                .GroupBy(x => x.ProfesionalId)
                .ToDictionary(g => g.Key, g => string.Join(", ",
                    g.OrderBy(x => x.Orden).ThenBy(x => x.Nombre).Select(x => x.Nombre).Distinct()));
        }
        string? ProfDe(Guid? hcId) =>
            hcId is Guid h && hcs.TryGetValue(h, out var i) && i.ProfesionalId is Guid pid
            && profNombres.TryGetValue(pid, out var n) ? n : null;
        string? SubcatDe(Guid? hcId) =>
            hcId is Guid h && hcs.TryGetValue(h, out var i) && i.ProfesionalId is Guid pid
            && profSubcats.TryGetValue(pid, out var s) ? s : null;

        // Paciente de cada documento (solo la consulta global lo necesita).
        var pacs = new Dictionary<Guid, (string Nombre, string Documento)>();
        if (incluirPaciente && raw.Count > 0)
        {
            var pacIds = raw.Select(x => x.PacienteId).Distinct().ToList();
            pacs = (await db.Pacientes.AsNoTracking()
                    .Where(p => pacIds.Contains(p.Id))
                    .Select(p => new { p.Id, p.NombreCompleto, p.TipoDocumento, p.NumeroDocumento })
                    .ToListAsync(ct))
                .ToDictionary(p => p.Id, p => (p.NombreCompleto, p.TipoDocumento + " " + p.NumeroDocumento));
        }

        return raw
            .Select(x => new DocumentoPacienteDto(
                x.Id, x.NotaMedicaId, x.NombreOriginal, x.RutaArchivo,
                x.TipoMime, x.Tamano, x.Categoria, x.TipoTerapia, x.Mes,
                x.Anotaciones, x.CreatedAt,
                x.FechaNota, x.CodigoUnico,
                x.EstadoNota.HasValue ? ((Visal.Domain.Entities.NotaMedicaEstado)x.EstadoNota.Value).ToString() : null,
                // Editable = no atado a una NOTA medica. Incluye los adjuntos "Directo"
                // (subidos desde Admision o firmas del paciente) y los documentos externos
                // de una HC (p.ej. scans que llegan por WhatsApp). Los anexos de una nota
                // medica (NotaMedicaId != null) NO se reclasifican aqui.
                EsLibre: x.NotaMedicaId is null,
                Subcategoria: x.Subcategoria,
                SubidoPor: x.SubidoPor,
                FechaDocumento: x.FechaDocumento,
                HistoriaClinicaId: x.HcOrigenId,
                CodigoHc: x.HcOrigenId is Guid h1 && hcs.TryGetValue(h1, out var i1) ? CodigoPublico.Hc(i1.Consecutivo) : null,
                FechaAtencionHc: x.HcOrigenId is Guid h2 && hcs.TryGetValue(h2, out var i2) ? i2.FechaAtencion : null,
                FormatoHc: x.HcOrigenId is Guid h3 && hcs.TryGetValue(h3, out var i3) ? i3.Formato : null,
                ProfesionalHc: ProfDe(x.HcOrigenId),
                SubcategoriaProfesionalHc: SubcatDe(x.HcOrigenId),
                PacienteId: x.PacienteId,
                PacienteNombre: pacs.TryGetValue(x.PacienteId, out var p1) ? p1.Nombre : null,
                PacienteDocumento: pacs.TryGetValue(x.PacienteId, out var p2) ? p2.Documento : null))
            .ToList();
    }

    public async Task<IReadOnlyList<HcEnlazableDto>> ListarHcEnlazablesAsync(
        Guid pacienteId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var raw = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.PacienteId == pacienteId && h.Estado != HistoriaClinicaEstado.Inactiva)
            .OrderByDescending(h => h.FechaAtencion ?? h.FechaApertura)
            .Select(h => new
            {
                h.Id, h.Consecutivo, h.FechaAtencion, h.FechaApertura, h.Estado,
                FormatoCodigo = h.FormDefinition != null ? h.FormDefinition.Codigo : null,
                FormatoNombre = h.FormDefinition != null ? h.FormDefinition.Nombre : null,
                Profesional = h.Profesional != null ? h.Profesional.NombreCompleto : h.EspecialistaNombre
            })
            .ToListAsync(ct);

        // Archivos "Lista de firmas" por HC: atados directo a la HC o como anexo de una nota de
        // esa HC. Misma tipologia canonica que la columna "Historia con listado firmas" de Snapshots.
        var ids = raw.Select(h => h.Id).ToList();
        var firmas = ids.Count == 0
            ? new Dictionary<Guid, int>()
            : (await db.NotaMedicaDocumentos.AsNoTracking()
                .Where(d => d.PacienteId == pacienteId && d.Categoria != null && d.Categoria.ToLower() == "lista de firmas")
                .Select(d => new
                {
                    HcId = d.HistoriaClinicaId
                        ?? db.NotasMedicas.Where(n => n.Id == d.NotaMedicaId).Select(n => (Guid?)n.HistoriaClinicaId).FirstOrDefault()
                })
                .Where(x => x.HcId != null)
                .ToListAsync(ct))
              .GroupBy(x => x.HcId!.Value)
              .ToDictionary(g => g.Key, g => g.Count());

        return raw.Select(h => new HcEnlazableDto(
                h.Id, CodigoPublico.Hc(h.Consecutivo), h.FechaAtencion, h.FechaApertura,
                h.FormatoCodigo, h.FormatoNombre, h.Profesional, h.Estado.ToString(),
                firmas.GetValueOrDefault(h.Id)))
            .ToList();
    }

    public async Task EnlazarDocumentoAHistoriaAsync(
        Guid documentoId, Guid historiaClinicaId, bool usarFechaAtencion, Guid actor,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.NotaMedicaDocumentos.FirstOrDefaultAsync(d => d.Id == documentoId, ct)
            ?? throw new InvalidOperationException("Documento no encontrado.");
        if (e.NotaMedicaId is not null)
        {
            throw new InvalidOperationException("El documento es anexo de una nota medica; ya pertenece a la historia de esa nota.");
        }
        if (e.HistoriaClinicaId is not null)
        {
            throw new InvalidOperationException("El documento ya esta enlazado a una historia clinica.");
        }
        // Validacion cruzada: la HC debe ser del MISMO paciente del documento (y del tenant
        // activo, por el filtro global). Evita enlazar con IDs arbitrarios.
        var hc = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Id == historiaClinicaId && h.PacienteId == e.PacienteId)
            .Select(h => new { h.Consecutivo, h.FechaAtencion, h.Estado })
            .FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Historia clinica no encontrada o no pertenece al paciente del documento.");
        if (hc.Estado == HistoriaClinicaEstado.Inactiva)
        {
            throw new InvalidOperationException("No se puede enlazar a una historia clinica inactiva.");
        }

        var fechaAntes = e.FechaDocumento;
        e.HistoriaClinicaId = historiaClinicaId;
        if (usarFechaAtencion && hc.FechaAtencion is DateTimeOffset fa)
        {
            e.FechaDocumento = fa.ToUniversalTime();
        }
        audit.Write(db, actor, "documento-paciente.enlazar-hc", "NotaMedicaDocumento", e.Id,
            new { HistoriaClinicaId = (Guid?)null, FechaDocumento = fechaAntes },
            new { HistoriaClinicaId = historiaClinicaId, Hc = CodigoPublico.Hc(hc.Consecutivo), e.FechaDocumento, e.NombreOriginal },
            tenant.TenantId);
        await db.SaveChangesAsync(ct);
    }

    public async Task<NotaDocumentoDto> AdjuntarDocumentoAsync(
        AdjuntarDocumentoRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        // Resolver PacienteId desde la nota para que el documento quede asociado
        // tambien al paciente (visible desde el tab Documentos de Admision).
        var pacienteId = await db.NotasMedicas.AsNoTracking()
            .Where(n => n.Id == req.NotaMedicaId)
            .Select(n => n.PacienteId)
            .FirstOrDefaultAsync(ct);
        if (pacienteId == Guid.Empty) { throw new InvalidOperationException("Nota medica no encontrada."); }
        var entity = new NotaMedicaDocumento
        {
            TenantId = tid,
            NotaMedicaId = req.NotaMedicaId,
            PacienteId = pacienteId,
            NombreOriginal = req.NombreOriginal,
            RutaArchivo = req.RutaArchivo,
            TipoMime = req.TipoMime,
            Tamano = req.Tamano,
            Categoria = req.Categoria,
            TipoTerapia = req.TipoTerapia,
            Mes = req.Mes,
            Anotaciones = req.Anotaciones
        };
        db.NotaMedicaDocumentos.Add(entity);
        await db.SaveChangesAsync(ct);
        return new NotaDocumentoDto(
            entity.Id, entity.NotaMedicaId, entity.NombreOriginal, entity.RutaArchivo,
            entity.TipoMime, entity.Tamano, entity.Categoria, entity.TipoTerapia, entity.Mes,
            entity.Anotaciones, entity.CreatedAt);
    }

    public async Task<IReadOnlyList<NotaDocumentoDto>> ListarDocumentosPorHistoriaAsync(
        Guid historiaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.NotaMedicaDocumentos.AsNoTracking()
            .Where(d => d.HistoriaClinicaId == historiaId)
            .OrderByDescending(d => d.CreatedAt)
            .Select(d => new NotaDocumentoDto(
                d.Id, d.NotaMedicaId, d.NombreOriginal, d.RutaArchivo,
                d.TipoMime, d.Tamano, d.Categoria, d.TipoTerapia, d.Mes,
                d.Anotaciones, d.CreatedAt, d.Subcategoria,
                // Nombre del usuario que subio el archivo (CreatedBy = PlatformUser.Id).
                db.PlatformUsers.Where(u => u.Id == d.CreatedBy).Select(u => u.DisplayName).FirstOrDefault(),
                d.FechaDocumento))
            .ToListAsync(ct);
    }

    public async Task<NotaDocumentoDto> AdjuntarDocumentoHcAsync(
        AdjuntarDocumentoHcRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        // Valida que la HC exista y pertenezca al paciente. La validacion cruzada
        // evita que un actor con acceso al tenant pueda enlazar un documento a una
        // HC de otro paciente pasando IDs arbitrarios.
        var hc = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Id == req.HistoriaClinicaId && h.PacienteId == req.PacienteId)
            .Select(h => new { h.FechaAtencion })
            .FirstOrDefaultAsync(ct);
        if (hc is null) { throw new InvalidOperationException("Historia clinica no encontrada o no coincide con el paciente."); }
        var entity = new NotaMedicaDocumento
        {
            TenantId = tid,
            NotaMedicaId = null,
            HistoriaClinicaId = req.HistoriaClinicaId,
            PacienteId = req.PacienteId,
            NombreOriginal = req.NombreOriginal,
            RutaArchivo = req.RutaArchivo,
            TipoMime = req.TipoMime,
            Tamano = req.Tamano,
            Categoria = req.Categoria,
            Subcategoria = string.IsNullOrWhiteSpace(req.Subcategoria) ? null : req.Subcategoria.Trim(),
            Anotaciones = req.Anotaciones,
            // Fecha del documento: la que mande la UI, si no la fecha de atencion de la HC,
            // y como ultimo recurso el momento de la carga.
            FechaDocumento = (req.FechaDocumento ?? hc.FechaAtencion ?? DateTimeOffset.UtcNow).ToUniversalTime()
        };
        db.NotaMedicaDocumentos.Add(entity);
        await db.SaveChangesAsync(ct);
        // El interceptor estampa CreatedBy = usuario actual; resolvemos su nombre para la card.
        var subidoPor = entity.CreatedBy is Guid cb
            ? await db.PlatformUsers.AsNoTracking().Where(u => u.Id == cb).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        return new NotaDocumentoDto(
            entity.Id, entity.NotaMedicaId, entity.NombreOriginal, entity.RutaArchivo,
            entity.TipoMime, entity.Tamano, entity.Categoria, entity.TipoTerapia, entity.Mes,
            entity.Anotaciones, entity.CreatedAt, entity.Subcategoria, subidoPor, entity.FechaDocumento);
    }

    public async Task<NotaDocumentoDto> AdjuntarDocumentoPacienteAsync(
        AdjuntarDocumentoPacienteRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        // Verifica que el paciente exista y este en el tenant activo (evita
        // pasar un PacienteId arbitrario de otro tenant).
        var pacienteExiste = await db.Pacientes.AsNoTracking()
            .AnyAsync(p => p.Id == req.PacienteId, ct);
        if (!pacienteExiste) { throw new InvalidOperationException("Paciente no encontrado."); }
        var entity = new NotaMedicaDocumento
        {
            TenantId = tid,
            NotaMedicaId = null,
            HistoriaClinicaId = null,
            PacienteId = req.PacienteId,
            NombreOriginal = req.NombreOriginal,
            RutaArchivo = req.RutaArchivo,
            TipoMime = req.TipoMime,
            Tamano = req.Tamano,
            Categoria = req.Categoria,
            Subcategoria = string.IsNullOrWhiteSpace(req.Subcategoria) ? null : req.Subcategoria.Trim(),
            Anotaciones = req.Anotaciones,
            // Sin HC de origen: la fecha del documento arranca en la que mande la UI,
            // o el momento de la carga.
            FechaDocumento = (req.FechaDocumento ?? DateTimeOffset.UtcNow).ToUniversalTime()
        };
        db.NotaMedicaDocumentos.Add(entity);
        await db.SaveChangesAsync(ct);
        var subidoPor = entity.CreatedBy is Guid cb
            ? await db.PlatformUsers.AsNoTracking().Where(u => u.Id == cb).Select(u => u.DisplayName).FirstOrDefaultAsync(ct)
            : null;
        return new NotaDocumentoDto(
            entity.Id, entity.NotaMedicaId, entity.NombreOriginal, entity.RutaArchivo,
            entity.TipoMime, entity.Tamano, entity.Categoria, entity.TipoTerapia, entity.Mes,
            entity.Anotaciones, entity.CreatedAt, entity.Subcategoria, subidoPor, entity.FechaDocumento);
    }

    public async Task<bool> ActualizarCategoriaDocumentoAsync(
        Guid documentoId, string? categoria, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.NotaMedicaDocumentos.FirstOrDefaultAsync(d => d.Id == documentoId, ct);
        if (e is null) { return false; }

        // La edicion de categoria aplica a documentos NO atados a una nota medica:
        // adjuntos "Directo" (subidos desde Admision o firmas del paciente) y documentos
        // externos de una HC (p.ej. scans que llegan por WhatsApp). Los anexos de una
        // NOTA medica (NotaMedicaId != null) NO se reclasifican aqui (su tipologia es
        // parte del documento clinico de la nota).
        if (e.NotaMedicaId is not null)
        {
            throw new InvalidOperationException(
                "Solo se puede cambiar la categoria de documentos directos o externos de una historia clinica, no de los anexos de una nota medica.");
        }

        var nueva = string.IsNullOrWhiteSpace(categoria) ? null : categoria.Trim();
        if (e.Categoria == nueva) { return true; }
        e.Categoria = nueva;
        // La subcategoria pertenece a la tipologia: al cambiar de tipologia la subcategoria
        // anterior deja de ser valida, asi que se limpia.
        e.Subcategoria = null;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ActualizarSubcategoriaDocumentoAsync(
        Guid documentoId, string? subcategoria, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.NotaMedicaDocumentos.FirstOrDefaultAsync(d => d.Id == documentoId, ct);
        if (e is null) { return false; }
        // Mismo gate que la categoria: solo documentos no atados a una nota medica.
        if (e.NotaMedicaId is not null)
        {
            throw new InvalidOperationException(
                "Solo se puede cambiar la subcategoria de documentos directos o externos de una historia clinica, no de los anexos de una nota medica.");
        }
        var nueva = string.IsNullOrWhiteSpace(subcategoria) ? null : subcategoria.Trim();
        if (e.Subcategoria == nueva) { return true; }
        e.Subcategoria = nueva;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ActualizarDocumentoEditableAsync(
        Guid documentoId, string? categoria, string? subcategoria, string? anotaciones,
        DateTimeOffset? fechaDocumento, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.NotaMedicaDocumentos.FirstOrDefaultAsync(d => d.Id == documentoId, ct);
        if (e is null) { return false; }
        if (e.NotaMedicaId is not null)
        {
            throw new InvalidOperationException(
                "Solo se pueden editar los metadatos de documentos directos o externos de una historia clinica, no de los anexos de una nota medica.");
        }
        e.Categoria = string.IsNullOrWhiteSpace(categoria) ? null : categoria.Trim();
        e.Subcategoria = string.IsNullOrWhiteSpace(subcategoria) ? null : subcategoria.Trim();
        e.Anotaciones = string.IsNullOrWhiteSpace(anotaciones) ? null : anotaciones.Trim();
        // Npgsql exige offset 0 (UTC) para timestamptz; la UI construye la fecha en Bogota (-5).
        e.FechaDocumento = fechaDocumento?.ToUniversalTime();
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> EliminarDocumentoAsync(Guid documentoId, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await db.NotaMedicaDocumentos.FirstOrDefaultAsync(d => d.Id == documentoId, ct);
        if (e is null) { return false; }
        db.NotaMedicaDocumentos.Remove(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static NotaMedicaDto Map(NotaMedica n) => new(
        n.Id, n.HistoriaClinicaId, n.PacienteId, n.CodigoUnico,
        n.FechaNota, n.HoraNota, n.SessionNo, n.Contenido,
        n.EspecialistaNombre, n.Estado.ToString(), n.Criticidad.ToString(),
        n.FirmaDataUrl, n.FirmaPacienteDataUrl, n.CreatedAt);

    private static NotaMedicaEstado ParseEstado(string? s) =>
        Enum.TryParse<NotaMedicaEstado>(s, true, out var v) ? v : NotaMedicaEstado.Parcial;

    private static NotaMedicaCriticidad ParseCriticidad(string? s) =>
        Enum.TryParse<NotaMedicaCriticidad>(s, true, out var v) ? v : NotaMedicaCriticidad.Estable;
}
