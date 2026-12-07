using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Facturacion;
using Visal.Application.Facturacion.Builders;
using Visal.Application.Facturacion.Selectors;

namespace Visal.Application.Tenancy.Reportes;

/// <summary>Un campo del conjunto "Atenciones (columnas del Snapshot)".</summary>
/// <param name="Key">Clave estable (slug) usada en las hojas.</param>
/// <param name="Label">Etiqueta que ve el usuario (= nombre de la columna del Snapshot).</param>
/// <param name="Columna">Clave de la celda en el diccionario de la fila.</param>
/// <param name="Kind">Tipo logico (para comparar en filtros y ordenar).</param>
public sealed record CampoAtencion(string Key, string Label, string Columna, ReportFieldKind Kind);

/// <summary>
/// IMP-101: conjunto de datos virtual del Constructor de Reportes. NO sale del modelo semantico
/// (SQL): reusa el motor del Snapshot Relacion de Facturas (<see cref="IRelacionFacturasSelector"/> en
/// modo atenciones + <see cref="SnapshotRelacionFacturasBuilder"/>) para que las columnas y valores
/// sean los MISMOS del Snapshot. Una fila por HC cerrada del periodo, de cualquier EPS.
/// </summary>
public static class ReporteAtenciones
{
    public const string EntidadKey = "atenciones_snapshot";
    public const string EntidadLabel = "Atenciones - HC cerradas (columnas del Snapshot)";

    /// <summary>Campo de periodo: fecha de atencion de la HC (cae a la de cierre si no tiene).</summary>
    public const string CampoFechaAtencion = "fecha_atencion";
    /// <summary>Id de la sede del paciente (para el parametro "Lista de sedes").</summary>
    public const string CampoSedeId = "sede_id";

    // Columnas propias del informe (no estan en el Snapshot, que es por EPS).
    public const string ColEps = "EPS";
    public const string ColFormatoCodigo = "Codigo formato";
    public const string ColFormato = "Formato";
    public const string ColFechaCierre = "Fecha cierre HC";
    private const string ColFechaAtencionInterna = "__fecha_atencion";
    private const string ColSedeIdInterna = "__sede_id";

    private static readonly HashSet<string> Numericas = new(StringComparer.Ordinal)
    {
        "Cantidad", "Valor Unitario", "Vr Cuota Moderadora ", "Copago o Pago Compartido", "Valor Total",
        "Historia con listado firmas", "Confianza IA (%)", "Hallazgos IA",
    };
    private static readonly HashSet<string> Fechas = new(StringComparer.Ordinal)
    {
        "Fecha de Nacimiento", "Fecha suministro de tecnologia",
    };

    /// <summary>Campos ofrecidos: filtros de periodo/sede, las columnas del Snapshot y las propias.</summary>
    public static IReadOnlyList<CampoAtencion> Campos { get; } = ArmarCampos();

    public static CampoAtencion? Buscar(string? key) =>
        string.IsNullOrWhiteSpace(key)
            ? null
            : Campos.FirstOrDefault(c => string.Equals(c.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));

    private static List<CampoAtencion> ArmarCampos()
    {
        var lista = new List<CampoAtencion>
        {
            new(CampoFechaAtencion, "Fecha de atencion (periodo)", ColFechaAtencionInterna, ReportFieldKind.Date),
            new(CampoSedeId, "Sede (ID, para parametro de sedes)", ColSedeIdInterna, ReportFieldKind.Guid),
            new("eps", ColEps, ColEps, ReportFieldKind.Text),
        };
        var usadas = new HashSet<string>(lista.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var col in SnapshotRelacionFacturasBuilder.ColumnasPlantilla)
        {
            var kind = Numericas.Contains(col) ? ReportFieldKind.Number
                : Fechas.Contains(col) ? ReportFieldKind.Date
                : ReportFieldKind.Text;
            lista.Add(new CampoAtencion(SlugUnico(col, usadas), col.Trim(), col, kind));
        }
        lista.Add(new CampoAtencion(SlugUnico(ColFormatoCodigo, usadas), ColFormatoCodigo, ColFormatoCodigo, ReportFieldKind.Text));
        lista.Add(new CampoAtencion(SlugUnico(ColFormato, usadas), ColFormato, ColFormato, ReportFieldKind.Text));
        lista.Add(new CampoAtencion(SlugUnico(ColFechaCierre, usadas), ColFechaCierre, ColFechaCierre, ReportFieldKind.DateTime));
        return lista;
    }

