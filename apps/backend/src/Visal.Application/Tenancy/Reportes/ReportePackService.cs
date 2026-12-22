using System.Data;
using System.Data.Common;
using System.Globalization;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;

namespace Visal.Application.Tenancy.Reportes;

public interface IReportePackService
{
    /// <summary>
    /// Ejecuta TODAS las hojas de un pack y devuelve sus datos (columnas + filas por hoja).
    /// Cada hoja se traduce a SQL por el generador (con el filtro de tenant obligatorio) y
    /// se ejecuta parametrizada. El tenant sale del contexto, nunca de la definicion.
    /// </summary>
    Task<ReportePackResultado> EjecutarAsync(ReportePackDef pack, CancellationToken ct = default);

    /// <summary>Arma el Excel multi-hoja (una pestana por hoja) a partir del resultado.</summary>
    byte[] ExportarExcel(ReportePackResultado resultado);
}

// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class ReportePackService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IReporteSqlGenerator generador,
    IReporteCamposDinamicos dinamicos,
    // IMP-101: hojas del conjunto virtual "Atenciones (columnas del Snapshot)". Opcional para
    // los hosts/tests que solo usan el modelo semantico.
    IReporteAtencionesFuente? atenciones = null,
    IReporteMorbilidadFuente? morbilidad = null,
    IReporteServiciosPrestadosFuente? serviciosPrestados = null) : IReportePackService
{
    // Tope de lectura por hoja (ademas del LIMIT que ya pone el generador).
    private const int MaxFilasPorHoja = 50000;

    public async Task<ReportePackResultado> EjecutarAsync(ReportePackDef pack, CancellationToken ct = default)
    {
        if (tenant.TenantId is not Guid tid)
        {
            throw new InvalidOperationException("Sin tenant activo.");
        }

        // Precarga los campos dinamicos del tenant: el generador (sincrono) los lee del cache
        // al resolver refs de paciente que no estan en el catalogo estatico.
        await dinamicos.CargarAsync(ct);

        using var db = dbFactory.Create();

        // Conexion DEDICADA (no la del DbContext scoped): el lector crudo mantiene la
        // conexion ocupada mientras transmite filas; reusar la del DbContext chocaria
        // con otras operaciones EF del mismo circuito Blazor.
        var ctx = (DbContext)db;
        var connString = ctx.Database.GetConnectionString()
            ?? throw new InvalidOperationException("No hay cadena de conexion configurada.");
        var factory = DbProviderFactories.GetFactory(ctx.Database.GetDbConnection());
        await using var conn = factory.CreateConnection()
            ?? throw new InvalidOperationException("No se pudo crear la conexion para ejecutar el reporte.");
        conn.ConnectionString = connString;
        await conn.OpenAsync(ct);

        var hojas = new List<ReporteHojaResultado>(pack.Hojas.Count);
        foreach (var hoja in pack.Hojas)
        {
            // IMP-101: el conjunto de atenciones no es SQL; lo arma el motor del Snapshot.
            if (string.Equals(hoja.EntidadKey, ReporteAtenciones.EntidadKey, StringComparison.OrdinalIgnoreCase))
            {
                if (atenciones is null)
                {
                    throw new InvalidOperationException("El conjunto de atenciones no esta disponible en este entorno.");
                }
                var resAt = await atenciones.EjecutarAsync(hoja, MaxFilasPorHoja, ct);
                hojas.Add(resAt with { Formatos = hoja.Columnas.Select(c => FormatoExcel(c.Formato)).ToList() });
                continue;
            }
            if (ReporteMorbilidad.Es(hoja.EntidadKey))
            {
                if (morbilidad is null)
                {
                    throw new InvalidOperationException("El indice de morbilidad no esta disponible en este entorno.");
                }
                hojas.Add(await morbilidad.EjecutarAsync(hoja, ct));
                continue;
            }
            if (ReporteServiciosPrestados.Es(hoja.EntidadKey))
            {
                if (serviciosPrestados is null)
                {
                    throw new InvalidOperationException("El reporte de servicios prestados no esta disponible en este entorno.");
                }
                hojas.Add(await serviciosPrestados.EjecutarAsync(hoja, ct));
                continue;
            }
            var consulta = generador.Generar(hoja);
            var resultado = await EjecutarHojaAsync(conn, hoja.Nombre, consulta, tid, ct);
            // Matriz fiel de encuesta (hoja 5 del Censo): reshape dedicado sobre las filas crudas.
            if (hoja.Matriz is not null)
            {
                resultado = ReporteMatrizEncuesta.Aplicar(hoja, resultado);
            }
            // Pivote (Ola 3b): reshape puro del resultado agregado "largo" a matriz.
            else if (hoja.Pivote is not null)
            {
                resultado = ReportePivote.Aplicar(hoja, resultado);
            }
            // Formato por columna: solo en detalle, alineado 1:1 al orden de salida.
            else if (hoja.Modo == ReporteHojaModo.Detalle)
            {
                resultado = resultado with { Formatos = hoja.Columnas.Select(c => FormatoExcel(c.Formato)).ToList() };
            }
            hojas.Add(resultado);
        }
        return new ReportePackResultado(pack.Nombre, hojas);
    }

    private static async Task<ReporteHojaResultado> EjecutarHojaAsync(
        DbConnection conn, string nombre, ReporteSqlConsulta consulta, Guid tid, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = consulta.Sql;
        cmd.CommandType = CommandType.Text;
        cmd.CommandTimeout = 60;

        // Tenant: lo liga el ejecutor (no la definicion del reporte). Declarar DbType
        // explicito evita que Postgres falle al inferir el tipo del parametro.
        AddParam(cmd, "_tenantId", tid, DbType.Guid);
        foreach (var p in consulta.Parametros)
        {
            AddParam(cmd, p.Name, p.Value ?? DBNull.Value, p.Type);
        }

        var filas = new List<IReadOnlyList<object?>>();
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
        {
            var row = new object?[rd.FieldCount];
            for (var i = 0; i < rd.FieldCount; i++)
            {
                var v = rd.GetValue(i);
                row[i] = v is DBNull ? null : v;
            }
            filas.Add(row);
            if (filas.Count >= MaxFilasPorHoja) { break; }
        }
        return new ReporteHojaResultado(nombre, consulta.Columnas, filas);
    }

    private static void AddParam(DbCommand cmd, string name, object value, DbType type)
    {
        var p = cmd.CreateParameter();
        p.ParameterName = name;
        p.DbType = type;
        p.Value = value;
        cmd.Parameters.Add(p);
    }

    // ================= Excel multi-hoja =================

    public byte[] ExportarExcel(ReportePackResultado resultado)
    {
        using var wb = new XLWorkbook();
        var usados = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hoja in resultado.Hojas)
        {
            var ws = wb.Worksheets.Add(NombreHojaUnico(hoja.Nombre, usados));
            var anchoTabla = Math.Max(1, hoja.Columnas.Count);

            // Cabecera institucional (Ola 3): ocupa unas filas arriba; la tabla empieza abajo.
            var filaHeader = EscribirEncabezado(ws, resultado.Encabezado, hoja.Nombre, anchoTabla);

            if (hoja.BloquesPorMes)
            {
                EscribirBloquesPorMes(ws, hoja, filaHeader);
                continue;
            }

            // Cabecera de grupo (nivel 1, fusionada) para hojas tipo matriz: va una fila arriba
            // de los nombres de columna y empuja la tabla un renglon hacia abajo.
            if (hoja.GruposColumna is { Count: > 0 } grupos)
            {
                var col = 1;
                foreach (var g in grupos)
                {
                    var span = Math.Max(1, g.Span);
                    ws.Cell(filaHeader, col).Value = g.Titulo;
                    ws.Cell(filaHeader, col).Style.Font.Bold = true;
                    ws.Cell(filaHeader, col).Style.Fill.BackgroundColor = XLColor.LightGray;
                    ws.Cell(filaHeader, col).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                    if (span > 1) { ws.Range(filaHeader, col, filaHeader, col + span - 1).Merge(); }
                    col += span;
                }
                filaHeader++; // los nombres de columna bajan una fila.
            }

            for (var c = 0; c < hoja.Columnas.Count; c++)
            {
                ws.Cell(filaHeader, c + 1).Value = hoja.Columnas[c];
                ws.Cell(filaHeader, c + 1).Style.Font.Bold = true;
                ws.Cell(filaHeader, c + 1).Style.Fill.BackgroundColor = XLColor.LightGray;
            }
            for (var r = 0; r < hoja.Filas.Count; r++)
            {
                var row = hoja.Filas[r];
                for (var c = 0; c < hoja.Columnas.Count; c++)
                {
                    var v = c < row.Count ? row[c] : null;
                    ws.Cell(filaHeader + 1 + r, c + 1).Value = ToCell(v);
                }
            }
            // Formato de celda por columna (el que eligio el usuario en el constructor).
            if (hoja.Formatos is { } fmts && hoja.Filas.Count > 0)
            {
                for (var c = 0; c < hoja.Columnas.Count; c++)
                {
                    var fmt = c < fmts.Count ? fmts[c] : null;
                    if (!string.IsNullOrEmpty(fmt))
                    {
                        ws.Range(filaHeader + 1, c + 1, filaHeader + hoja.Filas.Count, c + 1)
                          .Style.NumberFormat.Format = fmt;
                    }
                }
            }
            if (hoja.ConFilaTotal && hoja.Filas.Count > 0)
            {
                var total = ws.Range(filaHeader + hoja.Filas.Count, 1, filaHeader + hoja.Filas.Count, anchoTabla).Style;
                total.Font.Bold = true;
                total.Fill.BackgroundColor = XLColor.LightGray;
                ws.SheetView.Freeze(filaHeader, 1);
            }
            ws.Columns().AdjustToContents();
        }
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    // Diseno del informe de morbilidad: titulo del mes (Arial 14), una fila libre, los encabezados y
    // los datos; una columna de separacion entre meses, sin cuadricula ni colores.
    private static void EscribirBloquesPorMes(IXLWorksheet ws, ReporteHojaResultado hoja, int fila0)
    {
        ws.Style.Font.FontName = "Arial";
        ws.Style.Font.FontSize = 10;
        ws.ShowGridLines = false;
        ws.ColumnWidth = 12.7;

        var col = 1;
        foreach (var g in hoja.GruposColumna ?? [])
        {
            if (!string.IsNullOrEmpty(g.Titulo))
            {
                ws.Column(col).Width = 38.2;
                ws.Column(col + 1).Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                var t = ws.Cell(fila0, col);
                t.Value = g.Titulo;
                t.Style.Font.Bold = true;
                t.Style.Font.FontSize = 14;
            }
            col += Math.Max(1, g.Span);
        }

        var filaHeader = fila0 + 2;
        for (var c = 0; c < hoja.Columnas.Count; c++)
        {
            if (hoja.Columnas[c].Length == 0) { continue; }
            var h = ws.Cell(filaHeader, c + 1);
            h.Value = hoja.Columnas[c];
            h.Style.Font.Bold = true;
            h.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
            h.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            h.Style.Alignment.WrapText = true;
        }
        for (var r = 0; r < hoja.Filas.Count; r++)
        {
            for (var c = 0; c < hoja.Filas[r].Count; c++)
            {
                if (hoja.Filas[r][c] is { } v) { ws.Cell(filaHeader + 1 + r, c + 1).Value = ToCell(v); }
            }
        }
        ws.SheetView.FreezeRows(filaHeader);
    }

    // IMP-82: las columnas timestamptz llegan del lector como DateTime UTC (o DateTimeOffset).
    // Se escriben en hora de pared de Colombia (-05 fija, sin DST), igual que las partes derivadas
    // (hora 24H, minutos, mes) que ya calcula el SQL con America/Bogota. Antes salian en UTC
    // (+5 h) y las de despues de las 7 p.m. caian al dia siguiente. Las fechas sin zona
    // (timestamp/date) se respetan tal cual.
    private static readonly TimeSpan OffsetColombia = TimeSpan.FromHours(-5);

    public static XLCellValue ToCell(object? v) => v switch
    {
        null => XLCellValue.FromObject(null),
        DateTime dt when dt.Kind == DateTimeKind.Utc => FechaCell(HoraColombia(new DateTimeOffset(dt))),
        DateTime dt => FechaCell(dt),
        DateTimeOffset dto => FechaCell(HoraColombia(dto)),
        DateOnly d => FechaCell(d.ToDateTime(TimeOnly.MinValue)),
        // Los booleanos del pack son conceptos Si/No para lectura humana (Ingreso, Activo,
        // Habilitado): se escriben como texto "Si"/"No", no como VERDADERO/FALSO nativo de Excel.
        bool b => XLCellValue.FromObject(b ? "Si" : "No"),
        int i => XLCellValue.FromObject(i),
        long l => XLCellValue.FromObject(l),
        short s => XLCellValue.FromObject(s),
        decimal m => XLCellValue.FromObject(m),
        double d2 => XLCellValue.FromObject(d2),
        float f => XLCellValue.FromObject(f),
        _ => XLCellValue.FromObject(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "")
    };

    // Excel/OLE Automation solo admite fechas entre 1900 y 9999. Un valor fuera de ese
    // rango (p.ej. una fila con 0001-01-01 en vez de NULL, o un DateTimeOffset por defecto)
    // hace que ClosedXML lance "Not a legal OleAut date." al guardar y rompe TODO el archivo.
    // Para esos casos degradamos a celda vacia en vez de reventar la descarga.
    // Valores por defecto (MinValue) no se pueden desplazar -5 h: se dejan para que FechaCell los vacie.
    private static DateTime HoraColombia(DateTimeOffset dto)
        => dto.UtcDateTime.Year < 1900 ? dto.UtcDateTime : dto.ToOffset(OffsetColombia).DateTime;

    private static XLCellValue FechaCell(DateTime dt)
        => dt.Year is >= 1900 and <= 9999 ? XLCellValue.FromObject(dt) : XLCellValue.FromObject(null);

    // Traduce el formato elegido en el constructor a un formato de celda de ClosedXML.
    // Porcentaje usa "%" literal (no multiplica x100): el dato ya viene como porcentaje.
    private static string? FormatoExcel(ReporteColumnaFormato f) => f switch
    {
        ReporteColumnaFormato.Texto => "@",
        ReporteColumnaFormato.Entero => "#,##0",
        ReporteColumnaFormato.Decimal => "#,##0.00",
        ReporteColumnaFormato.Moneda => "\"$\"#,##0",
        ReporteColumnaFormato.Porcentaje => "0.0\"%\"",
        ReporteColumnaFormato.Fecha => "dd/mm/yyyy",
        ReporteColumnaFormato.FechaHora => "dd/mm/yyyy hh:mm",
        _ => null
    };

    // Pinta la cabecera institucional arriba de la hoja y devuelve la fila donde va el
    // encabezado de la TABLA (1 si no hay cabecera). Agencia + titulo/subtitulo + linea de
    // control documental (Codigo / Version / Fecha de generacion).
    private static int EscribirEncabezado(IXLWorksheet ws, ReporteEncabezado? enc, string nombreHoja, int ancho)
    {
        if (enc is null) { return 1; }

        void Merge(int fila)
        {
            if (ancho > 1) { ws.Range(fila, 1, fila, ancho).Merge(); }
        }

        ws.Cell(1, 1).Value = enc.Agencia;
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(1, 1).Style.Font.FontSize = 14;
        Merge(1);

        var titulo = string.IsNullOrWhiteSpace(enc.Subtitulo) ? enc.Titulo : $"{enc.Titulo} - {enc.Subtitulo}";
        ws.Cell(2, 1).Value = $"{titulo}  |  {nombreHoja}";
        ws.Cell(2, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Style.Font.FontSize = 11;
        Merge(2);

        var partes = new List<string>();
        if (!string.IsNullOrWhiteSpace(enc.Codigo)) { partes.Add($"Codigo: {enc.Codigo}"); }
        if (!string.IsNullOrWhiteSpace(enc.Version)) { partes.Add($"Version: {enc.Version}"); }
        partes.Add($"Fecha de generacion: {enc.FechaGeneracion:dd/MM/yyyy HH:mm}");
        ws.Cell(3, 1).Value = string.Join("    ", partes);
        ws.Cell(3, 1).Style.Font.Italic = true;
        ws.Cell(3, 1).Style.Font.FontSize = 9;
        ws.Cell(3, 1).Style.Font.FontColor = XLColor.Gray;
        Merge(3);

        // Fila 4 en blanco; la tabla arranca en la 5.
        return 5;
    }

    // Nombre de pestana valido para Excel: sin caracteres prohibidos, max 31 chars, unico.
    private static string NombreHojaUnico(string nombre, HashSet<string> usados)
    {
        var limpio = new string((nombre ?? "Hoja")
            .Select(c => c is ':' or '\\' or '/' or '?' or '*' or '[' or ']' ? ' ' : c).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(limpio)) { limpio = "Hoja"; }
        if (limpio.Length > 31) { limpio = limpio[..31]; }

        var candidato = limpio;
        var n = 2;
        while (usados.Contains(candidato))
        {
            var sufijo = $" ({n++})";
            var baseLen = Math.Min(limpio.Length, 31 - sufijo.Length);
            candidato = limpio[..baseLen] + sufijo;
        }
        usados.Add(candidato);
        return candidato;
    }
}
