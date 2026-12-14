using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

/// <summary>IMP-81: ver <see cref="IPacienteHistorialService"/>.</summary>
public sealed class PacienteHistorialService(IApplicationDbContextFactory dbFactory) : IPacienteHistorialService
{
    // ---- Vigente: criterio unico (lo usan la lista, el espejo y los tests) ----

    /// <summary>Referencia vigente: Fecha Comentan mas reciente (sin fecha al final); empate por creacion.</summary>
    public static T? ReferenciaVigente<T>(IEnumerable<T> items, Func<T, DateTimeOffset?> fechaComentan, Func<T, DateTimeOffset> creado) =>
        items.OrderByDescending(x => fechaComentan(x).HasValue)
             .ThenByDescending(x => fechaComentan(x))
             .ThenByDescending(creado)
             .FirstOrDefault();

    /// <summary>Ingreso vigente: fecha efectiva mas reciente = Fecha Ingreso o, si no tiene (p.ej. un
    /// "NO ingresa"), la fecha en que se registro; empate por creacion.</summary>
    public static T? IngresoVigente<T>(IEnumerable<T> items, Func<T, DateOnly?> fechaIngreso, Func<T, DateTimeOffset> creado) =>
        OrdenIngresos(items, fechaIngreso, creado).FirstOrDefault();

    public static IEnumerable<T> OrdenIngresos<T>(IEnumerable<T> items, Func<T, DateOnly?> fechaIngreso, Func<T, DateTimeOffset> creado) =>
        items.OrderByDescending(x => fechaIngreso(x) ?? FechaBog(creado(x)))
             .ThenByDescending(creado);

    // Fecha (Colombia) de un instante; tolera el valor por defecto (registros aun sin sellar).
    private static DateOnly FechaBog(DateTimeOffset t) =>
        t.UtcDateTime > DateTime.MinValue.AddDays(1) ? DateOnly.FromDateTime(t.UtcDateTime.AddHours(-5)) : DateOnly.MinValue;

    public static int? Sla(DateTimeOffset? comentan, DateTimeOffset? respuesta) =>
        comentan is DateTimeOffset c && respuesta is DateTimeOffset r ? Math.Max(0, (int)Math.Round((r - c).TotalMinutes)) : null;

    // ---- Lectura ----

    public async Task<IReadOnlyList<PacienteReferenciaDto>> ListarReferenciasAsync(Guid pacienteId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var refs = await db.PacienteReferencias.AsNoTracking().Where(x => x.PacienteId == pacienteId).ToListAsync(ct);
        var ipsIds = refs.Where(r => r.IpsComentaId.HasValue).Select(r => r.IpsComentaId!.Value)
            .Concat(refs.Where(r => r.ContratoAseguradoraId.HasValue).Select(r => r.ContratoAseguradoraId!.Value)).Distinct().ToList();
        var ips = await db.Aseguradoras.AsNoTracking().Where(a => ipsIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, a => a.Nombre, ct);
        var vig = ReferenciaVigente(refs, r => r.FechaComentan, r => r.CreatedAt);
        return refs
            .OrderByDescending(r => r.FechaComentan.HasValue).ThenByDescending(r => r.FechaComentan).ThenByDescending(r => r.CreatedAt)
            .Select(r => new PacienteReferenciaDto(r.Id, r.IpsComentaId,
                r.IpsComentaId is Guid g && ips.TryGetValue(g, out var n) ? n : null,
                r.CodigoAceptacion, r.FechaComentan, r.FechaRespuesta, r.SlaMinutos,
                vig is not null && vig.Id == r.Id,
                r.ContratoAseguradoraId, r.ContratoAseguradoraId is Guid c && ips.TryGetValue(c, out var cn) ? cn : null))
            .ToList();
    }

