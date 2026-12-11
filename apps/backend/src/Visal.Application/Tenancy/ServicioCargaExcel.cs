using System.Globalization;
using ClosedXML.Excel;

namespace Visal.Application.Tenancy;

/// <summary>IMP-118: Excel de la carga de servicios de un contrato (plantilla, servicios actuales y lectura).</summary>
public static class ServicioCargaExcel
{
    /// <summary>Columna que identifica el servicio. Solo viene en "Descargar servicios actuales".</summary>
    public const string ColId = "ID_SERVICIO";

    private static readonly (string Cabecera, string Significado, string Ejemplo, Func<ServicioDto, object?> Valor)[] Columnas =
    [
        ("CONTRATO", "Codigo del contrato (informativo, no se importa).", "NAC-006-25-PGP", _ => null),
        ("SEDE", "Sede o sucursal del servicio. Opcional.", "IBAGUE", s => s.Sede),
        ("HISTORIA", "Codigo del formato de historia clinica (HC-FO-XX). Conecta este servicio con la HC que se abre al atenderlo.", "HC-FO-08", s => s.Historia),
        ("PAQUETE", "Codigo del paquete al que pertenece el servicio (ver /cfg-paquetes). Opcional: dejalo vacio si el servicio no esta agrupado en ningun paquete.", "E890167", s => s.PaqueteCodigo),
        ("CODIGO_SERVICIO", "Codigo CUPS o interno del servicio.", "890201", s => s.CodigoServicio),
        ("CODIGO_INTERNO", "Codigo interno de la aseguradora. Opcional.", "S001", s => s.CodigoInterno),
        ("DESCRIPCION", "Descripcion del servicio que aparecera en el listado.", "HC-FO-08 FORMATO HC GENERAL VERSION 02", s => s.Descripcion),
        ("TARIFA", "Valor unitario en pesos (solo numero, sin separadores).", "65000", s => s.Tarifa),
        ("MODULO", "Modulo operativo: CONSULTA / TERAPIA / ENFERMERIA / EQUIPOS / INSUMOS.", "CONSULTA", s => s.Modulo),
        ("TIPO ARCHIVO", "Tipo de archivo RIPS del servicio (AC/AP/AT/AM). Dejar vacio para heredar del Modulo definido en /config/tipos-servicio; llenar solo si el servicio requiere un archivo distinto al default.", "AC", s => s.TipoArchivoRips),
        ("MODALIDAD", "Modalidad de atencion en texto (ambulatoria, domiciliaria, etc.). Opcional.", "DOMICILIARIA", s => s.Modalidad),
        ("COD MODALIDAD ATENCION", "Codigo Res 202/2021 modalidadAtencion (01 Intramural, 02 Extramural, 03 Extramural domiciliaria).", "03", s => s.ModalidadFacturacion),
        ("COD GRUPO SERVICIO", "Codigo Res 202/2021 grupoServicios (2 digitos).", "01", s => s.GrupoServicioFacturacion),
        ("COD SERVICIO", "Codigo Res 202/2021 codServicio (obligatorio para archivo AC).", "740", s => s.ServicioFacturacion),
        ("COD FINALIDAD", "Codigo Res 202/2021 finalidadTecnologiaSalud (2 digitos).", "44", s => s.Finalidad),
        ("COD OTRO SERVICIO", "Codigo Res 202/2021 codOtroServicio. Opcional.", "", s => s.CodOtroServicio),
        ("ESPECIALIDAD", "Especialidad medica si aplica. Opcional.", "GENERAL", s => s.Especialidad),
        ("CLASIFICACION", "Clasificacion interna. Opcional.", "", s => s.Clasificacion),
        ("OBSERVACIONES", "Notas libres. Opcional.", "", s => s.Observaciones),
    ];

