using Microsoft.EntityFrameworkCore;
using Visal.Application.Facturacion;
using Visal.Domain.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Mcp;

/// <summary>
/// IMP-146: herramientas de Snapshots de facturacion (permiso "facturacion.snapshots"). Escriben SOLO sobre la copia
/// del snapshot y SOLO en estado Vigente (lo valida el servicio). Consultan HC, asignaciones y tarifas sin cambiarlas.
/// </summary>
public sealed partial class VisalMcpToolset
{
    private const string ArgSnapshot = "\"snapshot\":{\"type\":\"string\",\"description\":\"Id del snapshot (listar_snapshots)\"}";

    private IEnumerable<Herramienta> HerramientasSnapshots()
    {
        yield return new Herramienta(new McpToolSpec("listar_snapshots",
            "Lista snapshots de facturacion por estado (Vigente por defecto; tambien Archivado o Facturado, solo lectura).",
            """{"type":"object","properties":{"estado":{"type":"string","enum":["Vigente","Archivado","Facturado"]},"buscar":{"type":"string","description":"Texto en el nombre o la aseguradora"},"limite":{"type":"integer"}}}""",
            ReadOnly: true), PermisoSnapshots, ListarSnapshotsAsync);

        yield return new Herramienta(new McpToolSpec("ver_snapshot",
            "Metadata del snapshot (estado, aseguradora, filtros, total de filas) y la lista EXACTA de columnas que se pueden consultar o editar.",
            "{\"type\":\"object\",\"properties\":{" + ArgSnapshot + "},\"required\":[\"snapshot\"]}",
            ReadOnly: true), PermisoSnapshots, VerSnapshotAsync);

        yield return new Herramienta(new McpToolSpec("listar_filas",
            "Filas del snapshot paginadas (max 200 por pagina). Cada fila trae __filaId (para editar) y __numeroFila. Filtros por columna: operador contiene (por defecto), igual, distinto, vacio, no_vacio, mayor, menor.",
            "{\"type\":\"object\",\"properties\":{" + ArgSnapshot + ",\"pagina\":{\"type\":\"integer\"},\"tamano\":{\"type\":\"integer\"},\"buscar\":{\"type\":\"string\"},\"filtros\":{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"columna\":{\"type\":\"string\"},\"valor\":{\"type\":\"string\"},\"operador\":{\"type\":\"string\"}}}},\"orden\":{\"type\":\"string\",\"description\":\"Columna para ordenar\"},\"desc\":{\"type\":\"boolean\"}},\"required\":[\"snapshot\"]}",
            ReadOnly: true), PermisoSnapshots, ListarFilasAsync);

        yield return new Herramienta(new McpToolSpec("editar_celda",
            "Cambia el valor de UNA celda (precio, fecha, servicio, autorizacion, etc.) de una fila de un snapshot Vigente. Queda en la traza con valor antes/despues y motivo. Numeros con punto decimal y sin separador de miles. Si cambias 'Valor Unitario' revisa tambien 'Valor Total'. No cambia la HC, la asignacion ni la tarifa del contrato.",
            "{\"type\":\"object\",\"properties\":{" + ArgSnapshot + ",\"fila_id\":{\"type\":\"string\",\"description\":\"__filaId de listar_filas\"},\"columna\":{\"type\":\"string\"},\"valor\":{\"type\":[\"string\",\"number\",\"null\"],\"description\":\"null o vacio limpia la celda\"}," + ArgMotivo + "},\"required\":[\"snapshot\",\"fila_id\",\"columna\",\"motivo\"]}",
            ReadOnly: false), PermisoSnapshots, EditarCeldaAsync);

        yield return new Herramienta(new McpToolSpec("editar_columna_en_lote",
            "Pone el MISMO valor en una columna de TODAS las filas de un snapshot Vigente. Exige confirmar_total_filas igual al total actual del snapshot (para no hacerlo por error).",
            "{\"type\":\"object\",\"properties\":{" + ArgSnapshot + ",\"columna\":{\"type\":\"string\"},\"valor\":{\"type\":[\"string\",\"number\",\"null\"]},\"confirmar_total_filas\":{\"type\":\"integer\"}," + ArgMotivo + "},\"required\":[\"snapshot\",\"columna\",\"confirmar_total_filas\",\"motivo\"]}",
            ReadOnly: false, Destructive: true), PermisoSnapshots, EditarColumnaEnLoteAsync);

        yield return new Herramienta(new McpToolSpec("agregar_filas",
            "Agrega filas a un snapshot Vigente desde historias clinicas (HC-000123) o asignaciones (AS-000045). El sistema arma cada fila con las mismas reglas del snapshot (EPS, contrato, revision, paquetes). Omite las HC que ya tienen fila salvo permitir_duplicadas; explica por que se omitio cada una.",
            "{\"type\":\"object\",\"properties\":{" + ArgSnapshot + ",\"historias\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"asignaciones\":{\"type\":\"array\",\"items\":{\"type\":\"string\"}},\"permitir_duplicadas\":{\"type\":\"boolean\"}," + ArgMotivo + "},\"required\":[\"snapshot\",\"motivo\"]}",
            ReadOnly: false), PermisoSnapshots, AgregarFilasAsync);

        yield return new Herramienta(new McpToolSpec("quitar_fila",
            "Quita una fila de un snapshot Vigente. Exige motivo (minimo 10 caracteres). La fila completa queda en la traza y en la auditoria.",
            "{\"type\":\"object\",\"properties\":{" + ArgSnapshot + ",\"fila_id\":{\"type\":\"string\"}," + ArgMotivo + "},\"required\":[\"snapshot\",\"fila_id\",\"motivo\"]}",
            ReadOnly: false, Destructive: true), PermisoSnapshots, QuitarFilaAsync);

        yield return new Herramienta(new McpToolSpec("listar_cambios",
            "Traza de cambios manuales del snapshot (celdas, filas agregadas y quitadas), mas reciente primero.",
            "{\"type\":\"object\",\"properties\":{" + ArgSnapshot + ",\"limite\":{\"type\":\"integer\"}},\"required\":[\"snapshot\"]}",
            ReadOnly: true), PermisoSnapshots, ListarCambiosAsync);

        yield return new Herramienta(new McpToolSpec("consultar_historia",
            "Datos administrativos de una historia clinica (no su contenido clinico): estado, fechas de apertura/atencion/cierre, formato, profesional, paciente, RIPS y la asignacion con la que se presto (servicio, CUPS, contrato, autorizacion, pago).",
            """{"type":"object","properties":{"historia":{"type":"string","description":"HC-000123, el numero o el id"}},"required":["historia"]}""",
            ReadOnly: true), PermisoSnapshots, ConsultarHistoriaAsync);

        yield return new Herramienta(new McpToolSpec("consultar_asignacion",
            "Datos de una asignacion (AS-000045): paciente, servicio, CUPS, contrato, aseguradora, autorizacion, fechas, pago y las historias que salieron de ella.",
            """{"type":"object","properties":{"asignacion":{"type":"string","description":"AS-000045, el numero o el id"}},"required":["asignacion"]}""",
            ReadOnly: true), PermisoSnapshots, ConsultarAsignacionAsync);

        yield return new Herramienta(new McpToolSpec("buscar_tarifas",
            "Busca servicios contratados y su tarifa pactada (solo lectura) por codigo CUPS, codigo interno o descripcion, opcionalmente por contrato o aseguradora.",
            """{"type":"object","properties":{"servicio":{"type":"string"},"contrato":{"type":"string","description":"Codigo del contrato"},"aseguradora":{"type":"string","description":"Texto del nombre de la aseguradora"},"limite":{"type":"integer"}},"required":["servicio"]}""",
            ReadOnly: true), PermisoSnapshots, BuscarTarifasAsync);
    }

