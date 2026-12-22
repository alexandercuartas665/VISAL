using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Tenancy.Reportes;

/// <summary>Un paciente atendido en un mes (yyyyMM) con la etiqueta de su diagnostico principal.</summary>
public sealed record MorbilidadHecho(int Mes, Guid PacienteId, string Diagnostico);

/// <summary>
/// Conjunto virtual "Indice de morbilidad por mes": pacientes con al menos una HC CERRADA en el mes,
/// agrupados por el diagnostico principal (CIE10) de su ficha. Sale como bloques lado a lado, uno por
/// mes (diagnostico + pacientes + suma total), igual al informe que se entrega a las EPS.
///
/// La sede, la EPS y el contrato son los de la ASIGNACION con que se presto el servicio (IMP-69), no
/// los de la ficha. Los campos son fijos: solo se eligen filtros y titulos de las dos columnas.
/// </summary>
public static class ReporteMorbilidad
{
    public const string EntidadKey = "morbilidad_mensual";
    public const string EntidadLabel = "Indice de morbilidad por mes (pacientes atendidos)";

    public const string CampoFechaAtencion = "fecha_atencion";
    public const string CampoSedeId = "sede_id";
    public const string CampoEpsId = "eps_id";
    public const string CampoContratoId = "contrato_id";
    public const string CampoDiagnostico = "diagnostico_principal";
    public const string CampoPacientes = "pacientes_atendidos";

    public const string SinDiagnostico = "SIN DIAGNOSTICO";
    public const string SumaTotal = "Suma total";
    private const int MaxMeses = 36;

    public static IReadOnlyList<CampoAtencion> Campos { get; } =
    [
        new(CampoDiagnostico, "CIE10 principal", CampoDiagnostico, ReportFieldKind.Text),
        new(CampoPacientes, "Px's Atendidos", CampoPacientes, ReportFieldKind.Integer),
        new(CampoFechaAtencion, "Fecha de atencion (periodo)", CampoFechaAtencion, ReportFieldKind.Date),
        new(CampoSedeId, "Sede (ID, para parametro de sedes)", CampoSedeId, ReportFieldKind.Guid),
        new(CampoEpsId, "EPS (ID, para parametro de EPS)", CampoEpsId, ReportFieldKind.Guid),
        new(CampoContratoId, "Contrato (ID, para parametro de contratos)", CampoContratoId, ReportFieldKind.Guid),
    ];

    private static readonly string[] MesesEs =
    [
        "Enero", "Febrero", "Marzo", "Abril", "Mayo", "Junio",
        "Julio", "Agosto", "Septiembre", "Octubre", "Noviembre", "Diciembre",
    ];

