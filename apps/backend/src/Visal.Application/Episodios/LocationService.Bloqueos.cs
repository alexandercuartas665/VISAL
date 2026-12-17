using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Episodios;

/// <summary>
/// Bloqueos acumulables (Capa 9 doc 3 seccion 17.1, D25 y D37). Las pantallas siguen usando CambiarEstadoAsync: aqui se
/// lleva la cuenta de las causas y, si al liberar queda una del sistema, el recurso sigue bloqueado por ella.
/// </summary>
public sealed partial class LocationService
{
    /// <summary>Respaldo: lo normal es que la espera sobre la cama haga que el segundo reciba el bloqueo que ya existe.</summary>
    public const string MsgBloqueoRepetido = "Otro usuario acaba de registrar ese mismo bloqueo. Actualiza la pantalla.";

    public async Task<IReadOnlyList<LocationBloqueoDto>> ListarBloqueosAsync(Guid locationId, bool soloVigentes = true, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var filas = await db.LocationBloqueos.AsNoTracking()
            .Where(b => b.LocationId == locationId && (!soloVigentes || b.Hasta == null))
            .OrderByDescending(b => b.Desde).ToListAsync(ct);
        return filas.Select(ToDto).ToList();
    }

    public async Task<LocationBloqueoDto> AgregarBloqueoAsync(IApplicationDbContext db, AgregarBloqueoCmd cmd, string origenSistema, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentException.ThrowIfNullOrWhiteSpace(origenSistema);
        if (!LocationBloqueoRegla.EsDeSistema(cmd.Tipo))
            throw new InvalidOperationException("Ese bloqueo se registra cambiando el estado del recurso.");
        if (string.IsNullOrWhiteSpace(cmd.Motivo))
            throw new InvalidOperationException("Indica el motivo del bloqueo o del mantenimiento.");
        var tenantId = EpisodiosDb.Tenant(tenant);
        var l = await CargarOcupableAsync(db, cmd.LocationId, tenantId, ct);
        if (LocationTransicionValidator.TienePaciente(l.Estado)
            || await db.EpisodioUbicaciones.AnyAsync(u => u.LocationId == l.Id && u.Hasta == null, ct)
            || await EsperaTrasladoAsync(db, l.Id, ct))
            throw new InvalidOperationException("No se puede bloquear ni poner en mantenimiento un recurso con paciente o reserva.");

        var vigentes = await VigentesAsync(db, l.Id, ct);
        var igual = vigentes.FirstOrDefault(b => b.Tipo == cmd.Tipo && b.OrigenLocationId == cmd.OrigenLocationId);
        if (igual is not null) return ToDto(igual);

        // Una cama que estaba en limpieza sigue debiendo la limpieza cuando se levante el bloqueo.
        var limpieza = cmd.RequiereLimpieza || l.Estado == LocationEstado.Limpieza;
        var anterior = l.Estado;
        if (l.Estado is LocationEstado.Bloqueada or LocationEstado.Mantenimiento)
        {
            // Bloqueada antes de existir la tabla: su causa se registra para que no se pierda al sumar esta.
            if (vigentes.Count == 0) db.LocationBloqueos.Add(CausaActual(l, tenantId));
        }
        else
        {
            Aplicar(l, LocationEstado.Bloqueada, cmd.Motivo);
        }
        var fila = NuevoBloqueo(tenantId, l.Id, cmd.Tipo, cmd.Motivo, cmd.OrigenLocationId, cmd.EpisodioOrigenId, limpieza, cmd.VenceEn);
        db.LocationBloqueos.Add(fila);
        Auditar(db, "location.bloquear", l, anterior, origenSistema, fila.Tipo, cmd.Motivo, tenantId);
        await EpisodiosDb.GuardarAsync(db, ct, MsgBloqueoRepetido);
        return ToDto(fila);
    }

