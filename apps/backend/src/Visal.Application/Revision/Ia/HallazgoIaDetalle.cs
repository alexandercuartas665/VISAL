using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Tenancy.Forms;
using Visal.Domain.Entities;

namespace Visal.Application.Revision.Ia;

/// <summary>
/// IMP-147: hallazgo u observacion del auditor IA con el CAMPO (o campos) del formulario de donde
/// viene y el TIPO de error. <see cref="Campos"/> son etiquetas del formato (ya validadas cuando
/// vienen de la BD); lista vacia = el agente no nombro un campo del formato.
/// </summary>
public sealed record HallazgoIaDetalle(string Texto, IReadOnlyList<string> Campos, string Tipo, bool EsObservacion = false)
{
    /// <summary>Lo que el agente cito como campo y no existe en el formato (no se muestra; se guarda para depurar).</summary>
    public IReadOnlyList<string> CamposNoReconocidos { get; init; } = Array.Empty<string>();

    /// <summary>Valida <see cref="Campos"/> contra el formato: deja las etiquetas reales y aparta lo que no existe.</summary>
    public HallazgoIaDetalle ValidarCampos(CamposFormato formato)
    {
        var ok = new List<string>();
        var no = new List<string>();
        foreach (var c in Campos)
        {
            if (formato.Resolver(c) is { } r) { if (!ok.Contains(r.Etiqueta)) { ok.Add(r.Etiqueta); } }
            else { no.Add(c); }
        }
        return this with { Campos = ok, CamposNoReconocidos = no };
    }

    public string TipoEtiqueta => TiposErrorIa.Etiqueta(Tipo);
}

/// <summary>IMP-147: los 9 tipos de error que puede reportar el agente (lista fija decidida por el usuario;
/// "falta_conducta" agregado el 2026-12-22).</summary>
public static class TiposErrorIa
{
    public const string Copia = "copia";
    public const string Vacio = "vacio";
    public const string ValorImposible = "valor_imposible";
    public const string Fechas = "fechas";
    public const string Contradiccion = "contradiccion";
    public const string DiagnosticoManejo = "diagnostico_manejo";
    public const string FaltaConducta = "falta_conducta";
    public const string Redaccion = "redaccion";
    public const string Otro = "otro";

    public static readonly IReadOnlyList<(string Codigo, string Etiqueta)> Todos =
    [
        (Copia, "Copia de otra atenci\u00f3n"),
        (Vacio, "Campo vac\u00edo"),
        (ValorImposible, "Valor imposible"),
        (Fechas, "Fechas y horas"),
        (Contradiccion, "Contradicci\u00f3n"),
        (DiagnosticoManejo, "Diagn\u00f3stico vs manejo"),
        (FaltaConducta, "Falta conducta o seguimiento"),
        (Redaccion, "Redacci\u00f3n poco clara"),
        (Otro, "Otro"),
    ];

    public static string Etiqueta(string? codigo)
        => Todos.FirstOrDefault(t => t.Codigo == codigo).Etiqueta ?? "Otro";

    /// <summary>Lleva lo que escribio el modelo a uno de los 9 codigos (acepta codigo, etiqueta o
    /// variantes razonables). Cualquier otra cosa = otro.</summary>
    public static string Normalizar(string? valor)
    {
        var t = Simplificar(valor);
        if (t.Length == 0) { return Otro; }
        foreach (var (codigo, etiqueta) in Todos)
        {
            if (t == codigo.Replace('_', ' ') || t == Simplificar(etiqueta)) { return codigo; }
        }
        if (t.Contains("conducta") || t.Contains("seguimiento") || t.Contains("sin aviso") || t.Contains("sin valoracion")) { return FaltaConducta; }
        if (t.Contains("copi") || t.Contains("plantilla de otra") || t.Contains("otra atencion")) { return Copia; }
        if (t.Contains("vacio") || t.Contains("falta") || t.Contains("faltante") || t.Contains("incomplet") || t.Contains("ausente")) { return Vacio; }
        if (t.Contains("imposible") || t.Contains("inverosimil") || t.Contains("fuera de rango") || t.Contains("valor")) { return ValorImposible; }
        if (t.Contains("fecha") || t.Contains("hora") || t.Contains("tempor")) { return Fechas; }
        if (t.Contains("diagnost") || t.Contains("manejo") || t.Contains("tratamiento")) { return DiagnosticoManejo; }
        if (t.Contains("contradic") || t.Contains("incongru") || t.Contains("inconsisten")) { return Contradiccion; }
        if (t.Contains("redacc") || t.Contains("claridad") || t.Contains("ortograf") || t.Contains("ilegible")) { return Redaccion; }
        return Otro;
    }

