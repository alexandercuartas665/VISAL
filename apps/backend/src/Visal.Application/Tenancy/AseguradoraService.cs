using Visal.Application.Common;
using Visal.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Visal.Application.Tenancy;

// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class AseguradoraService : IAseguradoraService
{
    private readonly IApplicationDbContextFactory _dbFactory;
    private readonly ITenantContext _tenant;

    private readonly IAuditWriter? _audit;

    public AseguradoraService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter? audit = null)
    {
        _dbFactory = dbFactory;
        _tenant = tenant;
        _audit = audit;
    }

    // ── Aseguradoras ──
    public async Task<IReadOnlyList<AseguradoraDto>> ListAseguradorasAsync(bool soloConContratoVigente = false, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        // Contrato vigente = Estado ACTIVO Y (fecha_inicial NULL o <= hoy) Y (fecha_final NULL o >= hoy).
        // Cuando soloConContratoVigente=false devolvemos todas (comportamiento legacy).
        var hoy = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var q = db.Aseguradoras.AsNoTracking();
        if (soloConContratoVigente)
        {
            q = q.Where(a => db.ContratosAseguradora.Any(c =>
                c.AseguradoraId == a.Id
                && c.Estado.ToUpper() == "ACTIVO"
                && (c.FechaInicial == null || c.FechaInicial <= hoy)
                && (c.FechaFinal == null || c.FechaFinal >= hoy)));
        }
        return await q.OrderBy(a => a.Nombre)
            .Select(a => new AseguradoraDto(a.Id, a.Codigo, a.Tipo, a.Nombre, a.Nit, a.Regimen,
                db.ContratosAseguradora.Count(c => c.AseguradoraId == a.Id)))
            .ToListAsync(ct);
    }

    public async Task<AseguradoraDetailDto?> GetAseguradoraAsync(Guid id, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        return await db.Aseguradoras.AsNoTracking().Where(a => a.Id == id)
            .Select(a => new AseguradoraDetailDto(a.Id, a.Codigo, a.Tipo, a.Nombre, a.CodigoMovilidad,
                a.Nit, a.Regimen, a.CodInt, a.Descripcion, a.CorreoFacturacion))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<AseguradoraDetailDto?> SaveAseguradoraAsync(SaveAseguradoraRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var codigo = (req.Codigo ?? "").Trim();
        var nombre = (req.Nombre ?? "").Trim();
        if (codigo.Length == 0 || nombre.Length == 0)
        {
            throw new InvalidOperationException("El codigo y el nombre de la aseguradora son obligatorios.");
        }

        Aseguradora entity;
        if (req.Id is Guid id)
        {
            entity = await db.Aseguradoras.FirstOrDefaultAsync(a => a.Id == id, ct)
                ?? throw new InvalidOperationException("Aseguradora no encontrada.");
            if (await db.Aseguradoras.AnyAsync(a => a.Codigo == codigo && a.Id != id, ct))
            {
                throw new InvalidOperationException($"Ya existe otra aseguradora con el codigo '{codigo}'.");
            }
        }
        else
        {
            if (_tenant.TenantId is not Guid tid) { return null; }
            if (await db.Aseguradoras.AnyAsync(a => a.Codigo == codigo, ct))
            {
                throw new InvalidOperationException($"Ya existe una aseguradora con el codigo '{codigo}'.");
            }
            entity = new Aseguradora { TenantId = tid };
            db.Aseguradoras.Add(entity);
        }

        entity.Codigo = codigo;
        entity.Tipo = string.IsNullOrWhiteSpace(req.Tipo) ? "EPS" : req.Tipo.Trim();
        entity.Nombre = nombre;
        entity.CodigoMovilidad = req.CodigoMovilidad?.Trim();
        entity.Nit = req.Nit?.Trim();
        entity.Regimen = req.Regimen?.Trim();
        entity.CodInt = req.CodInt?.Trim();
        entity.Descripcion = req.Descripcion?.Trim();
        entity.CorreoFacturacion = req.CorreoFacturacion?.Trim();

        await db.SaveChangesAsync(ct);
        return new AseguradoraDetailDto(entity.Id, entity.Codigo, entity.Tipo, entity.Nombre,
            entity.CodigoMovilidad, entity.Nit, entity.Regimen, entity.CodInt, entity.Descripcion,
            entity.CorreoFacturacion);
    }

    public async Task<bool> DeleteAseguradoraAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var e = await db.Aseguradoras.FirstOrDefaultAsync(a => a.Id == id, ct);
        if (e is null) { return false; }
        db.Aseguradoras.Remove(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Import Excel de aseguradoras. MERGE por CODIGO (case-insensitive).</summary>
    public async Task<AseguradorasImportResult> ImportAseguradorasAsync(IReadOnlyList<AseguradoraImportRow> rows, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        if (_tenant.TenantId is not Guid tid) { return new AseguradorasImportResult(0, 0, rows.Count); }
        int creadas = 0, actualizadas = 0, omitidas = 0;
        // Cargar existentes indexados por codigo UPPER
        var existentes = await db.Aseguradoras
            .Where(a => a.TenantId == tid)
            .ToDictionaryAsync(a => a.Codigo.Trim().ToUpperInvariant(), a => a, ct);
        foreach (var r in rows)
        {
            var codigo = r.Codigo?.Trim();
            var tipo   = r.Tipo?.Trim();
            var nombre = r.Nombre?.Trim();
            if (string.IsNullOrWhiteSpace(codigo) || string.IsNullOrWhiteSpace(tipo) || string.IsNullOrWhiteSpace(nombre))
            {
                omitidas++;
                continue;
            }
            var key = codigo.ToUpperInvariant();
            if (existentes.TryGetValue(key, out var e))
            {
                // Actualizar solo campos con valor (no vaciar los existentes).
                e.Tipo = tipo;
                e.Nombre = nombre;
                if (!string.IsNullOrWhiteSpace(r.Nit))               { e.Nit = r.Nit.Trim(); }
                if (!string.IsNullOrWhiteSpace(r.Regimen))           { e.Regimen = r.Regimen.Trim(); }
                if (!string.IsNullOrWhiteSpace(r.CodigoMovilidad))   { e.CodigoMovilidad = r.CodigoMovilidad.Trim(); }
                if (!string.IsNullOrWhiteSpace(r.CodInt))            { e.CodInt = r.CodInt.Trim(); }
                if (!string.IsNullOrWhiteSpace(r.Descripcion))       { e.Descripcion = r.Descripcion.Trim(); }
                if (!string.IsNullOrWhiteSpace(r.CorreoFacturacion)) { e.CorreoFacturacion = r.CorreoFacturacion.Trim(); }
                actualizadas++;
            }
            else
            {
                var nueva = new Aseguradora
                {
                    TenantId = tid,
                    Codigo = codigo,
                    Tipo = tipo,
                    Nombre = nombre,
                    Nit = string.IsNullOrWhiteSpace(r.Nit) ? null : r.Nit.Trim(),
                    Regimen = string.IsNullOrWhiteSpace(r.Regimen) ? null : r.Regimen.Trim(),
                    CodigoMovilidad = string.IsNullOrWhiteSpace(r.CodigoMovilidad) ? null : r.CodigoMovilidad.Trim(),
                    CodInt = string.IsNullOrWhiteSpace(r.CodInt) ? null : r.CodInt.Trim(),
                    Descripcion = string.IsNullOrWhiteSpace(r.Descripcion) ? null : r.Descripcion.Trim(),
                    CorreoFacturacion = string.IsNullOrWhiteSpace(r.CorreoFacturacion) ? null : r.CorreoFacturacion.Trim(),
                };
                db.Aseguradoras.Add(nueva);
                existentes[key] = nueva; // evita duplicados dentro del mismo import
                creadas++;
            }
        }
        if (creadas + actualizadas > 0) { await db.SaveChangesAsync(ct); }
        return new AseguradorasImportResult(creadas, actualizadas, omitidas);
    }

    // ── Contratos ──
    public async Task<IReadOnlyList<ContratoDto>> ListContratosAsync(Guid aseguradoraId, bool soloVigentes = false, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var hoy = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var q = db.ContratosAseguradora.AsNoTracking()
            .Where(c => c.AseguradoraId == aseguradoraId);
        if (soloVigentes)
        {
            q = q.Where(c => c.Estado.ToUpper() == "ACTIVO"
                          && (c.FechaInicial == null || c.FechaInicial <= hoy)
                          && (c.FechaFinal == null || c.FechaFinal >= hoy));
        }
        return await q.OrderBy(c => c.CodigoContrato)
            .Select(c => new ContratoDto(c.Id, c.AseguradoraId, c.CodigoContrato, c.FechaInicial, c.FechaFinal, c.Estado, c.Prorroga, c.RequierePdfAutorizacion, c.Cucon, c.TipoContrato))
            .ToListAsync(ct);
    }

    // ── Contrato x Sucursales (CS-1) ──
    public async Task<IReadOnlyList<ContratoSucursalDto>> ListContratoSucursalesAsync(Guid contratoId, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        return await (from cs in db.ContratoSucursales.AsNoTracking()
                      join s in db.Sucursales.AsNoTracking() on cs.SucursalId equals s.Id
                      where cs.ContratoAseguradoraId == contratoId
                      orderby s.Nombre
                      select new ContratoSucursalDto(cs.ContratoAseguradoraId, cs.SucursalId, s.Nombre))
                     .ToListAsync(ct);
    }

    public async Task GuardarContratoSucursalesAsync(Guid contratoId, IReadOnlyList<Guid> sucursalIds, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        if (_tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Tenant no detectado."); }
        var existentes = await db.ContratoSucursales
            .Where(cs => cs.ContratoAseguradoraId == contratoId)
            .ToListAsync(ct);
        if (existentes.Count > 0) { db.ContratoSucursales.RemoveRange(existentes); }
        foreach (var sid in sucursalIds.Distinct())
        {
            db.ContratoSucursales.Add(new ContratoSucursal
            {
                TenantId = tid,
                ContratoAseguradoraId = contratoId,
                SucursalId = sid,
                CreatedAt = DateTimeOffset.UtcNow,
                CreatedBy = actor,
            });
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<ContratoDto?> SaveContratoAsync(SaveContratoRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var codigo = (req.CodigoContrato ?? "").Trim();
        if (codigo.Length == 0) { throw new InvalidOperationException("El codigo del contrato es obligatorio."); }
        if (req.TipoContrato is null) { throw new InvalidOperationException("El tipo de contrato es obligatorio (Subsidiado o Contributivo)."); }

        // Unicidad del codigo de contrato POR TENANT. Dos contratos con el mismo
        // codigo (aunque sean de aseguradoras distintas) rompen la resolucion por
        // codigo: la asignacion congela el codigo como texto y el match por string
        // se vuelve ambiguo (se puede congelar la EPS equivocada). Case-insensitive,
        // excluyendo el propio contrato al editar. El filtro global ya acota al tenant.
        var idActual = req.Id ?? Guid.Empty;
        var codigoUpper = codigo.ToUpperInvariant();
        var duplicado = await db.ContratosAseguradora.AsNoTracking()
            .AnyAsync(c => c.Id != idActual
                        && c.CodigoContrato != null
                        && c.CodigoContrato.ToUpper() == codigoUpper, ct);
        if (duplicado)
        {
            throw new InvalidOperationException(
                $"Ya existe un contrato con el codigo '{codigo}'. El codigo de contrato debe ser unico.");
        }

        ContratoAseguradora entity;
        if (req.Id is Guid id)
        {
            entity = await db.ContratosAseguradora.FirstOrDefaultAsync(c => c.Id == id, ct)
                ?? throw new InvalidOperationException("Contrato no encontrado.");
        }
        else
        {
            if (_tenant.TenantId is not Guid tid) { return null; }
            // El filtro global garantiza que la aseguradora pertenece al tenant activo.
            if (!await db.Aseguradoras.AnyAsync(a => a.Id == req.AseguradoraId, ct)) { return null; }
            entity = new ContratoAseguradora { TenantId = tid, AseguradoraId = req.AseguradoraId };
            db.ContratosAseguradora.Add(entity);
        }

        entity.CodigoContrato = codigo;
        entity.FechaInicial = req.FechaInicial;
        entity.FechaFinal = req.FechaFinal;
        entity.Estado = string.IsNullOrWhiteSpace(req.Estado) ? "ACTIVO" : req.Estado.Trim();
        entity.Prorroga = req.Prorroga;
        entity.RequierePdfAutorizacion = req.RequierePdfAutorizacion;
        entity.Cucon = string.IsNullOrWhiteSpace(req.Cucon) ? null : req.Cucon.Trim();
        entity.TipoContrato = req.TipoContrato;

        await db.SaveChangesAsync(ct);
        return new ContratoDto(entity.Id, entity.AseguradoraId, entity.CodigoContrato, entity.FechaInicial, entity.FechaFinal, entity.Estado, entity.Prorroga, entity.RequierePdfAutorizacion, entity.Cucon, entity.TipoContrato);
    }

    public async Task<bool> DeleteContratoAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var e = await db.ContratosAseguradora.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (e is null) { return false; }
        db.ContratosAseguradora.Remove(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // ── Servicios ──
    public async Task<IReadOnlyList<ServicioDto>> ListServiciosAsync(Guid contratoId, string? filtro, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var q = db.ServiciosContrato.AsNoTracking().Where(s => s.ContratoId == contratoId);
        if (!string.IsNullOrWhiteSpace(filtro))
        {
            var f = filtro.Trim().ToLower();
            q = q.Where(s =>
                (s.Descripcion != null && s.Descripcion.ToLower().Contains(f)) ||
                (s.CodigoServicio != null && s.CodigoServicio.ToLower().Contains(f)) ||
                (s.CodigoInterno != null && s.CodigoInterno.ToLower().Contains(f)) ||
                (s.Historia != null && s.Historia.ToLower().Contains(f)) ||
                (s.Modulo != null && s.Modulo.ToLower().Contains(f)) ||
                (s.Especialidad != null && s.Especialidad.ToLower().Contains(f)) ||
                (s.Sede != null && s.Sede.ToLower().Contains(f)));
        }
        return await q.OrderBy(s => s.Descripcion)
            .Select(s => new ServicioDto(s.Id, s.ContratoId, s.Sede, s.Historia,
                s.PaqueteId,
                s.PaqueteId != null ? db.Paquetes.Where(p => p.Id == s.PaqueteId).Select(p => p.Codigo).FirstOrDefault() : null,
                s.CodigoServicio, s.CodigoInterno,
                s.Descripcion, s.Tarifa, s.Modulo, s.Especialidad, s.Modalidad, s.Clasificacion, s.Observaciones,
                s.Finalidad, s.CausaExterna, s.ModalidadAtencion, s.ViaIngreso, s.GrupoServicios, s.Servicios, s.ValorTotal,
                s.ModalidadFacturacion, s.GrupoServicioFacturacion, s.ServicioFacturacion,
                s.CodOtroServicio, s.TipoArchivoRips))
            .ToListAsync(ct);
    }

    public async Task<ServicioDto?> SaveServicioAsync(SaveServicioRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        ServicioContrato entity;
        if (req.Id is Guid id)
        {
            entity = await db.ServiciosContrato.FirstOrDefaultAsync(s => s.Id == id, ct)
                ?? throw new InvalidOperationException("Servicio no encontrado.");
        }
        else
        {
            if (_tenant.TenantId is not Guid tid) { return null; }
            if (!await db.ContratosAseguradora.AnyAsync(c => c.Id == req.ContratoId, ct)) { return null; }
            entity = new ServicioContrato { TenantId = tid, ContratoId = req.ContratoId };
            db.ServiciosContrato.Add(entity);
        }

        entity.Sede = req.Sede?.Trim();
        entity.Historia = req.Historia?.Trim();
        entity.PaqueteId = req.PaqueteId;
        entity.CodigoServicio = req.CodigoServicio?.Trim();
        entity.CodigoInterno = req.CodigoInterno?.Trim();
        entity.Descripcion = req.Descripcion?.Trim();
        entity.Tarifa = req.Tarifa;
        entity.Modulo = req.Modulo?.Trim();
        entity.Especialidad = req.Especialidad?.Trim();
        entity.Modalidad = req.Modalidad?.Trim();
        entity.Clasificacion = req.Clasificacion?.Trim();
        entity.Observaciones = req.Observaciones?.Trim();
        // RIPS Res 2275 + ValorTotal (Fase 4 Facturacion).
        entity.Finalidad = req.Finalidad?.Trim();
        entity.CausaExterna = req.CausaExterna?.Trim();
        entity.ModalidadAtencion = req.ModalidadAtencion?.Trim();
        entity.ViaIngreso = req.ViaIngreso?.Trim();
        entity.GrupoServicios = req.GrupoServicios?.Trim();
        entity.Servicios = req.Servicios?.Trim();
        entity.ValorTotal = req.ValorTotal;
        entity.ModalidadFacturacion = req.ModalidadFacturacion?.Trim();
        entity.GrupoServicioFacturacion = req.GrupoServicioFacturacion?.Trim();
        entity.ServicioFacturacion = req.ServicioFacturacion?.Trim();
        entity.CodOtroServicio = req.CodOtroServicio?.Trim();
        entity.TipoArchivoRips = string.IsNullOrWhiteSpace(req.TipoArchivoRips) ? null : req.TipoArchivoRips.Trim().ToUpperInvariant();

        await db.SaveChangesAsync(ct);
        var paqueteCod = entity.PaqueteId is Guid pid
            ? await db.Paquetes.Where(p => p.Id == pid).Select(p => p.Codigo).FirstOrDefaultAsync(ct)
            : null;
        return new ServicioDto(entity.Id, entity.ContratoId, entity.Sede, entity.Historia,
            entity.PaqueteId, paqueteCod,
            entity.CodigoServicio, entity.CodigoInterno,
            entity.Descripcion, entity.Tarifa, entity.Modulo, entity.Especialidad, entity.Modalidad, entity.Clasificacion, entity.Observaciones,
            entity.Finalidad, entity.CausaExterna, entity.ModalidadAtencion, entity.ViaIngreso, entity.GrupoServicios, entity.Servicios, entity.ValorTotal,
            entity.ModalidadFacturacion, entity.GrupoServicioFacturacion, entity.ServicioFacturacion,
            entity.CodOtroServicio, entity.TipoArchivoRips);
    }

    public async Task<bool> DeleteServicioAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var e = await db.ServiciosContrato.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (e is null) { return false; }
        db.ServiciosContrato.Remove(e);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // -- Carga de servicios por Excel (IMP-118) --

    /// <summary>Campo de texto de la carga: nombre visible, tope de la columna, lectura de la fila y del servicio.</summary>
    private sealed record CampoCarga(string Nombre, int Max, Func<ServicioImportRow, string?> DeFila,
        Func<ServicioContrato, string?> DeServicio, Action<ServicioContrato, string?> Poner);

    private static readonly CampoCarga[] CamposCarga =
    [
        new("Codigo", 40, r => r.CodigoServicio, s => s.CodigoServicio, (s, v) => s.CodigoServicio = v),
        new("Descripcion", 300, r => r.Descripcion, s => s.Descripcion, (s, v) => s.Descripcion = v),
        new("Sede", 200, r => r.Sede, s => s.Sede, (s, v) => s.Sede = v),
        new("Historia", 40, r => r.Historia, s => s.Historia, (s, v) => s.Historia = v),
        new("Cod. interno", 40, r => r.CodigoInterno, s => s.CodigoInterno, (s, v) => s.CodigoInterno = v),
        new("Modulo", 80, r => r.Modulo, s => s.Modulo, (s, v) => s.Modulo = v),
        new("Especialidad", 80, r => r.Especialidad, s => s.Especialidad, (s, v) => s.Especialidad = v),
        new("Modalidad", 80, r => r.Modalidad, s => s.Modalidad, (s, v) => s.Modalidad = v),
        new("Clasificacion", 80, r => r.Clasificacion, s => s.Clasificacion, (s, v) => s.Clasificacion = v),
        new("Observaciones", 1000, r => r.Observaciones, s => s.Observaciones, (s, v) => s.Observaciones = v),
        new("Cod. finalidad", 10, r => r.Finalidad, s => s.Finalidad, (s, v) => s.Finalidad = v),
        new("Cod. otro servicio", 10, r => r.CodOtroServicio, s => s.CodOtroServicio, (s, v) => s.CodOtroServicio = v),
        new("Cod. modalidad atencion", 80, r => r.ModalidadFacturacion, s => s.ModalidadFacturacion, (s, v) => s.ModalidadFacturacion = v),
        new("Cod. grupo servicio", 120, r => r.GrupoServicioFacturacion, s => s.GrupoServicioFacturacion, (s, v) => s.GrupoServicioFacturacion = v),
        new("Cod. servicio", 200, r => r.ServicioFacturacion, s => s.ServicioFacturacion, (s, v) => s.ServicioFacturacion = v),
        new("Tipo archivo", 4, r => r.TipoArchivoRips?.ToUpperInvariant(), s => s.TipoArchivoRips, (s, v) => s.TipoArchivoRips = v),
    ];

    public Task<ServicioCargaResultado> PrevisualizarCargaServiciosAsync(Guid contratoId, ServicioCargaModo modo, IReadOnlyList<ServicioImportRow> rows, CancellationToken ct = default) =>
        CargarServiciosAsync(contratoId, modo, rows, aplicar: false, Guid.Empty, ct);

    public Task<ServicioCargaResultado> AplicarCargaServiciosAsync(Guid contratoId, ServicioCargaModo modo, IReadOnlyList<ServicioImportRow> rows, Guid actor, CancellationToken ct = default) =>
        CargarServiciosAsync(contratoId, modo, rows, aplicar: true, actor, ct);

    private async Task<ServicioCargaResultado> CargarServiciosAsync(Guid contratoId, ServicioCargaModo modo, IReadOnlyList<ServicioImportRow> rows, bool aplicar, Guid actor, CancellationToken ct)
    {
        if (modo is not (ServicioCargaModo.Agregar or ServicioCargaModo.Actualizar))
        {
            throw new InvalidOperationException("Escoge si vas a agregar o a actualizar servicios.");
        }
        if (_tenant.TenantId is not Guid tid) { throw new InvalidOperationException("No hay una entidad activa."); }
        using var db = _dbFactory.Create();
        var contrato = await db.ContratosAseguradora.AsNoTracking().FirstOrDefaultAsync(c => c.Id == contratoId, ct)
            ?? throw new InvalidOperationException("El contrato no existe.");

        var qServicios = db.ServiciosContrato.Where(s => s.ContratoId == contratoId);
        var existentes = await (aplicar ? qServicios : qServicios.AsNoTracking()).ToListAsync(ct);
        var porId = existentes.ToDictionary(s => s.Id);
        var porCodigo = existentes.Where(s => !string.IsNullOrWhiteSpace(s.CodigoServicio)).ToLookup(s => Norm(s.CodigoServicio));

        // Paquetes por codigo (para enlazar) y por id (para mostrar el de antes).
        var paquetes = await db.Paquetes.AsNoTracking().Select(p => new { p.Id, p.Codigo }).ToListAsync(ct);
        var paquetePorCodigo = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paquetes) { paquetePorCodigo.TryAdd(p.Codigo.Trim(), p.Id); }
        var codigoPaquete = paquetes.ToDictionary(p => p.Id, p => p.Codigo);

        // TS6: un MODULO fuera del catalogo se carga igual, pero se avisa. Catalogo vacio = no valida.
        var modulosValidos = (await db.CatalogosTipoServicio.AsNoTracking().Where(t => t.Activo).Select(t => t.Nombre).ToListAsync(ct))
            .Select(NormalizarModulo).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var modulosDesconocidos = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var otrosContratos = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1) Que servicio toca cada fila (modo Actualizar), para detectar dos filas sobre el mismo servicio.
        var destino = new Dictionary<int, (ServicioContrato? Servicio, string? Motivo)>();
        if (modo == ServicioCargaModo.Actualizar)
        {
            for (var i = 0; i < rows.Count; i++) { destino[i] = Ubicar(rows[i], porId, porCodigo); }
        }
        var repetidosEnArchivo = destino.Values.Where(d => d.Servicio is not null).GroupBy(d => d.Servicio!.Id)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var yaExisten = existentes.Select(s => Huella(CamposCarga.Select(c => c.DeServicio(s)).ToArray(), s.PaqueteId)).ToHashSet();

        var filas = new List<ServicioCargaFila>();
        var rastro = new List<object>();
        var codigosQueYaEstan = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (string.IsNullOrWhiteSpace(r.CodigoServicio) && string.IsNullOrWhiteSpace(r.Descripcion) && string.IsNullOrWhiteSpace(r.IdServicio)) { continue; }
            var fila = r.Fila > 0 ? r.Fila : i + 2;
            void Omitir(string motivo) => filas.Add(new ServicioCargaFila(fila, ServicioCargaEstado.Omitida, null, r.CodigoServicio, r.Descripcion, [], motivo));

            if (r.Contrato is { Length: > 0 } cc && Norm(cc) != Norm(contrato.CodigoContrato)) { otrosContratos.Add(cc.Trim()); }

            var error = ErrorDeFila(r, paquetePorCodigo);
            if (error is not null) { Omitir(error); continue; }
            Guid? paqueteId = string.IsNullOrWhiteSpace(r.PaqueteCodigo) ? null : paquetePorCodigo[r.PaqueteCodigo.Trim()];

            if (modo == ServicioCargaModo.Agregar)
            {
                if (Guid.TryParse(r.IdServicio, out var idFila) && porId.ContainsKey(idFila))
                {
                    Omitir("Ese servicio ya esta en el contrato. Para cambiarlo usa el modo Actualizar."); continue;
                }
                if (yaExisten.Contains(Huella(CamposCarga.Select(c => c.DeFila(r)).ToArray(), paqueteId)))
                {
                    Omitir("Ya hay un servicio igual en el contrato. Para cambiarle la tarifa usa el modo Actualizar."); continue;
                }
                if (!string.IsNullOrWhiteSpace(r.CodigoServicio) && porCodigo.Contains(Norm(r.CodigoServicio))) { codigosQueYaEstan++; }
                AnotarModulo(r.Modulo);
                filas.Add(new ServicioCargaFila(fila, ServicioCargaEstado.Nuevo, null, r.CodigoServicio?.Trim(), r.Descripcion?.Trim(),
                    r.Tarifa is decimal tn ? [new ServicioCargaCambio("Tarifa", null, Pesos(tn))] : []));
                if (aplicar)
                {
                    var nuevo = new ServicioContrato { TenantId = tid, ContratoId = contratoId, PaqueteId = paqueteId, Tarifa = r.Tarifa };
                    foreach (var c in CamposCarga) { c.Poner(nuevo, Limpio(c.DeFila(r))); }
                    db.ServiciosContrato.Add(nuevo);
                }
                continue;
            }

            var (servicio, motivo) = destino[i];
            if (servicio is null) { Omitir(motivo!); continue; }
            if (repetidosEnArchivo.Contains(servicio.Id)) { Omitir("El mismo servicio viene en varias filas del archivo: no se sabe cual vale."); continue; }

            var cambios = new List<ServicioCargaCambio>();
            foreach (var c in CamposCarga)
            {
                var (antes, despues) = (Limpio(c.DeServicio(servicio)), Limpio(c.DeFila(r)));
                if (despues is null || string.Equals(antes, despues, StringComparison.Ordinal)) { continue; }
                cambios.Add(new ServicioCargaCambio(c.Nombre, antes, despues));
                if (c.Nombre == "Modulo") { AnotarModulo(despues); }
                if (aplicar) { c.Poner(servicio, despues); }
            }
            if (r.Tarifa is decimal t && t != servicio.Tarifa)
            {
                var antes = servicio.Tarifa;
                cambios.Insert(0, new ServicioCargaCambio("Tarifa", antes is decimal a ? Pesos(a) : null, Pesos(t),
                    Llamativo: antes is decimal b && b > 0 && Math.Abs(t / b - 1) > 0.5m));
                if (aplicar) { servicio.Tarifa = t; }
            }
            if (paqueteId is Guid pid && pid != servicio.PaqueteId)
            {
                cambios.Add(new ServicioCargaCambio("Paquete", servicio.PaqueteId is Guid pa ? codigoPaquete.GetValueOrDefault(pa) : null, codigoPaquete[pid]));
                if (aplicar) { servicio.PaqueteId = pid; }
            }
            if (cambios.Count > 0) { rastro.Add(new { id = servicio.Id, cambios = cambios.Select(c => new { c.Campo, c.Antes, c.Despues }) }); }
            filas.Add(new ServicioCargaFila(fila, cambios.Count > 0 ? ServicioCargaEstado.Cambia : ServicioCargaEstado.SinCambios,
                servicio.Id, servicio.CodigoServicio, servicio.Descripcion, cambios));
        }

        var avisos = new List<string>();
        if (otrosContratos.Count > 0)
        {
            avisos.Add($"El archivo dice que es del contrato {string.Join(", ", otrosContratos)}, pero estas en {contrato.CodigoContrato}. Revisa que sea el archivo correcto.");
        }
        if (codigosQueYaEstan > 0)
        {
            avisos.Add($"{codigosQueYaEstan} fila(s) traen un codigo que ya esta en el contrato con otros datos: se agregan como servicios aparte. Si lo que quieres es cambiarlos, usa el modo Actualizar.");
        }
        if (modulosDesconocidos.Count > 0)
        {
            avisos.Add($"MODULO que no esta en el catalogo de tipos de servicio: {string.Join(", ", modulosDesconocidos)}.");
        }
        var resultado = new ServicioCargaResultado(modo, filas, avisos);

        if (aplicar && resultado.Efectivos > 0)
        {
            _audit?.Write(db, actor, modo == ServicioCargaModo.Agregar ? "servicios-contrato.carga-agregar" : "servicios-contrato.carga-actualizar",
                nameof(ContratoAseguradora), contratoId, rastro.Count > 0 ? rastro : null,
                new { contrato = contrato.CodigoContrato, resultado.Nuevos, resultado.Cambian, resultado.Omitidas }, tid);
            await db.SaveChangesAsync(ct);
        }
        return resultado;

        void AnotarModulo(string? m)
        {
            if (!string.IsNullOrWhiteSpace(m) && modulosValidos.Count > 0 && !modulosValidos.Contains(NormalizarModulo(m))) { modulosDesconocidos.Add(m.Trim()); }
        }
    }

    /// <summary>Servicio al que apunta la fila: por identificador; si no trae, por codigo cuando no esta repetido.</summary>
    private static (ServicioContrato? Servicio, string? Motivo) Ubicar(ServicioImportRow r, Dictionary<Guid, ServicioContrato> porId, ILookup<string, ServicioContrato> porCodigo)
    {
        if (!string.IsNullOrWhiteSpace(r.IdServicio))
        {
            return Guid.TryParse(r.IdServicio, out var id) && porId.TryGetValue(id, out var s) ? (s, null)
                : (null, "El identificador no es de un servicio de este contrato.");
        }
        if (string.IsNullOrWhiteSpace(r.CodigoServicio)) { return (null, "La fila no trae codigo ni identificador."); }
        var candidatos = porCodigo[Norm(r.CodigoServicio)].ToList();
        return candidatos.Count switch
        {
            0 => (null, "El codigo no esta en el contrato: no se crea."),
            1 => (candidatos[0], null),
            var n => (null, $"El codigo esta repetido {n} veces en el contrato. Descarga los servicios actuales y cambia la fila correcta."),
        };
    }

    private static string? ErrorDeFila(ServicioImportRow r, Dictionary<string, Guid> paquetes)
    {
        if (r.TarifaInvalida is not null) { return $"La tarifa \"{r.TarifaInvalida}\" no es un numero valido."; }
        if (!string.IsNullOrWhiteSpace(r.PaqueteCodigo) && !paquetes.ContainsKey(r.PaqueteCodigo.Trim())) { return $"El paquete {r.PaqueteCodigo.Trim()} no existe."; }
        var largo = CamposCarga.FirstOrDefault(c => (c.DeFila(r)?.Trim().Length ?? 0) > c.Max);
        return largo is null ? null : $"{largo.Nombre} es muy largo (maximo {largo.Max} letras).";
    }

    /// <summary>Huella de "servicio igual" para no duplicar en Agregar: todo menos tarifa, observaciones y codigos RIPS.</summary>
    private static string Huella(string?[] campos, Guid? paqueteId) =>
        string.Join('\u001f', campos.Take(9).Select(Norm).Append(paqueteId?.ToString() ?? ""));

    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();
    private static string? Limpio(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string Pesos(decimal v) => "$ " + v.ToString(v == Math.Truncate(v) ? "#,##0" : "#,##0.00", PesosFormato);
    private static readonly System.Globalization.NumberFormatInfo PesosFormato = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    /// <summary>Normaliza un modulo a UPPER sin la "s" final para comparar
    /// contra el catalogo (TS6). Mismo criterio plural/singular de TS8.</summary>
    private static string NormalizarModulo(string s)
    {
        var t = (s ?? "").Trim().ToUpperInvariant();
        return t.Length > 1 && t.EndsWith("S") ? t[..^1] : t;
    }

    public async Task<int> EliminarServiciosDeContratoAsync(Guid contratoId, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var existentes = await db.ServiciosContrato
            .Where(s => s.ContratoId == contratoId)
            .ToListAsync(ct);
        if (existentes.Count == 0) { return 0; }
        db.ServiciosContrato.RemoveRange(existentes);
        await db.SaveChangesAsync(ct);
        return existentes.Count;
    }

    // ======================= Busqueda global de servicios =======================

    public async Task<ServicioBusquedaResultado> BuscarServiciosGlobalAsync(
        string texto, bool soloContratosActivos = false, int max = 500, CancellationToken ct = default)
    {
        var tokens = NormalizarBusqueda(texto)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0 || string.Concat(tokens).Length < 2)
        {
            return new ServicioBusquedaResultado(Array.Empty<ServicioBusquedaDto>(), 0, false);
        }
        if (max <= 0) { max = 500; }

        using var db = _dbFactory.Create();
        // Catalogo completo de servicios del tenant (global query filter) con su contrato y
        // aseguradora. Son pocos miles de filas: se filtra EN MEMORIA para poder ignorar
        // tildes (ILIKE de Postgres no lo hace y el catalogo mezcla ATENCION con y sin tilde).
        var filas = await db.ServiciosContrato.AsNoTracking()
            .Select(s => new
            {
                s.Id,
                s.ContratoId,
                AseId = s.Contrato!.AseguradoraId,
                AseNombre = s.Contrato.Aseguradora!.Nombre,
                AseCodigo = s.Contrato.Aseguradora.Codigo,
                AseTipo = s.Contrato.Aseguradora.Tipo,
                s.Contrato.CodigoContrato,
                ContratoEstado = s.Contrato.Estado,
                s.Contrato.FechaInicial,
                s.Contrato.FechaFinal,
                s.Historia, s.CodigoServicio, s.CodigoInterno, s.Descripcion,
                s.Tarifa, s.ValorTotal, s.Modulo, s.Especialidad, s.Modalidad, s.Sede,
                PaqueteCodigo = s.Paquete != null ? s.Paquete.Codigo : null,
                s.Clasificacion, s.Observaciones, s.TipoArchivoRips, s.ModalidadAtencion,
                s.GrupoServicios, s.Servicios, s.Finalidad, s.CodOtroServicio, s.CausaExterna, s.ViaIngreso,
                s.ModalidadFacturacion, s.GrupoServicioFacturacion, s.ServicioFacturacion,
            })
            .ToListAsync(ct);

        var coincidencias = filas
            .Where(f => !soloContratosActivos
                        || string.Equals(f.ContratoEstado, "ACTIVO", StringComparison.OrdinalIgnoreCase))
            .Where(f =>
            {
                // Se busca por codigo (con y sin sufijo d/f), codigo interno y descripcion.
                var hay = NormalizarBusqueda(
                    $"{f.CodigoServicio} {ServicioCodigo.Base(f.CodigoServicio)} {f.CodigoInterno} {f.Descripcion}");
                return tokens.All(t => hay.Contains(t, StringComparison.Ordinal));
            })
            .OrderBy(f => f.AseNombre, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.CodigoContrato, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Descripcion, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var formatos = await MapaFormatosActivosAsync(db, ct);
        var dto = coincidencias.Take(max).Select(f => new ServicioBusquedaDto(
            f.Id,
            f.AseId, f.AseNombre, f.AseCodigo, f.AseTipo,
            f.ContratoId, f.CodigoContrato, f.ContratoEstado, f.FechaInicial, f.FechaFinal,
            f.Historia, NombreFormato(formatos, f.Historia),
            f.CodigoServicio, ServicioCodigo.Base(f.CodigoServicio), f.CodigoInterno, f.Descripcion,
            f.Tarifa, f.ValorTotal,
            f.Modulo, f.Especialidad, f.Modalidad, f.Sede, f.PaqueteCodigo,
            f.Clasificacion, f.Observaciones,
            f.TipoArchivoRips, f.ModalidadAtencion, f.GrupoServicios, f.Servicios,
            f.Finalidad, f.CodOtroServicio, f.CausaExterna, f.ViaIngreso,
            f.ModalidadFacturacion, f.GrupoServicioFacturacion, f.ServicioFacturacion)).ToList();

        return new ServicioBusquedaResultado(dto, coincidencias.Count, coincidencias.Count > max);
    }

    public async Task<IReadOnlyList<FormatoHistoriaOpcionDto>> ListFormatosHistoriaActivosAsync(CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        // IMP-06 (Capa 8 Ola 2B): los formularios de triaje (Tipo TRIAJE) no son formato de historia de un servicio.
        var defs = await db.FormDefinitions.AsNoTracking()
            .Where(f => f.Activo && (f.Tipo == null || f.Tipo.ToUpper() != Visal.Application.Urgencias.ProtocoloTriajeService.TipoFormulario))
            .Select(f => new { f.Codigo, f.Nombre })
            .ToListAsync(ct);
        return defs
            .Where(d => !string.IsNullOrWhiteSpace(d.Codigo))
            .GroupBy(d => d.Codigo.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new FormatoHistoriaOpcionDto(g.Key, g.First().Nombre))
            .OrderBy(x => x.Codigo, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<ActualizarHistoriaResultado> ActualizarHistoriaServicioAsync(
        Guid servicioId, string? historia, Guid actor, CancellationToken ct = default)
    {
        if (_tenant.TenantId is not Guid tid)
        {
            return new ActualizarHistoriaResultado(false, "Sin agencia activa.", null, null);
        }
        using var db = _dbFactory.Create();
        var s = await db.ServiciosContrato
            .Include(x => x.Contrato).ThenInclude(c => c!.Aseguradora)
            .FirstOrDefaultAsync(x => x.Id == servicioId, ct);
        if (s is null) { return new ActualizarHistoriaResultado(false, "Servicio no encontrado.", null, null); }

        var formatos = await MapaFormatosActivosAsync(db, ct);
        var nueva = string.IsNullOrWhiteSpace(historia) ? null : historia.Trim();
        string? nombre = null;
        if (nueva is not null && !formatos.TryGetValue(nueva, out nombre))
        {
            return new ActualizarHistoriaResultado(false,
                $"El codigo \"{nueva}\" no corresponde a ningun formulario activo.",
                s.Historia, NombreFormato(formatos, s.Historia));
        }

        var anterior = s.Historia;
        if (string.Equals((anterior ?? "").Trim(), nueva ?? "", StringComparison.Ordinal))
        {
            return new ActualizarHistoriaResultado(true, null, nueva, nombre);
        }

        // SOLO la historia: ningun otro campo del servicio se toca.
        s.Historia = nueva;
        db.SuperAdminAuditLogs.Add(new SuperAdminAuditLog
        {
            ActorUserId = actor,
            ActorType = Visal.Domain.Enums.AuditActorType.Human,
            ActionName = "ServicioHistoriaActualizar",
            EntityName = "ServicioContrato",
            EntityId = s.Id,
            TenantId = tid,
            // PreviousValue/NewValue son jsonb: SIEMPRE JSON valido (un string plano falla el INSERT).
            PreviousValue = System.Text.Json.JsonSerializer.Serialize(new { historia = anterior }),
            NewValue = System.Text.Json.JsonSerializer.Serialize(new
            {
                historia = nueva,
                aseguradora = s.Contrato?.Aseguradora?.Nombre,
                contrato = s.Contrato?.CodigoContrato,
                codigo = s.CodigoServicio,
                descripcion = s.Descripcion,
            }),
        });
        await db.SaveChangesAsync(ct);
        return new ActualizarHistoriaResultado(true, null, nueva, nombre);
    }

    /// <summary>Codigo (Codigo o CodigoSecundario) -> nombre de los formularios ACTIVOS.
    /// Mismo criterio que Atencion para resolver el formato de un servicio.</summary>
    private static async Task<Dictionary<string, string>> MapaFormatosActivosAsync(IApplicationDbContext db, CancellationToken ct)
    {
        // IMP-06 (Capa 8 Ola 2B): un formulario de triaje no se acepta como formato de historia (guardar ni importar).
        var defs = await db.FormDefinitions.AsNoTracking()
            .Where(f => f.Activo && (f.Tipo == null || f.Tipo.ToUpper() != Visal.Application.Urgencias.ProtocoloTriajeService.TipoFormulario))
            .Select(f => new { f.Codigo, f.CodigoSecundario, f.Nombre })
            .ToListAsync(ct);
        var mapa = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in defs.Where(d => !string.IsNullOrWhiteSpace(d.Codigo)))
        {
            mapa.TryAdd(d.Codigo.Trim(), d.Nombre);
        }
        foreach (var d in defs.Where(d => !string.IsNullOrWhiteSpace(d.CodigoSecundario)))
        {
            mapa.TryAdd(d.CodigoSecundario!.Trim(), d.Nombre);
        }
        return mapa;
    }

    private static string? NombreFormato(Dictionary<string, string> mapa, string? codigo)
        => !string.IsNullOrWhiteSpace(codigo) && mapa.TryGetValue(codigo.Trim(), out var n) ? n : null;

    /// <summary>Minusculas y sin tildes/diacriticos, para comparar texto de busqueda.</summary>
    private static string NormalizarBusqueda(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) { return ""; }
        var d = s.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(d.Length);
        foreach (var ch in d)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch)
                != System.Globalization.UnicodeCategory.NonSpacingMark)
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }
        return sb.ToString();
    }
}
