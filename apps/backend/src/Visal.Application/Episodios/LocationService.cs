using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Episodios;

/// <summary>
/// Arbol fisico y estado operativo de los recursos (Fase 8.1). Contexto corto por operacion con la
/// factory; la sobrecarga de CambiarEstadoAsync con db trabaja en la transaccion del llamador (D16).
/// </summary>
public sealed partial class LocationService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock) : ILocationService
{
    /// <summary>Prefijo del motivo de los recursos bloqueados en cascada (se liberan juntos con el padre).</summary>
    internal const string PrefijoCascada = "Bloqueo en cascada desde ";

    public async Task<IReadOnlyList<LocationArbolDto>> GetArbolAsync(Guid? sucursalId, bool incluirInactivos = false, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var todos = await db.Locations.AsNoTracking()
            .Where(l => incluirInactivos || l.Activo)
            .OrderBy(l => l.Orden).ThenBy(l => l.Nombre)
            .ToListAsync(ct);
        var hijos = todos.Where(l => l.ParentId is not null).ToLookup(l => l.ParentId!.Value);
        var raices = todos.Where(l => l.ParentId is null && (sucursalId is null || l.SucursalId == sucursalId));
        return raices.Select(r => Construir(r, hijos)).ToList();
    }

    private static LocationArbolDto Construir(Location nodo, ILookup<Guid, Location> hijos)
    {
        var sub = hijos[nodo.Id].Select(h => Construir(h, hijos)).ToList();
        var esOcupable = LocationTransicionValidator.EsOcupable(nodo.Nivel) && nodo.Activo;
        var total = sub.Sum(s => s.OcupablesTotal) + (esOcupable ? 1 : 0);
        var disp = sub.Sum(s => s.OcupablesDisponibles) + (esOcupable && nodo.Estado == LocationEstado.Disponible ? 1 : 0);
        return new LocationArbolDto(EpisodiosDb.ToDto(nodo), sub, total, disp);
    }

    public async Task<IReadOnlyList<LocationDto>> ListarAsync(LocationNivel? nivel, Guid? parentId, LocationServicio? servicio, bool soloActivos = true, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.Locations.AsNoTracking().AsQueryable();
        if (nivel is not null) q = q.Where(l => l.Nivel == nivel);
        if (parentId is not null) q = q.Where(l => l.ParentId == parentId);
        if (servicio is not null) q = q.Where(l => l.Servicio == servicio);
        if (soloActivos) q = q.Where(l => l.Activo);
        var lista = await q.OrderBy(l => l.Orden).ThenBy(l => l.Nombre).ToListAsync(ct);
        return lista.Select(EpisodiosDb.ToDto).ToList();
    }

    public async Task<IReadOnlyList<LocationDto>> ListarOcupablesDisponiblesAsync(Guid unidadLocationId, LocationAislamiento? aislamientoRequerido, string? sexoPaciente, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var hijos = await db.Locations.AsNoTracking().Where(l => l.ParentId == unidadLocationId && l.Activo).ToListAsync(ct);
        var habIds = hijos.Where(h => h.Nivel == LocationNivel.Habitacion).Select(h => h.Id).ToList();
        var nietos = habIds.Count == 0
            ? new List<Location>()
            : await db.Locations.AsNoTracking().Where(l => l.ParentId != null && habIds.Contains(l.ParentId.Value) && l.Activo).ToListAsync(ct);
        var habitaciones = hijos.Where(h => h.Nivel == LocationNivel.Habitacion).ToDictionary(h => h.Id);

        return hijos.Concat(nietos)
            .Where(l => LocationTransicionValidator.EsOcupable(l.Nivel) && l.Estado == LocationEstado.Disponible)
            .Where(l => aislamientoRequerido is null || l.AislamientoTipo == aislamientoRequerido)
            .Where(l => SexoNormalizer.CumpleCohorte(l.SexoCohorte, sexoPaciente)
                && (l.ParentId is null || !habitaciones.TryGetValue(l.ParentId.Value, out var hab)
                    || SexoNormalizer.CumpleCohorte(hab.SexoCohorte, sexoPaciente)))
            .OrderBy(l => l.Orden).ThenBy(l => l.Codigo ?? l.Nombre)
            .Select(EpisodiosDb.ToDto)
            .ToList();
    }