    public static bool Es(string? entidadKey) =>
        string.Equals(entidadKey, EntidadKey, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Rango (dias locales, inclusivos) que piden los filtros. Sin filtro de periodo: el ano en curso
    /// hasta hoy, y <c>Explicito</c> = false (los meses iniciales sin datos no se muestran).
    /// </summary>
    public static (DateOnly Inicio, DateOnly Fin, bool Explicito) RangoDe(IReadOnlyList<ReporteFiltroDef> filtros, DateOnly hoy)
    {
        DateOnly? ini = null, fin = null;
        foreach (var f in filtros.Where(f => EsCampo(f, CampoFechaAtencion)))
        {
            var vals = (f.Valores ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).Select(ParseFecha).ToList();
            if (vals.Count == 0) { continue; } // filtro sin valor: no acota
            switch (f.Op)
            {
                case ReporteFiltroOp.Between when vals.Count >= 2: ini = vals[0]; fin = vals[1]; break;
                case ReporteFiltroOp.Gte: ini = vals[0]; break;
                case ReporteFiltroOp.Lte: fin = vals[0]; break;
                default: throw new InvalidOperationException("La fecha de atencion solo admite Entre, Mayor o igual y Menor o igual.");
            }
        }
        var explicito = ini is not null || fin is not null;
        var i = ini ?? new DateOnly((fin ?? hoy).Year, 1, 1);
        var e = fin ?? (hoy >= i ? hoy : i);
        if (e < i) { throw new InvalidOperationException("La fecha inicial es posterior a la fecha final."); }
        if (((e.Year - i.Year) * 12) + e.Month - i.Month >= MaxMeses)
        {
            throw new InvalidOperationException($"El rango no puede pasar de {MaxMeses} meses.");
        }
        return (i, e, explicito);
    }

    /// <summary>Ids pedidos con Eq/In sobre un campo de id. Null = no filtra por ese campo.</summary>
    public static HashSet<Guid>? IdsDe(IReadOnlyList<ReporteFiltroDef> filtros, string campo)
    {
        HashSet<Guid>? ids = null;
        foreach (var f in filtros.Where(f => EsCampo(f, campo)))
        {
            var vals = (f.Valores ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
            if (vals.Count == 0) { continue; }
            if (f.Op is not (ReporteFiltroOp.Eq or ReporteFiltroOp.In))
            {
                throw new InvalidOperationException($"El campo '{campo}' solo admite Igual o En lista.");
            }
            // Un valor que no es un id se rechaza: ignorarlo sacaria el informe SIN ese filtro.
            var propios = vals.Select(v => Guid.TryParse(v.Trim(), out var g)
                ? g : throw new InvalidOperationException($"Valor no valido para el campo '{campo}'.")).ToHashSet();
            if (ids is null) { ids = propios; } else { ids.IntersectWith(propios); }
        }
        return ids;
    }

    /// <summary>Rechaza filtros sobre campos que este conjunto no filtra (en vez de ignorarlos).</summary>
    public static void ValidarFiltros(IReadOnlyList<ReporteFiltroDef> filtros) =>
        ValidarFiltros(filtros, "El indice de morbilidad", CampoFechaAtencion, CampoSedeId, CampoEpsId, CampoContratoId);

    internal static void ValidarFiltros(IReadOnlyList<ReporteFiltroDef> filtros, string informe, params string[] admitidos)
    {
        var malo = filtros.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.CampoRef) && !admitidos.Any(a => EsCampo(f, a)));
        if (malo is not null)
        {
            throw new InvalidOperationException($"{informe} no se puede filtrar por '{malo.CampoRef}'.");
        }
    }

    /// <summary>
    /// Arma los bloques por mes. En cada mes un paciente cuenta UNA vez; los diagnosticos van de mayor a
    /// menor numero de pacientes (empates, de la Z a la A, como el informe de referencia) y cierran con
    /// "Suma total".
    /// </summary>
    public static ReporteHojaResultado Armar(
        ReporteHojaDef hoja, IEnumerable<MorbilidadHecho> hechos, DateOnly ini, DateOnly fin, bool explicito)
    {
        var porMes = hechos
            .GroupBy(h => h.Mes)
            .ToDictionary(
                g => g.Key,
                g => g.DistinctBy(x => x.PacienteId)
                    .GroupBy(x => x.Diagnostico, StringComparer.OrdinalIgnoreCase)
                    .Select(d => (Dx: d.Key, N: d.Count()))
                    .OrderByDescending(d => d.N)
                    .ThenByDescending(d => d.Dx, StringComparer.OrdinalIgnoreCase)
                    .ToList());

        var meses = MesesDe(ini, fin, explicito, porMes.Keys);

        var tituloDx = Titulo(hoja, CampoDiagnostico);
        var tituloPx = Titulo(hoja, CampoPacientes);
        var columnas = new List<string>();
        var grupos = new List<ReporteGrupoColumna>();
        foreach (var m in meses)
        {
            if (columnas.Count > 0) { columnas.Add(""); grupos.Add(new ReporteGrupoColumna("", 1)); }
            columnas.Add(tituloDx);
            columnas.Add(tituloPx);
            grupos.Add(new ReporteGrupoColumna(NombreMes(m), 2));
        }

        var alto = meses.Max(m => porMes.TryGetValue(m, out var l) ? l.Count : 0) + 1; // + suma total
        var filas = new List<IReadOnlyList<object?>>(alto);
        for (var r = 0; r < alto; r++)
        {
            var fila = new object?[columnas.Count];
            for (var b = 0; b < meses.Count; b++)
            {
                var lista = porMes.GetValueOrDefault(meses[b]) ?? [];
                var c = b * 3;
                if (r < lista.Count) { fila[c] = lista[r].Dx; fila[c + 1] = lista[r].N; }
                else if (r == lista.Count) { fila[c] = SumaTotal; fila[c + 1] = lista.Sum(x => x.N); }
            }
            filas.Add(fila);
        }
        return new ReporteHojaResultado(hoja.Nombre, columnas, filas, GruposColumna: grupos, BloquesPorMes: true);
    }

