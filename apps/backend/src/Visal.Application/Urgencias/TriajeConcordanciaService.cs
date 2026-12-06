using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>Capa 8 Ola 8E (U12, R1-R4, R8): ver <see cref="ITriajeConcordanciaService"/>.</summary>
public sealed class TriajeConcordanciaService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IClinicalReadAuditor auditor) : ITriajeConcordanciaService
{
    public const int CantidadPorDefecto = 10;
    public const int CantidadMax = 50;
    public const string Pantalla = "urgencias.kappa";
    public const string MsgSinPermiso = "La concordancia de triaje requiere el permiso urgencias.kappa.";
    public const string MsgCantidad = "La cantidad de la muestra va de 1 a 50.";
    public const string MsgNivel = "El nivel va de 1 a 5.";
    public const string MsgNoExiste = "La muestra no existe o ya fue descartada.";
    public const string MsgYaEvaluada = "Esta muestra ya fue evaluada; una muestra evaluada no se cambia.";
    public const string MsgMismoProfesional = "No puedes evaluar un triaje que hiciste tu.";
    public const string MsgMotivo = "Escribe el motivo para descartar la muestra.";
    public const string MsgCarrera = "Otra persona genero una muestra al mismo tiempo; vuelve a intentar.";

    public async Task<MuestraGeneradaDto> GenerarMuestraAsync(Guid unidadLocationId, DateOnly desde, DateOnly hasta, int cantidad,
        bool tienePermisoKappa, CancellationToken ct = default)
    {
        Gate(tienePermisoKappa);
        if (cantidad is < 1 or > CantidadMax) throw new InvalidOperationException(MsgCantidad);
        if (hasta < desde || hasta.DayNumber - desde.DayNumber + 1 > UrgenciasKpiService.MaxDias)
            throw new InvalidOperationException(UrgenciasKpiService.MsgRango);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var usuario = tenant.UserId ?? throw new InvalidOperationException("No hay un usuario autenticado.");
        using var db = dbFactory.Create();
        var unidad = await UnidadAsync(db, unidadLocationId, ct);
        var unidadIds = await UnidadIdsAsync(db, unidad, ct);
        var ini = UrgenciasKpiService.InicioDia(desde);
        var fin = UrgenciasKpiService.InicioDia(hasta.AddDays(1));

        // Q-8E-1/2/3: triaje Inicial de episodios Finished llegados en el rango, sin casos sensibles ni muestreados antes.
        var candidatos = await (from e in db.Episodios.AsNoTracking()
                                join i in db.UrgenciasIngresos.AsNoTracking() on e.Id equals i.EpisodioId
                                join t in db.Triajes.AsNoTracking() on e.Id equals t.EpisodioId
                                where e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.Estado == EpisodioEstado.Finished
                                    && e.UnidadActualId != null && unidadIds.Contains(e.UnidadActualId.Value)
                                    && i.LlegadaEn != null && i.LlegadaEn >= ini && i.LlegadaEn < fin
                                    && !i.SospechaViolencia && !i.ConductaSuicida && !i.MenorSinAcompanante
                                    && t.Tipo == TriajeTipo.Inicial
                                    && !db.TriajeMuestrasConcordancia.Any(m => m.TriajeId == t.Id)
                                select new { EpisodioId = e.Id, TriajeId = t.Id })
            .ToListAsync(ct);
        var elegidos = candidatos.OrderBy(_ => Random.Shared.Next()).Take(cantidad).ToList();
        var ahora = clock.GetUtcNow();
        foreach (var c in elegidos)
        {
            db.TriajeMuestrasConcordancia.Add(new TriajeMuestraConcordancia
            {
                TenantId = tenantId, EpisodioId = c.EpisodioId, TriajeId = c.TriajeId, UnidadLocationId = unidad.Id,
                MuestreadaEn = ahora, MuestreadaPorUsuarioId = usuario,
            });
        }
        audit.Auditar(db, tenant, "urgencias.kappa_muestra", nameof(TriajeMuestraConcordancia), null, null,
            new { UnidadLocationId = unidad.Id, Desde = desde.ToString("yyyy-MM-dd"), Hasta = hasta.ToString("yyyy-MM-dd"), Pedidas = cantidad,
                Creadas = elegidos.Count, Disponibles = candidatos.Count }, tenantId);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { throw new InvalidOperationException(MsgCarrera); }
        return new MuestraGeneradaDto(cantidad, elegidos.Count, candidatos.Count);
    }

