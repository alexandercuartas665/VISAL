using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;

namespace Visal.Application.Plataforma.Acceso;

/// <summary>
/// Capa 20 Ola 1 (H1): lectura del tab "Auditoria de lectura". Solo lee; todas las consultas van con el filtro
/// de tenant (<c>audit_lecturas_hc</c> es TenantEntity). <c>sql_console_logs</c> no es tenant-scoped: se filtra a
/// mano por el tenant activo. Contexto corto por operacion.
/// </summary>
public sealed class AuditLecturaConsultaService(IApplicationDbContextFactory dbFactory, ITenantContext tenant) : IAuditLecturaConsultaService
{
    public const int MaxDiasPorConsulta = 93;
    public const int TamanoMaximo = 200;
    public const int MaxFilasConsolaSql = 500;

    public async Task<PaginaDto<AuditLecturaDto>> ListarAsync(AuditLecturaFiltro f, int pagina, int tam, CancellationToken ct = default)
    {
        ValidarRango(f.Desde, f.Hasta);
        (pagina, tam) = Normalizar(pagina, tam);
        using var db = dbFactory.Create();
        var q = await AplicarFiltroAsync(db, db.AuditLecturasHc.AsNoTracking(), f, ct);
        var total = await q.LongCountAsync(ct);
        var filas = await q.OrderByDescending(x => x.OcurridoEn).ThenByDescending(x => x.Id)
            .Skip((pagina - 1) * tam).Take(tam).ToListAsync(ct);
        return new PaginaDto<AuditLecturaDto>(await ADtosAsync(db, filas, ct), pagina, tam, total);
    }

    public async Task<PaginaDto<AuditLecturaDto>> GetHistorialPacienteAsync(Guid pacienteId, int pagina, int tam, CancellationToken ct = default)
    {
        (pagina, tam) = Normalizar(pagina, tam);
        using var db = dbFactory.Create();
        var q = db.AuditLecturasHc.AsNoTracking().Where(x => x.PacienteId == pacienteId);
        var total = await q.LongCountAsync(ct);
        var filas = await q.OrderByDescending(x => x.OcurridoEn).ThenByDescending(x => x.Id)
            .Skip((pagina - 1) * tam).Take(tam).ToListAsync(ct);
        return new PaginaDto<AuditLecturaDto>(await ADtosAsync(db, filas, ct), pagina, tam, total);
    }

    public async Task<IReadOnlyList<AuditLecturaResumenUsuarioDto>> ResumenPorUsuarioAsync(DateTimeOffset desde, DateTimeOffset hasta, CancellationToken ct = default)
    {
        ValidarRango(desde, hasta);
        using var db = dbFactory.Create();
        var grupos = await db.AuditLecturasHc.AsNoTracking()
            .Where(x => x.OcurridoEn >= desde && x.OcurridoEn <= hasta)
            .GroupBy(x => x.UsuarioId)
            .Select(g => new
            {
                UsuarioId = g.Key,
                Lecturas = g.Count(x => x.Accion == AccesoClinicoAccion.Lectura),
                SinRelacion = g.Count(x => !x.TeniaRelacionAsistencial && x.PacienteId != Guid.Empty),
                BajoEmergencia = g.Count(x => x.AccesoEmergenciaId != null),
                Exportaciones = g.Count(x => x.Accion == AccesoClinicoAccion.Exportacion),
                PacientesDistintos = g.Where(x => x.PacienteId != Guid.Empty).Select(x => x.PacienteId).Distinct().Count(),
            })
            .ToListAsync(ct);
        var nombres = await NombresUsuariosAsync(db, grupos.Select(g => g.UsuarioId), ct);
        return grupos
            .Select(g => new AuditLecturaResumenUsuarioDto(g.UsuarioId, Nombre(nombres, g.UsuarioId), g.Lecturas, g.SinRelacion,
                g.BajoEmergencia, g.Exportaciones, g.PacientesDistintos))
            .OrderByDescending(r => r.SinRelacion).ThenByDescending(r => r.Lecturas).ThenBy(r => r.UsuarioNombre)
            .ToList();
    }

