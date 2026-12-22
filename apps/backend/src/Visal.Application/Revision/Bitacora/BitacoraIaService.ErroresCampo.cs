using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Revision.Ia;
using Visal.Domain.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Revision.Bitacora;

/// <summary>
/// IMP-147: estadistica "Errores por campo" sobre revision_hallazgos_ia (una fila por hallazgo-campo).
/// Tenant EXPLICITO + IgnoreQueryFilters, igual que el resto de la Bitacora.
/// </summary>
public sealed partial class BitacoraIaService
{
    private static IQueryable<RevisionHallazgoIa> BaseErrores(IApplicationDbContext db, Guid tenantId, ErroresCampoFiltro f)
    {
        var q = db.RevisionHallazgosIa.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == tenantId);
        if (f.Desde is DateOnly d)
        {
            var ini = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), Bogota).ToUniversalTime();
            q = q.Where(x => x.CreatedAt >= ini);
        }
        if (f.Hasta is DateOnly h)
        {
            var fin = new DateTimeOffset(h.AddDays(1).ToDateTime(TimeOnly.MinValue), Bogota).ToUniversalTime();
            q = q.Where(x => x.CreatedAt < fin);
        }
        if (f.FormDefinitionId is Guid fid) { q = q.Where(x => x.FormDefinitionId == fid); }
        if (!f.IncluirObservaciones) { q = q.Where(x => !x.EsObservacion); }
        return q;
    }

    public async Task<ErroresPorCampoDto> ErroresPorCampoAsync(Guid tenantId, ErroresCampoFiltro filtro, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var filas = await BaseErrores(db, tenantId, filtro)
            .Select(x => new { x.FormDefinitionId, x.RevisionAgenteLogId, x.EsObservacion, x.Orden, x.HistoriaClinicaId, x.CampoEtiqueta, x.Tipo })
            .ToListAsync(ct);
        var datosDesde = await db.RevisionHallazgosIa.IgnoreQueryFilters().AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .MinAsync(x => (DateTimeOffset?)x.CreatedAt, ct);
        if (filas.Count == 0) { return new ErroresPorCampoDto([], 0, datosDesde); }

        var formIds = filas.Select(x => x.FormDefinitionId).Distinct().ToList();
        var formatos = await db.FormDefinitions.IgnoreQueryFilters().AsNoTracking()
            .Where(fd => fd.TenantId == tenantId && formIds.Contains(fd.Id))
            .Select(fd => new { fd.Id, fd.Codigo, fd.Nombre })
            .ToDictionaryAsync(fd => fd.Id, ct);

        var res = filas
            .GroupBy(x => x.FormDefinitionId)
            .Select(g =>
            {
                // Hallazgo = (corrida, lista, posicion): uno que nombra dos campos deja dos filas.
                var hallazgos = g.Select(x => (x.RevisionAgenteLogId, x.EsObservacion, x.Orden)).Distinct().Count();
                var campos = g
                    .GroupBy(x => x.CampoEtiqueta)
                    .Select(c =>
                    {
                        var n = c.Select(x => (x.RevisionAgenteLogId, x.EsObservacion, x.Orden)).Distinct().Count();
                        var tipo = c.GroupBy(x => x.Tipo).OrderByDescending(t => t.Count()).ThenBy(t => t.Key).First().Key;
                        return new ErrorCampoDto(c.Key, n,
                            hallazgos == 0 ? 0m : Math.Round(100m * n / hallazgos, 1),
                            c.Select(x => x.HistoriaClinicaId).Distinct().Count(),
                            TiposErrorIa.Etiqueta(tipo));
                    })
                    .OrderByDescending(c => c.Hallazgos).ThenBy(c => c.Campo)
                    .ToList();
                var fd = formatos.GetValueOrDefault(g.Key);
                return new ErroresFormatoDto(g.Key, fd?.Codigo ?? "(formato borrado)", fd?.Nombre ?? "",
                    hallazgos, g.Select(x => x.HistoriaClinicaId).Distinct().Count(), campos);
            })
            .OrderByDescending(f => f.Hallazgos).ThenBy(f => f.Codigo)
            .ToList();
        return new ErroresPorCampoDto(res, res.Sum(f => f.Hallazgos), datosDesde);
    }

    public async Task<BitacoraPagina<ErrorCampoHallazgoDto>> HallazgosDeCampoAsync(Guid tenantId, ErroresCampoFiltro filtro,
        Guid formDefinitionId, string campo, int page, int size, CancellationToken ct = default)
    {
        (page, size) = Normalizar(page, size);
        using var db = _dbFactory.Create();
        var q = BaseErrores(db, tenantId, filtro with { FormDefinitionId = formDefinitionId })
            .Where(x => x.CampoEtiqueta == campo);
        var total = await q.CountAsync(ct);
        var filas = await (
                from x in q
                join h in db.HistoriasClinicas.IgnoreQueryFilters() on x.HistoriaClinicaId equals h.Id
                orderby x.CreatedAt descending, x.Orden
                select new { x.RevisionAgenteLogId, x.HistoriaClinicaId, h.Consecutivo, x.CreatedAt, x.ProfesionalId,
                    x.Resultado, x.Origen, x.EsObservacion, x.Tipo, x.Texto })
            .Skip((page - 1) * size).Take(size)
            .ToListAsync(ct);
        var profIds = filas.Where(x => x.ProfesionalId != null).Select(x => x.ProfesionalId!.Value).Distinct().ToList();
        var nombres = await db.Profesionales.IgnoreQueryFilters().AsNoTracking()
            .Where(p => p.TenantId == tenantId && profIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        var items = filas.Select(x => new ErrorCampoHallazgoDto(x.RevisionAgenteLogId, x.HistoriaClinicaId,
                CodigoPublico.Hc(x.Consecutivo), x.CreatedAt,
                x.ProfesionalId is Guid pid && nombres.TryGetValue(pid, out var n) ? n : null,
                x.Resultado, x.Origen, x.EsObservacion, TiposErrorIa.Etiqueta(x.Tipo), x.Texto))
            .ToList();
        return new BitacoraPagina<ErrorCampoHallazgoDto>(items, total, page, size);
    }
}