    public async Task<LocationDto> GuardarAsync(GuardarLocationCmd cmd, CancellationToken ct = default) =>
        (await GuardarVariosAsync(cmd, ct))[0];

    public async Task<IReadOnlyList<LocationDto>> GuardarVariosAsync(GuardarLocationCmd cmd, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (string.IsNullOrWhiteSpace(cmd.Nombre))
            throw new InvalidOperationException("El nombre de la ubicacion es obligatorio.");
        if (cmd.Cantidad < 1 || cmd.Cantidad > 200)
            throw new InvalidOperationException("La cantidad debe estar entre 1 y 200.");
        if (cmd.Cantidad > 1 && (cmd.Id is not null || !LocationTransicionValidator.EsOcupable(cmd.Nivel)))
            throw new InvalidOperationException("Crear varios a la vez solo aplica al crear camas, boxes, quirofanos, consultorios o salones.");
        ValidarJson(cmd.AtributosJson);

        var tenantId = EpisodiosDb.Tenant(tenant);
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        Location? padre = null;
        if (cmd.ParentId is not null)
        {
            padre = await db.Locations.FirstOrDefaultAsync(l => l.Id == cmd.ParentId, ct)
                ?? throw new InvalidOperationException("La ubicacion padre no existe.");
            if (!padre.Activo)
                throw new InvalidOperationException("La ubicacion padre esta desactivada.");
        }
        var errJerarquia = LocationTransicionValidator.ValidarJerarquia(padre?.Nivel, cmd.Nivel);
        if (errJerarquia is not null) throw new InvalidOperationException(errJerarquia);

        if (cmd.Nivel == LocationNivel.Sede)
        {
            if (cmd.SucursalId is null)
                throw new InvalidOperationException("Una sede debe estar ligada a una sucursal.");
            if (!await db.Sucursales.AnyAsync(s => s.Id == cmd.SucursalId, ct))
                throw new InvalidOperationException("La sucursal no existe.");
            if (await db.Locations.AnyAsync(l => l.SucursalId == cmd.SucursalId && l.Id != cmd.Id, ct))
                throw new InvalidOperationException("La sucursal ya tiene su sede en el arbol de ubicaciones.");
        }
        else if (cmd.SucursalId is not null)
        {
            throw new InvalidOperationException("Solo el nivel Sede se liga a una sucursal.");
        }
        if (cmd.Servicio is not null && cmd.Nivel != LocationNivel.Unidad)
            throw new InvalidOperationException("El servicio solo se indica en el nivel Unidad.");

        var resultado = new List<Location>();
        if (cmd.Id is null)
        {
            for (var i = 1; i <= cmd.Cantidad; i++)
            {
                var codigo = string.IsNullOrWhiteSpace(cmd.Codigo) ? null
                    : cmd.Cantidad == 1 ? cmd.Codigo.Trim() : $"{cmd.Codigo.Trim()}-{i:00}";
                var nombre = cmd.Cantidad == 1 ? cmd.Nombre.Trim() : $"{cmd.Nombre.Trim()} {i}";
                await ValidarCodigoUnicoAsync(db, codigo, null, ct);
                var l = new Location
                {
                    TenantId = tenantId,
                    ParentId = cmd.ParentId,
                    Nivel = cmd.Nivel,
                    Nombre = nombre,
                    Codigo = codigo,
                    SucursalId = cmd.SucursalId,
                    Servicio = cmd.Servicio,
                    AislamientoTipo = cmd.AislamientoTipo,
                    SexoCohorte = cmd.SexoCohorte,
                    Capacidad = cmd.Capacidad,
                    EsContingencia = cmd.EsContingencia,
                    Orden = cmd.Orden + i - 1,
                    AtributosJson = cmd.AtributosJson,
                    Estado = LocationEstado.Disponible,
                    EstadoDesde = clock.GetUtcNow(),
                };
                db.Locations.Add(l);
                resultado.Add(l);
            }
        }
        else
        {
            var l = await db.Locations.FirstOrDefaultAsync(x => x.Id == cmd.Id, ct)
                ?? throw new InvalidOperationException("La ubicacion no existe.");
            if (l.Nivel != cmd.Nivel)
                throw new InvalidOperationException("No se puede cambiar el nivel de una ubicacion existente.");
            if (l.ParentId != cmd.ParentId)
            {
                // D18: mover una cama de habitacion solo sin paciente ni reserva y dentro de la misma sede.
                if (l.Estado is not (LocationEstado.Disponible or LocationEstado.Bloqueada or LocationEstado.Mantenimiento))
                    throw new InvalidOperationException("Solo se puede cambiar de padre un recurso libre, bloqueado o en mantenimiento.");
                var sedeActual = await SedeDeAsync(db, l, ct);
                var sedeNueva = padre is null ? null : await SedeDeAsync(db, padre, ct);
                if (sedeActual?.Id != sedeNueva?.Id)
                    throw new InvalidOperationException("El nuevo padre debe pertenecer a la misma sede.");
                audit.Auditar(db, tenant, "location.cambiar_padre", nameof(Location), l.Id,
                    new { l.ParentId }, new { cmd.ParentId }, tenantId);
            }
            var codigo = string.IsNullOrWhiteSpace(cmd.Codigo) ? null : cmd.Codigo.Trim();
            await ValidarCodigoUnicoAsync(db, codigo, l.Id, ct);
            l.ParentId = cmd.ParentId;
            l.Nombre = cmd.Nombre.Trim();
            l.Codigo = codigo;
            l.SucursalId = cmd.SucursalId;
            l.Servicio = cmd.Servicio;
            l.AislamientoTipo = cmd.AislamientoTipo;
            l.SexoCohorte = cmd.SexoCohorte;
            l.Capacidad = cmd.Capacidad;
            l.EsContingencia = cmd.EsContingencia;
            l.Orden = cmd.Orden;
            l.AtributosJson = cmd.AtributosJson;
            resultado.Add(l);
        }

        await EpisodiosDb.GuardarAsync(db, ct, "Ya existe una ubicacion con ese codigo o esa sede.");
        await tx.CommitAsync(ct);
        return resultado.Select(EpisodiosDb.ToDto).ToList();
    }