    public async Task<ConcordanciaPanelDto> PanelAsync(Guid unidadLocationId, bool tienePermisoKappa, CancellationToken ct = default)
    {
        Gate(tienePermisoKappa);
        using var db = dbFactory.Create();
        var deLaUnidad = db.TriajeMuestrasConcordancia.AsNoTracking().Where(m => m.UnidadLocationId == unidadLocationId);
        var pendientes = await deLaUnidad.Where(m => m.NivelCiego == null)
            .OrderBy(m => m.MuestreadaEn).ThenBy(m => m.Id).Select(m => new { m.Id, m.MuestreadaEn }).ToListAsync(ct);
        var ultima = await deLaUnidad.OrderByDescending(m => m.MuestreadaEn).Select(m => (DateTimeOffset?)m.MuestreadaEn).FirstOrDefaultAsync(ct);
        var evaluadas = await deLaUnidad.CountAsync(m => m.NivelCiego != null, ct);
        return new ConcordanciaPanelDto(pendientes.Select((p, i) => new MuestraPendienteDto(p.Id, i + 1, p.MuestreadaEn)).ToList(),
            ultima, evaluadas);
    }

    public async Task<MuestraCiegaDto> ParaEvaluarAsync(Guid muestraId, bool tienePermisoKappa, CancellationToken ct = default)
    {
        Gate(tienePermisoKappa);
        using var db = dbFactory.Create();
        var m = await db.TriajeMuestrasConcordancia.AsNoTracking().FirstOrDefaultAsync(x => x.Id == muestraId, ct)
            ?? throw new InvalidOperationException(MsgNoExiste);
        if (m.NivelCiego is not null) throw new InvalidOperationException(MsgYaEvaluada);
        var t = await db.Triajes.AsNoTracking().Where(x => x.Id == m.TriajeId)
            .Select(x => new { x.RespuestasJson, x.ProtocoloVersionId }).FirstAsync(ct);
        var schemaJson = await (from p in db.ProtocolosTriajeVersion.AsNoTracking()
                                join f in db.FormDefinitions.AsNoTracking() on p.FormDefinitionId equals f.Id
                                where p.Id == t.ProtocoloVersionId
                                select f.SchemaJson).FirstOrDefaultAsync(ct);
        var (schema, respuestas) = TriajeConcordancia.RecortarCiego(schemaJson, t.RespuestasJson);

        // R8: lectura clinica con el paciente del episodio resuelto aqui; no viaja a la UI.
        var ep = await db.Episodios.AsNoTracking().Where(e => e.Id == m.EpisodioId).Select(e => new { e.PacienteId, e.Numero }).FirstAsync(ct);
        await auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(ep.PacienteId, ObjetoClinicoTipo.Episodio, m.EpisodioId, ep.Numero, Pantalla,
            AccesoClinicoFinalidad.Auditoria, m.EpisodioId, null, System.Text.Json.JsonSerializer.Serialize(new { muestraId = m.Id })), ct);
        return new MuestraCiegaDto(m.Id, schema, respuestas);
    }

    public async Task<MuestraResultadoDto> RegistrarAsync(Guid muestraId, int nivelCiego, bool tienePermisoKappa, CancellationToken ct = default)
    {
        Gate(tienePermisoKappa);
        if (nivelCiego is < 1 or > TriajeConcordancia.Niveles) throw new InvalidOperationException(MsgNivel);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var usuario = tenant.UserId ?? throw new InvalidOperationException("No hay un usuario autenticado.");
        using var db = dbFactory.Create();
        var m = await db.TriajeMuestrasConcordancia.AsNoTracking().FirstOrDefaultAsync(x => x.Id == muestraId, ct)
            ?? throw new InvalidOperationException(MsgNoExiste);
        if (m.NivelCiego is not null) throw new InvalidOperationException(MsgYaEvaluada);
        var t = await db.Triajes.AsNoTracking().Where(x => x.Id == m.TriajeId).Select(x => new { x.NivelFinal, x.ProfesionalId }).FirstAsync(ct);
        // R4: el profesional del triaje original no se evalua a si mismo; un evaluador sin profesional (Calidad) si puede.
        var miProfesional = await db.TenantUsers.AsNoTracking()
            .Where(u => u.TenantId == tenantId && u.PlatformUserId == usuario).Select(u => u.ProfesionalId).FirstOrDefaultAsync(ct);
        if (miProfesional is Guid p && p == t.ProfesionalId) throw new InvalidOperationException(MsgMismoProfesional);

        var ahora = clock.GetUtcNow();
        if (db.Database.IsRelational())
        {
            // R4: update condicionado a nivel_ciego IS NULL; en una carrera el segundo no actualiza nada.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var filas = await db.TriajeMuestrasConcordancia.Where(x => x.Id == muestraId && x.NivelCiego == null)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.NivelCiego, nivelCiego).SetProperty(x => x.NivelOriginal, t.NivelFinal)
                    .SetProperty(x => x.EvaluadorUsuarioId, usuario).SetProperty(x => x.EvaluadaEn, ahora)
                    .SetProperty(x => x.UpdatedAt, ahora).SetProperty(x => x.UpdatedBy, usuario), ct);
            if (filas != 1) throw new InvalidOperationException(MsgYaEvaluada);
            AuditarEvaluacion(db, m, nivelCiego, t.NivelFinal, tenantId);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        else
        {
            var e = await db.TriajeMuestrasConcordancia.FirstAsync(x => x.Id == muestraId, ct);
            if (e.NivelCiego is not null) throw new InvalidOperationException(MsgYaEvaluada);
            (e.NivelCiego, e.NivelOriginal, e.EvaluadorUsuarioId, e.EvaluadaEn) = (nivelCiego, t.NivelFinal, usuario, ahora);
            AuditarEvaluacion(db, m, nivelCiego, t.NivelFinal, tenantId);
            await db.SaveChangesAsync(ct);
        }
        return new MuestraResultadoDto(nivelCiego, t.NivelFinal, Math.Abs(nivelCiego - t.NivelFinal));
    }

    public async Task DescartarAsync(Guid muestraId, string motivo, bool tienePermisoKappa, CancellationToken ct = default)
    {
        Gate(tienePermisoKappa);
        var txt = motivo?.Trim();
        if (string.IsNullOrEmpty(txt)) throw new InvalidOperationException(MsgMotivo);
        if (txt.Length > 500) txt = txt[..500];
        var tenantId = EpisodiosDb.Tenant(tenant);
        using var db = dbFactory.Create();
        var m = await db.TriajeMuestrasConcordancia.FirstOrDefaultAsync(x => x.Id == muestraId, ct)
            ?? throw new InvalidOperationException(MsgNoExiste);
        if (m.NivelCiego is not null) throw new InvalidOperationException(MsgYaEvaluada);
        db.TriajeMuestrasConcordancia.Remove(m);
        audit.Auditar(db, tenant, "urgencias.kappa_descartar", nameof(TriajeMuestraConcordancia), m.Id,
            new { m.EpisodioId, m.TriajeId, m.UnidadLocationId }, null, tenantId, txt);
        await db.SaveChangesAsync(ct);
    }

    private void AuditarEvaluacion(IApplicationDbContext db, TriajeMuestraConcordancia m, int ciego, int original, Guid tenantId) =>
        audit.Auditar(db, tenant, "urgencias.kappa_evaluar", nameof(TriajeMuestraConcordancia), m.Id, new { NivelCiego = (int?)null },
            new { m.EpisodioId, m.TriajeId, NivelCiego = ciego, NivelOriginal = original }, tenantId);

    private static void Gate(bool tienePermisoKappa)
    {
        if (!tienePermisoKappa) throw new InvalidOperationException(MsgSinPermiso);
    }

    private static async Task<Location> UnidadAsync(IApplicationDbContext db, Guid unidadLocationId, CancellationToken ct)
    {
        var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId, ct)
            ?? throw new InvalidOperationException("La unidad de urgencias no existe.");
        if (unidad.Nivel != LocationNivel.Unidad || unidad.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("La ubicacion elegida no es una unidad de urgencias.");
        return unidad;
    }

    /// <summary>Misma poblacion que los indicadores (J2): la unidad + las unidades de Observacion de su sede.</summary>
    private static async Task<List<Guid>> UnidadIdsAsync(IApplicationDbContext db, Location unidad, CancellationToken ct)
    {
        var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct);
        var ids = new List<Guid> { unidad.Id };
        ids.AddRange((await UrgenciasTableroService.UnidadesObservacionAsync(db, sede, ct)).Select(u => u.Id));
        return ids;
    }
}