    /// <summary>Plantilla para el modo Agregar.</summary>
    public static byte[] Plantilla() => Armar(null, "", "Borra la fila de ejemplo de la hoja 'Servicios' antes de importar. "
        + "El campo HISTORIA es el unico que conecta el servicio con un formato de HC; "
        + "si lo dejas vacio el servicio se podra asignar pero no abrira HC automaticamente.");

    /// <summary>Servicios actuales del contrato, cada uno con su identificador, para el modo Actualizar.</summary>
    public static byte[] Exportar(IReadOnlyList<ServicioDto> servicios, string codigoContrato) => Armar(servicios, codigoContrato,
        $"No cambies la columna {ColId}: es la que dice cual servicio se actualiza. Una celda vacia NO borra el dato, lo deja como esta. "
        + "Puedes borrar las filas que no vayas a cambiar.");

    private static byte[] Armar(IReadOnlyList<ServicioDto>? servicios, string codigoContrato, string nota)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Servicios");
        var desde = servicios is null ? 1 : 2;
        if (servicios is not null) { ws.Cell(1, 1).Value = ColId; }
        for (var i = 0; i < Columnas.Length; i++)
        {
            ws.Cell(1, i + desde).Value = Columnas[i].Cabecera;
            if (servicios is null) { Texto(ws.Cell(2, i + 1), Columnas[i].Ejemplo); }
        }
        for (var f = 0; f < (servicios?.Count ?? 0); f++)
        {
            var s = servicios![f];
            Texto(ws.Cell(f + 2, 1), s.Id.ToString());
            for (var i = 0; i < Columnas.Length; i++)
            {
                var celda = ws.Cell(f + 2, i + desde);
                var v = i == 0 ? codigoContrato : Columnas[i].Valor(s);
                if (v is decimal d) { celda.Value = d; }
                else if (v is string t && t.Length > 0) { Texto(celda, t); }
            }
        }
        ws.Row(1).Style.Font.Bold = true;
        ws.Row(1).Style.Fill.BackgroundColor = XLColor.LightGray;
        ws.Columns().AdjustToContents(1, Math.Min(60, (servicios?.Count ?? 1) + 1), 8, 60);
        ws.SheetView.FreezeRows(1);
        if (servicios is not null) { ws.Column(1).Style.Font.FontColor = XLColor.Gray; }

        var ayuda = wb.Worksheets.Add("Instrucciones");
        ayuda.Cell(1, 1).Value = "Columna";
        ayuda.Cell(1, 2).Value = "Significado";
        ayuda.Row(1).Style.Font.Bold = true;
        ayuda.Row(1).Style.Fill.BackgroundColor = XLColor.LightGray;
        for (var i = 0; i < Columnas.Length; i++)
        {
            ayuda.Cell(i + 2, 1).Value = Columnas[i].Cabecera;
            ayuda.Cell(i + 2, 2).Value = Columnas[i].Significado;
        }
        ayuda.Column(1).Width = 26;
        ayuda.Column(2).Width = 90;
        ayuda.Cell(Columnas.Length + 4, 1).Value = "NOTA:";
        ayuda.Cell(Columnas.Length + 4, 1).Style.Font.Bold = true;
        ayuda.Cell(Columnas.Length + 4, 2).Value = nota;

        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>Texto explicito: si no, Excel convierte "03" en 3 cuando el usuario edita la celda.</summary>
    private static void Texto(IXLCell celda, string valor)
    {
        celda.Style.NumberFormat.Format = "@";
        celda.Value = valor;
    }

    /// <summary>Lee la primera hoja. Lanza InvalidOperationException si no parece el archivo de servicios.</summary>
    public static IReadOnlyList<ServicioImportRow> Leer(Stream archivo)
    {
        using var wb = new XLWorkbook(archivo);
        var ws = wb.Worksheet(1);
        var mapa = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in ws.Row(1).CellsUsed()) { mapa[c.GetString().Trim()] = c.Address.ColumnNumber; }
        if (!mapa.ContainsKey("CODIGO_SERVICIO") && !mapa.ContainsKey(ColId))
        {
            throw new InvalidOperationException("El archivo no tiene la columna CODIGO_SERVICIO. Usa la plantilla o descarga los servicios actuales.");
        }