    public async Task<LocationDto> LevantarBloqueoAsync(IApplicationDbContext db, Guid bloqueoId, string motivo, string origenSistema, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(origenSistema);
        if (string.IsNullOrWhiteSpace(motivo))
            throw new InvalidOperationException("Indica el motivo para levantar el bloqueo.");
        var tenantId = EpisodiosDb.Tenant(tenant);
        var locationId = await db.LocationBloqueos.Where(b => b.Id == bloqueoId).Select(b => (Guid?)b.LocationId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El bloqueo no existe.");
        var l = await CargarOcupableAsync(db, locationId, tenantId, ct);
        var vigentes = await VigentesAsync(db, l.Id, ct);
        var fila = vigentes.FirstOrDefault(b => b.Id == bloqueoId);
        if (fila is null) return EpisodiosDb.ToDto(l); // ya estaba levantado
        if (!LocationBloqueoRegla.EsDeSistema(fila.Tipo))
            throw new InvalidOperationException("Ese bloqueo se levanta cambiando el estado del recurso.");

        var anterior = l.Estado;
        var (estado, motivoEstado) = Levantar(vigentes, [fila], false, motivo);
        // Con otra causa vigente la pantalla conserva el motivo que ya mostraba, salvo que fuera el de esta.
        if (estado != l.Estado || l.EstadoMotivo == fila.Motivo) Aplicar(l, estado, motivoEstado);
        Auditar(db, "location.levantar_bloqueo", l, anterior, origenSistema, fila.Tipo, motivo, tenantId);
        await EpisodiosDb.GuardarAsync(db, ct);
        return EpisodiosDb.ToDto(l);
    }

    private static async Task<Location> CargarOcupableAsync(IApplicationDbContext db, Guid locationId, Guid tenantId, CancellationToken ct)
    {
        await EpisodiosDb.BloquearLocationAsync(db, locationId, tenantId, ct);
        var l = await db.Locations.FirstOrDefaultAsync(x => x.Id == locationId, ct)
            ?? throw new InvalidOperationException("La ubicacion no existe.");
        if (!l.Activo) throw new InvalidOperationException("La ubicacion esta desactivada.");
        if (!LocationTransicionValidator.EsOcupable(l.Nivel))
            throw new InvalidOperationException("Solo se bloquean asi las camas, boxes y demas recursos ocupables.");
        return l;
    }

    private static Task<List<LocationBloqueo>> VigentesAsync(IApplicationDbContext db, Guid locationId, CancellationToken ct) =>
        db.LocationBloqueos.Where(b => b.LocationId == locationId && b.Hasta == null).ToListAsync(ct);

    /// <summary>
    /// Cierra <paramref name="cerrar"/> y devuelve como queda el recurso. La limpieza que exigia una causa levantada pasa
    /// a otra vigente para no perderla.
    /// </summary>
    private (LocationEstado Estado, string? Motivo) Levantar(List<LocationBloqueo> vigentes, IReadOnlyCollection<LocationBloqueo> cerrar,
        bool exigeLimpieza, string? motivo)
    {
        var limpieza = Cerrar(cerrar, motivo) || exigeLimpieza;
        var quedan = vigentes.Except(cerrar).ToList();
        // La hereda la causa mas reciente, que es la que muestra la pantalla.
        if (limpieza && quedan.MaxBy(b => b.Desde) is { } reciente) reciente.RequiereLimpieza = true;
        return LocationBloqueoRegla.AlLevantar(quedan, limpieza);
    }

    /// <summary>Cierra las causas y dice si alguna dejaba una limpieza pendiente.</summary>
    private bool Cerrar(IReadOnlyCollection<LocationBloqueo> cerrar, string? motivo)
    {
        foreach (var b in cerrar)
        {
            b.Hasta = clock.GetUtcNow();
            b.LevantadoPorUsuarioId = tenant.UserId;
            b.LevantadoMotivo = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        }
        return cerrar.Any(b => b.RequiereLimpieza);
    }

    /// <summary>
    /// Causas que acompanan un cambio de estado pedido por la pantalla o por el sistema. Devuelve el estado real: puede
    /// seguir bloqueado si queda otra causa.
    /// </summary>
    private async Task<(LocationEstado Estado, string? Motivo)> RegistrarBloqueosAsync(IApplicationDbContext db, Location l, LocationEstado anterior,
        CambiarEstadoLocationCmd cmd, Guid tenantId, CancellationToken ct)
    {
        if (cmd.NuevoEstado is LocationEstado.Bloqueada or LocationEstado.Mantenimiento)
        {
            var tipo = cmd.NuevoEstado == LocationEstado.Mantenimiento ? LocationBloqueoTipo.Mantenimiento : LocationBloqueoTipo.Manual;
            var abiertos = await VigentesAsync(db, l.Id, ct);
            // Pasar de bloqueado a mantenimiento (o al reves) reemplaza la causa del usuario, como siempre.
            // La limpieza que debia la causa reemplazada la hereda la nueva.
            var debeLimpieza = Cerrar(abiertos.Where(b => b.Tipo is LocationBloqueoTipo.Manual or LocationBloqueoTipo.Mantenimiento).ToList(), cmd.Motivo);
            db.LocationBloqueos.Add(NuevoBloqueo(tenantId, l.Id, tipo, cmd.Motivo!, null, null,
                debeLimpieza && LocationTransicionValidator.EsOcupable(l.Nivel), null));
            return (cmd.NuevoEstado, cmd.Motivo);
        }
        if (anterior is not (LocationEstado.Bloqueada or LocationEstado.Mantenimiento)) return (cmd.NuevoEstado, cmd.Motivo);

        var vigentes = await VigentesAsync(db, l.Id, ct);
        if (vigentes.Count == 0) return (cmd.NuevoEstado, cmd.Motivo);
        var aLimpieza = cmd.NuevoEstado == LocationEstado.Limpieza;   // solo lo pide el sistema
        var cerrar = vigentes.Where(b => LocationBloqueoRegla.EsDeSistema(b.Tipo) == aLimpieza).ToList();
        // Ni el usuario quita una causa del sistema ni el sistema quita la de un usuario.
        if (cerrar.Count == 0)
            throw new InvalidOperationException(LocationBloqueoRegla.MensajeSigueBloqueado(vigentes));
        var (estado, motivo) = Levantar(vigentes, cerrar, aLimpieza, cmd.Motivo);
        return (estado, motivo ?? cmd.Motivo);
    }

    private LocationBloqueo NuevoBloqueo(Guid tenantId, Guid locationId, LocationBloqueoTipo tipo, string motivo, Guid? origenLocationId,
        Guid? episodioOrigenId, bool requiereLimpieza, DateTimeOffset? venceEn) => new()
    {
        TenantId = tenantId,
        LocationId = locationId,
        Tipo = tipo,
        Motivo = motivo.Trim(),
        OrigenLocationId = origenLocationId,
        EpisodioOrigenId = episodioOrigenId,
        RequiereLimpieza = requiereLimpieza,
        Desde = clock.GetUtcNow(),
        BloqueadoPorUsuarioId = tenant.UserId,
        VenceEn = venceEn?.ToUniversalTime(),
    };

    private LocationBloqueo CausaActual(Location l, Guid tenantId)
    {
        var tipo = l.EstadoMotivo?.StartsWith(PrefijoCascada, StringComparison.Ordinal) == true ? LocationBloqueoTipo.Cascada
            : l.Estado == LocationEstado.Mantenimiento ? LocationBloqueoTipo.Mantenimiento : LocationBloqueoTipo.Manual;
        var fila = NuevoBloqueo(tenantId, l.Id, tipo, l.EstadoMotivo ?? "Bloqueo anterior", null, null, false, null);
        fila.Desde = l.EstadoDesde ?? fila.Desde;
        fila.BloqueadoPorUsuarioId = l.EstadoPorUsuarioId;
        return fila;
    }

    private void Auditar(IApplicationDbContext db, string accion, Location l, LocationEstado anterior, string origen, LocationBloqueoTipo tipo, string motivo, Guid tenantId) =>
        audit.Write(db, tenant.UserId ?? Guid.Empty, accion, nameof(Location), l.Id,
            new { Estado = anterior.ToString() }, new { Estado = l.Estado.ToString(), Origen = origen, Causa = tipo.ToString() }, tenantId, motivo.Trim(),
            Visal.Domain.Enums.AuditActorType.System);

    private static LocationBloqueoDto ToDto(LocationBloqueo b) =>
        new(b.Id, b.LocationId, b.Tipo, b.Motivo, b.OrigenLocationId, b.RequiereLimpieza, b.Desde, b.VenceEn, b.Hasta, b.LevantadoMotivo);
}