    public async Task<IReadOnlyList<SqlConsoleLogDto>> ListarConsolaSqlAsync(DateTimeOffset desde, DateTimeOffset hasta, Guid? usuarioId, CancellationToken ct = default)
    {
        ValidarRango(desde, hasta);
        if (tenant.TenantId is not Guid tid) { return Array.Empty<SqlConsoleLogDto>(); }
        using var db = dbFactory.Create();
        var q = db.SqlConsoleLogs.AsNoTracking()
            .Where(x => x.TenantId == tid && x.ExecutedAt >= desde && x.ExecutedAt <= hasta);
        if (usuarioId is Guid u) { q = q.Where(x => x.UserId == u); }
        return await q.OrderByDescending(x => x.ExecutedAt).Take(MaxFilasConsolaSql)
            .Select(x => new SqlConsoleLogDto(x.Id, x.TenantId, x.UserId, x.UserName, x.Query, x.QueryType,
                x.RowsAffected, x.RowsReturned, x.DurationMs, x.Success, x.ErrorMessage, x.ExecutedAt))
            .ToListAsync(ct);
    }

    public async IAsyncEnumerable<string> ExportarCsvAsync(AuditLecturaFiltro f, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ValidarRango(f.Desde, f.Hasta);
        yield return "Ocurrido;Usuario;Paciente;Objeto;Numero;Accion;Finalidad;Pantalla;Relacion asistencial;Acceso de emergencia;Justificacion;IP;Correlation id;Filas exportadas";

        using var db = dbFactory.Create();
        var q = (await AplicarFiltroAsync(db, db.AuditLecturasHc.AsNoTracking(), f, ct))
            .OrderByDescending(x => x.OcurridoEn).ThenByDescending(x => x.Id);
        // Por lotes de 500 para resolver nombres y documentos sin N+1 y sin materializar todo el rango.
        const int lote = 500;
        for (var salto = 0; ; salto += lote)
        {
            var filas = await q.Skip(salto).Take(lote).ToListAsync(ct);
            if (filas.Count == 0) { yield break; }
            foreach (var d in await ADtosAsync(db, filas, ct))
            {
                yield return string.Join(';',
                    Csv(d.OcurridoEn.ToOffset(Bogota).ToString("yyyy-MM-dd HH:mm:ss")),
                    Csv(d.UsuarioNombre),
                    Csv(d.PacienteDocumentoEnmascarado),
                    Csv(AuditLecturaEtiquetas.Objeto(d.ObjetoTipo)),
                    Csv(d.ObjetoNumero),
                    Csv(AuditLecturaEtiquetas.Accion(d.Accion)),
                    Csv(AuditLecturaEtiquetas.Finalidad(d.Finalidad)),
                    Csv(d.Pantalla),
                    Csv(d.PacienteId == Guid.Empty ? "-" : (d.TeniaRelacionAsistencial ? "si" : "no")),
                    Csv(d.AccesoEmergenciaId is null ? "-" : "si"),
                    Csv(d.Justificacion),
                    Csv(d.IpAddress),
                    Csv(d.CorrelationId),
                    d.FilasExportadas?.ToString() ?? "");
            }
            if (filas.Count < lote) { yield break; }
        }
    }

    private static readonly TimeSpan Bogota = TimeSpan.FromHours(-5);

