using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>Versiones de la lista de egreso por sede y servicio (Capa 9 doc 3 seccion 10.1). Transiciones solo por ProtocoloEstadoValidator.</summary>
public sealed partial class HospitalizacionPolicyService
{
    private const string MsgVersionRepetida = "Otro usuario acaba de cambiar las listas de egreso de esta sede. Actualiza la pantalla.";

    public async Task<IReadOnlyList<EgresoChecklistVersionDto>> ListarChecklistVersionesAsync(Guid? sucursalId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.EgresoChecklistVersiones.AsNoTracking();
        return await ProyectarAsync(db, sucursalId is Guid s ? q.Where(v => v.SucursalId == s || v.SucursalId == null) : q, ct);
    }

    public async Task<EgresoChecklistVersionDto> CrearChecklistVersionAsync(CrearChecklistVersionCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var (tid, actor) = Contexto();
        using var db = dbFactory.Create();
        await ValidarSedeAsync(db, cmd.SucursalId, ct);
        var origen = cmd.DesdeVersionId is Guid desde ? await VersionAsync(db, desde, ct) : null;
        var servicio = Opcional(cmd.ServicioTratante, 120, "El servicio");
        var items = cmd.ItemsJson ?? origen?.ItemsJson;
        Exigir(ChecklistItems.ValidarEgreso(items));
        var fila = new EgresoChecklistVersion
        {
            TenantId = tid, SucursalId = cmd.SucursalId, ServicioTratante = servicio, Nombre = Nombre(cmd.Nombre), ItemsJson = items!,
            Notas = Opcional(cmd.Notas, 2000, "Las notas"),
            Version = 1 + (await db.EgresoChecklistVersiones.Where(v => v.SucursalId == cmd.SucursalId && v.ServicioTratante == servicio).MaxAsync(v => (int?)v.Version, ct) ?? 0),
        };
        db.EgresoChecklistVersiones.Add(fila);
        audit.Write(db, actor, "hospitalizacion.checklist.crear_version", nameof(EgresoChecklistVersion), fila.Id, null,
            new { fila.SucursalId, fila.ServicioTratante, fila.Version, DesdeVersionId = origen?.Id }, tenantId: tid);
        await EpisodiosDb.GuardarAsync(db, ct, MsgVersionRepetida);
        return await VersionDtoAsync(fila.Id, ct);
    }