    // ---------------------------------------------------------------------------------------------

    private async Task<McpToolResult> ListarSnapshotsAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var estado = a.Texto("estado") is string e
            ? (Enum.TryParse<EstadoSnapshot>(e, true, out var es) && es is EstadoSnapshot.Vigente or EstadoSnapshot.Archivado or EstadoSnapshot.Facturado
                ? es : throw new ArgumentException("estado debe ser Vigente, Archivado o Facturado."))
            : EstadoSnapshot.Vigente;
        var buscar = a.Texto("buscar");
        var limite = Math.Clamp(a.Entero("limite") ?? 50, 1, 300);
        var lista = (await snapshots.ListarAsync(estado, null, null, ct))
            .Where(s => buscar is null || s.Nombre.Contains(buscar, StringComparison.OrdinalIgnoreCase)
                || (s.AseguradoraNombre?.Contains(buscar, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderByDescending(s => s.FechaEjecucionInicio)
            .Take(limite)
            .Select(s => new { s.Id, s.Nombre, estado = s.Estado.ToString(), aseguradora = s.AseguradoraNombre, sede = s.SedeNombre, filas = s.TotalFilas, creado = s.FechaEjecucionInicio, creado_por = s.CreadoPorNombre })
            .ToList();
        return Ok(new { estado = estado.ToString(), editable = estado == EstadoSnapshot.Vigente, total = lista.Count, snapshots = lista });
    }

    private async Task<McpToolResult> VerSnapshotAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var d = await SnapshotAsync(a, ct);
        var m = d.Metadata;
        return Ok(new
        {
            m.Id, m.Nombre, estado = m.Estado.ToString(), editable = m.Estado == EstadoSnapshot.Vigente,
            aseguradora = m.AseguradoraNombre, sede = m.SedeDetalle ?? m.SedeNombre, filas = m.TotalFilas,
            creado = m.FechaEjecucionInicio, creado_por = d.CreadoPorNombre, filtros = d.FiltrosJson,
            columnas = d.Columnas
        });
    }

    private async Task<McpToolResult> ListarFilasAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var d = await SnapshotAsync(a, ct);
        var filtros = new List<FiltroColumna>();
        if (a.Nodo("filtros") is System.Text.Json.Nodes.JsonArray arr)
        {
            foreach (var x in arr.OfType<System.Text.Json.Nodes.JsonObject>())
            {
                var col = x["columna"]?.ToString();
                if (string.IsNullOrWhiteSpace(col)) { continue; }
                ColumnaValida(d, col);
                filtros.Add(new FiltroColumna(col, x["valor"]?.ToString() ?? "", x["operador"]?.ToString()));
            }
        }
        var orden = a.Texto("orden");
        if (orden is not null) { ColumnaValida(d, orden); }
        var r = await snapshots.ListarFilasAsync(d.Metadata.Id, a.Entero("pagina") ?? 1, Math.Clamp(a.Entero("tamano") ?? 50, 1, 200),
            orden, a.Bool("desc") ?? false, a.Texto("buscar"), filtros, null, null, ct);
        return Ok(new { total = r.Total, pagina = r.Pagina, tamano = r.TamanoPagina, filas = r.Items });
    }

