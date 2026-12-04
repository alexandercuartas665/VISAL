using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20 Ola 1 (doc 4 seccion 3.1, D3): unico escritor de <see cref="AuditLecturaHc"/>. Insert sincrono en un
/// contexto corto propio; nunca lanza (la atencion no se bloquea por un fallo de auditoria) y nunca logea PHI.
/// Reglas de la politica:
/// - <c>AuditarLecturaHabilitada</c> gobierna las lecturas de objetos clinicos (RegistrarLecturaAsync).
/// - Las exportaciones se registran siempre (sacan datos en bloque).
/// - Las busquedas de paciente solo si <c>AuditarBusquedasPaciente</c>; se guarda el hash del texto, nunca el texto.
/// Exportaciones sin paciente y busquedas guardan <c>PacienteId = Guid.Empty</c> y <c>TeniaRelacionAsistencial = false</c>;
/// la consulta las excluye de "sin relacion asistencial" (no hay paciente con quien tener relacion).
/// </summary>
public sealed class ClinicalReadAuditor(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IPoliticaAccesoClinicoService politicas,
    IRelacionAsistencialResolver relacion,
    IClinicalAccessOrigen origen,
    ILogger<ClinicalReadAuditor> logger) : IClinicalReadAuditor
{
    public async Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default)
    {
        try
        {
            if (tenant.TenantId is not Guid tid || tenant.UserId is not Guid uid) { return; }
            var pol = await politicas.GetAsync(ct);
            if (!pol.AuditarLecturaHabilitada) { return; }
            var rel = await relacion.ResolverAsync(uid, cmd.PacienteId, ct);
            await InsertarAsync(new AuditLecturaHc
            {
                TenantId = tid,
                UsuarioId = uid,
                PacienteId = cmd.PacienteId,
                EpisodioId = cmd.EpisodioId,
                ObjetoTipo = cmd.ObjetoTipo,
                ObjetoId = cmd.ObjetoId,
                ObjetoNumero = Recortar(cmd.ObjetoNumero, 60),
                Accion = AccesoClinicoAccion.Lectura,
                Finalidad = cmd.Finalidad,
                Pantalla = Recortar(cmd.Pantalla, 200) ?? "",
                TeniaRelacionAsistencial = rel.TieneRelacion,
                AccesoEmergenciaId = cmd.AccesoEmergenciaId,
                DetalleJson = cmd.DetalleJson,
            }, ct);
            if (cmd.AccesoEmergenciaId is Guid aeId) { await SumarLecturaEmergenciaAsync(aeId, ct); }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Auditoria de lectura: no se pudo registrar la lectura ({ObjetoTipo}) desde {Pantalla}.", cmd.ObjetoTipo, cmd.Pantalla);
        }
    }

    /// <summary>
    /// Ola 2 recortada: cache <c>AccesoEmergencia.LecturasRegistradas</c>. En Postgres es un UPDATE atomico
    /// (lecturas_registradas + 1, con el filtro de tenant); EF InMemory (tests) no soporta ExecuteUpdate.
    /// </summary>
    private async Task SumarLecturaEmergenciaAsync(Guid accesoId, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        if (db.Database.IsRelational())
        {
            await db.AccesosEmergencia.Where(a => a.Id == accesoId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.LecturasRegistradas, a => a.LecturasRegistradas + 1), ct);
            return;
        }
        var fila = await db.AccesosEmergencia.FirstOrDefaultAsync(a => a.Id == accesoId, ct);
        if (fila is null) { return; }
        fila.LecturasRegistradas++;
        await db.SaveChangesAsync(ct);
    }

    public async Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default)
    {
        try
        {
            if (tenant.TenantId is not Guid tid || tenant.UserId is not Guid uid) { return; }
            var pacienteId = cmd.PacienteId ?? Guid.Empty;
            var conRelacion = pacienteId != Guid.Empty && (await relacion.ResolverAsync(uid, pacienteId, ct)).TieneRelacion;
            await InsertarAsync(new AuditLecturaHc
            {
                TenantId = tid,
                UsuarioId = uid,
                PacienteId = pacienteId,
                ObjetoTipo = cmd.ObjetoTipo,
                ObjetoId = Guid.Empty,
                Accion = cmd.Accion,
                Finalidad = AccesoClinicoFinalidad.Administrativa,
                Pantalla = Recortar(cmd.Pantalla, 200) ?? "",
                TeniaRelacionAsistencial = conRelacion,
                FilasExportadas = cmd.FilasExportadas,
                DetalleJson = string.IsNullOrWhiteSpace(cmd.FiltrosJson) ? null : cmd.FiltrosJson,
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Auditoria de lectura: no se pudo registrar la exportacion desde {Pantalla}.", cmd.Pantalla);
        }
    }

    public async Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default)
    {
        try
        {
            if (tenant.TenantId is not Guid tid) { return; }
            var pol = await politicas.GetAsync(ct);
            if (!pol.AuditarBusquedasPaciente) { return; }
            var detalle = System.Text.Json.JsonSerializer.Serialize(new { hash = textoBusquedaHash, resultados });
            await InsertarAsync(new AuditLecturaHc
            {
                TenantId = tid,
                UsuarioId = usuarioId,
                PacienteId = Guid.Empty,
                ObjetoTipo = ObjetoClinicoTipo.Paciente,
                ObjetoId = Guid.Empty,
                Accion = AccesoClinicoAccion.BusquedaPaciente,
                Finalidad = AccesoClinicoFinalidad.Desconocida,
                Pantalla = Recortar(pantalla, 200) ?? "",
                TeniaRelacionAsistencial = false,
                DetalleJson = detalle,
            }, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Auditoria de lectura: no se pudo registrar la busqueda de paciente desde {Pantalla}.", pantalla);
        }
    }

    private async Task InsertarAsync(AuditLecturaHc fila, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        fila.ProfesionalId = await db.TenantUsers.AsNoTracking()
            .Where(t => t.PlatformUserId == fila.UsuarioId)
            .Select(t => t.ProfesionalId)
            .FirstOrDefaultAsync(ct);
        fila.SesionId = Recortar(origen.SesionId, 100);
        fila.CorrelationId = Recortar(origen.CorrelationId, 100);
        fila.IpAddress = Recortar(origen.IpAddress, 64);
        fila.OcurridoEn = DateTimeOffset.UtcNow;
        db.AuditLecturasHc.Add(fila);
        await db.SaveChangesAsync(ct);
    }

    private static string? Recortar(string? s, int max) =>
        s is null ? null : (s.Length <= max ? s : s[..max]);

    /// <summary>Hash SHA-256 (hex, minusculas) del texto normalizado de una busqueda. Lo usa PacienteBuscador.</summary>
    public static string HashBusqueda(string texto)
    {
        var norm = (texto ?? "").Trim().ToLowerInvariant();
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(norm));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