    public async Task<EgresoChecklistVersionDto> ActualizarChecklistBorradorAsync(Guid id, string nombre, string itemsJson, string? notas, CancellationToken ct = default)
    {
        var (tid, actor) = Contexto();
        using var db = dbFactory.Create();
        var fila = await VersionAsync(db, id, ct);
        if (fila.Estado != ProtocoloEstado.Borrador) throw new InvalidOperationException("Solo se edita una version en borrador; crea una version nueva.");
        if (await db.EgresosHospitalarios.AnyAsync(e => e.ChecklistVersionId == id, ct)) throw new InvalidOperationException("La version ya tiene egresos: crea una version nueva.");
        Exigir(ChecklistItems.ValidarEgreso(itemsJson));
        var antes = new { fila.Nombre, fila.ItemsJson, fila.Notas };
        (fila.Nombre, fila.ItemsJson, fila.Notas) = (Nombre(nombre), itemsJson, Opcional(notas, 2000, "Las notas"));
        audit.Write(db, actor, "hospitalizacion.checklist.editar", nameof(EgresoChecklistVersion), fila.Id, antes, new { fila.Nombre, fila.ItemsJson, fila.Notas }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        return await VersionDtoAsync(id, ct);
    }

    public async Task<EgresoChecklistVersionDto> AprobarChecklistAsync(Guid id, string? evidenciaUrl, CancellationToken ct = default)
    {
        var actual = await VersionDtoAsync(id, ct);
        await aprobacion.AprobarAsync(AmbitosAprobacion.HospitalizacionChecklistEgreso, id, actual.SucursalId, evidenciaUrl, ct);
        return await VersionDtoAsync(id, ct);
    }

    public async Task<EgresoChecklistVersionDto> ActivarChecklistAsync(Guid id, CancellationToken ct = default)
    {
        var (tid, actor) = Contexto();
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var fila = await VersionAsync(db, id, ct);
        // Un borrador solo se activa en pruebas: con alguna sede habilitada que la usaria, debe estar aprobada.
        Exigir(ProtocoloEstadoValidator.Validar(fila.Estado, ProtocoloEstado.Activo,
            new ContextoTransicionProtocolo(PermitirNoAprobado: true, HabilitadoProduccion: (await HabilitadasQueUsanAsync(db, fila.SucursalId, ct)).Count > 0)));
        var ahora = clock.GetUtcNow();
        var anterior = await db.EgresoChecklistVersiones.FirstOrDefaultAsync(v => v.Id != id && v.SucursalId == fila.SucursalId
            && v.ServicioTratante == fila.ServicioTratante && v.Estado == ProtocoloEstado.Activo, ct);
        if (anterior is not null)
        {
            (anterior.Estado, anterior.VigenteHasta) = (ProtocoloEstado.Retirado, ahora);
            AuditarEstado(db, actor, tid, "hospitalizacion.checklist.retirar", anterior, ProtocoloEstado.Activo, "Se activo otra version para la misma sede y servicio");
            // El UNIQUE de una activa por sede y servicio se valida por sentencia: primero se guarda el retiro.
            await db.SaveChangesAsync(ct);
        }
        var antes = fila.Estado;
        (fila.Estado, fila.VigenteDesde) = (ProtocoloEstado.Activo, ahora);
        AuditarEstado(db, actor, tid, "hospitalizacion.checklist.activar", fila, antes, null);
        await EpisodiosDb.GuardarAsync(db, ct, MsgVersionRepetida);
        await tx.CommitAsync(ct);
        return await VersionDtoAsync(id, ct);
    }

    public async Task<EgresoChecklistVersionDto> RetirarChecklistAsync(Guid id, string motivo, CancellationToken ct = default)
    {
        var (tid, actor) = Contexto();
        if (string.IsNullOrWhiteSpace(motivo)) throw new InvalidOperationException("Indica el motivo para retirar la version.");
        using var db = dbFactory.Create();
        var fila = await VersionAsync(db, id, ct);
        Exigir(ProtocoloEstadoValidator.Validar(fila.Estado, ProtocoloEstado.Retirado, new ContextoTransicionProtocolo()));
        // Una sede habilitada siempre conserva una lista general aprobada.
        if (fila is { Estado: ProtocoloEstado.Activo, ServicioTratante: null })
        {
            foreach (var politica in await HabilitadasQueUsanAsync(db, fila.SucursalId, ct))
            {
                // De la empresa a la empresa no hay alternativa: solo puede haber una general activa.
                var quedan = (politica.SucursalId ?? fila.SucursalId) is Guid sede ? await ListasActivasAsync(db, sede, ct) : [];
                if (!quedan.Any(l => l.Id != id && l.ServicioTratante is null && l.AprobadoEn is not null))
                    throw new InvalidOperationException("Una sede habilitada se quedaria sin lista de egreso: activa otra version o deshabilita la sede.");
            }
        }
        var antes = fila.Estado;
        (fila.Estado, fila.VigenteHasta) = (ProtocoloEstado.Retirado, clock.GetUtcNow());
        AuditarEstado(db, actor, tid, "hospitalizacion.checklist.retirar", fila, antes, motivo.Trim());
        await db.SaveChangesAsync(ct);
        return await VersionDtoAsync(id, ct);
    }

    public async Task<EgresoChecklistVersionDto?> ResolverChecklistActivoAsync(Guid sucursalId, string? servicioTratante, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var servicio = servicioTratante?.Trim();
        var elegida = (await ListasActivasAsync(db, sucursalId, ct))
            .Where(v => v.ServicioTratante is null || string.Equals(v.ServicioTratante, servicio, StringComparison.OrdinalIgnoreCase))
            .OrderBy(v => v.SucursalId is null).ThenBy(v => v.ServicioTratante is null).FirstOrDefault();
        return elegida is null ? null : await VersionDtoAsync(elegida.Id, ct);
    }

    /// <summary>Politicas habilitadas cuyas sedes pueden usar una lista de esta sede (null = de la empresa).</summary>
    private static async Task<List<HospitalizacionPolicy>> HabilitadasQueUsanAsync(IApplicationDbContext db, Guid? sucursalId, CancellationToken ct)
    {
        var filas = await db.HospitalizacionPolicies.AsNoTracking().ToListAsync(ct);
        if (sucursalId is null) return filas.Where(p => p.HabilitadoProduccion).ToList();
        var propia = filas.FirstOrDefault(p => p.SucursalId == sucursalId) ?? filas.FirstOrDefault(p => p.SucursalId is null);
        return propia is { HabilitadoProduccion: true } ? [propia] : [];
    }

    private static async Task<EgresoChecklistVersion> VersionAsync(IApplicationDbContext db, Guid id, CancellationToken ct) =>
        await db.EgresoChecklistVersiones.FirstOrDefaultAsync(v => v.Id == id, ct) ?? throw new InvalidOperationException("La version de la lista de egreso no existe.");

    private async Task<EgresoChecklistVersionDto> VersionDtoAsync(Guid id, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        return (await ProyectarAsync(db, db.EgresoChecklistVersiones.AsNoTracking().Where(v => v.Id == id), ct)).FirstOrDefault()
            ?? throw new InvalidOperationException("La version de la lista de egreso no existe.");
    }

    private static async Task<List<EgresoChecklistVersionDto>> ProyectarAsync(IApplicationDbContext db, IQueryable<EgresoChecklistVersion> q, CancellationToken ct)
    {
        var filas = await q.Select(v => new { Fila = v, Sede = v.Sucursal != null ? v.Sucursal.Nombre : null,
            Egresos = db.EgresosHospitalarios.Count(e => e.ChecklistVersionId == v.Id) }).ToListAsync(ct);
        var nombres = await NombresAsync(db, filas.Where(f => f.Fila.AprobadoPorUsuarioId != null).Select(f => f.Fila.AprobadoPorUsuarioId!.Value), ct);
        return filas.Select(f => new EgresoChecklistVersionDto(f.Fila.Id, f.Fila.SucursalId, f.Sede, f.Fila.ServicioTratante, f.Fila.Version, f.Fila.Nombre,
                f.Fila.ItemsJson, f.Fila.Estado, f.Fila.VigenteDesde, f.Fila.VigenteHasta,
                f.Fila.AprobadoPorUsuarioId is Guid a ? nombres.GetValueOrDefault(a) : null, f.Fila.AprobadoEn, f.Fila.EvidenciaAprobacionUrl, f.Fila.Notas, f.Fila.EsSeed, f.Egresos))
            .OrderBy(v => v.SucursalId is null ? 0 : 1).ThenBy(v => v.SucursalNombre ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(v => v.ServicioTratante ?? "", StringComparer.OrdinalIgnoreCase).ThenByDescending(v => v.Version).ToList();
    }

    private void AuditarEstado(IApplicationDbContext db, Guid actor, Guid tid, string accion, EgresoChecklistVersion v, ProtocoloEstado antes, string? motivo) =>
        audit.Write(db, actor, accion, nameof(EgresoChecklistVersion), v.Id, new { Estado = antes.ToString() },
            new { Estado = v.Estado.ToString(), v.SucursalId, v.ServicioTratante, v.Version }, tenantId: tid, reason: motivo);

    private static string Nombre(string? valor) => Opcional(valor, 200, "El nombre") ?? throw new InvalidOperationException("Indica el nombre de la lista.");

    private static string? Opcional(string? valor, int max, string que)
    {
        var v = string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();
        return v?.Length > max ? throw new InvalidOperationException($"{que} admite maximo {max} caracteres.") : v;
    }
}