    public async Task<IReadOnlyList<PacienteIngresoPadDto>> ListarIngresosAsync(Guid pacienteId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var ings = await db.PacienteIngresosPad.AsNoTracking().Where(x => x.PacienteId == pacienteId).ToListAsync(ct);
        var motIds = ings.Where(r => r.MotivoIngresoId.HasValue).Select(r => r.MotivoIngresoId!.Value).Distinct().ToList();
        var mot = await db.CatalogosPaciente.AsNoTracking().Where(c => motIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Nombre, ct);
        var vig = IngresoVigente(ings, r => r.FechaIngreso, r => r.CreatedAt);
        var refFechas = await db.PacienteReferencias.AsNoTracking().Where(x => x.PacienteId == pacienteId)
            .ToDictionaryAsync(x => x.Id, x => x.FechaComentan, ct);
        return OrdenIngresos(ings, r => r.FechaIngreso, r => r.CreatedAt)
            .Select(r => new PacienteIngresoPadDto(r.Id, r.Ingreso, r.MotivoNoIngreso, r.FechaIngreso, r.FechaEgreso,
                r.Ingreso == false ? null : PacienteService.CalcularDiasEstancia(r.FechaIngreso, r.FechaEgreso) ?? r.DiasEstancia, r.OpIngresoDias,
                r.MotivoIngresoId, r.MotivoIngresoId is Guid g && mot.TryGetValue(g, out var n) ? n : null,
                r.UsuarioIngresoId, r.UsuarioIngresoNombre, r.Condicion, vig is not null && vig.Id == r.Id,
                r.ReferenciaId, r.ReferenciaId is Guid rid && refFechas.TryGetValue(rid, out var fc) ? fc : null))
            .ToList();
    }

    // ---- Escritura ----

    public async Task<Guid> GuardarReferenciaAsync(GuardarReferenciaRequest req, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var pac = await db.Pacientes.FirstOrDefaultAsync(p => p.Id == req.PacienteId, ct)
            ?? throw new InvalidOperationException("Paciente no encontrado.");
        PacienteReferencia r;
        if (req.Id is Guid id)
        {
            r = await db.PacienteReferencias.FirstOrDefaultAsync(x => x.Id == id && x.PacienteId == req.PacienteId, ct)
                ?? throw new InvalidOperationException("Referencia no encontrada.");
        }
        else
        {
            r = new PacienteReferencia { TenantId = pac.TenantId, PacienteId = pac.Id, CreatedAt = DateTimeOffset.UtcNow };
            db.PacienteReferencias.Add(r);
        }
        r.IpsComentaId = req.IpsComentaId;
        r.CodigoAceptacion = string.IsNullOrWhiteSpace(req.CodigoAceptacion) ? null : req.CodigoAceptacion.Trim();
        r.FechaComentan = req.FechaComentan;
        r.FechaRespuesta = req.FechaRespuesta;
        r.SlaMinutos = Sla(req.FechaComentan, req.FechaRespuesta);
        r.ContratoAseguradoraId = req.ContratoAseguradoraId;
        await db.SaveChangesAsync(ct);
        await EspejarAsync(db, pac, ct);
        return r.Id;
    }

