using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy.Menu;

/// <summary>
/// Arma el arbol del menu lateral del tenant haciendo merge del catalogo built-in
/// (<see cref="NavMenuCatalog"/>) con la configuracion guardada (JSON). Garantiza
/// que las opciones nuevas del codigo aparezcan solas en su grupo por defecto,
/// aunque el tenant tenga una config vieja. Sin config guardada -> arbol default
/// identico al menu hardcodeado previo.
/// </summary>
public sealed class NavMenuConfigService : INavMenuConfigService
{
    // Ola 4c estabilizacion (P0): contexto CORTO por operacion (using var db = _dbFactory.Create();)
    // en vez del IApplicationDbContext scoped. El menu se arma en CADA render de pagina (layout),
    // el punto de mayor solapamiento del circuito -> "second operation".
    private readonly IApplicationDbContextFactory _dbFactory;
    private readonly IUrgenciasFeature _urgencias;
    private readonly IHospitalizacionFeature? _hospitalizacion;
    private static readonly JsonSerializerOptions J = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public NavMenuConfigService(IApplicationDbContextFactory dbFactory, IUrgenciasFeature urgencias,
        IHospitalizacionFeature? hospitalizacion = null)
    {
        _dbFactory = dbFactory;
        _urgencias = urgencias;
        _hospitalizacion = hospitalizacion;
    }

    public Task<NavMenuTreeDto> GetEffectiveAsync(Guid? tenantId = null, CancellationToken ct = default) => BuildAsync(incluirOcultas: false, paraEditar: false, tenantId, ct);
    public Task<NavMenuTreeDto> GetForEditAsync(CancellationToken ct = default) => BuildAsync(incluirOcultas: true, paraEditar: true, null, ct);

    private async Task<NavMenuTreeDto> BuildAsync(bool incluirOcultas, bool paraEditar, Guid? tenantId, CancellationToken ct)
    {
        using var db = _dbFactory.Create();
        var row = tenantId is Guid tid
            ? await db.TenantNavMenuConfigs.AsNoTracking().IgnoreQueryFilters().FirstOrDefaultAsync(x => x.TenantId == tid, ct)
            : await db.TenantNavMenuConfigs.AsNoTracking().FirstOrDefaultAsync(ct);
        PersistedTree? saved = null;
        if (row is not null && !string.IsNullOrWhiteSpace(row.ConfigJson) && row.ConfigJson.Trim() != "{}")
        {
            try { saved = JsonSerializer.Deserialize<PersistedTree>(row.ConfigJson, J); } catch { saved = null; }
        }

        var esPersonalizado = saved is not null && saved.Groups is { Count: > 0 };
        var tree = esPersonalizado ? Merge(saved!) : BuildDefault();
        tree.EsPersonalizado = esPersonalizado;

        // IMP-106: con Urgencias apagado en este entorno sus items no salen ni en el menu efectivo ni en el editor del menu
        // lateral, tambien cuando el tenant tiene menu personalizado con esos items guardados (no basta ocultar el grupo).
        // Capa 9: Hospitalizacion tiene su propio interruptor; Ubicaciones y Aprobadores salen si cualquiera esta encendido.
        foreach (var g in tree.Groups) { g.Items = g.Items.Where(i => ModulosHospitalarios.Muestra(_urgencias, _hospitalizacion, i.Key)).ToList(); }

        if (!incluirOcultas)
        {
            foreach (var g in tree.Groups) { g.Items = g.Items.Where(i => !i.Hidden).ToList(); }
        }
        if (!paraEditar)
        {
            tree.Groups = tree.Groups.Where(g => g.Items.Count > 0).ToList();
        }
        return tree;
    }

    private static NavMenuTreeDto BuildDefault()
    {
        var tree = new NavMenuTreeDto();
        foreach (var groupName in NavMenuCatalog.DefaultGroups)
        {
            var items = NavMenuCatalog.Items.Where(i => i.Group == groupName).Select(d => ToDto(d)).ToList();
            if (items.Count == 0) { continue; }
            tree.Groups.Add(new NavMenuGroupDto { Id = Slug(groupName), Label = groupName, IconKey = DefaultGroupIcon(groupName), Items = items });
        }
        return tree;
    }