    private async Task<IQueryable<AuditLecturaHc>> AplicarFiltroAsync(
        IApplicationDbContext db, IQueryable<AuditLecturaHc> q, AuditLecturaFiltro f, CancellationToken ct)
    {
        q = q.Where(x => x.OcurridoEn >= f.Desde && x.OcurridoEn <= f.Hasta);
        if (f.PacienteId is Guid p) { q = q.Where(x => x.PacienteId == p); }
        if (f.UsuarioId is Guid u) { q = q.Where(x => x.UsuarioId == u); }
        if (f.ObjetoTipo is ObjetoClinicoTipo o) { q = q.Where(x => x.ObjetoTipo == o); }
        if (f.Accion is AccesoClinicoAccion a) { q = q.Where(x => x.Accion == a); }
        if (f.Finalidad is AccesoClinicoFinalidad fi) { q = q.Where(x => x.Finalidad == fi); }
        if (f.SoloSinRelacion) { q = q.Where(x => !x.TeniaRelacionAsistencial && x.PacienteId != Guid.Empty); }
        if (f.SoloBajoEmergencia) { q = q.Where(x => x.AccesoEmergenciaId != null); }
        if (f.AccesoEmergenciaId is Guid ae) { q = q.Where(x => x.AccesoEmergenciaId == ae); }
        if (!string.IsNullOrWhiteSpace(f.Pantalla))
        {
            var pant = f.Pantalla.Trim().ToLower();
            q = q.Where(x => x.Pantalla.ToLower().Contains(pant));
        }
        if (f.SucursalId is Guid suc)
        {
            // La fila no guarda sede: se filtra por los usuarios asignados a la sede (sede principal o adicional).
            var usuarios = await db.TenantUsers.AsNoTracking()
                .Where(t => t.SucursalId == suc || db.TenantUserSucursales.Any(s => s.TenantUserId == t.Id && s.SucursalId == suc))
                .Select(t => t.PlatformUserId)
                .ToListAsync(ct);
            q = q.Where(x => usuarios.Contains(x.UsuarioId));
        }
        if (!string.IsNullOrWhiteSpace(f.Texto))
        {
            // Texto: numero del objeto, pantalla o documento exacto del paciente (nunca nombre: no se busca PHI libre aqui).
            var t = f.Texto.Trim();
            var tl = t.ToLower();
            var pacientes = await db.Pacientes.AsNoTracking().Where(x => x.NumeroDocumento == t).Select(x => x.Id).ToListAsync(ct);
            q = q.Where(x => (x.ObjetoNumero != null && x.ObjetoNumero.ToLower().Contains(tl))
                || x.Pantalla.ToLower().Contains(tl)
                || pacientes.Contains(x.PacienteId));
        }
        return q;
    }

    private static async Task<IReadOnlyList<AuditLecturaDto>> ADtosAsync(IApplicationDbContext db, IReadOnlyList<AuditLecturaHc> filas, CancellationToken ct)
    {
        if (filas.Count == 0) { return Array.Empty<AuditLecturaDto>(); }
        var nombres = await NombresUsuariosAsync(db, filas.Select(f => f.UsuarioId), ct);
        var pacIds = filas.Select(f => f.PacienteId).Where(id => id != Guid.Empty).Distinct().ToList();
        var docs = await db.Pacientes.AsNoTracking().Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.TipoDocumento, p.NumeroDocumento })
            .ToDictionaryAsync(p => p.Id, p => Enmascarar(p.TipoDocumento, p.NumeroDocumento), ct);
        return filas.Select(x => new AuditLecturaDto(
            x.Id, x.UsuarioId, Nombre(nombres, x.UsuarioId), x.ProfesionalId, x.PacienteId,
            x.PacienteId == Guid.Empty ? "-" : (docs.TryGetValue(x.PacienteId, out var d) ? d : "-"),
            x.EpisodioId, x.ObjetoTipo, x.ObjetoId, x.ObjetoNumero, x.Accion, x.Finalidad, x.Pantalla,
            x.TeniaRelacionAsistencial, x.AccesoEmergenciaId, x.Justificacion, x.SesionId, x.CorrelationId, x.IpAddress,
            x.OcurridoEn, x.FilasExportadas, x.DetalleJson)).ToList();
    }

    /// <summary>Nombre visible de los PlatformUser (global, sin filtro de tenant: solo nombre/correo de los ids pedidos).</summary>
    internal static async Task<Dictionary<Guid, string>> NombresUsuariosAsync(IApplicationDbContext db, IEnumerable<Guid> ids, CancellationToken ct)
    {
        var lista = ids.Distinct().ToList();
        if (lista.Count == 0) { return new(); }
        return await db.PlatformUsers.AsNoTracking().Where(u => lista.Contains(u.Id))
            .Select(u => new { u.Id, Nombre = u.DisplayName ?? u.Email })
            .ToDictionaryAsync(u => u.Id, u => u.Nombre, ct);
    }

    internal static string Nombre(Dictionary<Guid, string> nombres, Guid id) =>
        nombres.TryGetValue(id, out var n) ? n : "(usuario " + id.ToString()[..8] + ")";

    /// <summary>"CC 12******": tipo + dos primeros caracteres; el resto oculto (H1: sin PHI mas alla del numero del objeto).</summary>
    public static string Enmascarar(string? tipo, string? numero)
    {
        var n = (numero ?? "").Trim();
        var visible = n.Length <= 2 ? n : n[..2];
        var oculto = new string('*', Math.Max(n.Length - visible.Length, 2));
        return $"{(string.IsNullOrWhiteSpace(tipo) ? "" : tipo.Trim() + " ")}{visible}{oculto}";
    }

    private static void ValidarRango(DateTimeOffset desde, DateTimeOffset hasta)
    {
        if (hasta < desde) { throw new InvalidOperationException("La fecha final debe ser posterior a la inicial."); }
        if ((hasta - desde).TotalDays > MaxDiasPorConsulta)
        {
            throw new InvalidOperationException($"El rango maximo por consulta es de {MaxDiasPorConsulta} dias.");
        }
    }

    private static (int pagina, int tam) Normalizar(int pagina, int tam) =>
        (Math.Max(1, pagina), Math.Clamp(tam <= 0 ? 50 : tam, 1, TamanoMaximo));

    private static string Csv(string? s)
    {
        if (string.IsNullOrEmpty(s)) { return ""; }
        var needsQuote = s.Contains(';') || s.Contains('"') || s.Contains('\n') || s.Contains('\r');
        return needsQuote ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}

