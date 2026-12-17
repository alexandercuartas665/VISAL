using System.Text.Json;
using System.Text.Json.Nodes;
using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Hospitalizacion;

namespace Visal.SuperAdmin.Components.Hospitalizacion;

/// <summary>
/// Borrador de la politica mientras se edita en /config/hospitalizacion. Las pestanas Politica, Turnos y Limpieza editan el
/// mismo borrador: los valores simples van directo en <see cref="Dto"/> y los JSON se editan como filas.
/// </summary>
public sealed class HospitalizacionPolicyForm
{
    public HospitalizacionPolicyDto Dto { get; }
    public List<KpiFila> Kpis { get; }
    public List<TurnoFila> Turnos { get; }
    public Dictionary<TareaLimpiezaTipo, List<ItemFila>> Limpieza { get; }
    public Dictionary<InterconsultaPrioridad, decimal> Interconsultas { get; }
    /// <summary>Una condicion por linea.</summary>
    public string Condiciones { get; set; }

    public HospitalizacionPolicyForm(HospitalizacionPolicyDto dto)
    {
        Dto = dto;
        Kpis = HospitalizacionKpis.Todos.Select(k => new KpiFila(k)
        {
            Objetivo = HospitalizacionKpis.Texto(dto.KpiUmbralesJson, k.Clave, "objetivo"),
            Alerta = HospitalizacionKpis.Texto(dto.KpiUmbralesJson, k.Clave, "alerta"),
        }).ToList();
        Turnos = Leer<List<TurnoFila>>(dto.TurnosJson) ?? [];
        var limpieza = ChecklistItems.LeerLimpieza(dto.LimpiezaChecklistJson) ?? [];
        Limpieza = Enum.GetValues<TareaLimpiezaTipo>().ToDictionary(t => t, t => (limpieza.GetValueOrDefault(t) ?? []).Select(ItemFila.Desde).ToList());
        var horas = Leer<Dictionary<string, decimal>>(dto.InterconsultaObjetivoHorasJson) ?? [];
        Interconsultas = Enum.GetValues<InterconsultaPrioridad>().ToDictionary(p => p, p => horas.GetValueOrDefault(p.ToString()));
        Condiciones = string.Join('\n', Leer<List<string>>(dto.CondicionesEgresoJson) ?? []);
    }

    /// <summary>El dto con las filas escritas, o el error en espanol de lo que no se entiende. El resto lo valida el servicio.</summary>
    public (HospitalizacionPolicyDto Dto, string? Error) Armar(Guid? sucursalId)
    {
        var (kpis, error) = HospitalizacionKpis.Aplicar(Dto.KpiUmbralesJson, Kpis.Select(k => (k.Kpi.Clave, k.Objetivo, k.Alerta)));
        if (error is not null) return (Dto, error);
        return (Dto with
        {
            SucursalId = sucursalId,
            KpiUmbralesJson = kpis,
            TurnosJson = new JsonArray(Turnos.Select(t => (JsonNode)new JsonObject { ["nombre"] = t.Nombre?.Trim(), ["inicio"] = t.Inicio?.ToString("HH\\:mm") }).ToArray()).ToJsonString(),
            LimpiezaChecklistJson = ChecklistItems.EscribirLimpieza(Limpieza.ToDictionary(x => x.Key, x => x.Value.Select(i => i.Item()).ToList())),
            InterconsultaObjetivoHorasJson = JsonSerializer.Serialize(Interconsultas.ToDictionary(x => x.Key.ToString(), x => x.Value)),
            CondicionesEgresoJson = JsonSerializer.Serialize(Condiciones.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)),
        }, null);
    }

    private static T? Leer<T>(string? json) where T : class
    {
        try { return string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<T>(json, JsonSerializerOptions.Web); }
        catch (JsonException) { return null; }
    }

    public sealed class KpiFila(HospitalizacionKpi kpi)
    {
        public HospitalizacionKpi Kpi { get; } = kpi;
        public string Objetivo { get; set; } = "";
        public string Alerta { get; set; } = "";
    }

    public sealed class TurnoFila
    {
        public string? Nombre { get; set; }
        public TimeOnly? Inicio { get; set; }
    }
}

/// <summary>Fila editable de una lista de egreso o de limpieza.</summary>
public sealed class ItemFila
{
    public string Clave { get; set; } = "";
    public string Etiqueta { get; set; } = "";
    public bool Obligatorio { get; set; }
    /// <summary>Vacio = lo marca una persona.</summary>
    public string Automatico { get; set; } = "";

    public static ItemFila Desde(ChecklistItem i) => new() { Clave = i.Clave, Etiqueta = i.Etiqueta, Obligatorio = i.Obligatorio, Automatico = i.Automatico ?? "" };
    public ChecklistItem Item() => new(Clave.Trim(), Etiqueta.Trim(), Obligatorio, Automatico.Length == 0 ? null : Automatico);
}
