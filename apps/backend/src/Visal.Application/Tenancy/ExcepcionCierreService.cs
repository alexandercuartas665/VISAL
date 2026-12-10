using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy;

public sealed partial class ExcepcionCierreService(
    IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit) : IExcepcionCierreService
{
    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacios();

    /// <summary>CUP comparable: base (sin sufijo d/f), sin espacios y en MAYUSCULAS.</summary>
    internal static string NormalizarCup(string? cup) => (ServicioCodigo.Base(cup) ?? "").Trim().ToUpperInvariant();

    private static string Limpiar(string? s) => Espacios().Replace(s ?? "", " ").Trim();

    public async Task<ExcepcionesCierreDto> ListarAsync(Guid? tipoServicioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var profs = await (
            from x in db.ExcepcionesCierreHc.AsNoTracking()
            join p in db.Profesionales.AsNoTracking() on x.ProfesionalId equals (Guid?)p.Id
            select new ExcepcionProfesionalDto(p.Id, p.NombreCompleto, p.NumeroDocumento))
            .ToListAsync(ct);
        var servs = tipoServicioId is not Guid tipo
            ? new List<ExcepcionServicioDto>()
            : (await db.ExcepcionesCierreHc.AsNoTracking()
                .Where(x => x.TipoServicioId == tipo && x.Cup != null)
                .Select(x => new { x.Cup, x.ServicioNombre })
                .ToListAsync(ct))
                .Select(x => new ExcepcionServicioDto(x.Cup!, x.ServicioNombre ?? ""))
                .ToList();
        return new ExcepcionesCierreDto(
            profs.OrderBy(p => p.Nombre, StringComparer.OrdinalIgnoreCase).ToList(),
            servs.OrderBy(s => s.Cup, StringComparer.OrdinalIgnoreCase).ToList());
    }

    public async Task<ExcepcionesCierreDto> ListarDisponiblesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var profs = (await db.Profesionales.AsNoTracking()
            .Select(p => new { p.Id, p.NombreCompleto, p.NumeroDocumento })
            .ToListAsync(ct))
            .Select(p => new ExcepcionProfesionalDto(p.Id, Limpiar(p.NombreCompleto), p.NumeroDocumento))
            .OrderBy(p => p.Nombre, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var contratos = await db.ServiciosContrato.AsNoTracking()
            .Where(s => s.CodigoServicio != null)
            .Select(s => new { Codigo = s.CodigoServicio, Nombre = s.Descripcion })
            .Distinct().ToListAsync(ct);
        var asignados = await db.Asignaciones.AsNoTracking()
            .Where(a => a.CodigoRips != null)
            .Select(a => new { Codigo = a.CodigoRips, Nombre = (string?)a.NombreServicio })
            .Distinct().ToListAsync(ct);
        var servs = contratos.Concat(asignados)
            .Select(s => (Cup: NormalizarCup(s.Codigo), Nombre: Limpiar(s.Nombre)))
            .Where(s => s.Cup.Length > 0)
            .GroupBy(s => s.Cup)
            .Select(g =>
            {
                var nombres = g.Select(x => x.Nombre).Where(n => n.Length > 0)
                    .GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .OrderByDescending(n => n.Count()).ThenBy(n => n.Key, StringComparer.OrdinalIgnoreCase)
                    .Select(n => n.Key).ToList();
                return new ExcepcionServicioDto(g.Key, nombres.FirstOrDefault() ?? "", string.Join(" | ", nombres));
            })
            .OrderBy(s => s.Cup, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ExcepcionesCierreDto(profs, servs);
    }

    public async Task GuardarAsync(Guid tipoServicioId, CambiosExcepcionesCierre cambios, Guid actor, CancellationToken ct = default)
    {
        if (!cambios.HayCambios) { return; }
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        using var db = dbFactory.Create();
        var tipo = await db.CatalogosTipoServicio.AsNoTracking()
            .Where(t => t.Id == tipoServicioId).Select(t => new { t.Codigo }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("Tipo de servicio no encontrado.");

        var actuales = await db.ExcepcionesCierreHc
            .Where(x => x.ProfesionalId != null || x.TipoServicioId == tipoServicioId)
            .ToListAsync(ct);

        var quitarCups = cambios.QuitarServicios.Select(NormalizarCup).ToHashSet();
        db.ExcepcionesCierreHc.RemoveRange(actuales.Where(x =>
            x.ProfesionalId is Guid p ? cambios.QuitarProfesionales.Contains(p) : quitarCups.Contains(x.Cup ?? "")));

        var pedidos = cambios.AgregarProfesionales.Distinct().ToList();
        // El query filter del tenant descarta ids de otra agencia.
        var validos = await db.Profesionales.AsNoTracking()
            .Where(p => pedidos.Contains(p.Id)).Select(p => p.Id).ToListAsync(ct);
        foreach (var id in validos.Where(id => actuales.All(x => x.ProfesionalId != id)))
        {
            db.ExcepcionesCierreHc.Add(new ExcepcionCierreHc { TenantId = tid, ProfesionalId = id });
        }
        foreach (var s in cambios.AgregarServicios.Select(s => s with { Cup = NormalizarCup(s.Cup) })
                     .Where(s => s.Cup.Length > 0).DistinctBy(s => s.Cup)
                     .Where(s => actuales.All(x => x.Cup != s.Cup)))
        {
            var nombre = Limpiar(s.Nombre);
            db.ExcepcionesCierreHc.Add(new ExcepcionCierreHc
            {
                TenantId = tid, TipoServicioId = tipoServicioId, Cup = s.Cup,
                ServicioNombre = nombre.Length > 300 ? nombre[..300] : nombre,
            });
        }

        audit.Write(db, actor, "tipo-servicio.excepciones-cierre", nameof(ExcepcionCierreHc), tipoServicioId,
            previousValue: null,
            newValue: new
            {
                tipo = tipo.Codigo,
                agregaProfesionales = validos, quitaProfesionales = cambios.QuitarProfesionales,
                agregaServicios = cambios.AgregarServicios.Select(s => s.Cup), quitaServicios = cambios.QuitarServicios,
            },
            tenantId: tid);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>True si a esta HC no se le aplica el control por dias/horas: quien actua o el
    /// profesional de la HC esta excluido, o el CUP de su asignacion esta excluido en el tipo.</summary>
    internal static async Task<bool> AplicaAsync(
        IApplicationDbContext db, Guid? actor, Guid? profesionalHc, Guid tipoServicioId, Guid asignacionId, CancellationToken ct)
    {
        var lista = await db.ExcepcionesCierreHc.AsNoTracking()
            .Where(x => x.ProfesionalId != null || x.TipoServicioId == tipoServicioId)
            .Select(x => new { x.ProfesionalId, x.Cup })
            .ToListAsync(ct);
        if (lista.Count == 0) { return false; }

        var profs = lista.Where(x => x.ProfesionalId != null).Select(x => x.ProfesionalId!.Value).ToHashSet();
        if (profs.Count > 0)
        {
            if (profesionalHc is Guid ph && profs.Contains(ph)) { return true; }
            if (actor is Guid act && act != Guid.Empty)
            {
                var profActor = await db.TenantUsers.AsNoTracking()
                    .Where(u => u.PlatformUserId == act).Select(u => u.ProfesionalId).FirstOrDefaultAsync(ct);
                if (profActor is Guid pa && profs.Contains(pa)) { return true; }
            }
        }

        var cups = lista.Where(x => x.Cup != null).Select(x => x.Cup!).ToHashSet();
        if (cups.Count == 0) { return false; }
        var a = await db.Asignaciones.AsNoTracking().Where(x => x.Id == asignacionId)
            .Select(x => new { x.CodigoRips, x.ServicioId }).FirstOrDefaultAsync(ct);
        if (a is null) { return false; }
        var cup = NormalizarCup(a.CodigoRips);
        if (cup.Length == 0)
        {
            // Asignacion antigua sin CUP: se deriva del servicio de contrato.
            cup = Guid.TryParse(a.ServicioId, out var sid)
                ? NormalizarCup(await db.ServiciosContrato.AsNoTracking()
                    .Where(s => s.Id == sid).Select(s => s.CodigoServicio).FirstOrDefaultAsync(ct))
                : NormalizarCup(a.ServicioId);
        }
        return cups.Contains(cup);
    }
}