    public async Task EliminarReferenciaAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var r = await db.PacienteReferencias.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) { return; }
        var pac = await db.Pacientes.FirstAsync(p => p.Id == r.PacienteId, ct);
        db.PacienteReferencias.Remove(r);
        await db.SaveChangesAsync(ct);
        await EspejarAsync(db, pac, ct);
    }

    public async Task<Guid> GuardarIngresoAsync(GuardarIngresoPadRequest req, CancellationToken ct = default)
    {
        if (req.Ingreso == false && string.IsNullOrWhiteSpace(req.MotivoNoIngreso))
        {
            throw new InvalidOperationException("Escriba el motivo por el cual el paciente no ingresa.");
        }
        if (req.FechaIngreso is DateOnly fi && req.FechaEgreso is DateOnly fe && fe < fi)
        {
            throw new InvalidOperationException("La fecha de egreso no puede ser anterior a la fecha de ingreso.");
        }
        using var db = dbFactory.Create();
        var pac = await db.Pacientes.FirstOrDefaultAsync(p => p.Id == req.PacienteId, ct)
            ?? throw new InvalidOperationException("Paciente no encontrado.");
        PacienteIngresoPad r;
        if (req.Id is Guid id)
        {
            r = await db.PacienteIngresosPad.FirstOrDefaultAsync(x => x.Id == id && x.PacienteId == req.PacienteId, ct)
                ?? throw new InvalidOperationException("Ingreso no encontrado.");
        }
        else
        {
            r = new PacienteIngresoPad { TenantId = pac.TenantId, PacienteId = pac.Id, CreatedAt = DateTimeOffset.UtcNow };
            db.PacienteIngresosPad.Add(r);
        }
        r.Ingreso = req.Ingreso;
        r.MotivoNoIngreso = req.Ingreso == false ? req.MotivoNoIngreso!.Trim() : null;
        r.FechaIngreso = req.FechaIngreso;
        r.FechaEgreso = req.FechaEgreso;
        // Si NO ingreso no hay estancia que contar (aunque tenga fecha).
        r.DiasEstancia = req.Ingreso == false ? null : PacienteService.CalcularDiasEstancia(req.FechaIngreso, req.FechaEgreso);
        r.OpIngresoDias = req.OpIngresoDias;
        r.MotivoIngresoId = req.MotivoIngresoId;
        r.Condicion = string.IsNullOrWhiteSpace(req.Condicion) ? null : req.Condicion.Trim();
        // Referencia de la que sale el ingreso (fila del Censo). Debe ser del mismo paciente; si no se
        // indica en un ingreso NUEVO, se enlaza a la referencia vigente. Al editar se respeta lo elegido.
        if (req.ReferenciaId is Guid refId)
        {
            if (!await db.PacienteReferencias.AnyAsync(x => x.Id == refId && x.PacienteId == pac.Id, ct))
            {
                throw new InvalidOperationException("La referencia elegida no pertenece al paciente.");
            }
            r.ReferenciaId = refId;
        }
        else if (req.Id is null)
        {
            var refs = await db.PacienteReferencias.AsNoTracking().Where(x => x.PacienteId == pac.Id).ToListAsync(ct);
            r.ReferenciaId = ReferenciaVigente(refs, x => x.FechaComentan, x => x.CreatedAt)?.Id;
        }
        else
        {
            r.ReferenciaId = null;
        }
        r.UsuarioIngresoId = req.UsuarioIngresoId;
        r.UsuarioIngresoNombre = null;
        if (req.UsuarioIngresoId is Guid uid)
        {
            var u = await db.PlatformUsers.AsNoTracking().IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == uid, ct);
            r.UsuarioIngresoNombre = u is null ? null : PacienteService.NombreUsuario(u);
        }
        await db.SaveChangesAsync(ct);
        await EspejarAsync(db, pac, ct);
        return r.Id;
    }

    public async Task EliminarIngresoAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var r = await db.PacienteIngresosPad.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (r is null) { return; }
        var pac = await db.Pacientes.FirstAsync(p => p.Id == r.PacienteId, ct);
        db.PacienteIngresosPad.Remove(r);
        await db.SaveChangesAsync(ct);
        await EspejarAsync(db, pac, ct);
    }

    /// <summary>Copia la referencia y el ingreso VIGENTES a los campos del paciente (o los limpia si no hay).</summary>
    internal static async Task EspejarAsync(IApplicationDbContext db, Paciente pac, CancellationToken ct)
    {
        var refs = await db.PacienteReferencias.AsNoTracking().Where(x => x.PacienteId == pac.Id).ToListAsync(ct);
        var r = ReferenciaVigente(refs, x => x.FechaComentan, x => x.CreatedAt);
        pac.IpsComentaId = r?.IpsComentaId;
        pac.CodigoAceptacion = r?.CodigoAceptacion;
        pac.FechaComentan = r?.FechaComentan;
        pac.FechaAtencion = r?.FechaRespuesta;
        pac.SlaIngresoMinutos = r?.SlaMinutos;

        var ings = await db.PacienteIngresosPad.AsNoTracking().Where(x => x.PacienteId == pac.Id).ToListAsync(ct);
        var i = IngresoVigente(ings, x => x.FechaIngreso, x => x.CreatedAt);
        pac.Ingreso = i?.Ingreso;
        pac.MotivoNoIngreso = i?.MotivoNoIngreso;
        pac.FechaIngresoPad = i?.FechaIngreso;
        pac.FechaEgresoPad = i?.FechaEgreso;
        pac.DiasEstancia = i is null || i.Ingreso == false ? null : PacienteService.CalcularDiasEstancia(i.FechaIngreso, i.FechaEgreso) ?? i.DiasEstancia;
        pac.OpIngresoDias = i?.OpIngresoDias;
        pac.MotivoIngresoId = i?.MotivoIngresoId;
        pac.UsuarioIngresoId = i?.UsuarioIngresoId;
        pac.UsuarioIngresoNombre = i?.UsuarioIngresoNombre;
        pac.Condicion = i?.Condicion;
        await db.SaveChangesAsync(ct);
    }
}
