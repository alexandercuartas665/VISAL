using System.Text.Json;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Cerebros;

// ---------------------------------------------------------------------- reglas puras de la siembra (sin BD)

/// <summary>Nota activa del cerebro sembrado, tal como esta en la agencia.</summary>
public sealed record CerebroSyncNotaExistente(Guid Id, string TituloClave, string Titulo, string Cuerpo);

/// <summary>Nota de la plantilla de plataforma (lo publicado).</summary>
public sealed record CerebroSyncNotaPlantilla(string Titulo, string Cuerpo);

/// <summary>Nota a crear en el cerebro sembrado (titulo ya limpio y su llave).</summary>
public sealed record CerebroSyncCrear(string Clave, string Titulo, string Cuerpo);

/// <summary>Nota existente a actualizar (titulo y/o cuerpo cambiaron).</summary>
public sealed record CerebroSyncActualizar(Guid NotaId, string Titulo, string Cuerpo);

/// <summary>Plan de sincronizacion de las notas de un cerebro sembrado contra la plantilla.</summary>
public sealed record CerebroSyncPlan(
    IReadOnlyList<CerebroSyncCrear> Crear, IReadOnlyList<CerebroSyncActualizar> Actualizar, IReadOnlyList<Guid> Archivar,
    int SinCambios, int Invalidas);

/// <summary>Agencia candidata a recibir la siembra (lo que importa para elegir destinos).</summary>
public sealed record CerebroSiembraAgencia(Guid Id, string Nombre, TenantStatus Estado);

/// <summary>Suscripcion de una agencia (para resolver los destinos "por plan").</summary>
public sealed record CerebroSiembraSuscripcion(Guid TenantId, Guid PlanId, SubscriptionStatus Estado, DateTimeOffset Inicio);

/// <summary>Agencia destino que no se siembra, con el motivo para la tabla de resultados.</summary>
public sealed record CerebroSiembraOmitida(CerebroSiembraAgencia Agencia, string Motivo);

/// <summary>Destinos de una publicacion: a quienes se siembra y a quienes (apuntados) no, con su motivo.</summary>
public sealed record CerebroSiembraDestinos(IReadOnlyList<CerebroSiembraAgencia> Sembrar, IReadOnlyList<CerebroSiembraOmitida> Omitidas);

/// <summary>
/// Reglas PURAS de los cerebros plantilla de plataforma (portado de ECOREX BrainService.ApplyTemplateAsync y
/// BrainTemplateService.PreparePublishAsync): emparejar notas por <see cref="CerebroNota.TituloClave"/> y elegir
/// las agencias destino. Sin BD, para probarlas con pruebas unitarias.
/// </summary>
public static class CerebroPlantillaReglas
{
    /// <summary>Estados de agencia que reciben siembra (las suspendidas, bloqueadas, cerrandose o archivadas no).</summary>
    public static readonly IReadOnlySet<TenantStatus> EstadosSembrables = new HashSet<TenantStatus>
    {
        TenantStatus.Trial, TenantStatus.Active, TenantStatus.PendingPayment, TenantStatus.PastDue
    };