    /// <summary>Meses (yyyyMM) del rango; sin rango explicito se omiten los iniciales sin datos.</summary>
    internal static List<int> MesesDe(DateOnly ini, DateOnly fin, bool explicito, IReadOnlyCollection<int> conDatos)
    {
        var meses = new List<int>();
        for (var m = new DateOnly(ini.Year, ini.Month, 1); m <= fin; m = m.AddMonths(1)) { meses.Add((m.Year * 100) + m.Month); }
        return explicito || conDatos.Count == 0 ? meses : meses.SkipWhile(m => !conDatos.Contains(m)).ToList();
    }

    internal static string NombreMes(int mes) => $"{MesesEs[(mes % 100) - 1]} {mes / 100}";

    private static string Titulo(ReporteHojaDef hoja, string campo)
    {
        var t = hoja.Columnas.FirstOrDefault(c => string.Equals(c.CampoRef, campo, StringComparison.OrdinalIgnoreCase))?.Titulo;
        return string.IsNullOrWhiteSpace(t) ? Campos.First(c => c.Key == campo).Label : t.Trim();
    }

    private static bool EsCampo(ReporteFiltroDef f, string campo) =>
        string.Equals(f.CampoRef?.Trim(), campo, StringComparison.OrdinalIgnoreCase);

    private static DateOnly ParseFecha(string v)
    {
        var t = v.Trim();
        return DateOnly.TryParseExact(t.Length >= 10 ? t[..10] : t, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : throw new InvalidOperationException($"Fecha no valida: '{v}'.");
    }
}

/// <summary>Ejecuta una hoja del conjunto "Indice de morbilidad por mes".</summary>
public interface IReporteMorbilidadFuente
{
    Task<ReporteHojaResultado> EjecutarAsync(ReporteHojaDef hoja, CancellationToken ct = default);
}

public sealed class ReporteMorbilidadFuente(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant) : IReporteMorbilidadFuente
{
    private static readonly TimeSpan OffsetLocal = TimeSpan.FromHours(-5);

    public async Task<ReporteHojaResultado> EjecutarAsync(ReporteHojaDef hoja, CancellationToken ct = default)
    {
        if (tenant.TenantId is null) { throw new InvalidOperationException("Sin tenant activo."); }

        ReporteMorbilidad.ValidarFiltros(hoja.Filtros);
        var hoy = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(OffsetLocal).DateTime);
        var (ini, fin, explicito) = ReporteMorbilidad.RangoDe(hoja.Filtros, hoy);
        var sedes = ReporteMorbilidad.IdsDe(hoja.Filtros, ReporteMorbilidad.CampoSedeId);
        var epss = ReporteMorbilidad.IdsDe(hoja.Filtros, ReporteMorbilidad.CampoEpsId);
        var contratos = ReporteMorbilidad.IdsDe(hoja.Filtros, ReporteMorbilidad.CampoContratoId);

        var desde = new DateTimeOffset(ini.ToDateTime(TimeOnly.MinValue), OffsetLocal).ToUniversalTime();
        var hasta = new DateTimeOffset(fin.AddDays(1).ToDateTime(TimeOnly.MinValue), OffsetLocal).ToUniversalTime();

        // El query filter del contexto limita todas las tablas al tenant actual.
        using var db = dbFactory.Create();
        var hcs = await db.HistoriasClinicas.AsNoTracking()
            .Where(h => h.Estado == HistoriaClinicaEstado.Cerrada
                && (h.FechaAtencion ?? h.FechaCierre) >= desde
                && (h.FechaAtencion ?? h.FechaCierre) < hasta)
            .Select(h => new { h.Id, h.PacienteId, Fecha = h.FechaAtencion ?? h.FechaCierre })
            .ToListAsync(ct);

        // Asignacion REAL de cada HC por la cadena de sesiones (misma ruta del Snapshot).
        var enlaces = await (
            from pv in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join h in db.HistoriasClinicas.AsNoTracking() on pv.HistoriaClinicaId equals h.Id
            join se in db.AsignacionTurnoSesiones.AsNoTracking() on pv.SesionId equals se.Id
            join t in db.AsignacionTurnos.AsNoTracking() on se.AsignacionTurnoId equals t.Id
            join a in db.Asignaciones.AsNoTracking() on t.AsignacionId equals a.Id
            where h.Estado == HistoriaClinicaEstado.Cerrada
                && (h.FechaAtencion ?? h.FechaCierre) >= desde
                && (h.FechaAtencion ?? h.FechaCierre) < hasta
            select new { HcId = h.Id, a.Sucursal, a.AseguradoraNombre, a.ContratoCodigo, a.ServicioId })
            .Distinct().ToListAsync(ct);
        var enlacesPorHc = enlaces.ToLookup(e => e.HcId);

