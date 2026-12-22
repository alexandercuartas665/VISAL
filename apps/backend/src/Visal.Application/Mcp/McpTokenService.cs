using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Mcp;

/// <summary>IMP-146: token personal en la lista de "Conectar IA" (nunca incluye el valor).</summary>
public sealed record McpTokenDto(
    Guid Id,
    string Nombre,
    string Prefijo,
    DateTimeOffset CreadoEn,
    DateTimeOffset? ExpiraEn,
    DateTimeOffset? UltimoUsoEn,
    DateTimeOffset? RevocadoEn)
{
    public bool Activo(DateTimeOffset ahora) => RevocadoEn is null && (ExpiraEn is null || ExpiraEn > ahora);
}

/// <summary>IMP-146: token recien emitido. <see cref="Token"/> se muestra UNA sola vez.</summary>
public sealed record McpTokenEmitido(McpTokenDto Info, string Token);

/// <summary>IMP-146: emision, listado, revocacion y resolucion de tokens personales del servidor MCP.</summary>
public interface IMcpTokenService
{
    /// <summary>Tokens del usuario actual (tenant del contexto + usuario de plataforma), mas reciente primero.</summary>
    Task<IReadOnlyList<McpTokenDto>> ListarMiosAsync(Guid platformUserId, CancellationToken ct = default);

    /// <summary>Emite un token para el usuario actual. <paramref name="diasVigencia"/> null = sin vencimiento.</summary>
    Task<McpTokenEmitido> EmitirAsync(Guid platformUserId, string nombre, int? diasVigencia, CancellationToken ct = default);

    /// <summary>
    /// IMP-149: token emitido por OAuth (ChatGPT / Claude web). Vigencia fija de <see cref="McpOAuth.VigenciaDias"/> dias;
    /// revoca antes los tokens activos del usuario con el mismo nombre (cada autorizacion reemplaza a la anterior).
    /// </summary>
    Task<McpTokenEmitido> EmitirOAuthAsync(Guid platformUserId, string nombre, CancellationToken ct = default);

    /// <summary>Revoca un token propio. False si no existe o no es del usuario.</summary>
    Task<bool> RevocarAsync(Guid platformUserId, Guid tokenId, CancellationToken ct = default);

    /// <summary>
    /// Resuelve el token del header Authorization. Null si no existe, esta revocado o vencido, el usuario no esta
    /// activo, la entidad no esta operativa o el usuario ya no tiene el permiso conectar-ia. Es la UNICA lectura
    /// cross-tenant del servidor MCP (por hash).
    /// </summary>
    Task<McpActor?> ResolverAsync(string token, CancellationToken ct = default);
}

public sealed class McpTokenService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit) : IMcpTokenService
{
    public const string PermisoConectarIa = "conectar-ia";
    public const string PrefijoToken = "vmcp_";
    public const int MaxActivosPorUsuario = 10;
    private static readonly int[] VigenciasPermitidas = { 30, 90 };
    private const string Alfabeto = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";

    public async Task<IReadOnlyList<McpTokenDto>> ListarMiosAsync(Guid platformUserId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var tu = await UsuarioActualAsync(db, platformUserId, ct);
        if (tu is null) { return Array.Empty<McpTokenDto>(); }
        return await db.McpTokensPersonales.AsNoTracking()
            .Where(t => t.TenantUserId == tu.Id)
            .OrderByDescending(t => t.CreatedAt)
            .Select(t => new McpTokenDto(t.Id, t.Nombre, t.Prefijo, t.CreatedAt, t.ExpiraEn, t.UltimoUsoEn, t.RevocadoEn))
            .ToListAsync(ct);
    }

    public async Task<McpTokenEmitido> EmitirAsync(Guid platformUserId, string nombre, int? diasVigencia, CancellationToken ct = default)
    {
        var etiqueta = (nombre ?? "").Trim();
        if (etiqueta.Length is < 3 or > 80) { throw new InvalidOperationException("El nombre del token debe tener entre 3 y 80 caracteres."); }
        if (diasVigencia is int d && !VigenciasPermitidas.Contains(d)) { throw new InvalidOperationException("La vigencia debe ser 30 o 90 dias, o sin vencimiento."); }

        using var db = dbFactory.Create();
        var tu = await UsuarioActualAsync(db, platformUserId, ct)
            ?? throw new InvalidOperationException("No se encontro tu usuario en esta entidad.");
        var ahora = DateTimeOffset.UtcNow;
        var activos = await db.McpTokensPersonales.CountAsync(
            t => t.TenantUserId == tu.Id && t.RevocadoEn == null && (t.ExpiraEn == null || t.ExpiraEn > ahora), ct);
        if (activos >= MaxActivosPorUsuario)
        {
            throw new InvalidOperationException($"Ya tienes {MaxActivosPorUsuario} tokens activos. Revoca alguno antes de crear otro.");
        }

        var token = PrefijoToken + Aleatorio(40);
        var entity = new McpTokenPersonal
        {
            TenantId = tu.TenantId,
            TenantUserId = tu.Id,
            Nombre = etiqueta,
            TokenHash = Hash(token),
            Prefijo = token[..(PrefijoToken.Length + 8)],
            ExpiraEn = diasVigencia is int dias ? ahora.AddDays(dias) : null,
            CreatedBy = platformUserId
        };
        db.McpTokensPersonales.Add(entity);
        audit.Write(db, platformUserId, "mcp.token.emitir", nameof(McpTokenPersonal), entity.Id,
            previousValue: null, newValue: new { entity.Nombre, entity.Prefijo, entity.ExpiraEn }, tenantId: tu.TenantId);
        await db.SaveChangesAsync(ct);
        return new McpTokenEmitido(
            new McpTokenDto(entity.Id, entity.Nombre, entity.Prefijo, entity.CreatedAt, entity.ExpiraEn, null, null), token);
    }