    private async Task<McpToolResult> EditarCeldaAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var d = await SnapshotAsync(a, ct);
        var motivo = a.Motivo();
        var columna = a.TextoObligatorio("columna");
        ColumnaValida(d, columna);
        var filaId = a.GuidObligatorio("fila_id");
        var valor = a.Texto("valor");
        var cambio = await snapshots.ActualizarValorCeldaAsync(d.Metadata.Id, filaId, columna, valor, actor.PlatformUserId, motivo, ct);
        return Ok(new { ok = true, cambio, mensaje = cambio ? "Celda actualizada." : "La celda ya tenia ese valor; no se registro cambio." },
            despues: new { snapshot = d.Metadata.Nombre, fila = filaId, columna, valor, motivo });
    }

    private async Task<McpToolResult> EditarColumnaEnLoteAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var d = await SnapshotAsync(a, ct);
        var motivo = a.Motivo();
        var columna = a.TextoObligatorio("columna");
        ColumnaValida(d, columna);
        if (a.Entero("confirmar_total_filas") != d.Metadata.TotalFilas)
        {
            throw new ArgumentException($"confirmar_total_filas debe ser {d.Metadata.TotalFilas} (total actual del snapshot).");
        }
        var n = await snapshots.ActualizarColumnaEnLoteAsync(d.Metadata.Id, columna, a.Texto("valor"), actor.PlatformUserId, motivo, ct);
        return Ok(new { ok = true, filas_cambiadas = n }, despues: new { snapshot = d.Metadata.Nombre, columna, valor = a.Texto("valor"), filas = n, motivo });
    }

    private async Task<McpToolResult> AgregarFilasAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var d = await SnapshotAsync(a, ct);
        var motivo = a.Motivo();
        var historias = a.Lista("historias");
        var asignaciones = a.Lista("asignaciones");
        if (historias.Count + asignaciones.Count == 0) { throw new ArgumentException("Indica 'historias' o 'asignaciones'."); }

        var noResueltas = new List<string>();
        var hcIds = new List<Guid>();
        using (var db = dbFactory.Create())
        {
            foreach (var h in historias)
            {
                if (await ResolverHcIdAsync(db, h, ct) is Guid id) { hcIds.Add(id); } else { noResueltas.Add($"{h}: no se encontro la historia."); }
            }
            foreach (var s in asignaciones)
            {
                var asig = await ResolverAsignacionAsync(db, s, ct);
                if (asig is null) { noResueltas.Add($"{s}: no se encontro la asignacion."); continue; }
                var deAsig = await HcsDeAsignacionAsync(db, asig.Id, ct);
                if (deAsig.Count == 0) { noResueltas.Add($"{s}: la asignacion no tiene historias clinicas."); }
                hcIds.AddRange(deAsig);
            }
        }
        if (hcIds.Count == 0) { return Ok(new { ok = false, agregadas = 0, omitidas = noResueltas }); }
        var r = await snapshots.AgregarFilasDesdeHcAsync(d.Metadata.Id, hcIds.Distinct().ToList(), actor.PlatformUserId, motivo,
            a.Bool("permitir_duplicadas") ?? false, ct);
        return Ok(new { ok = r.Agregadas.Count > 0, agregadas = r.Agregadas, omitidas = noResueltas.Concat(r.Omitidas) },
            despues: new { snapshot = d.Metadata.Nombre, filas = r.Agregadas.Select(x => new { x.NumeroFila, x.Hc, x.CodAsignacion }), motivo });
    }

    private async Task<McpToolResult> QuitarFilaAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var d = await SnapshotAsync(a, ct);
        var motivo = a.Motivo();
        var filaId = a.GuidObligatorio("fila_id");
        var datos = await snapshots.QuitarFilaAsync(d.Metadata.Id, filaId, actor.PlatformUserId, motivo, ct);
        return Ok(new { ok = true, mensaje = "Fila quitada del snapshot." },
            antes: new { snapshot = d.Metadata.Nombre, fila = filaId, datos }, despues: new { motivo });
    }

    private async Task<McpToolResult> ListarCambiosAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var d = await SnapshotAsync(a, ct);
        var limite = Math.Clamp(a.Entero("limite") ?? 100, 1, 1000);
        var cambios = (await snapshots.ListarCambiosAsync(d.Metadata.Id, ct)).Take(limite);
        return Ok(new { snapshot = d.Metadata.Nombre, cambios });
    }

    private async Task<McpToolResult> ConsultarHistoriaAsync(Args a, McpActor actor, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var clave = a.TextoObligatorio("historia");
        var id = await ResolverHcIdAsync(db, clave, ct) ?? throw new InvalidOperationException($"No se encontro la historia '{clave}'.");
        var h = await db.HistoriasClinicas.AsNoTracking().FirstAsync(x => x.Id == id, ct);
        var pac = await db.Pacientes.AsNoTracking().Where(p => p.Id == h.PacienteId)
            .Select(p => new { p.TipoDocumento, p.NumeroDocumento, p.NombreCompleto }).FirstOrDefaultAsync(ct);
        var form = await db.FormDefinitions.AsNoTracking().Where(f => f.Id == h.FormDefinitionId)
            .Select(f => new { f.Codigo, f.Nombre }).FirstOrDefaultAsync(ct);
        var prof = h.ProfesionalId is Guid pid
            ? await db.Profesionales.AsNoTracking().Where(p => p.Id == pid).Select(p => p.NombreCompleto).FirstOrDefaultAsync(ct)
            : null;
        var asig = await AsignacionDeHcAsync(db, h.Id, ct);
        return Ok(new
        {
            historia = CodigoPublico.Hc(h.Consecutivo), h.Id, estado = h.Estado.ToString(),
            fecha_apertura = h.FechaApertura, fecha_atencion = h.FechaAtencion, fecha_cierre = h.FechaCierre,
            formato = form, profesional = prof ?? h.EspecialistaNombre, paciente = pac,
            rips = new { via_ingreso = h.RipsViaIngresoCodigo, finalidad = h.RipsFinalidadCodigo, causa_externa = h.RipsCausaExternaCodigo },
            asignacion = asig is null ? null : ResumenAsignacion(asig)
        });
    }

    private async Task<McpToolResult> ConsultarAsignacionAsync(Args a, McpActor actor, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var clave = a.TextoObligatorio("asignacion");
        var asig = await ResolverAsignacionAsync(db, clave, ct) ?? throw new InvalidOperationException($"No se encontro la asignacion '{clave}'.");
        var pac = await db.Pacientes.AsNoTracking().Where(p => p.Id == asig.PacienteId)
            .Select(p => new { p.TipoDocumento, p.NumeroDocumento, p.NombreCompleto }).FirstOrDefaultAsync(ct);
        var hcIds = await HcsDeAsignacionAsync(db, asig.Id, ct);
        var hcs = await db.HistoriasClinicas.AsNoTracking().Where(h => hcIds.Contains(h.Id))
            .OrderBy(h => h.FechaAtencion ?? h.FechaApertura)
            .Select(h => new { h.Consecutivo, h.Estado, h.FechaAtencion, h.FechaCierre }).ToListAsync(ct);
        return Ok(new
        {
            asignacion = ResumenAsignacion(asig), paciente = pac,
            historias = hcs.Select(h => new { historia = CodigoPublico.Hc(h.Consecutivo), estado = h.Estado.ToString(), fecha_atencion = h.FechaAtencion, fecha_cierre = h.FechaCierre })
        });
    }

    private async Task<McpToolResult> BuscarTarifasAsync(Args a, McpActor actor, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var q = a.TextoObligatorio("servicio");
        var contrato = a.Texto("contrato");
        var aseg = a.Texto("aseguradora");
        var limite = Math.Clamp(a.Entero("limite") ?? 50, 1, 200);
        var qLower = q.ToLower();
        var query =
            from s in db.ServiciosContrato.AsNoTracking()
            join c in db.ContratosAseguradora.AsNoTracking() on s.ContratoId equals c.Id
            join e in db.Aseguradoras.AsNoTracking() on c.AseguradoraId equals e.Id
            where s.CodigoServicio == q || s.CodigoInterno == q || (s.Descripcion != null && s.Descripcion.ToLower().Contains(qLower))
            select new { s, c, e };
        if (contrato is not null) { query = query.Where(x => x.c.CodigoContrato == contrato); }
        if (aseg is not null) { var al = aseg.ToLower(); query = query.Where(x => x.e.Nombre.ToLower().Contains(al)); }
        var lista = await query.OrderBy(x => x.c.CodigoContrato).ThenBy(x => x.s.CodigoServicio).Take(limite)
            .Select(x => new
            {
                x.s.Id, cups = x.s.CodigoServicio, codigo_interno = x.s.CodigoInterno, x.s.Descripcion, tarifa = x.s.Tarifa,
                sede = x.s.Sede, modalidad = x.s.Modalidad, modulo = x.s.Modulo, paquete = x.s.PaqueteId,
                contrato = x.c.CodigoContrato, contrato_estado = x.c.Estado, aseguradora = x.e.Nombre
            })
            .ToListAsync(ct);
        return Ok(new { total = lista.Count, servicios = lista, nota = "Solo lectura: la tarifa del contrato se cambia en Configuracion > Aseguradoras." });
    }

    // ---------------------------------------------------------------------------------------------

    private async Task<FacturacionSnapshotDetalleDto> SnapshotAsync(Args a, CancellationToken ct)
        => await snapshots.ObtenerAsync(a.GuidObligatorio("snapshot"), ct)
           ?? throw new InvalidOperationException("Ese snapshot no existe en esta entidad.");

    private static void ColumnaValida(FacturacionSnapshotDetalleDto d, string columna)
    {
        if (d.Columnas.Contains(columna, StringComparer.Ordinal)) { return; }
        var parecidas = d.Columnas.Where(c => c.Contains(columna, StringComparison.OrdinalIgnoreCase)
            || columna.Contains(c, StringComparison.OrdinalIgnoreCase)).Take(5).ToList();
        throw new ArgumentException($"La columna '{columna}' no existe en el snapshot (respeta tildes y espacios)."
            + (parecidas.Count > 0 ? " Quizas: " + string.Join(" | ", parecidas) : " Usa ver_snapshot para la lista."));
    }

    private static async Task<Guid?> ResolverHcIdAsync(Common.IApplicationDbContext db, string clave, CancellationToken ct)
    {
        if (Guid.TryParse(clave, out var g))
        {
            return await db.HistoriasClinicas.AnyAsync(h => h.Id == g, ct) ? g : null;
        }
        if (CodigoPublico.ParseNumero(clave) is long n)
        {
            return await db.HistoriasClinicas.Where(h => h.Consecutivo == n).Select(h => (Guid?)h.Id).FirstOrDefaultAsync(ct);
        }
        return null;
    }

    private static async Task<Asignacion?> ResolverAsignacionAsync(Common.IApplicationDbContext db, string clave, CancellationToken ct)
    {
        if (Guid.TryParse(clave, out var g)) { return await db.Asignaciones.AsNoTracking().FirstOrDefaultAsync(x => x.Id == g, ct); }
        if (CodigoPublico.ParseNumero(clave) is long n) { return await db.Asignaciones.AsNoTracking().FirstOrDefaultAsync(x => x.Consecutivo == n, ct); }
        return null;
    }

    /// <summary>HC de una asignacion por la cadena de sesiones (igual que el snapshot): pivote -> sesion -> turno -> asignacion.</summary>
    private static async Task<List<Guid>> HcsDeAsignacionAsync(Common.IApplicationDbContext db, Guid asignacionId, CancellationToken ct)
        => await (
            from pv in db.AsignacionTurnoSesionHcs.AsNoTracking()
            join se in db.AsignacionTurnoSesiones.AsNoTracking() on pv.SesionId equals se.Id
            join t in db.AsignacionTurnos.AsNoTracking() on se.AsignacionTurnoId equals t.Id
            where t.AsignacionId == asignacionId
            select pv.HistoriaClinicaId).Distinct().ToListAsync(ct);

    private static async Task<Asignacion?> AsignacionDeHcAsync(Common.IApplicationDbContext db, Guid hcId, CancellationToken ct)
        => await (
            from pv in db.AsignacionTurnoSesionHcs.AsNoTracking()
            where pv.HistoriaClinicaId == hcId
            join se in db.AsignacionTurnoSesiones.AsNoTracking() on pv.SesionId equals se.Id
            join t in db.AsignacionTurnos.AsNoTracking() on se.AsignacionTurnoId equals t.Id
            join x in db.Asignaciones.AsNoTracking() on t.AsignacionId equals x.Id
            select x).FirstOrDefaultAsync(ct);

    private static object ResumenAsignacion(Asignacion x) => new
    {
        asignacion = CodigoPublico.Asignacion(x.Consecutivo), x.Id, servicio = x.NombreServicio, cups = x.CodigoRips,
        tipo_servicio = x.TipoServicio, x.Modulo, x.Cantidad, contrato = x.ContratoCodigo, aseguradora = x.AseguradoraNombre,
        autorizacion = x.CodigoAutorizacion, sede = x.Sucursal, fecha_inicio = x.FechaInicio, fecha_final = x.FechaFinal,
        tipo_pago = x.TipoPago, valor_pago = x.ValorPagoReal ?? x.ValorPagoSugerido, formato = x.FormatoHistoria
    };
}