        var sedePorNombre = PorNombre((await db.Sucursales.AsNoTracking()
            .Select(s => new { s.Id, s.Nombre }).ToListAsync(ct)).Select(s => ((string?)s.Nombre, s.Id)));
        var epsPorNombre = PorNombre((await db.Aseguradoras.AsNoTracking()
            .Select(a => new { a.Id, a.Nombre }).ToListAsync(ct)).Select(a => ((string?)a.Nombre, a.Id)));
        var contratosDb = (await db.ContratosAseguradora.AsNoTracking()
                .Select(c => new { c.Id, c.AseguradoraId, c.CodigoContrato }).ToListAsync(ct))
            .Select(c => (c.Id, c.AseguradoraId, Codigo: Norm(c.CodigoContrato))).ToList();
        var contratoPorServicio = await db.ServiciosContrato.AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.ContratoId, ct);

        // EPS y contrato de una asignacion. Manda el codigo guardado; si ya no existe (al contrato le
        // cambiaron el nombre) se toma el contrato dueno del servicio prestado, dentro de la misma EPS.
        (Guid? Eps, Guid? Contrato) Resolver(string? epsNombre, string? codigo, string? servicioId)
        {
            Guid? eps = epsPorNombre.TryGetValue(Norm(epsNombre), out var e) ? e : null;
            var cod = Norm(codigo);
            var porCodigo = contratosDb.FirstOrDefault(c => cod.Length > 0 && c.AseguradoraId == eps && c.Codigo == cod);
            if (porCodigo.Id != Guid.Empty) { return (eps, porCodigo.Id); }
            if (Guid.TryParse(servicioId, out var sid) && contratoPorServicio.TryGetValue(sid, out var cid))
            {
                var c = contratosDb.FirstOrDefault(x => x.Id == cid);
                if (c.Id != Guid.Empty && (eps is null || c.AseguradoraId == eps)) { return (c.AseguradoraId, c.Id); }
            }
            return (eps, null);
        }

        var pacIds = hcs.Select(h => h.PacienteId).Distinct().ToList();
        var pacientes = (await db.Pacientes.AsNoTracking()
                .Where(p => pacIds.Contains(p.Id) && !p.EsPrueba)
                .Select(p => new { p.Id, p.SedeAtencionId, p.AseguradoraId, p.Cie10Codigo, p.DiagnosticoPrincipal })
                .ToListAsync(ct))
            .ToDictionary(p => p.Id);
        var codigos = pacientes.Values.Select(p => (p.Cie10Codigo ?? "").Trim()).Where(c => c.Length > 0).Distinct().ToList();
        var catalogo = PorNombre((await db.Diagnosticos.AsNoTracking()
            .Where(d => codigos.Contains(d.Codigo))
            .Select(d => new { d.Codigo, d.Nombre }).ToListAsync(ct)).Select(d => ((string?)d.Codigo, d.Nombre)));
        var contratosPac = (await db.PacienteContratos.AsNoTracking()
                .Where(c => pacIds.Contains(c.PacienteId))
                .Select(c => new { c.PacienteId, c.ContratoAseguradoraId }).ToListAsync(ct))
            .ToLookup(c => c.PacienteId, c => c.ContratoAseguradoraId);

        bool Cumple(Guid? sede, Guid? eps, Guid? contrato) =>
            (sedes is null || (sede is Guid s && sedes.Contains(s)))
            && (epss is null || (eps is Guid e && epss.Contains(e)))
            && (contratos is null || (contrato is Guid c && contratos.Contains(c)));