    /// <summary>
    /// Empareja las notas de la plantilla con las activas del cerebro sembrado por titulo normalizado: crea las que
    /// faltan, actualiza las que cambiaron (titulo o cuerpo) y archiva las que ya no estan en la plantilla. Titulos
    /// invalidos o repetidos en la plantilla se ignoran (cuentan en <see cref="CerebroSyncPlan.Invalidas"/>).
    /// </summary>
    public static CerebroSyncPlan Planificar(IEnumerable<CerebroSyncNotaExistente> existentes, IEnumerable<CerebroSyncNotaPlantilla> plantilla)
    {
        var porClave = existentes.GroupBy(n => n.TituloClave, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var queridas = new HashSet<string>(StringComparer.Ordinal);
        var crear = new List<CerebroSyncCrear>();
        var actualizar = new List<CerebroSyncActualizar>();
        int sinCambios = 0, invalidas = 0;
        foreach (var tn in plantilla)
        {
            var (titulo, error) = CerebroEnlaces.LimpiarTitulo(tn.Titulo);
            if (error is not null || titulo is null) { invalidas++; continue; }
            var clave = CerebroEnlaces.NormalizarTitulo(titulo);
            if (!queridas.Add(clave)) { invalidas++; continue; }
            var cuerpo = (tn.Cuerpo ?? string.Empty).Replace("\r\n", "\n");
            if (porClave.TryGetValue(clave, out var actual))
            {
                if (actual.Titulo == titulo && actual.Cuerpo == cuerpo) { sinCambios++; continue; }
                actualizar.Add(new CerebroSyncActualizar(actual.Id, titulo, cuerpo));
            }
            else
            {
                crear.Add(new CerebroSyncCrear(clave, titulo, cuerpo));
            }
        }
        // Las existentes que ya no estan en la plantilla se archivan (una por llave: la que se emparejaria).
        var archivar = porClave.Values.Where(n => !queridas.Contains(n.TituloClave)).Select(n => n.Id).ToList();
        return new CerebroSyncPlan(crear, actualizar, archivar, sinCambios, invalidas);
    }

    /// <summary>
    /// Agencias destino de una publicacion. <paramref name="modo"/> todas = las sembrables; planes = las sembrables
    /// cuyo plan VIGENTE (la suscripcion no cancelada mas reciente, la misma regla de AiUsageService) esta en
    /// <paramref name="ids"/>; agencias = las elegidas. En planes y agencias, una agencia apuntada pero no sembrable
    /// (suspendida, bloqueada...) sale en <see cref="CerebroSiembraDestinos.Omitidas"/> con su motivo.
    /// </summary>
    public static CerebroSiembraDestinos ResolverDestinos(string modo, IReadOnlyCollection<Guid> ids,
        IEnumerable<CerebroSiembraAgencia> agencias, IEnumerable<CerebroSiembraSuscripcion> suscripciones)
    {
        var idSet = ids.ToHashSet();
        IEnumerable<CerebroSiembraAgencia> apuntadas;
        switch (modo)
        {
            case CerebroPlantillaDestinos.Agencias:
                apuntadas = agencias.Where(a => idSet.Contains(a.Id));
                break;
            case CerebroPlantillaDestinos.Planes:
                var planVigente = suscripciones
                    .Where(s => s.Estado != SubscriptionStatus.Cancelled)
                    .GroupBy(s => s.TenantId)
                    .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.Inicio).First().PlanId);
                apuntadas = agencias.Where(a => planVigente.TryGetValue(a.Id, out var plan) && idSet.Contains(plan));
                break;
            default:
                // Todas: las no sembrables simplemente no se apuntan (no se listan como omitidas).
                return new CerebroSiembraDestinos(
                    agencias.Where(a => EstadosSembrables.Contains(a.Estado)).OrderBy(a => a.Nombre, StringComparer.OrdinalIgnoreCase).ToList(),
                    Array.Empty<CerebroSiembraOmitida>());
        }
        var lista = apuntadas.OrderBy(a => a.Nombre, StringComparer.OrdinalIgnoreCase).ToList();
        return new CerebroSiembraDestinos(
            lista.Where(a => EstadosSembrables.Contains(a.Estado)).ToList(),
            lista.Where(a => !EstadosSembrables.Contains(a.Estado))
                .Select(a => new CerebroSiembraOmitida(a, $"La agencia esta en estado {EstadoTexto(a.Estado)}; no recibe siembra."))
                .ToList());
    }

    /// <summary>Tema de la guia MCP cuando no se indica uno.</summary>
    public const string TemaGuiaGeneral = "general";

    public const int MaxTemaGuiaLength = 40;

    /// <summary>Tema de guia MCP normalizado: null/vacio = "general"; minusculas y solo [a-z0-9_-] (maximo
    /// <see cref="MaxTemaGuiaLength"/>). Invalido = null. Lo usan el editor de plantillas y guia_visal.</summary>
    public static string? NormalizarTemaGuia(string? tema)
    {
        var t = (tema ?? string.Empty).Trim().ToLowerInvariant();
        if (t.Length == 0) { return TemaGuiaGeneral; }
        return t.Length <= MaxTemaGuiaLength && t.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '-') ? t : null;
    }

    /// <summary>Ids del JSON de destinos (vacio si no hay o no es valido).</summary>
    public static List<Guid> LeerIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) { return new List<Guid>(); }
        try { return JsonSerializer.Deserialize<List<Guid>>(json) ?? new List<Guid>(); }
        catch (JsonException) { return new List<Guid>(); }
    }

    /// <summary>JSON de destinos (null en modo todas o sin ids).</summary>
    public static string? EscribirIds(string modo, IEnumerable<Guid>? ids)
    {
        if (modo == CerebroPlantillaDestinos.Todas) { return null; }
        var lista = (ids ?? Array.Empty<Guid>()).Distinct().ToList();
        return lista.Count == 0 ? null : JsonSerializer.Serialize(lista);
    }

    public static string EstadoTexto(TenantStatus estado) => estado switch
    {
        TenantStatus.Trial => "prueba",
        TenantStatus.Active => "activa",
        TenantStatus.PendingPayment => "pago pendiente",
        TenantStatus.PastDue => "en mora",
        TenantStatus.Suspended => "suspendida",
        TenantStatus.Blocked => "bloqueada",
        TenantStatus.Closing => "en cierre",
        TenantStatus.Archived => "archivada",
        _ => estado.ToString()
    };
}