    internal static string Simplificar(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) { return ""; }
        var d = s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) { continue; }
            sb.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }
}

/// <summary>
/// IMP-147: campos de un formato (etiqueta y nombre interno) para validar lo que el agente cita como
/// campo. Coincide por etiqueta exacta, etiqueta normalizada (sin tildes/mayusculas/signos, sin el
/// sufijo " (2)") o nombre interno. Nunca inventa: lo que no coincide queda sin campo.
/// </summary>
public sealed class CamposFormato
{
    public const string SinCampo = "(sin campo)";

    private readonly Dictionary<string, (string Etiqueta, string Nombre)> _porClave = new(StringComparer.Ordinal);

    public static CamposFormato Desde(string? schemaJson)
    {
        var c = new CamposFormato();
        if (string.IsNullOrWhiteSpace(schemaJson)) { return c; }
        try
        {
            var schema = FormSchema.FromJson(schemaJson);
            void Recurse(IEnumerable<FormNode>? nodes)
            {
                if (nodes is null) { return; }
                foreach (var n in nodes)
                {
                    if (n.IsSection) { Recurse(n.Children); continue; }
                    if (n.IsText) { continue; }
                    var nombre = !string.IsNullOrWhiteSpace(n.Name) ? n.Name!
                        : n.IsTable && !string.IsNullOrWhiteSpace(n.Id) ? "tbl:" + n.Id : null;
                    if (nombre is null) { continue; }
                    c.Agregar(string.IsNullOrWhiteSpace(n.Label) ? nombre : n.Label!, nombre);
                }
            }
            Recurse(schema?.Children);
            if (schema?.Header?.Campos is { Count: > 0 } campos)
            {
                foreach (var h in campos.Where(h => !string.IsNullOrWhiteSpace(h.Label)))
                {
                    c.Agregar(h.Label, "hdr:" + h.Id);
                }
            }
        }
        catch { /* formato ilegible: todo queda sin campo */ }
        return c;
    }

    private void Agregar(string etiqueta, string nombre)
    {
        var e = etiqueta.Trim();
        foreach (var k in new[] { "e:" + e, "n:" + TiposErrorIa.Simplificar(e), "i:" + nombre })
        {
            _porClave.TryAdd(k, (e, nombre));
        }
    }

    public int Total => _porClave.Count;

    /// <summary>Campo del formato que corresponde a lo citado por el agente, o null.</summary>
    public (string Etiqueta, string Nombre)? Resolver(string? citado)
    {
        if (string.IsNullOrWhiteSpace(citado)) { return null; }
        var c = citado.Trim().Trim('\'', '"', '\u2018', '\u2019', '\u201C', '\u201D').Trim();
        var sinSufijo = System.Text.RegularExpressions.Regex.Replace(c, @"\s*\(\d+\)$", "");
        if (_porClave.TryGetValue("e:" + c, out var x)) { return x; }
        if (_porClave.TryGetValue("i:" + c, out x)) { return x; }
        if (_porClave.TryGetValue("n:" + TiposErrorIa.Simplificar(sinSufijo), out x)) { return x; }
        return null;
    }
}

/// <summary>IMP-147: lectura de los hallazgos por campo guardados, agrupados por corrida del agente.</summary>
public static class HallazgosIaDetalleStore
{
    /// <summary>Detalle por log (hallazgos primero, luego observaciones, en el orden del agente).
    /// <paramref name="filas"/> permite pasar la consulta con o sin filtro de tenant.</summary>
    public static async Task<Dictionary<Guid, List<HallazgoIaDetalle>>> PorLogsAsync(
        IQueryable<RevisionHallazgoIa> filas, IReadOnlyCollection<Guid> logIds, CancellationToken ct = default)
    {
        if (logIds.Count == 0) { return new(); }
        var rows = await filas.AsNoTracking()
            .Where(f => logIds.Contains(f.RevisionAgenteLogId))
            .Select(f => new { f.RevisionAgenteLogId, f.EsObservacion, f.Orden, f.Tipo, f.CampoEtiqueta, f.Texto })
            .ToListAsync(ct);
        return rows
            .GroupBy(r => r.RevisionAgenteLogId)
            .ToDictionary(g => g.Key, g => g
                .GroupBy(r => (r.EsObservacion, r.Orden))
                .OrderBy(x => x.Key.EsObservacion).ThenBy(x => x.Key.Orden)
                .Select(x => new HallazgoIaDetalle(
                    x.First().Texto,
                    x.Select(r => r.CampoEtiqueta).Where(c => c != CamposFormato.SinCampo).Distinct().ToList(),
                    x.First().Tipo,
                    x.Key.EsObservacion))
                .ToList());
    }
}