/// <summary>Etiquetas en lenguaje de usuario (maqueta plataforma.html, tab Auditoria de lectura).</summary>
public static class AuditLecturaEtiquetas
{
    public static string Objeto(ObjetoClinicoTipo t) => t switch
    {
        ObjetoClinicoTipo.HistoriaClinica => "Historia clinica",
        ObjetoClinicoTipo.NotaMedica => "Nota medica",
        ObjetoClinicoTipo.Episodio => "Episodio",
        ObjetoClinicoTipo.Paciente => "Paciente",
        ObjetoClinicoTipo.DocumentoHc => "Documento de la HC",
        ObjetoClinicoTipo.Orden => "Orden",
        ObjetoClinicoTipo.Estudio => "Estudio",
        ObjetoClinicoTipo.Escala => "Escala",
        ObjetoClinicoTipo.Revision => "Revision",
        ObjetoClinicoTipo.Exportacion => "Exportacion",
        _ => t.ToString(),
    };

    public static string Accion(AccesoClinicoAccion a) => a switch
    {
        AccesoClinicoAccion.Lectura => "Lectura",
        AccesoClinicoAccion.Exportacion => "Exportacion",
        AccesoClinicoAccion.Impresion => "Impresion",
        AccesoClinicoAccion.Intercambio => "Envio a otra entidad",
        AccesoClinicoAccion.BusquedaPaciente => "Busqueda de paciente",
        _ => a.ToString(),
    };

    public static string Finalidad(AccesoClinicoFinalidad f) => f switch
    {
        AccesoClinicoFinalidad.AtencionDirecta => "Atencion directa",
        AccesoClinicoFinalidad.Auditoria => "Auditoria",
        AccesoClinicoFinalidad.Administrativa => "Administrativa",
        AccesoClinicoFinalidad.Emergencia => "Emergencia",
        AccesoClinicoFinalidad.Facturacion => "Facturacion",
        AccesoClinicoFinalidad.Investigacion => "Investigacion",
        AccesoClinicoFinalidad.SoporteTecnico => "Soporte tecnico",
        AccesoClinicoFinalidad.Desconocida => "Sin finalidad declarada",
        _ => f.ToString(),
    };
}
