using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tenancy.Forms;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Plan de cuidados de enfermeria (Capa 9 doc 4 seccion 3, D6): cada valoracion es un plan nuevo y el anterior deja de ser
/// el vigente; nunca se edita. Un plan equivocado se anula con motivo y vuelve a regir el anterior.
/// </summary>
public interface IPlanCuidadoService
{
    Task<PlanCuidadoDto> RegistrarAsync(RegistrarPlanCuidadoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Solo el vigente.</summary>
    Task AnularAsync(Guid planId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Todos los del episodio, el mas reciente primero.</summary>
    Task<IReadOnlyList<PlanCuidadoDto>> ListarPorEpisodioAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Formatos activos de plan de cuidados; el aprobado por la sede primero.</summary>
    Task<IReadOnlyList<PlanCuidadoFormatoDto>> ListarFormatosAsync(Guid episodioId, CancellationToken ct = default);
}

/// <param name="OcurridoEn">null = ahora. El turno sale de esta hora y de los turnos de la sede.</param>
public sealed record RegistrarPlanCuidadoCmd(Guid EpisodioId, Guid FormDefinitionId, string ValoresJson, string? ResumenCuidados, Guid ProfesionalId,
    DateTimeOffset? OcurridoEn = null);

public sealed record PlanCuidadoDto(Guid Id, Guid EpisodioId, Guid FormDefinitionId, string FormatoNombre, string SchemaJson, int Secuencia, string ValoresJson,
    string? Turno, string? ResumenCuidados, bool RiesgoCaidas, bool RiesgoUlceras, bool Vigente, string ProfesionalNombre, DateTimeOffset OcurridoEn,
    bool Anulado, string? AnuladoMotivo);

/// <param name="Aprobado">La politica de la sede lo tiene aprobado con este mismo contenido.</param>
public sealed record PlanCuidadoFormatoDto(Guid Id, string Codigo, string Nombre, string? Version, string SchemaJson, bool Aprobado);

public sealed class PlanCuidadoService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit, TimeProvider clock,
    IAlertaClinicaService alertas, IHospitalizacionPolicyService politicas) : IPlanCuidadoService
{
    public async Task<PlanCuidadoDto> RegistrarAsync(RegistrarPlanCuidadoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.PlanCuidado, "Registrar el plan de cuidados", HospitalizacionPermisos.PermPlanCuidado);
        var resumen = SolicitudIngresoService.Opcional(cmd.ResumenCuidados, 1000, "El resumen de cuidados");
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (e, ingreso) = await EstanciaDb.BloquearAsync(db, cmd.EpisodioId, EpisodiosDb.Tenant(tenant), ct);
        if (e.Estado is not (EpisodioEstado.Arrived or EpisodioEstado.InProgress))
            throw new InvalidOperationException("El paciente esta de permiso; registra su regreso antes de valorarlo.");
        var form = await db.FormDefinitions.AsNoTracking().FirstOrDefaultAsync(f => f.Id == cmd.FormDefinitionId && f.Activo, ct);
        if (form is null || !string.Equals(form.Tipo?.Trim(), HospitalizacionFormatos.PlanCuidado, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El formato no es un plan de cuidados activo.");
        var faltan = Faltantes(form.SchemaJson, cmd.ValoresJson);
        if (faltan.Count > 0) throw new InvalidOperationException($"Completa los campos obligatorios: {string.Join(", ", faltan)}.");
        await SolicitudIngresoService.ValidarProfesionalAsync(db, cmd.ProfesionalId, "Quien valora", ct);
        var ocurrido = EstanciaDb.Hora(cmd.OcurridoEn, clock.GetUtcNow(), await EstanciaDb.IngresoEnAsync(db, e, ct), "la valoracion");

        var politica = await politicas.GetAsync(e.SucursalId, ct);
        var previos = await db.PlanesCuidadoEnfermeria.Where(p => p.EpisodioId == e.Id).ToListAsync(ct);
        var previo = previos.FirstOrDefault(p => p.Vigente);
        if (previo is not null && ocurrido < previo.OcurridoEn)
            throw new InvalidOperationException("Ya hay una valoracion mas reciente; la hora debe ser posterior a la del plan vigente.");
        if (previo is not null)
        {
            // Un solo vigente por episodio en la base: el anterior se guarda antes de agregar el nuevo.
            previo.Vigente = false;
            await db.SaveChangesAsync(ct);
        }
        var (caidas, ulceras) = MapaRiesgos.Leer(cmd.ValoresJson, politica.MapaSignosRiesgoJson);
        var plan = new PlanCuidadoEnfermeria
        {
            TenantId = e.TenantId,
            EpisodioId = e.Id,
            FormDefinitionId = form.Id,
            Secuencia = previos.Count == 0 ? 1 : previos.Max(p => p.Secuencia) + 1,
            PlanPrevioId = previo?.Id,
            ValoresJson = cmd.ValoresJson,
            Turno = HospitalizacionHora.TurnoEn(ocurrido, politica.TurnosJson)?.Turno,
            ResumenCuidados = resumen,
            RiesgoCaidas = caidas,
            RiesgoUlceras = ulceras,
            Vigente = true,
            ProfesionalId = cmd.ProfesionalId,
            OcurridoEn = ocurrido,
            Estado = PlanCuidadoEstado.Cerrado,
        };
        db.PlanesCuidadoEnfermeria.Add(plan);
        (ingreso.RiesgoCaidas, ingreso.RiesgoUlceras) = (caidas, ulceras);
        await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Plan de cuidados actualizado", ct, HospitalizacionAlertaTipos.PlanCuidadoVencido);
        // Sin el contenido clinico: solo que se registro.
        audit.Auditar(db, tenant, "hospitalizacion.plan_cuidado", nameof(PlanCuidadoEnfermeria), plan.Id, null,
            new { plan.EpisodioId, plan.Secuencia, plan.Turno, plan.RiesgoCaidas, plan.RiesgoUlceras, plan.OcurridoEn }, e.TenantId);
        await EpisodiosDb.GuardarAsync(db, ct, "Otro usuario acaba de registrar un plan. Actualiza la pantalla.");
        var dto = (await DtosAsync(db, [plan], ct))[0];
        await tx.CommitAsync(ct);
        return dto;
    }

    private static IReadOnlyList<string> Faltantes(string schemaJson, string valoresJson)
    {
        try { return FormSchemaObligatorios.Faltantes(schemaJson, valoresJson ?? ""); }
        catch (JsonException) { throw new InvalidOperationException("Los datos del plan de cuidados no son validos."); }
    }

    public async Task AnularAsync(Guid planId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.PlanCuidado, "Anular el plan de cuidados", HospitalizacionPermisos.PermPlanCuidado);
        var texto = SolicitudIngresoService.Motivo(motivo, "anular el plan de cuidados");
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var episodioId = await db.PlanesCuidadoEnfermeria.Where(p => p.Id == planId).Select(p => (Guid?)p.EpisodioId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El plan de cuidados no existe.");
        var (e, ingreso) = await EstanciaDb.BloquearAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        var planes = await db.PlanesCuidadoEnfermeria.Where(p => p.EpisodioId == e.Id).ToListAsync(ct);
        var plan = planes.First(p => p.Id == planId);
        if (plan.Anulado || !plan.Vigente) throw new InvalidOperationException("Solo se anula el plan vigente.");
        (plan.Vigente, plan.Anulado, plan.AnuladoMotivo) = (false, true, texto);
        await db.SaveChangesAsync(ct);
        var previo = planes.Where(p => !p.Anulado).MaxBy(p => p.Secuencia);
        if (previo is not null) previo.Vigente = true;
        (ingreso.RiesgoCaidas, ingreso.RiesgoUlceras) = (previo?.RiesgoCaidas ?? false, previo?.RiesgoUlceras ?? false);
        // Si el que vuelve a regir ya esta vencido, el proceso de vencimientos crea su propio aviso.
        await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "Plan de cuidados anulado", ct, HospitalizacionAlertaTipos.PlanCuidadoVencido);
        audit.Auditar(db, tenant, "hospitalizacion.plan_cuidado_anular", nameof(PlanCuidadoEnfermeria), plan.Id, new { plan.Secuencia, Vigente = true },
            new { plan.Anulado, VigenteSecuencia = previo?.Secuencia }, e.TenantId, texto);
        await EpisodiosDb.GuardarAsync(db, ct, "Otro usuario acaba de cambiar el plan. Actualiza la pantalla.");
        await tx.CommitAsync(ct);
    }

    public async Task<IReadOnlyList<PlanCuidadoDto>> ListarPorEpisodioAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var e = await EstanciaDb.LeerAsync(db, episodioId, permisos, ct);
        return await DtosAsync(db, await db.PlanesCuidadoEnfermeria.AsNoTracking().Where(p => p.EpisodioId == e.Id).OrderByDescending(p => p.Secuencia).ToListAsync(ct), ct);
    }