        var filas = new List<ServicioImportRow>();
        var ultima = ws.LastRowUsed()?.RowNumber() ?? 1;
        for (var i = 2; i <= ultima; i++)
        {
            var r = ws.Row(i);
            string? Col(params string[] nombres)
            {
                foreach (var n in nombres)
                {
                    if (mapa.TryGetValue(n, out var ci) && r.Cell(ci).GetString().Trim() is { Length: > 0 } v) { return v; }
                }
                return null;
            }
            decimal? tarifa = null;
            string? tarifaInvalida = null;
            if (mapa.TryGetValue("TARIFA", out var ct))
            {
                var celda = r.Cell(ct);
                if (celda.Value.IsNumber) { tarifa = Math.Round((decimal)celda.Value.GetNumber(), 2); }
                else if (celda.GetString().Trim() is { Length: > 0 } t)
                {
                    tarifa = ParseTarifa(t);
                    if (tarifa is null) { tarifaInvalida = t; }
                }
                if (tarifa is < 0 or >= 1_000_000_000_000m) { tarifaInvalida = celda.GetString().Trim(); tarifa = null; }
            }
            filas.Add(new ServicioImportRow(
                Col("CONTRATO"), Col("SEDE"), Col("HISTORIA"), Col("PAQUETE"), Col("CODIGO_SERVICIO"), Col("CODIGO_INTERNO"),
                Col("DESCRIPCION"), tarifa, Col("MODULO"), Col("ESPECIALIDAD"), Col("MODALIDAD"), Col("CLASIFICACION"), Col("OBSERVACIONES"),
                Finalidad: Col("COD FINALIDAD", "FINALIDAD"),
                CodOtroServicio: Col("COD OTRO SERVICIO", "OTRO SERVICIO"),
                ModalidadFacturacion: Col("COD MODALIDAD ATENCION", "MODALIDAD FACT", "MODALIDAD FACT."),
                GrupoServicioFacturacion: Col("COD GRUPO SERVICIO", "GRUPO SERVICIO FACT", "GRUPO SERVICIO FACT."),
                ServicioFacturacion: Col("COD SERVICIO", "SERVICIO FACTURACION"),
                TipoArchivoRips: Col("TIPO ARCHIVO", "TIPO_ARCHIVO", "TIPO ARCHIVO RIPS"),
                IdServicio: Col(ColId), Fila: i, TarifaInvalida: tarifaInvalida));
        }
        return filas;
    }

    /// <summary>
    /// Tarifa escrita como texto, en formato colombiano o ingles: "$ 1.234.567", "318.994", "318994,50", "65,000.00".
    /// Un solo separador seguido de 3 digitos es de miles. Null si no es un numero.
    /// </summary>
    public static decimal? ParseTarifa(string texto)
    {
        var t = new string(texto.Where(c => !char.IsWhiteSpace(c) && c != '$').ToArray());
        if (t.StartsWith("COP", StringComparison.OrdinalIgnoreCase)) { t = t[3..]; }
        var ultimo = t.LastIndexOfAny(['.', ',']);
        if (ultimo >= 0)
        {
            var sep = t[ultimo];
            var hayOtro = t.Contains(sep == '.' ? ',' : '.');
            var repetido = t.IndexOf(sep) != ultimo;
            var decimales = t.Length - ultimo - 1;
            var esMiles = repetido || (!hayOtro && decimales == 3);
            var entero = (esMiles ? t : t[..ultimo]).Replace(".", "").Replace(",", "");
            t = esMiles ? entero : entero + "." + t[(ultimo + 1)..];
        }
        return decimal.TryParse(t, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? d : null;
    }
}
