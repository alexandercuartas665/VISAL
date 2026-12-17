using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Tenancy.Forms;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Aprobacion clinica de los formatos de plan de cuidados y epicrisis (ambito formulario.clinico, decision 6). La
/// evidencia queda en la politica (FormatosAprobadosJson) y en la auditoria gobierno_clinico.aprobar.
/// </summary>
public sealed partial class HospitalizacionPolicyService
{
    public async Task<IReadOnlyList<FormatoClinicoDto>> ListarFormatosAsync(Guid policyId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var aprobados = HospitalizacionFormatos.Leer((await FilaAsync(db, policyId, ct)).FormatosAprobadosJson);
        var nombres = await NombresAsync(db, aprobados.Values.Select(a => a.AprobadoPorUsuarioId), ct);
        return (await FormatosAsync(db, ct)).Select(f =>
        {
            var tipo = TipoDe(f);
            var a = aprobados.GetValueOrDefault(tipo) is { } x && x.FormDefinitionId == f.Id ? x : null;
            return new FormatoClinicoDto(f.Id, tipo, f.Codigo, f.Nombre, f.Version, f.Activo, a,
                a is null ? null : nombres.GetValueOrDefault(a.AprobadoPorUsuarioId), Vigente(a, tipo, f));
        }).OrderByDescending(f => f.Tipo, StringComparer.Ordinal).ThenBy(f => f.Nombre, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<HospitalizacionPolicyDto> AprobarFormatoAsync(Guid policyId, Guid formDefinitionId, string? evidenciaUrl, CancellationToken ct = default)
    {
        var (tid, actor) = Contexto();
        using var db = dbFactory.Create();
        var fila = await FilaAsync(db, policyId, ct);
        var form = (await FormatosAsync(db, ct)).FirstOrDefault(f => f.Id == formDefinitionId)
            ?? throw new InvalidOperationException("El formato no existe o no es de plan de cuidados ni de epicrisis.");
        if (!await aprobacion.PuedeAprobarUsuarioActualAsync(AmbitosAprobacion.FormularioClinico, fila.SucursalId, ct)
            || await usuarioActual.TenantUserIdAsync(ct) is not Guid aprobador)
            throw new InvalidOperationException("No eres aprobador clinico de formatos para esta sede.");

        var tipo = TipoDe(form);
        var aprobados = HospitalizacionFormatos.Leer(fila.FormatosAprobadosJson);
        var anterior = aprobados.GetValueOrDefault(tipo);
        if (Vigente(anterior, tipo, form)) throw new InvalidOperationException("Ese formato ya esta aprobado para esta politica.");
        var nueva = new FormatoAprobado(form.Id, form.Codigo, form.Version, FormSchemaHuella.De(form.SchemaJson), aprobador, clock.GetUtcNow(),
            string.IsNullOrWhiteSpace(evidenciaUrl) ? null : evidenciaUrl.Trim());
        aprobados[tipo] = nueva;
        fila.FormatosAprobadosJson = HospitalizacionFormatos.Escribir(aprobados);
        audit.Write(db, actor, "gobierno_clinico.aprobar", nameof(FormDefinition), form.Id, anterior,
            new { Ambito = AmbitosAprobacion.FormularioClinico, PoliticaId = fila.Id, fila.SucursalId, Tipo = tipo, Aprobacion = nueva }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        Invalidar(tid);
        return Dto(fila);
    }

    /// <summary>Los dos formatos estan activos y siguen iguales a lo aprobado.</summary>
    private static async Task<bool> FormatosListosAsync(IApplicationDbContext db, HospitalizacionPolicy fila, CancellationToken ct)
    {
        var aprobados = HospitalizacionFormatos.Leer(fila.FormatosAprobadosJson);
        var formatos = await FormatosAsync(db, ct);
        return HospitalizacionFormatos.Tipos.All(t => aprobados.GetValueOrDefault(t) is { } a
            && formatos.FirstOrDefault(f => f.Id == a.FormDefinitionId) is { Activo: true } f && Vigente(a, t, f));
    }

    private static bool Vigente(FormatoAprobado? a, string tipo, FormDefinition f) =>
        HospitalizacionFormatos.Vigente(a, tipo, f, FormSchemaHuella.De(f.SchemaJson));

    private static string TipoDe(FormDefinition f) => f.Tipo!.Trim().ToUpperInvariant();

    private static Task<List<FormDefinition>> FormatosAsync(IApplicationDbContext db, CancellationToken ct) =>
        db.FormDefinitions.AsNoTracking()
            .Where(f => f.Tipo != null && (f.Tipo.Trim().ToUpper() == HospitalizacionFormatos.PlanCuidado || f.Tipo.Trim().ToUpper() == HospitalizacionFormatos.Epicrisis))
            .ToListAsync(ct);

    private static async Task<Dictionary<Guid, string>> NombresAsync(IApplicationDbContext db, IEnumerable<Guid> tenantUserIds, CancellationToken ct)
    {
        var ids = tenantUserIds.Distinct().ToList();
        return ids.Count == 0 ? [] : await db.TenantUsers.AsNoTracking().Where(t => ids.Contains(t.Id))
            .Select(t => new { t.Id, Nombre = t.PlatformUser != null && t.PlatformUser.DisplayName != null ? t.PlatformUser.DisplayName : t.Email })
            .ToDictionaryAsync(t => t.Id, t => t.Nombre, ct);
    }
}