        var hechos = new HashSet<MorbilidadHecho>();
        foreach (var hc in hcs)
        {
            if (!pacientes.TryGetValue(hc.PacienteId, out var p)) { continue; }
            var propios = enlacesPorHc[hc.Id].ToList();
            bool entra;
            if (propios.Count > 0)
            {
                entra = propios.Any(a =>
                {
                    var (eps, contrato) = Resolver(a.AseguradoraNombre, a.ContratoCodigo, a.ServicioId);
                    Guid? sede = sedePorNombre.TryGetValue(Norm(a.Sucursal), out var s) ? s : p.SedeAtencionId;
                    return Cumple(sede, eps, contrato);
                });
            }
            else
            {
                // HC sin sesion de agenda (p.ej. urgencias): se usan la sede, EPS y contratos de la ficha.
                var delPaciente = contratosPac[p.Id].Select(c => (Guid?)c).DefaultIfEmpty(null);
                entra = delPaciente.Any(c =>
                {
                    var eps = c is Guid cid ? contratosDb.FirstOrDefault(x => x.Id == cid).AseguradoraId : Guid.Empty;
                    return Cumple(p.SedeAtencionId, eps == Guid.Empty ? p.AseguradoraId : eps, c);
                });
            }
            if (!entra) { continue; }

            var local = hc.Fecha!.Value.ToOffset(OffsetLocal);
            hechos.Add(new MorbilidadHecho((local.Year * 100) + local.Month, p.Id,
                Etiqueta(p.Cie10Codigo, p.DiagnosticoPrincipal, catalogo)));
        }
        return ReporteMorbilidad.Armar(hoja, hechos, ini, fin, explicito);
    }

    // Nombre oficial del catalogo CIE10; si el codigo no esta, el texto de la ficha; si no hay, el codigo.
    private static string Etiqueta(string? codigo, string? texto, Dictionary<string, string> catalogo)
    {
        if (catalogo.TryGetValue(Norm(codigo), out var nombre) && !string.IsNullOrWhiteSpace(nombre)) { return nombre.Trim(); }
        if (!string.IsNullOrWhiteSpace(texto)) { return texto.Trim(); }
        return string.IsNullOrWhiteSpace(codigo) ? ReporteMorbilidad.SinDiagnostico : codigo.Trim();
    }

    internal static Dictionary<string, T> PorNombre<T>(IEnumerable<(string? Nombre, T Valor)> items)
    {
        var d = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var (nombre, valor) in items)
        {
            var k = Norm(nombre);
            if (k.Length > 0) { d.TryAdd(k, valor); }
        }
        return d;
    }

    // Compara sin tildes ni mayusculas: la asignacion guarda los nombres como texto.
    internal static string Norm(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) { return ""; }
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) { sb.Append(char.ToUpperInvariant(ch)); }
        }
        return sb.ToString();
    }
}

/// <summary>Informe "Indice de Morbilidad" por mes, con sede, EPS y contrato a elegir al descargar.</summary>
public static class MorbilidadBlueprint
{
    public const string Nombre = "Indice de Morbilidad";

    public static GuardarPlantillaRequest Crear() => new(
        Nombre,
        Descripcion: "Pacientes atendidos (historia clinica cerrada) por diagnostico principal, mes a mes. Se elige sede, EPS, contrato y rango de fechas.",
        Categoria: "Morbilidad",
        Orden: 2,
        Activo: true,
        Hojas:
        [
            ReporteHojaDef.Detalle("Indice de Morbilidad", ReporteMorbilidad.EntidadKey,
                [
                    new ReporteColumnaDef(ReporteMorbilidad.CampoDiagnostico, "CIE10 principal"),
                    new ReporteColumnaDef(ReporteMorbilidad.CampoPacientes, "Px's Atendidos"),
                ],
                [
                    new ReporteFiltroDef(ReporteMorbilidad.CampoSedeId, ReporteFiltroOp.Eq, ParamClave: "sede"),
                    new ReporteFiltroDef(ReporteMorbilidad.CampoEpsId, ReporteFiltroOp.Eq, ParamClave: "eps"),
                    new ReporteFiltroDef(ReporteMorbilidad.CampoContratoId, ReporteFiltroOp.Eq, ParamClave: "contrato"),
                    new ReporteFiltroDef(ReporteMorbilidad.CampoFechaAtencion, ReporteFiltroOp.Between, ParamClave: "rango_fecha"),
                ]),
        ],
        MostrarEncabezado: false, // el informe de referencia arranca en la fila 1 con el nombre del mes
        Parametros:
        [
            new ReporteParametroDef("sede", "Sede", ReporteParametroTipo.Lista, ReporteParametroFuente.Sedes),
            new ReporteParametroDef("eps", "EPS", ReporteParametroTipo.Lista, ReporteParametroFuente.Aseguradoras),
            new ReporteParametroDef("contrato", "Contrato", ReporteParametroTipo.Lista, ReporteParametroFuente.Contratos),
            new ReporteParametroDef("rango_fecha", "Rango de fechas de atencion (vacio = a\u00f1o en curso)", ReporteParametroTipo.RangoFecha),
        ]);
}