    private static async Task ValidarCodigoUnicoAsync(IApplicationDbContext db, string? codigo, Guid? excluirId, CancellationToken ct)
    {
        if (codigo is null) return;
        if (await db.Locations.AnyAsync(l => l.Codigo == codigo && l.Id != excluirId, ct)
            || db.Locations.Local.Any(l => l.Codigo == codigo && l.Id != excluirId))
            throw new InvalidOperationException($"Ya existe una ubicacion con el codigo {codigo}.");
    }

    private static async Task<Location?> SedeDeAsync(IApplicationDbContext db, Location l, CancellationToken ct)
    {
        var actual = l;
        for (var i = 0; i < 8 && actual is not null; i++)
        {
            if (actual.Nivel == LocationNivel.Sede) return actual;
            if (actual.ParentId is null) return null;
            actual = await db.Locations.FirstOrDefaultAsync(x => x.Id == actual.ParentId, ct);
        }
        return null;
    }

    private static void ValidarJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return;
        try { System.Text.Json.JsonDocument.Parse(json).Dispose(); }
        catch (System.Text.Json.JsonException) { throw new InvalidOperationException("Los atributos fisicos no son un JSON valido."); }
    }

    public async Task DesactivarAsync(Guid locationId, string motivo, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(motivo))
            throw new InvalidOperationException("Indica el motivo para desactivar la ubicacion.");
        var tenantId = EpisodiosDb.Tenant(tenant);
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var l = await db.Locations.FirstOrDefaultAsync(x => x.Id == locationId, ct)
            ?? throw new InvalidOperationException("La ubicacion no existe.");
        if (!l.Activo) return;
        if (await db.EpisodioUbicaciones.AnyAsync(u => u.LocationId == locationId && u.Hasta == null, ct))
            throw new InvalidOperationException("La ubicacion tiene un paciente o una reserva; liberala antes de desactivarla.");
        if (await EsperaTrasladoAsync(db, locationId, ct)) throw new InvalidOperationException(MsgEsperaTraslado);
        if (await db.Locations.AnyAsync(h => h.ParentId == locationId && h.Activo, ct))
            throw new InvalidOperationException("La ubicacion tiene hijos activos; desactivalos primero.");
        l.Activo = false;
        audit.Auditar(db, tenant, "location.desactivar", nameof(Location), l.Id,
            new { Activo = true }, new { Activo = false }, tenantId, motivo.Trim());
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<LocationDto> CambiarEstadoAsync(CambiarEstadoLocationCmd cmd, LocationOperacionContexto ctx, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var r = await CambiarEstadoAsync(db, cmd, ctx, ct);
        await tx.CommitAsync(ct);
        return r;
    }

    public async Task<LocationDto> CambiarEstadoAsync(IApplicationDbContext db, CambiarEstadoLocationCmd cmd, LocationOperacionContexto ctx, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(ctx);
        var tenantId = EpisodiosDb.Tenant(tenant);
        await EpisodiosDb.BloquearLocationAsync(db, cmd.LocationId, tenantId, ct);
        var l = await db.Locations.FirstOrDefaultAsync(x => x.Id == cmd.LocationId, ct)
            ?? throw new InvalidOperationException("La ubicacion no existe.");
        if (!l.Activo)
            throw new InvalidOperationException("La ubicacion esta desactivada.");

        var esSistema = !string.IsNullOrWhiteSpace(ctx.OrigenSistema);
        var puedeBloquear = esSistema || ctx.PuedeBloquear;
        var err = LocationTransicionValidator.Validar(l.Nivel, l.Estado, cmd.NuevoEstado, puedeBloquear, ctx.PuedeSaltarLimpieza, esSistema);
        if (err is not null) throw new InvalidOperationException(err);
        if (cmd.NuevoEstado is LocationEstado.Bloqueada or LocationEstado.Mantenimiento && string.IsNullOrWhiteSpace(cmd.Motivo))
            throw new InvalidOperationException("Indica el motivo del bloqueo o del mantenimiento.");
        if (l.Estado == LocationEstado.Ocupada && cmd.NuevoEstado == LocationEstado.Disponible && string.IsNullOrWhiteSpace(cmd.Motivo))
            throw new InvalidOperationException("Indica el motivo para liberar el recurso sin pasar por limpieza.");

        // Con un paciente o una reserva abierta el estado solo cambia entre los que conservan al paciente;
        // sacarlo es liberar o mover el episodio (IEpisodioUbicacionService).
        if (cmd.NuevoEstado is not (LocationEstado.Ocupada or LocationEstado.Aislamiento or LocationEstado.Reservada)
            && await db.EpisodioUbicaciones.AnyAsync(u => u.LocationId == l.Id && u.Hasta == null, ct))
            throw new InvalidOperationException("El recurso tiene un paciente o una reserva; libera o mueve el episodio primero.");

        // IMP-135: la cama destino de un traslado por recibir no tiene ubicacion abierta; solo la suelta la capa que la aparto.
        if (!esSistema && l.Estado == LocationEstado.Reservada && await EsperaTrasladoAsync(db, l.Id, ct))
            throw new InvalidOperationException(MsgEsperaTraslado);

        // Levantar el aislamiento (Capa 9 D25) conserva al paciente en la cama; sin paciente quedaria "Ocupada" vacia.
        if (l.Estado == LocationEstado.Aislamiento && cmd.NuevoEstado == LocationEstado.Ocupada
            && !await db.EpisodioUbicaciones.AnyAsync(u => u.LocationId == l.Id && u.Hasta == null && !u.EsReserva, ct))
            throw new InvalidOperationException("El recurso no tiene un paciente; para liberarlo pasa primero por limpieza.");
        if (cmd.HoraReal is not null && !LocationTransicionValidator.EsOcupable(l.Nivel))
            throw new InvalidOperationException("La hora real solo aplica a camas, boxes y demas recursos ocupables.");
        var errHora = HoraRealRegla.Validar(cmd.HoraReal, clock.GetUtcNow(), l.EstadoDesde, cmd.Motivo);
        if (errHora is not null) throw new InvalidOperationException(errHora);

        var anterior = l.Estado;
        // Capa 9 (D37): si queda otra causa de bloqueo, el recurso sigue bloqueado por ella.
        var (resultante, motivoResultante) = await RegistrarBloqueosAsync(db, l, anterior, cmd, tenantId, ct);
        Aplicar(l, resultante, motivoResultante, cmd.HoraReal?.ToUniversalTime());

        if (!LocationTransicionValidator.EsOcupable(l.Nivel))
            await CascadaAsync(db, l, anterior, cmd.NuevoEstado, tenantId, ct);

        var accion = cmd.NuevoEstado switch
        {
            LocationEstado.Bloqueada => "location.bloquear",
            LocationEstado.Mantenimiento => "location.mantenimiento",
            LocationEstado.Disponible when anterior is LocationEstado.Bloqueada or LocationEstado.Mantenimiento => "location.liberar",
            LocationEstado.Disponible when anterior == LocationEstado.Ocupada => "ubicacion.saltar_limpieza",
            LocationEstado.Limpieza when anterior == LocationEstado.Bloqueada => "location.liberar",
            LocationEstado.Ocupada when anterior == LocationEstado.Aislamiento => "location.levantar_aislamiento",
            _ when cmd.HoraReal is not null => "location.hora_real",
            _ => null,
        };
        if (accion is not null)
            audit.Write(db, tenant.UserId ?? Guid.Empty, accion, nameof(Location), l.Id,
                new { Estado = anterior.ToString() },
                cmd.HoraReal is { } real
                    ? new { Estado = resultante.ToString(), Origen = ctx.OrigenSistema, HoraReal = real.ToUniversalTime(), RegistradoEn = clock.GetUtcNow() }
                    : (object)new { Estado = resultante.ToString(), Origen = ctx.OrigenSistema },
                tenantId, cmd.Motivo,
                esSistema || tenant.UserId is null || tenant.UserId == Guid.Empty
                    ? Visal.Domain.Enums.AuditActorType.System : Visal.Domain.Enums.AuditActorType.Human);

        await EpisodiosDb.GuardarAsync(db, ct);
        return EpisodiosDb.ToDto(l);
    }

    public const string MsgEsperaTraslado = "La cama espera a un paciente en traslado; recibelo o cancela el traslado primero.";

    private static Task<bool> EsperaTrasladoAsync(IApplicationDbContext db, Guid locationId, CancellationToken ct) =>
        db.TrasladosPendientes.AnyAsync(t => t.LocationDestinoId == locationId
            && (t.Estado == TrasladoPendienteEstado.EnCola || t.Estado == TrasladoPendienteEstado.EnTraslado), ct);

    private void Aplicar(Location l, LocationEstado nuevo, string? motivo, DateTimeOffset? cuando = null)
    {
        l.Estado = nuevo;
        l.EstadoDesde = cuando ?? clock.GetUtcNow();
        l.EstadoMotivo = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        l.EstadoPorUsuarioId = tenant.UserId;
    }

    /// <summary>
    /// Bloquear o poner en mantenimiento un nodo no ocupable arrastra a sus recursos libres (Disponible o
    /// Limpieza; nunca ocupados ni reservados). Al liberarlo vuelven a Disponible solo los que se bloquearon
    /// en cascada desde ese nodo (se reconocen por el motivo).
    /// </summary>
    private async Task CascadaAsync(IApplicationDbContext db, Location nodo, LocationEstado anterior, LocationEstado nuevo, Guid tenantId, CancellationToken ct)
    {
        var descendientes = await DescendientesAsync(db, nodo.Id, ct);
        var marca = PrefijoCascada + (nodo.Codigo ?? nodo.Nombre);
        var ids = descendientes.Select(d => d.Id).ToList();
        var vigentes = (await db.LocationBloqueos.Where(b => ids.Contains(b.LocationId) && b.Hasta == null).ToListAsync(ct)).ToLookup(b => b.LocationId);
        if (nuevo is LocationEstado.Bloqueada or LocationEstado.Mantenimiento)
        {
            foreach (var d in descendientes.Where(d => d.Activo && d.Estado is LocationEstado.Disponible or LocationEstado.Limpieza))
            {
                Aplicar(d, nuevo, marca);
                db.LocationBloqueos.Add(NuevoBloqueo(tenantId, d.Id, LocationBloqueoTipo.Cascada, marca, nodo.Id, null, false, null));
            }
            // Un recurso ya bloqueado por el sistema suma esta causa: no puede quedar libre con su unidad bloqueada.
            foreach (var d in descendientes.Where(d => vigentes[d.Id].Any(b => LocationBloqueoRegla.EsDeSistema(b.Tipo))
                && !vigentes[d.Id].Any(b => b.Tipo == LocationBloqueoTipo.Cascada && b.OrigenLocationId == nodo.Id)))
                db.LocationBloqueos.Add(NuevoBloqueo(tenantId, d.Id, LocationBloqueoTipo.Cascada, marca, nodo.Id, null, false, null));
        }
        else if (nuevo == LocationEstado.Disponible && anterior is LocationEstado.Bloqueada or LocationEstado.Mantenimiento)
        {
            foreach (var d in descendientes.Where(d => d.Estado is LocationEstado.Bloqueada or LocationEstado.Mantenimiento))
            {
                var abiertos = vigentes[d.Id].ToList();
                var (estado, motivo) = Levantar(abiertos, abiertos.Where(b => b.Tipo == LocationBloqueoTipo.Cascada
                    && (b.OrigenLocationId == nodo.Id || b.Motivo == marca)).ToList(), false, "Se libero " + (nodo.Codigo ?? nodo.Nombre));
                if (d.EstadoMotivo == marca) Aplicar(d, estado, motivo);
            }
        }
    }

    private static async Task<List<Location>> DescendientesAsync(IApplicationDbContext db, Guid raizId, CancellationToken ct)
    {
        var resultado = new List<Location>();
        var frontera = new List<Guid> { raizId };
        for (var nivel = 0; nivel < 6 && frontera.Count > 0; nivel++)
        {
            var ids = frontera;
            var hijos = await db.Locations.Where(l => l.ParentId != null && ids.Contains(l.ParentId.Value)).ToListAsync(ct);
            resultado.AddRange(hijos);
            frontera = hijos.Select(h => h.Id).ToList();
        }
        return resultado;
    }

    public async Task<Guid> AsegurarSedeAsync(Guid sucursalId, CancellationToken ct = default)
    {
        var tenantId = EpisodiosDb.Tenant(tenant);
        using var db = dbFactory.Create();
        var existente = await db.Locations.Where(l => l.SucursalId == sucursalId).Select(l => (Guid?)l.Id).FirstOrDefaultAsync(ct);
        if (existente is not null) return existente.Value;

        var suc = await db.Sucursales.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sucursalId, ct)
            ?? throw new InvalidOperationException("La sucursal no existe.");
        var codigo = EpisodioNumeroService.NormalizarSede(suc.Codigo);
        if (await db.Locations.AnyAsync(l => l.Codigo == codigo, ct)) codigo = null;
        var sede = new Location
        {
            TenantId = tenantId,
            Nivel = LocationNivel.Sede,
            Nombre = suc.Nombre,
            Codigo = codigo,
            SucursalId = sucursalId,
            Estado = LocationEstado.Disponible,
            EstadoDesde = clock.GetUtcNow(),
        };
        db.Locations.Add(sede);
        try
        {
            await db.SaveChangesAsync(ct);
            return sede.Id;
        }
        catch (DbUpdateException ex) when (EpisodiosDb.EsViolacionUnica(ex))
        {
            // Otra operacion la creo a la vez: devolver la existente.
            using var db2 = dbFactory.Create();
            return await db2.Locations.Where(l => l.SucursalId == sucursalId).Select(l => l.Id).FirstAsync(ct);
        }
    }
}
