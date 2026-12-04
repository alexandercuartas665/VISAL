using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 doc 3 seccion 2 y doc 4 seccion 3: versiones de protocolo por sede. Las transiciones pasan SOLO por
/// <see cref="ProtocoloEstadoValidator"/>; la aprobacion la hace IAprobacionClinicaService (el aprobador es el usuario
/// actual). Una version con triajes nunca se edita. Contexto corto por operacion.
/// </summary>
public sealed class ProtocoloTriajeService(
    IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit, TimeProvider clock,
    IAprobacionClinicaService aprobacion, IUrgenciasPolicyService politicas) : IProtocoloTriajeService
{
    public const string TipoFormulario = "TRIAJE";
    public const int CodigoMaxLength = 40;
    public const int NombreMaxLength = 200;
    public const int NotasMaxLength = 2000;

    public async Task<IReadOnlyList<ProtocoloTriajeVersionDto>> ListarAsync(Guid? sucursalId, bool soloActivos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.ProtocolosTriajeVersion.AsNoTracking().AsQueryable();
        if (sucursalId is Guid s) { q = q.Where(p => p.SucursalId == s || p.SucursalId == null); }
        if (soloActivos) { q = q.Where(p => p.Estado == ProtocoloEstado.Activo); }
        var lista = await Proyectar(db, q).ToListAsync(ct);
        return lista.OrderBy(p => p.SucursalId is null ? 0 : 1).ThenBy(p => p.SucursalNombre ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Codigo, StringComparer.Ordinal).ThenBy(p => p.Poblacion).ThenByDescending(p => p.Version).ToList();
    }

    public async Task<ProtocoloTriajeVersionDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await Proyectar(db, db.ProtocolosTriajeVersion.AsNoTracking().Where(p => p.Id == id)).FirstOrDefaultAsync(ct);
    }

    public async Task<ProtocoloTriajeVersionDto> CrearVersionAsync(CrearVersionProtocoloCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var (tid, actor) = Contexto("crear la version del protocolo");
        using var db = dbFactory.Create();
        ProtocoloTriajeVersion? origen = null;
        if (cmd.DesdeVersionId is Guid desde)
        {
            origen = await db.ProtocolosTriajeVersion.AsNoTracking().FirstOrDefaultAsync(p => p.Id == desde, ct)
                ?? throw new InvalidOperationException("La version de origen no existe.");
        }
        var codigo = Texto(cmd.Codigo, "el codigo del protocolo", CodigoMaxLength).ToUpperInvariant();
        var nombre = Texto(cmd.Nombre, "el nombre de la version", NombreMaxLength);
        var definicion = string.IsNullOrWhiteSpace(cmd.DefinicionJson) ? origen?.DefinicionJson ?? "" : cmd.DefinicionJson.Trim();
        ValidarDefinicion(definicion);
        await ValidarSedeAsync(db, cmd.SucursalId, ct);
        await ValidarFormularioAsync(db, cmd.FormDefinitionId, ct);

        var version = 1 + (await db.ProtocolosTriajeVersion
            .Where(p => p.SucursalId == cmd.SucursalId && p.Codigo == codigo && p.Poblacion == cmd.Poblacion)
            .MaxAsync(p => (int?)p.Version, ct) ?? 0);
        var fila = new ProtocoloTriajeVersion
        {
            TenantId = tid, SucursalId = cmd.SucursalId, Codigo = codigo, Version = version, Nombre = nombre, Poblacion = cmd.Poblacion,
            FormDefinitionId = cmd.FormDefinitionId, DefinicionJson = definicion, Estado = ProtocoloEstado.Borrador, EsSeed = false,
            Notas = Opcional(cmd.Notas, NotasMaxLength),
        };
        db.ProtocolosTriajeVersion.Add(fila);
        audit.Write(db, actor, "urgencias.protocolo.crear_version", nameof(ProtocoloTriajeVersion), fila.Id, null,
            new { fila.SucursalId, fila.Codigo, fila.Version, Poblacion = fila.Poblacion.ToString(), DesdeVersionId = origen?.Id }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(fila.Id, ct))!;
    }

    public async Task<ProtocoloTriajeVersionDto> ActualizarBorradorAsync(ActualizarProtocoloCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var (tid, actor) = Contexto("editar la version del protocolo");
        using var db = dbFactory.Create();
        var fila = await db.ProtocolosTriajeVersion.FirstOrDefaultAsync(p => p.Id == cmd.Id, ct) ?? throw new InvalidOperationException("La version no existe.");
        if (fila.Estado != ProtocoloEstado.Borrador) { throw new InvalidOperationException("Solo se edita una version en Borrador; crea una version nueva."); }
        if (await TieneTriajesAsync(db, fila.Id, ct)) { throw new InvalidOperationException("La version ya tiene triajes: crea una version nueva."); }
        var definicion = (cmd.DefinicionJson ?? "").Trim();
        ValidarDefinicion(definicion);
        await ValidarFormularioAsync(db, cmd.FormDefinitionId, ct);

        var antes = new { fila.Nombre, fila.FormDefinitionId, fila.DefinicionJson, fila.Notas };
        fila.Nombre = Texto(cmd.Nombre, "el nombre de la version", NombreMaxLength);
        fila.FormDefinitionId = cmd.FormDefinitionId;
        fila.DefinicionJson = definicion;
        fila.Notas = Opcional(cmd.Notas, NotasMaxLength);
        audit.Write(db, actor, "urgencias.protocolo.editar", nameof(ProtocoloTriajeVersion), fila.Id, antes,
            new { fila.Nombre, fila.FormDefinitionId, fila.DefinicionJson, fila.Notas }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        return (await GetAsync(fila.Id, ct))!;
    }

    public async Task<ProtocoloTriajeVersionDto> AprobarAsync(Guid id, string? evidenciaUrl, CancellationToken ct = default)
    {
        Guid? sucursalId;
        using (var db = dbFactory.Create())
        {
            sucursalId = (await db.ProtocolosTriajeVersion.AsNoTracking().Where(p => p.Id == id).Select(p => new { p.SucursalId }).FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("La version no existe.")).SucursalId;
        }
        await aprobacion.AprobarAsync(AmbitosAprobacion.TriajeProtocolo, id, sucursalId, evidenciaUrl, ct);
        return (await GetAsync(id, ct))!;
    }

    public async Task<ProtocoloTriajeVersionDto> ActivarAsync(Guid id, CancellationToken ct = default)
    {
        var (tid, actor) = Contexto("activar la version del protocolo");
        Guid? sucursalId;
        using (var lectura = dbFactory.Create())
        {
            sucursalId = (await lectura.ProtocolosTriajeVersion.AsNoTracking().Where(p => p.Id == id).Select(p => new { p.SucursalId }).FirstOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("La version no existe.")).SucursalId;
        }
        // Politica que gobierna la version: la de su sede (con herencia del tenant) o la del tenant.
        var politica = sucursalId is Guid s ? await politicas.GetAsync(s, ct) : await politicas.GetDelTenantAsync(ct);

        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var fila = await db.ProtocolosTriajeVersion.FirstAsync(p => p.Id == id, ct);
        var error = ProtocoloEstadoValidator.Validar(fila.Estado, ProtocoloEstado.Activo,
            new ContextoTransicionProtocolo(PermitirNoAprobado: politica.PermitirProtocoloNoAprobado, HabilitadoProduccion: politica.HabilitadoProduccion));
        if (error is not null) { throw new InvalidOperationException(error); }

        var ahora = clock.GetUtcNow();
        var anterior = await db.ProtocolosTriajeVersion
            .FirstOrDefaultAsync(p => p.Id != fila.Id && p.SucursalId == fila.SucursalId && p.Poblacion == fila.Poblacion && p.Estado == ProtocoloEstado.Activo, ct);
        if (anterior is not null)
        {
            anterior.Estado = ProtocoloEstado.Retirado;
            anterior.VigenteHasta = ahora;
            audit.Write(db, actor, "urgencias.protocolo.retirar", nameof(ProtocoloTriajeVersion), anterior.Id,
                new { Estado = nameof(ProtocoloEstado.Activo) }, new { Estado = nameof(ProtocoloEstado.Retirado), anterior.VigenteHasta, ReemplazadaPor = fila.Id },
                tenantId: tid, reason: "Activacion de otra version de la misma sede y poblacion");
            // Primero se guarda el retiro: el UNIQUE parcial (una Activo por sede y poblacion) se valida por sentencia.
            await db.SaveChangesAsync(ct);
        }
        var estadoAntes = fila.Estado;
        fila.Estado = ProtocoloEstado.Activo;
        fila.VigenteDesde = ahora;
        audit.Write(db, actor, "urgencias.protocolo.activar", nameof(ProtocoloTriajeVersion), fila.Id,
            new { Estado = estadoAntes.ToString() }, new { Estado = fila.Estado.ToString(), fila.VigenteDesde, Retirada = anterior?.Id }, tenantId: tid);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return (await GetAsync(id, ct))!;
    }

    public async Task<ProtocoloTriajeVersionDto> RetirarAsync(Guid id, string motivo, CancellationToken ct = default)
    {
        var (tid, actor) = Contexto("retirar la version del protocolo");
        if (string.IsNullOrWhiteSpace(motivo)) { throw new InvalidOperationException("Indica el motivo para retirar la version."); }
        using var db = dbFactory.Create();
        var fila = await db.ProtocolosTriajeVersion.FirstOrDefaultAsync(p => p.Id == id, ct) ?? throw new InvalidOperationException("La version no existe.");
        var error = ProtocoloEstadoValidator.Validar(fila.Estado, ProtocoloEstado.Retirado, new ContextoTransicionProtocolo());
        if (error is not null) { throw new InvalidOperationException(error); }
        var estadoAntes = fila.Estado;
        fila.Estado = ProtocoloEstado.Retirado;
        fila.VigenteHasta = clock.GetUtcNow();
        audit.Write(db, actor, "urgencias.protocolo.retirar", nameof(ProtocoloTriajeVersion), fila.Id,
            new { Estado = estadoAntes.ToString() }, new { Estado = fila.Estado.ToString(), fila.VigenteHasta }, tenantId: tid, reason: motivo.Trim());
        await db.SaveChangesAsync(ct);
        return (await GetAsync(id, ct))!;
    }

    public async Task<ProtocoloTriajeVersionDto?> ResolverActivoAsync(Guid sucursalId, PoblacionTriaje poblacion, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var poblaciones = poblacion == PoblacionTriaje.General ? new[] { PoblacionTriaje.General } : new[] { poblacion, PoblacionTriaje.General };
        var activos = await Proyectar(db, db.ProtocolosTriajeVersion.AsNoTracking()
                .Where(p => p.Estado == ProtocoloEstado.Activo && (p.SucursalId == sucursalId || p.SucursalId == null) && poblaciones.Contains(p.Poblacion)))
            .ToListAsync(ct);
        // Cascada: (poblacion, sede) -> (poblacion, tenant) -> (General, sede) -> (General, tenant).
        foreach (var pob in poblaciones)
        {
            var hit = activos.FirstOrDefault(p => p.Poblacion == pob && p.SucursalId == sucursalId)
                ?? activos.FirstOrDefault(p => p.Poblacion == pob && p.SucursalId == null);
            if (hit is not null) { return hit; }
        }
        return null;
    }

    private (Guid Tenant, Guid Actor) Contexto(string accion)
    {
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException($"Sin empresa activa para {accion}."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException($"Sin usuario activo para {accion}."); }
        return (tid, actor);
    }

    private static void ValidarDefinicion(string definicion)
    {
        if (string.IsNullOrWhiteSpace(definicion)) { throw new InvalidOperationException("La definicion del protocolo es obligatoria."); }
        var errores = TriajeRuleEngine.ValidarDefinicion(definicion);
        if (errores.Count > 0) { throw new InvalidOperationException("La definicion del protocolo no es valida: " + string.Join(" ", errores)); }
    }

    private static async Task ValidarSedeAsync(IApplicationDbContext db, Guid? sucursalId, CancellationToken ct)
    {
        if (sucursalId is Guid s && !await db.Sucursales.AnyAsync(x => x.Id == s, ct))
        {
            throw new InvalidOperationException("La sede no existe en esta empresa.");
        }
    }

    private static async Task ValidarFormularioAsync(IApplicationDbContext db, Guid formId, CancellationToken ct)
    {
        var tipo = await db.FormDefinitions.AsNoTracking().Where(f => f.Id == formId).Select(f => new { f.Tipo }).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El formulario no existe en esta empresa.");
        if (!string.Equals(tipo.Tipo?.Trim(), TipoFormulario, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"El formulario del protocolo debe ser de tipo {TipoFormulario}.");
        }
    }

    private static Task<bool> TieneTriajesAsync(IApplicationDbContext db, Guid versionId, CancellationToken ct) =>
        db.Triajes.AnyAsync(t => t.ProtocoloVersionId == versionId, ct);

    private static string Texto(string? valor, string que, int max)
    {
        var v = (valor ?? "").Trim();
        if (v.Length == 0) { throw new InvalidOperationException($"Indica {que}."); }
        if (v.Length > max) { throw new InvalidOperationException($"{char.ToUpperInvariant(que[0])}{que[1..]} admite maximo {max} caracteres."); }
        return v;
    }

    private static string? Opcional(string? valor, int max)
    {
        if (string.IsNullOrWhiteSpace(valor)) { return null; }
        var v = valor.Trim();
        if (v.Length > max) { throw new InvalidOperationException($"Las notas admiten maximo {max} caracteres."); }
        return v;
    }

    private static IQueryable<ProtocoloTriajeVersionDto> Proyectar(IApplicationDbContext db, IQueryable<ProtocoloTriajeVersion> q) =>
        q.Select(p => new ProtocoloTriajeVersionDto(
            p.Id, p.SucursalId, p.Sucursal != null ? p.Sucursal.Nombre : null, p.Codigo, p.Version, p.Nombre, p.Poblacion,
            p.FormDefinitionId, p.FormDefinition != null ? p.FormDefinition.Codigo : null, p.DefinicionJson, p.Estado,
            p.VigenteDesde, p.VigenteHasta, p.AprobadoPorUsuarioId,
            p.AprobadoPorUsuario != null ? (p.AprobadoPorUsuario.PlatformUser != null && p.AprobadoPorUsuario.PlatformUser.DisplayName != null
                ? p.AprobadoPorUsuario.PlatformUser.DisplayName : p.AprobadoPorUsuario.Email) : null,
            p.AprobadoEn, p.EvidenciaAprobacionUrl, p.Notas, p.EsSeed,
            db.Triajes.Any(t => t.ProtocoloVersionId == p.Id)));
}