    public async Task<McpTokenEmitido> EmitirOAuthAsync(Guid platformUserId, string nombre, CancellationToken ct = default)
    {
        using (var db = dbFactory.Create())
        {
            var tu = await UsuarioActualAsync(db, platformUserId, ct)
                ?? throw new InvalidOperationException("No se encontro tu usuario en esta entidad.");
            var ahora = DateTimeOffset.UtcNow;
            var previos = await db.McpTokensPersonales
                .Where(t => t.TenantUserId == tu.Id && t.Nombre == nombre && t.RevocadoEn == null && (t.ExpiraEn == null || t.ExpiraEn > ahora))
                .ToListAsync(ct);
            foreach (var t in previos)
            {
                t.RevocadoEn = ahora;
                t.RevocadoPor = platformUserId;
                audit.Write(db, platformUserId, "mcp.token.revocar", nameof(McpTokenPersonal), t.Id,
                    previousValue: null, newValue: new { t.Nombre, t.Prefijo, motivo = "reemplazado por nueva autorizacion OAuth" }, tenantId: t.TenantId);
            }
            if (previos.Count > 0) { await db.SaveChangesAsync(ct); }
        }
        return await EmitirAsync(platformUserId, nombre, McpOAuth.VigenciaDias, ct);
    }

    public async Task<bool> RevocarAsync(Guid platformUserId, Guid tokenId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var tu = await UsuarioActualAsync(db, platformUserId, ct);
        if (tu is null) { return false; }
        var t = await db.McpTokensPersonales.FirstOrDefaultAsync(x => x.Id == tokenId && x.TenantUserId == tu.Id, ct);
        if (t is null) { return false; }
        if (t.RevocadoEn is not null) { return true; }
        t.RevocadoEn = DateTimeOffset.UtcNow;
        t.RevocadoPor = platformUserId;
        audit.Write(db, platformUserId, "mcp.token.revocar", nameof(McpTokenPersonal), t.Id,
            previousValue: null, newValue: new { t.Nombre, t.Prefijo }, tenantId: t.TenantId);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<McpActor?> ResolverAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token) || !token.StartsWith(PrefijoToken, StringComparison.Ordinal) || token.Length > 100)
        {
            return null;
        }
        var hash = Hash(token.Trim());
        using var db = dbFactory.Create();
        var t = await db.McpTokensPersonales.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.TokenHash == hash, ct);
        var ahora = DateTimeOffset.UtcNow;
        if (t is null || t.RevocadoEn is not null || (t.ExpiraEn is not null && t.ExpiraEn <= ahora)) { return null; }

        var tu = await db.TenantUsers.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == t.TenantUserId && u.TenantId == t.TenantId, ct);
        if (tu is null || tu.Status != PlatformUserStatus.Active) { return null; }
        var pu = await db.PlatformUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == tu.PlatformUserId, ct);
        if (pu is null || pu.Status != PlatformUserStatus.Active) { return null; }
        var ten = await db.Tenants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == t.TenantId, ct);
        if (ten is null || ten.Status is TenantStatus.Suspended or TenantStatus.Blocked or TenantStatus.Closing or TenantStatus.Archived)
        {
            return null;
        }

        // Permisos: misma fuente que el login (ClaimsDeRol): permisos con Ver=true del rol + bypass de admin.
        string? rolNombre = null;
        var permisos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (tu.RolId is Guid rolId)
        {
            rolNombre = await db.Roles.IgnoreQueryFilters().Where(r => r.Id == rolId).Select(r => r.Nombre).FirstOrDefaultAsync(ct);
            foreach (var m in await db.RolPermisos.IgnoreQueryFilters().Where(p => p.RolId == rolId && p.Ver).Select(p => p.Modulo).ToListAsync(ct))
            {
                permisos.Add(m);
            }
        }
        var esAdmin = tu.TenantRole is TenantRole.Owner or TenantRole.Admin
            || string.Equals(rolNombre, "Administrador", StringComparison.OrdinalIgnoreCase);
        if (!esAdmin && !permisos.Contains(PermisoConectarIa)) { return null; }

        // Ultimo uso: como mucho una escritura cada 5 minutos por token.
        if (t.UltimoUsoEn is null || ahora - t.UltimoUsoEn > TimeSpan.FromMinutes(5))
        {
            t.UltimoUsoEn = ahora;
            await db.SaveChangesAsync(ct);
        }

        var nombre = string.IsNullOrWhiteSpace(pu.DisplayName) ? pu.Email : pu.DisplayName!;
        return new McpActor(t.Id, t.TenantId, tu.Id, tu.PlatformUserId, nombre, esAdmin, permisos, tu.SucursalId);
    }

    private async Task<TenantUser?> UsuarioActualAsync(IApplicationDbContext db, Guid platformUserId, CancellationToken ct)
    {
        if (tenant.TenantId is not Guid tid) { return null; }
        return await db.TenantUsers.AsNoTracking().FirstOrDefaultAsync(u => u.TenantId == tid && u.PlatformUserId == platformUserId, ct);
    }

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Aleatorio(int largo)
    {
        var chars = new char[largo];
        for (var i = 0; i < largo; i++) { chars[i] = Alfabeto[RandomNumberGenerator.GetInt32(Alfabeto.Length)]; }
        return new string(chars);
    }
}