    /// <summary>Slug ASCII estable de un nombre de columna ("Cod. Asignacion" -> "cod_asignacion").</summary>
    public static string Slug(string nombre)
    {
        var formD = nombre.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        var guion = false;
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) { continue; }
            if (ch < 128 && char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                guion = false;
            }
            else if (!guion && sb.Length > 0)
            {
                sb.Append('_');
                guion = true;
            }
        }
        return sb.ToString().TrimEnd('_');
    }

    private static string SlugUnico(string nombre, HashSet<string> usadas)
    {
        var baseKey = Slug(nombre);
        if (baseKey.Length == 0) { baseKey = "col"; }
        var key = baseKey;
        for (var i = 2; !usadas.Add(key); i++) { key = $"{baseKey}_{i}"; }
        return key;
    }

    // ==================== motor en memoria (puro, testeable) ====================

    /// <summary>
    /// Rango de fechas (dias locales, inclusivos) que piden los filtros sobre la fecha de atencion.
    /// Sin filtro de periodo: el mes en curso (mismo default del Snapshot).
    /// </summary>
    public static (DateOnly Inicio, DateOnly Fin) RangoDe(IReadOnlyList<ReporteFiltroDef> filtros, DateOnly hoy)
    {
        DateOnly? ini = null, fin = null;
        foreach (var f in filtros.Where(f => Buscar(f.CampoRef)?.Key == CampoFechaAtencion))
        {
            var vals = (f.Valores ?? []).Select(ParseFecha).ToList();
            switch (f.Op)
            {
                case ReporteFiltroOp.Between when vals.Count >= 2:
                    ini = Max(ini, vals[0]); fin = Min(fin, vals[1]); break;
                case ReporteFiltroOp.Gte when vals.Count >= 1:
                    ini = Max(ini, vals[0]); break;
                case ReporteFiltroOp.Lte when vals.Count >= 1:
                    fin = Min(fin, vals[0]); break;
                case ReporteFiltroOp.Eq when vals.Count >= 1:
                    ini = Max(ini, vals[0]); fin = Min(fin, vals[0]); break;
            }
        }
        var i = ini ?? (fin is DateOnly f0 ? new DateOnly(f0.Year, f0.Month, 1) : new DateOnly(hoy.Year, hoy.Month, 1));
        // Solo "desde": hasta hoy (o fin de ese mes si el inicio es futuro).
        var e = fin ?? (ini is null || hoy >= i ? hoy : i.AddMonths(1).AddDays(-1));
        return e < i ? (i, i) : (i, e);

        static DateOnly? Max(DateOnly? a, DateOnly? b) => a is null ? b : b is null ? a : (a > b ? a : b);
        static DateOnly? Min(DateOnly? a, DateOnly? b) => a is null ? b : b is null ? a : (a < b ? a : b);
    }

    /// <summary>Sedes pedidas con Eq/In sobre el campo de sede (prefiltro del selector). Null = todas.</summary>
    public static IReadOnlyList<Guid>? SedesDe(IReadOnlyList<ReporteFiltroDef> filtros)
    {
        var ids = filtros
            .Where(f => Buscar(f.CampoRef)?.Key == CampoSedeId && f.Op is ReporteFiltroOp.Eq or ReporteFiltroOp.In)
            .SelectMany(f => f.Valores ?? [])
            .Select(v => Guid.TryParse(v?.Trim(), out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .Distinct()
            .ToList();
        return ids.Count == 0 ? null : ids;
    }

    /// <summary>Fila base (todas las celdas) a partir de un hecho del selector.</summary>
    public static Dictionary<string, object?> FilaDe(RelacionFacturasHecho h, IReadOnlyDictionary<Guid, (string Codigo, string Nombre)> formatos)
    {
        var fila = SnapshotRelacionFacturasBuilder.Mapear(h, usarDatosPaciente: false, correoDefaultPaciente: null);
        var fechaBase = h.Hc.FechaAtencion ?? h.Hc.FechaCierre ?? h.Hc.UpdatedAt ?? h.Hc.CreatedAt;
        fila[ColFechaAtencionInterna] = fechaBase.ToOffset(OffsetLocal).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        fila[ColSedeIdInterna] = h.Sucursal?.Id.ToString();
        fila[ColEps] = h.Aseguradora?.Nombre;
        var fmt = formatos.TryGetValue(h.Hc.FormDefinitionId, out var f) ? f : default;
        fila[ColFormatoCodigo] = fmt.Codigo;
        fila[ColFormato] = fmt.Nombre;
        fila[ColFechaCierre] = h.Hc.FechaCierre?.ToOffset(OffsetLocal);
        return fila;
    }

    /// <summary>Aplica filtros, orden, limite y proyeccion de columnas de la hoja sobre las filas base.</summary>
    public static ReporteHojaResultado Proyectar(ReporteHojaDef hoja, IEnumerable<Dictionary<string, object?>> filas, int maxFilas)
    {
        if (hoja.Modo != ReporteHojaModo.Detalle)
        {
            throw new InvalidOperationException("El conjunto 'Atenciones (columnas del Snapshot)' solo admite el modo Detalle.");
        }
        var columnas = hoja.Columnas.Select(c => (Def: c, Campo: Exigir(c.CampoRef))).ToList();
        if (columnas.Count == 0)
        {
            throw new InvalidOperationException("La hoja no tiene columnas.");
        }
        var filtros = hoja.Filtros.Where(f => !string.IsNullOrWhiteSpace(f.CampoRef))
            .Select(f => (Def: f, Campo: Exigir(f.CampoRef))).ToList();

        IEnumerable<Dictionary<string, object?>> q = filas.Where(r => filtros.All(f => Cumple(r, f.Campo, f.Def)));

        IOrderedEnumerable<Dictionary<string, object?>>? ord = null;
        foreach (var o in hoja.Orden)
        {
            var campo = Buscar(o.CampoRef);
            if (campo is null) { continue; }
            Func<Dictionary<string, object?>, object?> key = r => ClaveOrden(r.GetValueOrDefault(campo.Columna), campo.Kind);
            ord = ord is null
                ? (o.Desc ? q.OrderByDescending(key, ComparadorOrden.Instancia) : q.OrderBy(key, ComparadorOrden.Instancia))
                : (o.Desc ? ord.ThenByDescending(key, ComparadorOrden.Instancia) : ord.ThenBy(key, ComparadorOrden.Instancia));
        }
        if (ord is not null) { q = ord; }

        var limite = hoja.LimiteFilas is int l && l > 0 ? Math.Min(l, maxFilas) : maxFilas;
        var salida = q.Take(limite)
            .Select(r => (IReadOnlyList<object?>)columnas
                .Select(c => Convertir(r.GetValueOrDefault(c.Campo.Columna), c.Def.Formato))
                .ToList())
            .ToList();
        var titulos = columnas
            .Select(c => string.IsNullOrWhiteSpace(c.Def.Titulo) ? c.Campo.Label : c.Def.Titulo!.Trim())
            .ToList();
        return new ReporteHojaResultado(hoja.Nombre, titulos, salida);
    }

    private static readonly TimeSpan OffsetLocal = TimeSpan.FromHours(-5);

    private static CampoAtencion Exigir(string campoRef) =>
        Buscar(campoRef) ?? throw new InvalidOperationException(
            $"El campo '{campoRef}' no existe en el conjunto 'Atenciones (columnas del Snapshot)'.");

    private static bool Cumple(Dictionary<string, object?> fila, CampoAtencion campo, ReporteFiltroDef f)
    {
        var valor = fila.GetValueOrDefault(campo.Columna);
        var texto = Texto(valor, campo.Kind);
        var vals = (f.Valores ?? []).Select(v => v?.Trim() ?? "").ToList();
        switch (f.Op)
        {
            case ReporteFiltroOp.IsNull: return texto.Length == 0;
            case ReporteFiltroOp.NotNull: return texto.Length > 0;
        }
        vals = vals.Where(v => v.Length > 0).ToList();
        if (vals.Count == 0) { return true; } // filtro sin valor: no acota (igual que un parametro vacio)
        return f.Op switch
        {
            ReporteFiltroOp.Eq or ReporteFiltroOp.In => vals.Any(v => Comparar(texto, v, campo.Kind) == 0),
            ReporteFiltroOp.Neq => texto.Length == 0 || vals.All(v => Comparar(texto, v, campo.Kind) != 0),
            ReporteFiltroOp.Contains => vals.Any(v => Normalizar(texto).Contains(Normalizar(v), StringComparison.Ordinal)),
            ReporteFiltroOp.Gte => texto.Length > 0 && Comparar(texto, vals[0], campo.Kind) >= 0,
            ReporteFiltroOp.Lte => texto.Length > 0 && Comparar(texto, vals[0], campo.Kind) <= 0,
            ReporteFiltroOp.Between => texto.Length > 0
                && Comparar(texto, vals[0], campo.Kind) >= 0
                && (vals.Count < 2 || Comparar(texto, vals[1], campo.Kind) <= 0),
            _ => true,
        };
    }

    // Texto canonico de una celda: fechas yyyy-MM-dd[ HH:mm], numeros invariantes.
    private static string Texto(object? v, ReportFieldKind kind) => v switch
    {
        null => "",
        DateTimeOffset dto => dto.ToOffset(OffsetLocal).ToString(kind == ReportFieldKind.Date ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        DateTime dt => dt.ToString(kind == ReportFieldKind.Date ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
        IFormattable fo => fo.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString()?.Trim() ?? "",
    };

    private static int Comparar(string celda, string valor, ReportFieldKind kind)
    {
        if (kind is ReportFieldKind.Number or ReportFieldKind.Integer
            && SnapshotColumnaFormatter.TryNumero(celda, out var a) && SnapshotColumnaFormatter.TryNumero(valor, out var b))
        {
            return a.CompareTo(b);
        }
        if (kind is ReportFieldKind.Date && ParseFecha(celda) is DateOnly fa && ParseFecha(valor) is DateOnly fb)
        {
            return fa.CompareTo(fb);
        }
        if (kind is ReportFieldKind.DateTime
            && SnapshotColumnaFormatter.TryFecha(celda, out var da) && SnapshotColumnaFormatter.TryFecha(valor, out var db))
        {
            // Valor sin hora contra fecha-hora: compara por dia (el ultimo dia queda completo).
            return valor.Trim().Length <= 10 ? da.Date.CompareTo(db.Date) : da.CompareTo(db);
        }
        return string.Compare(Normalizar(celda), Normalizar(valor), StringComparison.Ordinal);
    }

    private static DateOnly? ParseFecha(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) { return null; }
        var t = s.Trim();
        if (DateOnly.TryParseExact(t.Length >= 10 ? t[..10] : t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) { return d; }
        return SnapshotColumnaFormatter.TryFecha(t, out var dt) ? DateOnly.FromDateTime(dt) : null;
    }

    private static string Normalizar(string s)
    {
        var formD = s.Trim().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) { sb.Append(ch); }
        }
        return sb.ToString().ToUpperInvariant();
    }

    private static object? ClaveOrden(object? v, ReportFieldKind kind)
    {
        if (v is null) { return null; }
        if (kind is ReportFieldKind.Number or ReportFieldKind.Integer && SnapshotColumnaFormatter.TryNumero(v, out var n)) { return n; }
        if (kind is ReportFieldKind.Date or ReportFieldKind.DateTime && SnapshotColumnaFormatter.TryFecha(v, out var f)) { return f; }
        return Normalizar(Texto(v, kind));
    }

    // Nulos al final; tipos mezclados se comparan como texto.
    private sealed class ComparadorOrden : IComparer<object?>
    {
        public static readonly ComparadorOrden Instancia = new();
        public int Compare(object? x, object? y)
        {
            if (x is null) { return y is null ? 0 : 1; }
            if (y is null) { return -1; }
            if (x is IComparable cx && x.GetType() == y.GetType()) { return cx.CompareTo(y); }
            return string.Compare(x.ToString(), y.ToString(), StringComparison.Ordinal);
        }
    }

    // Convierte la celda al tipo que pide el formato de la columna (para que Excel la trate como
    // fecha/numero). Si no se puede, se deja tal cual (nunca rompe la exportacion).
    private static object? Convertir(object? v, ReporteColumnaFormato formato)
    {
        if (v is not string s || string.IsNullOrWhiteSpace(s)) { return v; }
        switch (formato)
        {
            case ReporteColumnaFormato.Fecha:
            case ReporteColumnaFormato.FechaHora:
                return SnapshotColumnaFormatter.TryFecha(s, out var f) ? f : v;
            case ReporteColumnaFormato.Entero:
            case ReporteColumnaFormato.Decimal:
            case ReporteColumnaFormato.Moneda:
            case ReporteColumnaFormato.Porcentaje:
                return SnapshotColumnaFormatter.TryNumero(s, out var n) ? n : v;
            default:
                return v;
        }
    }
}

/// <summary>Ejecuta una hoja del conjunto "Atenciones (columnas del Snapshot)".</summary>
public interface IReporteAtencionesFuente
{
    Task<ReporteHojaResultado> EjecutarAsync(ReporteHojaDef hoja, int maxFilas, CancellationToken ct = default);
}

public sealed class ReporteAtencionesFuente(
    IRelacionFacturasSelector selector,
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant) : IReporteAtencionesFuente
{
    public async Task<ReporteHojaResultado> EjecutarAsync(ReporteHojaDef hoja, int maxFilas, CancellationToken ct = default)
    {
        if (tenant.TenantId is null)
        {
            throw new InvalidOperationException("Sin tenant activo.");
        }
        if (hoja.Modo != ReporteHojaModo.Detalle)
        {
            throw new InvalidOperationException("El conjunto 'Atenciones (columnas del Snapshot)' solo admite el modo Detalle.");
        }

        var hoy = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(-5)).DateTime);
        var (ini, fin) = ReporteAtenciones.RangoDe(hoja.Filtros, hoy);
        var filtros = new RelacionFacturasFiltros(
            Guid.Empty, ReporteAtenciones.SedesDe(hoja.Filtros), ini, fin, ModoAtenciones: true);
        var hechos = await selector.SelectAsync(filtros, ct);

        // Formato (codigo + nombre) de cada HC: el Snapshot no lo trae.
        var formIds = hechos.Select(h => h.Hc.FormDefinitionId).Distinct().ToList();
        Dictionary<Guid, (string Codigo, string Nombre)> formatos = new();
        if (formIds.Count > 0)
        {
            using var db = dbFactory.Create();
            formatos = (await db.FormDefinitions.AsNoTracking()
                    .Where(f => formIds.Contains(f.Id))
                    .Select(f => new { f.Id, f.Codigo, f.Nombre })
                    .ToListAsync(ct))
                .ToDictionary(f => f.Id, f => (f.Codigo ?? "", f.Nombre ?? ""));
        }

        return ReporteAtenciones.Proyectar(hoja, hechos.Select(h => ReporteAtenciones.FilaDe(h, formatos)), maxFilas);
    }
}