    private static async Task<List<PlanCuidadoDto>> DtosAsync(IApplicationDbContext db, List<PlanCuidadoEnfermeria> planes, CancellationToken ct)
    {
        var formIds = planes.Select(p => p.FormDefinitionId).Distinct().ToList();
        var forms = await db.FormDefinitions.AsNoTracking().Where(f => formIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var profIds = planes.Select(p => p.ProfesionalId).Distinct().ToList();
        var profesionales = await db.Profesionales.AsNoTracking().Where(p => profIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);
        return planes.Select(p => new PlanCuidadoDto(p.Id, p.EpisodioId, p.FormDefinitionId, forms[p.FormDefinitionId].Nombre, forms[p.FormDefinitionId].SchemaJson,
            p.Secuencia, p.ValoresJson, p.Turno, p.ResumenCuidados, p.RiesgoCaidas, p.RiesgoUlceras, p.Vigente, profesionales.GetValueOrDefault(p.ProfesionalId, ""),
            p.OcurridoEn, p.Anulado, p.AnuladoMotivo)).ToList();
    }

    public async Task<IReadOnlyList<PlanCuidadoFormatoDto>> ListarFormatosAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var sede = await db.Episodios.AsNoTracking().Where(e => e.Id == episodioId).Select(e => (Guid?)e.SucursalId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException(HospitalizacionService.MsgNoExiste);
        var aprobado = HospitalizacionFormatos.Leer((await politicas.GetAsync(sede, ct)).FormatosAprobadosJson).GetValueOrDefault(HospitalizacionFormatos.PlanCuidado);
        var formatos = await db.FormDefinitions.AsNoTracking().Where(f => f.Activo && f.Tipo == HospitalizacionFormatos.PlanCuidado).ToListAsync(ct);
        return formatos.Select(f => new PlanCuidadoFormatoDto(f.Id, f.Codigo, f.Nombre, f.Version, f.SchemaJson,
                HospitalizacionFormatos.Vigente(aprobado, HospitalizacionFormatos.PlanCuidado, f, FormSchemaHuella.De(f.SchemaJson))))
            .OrderByDescending(f => f.Aprobado).ThenBy(f => f.Nombre).ToList();
    }
}