    private static NavMenuTreeDto Merge(PersistedTree saved)
    {
        var byKey = NavMenuCatalog.Items.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tree = new NavMenuTreeDto();

        foreach (var pg in (saved.Groups ?? new()).OrderBy(g => g.Order))
        {
            var group = new NavMenuGroupDto
            {
                Id = string.IsNullOrWhiteSpace(pg.Id) ? Slug(pg.Label ?? "grupo") : pg.Id!,
                Label = pg.Label?.Trim() ?? "",
                IconKey = string.IsNullOrWhiteSpace(pg.IconKey) ? "carpeta" : pg.IconKey!,
            };
            foreach (var pi in (pg.Items ?? new()).OrderBy(x => x.Order))
            {
                if (pi.External)
                {
                    if (string.IsNullOrWhiteSpace(pi.Href)) { continue; }
                    group.Items.Add(new NavMenuItemDto
                    {
                        Key = string.IsNullOrWhiteSpace(pi.Key) ? "link:" + Slug(pi.Label ?? "enlace") : pi.Key!,
                        Label = pi.Label?.Trim() ?? "Enlace",
                        Href = pi.Href!.Trim(),
                        IconKey = string.IsNullOrWhiteSpace(pi.IconKey) ? "enlace" : pi.IconKey!,
                        External = true,
                        Hidden = pi.Hidden,
                        Gate = NavGate.Permission,
                    });
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(pi.Key) || !byKey.TryGetValue(pi.Key!, out var def)) { continue; } // stale key
                    if (!placed.Add(def.Key)) { continue; } // dedup si aparece 2 veces
                    group.Items.Add(ToDto(def, pi.Label, pi.IconKey, pi.Hidden));
                }
            }
            tree.Groups.Add(group);
        }

        // Opciones del catalogo que NO estaban en la config guardada -> a su grupo
        // por defecto (creandolo si no existe). Asi los modulos nuevos aparecen solos.
        foreach (var def in NavMenuCatalog.Items)
        {
            if (placed.Contains(def.Key)) { continue; }
            var g = tree.Groups.FirstOrDefault(x => string.Equals(x.Label, def.Group, StringComparison.OrdinalIgnoreCase));
            if (g is null)
            {
                g = new NavMenuGroupDto { Id = Slug(def.Group), Label = def.Group, IconKey = DefaultGroupIcon(def.Group) };
                tree.Groups.Add(g);
            }
            // Se ubica justo despues del item del catalogo que lo precede en su grupo (p.ej.
            // "Documentos" debajo de "Admision"); si ese no esta en el menu guardado, al final.
            var idx = IndiceInsercion(g, def);
            if (idx >= 0) { g.Items.Insert(idx, ToDto(def)); } else { g.Items.Add(ToDto(def)); }
            placed.Add(def.Key);
        }
        return tree;
    }

    /// <summary>Posicion para un item nuevo del catalogo: despues del item mas cercano que lo
    /// precede en el catalogo (mismo grupo por defecto) y que ya este en el grupo. -1 = al final.</summary>
    private static int IndiceInsercion(NavMenuGroupDto g, NavMenuItemDef def)
    {
        var catalogo = NavMenuCatalog.Items;
        var pos = -1;
        for (var i = 0; i < catalogo.Count; i++) { if (catalogo[i].Key == def.Key) { pos = i; break; } }
        for (var i = pos - 1; i >= 0; i--)
        {
            if (!string.Equals(catalogo[i].Group, def.Group, StringComparison.OrdinalIgnoreCase)) { continue; }
            var prevKey = catalogo[i].Key;
            var j = g.Items.FindIndex(x => string.Equals(x.Key, prevKey, StringComparison.OrdinalIgnoreCase));
            if (j >= 0) { return j + 1; }
        }
        return -1;
    }

    public async Task SaveAsync(NavMenuTreeDto tree, CancellationToken ct = default)
    {
        var byKey = NavMenuCatalog.Items.ToDictionary(i => i.Key, StringComparer.OrdinalIgnoreCase);
        var persisted = new PersistedTree { Groups = new() };
        var gOrder = 0;
        foreach (var g in tree.Groups ?? new())
        {
            var pg = new PersistedGroup
            {
                Id = string.IsNullOrWhiteSpace(g.Id) ? Slug(g.Label) : g.Id,
                Label = g.Label?.Trim() ?? "",
                IconKey = string.IsNullOrWhiteSpace(g.IconKey) ? "carpeta" : g.IconKey,
                Order = gOrder++,
                Items = new(),
            };
            var iOrder = 0;
            foreach (var it in g.Items ?? new())
            {
                if (it.External)
                {
                    if (string.IsNullOrWhiteSpace(it.Href)) { continue; }
                    var key = !string.IsNullOrWhiteSpace(it.Key) && it.Key.StartsWith("link:", StringComparison.Ordinal)
                        ? it.Key
                        : "link:" + Guid.NewGuid().ToString("N")[..8];
                    pg.Items.Add(new PersistedItem
                    {
                        Key = key,
                        Label = it.Label?.Trim(),
                        IconKey = string.IsNullOrWhiteSpace(it.IconKey) ? "enlace" : it.IconKey,
                        Href = it.Href.Trim(),
                        External = true,
                        Hidden = it.Hidden,
                        Order = iOrder++,
                    });
                }
                else
                {
                    if (string.IsNullOrWhiteSpace(it.Key) || !byKey.TryGetValue(it.Key!, out var def)) { continue; }
                    // Guardamos override de etiqueta/icono solo si difieren del default,
                    // asi si el codigo renombra un modulo el cambio se propaga.
                    var labelOv = string.Equals(it.Label?.Trim(), def.Label, StringComparison.Ordinal) ? null : it.Label?.Trim();
                    var iconOv = string.Equals(it.IconKey, def.IconKey, StringComparison.Ordinal) ? null : it.IconKey;
                    pg.Items.Add(new PersistedItem
                    {
                        Key = def.Key,
                        Label = labelOv,
                        IconKey = iconOv,
                        External = false,
                        Hidden = it.Hidden,
                        Order = iOrder++,
                    });
                }
            }
            persisted.Groups.Add(pg);
        }

        var json = JsonSerializer.Serialize(persisted, J);
        using var db = _dbFactory.Create();
        var row = await db.TenantNavMenuConfigs.FirstOrDefaultAsync(ct);
        if (row is null)
        {
            row = new TenantNavMenuConfig { ConfigJson = json };
            db.TenantNavMenuConfigs.Add(row);
        }
        else
        {
            row.ConfigJson = json;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task ResetAsync(CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var row = await db.TenantNavMenuConfigs.FirstOrDefaultAsync(ct);
        if (row is not null)
        {
            db.TenantNavMenuConfigs.Remove(row);
            await db.SaveChangesAsync(ct);
        }
    }

    private static NavMenuItemDto ToDto(NavMenuItemDef def, string? labelOverride = null, string? iconOverride = null, bool hidden = false) => new()
    {
        Key = def.Key,
        Label = string.IsNullOrWhiteSpace(labelOverride) ? def.Label : labelOverride!,
        Href = def.Href,
        IconKey = string.IsNullOrWhiteSpace(iconOverride) ? def.IconKey : iconOverride!,
        Permission = def.Permission,
        ExactMatch = def.ExactMatch,
        Gate = def.Gate,
        External = false,
        Hidden = hidden,
    };

    private static string Slug(string? s)
    {
        var chars = (s ?? "").ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray();
        return new string(chars).Trim('-');
    }

    private static string DefaultGroupIcon(string group) => group switch
    {
        "Operacion Clinica" => "estetoscopio",
        "Operacion Hospitalaria" => "medidor",
        "Interoperabilidad" => "rda",
        "Facturacion" => "factura",
        "Infraestructura & IA" => "robot",
        "Configuracion del Sistema" => "engrane",
        "Configuracion de la Entidad" => "edificio",
        "Mi agencia" => "persona",
        _ => "carpeta",
    };

    // ===== Modelo persistido (JSON) =====
    private sealed class PersistedTree { public List<PersistedGroup>? Groups { get; set; } }

    private sealed class PersistedGroup
    {
        public string? Id { get; set; }
        public string? Label { get; set; }
        public string? IconKey { get; set; }
        public int Order { get; set; }
        public List<PersistedItem>? Items { get; set; }
    }

    private sealed class PersistedItem
    {
        public string? Key { get; set; }
        public string? Label { get; set; }
        public string? IconKey { get; set; }
        public string? Href { get; set; }
        public bool External { get; set; }
        public bool Hidden { get; set; }
        public int Order { get; set; }
    }
}
