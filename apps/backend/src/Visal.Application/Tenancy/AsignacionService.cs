using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Common;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tenancy;

public sealed class AsignacionService(ITenantContext tenant, IAuditWriter audit, IApplicationDbContextFactory dbFactory) : IAsignacionService
{
    // Ola 2 estabilizacion (P0): este servicio ya NO comparte el DbContext scoped del circuito.
    // Cada metodo publico abre un contexto CORTO propio (using var db = dbFactory.Create();) y lo
    // usa durante toda la operacion; los helpers de instancia reciben ese mismo `db` por parametro
    // para que una operacion = un solo contexto. Asi dos operaciones que se solapan (render + evento)
    // no chocan con "A second operation was started on this context instance...".
    /// <summary>Arma el snapshot JSON (previousValue) de una coordinacion para la
    /// auditoria de eliminacion: identifica paciente/servicio/sede/turnos sin
    /// depender de joins posteriores (el registro debe ser legible aunque la
    /// asignacion ya no exista).</summary>
    private async Task<object> SnapshotCoordinacionAsync(IApplicationDbContext db, Asignacion asig, int turnos, int hcsConservadas,
        IReadOnlyList<Guid>? profesionalIds, CancellationToken ct)
    {
        var pac = await db.Pacientes.AsNoTracking()
            .Where(p => p.Id == asig.PacienteId)
            .Select(p => new { p.NombreCompleto, p.NumeroDocumento })
            .FirstOrDefaultAsync(ct);
        return new
        {
            asignacionId = asig.Id,
            loteId = asig.LoteId,
            pacienteId = asig.PacienteId,
            pacienteNombre = pac?.NombreCompleto,
            pacienteDoc = pac?.NumeroDocumento,
            servicioId = asig.ServicioId,
            nombreServicio = asig.NombreServicio,
            tipoServicio = asig.TipoServicio,
            cantidad = asig.Cantidad,
            sede = asig.Sucursal,
            contratoCodigo = asig.ContratoCodigo,
            turnosEliminados = turnos,
            // IMP-119: ya no se borran datos clinicos; las HC descartadas se conservan desligadas.
            conDatosClinicos = false,
            hcsConservadas,
            profesionalIds
        };
    }
    public async Task<PacienteAsignacionDto?> GetPacienteAsync(Guid pacienteId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var p = await db.Pacientes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == pacienteId, ct);
        if (p is null) { return null; }

        // Sede del paciente: nombre + datos del prestador (NIT, codigo de habilitacion,
        // ciudad y departamento) que la impresion de la Orden de Incapacidad necesita.
        string? sedeNombre = null, sedeNit = null, sedeCodHab = null, sedeCiudad = null, sedeDepto = null;
        if (p.SedeAtencionId is Guid sid)
        {
            var sede = await db.Sucursales.AsNoTracking().Where(s => s.Id == sid)
                .Select(s => new { s.Nombre, s.Nit, s.CodigoHabilitacion, s.Ciudad, s.Departamento })
                .FirstOrDefaultAsync(ct);
            if (sede is not null)
            {
                sedeNombre = sede.Nombre; sedeNit = sede.Nit; sedeCodHab = sede.CodigoHabilitacion;
                sedeCiudad = sede.Ciudad; sedeDepto = sede.Departamento;
            }
        }

        // Contratos: unica fuente de verdad es la tabla N:M paciente_contratos
        // ordenada por Orden. El orden=1 es el default que auto-selecciona
        // la UI de /asignacion. Post-PC4 los slots viejos ya no existen.
        var idsOrdenados = await db.PacienteContratos.AsNoTracking()
            .Where(pc => pc.PacienteId == p.Id)
            .OrderBy(pc => pc.Orden)
            .Select(pc => pc.ContratoAseguradoraId)
            .ToArrayAsync(ct);
        var contratos = new List<ContratoMiniDto>();
        if (idsOrdenados.Length > 0)
        {
            var lookup = await db.ContratosAseguradora.AsNoTracking()
                .Where(c => idsOrdenados.Contains(c.Id))
                .Join(db.Aseguradoras.AsNoTracking(), c => c.AseguradoraId, a => a.Id,
                    (c, a) => new ContratoMiniDto(c.Id, a.Id, a.Nombre, c.CodigoContrato, c.Estado, c.RequierePdfAutorizacion))
                .ToDictionaryAsync(c => c.ContratoId, ct);
            // Preserva el orden real (orden 1..N de paciente_contratos, o slots 1/2/3).
            foreach (var cid in idsOrdenados)
            {
                if (lookup.TryGetValue(cid, out var dto)) { contratos.Add(dto); }
            }
        }

        // EPS principal: el nombre de la aseguradora vinculada al paciente.
        string? epsNombre = null;
        if (p.AseguradoraId is Guid aid)
        {
            epsNombre = await db.Aseguradoras.AsNoTracking()
                .Where(a => a.Id == aid)
                .Select(a => a.Nombre)
                .FirstOrDefaultAsync(ct);
        }

        // Resolver los 5 FK a catalogos_paciente en 1 sola query batch. Cada uno
        // apunta a la misma tabla, solo cambia el Tipo — con un IN sobre los ids
        // no-nulos + un lookup Dictionary evitamos 5 idas separadas a la BD.
        var catalogoIds = new[] {
                p.TipoUsuarioId, p.ClasificacionPacienteId, p.ClasificacionGrupoPatologiaId,
                p.TipoTutelaId, p.MedContratadoId
            }
            .Where(g => g is not null).Select(g => g!.Value).ToArray();
        var catalogoLookup = catalogoIds.Length == 0
            ? new Dictionary<Guid, string>()
            : await db.CatalogosPaciente.AsNoTracking()
                .Where(c => catalogoIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Nombre, ct);
        string? ResolverCatalogo(Guid? id) =>
            id is Guid g && catalogoLookup.TryGetValue(g, out var nombre) ? nombre : null;

        return new PacienteAsignacionDto(p.Id, p.NumeroDocumento, p.TipoDocumento, p.NombreCompleto,
            sedeNombre, p.Ciudad, contratos,
            p.PrimerNombre, p.SegundoNombre, p.PrimerApellido, p.SegundoApellido,
            p.FechaNacimiento,
            p.Sexo, p.EstadoCivil,
            p.Telefono, p.CodigoPaisTelefono, p.Email,
            p.Direccion, p.Zona,
            p.Ocupacion, p.Regimen,
            p.ContactoEmergencia, p.Parentesco, p.TelefonoEmergencia,
            epsNombre,
            p.EstadoAdmision,
            // Campos ampliados: raw + fechas + FKs resueltos.
            p.Barrio, p.Incapacidad, p.GrupoRh, p.Estado, p.EstratoSocial, p.Tutela,
            p.CodigoAceptacion, p.Cie10Codigo, p.DiagnosticoPrincipal,
            p.FechaComentan is DateTimeOffset fcDto ? DateOnly.FromDateTime(fcDto.DateTime) : (DateOnly?)null,
            p.FechaIngresoPad, p.FechaEgresoPad,
            ResolverCatalogo(p.TipoUsuarioId),
            ResolverCatalogo(p.ClasificacionPacienteId),
            ResolverCatalogo(p.ClasificacionGrupoPatologiaId),
            ResolverCatalogo(p.TipoTutelaId),
            ResolverCatalogo(p.MedContratadoId),
            sedeNit, sedeCodHab, sedeCiudad, sedeDepto);
    }

    public async Task<IReadOnlyList<PacienteAsignacionDto>> BuscarPacientesAsync(string? texto, Guid? contratoId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.Pacientes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(texto))
        {
            var f = texto.Trim().ToLower();
            q = q.Where(p => p.NumeroDocumento.ToLower().Contains(f) || p.NombreCompleto.ToLower().Contains(f) || (p.Telefono != null && p.Telefono.Contains(f)));
        }
        if (contratoId is Guid cid)
        {
            // Filtrar por aseguradora del contrato.
            var aseguradoraId = await db.ContratosAseguradora.AsNoTracking()
                .Where(c => c.Id == cid)
                .Select(c => (Guid?)c.AseguradoraId)
                .FirstOrDefaultAsync(ct);
            if (aseguradoraId is Guid a)
            {
                q = q.Where(p => p.AseguradoraId == a);
            }
        }
        var lista = await q.OrderBy(p => p.NombreCompleto).Take(50).ToListAsync(ct);
        var result = new List<PacienteAsignacionDto>(lista.Count);
        foreach (var p in lista) { result.Add((await GetPacienteAsync(p.Id, ct))!); }
        return result;
    }

    public async Task<IReadOnlyList<ContratoMiniDto>> ListContratosDisponiblesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.ContratosAseguradora.AsNoTracking()
            .Where(c => c.Estado == "ACTIVO")
            .Join(db.Aseguradoras.AsNoTracking(), c => c.AseguradoraId, a => a.Id,
                (c, a) => new { c.Id, c.AseguradoraId, AseguradoraNombre = a.Nombre, c.CodigoContrato, c.Estado, c.RequierePdfAutorizacion })
            .OrderBy(x => x.AseguradoraNombre).ThenBy(x => x.CodigoContrato)
            .Select(x => new ContratoMiniDto(x.Id, x.AseguradoraId, x.AseguradoraNombre, x.CodigoContrato, x.Estado, x.RequierePdfAutorizacion))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PacienteFiltroResultadoDto>> BuscarPacientesAvanzadoAsync(BusquedaPacienteFiltro filtro, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.Pacientes.AsNoTracking().AsQueryable();

        // Filtro por contratos: trae todas las aseguradoras de esos contratos y filtra pacientes por aseguradora.
        if (filtro.ContratoIds is { Count: > 0 } contIds)
        {
            var aseIds = await db.ContratosAseguradora.AsNoTracking()
                .Where(c => contIds.Contains(c.Id))
                .Select(c => c.AseguradoraId).Distinct().ToListAsync(ct);
            if (aseIds.Count == 0) { return Array.Empty<PacienteFiltroResultadoDto>(); }
            q = q.Where(p => p.AseguradoraId != null && aseIds.Contains(p.AseguradoraId.Value));
        }

        if (!string.IsNullOrWhiteSpace(filtro.Documento))
        {
            var d = filtro.Documento.Trim();
            q = q.Where(p => p.NumeroDocumento.Contains(d));
        }
        if (!string.IsNullOrWhiteSpace(filtro.Telefono))
        {
            var t = filtro.Telefono.Trim();
            q = q.Where(p => p.Telefono != null && p.Telefono.Contains(t));
        }
        if (!string.IsNullOrWhiteSpace(filtro.Correo))
        {
            var c = filtro.Correo.Trim().ToLower();
            q = q.Where(p => p.Email != null && p.Email.ToLower().Contains(c));
        }
        if (!string.IsNullOrWhiteSpace(filtro.Nombre))
        {
            // Split por espacios: cada token AND LIKE sobre el nombre completo (mismo patron del legacy).
            var tokens = filtro.Nombre.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var raw in tokens)
            {
                var t = raw.ToLower();
                q = q.Where(p => p.NombreCompleto.ToLower().Contains(t));
            }
        }

        var lista = await q.OrderBy(p => p.NombreCompleto).Take(100).ToListAsync(ct);

        // Resolver nombre aseguradora (contrato visible) en una segunda query.
        var aseIdsR = lista.Where(p => p.AseguradoraId is Guid).Select(p => p.AseguradoraId!.Value).Distinct().ToList();
        var aseguradoras = aseIdsR.Count > 0
            ? await db.Aseguradoras.AsNoTracking().Where(a => aseIdsR.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Nombre, ct)
            : new Dictionary<Guid, string>();

        return lista.Select(p => new PacienteFiltroResultadoDto(
            p.Id, p.NumeroDocumento, p.NombreCompleto,
            p.AseguradoraId is Guid aid && aseguradoras.TryGetValue(aid, out var an) ? an : null,
            p.Telefono, p.Email)).ToList();
    }

    public async Task<IReadOnlyList<string>> TiposServicioPorContratoAsync(Guid contratoId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.ServiciosContrato.AsNoTracking()
            .Where(s => s.ContratoId == contratoId && s.Modulo != null && s.Modulo != "")
            .Select(s => s.Modulo!)
            .Distinct()
            .OrderBy(m => m)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ServicioCatalogoDto>> ServiciosPorContratoAsync(Guid contratoId, string? tipo, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.ServiciosContrato.AsNoTracking().Where(s => s.ContratoId == contratoId);
        if (!string.IsNullOrWhiteSpace(tipo)) { q = q.Where(s => s.Modulo == tipo); }
        return await q.OrderBy(s => s.Descripcion)
            .Select(s => new ServicioCatalogoDto(
                s.Id, s.CodigoServicio,
                s.Descripcion ?? s.CodigoServicio ?? "(sin descripcion)",
                s.Modulo, s.Especialidad, s.Tarifa,
                s.CodigoInterno, s.Historia, s.Clasificacion, s.Modalidad,
                s.PaqueteId,
                s.PaqueteId != null ? db.Paquetes.Where(p => p.Id == s.PaqueteId).Select(p => p.Codigo).FirstOrDefault() : null))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<AsignacionMiniDto>> UltimasAsignacionesAsync(Guid pacienteId, int n, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (n <= 0) { n = 10; }
        // El codigo publico AS-xxxxxx sale del consecutivo POR SERVICIO (asignacion),
        // no del lote: cada servicio tiene el suyo.
        // IMP-143: se eligen los ultimos n LOTES (por su servicio mas reciente) y se traen
        // completos; cortar por servicio partia los paquetes grandes.
        var lotes = await db.Asignaciones.AsNoTracking()
            .Where(a => a.PacienteId == pacienteId)
            .GroupBy(a => a.LoteId)
            .Select(g => new { LoteId = g.Key, Ultimo = g.Max(x => x.CreatedAt) })
            .OrderByDescending(x => x.Ultimo)
            .Take(n)
            .Select(x => x.LoteId)
            .ToListAsync(ct);
        if (lotes.Count == 0) { return Array.Empty<AsignacionMiniDto>(); }
        var q = from a in db.Asignaciones.AsNoTracking()
                where a.PacienteId == pacienteId && lotes.Contains(a.LoteId)
                orderby a.CreatedAt descending, a.Consecutivo descending
                select new AsignacionMiniDto(
                    a.Id, a.NombreServicio, a.TipoServicio, a.Cantidad,
                    a.FechaInicio, a.FechaFinal, a.Estado.ToString(), a.ContratoCodigo, a.CreatedAt,
                    a.CodigoAutorizacion, a.AnioServicio, a.MesVigencia, a.MesFinal, a.Observaciones,
                    a.ServicioId, a.Modulo,
                    (long?)a.Consecutivo,
                    a.LoteId, a.PaqueteInstanciaId, a.PaqueteCodigo,
                    a.PaqueteCodigo != null
                        ? db.Paquetes.Where(p => p.Codigo == a.PaqueteCodigo).Select(p => p.Nombre).FirstOrDefault()
                        : null,
                    a.EsAdicionalPaquete, a.AutorizacionPendiente, a.EsFolio);
        return await q.ToListAsync(ct);
    }

    public async Task<LoteCreadoDto> CrearLoteAsync(CrearLoteRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        if (req.Items is null || req.Items.Count == 0) { throw new InvalidOperationException("El lote no tiene servicios."); }
        foreach (var it in req.Items)
        {
            if (it.Cantidad <= 0) { throw new InvalidOperationException("La cantidad debe ser mayor a cero."); }
            if (it.MesVigencia < 1 || it.MesVigencia > 12) { throw new InvalidOperationException("Mes de vigencia invalido."); }
            if (it.MesFinal is short mf && (mf < 1 || mf > 12)) { throw new InvalidOperationException("Mes final invalido."); }
            // RIPS Via de ingreso: exigido en el flujo /asignacion nuevo. Se movio
            // aqui desde el modal RIPS de HC para capturarlo una sola vez por
            // asignacion y evitar preguntarlo en cada apertura de historia.
            if (string.IsNullOrWhiteSpace(it.RipsViaIngresoCodigo)
                || string.IsNullOrWhiteSpace(it.RipsViaIngresoNombre))
            {
                throw new InvalidOperationException(
                    "Debes indicar Via de ingreso del servicio (dato RIPS obligatorio, Res. 202/2021).");
            }
        }
        // Validar que el paciente exista en el tenant.
        var paciente = await db.Pacientes.FirstOrDefaultAsync(p => p.Id == req.PacienteId, ct)
            ?? throw new InvalidOperationException("Paciente no encontrado en el tenant activo.");

        if (req.AgregarAAsignacionId is Guid destinoId)
        {
            return await AgregarALoteAsync(db, req, destinoId, actor, ct);
        }

        var lote = new AsignacionLote
        {
            TenantId = tid,
            PacienteId = paciente.Id,
            Sucursal = req.Sucursal,
            ContratoCodigo = req.ContratoCodigo
        };
        db.AsignacionLotes.Add(lote);
        // Validacion de PDF obligatorio segun contrato.
        var contrato = await db.ContratosAseguradora.FirstOrDefaultAsync(
            c => c.CodigoContrato == req.ContratoCodigo, ct);
        // El PDF solo se exige cuando NO se guarda como "autorizacion pendiente".
        if (!req.AutorizacionPendiente
            && contrato is not null && contrato.RequierePdfAutorizacion
            && string.IsNullOrWhiteSpace(req.PdfAutorizacionUrl))
        {
            throw new InvalidOperationException(
                $"El contrato {req.ContratoCodigo} exige adjuntar el PDF de autorizacion antes de guardar.");
        }

        // Codigo RIPS (CUPS sin sufijo d/f) por servicio. El ServicioId del item es
        // el GUID del ServicioContrato; resolvemos su CodigoServicio y le quitamos el
        // sufijo de modalidad para el snapshot que consume facturacion/RIPS.
        var servicioGuids = req.Items
            .Select(i => Guid.TryParse(i.ServicioId, out var g) ? (Guid?)g : null)
            .Where(g => g.HasValue).Select(g => g!.Value).Distinct().ToList();
        var codigosPorId = servicioGuids.Count == 0
            ? new Dictionary<Guid, string?>()
            : await db.ServiciosContrato.AsNoTracking()
                .Where(s => servicioGuids.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.CodigoServicio, ct);

        // Defensa server-side de la regla "una sola fila lleva el valor pactado":
        // El frontend YA arma el request con el valor solo en el primer chip con
        // Cantidad>0 por PaqueteInstanciaId. Aqui re-validamos y forzamos la regla
        // por si algun cliente enviase datos inconsistentes (bug o UI vieja).
        // EPS/aseguradora que se congela en cada asignacion: la del CONTRATO bajo el
        // que se asigna el servicio (historicamente correcto para las ordenes). Si el
        // contrato no resuelve, cae a la aseguradora principal del paciente. Se congela
        // para que las re-impresiones no deriven si luego cambian la EPS en Admision.
        string? aseguradoraNombreSnap = null;
        if (contrato is not null)
        {
            aseguradoraNombreSnap = await db.Aseguradoras.AsNoTracking()
                .Where(a => a.Id == contrato.AseguradoraId).Select(a => a.Nombre).FirstOrDefaultAsync(ct);
        }
        if (string.IsNullOrWhiteSpace(aseguradoraNombreSnap) && paciente.AseguradoraId is Guid aseSnapId)
        {
            aseguradoraNombreSnap = await db.Aseguradoras.AsNoTracking()
                .Where(a => a.Id == aseSnapId).Select(a => a.Nombre).FirstOrDefaultAsync(ct);
        }

        // Trazabilidad de autorizacion cargada en el ALTA: usuario (denormalizado una vez),
        // modulo de origen (por defecto "Asignaciones"; Agendas pasa el suyo) y fecha. Solo
        // se estampa en las asignaciones que nacen YA con autorizacion (numero y/o PDF).
        var autCargadaEn = DateTimeOffset.UtcNow;
        var autOrigen = string.IsNullOrWhiteSpace(req.OrigenModulo) ? "Asignaciones" : req.OrigenModulo.Trim();
        var autNombre = await ResolverNombreUsuarioAsync(db, actor, ct);

        var yaAsignadoValor = new HashSet<Guid>();
        foreach (var it in req.Items)
        {
            var tieneAut = !string.IsNullOrWhiteSpace(it.CodigoAutorizacion)
                || !string.IsNullOrWhiteSpace(req.PdfAutorizacionUrl);
            var valorPactado = it.PaqueteValorPactado;
            // IMP-121: el adicional solo existe dentro del lote de un paquete y nunca lleva el valor.
            if (it.EsAdicionalPaquete
                && (it.PaqueteInstanciaId is null || string.IsNullOrWhiteSpace(it.PaqueteCodigo)))
            {
                throw new InvalidOperationException(
                    $"El servicio adicional '{it.NombreServicio}' debe ir dentro del lote de un paquete.");
            }
            if (it.EsAdicionalPaquete) { valorPactado = null; }
            if (it.PaqueteInstanciaId is Guid pid)
            {
                if (it.EsAdicionalPaquete || yaAsignadoValor.Contains(pid) || it.Cantidad <= 0)
                {
                    valorPactado = null; // solo el primero con Cantidad>0 conserva el valor
                }
                else if (valorPactado is not null)
                {
                    yaAsignadoValor.Add(pid);
                }
            }
            db.Asignaciones.Add(new Asignacion
            {
                TenantId = tid,
                Lote = lote,
                PacienteId = paciente.Id,
                Sucursal = req.Sucursal,
                ServicioId = it.ServicioId,
                NombreServicio = it.NombreServicio,
                CodigoRips = CalcularCodigoRips(it.ServicioId, codigosPorId),
                TipoServicio = it.TipoServicio,
                Modulo = it.Modulo,
                Cantidad = it.Cantidad,
                ContratoCodigo = req.ContratoCodigo,
                AseguradoraNombre = aseguradoraNombreSnap,
                CodigoAutorizacion = it.CodigoAutorizacion,
                NumeroSiniestro = string.IsNullOrWhiteSpace(it.NumeroSiniestro) ? null : it.NumeroSiniestro.Trim(),
                AnioServicio = it.AnioServicio,
                MesVigencia = it.MesVigencia,
                MesFinal = it.MesFinal,
                FechaInicio = it.FechaInicio,
                FechaFinal = it.FechaFinal,
                Observaciones = it.Observaciones,
                FormatoHistoria = it.FormatoHistoria,
                PdfAutorizacionUrl = req.PdfAutorizacionUrl,
                PdfAutorizacionHash = req.PdfAutorizacionHash,
                TipoPago = req.TipoPago,
                CategoriaCopago = req.CategoriaCopago,
                ValorPagoSugerido = req.ValorPagoSugerido,
                ValorPagoReal = req.ValorPagoReal,
                Estado = AsignacionEstado.Pendiente,
                AutorizacionPendiente = req.AutorizacionPendiente,
                AutorizacionCargadaPorUserId = tieneAut ? actor : (Guid?)null,
                AutorizacionCargadaPorNombre = tieneAut ? autNombre : null,
                AutorizacionOrigenModulo = tieneAut ? autOrigen : null,
                AutorizacionCargadaEn = tieneAut ? autCargadaEn : (DateTimeOffset?)null,
                EsFolio = req.EsFolio,
                PaqueteInstanciaId = it.PaqueteInstanciaId,
                PaqueteCodigo = it.PaqueteCodigo,
                PaqueteValorPactado = valorPactado,
                EsAdicionalPaquete = it.EsAdicionalPaquete,
                RipsViaIngresoCodigo = it.RipsViaIngresoCodigo,
                RipsViaIngresoNombre = it.RipsViaIngresoNombre
            });
        }
        await db.SaveChangesAsync(ct);
        return new LoteCreadoDto(lote.Id, req.Items.Count);
    }

    /// <summary>
    /// IMP-143: suma servicios a un lote que ya existe. La asignacion elegida manda: de ella (o
    /// de la fila con el valor pactado, si es un paquete) salen autorizacion, PDF, sede, EPS y
    /// folio. RelacionFacturas agrupa el paquete por autorizacion, por eso no se deja otra: el
    /// servicio saldria como un segundo paquete sin valor.
    /// </summary>
    private async Task<LoteCreadoDto> AgregarALoteAsync(
        IApplicationDbContext db, CrearLoteRequest req, Guid destinoId, Guid actor, CancellationToken ct)
    {
        var elegida = await db.Asignaciones.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == destinoId && a.PacienteId == req.PacienteId, ct)
            ?? throw new InvalidOperationException(
                "La asignacion a la que quieres agregar ya no existe. Vuelve a cargar el paciente.");
        if (!string.Equals(elegida.ContratoCodigo, req.ContratoCodigo, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Solo puedes agregar servicios del contrato {elegida.ContratoCodigo}, el de esa asignacion.");
        }

        var filas = elegida.PaqueteInstanciaId is Guid inst
            ? await db.Asignaciones.AsNoTracking()
                .Where(a => a.LoteId == elegida.LoteId && a.PaqueteInstanciaId == inst)
                .OrderBy(a => a.CreatedAt).ThenBy(a => a.Consecutivo)
                .ToListAsync(ct)
            : new List<Asignacion> { elegida };
        if (filas.Any(a => a.Estado == AsignacionEstado.Cerrado))
        {
            throw new InvalidOperationException("No se puede agregar: la asignacion esta cerrada.");
        }
        var origen = filas.FirstOrDefault(a => a.PaqueteValorPactado is not null)
            ?? filas.FirstOrDefault(a => !a.EsAdicionalPaquete)
            ?? elegida;
        var esPaquete = origen.PaqueteInstanciaId is not null;

        // Codigo y paquete de cada servicio segun el contrato: deciden el codigo RIPS y si el
        // servicio es del paquete o un adicional (IMP-121), sin depender de lo que mande la UI.
        var ids = req.Items
            .Select(i => Guid.TryParse(i.ServicioId, out var g) ? (Guid?)g : null)
            .Where(g => g.HasValue).Select(g => g!.Value).Distinct().ToList();
        var servicios = await db.ServiciosContrato.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .Select(s => new
            {
                s.Id,
                s.CodigoServicio,
                Paquete = s.PaqueteId != null
                    ? db.Paquetes.Where(p => p.Id == s.PaqueteId).Select(p => p.Codigo).FirstOrDefault()
                    : null
            })
            .ToListAsync(ct);
        var codigosPorId = servicios.ToDictionary(s => s.Id, s => (string?)s.CodigoServicio);
        var paquetePorId = servicios.ToDictionary(s => s.Id, s => s.Paquete);

        if (!esPaquete && req.Items.Any(i => i.PaqueteInstanciaId is not null || i.EsAdicionalPaquete))
        {
            throw new InvalidOperationException(
                "Un servicio de paquete no se suma a una asignacion suelta. Marca la tarjeta de su paquete o guardalo como lote nuevo.");
        }

        var nuevas = new List<Asignacion>();
        foreach (var it in req.Items)
        {
            var paqueteDelServicio = Guid.TryParse(it.ServicioId, out var sid)
                ? paquetePorId.GetValueOrDefault(sid) : null;
            nuevas.Add(new Asignacion
            {
                TenantId = origen.TenantId,
                LoteId = origen.LoteId,
                PacienteId = origen.PacienteId,
                Sucursal = origen.Sucursal,
                ServicioId = it.ServicioId,
                NombreServicio = it.NombreServicio,
                CodigoRips = CalcularCodigoRips(it.ServicioId, codigosPorId),
                TipoServicio = it.TipoServicio,
                Modulo = it.Modulo,
                Cantidad = it.Cantidad,
                ContratoCodigo = origen.ContratoCodigo,
                AseguradoraNombre = origen.AseguradoraNombre,
                CodigoAutorizacion = origen.CodigoAutorizacion,
                NumeroSiniestro = origen.NumeroSiniestro,
                AnioServicio = it.AnioServicio,
                MesVigencia = it.MesVigencia,
                MesFinal = it.MesFinal,
                FechaInicio = it.FechaInicio,
                FechaFinal = it.FechaFinal,
                Observaciones = it.Observaciones,
                FormatoHistoria = it.FormatoHistoria,
                PdfAutorizacionUrl = origen.PdfAutorizacionUrl,
                PdfAutorizacionHash = origen.PdfAutorizacionHash,
                TipoPago = req.TipoPago,
                CategoriaCopago = req.CategoriaCopago,
                ValorPagoSugerido = req.ValorPagoSugerido,
                ValorPagoReal = req.ValorPagoReal,
                Estado = AsignacionEstado.Pendiente,
                AutorizacionPendiente = origen.AutorizacionPendiente,
                AutorizacionCargadaPorUserId = origen.AutorizacionCargadaPorUserId,
                AutorizacionCargadaPorNombre = origen.AutorizacionCargadaPorNombre,
                AutorizacionOrigenModulo = origen.AutorizacionOrigenModulo,
                AutorizacionCargadaEn = origen.AutorizacionCargadaEn,
                EsFolio = origen.EsFolio,
                PaqueteInstanciaId = origen.PaqueteInstanciaId,
                PaqueteCodigo = origen.PaqueteCodigo,
                PaqueteValorPactado = null, // el valor ya lo lleva una fila del paquete
                EsAdicionalPaquete = esPaquete && !string.Equals(
                    paqueteDelServicio, origen.PaqueteCodigo, StringComparison.OrdinalIgnoreCase),
                RipsViaIngresoCodigo = it.RipsViaIngresoCodigo,
                RipsViaIngresoNombre = it.RipsViaIngresoNombre
            });
        }
        db.Asignaciones.AddRange(nuevas);
        audit.Write(db, actor, "Asignacion.AgregadaALote", "AsignacionLote", origen.LoteId,
            previousValue: null,
            newValue: new
            {
                asignacionOrigenId = origen.Id,
                pacienteId = origen.PacienteId,
                contratoCodigo = origen.ContratoCodigo,
                paqueteCodigo = origen.PaqueteCodigo,
                servicios = nuevas.Select(n => new { n.Id, n.NombreServicio, n.Cantidad, n.EsAdicionalPaquete }).ToList()
            },
            tenantId: origen.TenantId);
        await db.SaveChangesAsync(ct);
        return new LoteCreadoDto(origen.LoteId, nuevas.Count);
    }

    /// <summary>Resuelve el codigo RIPS (CUPS sin sufijo d/f) de un item a partir de su
    /// ServicioId. Si es GUID, usa el CodigoServicio del ServicioContrato precargado;
    /// si es un codigo suelto (paquete/legacy), le quita el sufijo directamente.</summary>
    private static string? CalcularCodigoRips(string servicioId, IReadOnlyDictionary<Guid, string?> codigosPorId)
    {
        if (Guid.TryParse(servicioId, out var g))
        {
            return codigosPorId.TryGetValue(g, out var cod) ? ServicioCodigo.Base(cod) : null;
        }
        return ServicioCodigo.Base(servicioId);
    }

    public async Task<bool> EliminarAsignacionAsync(Guid asignacionId, Guid actor, string? motivo = null, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var a = await db.Asignaciones.FirstOrDefaultAsync(x => x.Id == asignacionId, ct);
        if (a is null) { return false; }

        // Guarda contra borrar asignaciones que ya estan en uso por Coordinacion. Una
        // asignacion entra en estado Asignado cuando el coordinador le crea turnos; no
        // tiene sentido eliminarla desde /asignacion porque dejaria turnos huerfanos.
        // Tambien evitamos tocar las Cerradas (ya facturadas o terminadas).
        if (a.Estado == AsignacionEstado.Asignado)
        {
            throw new InvalidOperationException(
                "No se puede eliminar: la asignacion ya esta tomada por Coordinacion. Quitala desde alli primero.");
        }
        if (a.Estado == AsignacionEstado.Cerrado)
        {
            throw new InvalidOperationException(
                "No se puede eliminar: la asignacion esta cerrada.");
        }
        // Defensa adicional: si por alguna razon hay turnos asociados pero el estado
        // sigue Pendiente, tampoco la dejamos borrar.
        var tieneTurnos = await db.AsignacionTurnos
            .AnyAsync(t => t.AsignacionId == asignacionId, ct);
        if (tieneTurnos)
        {
            throw new InvalidOperationException(
                "No se puede eliminar: la asignacion tiene turnos creados por Coordinacion.");
        }

        // Auditoria: snapshot del registro ANTES de borrarlo, para que el log sea legible
        // aunque la asignacion ya no exista. Registra quien elimino (actor), que, y cuando
        // (SuperAdminAuditLog.CreatedAt via interceptor). Se persiste junto con el Remove.
        var pac = await db.Pacientes.AsNoTracking()
            .Where(p => p.Id == a.PacienteId)
            .Select(p => new { p.NombreCompleto, p.NumeroDocumento })
            .FirstOrDefaultAsync(ct);
        long? cons = a.Consecutivo;   // consecutivo por SERVICIO (AS-xxxxxx)
        audit.Write(
            db, // IMP-144: el contexto que guarda; sin el, el registro se pierde
            actorUserId: actor,
            actionName: "Asignacion.Eliminada",
            entityName: "Asignacion",
            entityId: a.Id,
            previousValue: new
            {
                asignacionId = a.Id,
                loteId = a.LoteId,
                consecutivo = cons,
                codigoPublico = cons is long cc ? CodigoPublico.Asignacion(cc) : null,
                pacienteId = a.PacienteId,
                pacienteNombre = pac?.NombreCompleto,
                pacienteDoc = pac?.NumeroDocumento,
                servicioId = a.ServicioId,
                nombreServicio = a.NombreServicio,
                tipoServicio = a.TipoServicio,
                cantidad = a.Cantidad,
                sede = a.Sucursal,
                contratoCodigo = a.ContratoCodigo,
                codigoAutorizacion = a.CodigoAutorizacion,
                estado = a.Estado.ToString()
            },
            newValue: null,
            tenantId: a.TenantId,
            reason: string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim());

        await EpisodioAsignacion.DesligarAsync(db, a.Id, ct);
        db.Asignaciones.Remove(a);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ActualizarAsignacionAsync(ActualizarAsignacionRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var a = await db.Asignaciones.FirstOrDefaultAsync(x => x.Id == req.AsignacionId, ct);
        if (a is null) { return false; }

        // Solo se puede editar mientras esta Pendiente (no tomada por Coordinacion ni cerrada).
        // Mismo criterio que EliminarAsignacionAsync para mantener el modelo simple.
        if (a.Estado == AsignacionEstado.Asignado)
        {
            throw new InvalidOperationException(
                "No se puede editar: la asignacion ya esta tomada por Coordinacion.");
        }
        if (a.Estado == AsignacionEstado.Cerrado)
        {
            throw new InvalidOperationException(
                "No se puede editar: la asignacion esta cerrada.");
        }
        var tieneTurnos = await db.AsignacionTurnos.AnyAsync(t => t.AsignacionId == a.Id, ct);
        if (tieneTurnos)
        {
            throw new InvalidOperationException(
                "No se puede editar: la asignacion tiene turnos creados por Coordinacion.");
        }

        // Validaciones basicas (mismo criterio que CrearLote).
        if (req.Cantidad <= 0) { throw new InvalidOperationException("La cantidad debe ser mayor a cero."); }
        if (req.MesVigencia < 1 || req.MesVigencia > 12) { throw new InvalidOperationException("Mes de vigencia invalido."); }
        if (req.MesFinal is short mf && (mf < 1 || mf > 12)) { throw new InvalidOperationException("Mes final invalido."); }
        if (string.IsNullOrWhiteSpace(req.RipsViaIngresoCodigo)
            || string.IsNullOrWhiteSpace(req.RipsViaIngresoNombre))
        {
            throw new InvalidOperationException(
                "Debes indicar Via de ingreso del servicio (dato RIPS obligatorio, Res. 202/2021).");
        }

        a.ServicioId = req.ServicioId;
        a.NombreServicio = req.NombreServicio;
        // Recalcular el codigo RIPS (CUPS sin sufijo d/f) por si cambio el servicio.
        string? codRipsSrv = null;
        if (Guid.TryParse(req.ServicioId, out var srvGid))
        {
            var codSrv = await db.ServiciosContrato.AsNoTracking()
                .Where(s => s.Id == srvGid).Select(s => s.CodigoServicio).FirstOrDefaultAsync(ct);
            codRipsSrv = ServicioCodigo.Base(codSrv);
        }
        else { codRipsSrv = ServicioCodigo.Base(req.ServicioId); }
        a.CodigoRips = codRipsSrv;
        a.TipoServicio = req.TipoServicio;
        a.Modulo = req.Modulo;
        a.Cantidad = req.Cantidad;
        a.ContratoCodigo = req.ContratoCodigo;
        // Si la edicion CAMBIA el numero de autorizacion a uno no vacio, registrar quien lo
        // hizo y por que modulo (Asignaciones). Si no cambia, se conserva el cargador original.
        var autNumAntes = (a.CodigoAutorizacion ?? "").Trim();
        a.CodigoAutorizacion = req.CodigoAutorizacion;
        if (!string.IsNullOrWhiteSpace(req.CodigoAutorizacion)
            && !string.Equals(autNumAntes, req.CodigoAutorizacion!.Trim(), StringComparison.Ordinal))
        {
            a.AutorizacionCargadaPorUserId = actor;
            a.AutorizacionCargadaPorNombre = await ResolverNombreUsuarioAsync(db, actor, ct);
            a.AutorizacionOrigenModulo = "Asignaciones";
            a.AutorizacionCargadaEn = DateTimeOffset.UtcNow;
        }
        a.AnioServicio = req.AnioServicio;
        a.MesVigencia = req.MesVigencia;
        a.MesFinal = req.MesFinal;
        a.FechaInicio = req.FechaInicio;
        a.FechaFinal = req.FechaFinal;
        a.Observaciones = req.Observaciones;
        a.FormatoHistoria = req.FormatoHistoria;
        a.RipsViaIngresoCodigo = req.RipsViaIngresoCodigo;
        a.RipsViaIngresoNombre = req.RipsViaIngresoNombre;

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> ActualizarPagoAsync(
        Guid asignacionId, string tipoPago, string? categoria, decimal? valorSugerido, decimal? valorReal,
        Guid actor, CancellationToken ct = default)
    {
        var tipo = (tipoPago ?? "").Trim().ToUpperInvariant();
        if (tipo is not ("CUOTA" or "COPAGO" or "SIN_CARGO"))
        {
            throw new InvalidOperationException("Tipo de pago invalido: elige Sin cargo, Cuota moderadora o Copago.");
        }
        if (tipo != "SIN_CARGO" && (valorReal is null || valorReal < 0))
        {
            throw new InvalidOperationException("Indica el valor que pago el paciente.");
        }
        if (valorSugerido < 0) { valorSugerido = null; }

        using var db = dbFactory.Create();
        var a = await db.Asignaciones.FirstOrDefaultAsync(x => x.Id == asignacionId, ct);
        if (a is null) { return false; }

        var antes = new { tipoPago = a.TipoPago, categoria = a.CategoriaCopago, valorSugerido = a.ValorPagoSugerido, valorReal = a.ValorPagoReal };
        a.TipoPago = tipo;
        if (tipo == "SIN_CARGO")
        {
            a.CategoriaCopago = null; a.ValorPagoSugerido = null; a.ValorPagoReal = null;
        }
        else
        {
            a.CategoriaCopago = string.IsNullOrWhiteSpace(categoria) ? null : categoria.Trim();
            a.ValorPagoSugerido = valorSugerido;
            a.ValorPagoReal = valorReal;
        }
        long? cons = a.Consecutivo;
        audit.Write(db, actor, "Asignacion.PagoActualizado", nameof(Asignacion), a.Id,
            previousValue: antes,
            newValue: new
            {
                tipoPago = a.TipoPago, categoria = a.CategoriaCopago,
                valorSugerido = a.ValorPagoSugerido, valorReal = a.ValorPagoReal,
                codigoPublico = cons is long cc && cc > 0 ? CodigoPublico.Asignacion(cc) : null,
            },
            tenantId: tenant.TenantId);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> CompletarAutorizacionAsync(
        Guid asignacionId, string codigoAutorizacion, string? pdfAutorizacionUrl,
        Guid actor, string? pdfAutorizacionHash = null, string? origenModulo = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var a = await db.Asignaciones.FirstOrDefaultAsync(x => x.Id == asignacionId, ct);
        if (a is null) { return false; }

        if (string.IsNullOrWhiteSpace(codigoAutorizacion))
        {
            throw new InvalidOperationException("Debes indicar el numero de autorizacion.");
        }

        // Si el contrato exige PDF, debe existir uno (el ya guardado o el que se adjunta ahora).
        var pdfFinal = string.IsNullOrWhiteSpace(pdfAutorizacionUrl) ? a.PdfAutorizacionUrl : pdfAutorizacionUrl;
        var contrato = await db.ContratosAseguradora.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CodigoContrato == a.ContratoCodigo, ct);
        if (contrato is not null && contrato.RequierePdfAutorizacion
            && string.IsNullOrWhiteSpace(pdfFinal))
        {
            throw new InvalidOperationException(
                $"El contrato {a.ContratoCodigo} exige adjuntar el PDF de autorizacion para completar.");
        }

        a.CodigoAutorizacion = codigoAutorizacion.Trim();
        // El hash viaja junto al PDF: solo se actualiza cuando se adjunta uno nuevo
        // (si no se sube PDF, se conserva el hash existente).
        if (!string.IsNullOrWhiteSpace(pdfAutorizacionUrl))
        {
            a.PdfAutorizacionUrl = pdfAutorizacionUrl;
            a.PdfAutorizacionHash = pdfAutorizacionHash;
        }
        a.AutorizacionPendiente = false;

        // Trazabilidad: quien cargo/completo la autorizacion y por que modulo entro.
        // El nombre se denormaliza (como AseguradoraNombre) para listados/Snapshots sin JOIN.
        a.AutorizacionCargadaPorUserId = actor;
        a.AutorizacionCargadaPorNombre = await ResolverNombreUsuarioAsync(db, actor, ct);
        if (!string.IsNullOrWhiteSpace(origenModulo)) { a.AutorizacionOrigenModulo = origenModulo.Trim(); }
        a.AutorizacionCargadaEn = DateTimeOffset.UtcNow;

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<DuplicadoAutorizacionDto> VerificarDuplicadoAutorizacionAsync(
        string? pdfAutorizacionHash, string? codigoAutorizacion,
        Guid? excludeAsignacionId = null, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var hash = string.IsNullOrWhiteSpace(pdfAutorizacionHash) ? null : pdfAutorizacionHash.Trim();
        var numero = string.IsNullOrWhiteSpace(codigoAutorizacion) ? null : codigoAutorizacion.Trim();
        if (hash is null && numero is null)
        {
            return new DuplicadoAutorizacionDto(false, null, false, null);
        }

        // Candidatas: asignaciones del tenant (el query filter aisla el tenant) que
        // coincidan por hash de archivo o por numero de autorizacion, excluyendo la que
        // se esta editando. Solo informamos; no bloqueamos.
        var q = db.Asignaciones.AsNoTracking()
            .Where(a => (hash != null && a.PdfAutorizacionHash == hash)
                     || (numero != null && a.CodigoAutorizacion == numero));
        if (excludeAsignacionId is Guid ex) { q = q.Where(a => a.Id != ex); }

        var rows = await (
            from a in q
            join p in db.Pacientes.AsNoTracking() on a.PacienteId equals p.Id into pj
            from p in pj.DefaultIfEmpty()
            select new
            {
                a.PdfAutorizacionHash,
                a.CodigoAutorizacion,
                PacienteNombre = p != null ? p.NombreCompleto : null,
                Consecutivo = (long?)a.Consecutivo
            }).ToListAsync(ct);

        var porHash = hash is null ? null : rows.FirstOrDefault(r => r.PdfAutorizacionHash == hash);
        var porNumero = numero is null ? null : rows.FirstOrDefault(r => r.CodigoAutorizacion == numero);

        return new DuplicadoAutorizacionDto(
            MatchHash: porHash is not null, HashUsadoEn: DescribirUso(porHash?.PacienteNombre, porHash?.Consecutivo),
            MatchNumero: porNumero is not null, NumeroUsadoEn: DescribirUso(porNumero?.PacienteNombre, porNumero?.Consecutivo));

        // "PACIENTE (AS-000045)" para el aviso al usuario.
        static string? DescribirUso(string? paciente, long? consecutivo)
        {
            if (paciente is null && (consecutivo is null || consecutivo == 0)) { return null; }
            var nom = string.IsNullOrWhiteSpace(paciente) ? "otra asignacion" : paciente!.Trim();
            return consecutivo is long c && c > 0 ? $"{nom} ({CodigoPublico.Asignacion(c)})" : nom;
        }
    }

    public async Task<AutorizacionInfoDto?> GetAutorizacionAsync(Guid asignacionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var row = await (
            from a in db.Asignaciones.AsNoTracking()
            where a.Id == asignacionId
            join p in db.Pacientes.AsNoTracking() on a.PacienteId equals p.Id
            select new
            {
                a.Id, a.CodigoAutorizacion, a.PdfAutorizacionUrl, a.NombreServicio, a.ContratoCodigo,
                p.PrimerNombre, p.PrimerApellido, p.TipoDocumento, p.NumeroDocumento,
                PacienteId = p.Id, p.CodigoPaisTelefono, p.Telefono, p.Email, p.Direccion,
                a.TipoPago, a.CategoriaCopago, a.ValorPagoSugerido, a.ValorPagoReal
            }).FirstOrDefaultAsync(ct);
        if (row is null) { return null; }
        var nombre = ((row.PrimerNombre ?? "") + " " + (row.PrimerApellido ?? "")).Trim();
        var doc = (row.TipoDocumento + " " + row.NumeroDocumento).Trim();
        var tel = string.IsNullOrWhiteSpace(row.Telefono)
            ? null
            : (string.IsNullOrWhiteSpace(row.CodigoPaisTelefono) ? row.Telefono : $"{row.CodigoPaisTelefono} {row.Telefono}");
        return new AutorizacionInfoDto(row.Id, row.CodigoAutorizacion, row.PdfAutorizacionUrl,
            row.NombreServicio, row.ContratoCodigo, nombre, doc,
            row.PacienteId, tel, row.Email, row.Direccion,
            row.TipoPago, row.CategoriaCopago, row.ValorPagoSugerido, row.ValorPagoReal);
    }

    public async Task<bool> ActualizarContactoPacienteAsync(ActualizarContactoPacienteRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (req.PacienteId == Guid.Empty) { return false; }
        var p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == req.PacienteId, ct);
        if (p is null) { return false; }

        // El DbContext es scoped (compartido por el circuito Blazor Server). Si el paciente ya
        // venia rastreado con valores desactualizados en el contexto, EF compararia los nuevos
        // valores contra ese estado en memoria (no contra la BD) y podria OMITIR el UPDATE al
        // creer que el dato "ya coincide" (p.ej. el correo). Refrescamos desde la BD para que
        // los cambios se detecten contra el estado real persistido y el guardado sea fiable.
        await db.ReloadEntityAsync(p, ct);

        var cambio = false;
        if (req.ActualizarTelefono)
        {
            // El telefono puede venir con prefijo de pais ("+57 300..."); lo separamos.
            var (pais, num) = SepararTelefono(req.Telefono);
            p.CodigoPaisTelefono = pais ?? p.CodigoPaisTelefono;
            p.Telefono = num;
            cambio = true;
        }
        if (req.ActualizarCorreo) { p.Email = string.IsNullOrWhiteSpace(req.Correo) ? null : req.Correo.Trim(); cambio = true; }
        if (req.ActualizarDireccion) { p.Direccion = string.IsNullOrWhiteSpace(req.Direccion) ? null : req.Direccion.Trim(); cambio = true; }
        // Segundo telefono del paciente -> campo de emergencia (unico 2do campo de tel existente).
        if (req.ActualizarTelefono2)
        {
            var (_, num2) = SepararTelefono(req.Telefono2);
            p.TelefonoEmergencia = num2;
            cambio = true;
        }
        // Nombre separado en los 4 campos + recomputa NombreCompleto (nombres primero, luego apellidos).
        if (req.ActualizarNombre)
        {
            static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            p.PrimerNombre = N(req.PrimerNombre);
            p.SegundoNombre = N(req.SegundoNombre);
            p.PrimerApellido = N(req.PrimerApellido);
            p.SegundoApellido = N(req.SegundoApellido);
            var completo = string.Join(" ", new[] { p.PrimerNombre, p.SegundoNombre, p.PrimerApellido, p.SegundoApellido }
                .Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!string.IsNullOrWhiteSpace(completo)) { p.NombreCompleto = completo; }
            cambio = true;
        }

        if (!cambio) { return false; }
        await db.SaveChangesAsync(ct);
        return true;
    }

    // Separa un telefono en (codigo pais, numero). "+57 3001234567" -> ("+57","3001234567").
    // Si no hay prefijo, deja el pais en null (se conserva el existente del paciente).
    private static (string? pais, string? numero) SepararTelefono(string? tel)
    {
        if (string.IsNullOrWhiteSpace(tel)) { return (null, null); }
        var t = tel.Trim();
        if (t.StartsWith('+'))
        {
            var sp = t.IndexOf(' ');
            if (sp > 0) { return (t[..sp].Trim(), t[(sp + 1)..].Trim()); }
        }
        return (null, t);
    }

    public async Task<IReadOnlyList<AsignacionListadoDto>> ListarAsignacionesAsync(AsignacionListadoFiltro filtro, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Join principal: asignaciones + paciente (in-tenant por query filter global).
        // El consecutivo publico "AS-000045" sale del propio servicio (a.Consecutivo).
        var q = from a in db.Asignaciones.AsNoTracking()
                join p in db.Pacientes.AsNoTracking() on a.PacienteId equals p.Id
                select new { a, p };

        if (filtro.FechaInicial is DateOnly fi) { q = q.Where(x => x.a.FechaInicio >= fi); }
        if (filtro.FechaFinal is DateOnly ff) { q = q.Where(x => x.a.FechaInicio <= ff); }
        if (filtro.PacienteId is Guid pid) { q = q.Where(x => x.p.Id == pid); }
        if (!string.IsNullOrWhiteSpace(filtro.ContratoCodigo))
        {
            var cc = filtro.ContratoCodigo.Trim().ToLower();
            q = q.Where(x => x.a.ContratoCodigo.ToLower() == cc);
        }
        if (!string.IsNullOrWhiteSpace(filtro.Modulo))
        {
            // Match tolerante a plural/singular final "s" (TS8). El catalogo
            // canonico es singular (TERAPIA, SERVICIO...) pero registros
            // legacy y del import Excel pueden traer plural. Comparo ambas
            // formas quitando la "s" final para que el filtro no pierda
            // datos por diferencia trivial de sufijo.
            var m = filtro.Modulo.Trim().ToLower();
            var mSin = m.EndsWith("s") ? m[..^1] : m;
            q = q.Where(x =>
                (x.a.Modulo != null && (
                    x.a.Modulo.ToLower() == m ||
                    x.a.Modulo.ToLower() == mSin ||
                    (x.a.Modulo.ToLower().EndsWith("s") ? x.a.Modulo.ToLower().Substring(0, x.a.Modulo.Length - 1) : x.a.Modulo.ToLower()) == mSin))
                || x.a.TipoServicio.ToLower() == m
                || x.a.TipoServicio.ToLower() == mSin
                || (x.a.TipoServicio.ToLower().EndsWith("s") ? x.a.TipoServicio.ToLower().Substring(0, x.a.TipoServicio.Length - 1) : x.a.TipoServicio.ToLower()) == mSin);
        }
        if (!string.IsNullOrWhiteSpace(filtro.NombreServicio))
        {
            var ns = filtro.NombreServicio.Trim().ToLower();
            q = q.Where(x => x.a.NombreServicio.ToLower().Contains(ns));
        }
        if (filtro.SoloAutorizacionPendiente)
        {
            q = q.Where(x => x.a.AutorizacionPendiente);
        }
        if (filtro.SoloSinPago)
        {
            // Sin registrar, o cuota/copago sin valor pagado. "SIN_CARGO" = cargado (no paga).
            q = q.Where(x => x.a.TipoPago == null || x.a.TipoPago == ""
                || ((x.a.TipoPago == "CUOTA" || x.a.TipoPago == "COPAGO") && (x.a.ValorPagoReal == null || x.a.ValorPagoReal <= 0)));
        }
        if (!string.IsNullOrWhiteSpace(filtro.CodigoAutorizacionFiltro))
        {
            var ca = filtro.CodigoAutorizacionFiltro.Trim().ToLower();
            q = q.Where(x => x.a.CodigoAutorizacion != null && x.a.CodigoAutorizacion.ToLower().Contains(ca));
        }
        // Filtro por consecutivo del servicio (AS-NNNNNN -> numero). Match exacto.
        if (filtro.ConsecutivoFiltro is long cns)
        {
            q = q.Where(x => x.a.Consecutivo == cns);
        }
        // Filtro por usuario que registro la asignacion (CreatedBy). Match exacto por id.
        if (filtro.CreadoPorUserId is Guid cbu)
        {
            q = q.Where(x => x.a.CreatedBy == cbu);
        }
        if (!string.IsNullOrWhiteSpace(filtro.Sucursal))
        {
            // Sede: Asignacion.Sucursal es el nombre de la sede (string). Las opciones del
            // dropdown salen de ListarSucursalesAsignacionesAsync, asi que coinciden exacto.
            var suc = filtro.Sucursal.Trim();
            q = q.Where(x => x.a.Sucursal == suc);
        }

        // Filtro por aseguradora: se hace via contrato_codigo -> ContratoAseguradora -> AseguradoraId.
        if (filtro.AseguradoraId is Guid ase)
        {
            var codigosContrato = db.ContratosAseguradora.AsNoTracking()
                .Where(c => c.AseguradoraId == ase)
                .Select(c => c.CodigoContrato.ToLower());
            q = q.Where(x => codigosContrato.Contains(x.a.ContratoCodigo.ToLower()));
        }

        var rows = await q
            .OrderByDescending(x => x.a.CreatedAt)
            .Take(2000)
            .Select(x => new
            {
                x.a.Id,
                x.a.CreatedAt,
                Documento = x.p.NumeroDocumento,
                PacienteNombre = x.p.NombreCompleto,
                x.a.ContratoCodigo,
                x.a.NombreServicio,
                x.a.TipoServicio,
                x.a.Modulo,
                x.a.Cantidad,
                Estado = x.a.Estado.ToString(),
                x.a.FechaInicio,
                x.a.FechaFinal,
                x.a.AnioServicio,
                x.a.MesVigencia,
                x.a.MesFinal,
                x.a.CodigoAutorizacion,
                x.a.Observaciones,
                x.a.Sucursal,
                x.a.AutorizacionPendiente,
                x.a.PdfAutorizacionUrl,
                Consecutivo = (long?)x.a.Consecutivo,
                x.a.CreatedBy,
                x.a.TipoPago,
                x.a.ValorPagoReal
            })
            .ToListAsync(ct);

        // Resolver nombre de aseguradora en un segundo pase (evita join que no puede traducir EF Core en algunos casos).
        var codigos = rows.Select(r => r.ContratoCodigo).Distinct().ToList();
        var mapaAseguradora = await (from c in db.ContratosAseguradora.AsNoTracking()
                                     join a in db.Aseguradoras.AsNoTracking() on c.AseguradoraId equals a.Id
                                     where codigos.Contains(c.CodigoContrato)
                                     select new { c.CodigoContrato, AseguradoraNombre = a.Nombre })
                                    .ToListAsync(ct);
        var mapa = mapaAseguradora
            .GroupBy(x => x.CodigoContrato)
            .ToDictionary(g => g.Key, g => g.First().AseguradoraNombre, StringComparer.OrdinalIgnoreCase);

        // NOMBRE del usuario que registro la asignacion (CreatedBy -> platform_user).
        // Segundo pase como la aseguradora: resuelve los ids distintos en bloque.
        var creadorIds = rows.Where(r => r.CreatedBy is not null).Select(r => r.CreatedBy!.Value).Distinct().ToList();
        var creadores = new Dictionary<Guid, string>();
        if (creadorIds.Count > 0)
        {
            var pus = await db.PlatformUsers.AsNoTracking()
                .Where(u => creadorIds.Contains(u.Id))
                .Select(u => new { u.Id, u.DisplayName, u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido, u.Username, u.Email })
                .ToListAsync(ct);
            foreach (var pu in pus)
            {
                creadores[pu.Id] = NombreUsuario(pu.DisplayName, pu.PrimerNombre, pu.SegundoNombre, pu.PrimerApellido, pu.SegundoApellido, pu.Username, pu.Email);
            }
        }

        return rows.Select(r => new AsignacionListadoDto(
            r.Id, r.CreatedAt,
            r.Documento, r.PacienteNombre,
            r.ContratoCodigo, mapa.TryGetValue(r.ContratoCodigo, out var an) ? an : null,
            r.NombreServicio, r.TipoServicio, r.Modulo,
            r.Cantidad, r.Estado,
            r.FechaInicio, r.FechaFinal,
            r.AnioServicio, r.MesVigencia, r.MesFinal,
            r.CodigoAutorizacion, r.Observaciones,
            r.Sucursal,
            r.AutorizacionPendiente, r.PdfAutorizacionUrl,
            r.Consecutivo,
            r.CreatedBy is Guid cb && creadores.TryGetValue(cb, out var cn) ? cn : null,
            r.TipoPago, r.ValorPagoReal)).ToList();
    }

    // Construye el nombre visible de un usuario a partir de los campos del PlatformUser
    // (mismo criterio que FacturacionSnapshotService): DisplayName -> nombres+apellidos
    // -> Username -> Email.
    private static string NombreUsuario(
        string? displayName, string? primerNombre, string? segundoNombre,
        string? primerApellido, string? segundoApellido, string? username, string email)
    {
        if (!string.IsNullOrWhiteSpace(displayName)) { return displayName.Trim(); }
        var full = string.Join(" ", new[] { primerNombre, segundoNombre, primerApellido, segundoApellido }
            .Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x!.Trim()));
        if (!string.IsNullOrWhiteSpace(full)) { return full; }
        if (!string.IsNullOrWhiteSpace(username)) { return username.Trim(); }
        return email;
    }

    // Resuelve el nombre visible de un usuario (platform_user) por id, para denormalizarlo
    // al cargar la autorizacion. Null si no hay usuario o no se encuentra.
    private static async Task<string?> ResolverNombreUsuarioAsync(
        IApplicationDbContext db, Guid? userId, CancellationToken ct)
    {
        if (userId is not Guid uid) { return null; }
        var u = await db.PlatformUsers.AsNoTracking()
            .Where(x => x.Id == uid)
            .Select(x => new { x.DisplayName, x.PrimerNombre, x.SegundoNombre, x.PrimerApellido, x.SegundoApellido, x.Username, x.Email })
            .FirstOrDefaultAsync(ct);
        return u is null
            ? null
            : NombreUsuario(u.DisplayName, u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido, u.Username, u.Email);
    }

    public async Task<IReadOnlyList<UsuarioCreadorDto>> ListarUsuariosCreadoresAsignacionesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Ids distintos de usuarios que han creado al menos una asignacion del tenant.
        var ids = await db.Asignaciones.AsNoTracking()
            .Where(a => a.CreatedBy != null)
            .Select(a => a.CreatedBy!.Value)
            .Distinct()
            .ToListAsync(ct);
        if (ids.Count == 0) { return new List<UsuarioCreadorDto>(); }

        var pus = await db.PlatformUsers.AsNoTracking()
            .Where(u => ids.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido, u.Username, u.Email })
            .ToListAsync(ct);

        return pus
            .Select(pu => new UsuarioCreadorDto(
                pu.Id,
                NombreUsuario(pu.DisplayName, pu.PrimerNombre, pu.SegundoNombre, pu.PrimerApellido, pu.SegundoApellido, pu.Username, pu.Email)))
            .OrderBy(x => x.Nombre, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<string>> ListarSucursalesAsignacionesAsync(CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        return await db.Asignaciones.AsNoTracking()
            .Where(a => a.Sucursal != null && a.Sucursal != "")
            .Select(a => a.Sucursal)
            .Distinct()
            .OrderBy(s => s)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<AsignacionPendienteDto>> ListarPendientesAsync(
        IReadOnlyList<string> modulosPermitidos,
        AsignacionEstadoFiltro estado = AsignacionEstadoFiltro.Pendientes,
        int? anio = null, int? mesVigencia = null,
        string? noOrden = null, string? documentoPaciente = null,
        string? sucursalNombre = null,
        string? aseguradoraNombre = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Sin modulos permitidos -> grid vacio (el usuario no es coordinador de ningun modulo).
        if (modulosPermitidos is null || modulosPermitidos.Count == 0)
        {
            return Array.Empty<AsignacionPendienteDto>();
        }

        var permisos = ExpandirSinonimosModulo(modulosPermitidos);

        // Asignaciones cuyo Modulo (o TipoServicio como fallback) esta entre los permitidos.
        var q = db.Asignaciones.AsNoTracking()
            .Where(a => (a.Modulo != null && permisos.Contains(a.Modulo.ToUpper()))
                     || permisos.Contains(a.TipoServicio.ToUpper()));

        // Filtro por estado equivalente al cmbEstado del legacy (ctrlCoordinador.ascx.vb).
        switch (estado)
        {
            case AsignacionEstadoFiltro.Pendientes:
                q = q.Where(a => a.Estado == AsignacionEstado.Pendiente);
                break;
            case AsignacionEstadoFiltro.Asignados:
                q = q.Where(a => a.Estado != AsignacionEstado.Pendiente);
                break;
            case AsignacionEstadoFiltro.Todos:
                // sin filtro adicional
                break;
        }

        if (anio is int ay) { q = q.Where(a => a.AnioServicio == (short)ay); }
        if (mesVigencia is int mv && mv >= 1 && mv <= 12) { q = q.Where(a => a.MesVigencia == (short)mv); }
        if (!string.IsNullOrWhiteSpace(noOrden))
        {
            var n = noOrden.Trim();
            q = q.Where(a => a.CodigoAutorizacion != null && a.CodigoAutorizacion.Contains(n));
        }
        if (!string.IsNullOrWhiteSpace(documentoPaciente))
        {
            var d = documentoPaciente.Trim();
            q = q.Where(a => a.Paciente != null && a.Paciente.NumeroDocumento.Contains(d));
        }
        if (!string.IsNullOrWhiteSpace(sucursalNombre))
        {
            // El coordinador solo debe ver pacientes asignados en SU sede. Las
            // asignaciones guardan la sucursal como string (varchar 40); el caller
            // resuelve el nombre desde el claim sucursal_id. Si pasa null, no se filtra
            // (admin global, vista historica, etc.).
            var s = sucursalNombre.Trim();
            q = q.Where(a => a.Sucursal == s);
        }
        if (!string.IsNullOrWhiteSpace(aseguradoraNombre))
        {
            // Filtro por EPS/aseguradora del paciente (mismo nombre que se muestra en
            // la grilla, tomado de Paciente.Aseguradora.Nombre). El caller pasa null
            // cuando no se eligio ninguna.
            var asg = aseguradoraNombre.Trim();
            q = q.Where(a => a.Paciente != null && a.Paciente.Aseguradora != null
                          && a.Paciente.Aseguradora.Nombre == asg);
        }

        var asigs = await q
            .OrderByDescending(a => a.CreatedAt)
            .Take(200)
            .ToListAsync(ct);

        // Resolver paciente (nombre + documento + tipoDoc) en una segunda query.
        var pacIds = asigs.Select(a => a.PacienteId).Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking()
            .Where(p => pacIds.Contains(p.Id))
            .Select(p => new
            {
                p.Id,
                p.NumeroDocumento,
                p.NombreCompleto,
                p.TipoDocumento,
                Aseguradora = p.Aseguradora != null ? p.Aseguradora.Nombre : null
            })
            .ToDictionaryAsync(p => p.Id, p => p, ct);

        // Suma de turnos ya creados por asignacion -> para mostrar "Parcial" en el grid
        // cuando hay turnos coordinados pero aun no completan la cantidad pedida.
        var asigIds = asigs.Select(a => a.Id).ToList();
        var turnosPorAsig = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => asigIds.Contains(t.AsignacionId))
            .GroupBy(t => t.AsignacionId)
            .Select(g => new { AsignacionId = g.Key, Total = g.Sum(t => t.Cantidad) })
            .ToDictionaryAsync(x => x.AsignacionId, x => x.Total, ct);

        // Resolver Especialidad del catalogo ServicioContrato. Asignacion.ServicioId guarda
        // el GUID del ServicioContrato (como string), asi que el lookup es por Guid -> Especialidad.
        var servicioGuids = asigs
            .Select(a => Guid.TryParse(a.ServicioId, out var g) ? g : Guid.Empty)
            .Where(g => g != Guid.Empty)
            .Distinct()
            .ToList();
        var espDict = await db.ServiciosContrato.AsNoTracking()
            .Where(sc => servicioGuids.Contains(sc.Id))
            .Select(sc => new { sc.Id, sc.Especialidad })
            .ToDictionaryAsync(x => x.Id, x => x.Especialidad, ct);

        // El "Orden" visible en la grilla es un numero corrido por created_at (mas reciente primero -> 1, 2, ...).
        var orderedById = asigs
            .Select((a, idx) => new { a.Id, Orden = idx + 1 })
            .ToDictionary(x => x.Id, x => x.Orden);

        return asigs.Select(a =>
        {
            pacs.TryGetValue(a.PacienteId, out var p);
            turnosPorAsig.TryGetValue(a.Id, out var coordinados);
            return new AsignacionPendienteDto(
                a.Id,
                orderedById[a.Id],
                p?.NombreCompleto ?? "(sin paciente)",
                p?.NumeroDocumento ?? "",
                p?.TipoDocumento ?? "",
                a.NombreServicio,
                a.Cantidad,
                a.Observaciones,
                a.TipoServicio,
                a.ContratoCodigo,
                a.ServicioId,
                a.FechaInicio,
                a.FechaFinal,
                a.CodigoAutorizacion,
                a.CreatedAt,
                a.Estado.ToString(),
                coordinados,
                Guid.TryParse(a.ServicioId, out var sgid) && espDict.TryGetValue(sgid, out var esp) ? esp : null,
                a.PdfAutorizacionUrl,
                a.Sucursal,
                p?.Aseguradora);
        }).ToList();
    }

    public async Task<IReadOnlyList<EspecialistaDto>> ListarEspecialistasPorModuloAsync(string modulo, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Filtro por tipo de profesional cuyo Nombre haga match (case-insensitive) con el modulo.
        var moduloUpper = (modulo ?? "").Trim().ToUpperInvariant();
        if (moduloUpper.Length == 0) { return Array.Empty<EspecialistaDto>(); }

        // 1) tipos que matchean por nombre. Match tolerante plural/singular
        // final "s" (TS8): "TERAPIAS" del filtro debe encontrar tipos
        // catalogo "TERAPIA" y viceversa.
        var moduloSin = moduloUpper.EndsWith("S") ? moduloUpper[..^1] : moduloUpper;
        var tipoIdsMatch = await db.TiposProfesional.AsNoTracking()
            .Where(t => t.Activo)
            .Where(t =>
                t.Nombre.ToUpper() == moduloUpper ||
                t.Nombre.ToUpper() == moduloSin ||
                (t.Nombre.ToUpper().EndsWith("S") ? t.Nombre.ToUpper().Substring(0, t.Nombre.Length - 1) : t.Nombre.ToUpper()) == moduloSin)
            .Select(t => t.Id)
            .ToListAsync(ct);

        var qProf = db.Profesionales.AsNoTracking().AsQueryable();

        // Si hay tipo coincidente, filtrar; si no, devolver TODOS los profesionales del tenant.
        if (tipoIdsMatch.Count > 0)
        {
            qProf = qProf.Where(p => p.TipoProfesionalId != null && tipoIdsMatch.Contains(p.TipoProfesionalId.Value));
        }

        var lista = await qProf.OrderBy(p => p.NombreCompleto).Take(500).ToListAsync(ct);

        // Resolver nombre del tipo para la columna del dropdown.
        var tipoIds = lista.Where(p => p.TipoProfesionalId != null).Select(p => p.TipoProfesionalId!.Value).Distinct().ToList();
        var tiposDict = tipoIds.Count > 0
            ? await db.TiposProfesional.AsNoTracking().Where(t => tipoIds.Contains(t.Id))
                .ToDictionaryAsync(t => t.Id, t => t.Nombre, ct)
            : new Dictionary<Guid, string>();

        return lista.Select(p => new EspecialistaDto(
            p.Id,
            p.NumeroDocumento,
            p.NombreCompleto,
            p.TipoProfesionalId is Guid tid && tiposDict.TryGetValue(tid, out var tn) ? tn : null)).ToList();
    }

    public async Task<decimal?> ObtenerTarifaServicioAsync(string contratoCodigo, string codigoServicio, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (string.IsNullOrWhiteSpace(contratoCodigo) || string.IsNullOrWhiteSpace(codigoServicio)) { return null; }
        var c = contratoCodigo.Trim();
        var s = codigoServicio.Trim();
        // Join ServicioContrato -> ContratoAseguradora por CodigoContrato. La asignacion
        // guarda el ContratoCodigo (texto) y el CodigoServicio (texto), no los GUID, por
        // eso resolvemos por codigos.
        return await db.ServiciosContrato.AsNoTracking()
            .Join(db.ContratosAseguradora.AsNoTracking(), sv => sv.ContratoId, ct2 => ct2.Id, (sv, ct2) => new { sv, ct2 })
            .Where(x => x.ct2.CodigoContrato == c && x.sv.CodigoServicio == s)
            .Select(x => x.sv.Tarifa)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<PaqueteAsignadoDto>> ListarPaquetesDelPacienteAsync(
        Guid pacienteId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // Agrupamos por PaqueteInstanciaId — cada lote es un "paquete asignado".
        // Traemos totalServicios (COUNT), el valor pactado (SUM ya que solo una fila lo lleva)
        // y la fecha de creacion mas temprana del lote para orden descendente.
        // OrderBy client-side: EF Core no traduce OrderByDescending sobre propiedad
        // de DTO despues del Select.
        var filas = await db.Asignaciones.AsNoTracking()
            .Where(a => a.PacienteId == pacienteId && a.PaqueteInstanciaId != null && a.PaqueteCodigo != null)
            .GroupBy(a => new { InstanciaId = a.PaqueteInstanciaId!.Value, Codigo = a.PaqueteCodigo! })
            .Select(g => new
            {
                g.Key.InstanciaId,
                g.Key.Codigo,
                Total = g.Count(),
                Valor = g.Sum(x => x.PaqueteValorPactado),
                CreadoEn = g.Min(x => x.CreatedAt)
            })
            .ToListAsync(ct);
        return filas
            .OrderByDescending(x => x.CreadoEn)
            .Select(x => new PaqueteAsignadoDto(x.InstanciaId, x.Codigo, x.Total, x.Valor, x.CreadoEn))
            .ToList();
    }

    public async Task<PaqueteDeServicioDto?> GetPaqueteDeLaAsignacionAsync(
        Guid asignacionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var datos = await db.Asignaciones.AsNoTracking()
            .Where(a => a.Id == asignacionId
                     && a.PaqueteInstanciaId != null
                     && a.PaqueteCodigo != null)
            .Select(a => new { InstanciaId = a.PaqueteInstanciaId!.Value, Codigo = a.PaqueteCodigo! })
            .FirstOrDefaultAsync(ct);
        if (datos is null) { return null; }

        var nombre = await db.Paquetes.AsNoTracking()
            .Where(p => p.Codigo == datos.Codigo)
            .Select(p => p.Nombre)
            .FirstOrDefaultAsync(ct);
        return new PaqueteDeServicioDto(datos.InstanciaId, datos.Codigo, nombre ?? datos.Codigo);
    }

    public async Task<PaqueteExpansionDto?> ObtenerPaqueteExpansionAsync(
        Guid paqueteId, string contratoCodigo, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var pkg = await db.Paquetes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == paqueteId, ct);
        if (pkg is null) { return null; }

        // Fuente de verdad: los servicios que la aseguradora realmente pacto con
        // este paquete en el contrato del paciente (ServicioContrato.PaqueteId).
        // NO usamos paquete_servicios (catalogo global) como fuente de "esperados"
        // porque el operador solo puede agregar al carrito servicios que existen
        // en su contrato — si el catalogo global tuviera 14 codigos pero la EPS
        // solo pacto 3, el mensaje "faltantes" mencionaria codigos imposibles de
        // agregar. Ver diagnostico usuario 2026-07-24.
        //
        // Enriquecemos con Cantidad canonica del catalogo global (paquete_servicios)
        // cuando el codigo coincide; si no hay entrada canonica caemos a Cantidad=1.
        var contratados = await db.ServiciosContrato.AsNoTracking()
            .Join(db.ContratosAseguradora.AsNoTracking(), s => s.ContratoId, c => c.Id, (s, c) => new { s, c })
            .Where(x => x.c.CodigoContrato == contratoCodigo
                     && x.s.PaqueteId == paqueteId
                     && !string.IsNullOrEmpty(x.s.CodigoServicio))
            .OrderBy(x => x.s.CodigoServicio)
            .Select(x => new { x.s.Id, x.s.CodigoServicio, x.s.Descripcion, x.s.Modulo, x.s.Tarifa })
            .ToListAsync(ct);
        if (contratados.Count == 0)
        {
            return new PaqueteExpansionDto(pkg.Id, pkg.Codigo, pkg.Nombre, pkg.Precio, Array.Empty<PaqueteExpansionItemDto>());
        }

        var codigosContratados = contratados.Select(x => x.CodigoServicio!).ToList();
        var cantidadCanonicaPorCodigo = await db.PaqueteServicios.AsNoTracking()
            .Where(x => x.PaqueteId == paqueteId && codigosContratados.Contains(x.Codigo))
            .Select(x => new { x.Codigo, x.Cantidad })
            .ToDictionaryAsync(x => x.Codigo, x => x.Cantidad, ct);

        var items = new List<PaqueteExpansionItemDto>(contratados.Count);
        foreach (var sc in contratados)
        {
            var cantidad = cantidadCanonicaPorCodigo.TryGetValue(sc.CodigoServicio!, out var c) ? c : 1;
            items.Add(new PaqueteExpansionItemDto(
                sc.CodigoServicio!,
                sc.Descripcion ?? sc.CodigoServicio!,
                sc.Modulo ?? "",
                sc.Modulo,
                cantidad,
                sc.Id,
                sc.Tarifa));
        }
        return new PaqueteExpansionDto(pkg.Id, pkg.Codigo, pkg.Nombre, pkg.Precio, items);
    }

    public async Task<IReadOnlyList<TurnoCoordinadoDto>> ListarTurnosAsync(Guid asignacionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var turnos = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => t.AsignacionId == asignacionId)
            .OrderBy(t => t.CreatedAt)
            .ToListAsync(ct);
        if (turnos.Count == 0) { return Array.Empty<TurnoCoordinadoDto>(); }

        var profIds = turnos.Select(t => t.ProfesionalId).Distinct().ToList();
        var profDict = await db.Profesionales.AsNoTracking()
            .Where(p => profIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);

        return turnos.Select(t => new TurnoCoordinadoDto(
            t.Id, t.ProfesionalId,
            profDict.TryGetValue(t.ProfesionalId, out var n) ? n : "(desconocido)",
            t.Cantidad, t.HorasPorTurno, t.FechaInicio, t.MesAsignar, t.Tarifa)).ToList();
    }

    public async Task<int> AsignarServicioAsync(AsignarServicioRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        if (req.Turnos is null || req.Turnos.Count == 0) { throw new InvalidOperationException("Debe agregar al menos un turno antes de asignar."); }

        var asig = await db.Asignaciones.FirstOrDefaultAsync(a => a.Id == req.AsignacionId, ct)
            ?? throw new InvalidOperationException("Asignacion no encontrada.");

        // Validaciones por turno + suma total.
        var sumaNueva = 0;
        foreach (var t in req.Turnos)
        {
            if (t.Cantidad <= 0) { throw new InvalidOperationException("Cada turno debe tener cantidad > 0."); }
            if (t.ProfesionalId == Guid.Empty) { throw new InvalidOperationException("Cada turno debe tener profesional."); }
            sumaNueva += t.Cantidad;
        }

        // Sumar turnos ya existentes para no exceder la cantidad de la asignacion.
        var sumaExistente = await db.AsignacionTurnos
            .Where(x => x.AsignacionId == req.AsignacionId)
            .SumAsync(x => (int?)x.Cantidad, ct) ?? 0;

        var totalProyectado = sumaExistente + sumaNueva;
        if (totalProyectado > asig.Cantidad)
        {
            throw new InvalidOperationException(
                $"La suma de turnos ({totalProyectado}) supera la cantidad del servicio ({asig.Cantidad}).");
        }

        // Turnos con TurnoProgramacionId requieren cargar el grid una vez para
        // materializar las sesiones. Cacheamos por id para no re-parsear varias veces.
        var progIds = req.Turnos
            .Where(x => x.TurnoProgramacionId is Guid)
            .Select(x => x.TurnoProgramacionId!.Value)
            .Distinct().ToList();
        var progsMap = progIds.Count == 0
            ? new Dictionary<Guid, TurnoProgramacion>()
            : await db.TurnoProgramaciones.AsNoTracking()
                .Where(p => progIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p, ct);

        // Insertar los nuevos turnos. Modelo de negocio: cada turno individual produce
        // UN registro independiente en asignacion_turnos. Los turnos que traen
        // TurnoProgramacionId materializan sesiones con tipo/horas del grid;
        // el resto se guardan como turnos vacios (flujo manual).
        foreach (var t in req.Turnos)
        {
            if (t.TurnoProgramacionId is Guid progId && !string.IsNullOrWhiteSpace(t.TurnoRowNombre))
            {
                if (!progsMap.TryGetValue(progId, out var prog))
                {
                    throw new InvalidOperationException("Programacion no encontrada al guardar.");
                }
                var diaArranque = t.DiaArranque ?? 1;
                CrearTurnoDesdeGrid(db, prog, asig, t.ProfesionalId, t.TurnoRowNombre!, diaArranque, tid, t.Tarifa);
            }
            else
            {
                for (int i = 0; i < t.Cantidad; i++)
                {
                    db.AsignacionTurnos.Add(new AsignacionTurno
                    {
                        TenantId = tid,
                        AsignacionId = req.AsignacionId,
                        ProfesionalId = t.ProfesionalId,
                        Cantidad = 1,
                        HorasPorTurno = t.HorasPorTurno,
                        FechaInicio = t.FechaInicio,
                        MesAsignar = t.MesAsignar,
                        HoraInicio = t.HoraInicio,
                        Tarifa = t.Tarifa,
                        // PQ6: denormalizar campos de paquete desde la Asignacion
                        // para poder GROUP BY paquete_instancia_id en reportes.
                        PaqueteInstanciaId = asig.PaqueteInstanciaId,
                        PaqueteCodigo = asig.PaqueteCodigo,
                        PaqueteValorPactado = asig.PaqueteValorPactado
                    });
                }
            }
        }

        // Si la suma total iguala la cantidad del servicio, o si se aplico una
        // programacion (que ignora Cantidad por decision explicita), marcar
        // como Asignado.
        if (totalProyectado == asig.Cantidad || progIds.Count > 0)
        {
            asig.Estado = AsignacionEstado.Asignado;
        }

        await db.SaveChangesAsync(ct);
        return req.Turnos.Count;
    }

    /// <summary>Materializa un asignacion_turno + sus sesiones desde una fila del
    /// grid de una TurnoProgramacion. Se usa desde AsignarServicioAsync (via carrito
    /// con turnos de programacion). Muta el DbContext; el SaveChanges lo llama el
    /// caller.</summary>
    private void CrearTurnoDesdeGrid(
        IApplicationDbContext db, TurnoProgramacion prog, Asignacion asig, Guid profesionalId, string rowNombre,
        int diaArranque, Guid tid, decimal? tarifa)
    {
        var grid = System.Text.Json.JsonDocument.Parse(prog.GridDataJson).RootElement;
        int diasEnMes = DateTime.DaysInMonth(prog.Anio, prog.Mes);
        if (diaArranque < 1 || diaArranque > diasEnMes)
        {
            throw new InvalidOperationException($"Dia de arranque fuera del mes ({diasEnMes} dias).");
        }

        var at = new AsignacionTurno
        {
            TenantId = tid,
            AsignacionId = asig.Id,
            ProfesionalId = profesionalId,
            Cantidad = 1,
            MesAsignar = (short)prog.Mes,
            FechaInicio = new DateOnly(prog.Anio, prog.Mes, diaArranque),
            TurnoProgramacionId = prog.Id,
            TurnoRowNombre = rowNombre,
            Tarifa = tarifa,
            // PQ6: denormalizar campos de paquete desde la Asignacion.
            PaqueteInstanciaId = asig.PaqueteInstanciaId,
            PaqueteCodigo = asig.PaqueteCodigo,
            PaqueteValorPactado = asig.PaqueteValorPactado
        };
        db.AsignacionTurnos.Add(at);

        if (grid.TryGetProperty("dias", out var diasProp)
            && diasProp.ValueKind == System.Text.Json.JsonValueKind.Object
            && diasProp.TryGetProperty(rowNombre, out var celdasRow)
            && celdasRow.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            int sessionNo = 1;
            for (int d = diaArranque; d <= diasEnMes; d++)
            {
                if (!celdasRow.TryGetProperty(d.ToString(), out var celda)) { continue; }
                string? tipoCodigo = celda.TryGetProperty("tipo", out var t) ? t.GetString() : null;
                decimal? horas = celda.TryGetProperty("horas", out var h) && h.TryGetDecimal(out var hv) ? hv : (decimal?)null;
                if (string.IsNullOrEmpty(tipoCodigo)) { continue; }
                db.AsignacionTurnoSesiones.Add(new AsignacionTurnoSesion
                {
                    TenantId = tid,
                    AsignacionTurno = at,
                    SessionNo = sessionNo++,
                    FechaAtencion = new DateOnly(prog.Anio, prog.Mes, d),
                    TipoTurnoCodigo = tipoCodigo,
                    Horas = horas
                });
            }
        }
    }

    // ---------------- Aplicar programacion (Turnos) ----------------

    public async Task<IReadOnlyList<TurnoProgramacionCardDto>> ListarProgramacionesElegiblesAsync(
        Guid asignacionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { return Array.Empty<TurnoProgramacionCardDto>(); }

        var asig = await db.Asignaciones.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == asignacionId, ct);
        if (asig is null) { return Array.Empty<TurnoProgramacionCardDto>(); }

        // Filtrar por (Anio, Mes) de la asignacion. Sede N:N y TipoServicio se filtran
        // en memoria porque el nombre viene de otras tablas y queremos matching flexible.
        int? anio = asig.AnioServicio is short a ? a : null;
        int? mes = asig.MesVigencia is short m ? m : null;

        var q = db.TurnoProgramaciones.AsNoTracking().Where(p => p.Activa);
        if (anio is int ay) { q = q.Where(p => p.Anio == ay); }
        if (mes is int mv) { q = q.Where(p => p.Mes == mv); }

        var raw = await q
            .Include(p => p.Sucursales)
            .OrderBy(p => p.Nombre).ToListAsync(ct);

        // Resolver nombres de sedes vinculadas (todas las N:N presentes).
        var sedeIds = raw.SelectMany(p => p.Sucursales.Select(s => s.SucursalId)).Distinct().ToList();
        var sedesMap = await db.Sucursales.AsNoTracking()
            .Where(s => sedeIds.Contains(s.Id))
            .Select(s => new { s.Id, s.Nombre })
            .ToDictionaryAsync(s => s.Id, s => s.Nombre, ct);

        var tipoIds = raw.Where(p => p.TipoServicioId.HasValue).Select(p => p.TipoServicioId!.Value).Distinct().ToList();
        var tiposMap = await db.CatalogosTipoServicio.AsNoTracking()
            .Where(t => tipoIds.Contains(t.Id))
            .Select(t => new { t.Id, t.Codigo })
            .ToDictionaryAsync(t => t.Id, t => t.Codigo, ct);

        // Sede de la asignacion (para filtrar N:N). asig.Sucursal es un string
        // (varchar 40) — buscamos el Id resolviendo por nombre. Si el paciente no
        // tiene sede en la asignacion, no filtramos por sede.
        Guid? asigSedeId = null;
        if (!string.IsNullOrWhiteSpace(asig.Sucursal))
        {
            var s = asig.Sucursal.Trim();
            // Matching tolerante: exacto primero, luego contains bidireccional
            // (para casos legacy donde asignacion tiene "CALI" y sucursal es
            // "SANTIAGO DE CALI"). Todo case-insensitive.
            var todas = await db.Sucursales.AsNoTracking()
                .Select(x => new { x.Id, x.Nombre })
                .ToListAsync(ct);
            var exact = todas.FirstOrDefault(x =>
                string.Equals(x.Nombre, s, StringComparison.OrdinalIgnoreCase));
            asigSedeId = exact?.Id
                ?? todas.FirstOrDefault(x =>
                    x.Nombre.Contains(s, StringComparison.OrdinalIgnoreCase)
                    || s.Contains(x.Nombre, StringComparison.OrdinalIgnoreCase))?.Id;
        }

        var asigTipo = asig.TipoServicio?.ToUpperInvariant();

        var result = new List<TurnoProgramacionCardDto>();
        foreach (var p in raw)
        {
            var tipo = p.TipoServicioId is Guid tsid ? tiposMap.GetValueOrDefault(tsid) : null;
            // Matching tolerante de tipo: normaliza plural/singular
            // ("TERAPIAS" == "TERAPIA", "CONSULTAS" == "CONSULTA", etc.).
            if (!string.IsNullOrEmpty(tipo) && !string.IsNullOrEmpty(asigTipo)
                && !TiposCoinciden(tipo, asigTipo))
            {
                continue;
            }
            // Regla dura N:N: la programacion es elegible si su lista de sedes
            // contiene la sede de la asignacion. Si la asignacion no tiene sede
            // resuelta, permitimos cualquier programacion (fallback conservador).
            if (asigSedeId is Guid aSid && !p.Sucursales.Any(s => s.SucursalId == aSid))
            {
                continue;
            }
            var nombresSedes = p.Sucursales
                .Select(s => sedesMap.TryGetValue(s.SucursalId, out var n) ? n : "?")
                .OrderBy(n => n).ToList();
            var sedeNombreDisplay = nombresSedes.Count switch
            {
                0 => null,
                1 => nombresSedes[0],
                2 => $"{nombresSedes[0]}, {nombresSedes[1]}",
                _ => $"{nombresSedes.Count} sedes"
            };
            int numTurnos = ContarTurnosEnGrid(p.GridDataJson);
            result.Add(new TurnoProgramacionCardDto(
                p.Id, p.Nombre, p.Anio, p.Mes, sedeNombreDisplay, tipo, numTurnos, p.GridDataJson));
        }
        return result;
    }

    public async Task<AplicarProgramacionResult> AplicarProgramacionAsync(
        AplicarProgramacionRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin tenant activo."); }
        if (req.DiaArranque < 1 || req.DiaArranque > 31)
        {
            throw new InvalidOperationException("El dia de arranque debe estar entre 1 y 31.");
        }
        if (req.ProfesionalPorFila is null || req.ProfesionalPorFila.Count == 0)
        {
            throw new InvalidOperationException("Debe asignar al menos un profesional a una fila.");
        }

        var asig = await db.Asignaciones.FirstOrDefaultAsync(a => a.Id == req.AsignacionId, ct)
            ?? throw new InvalidOperationException("Asignacion no encontrada.");
        var prog = await db.TurnoProgramaciones.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == req.ProgramacionId, ct)
            ?? throw new InvalidOperationException("Programacion no encontrada.");

        var grid = System.Text.Json.JsonDocument.Parse(prog.GridDataJson).RootElement;
        var turnos = grid.TryGetProperty("turnos", out var tArr) && tArr.ValueKind == System.Text.Json.JsonValueKind.Array
            ? tArr.EnumerateArray().Select(x => x.GetString() ?? "").Where(s => s.Length > 0).ToList()
            : new List<string>();
        if (turnos.Count == 0) { throw new InvalidOperationException("La programacion no tiene turnos configurados."); }

        int diasEnMes = DateTime.DaysInMonth(prog.Anio, prog.Mes);
        if (req.DiaArranque > diasEnMes)
        {
            throw new InvalidOperationException($"El dia de arranque supera los dias del mes ({diasEnMes}).");
        }

        var diasProp = grid.TryGetProperty("dias", out var dObj) && dObj.ValueKind == System.Text.Json.JsonValueKind.Object
            ? dObj : default;

        int turnosCreados = 0, sesionesCreadas = 0, sesionesDescanso = 0;

        foreach (var rowNombre in turnos)
        {
            if (!req.ProfesionalPorFila.TryGetValue(rowNombre, out var profId) || profId == Guid.Empty)
            {
                // Fila sin profesional asignado: se salta (no obligamos a cubrir todas).
                continue;
            }

            var at = new AsignacionTurno
            {
                TenantId = tid,
                AsignacionId = req.AsignacionId,
                ProfesionalId = profId,
                Cantidad = 1,
                MesAsignar = (short)prog.Mes,
                FechaInicio = new DateOnly(prog.Anio, prog.Mes, req.DiaArranque),
                TurnoProgramacionId = prog.Id,
                TurnoRowNombre = rowNombre,
                // PQ6: denormalizar campos de paquete desde la Asignacion.
                PaqueteInstanciaId = asig.PaqueteInstanciaId,
                PaqueteCodigo = asig.PaqueteCodigo,
                PaqueteValorPactado = asig.PaqueteValorPactado
            };
            db.AsignacionTurnos.Add(at);
            turnosCreados++;

            if (diasProp.ValueKind == System.Text.Json.JsonValueKind.Object
                && diasProp.TryGetProperty(rowNombre, out var celdasRow)
                && celdasRow.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                int sessionNo = 1;
                for (int d = req.DiaArranque; d <= diasEnMes; d++)
                {
                    if (!celdasRow.TryGetProperty(d.ToString(), out var celda)) { continue; }
                    string? tipoCodigo = celda.TryGetProperty("tipo", out var t) ? t.GetString() : null;
                    decimal? horas = celda.TryGetProperty("horas", out var h) && h.TryGetDecimal(out var hv) ? hv : (decimal?)null;
                    if (string.IsNullOrEmpty(tipoCodigo)) { continue; }
                    db.AsignacionTurnoSesiones.Add(new AsignacionTurnoSesion
                    {
                        TenantId = tid,
                        AsignacionTurno = at,
                        SessionNo = sessionNo++,
                        FechaAtencion = new DateOnly(prog.Anio, prog.Mes, d),
                        TipoTurnoCodigo = tipoCodigo,
                        Horas = horas
                    });
                    if (string.Equals(tipoCodigo, "L", StringComparison.OrdinalIgnoreCase)) { sesionesDescanso++; }
                    else { sesionesCreadas++; }
                }
            }
        }

        if (turnosCreados == 0)
        {
            throw new InvalidOperationException("Debe asignar al menos un profesional a alguna fila del grid.");
        }

        // Al aplicar programacion consideramos la asignacion Asignada aunque el # de
        // sesiones supere Cantidad — el usuario decidio ignorar el limite explicitamente.
        asig.Estado = AsignacionEstado.Asignado;

        await db.SaveChangesAsync(ct);
        return new AplicarProgramacionResult(turnosCreados, sesionesCreadas, sesionesDescanso);
    }

    /// <summary>Compara dos codigos de tipo de servicio tolerando plural/singular.
    /// Ejemplos: "TERAPIA" == "TERAPIAS", "CONSULTA" == "CONSULTAS". Case-insensitive.
    /// Sirve para asignaciones legacy con datos plurales que el catalogo tiene en
    /// singular (o viceversa).</summary>
    internal static bool TiposCoinciden(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) { return true; }
        var au = a.ToUpperInvariant();
        var bu = b.ToUpperInvariant();
        // Normaliza terminacion "S" para comparar plural/singular.
        var aSing = au.EndsWith('S') ? au[..^1] : au;
        var bSing = bu.EndsWith('S') ? bu[..^1] : bu;
        return string.Equals(aSing, bSing, StringComparison.OrdinalIgnoreCase);
    }

    private static int ContarTurnosEnGrid(string gridJson)
    {
        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(gridJson);
            if (doc.RootElement.TryGetProperty("turnos", out var arr) &&
                arr.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                return arr.GetArrayLength();
            }
        }
        catch { }
        return 0;
    }

    public async Task<IReadOnlyList<AsignacionTableroKanbanDto>> ListarTableroKanbanAsync(
        IReadOnlyList<string> modulosPermitidos,
        int anio, int? mesVigencia = null,
        string? documentoPaciente = null,
        string? sucursalNombre = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (modulosPermitidos is null || modulosPermitidos.Count == 0)
        {
            return Array.Empty<AsignacionTableroKanbanDto>();
        }

        var permisos = ExpandirSinonimosModulo(modulosPermitidos);

        var q = db.Asignaciones.AsNoTracking()
            .Where(a => a.AnioServicio == (short)anio)
            .Where(a => (a.Modulo != null && permisos.Contains(a.Modulo.ToUpper()))
                     || permisos.Contains(a.TipoServicio.ToUpper()));

        if (mesVigencia is int mv && mv >= 1 && mv <= 12) { q = q.Where(a => a.MesVigencia == (short)mv); }
        if (!string.IsNullOrWhiteSpace(documentoPaciente))
        {
            var d = documentoPaciente.Trim();
            q = q.Where(a => a.Paciente != null && a.Paciente.NumeroDocumento.Contains(d));
        }
        if (!string.IsNullOrWhiteSpace(sucursalNombre))
        {
            var s = sucursalNombre.Trim();
            q = q.Where(a => a.Sucursal == s);
        }

        var asigs = await q.OrderByDescending(a => a.CreatedAt).Take(500).ToListAsync(ct);
        if (asigs.Count == 0) { return Array.Empty<AsignacionTableroKanbanDto>(); }

        var asigIds = asigs.Select(a => a.Id).ToList();
        var pacIds = asigs.Select(a => a.PacienteId).Distinct().ToList();

        var pacs = await db.Pacientes.AsNoTracking()
            .Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NumeroDocumento, p.NombreCompleto })
            .ToDictionaryAsync(p => p.Id, p => p, ct);

        // Turnos por asignacion: cantidad + profesional_id.
        var turnosData = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => asigIds.Contains(t.AsignacionId))
            .Select(t => new { t.Id, t.AsignacionId, t.ProfesionalId, t.Cantidad })
            .ToListAsync(ct);

        var turnoIds = turnosData.Select(t => t.Id).ToList();

        // Sesiones por asignacion_turno_id.
        var sesionesData = await db.AsignacionTurnoSesiones.AsNoTracking()
            .Where(s => turnoIds.Contains(s.AsignacionTurnoId))
            .Select(s => new { s.AsignacionTurnoId, s.TipoTurnoCodigo })
            .ToListAsync(ct);

        // Notas por asignacion_turno_id.
        var notasData = await db.NotasMedicas.AsNoTracking()
            .Where(n => n.AsignacionTurnoId != null && turnoIds.Contains(n.AsignacionTurnoId.Value))
            .Select(n => new { AsignacionTurnoId = n.AsignacionTurnoId!.Value, n.Estado })
            .ToListAsync(ct);

        // Profesionales para mostrar en la card (max 2 nombres + "...").
        var profIds = turnosData.Select(t => t.ProfesionalId).Distinct().ToList();
        var profs = await db.Profesionales.AsNoTracking()
            .Where(p => profIds.Contains(p.Id))
            .Select(p => new { p.Id, Nombre = ((p.PrimerNombre ?? "") + " " + (p.PrimerApellido ?? "")).Trim() })
            .ToDictionaryAsync(p => p.Id, p => p.Nombre, ct);

        // Agrupar por asignacion.
        var turnosPorAsig = turnosData.GroupBy(t => t.AsignacionId).ToDictionary(g => g.Key, g => g.ToList());
        var sesionesPorTurno = sesionesData.GroupBy(s => s.AsignacionTurnoId).ToDictionary(g => g.Key, g => g.ToList());
        var notasPorTurno = notasData.GroupBy(n => n.AsignacionTurnoId).ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<AsignacionTableroKanbanDto>(asigs.Count);
        foreach (var a in asigs)
        {
            pacs.TryGetValue(a.PacienteId, out var p);
            turnosPorAsig.TryGetValue(a.Id, out var turnos);

            int turnosCount = turnos?.Count ?? 0;
            int sesionesTotales = 0, notasCreadas = 0, notasDefinitivas = 0;
            var especialistas = new List<string>();

            if (turnos != null)
            {
                foreach (var t in turnos)
                {
                    if (sesionesPorTurno.TryGetValue(t.Id, out var ss)) { sesionesTotales += ss.Count; }
                    if (notasPorTurno.TryGetValue(t.Id, out var ns))
                    {
                        notasCreadas += ns.Count;
                        notasDefinitivas += ns.Count(n => n.Estado == NotaMedicaEstado.Definitivo);
                    }
                    if (profs.TryGetValue(t.ProfesionalId, out var nom) && !string.IsNullOrWhiteSpace(nom))
                    {
                        if (!especialistas.Contains(nom)) { especialistas.Add(nom); }
                    }
                }
            }

            // "Total esperado" para determinar Terminado = suma de Cantidad de los turnos.
            // Si hay sesiones creadas up-front (Aplicar Programacion), usamos ese conteo.
            int totalEsperado = sesionesTotales > 0 ? sesionesTotales : (turnos?.Sum(t => t.Cantidad) ?? 0);

            var estado = CalcularEstadoTablero(turnosCount, sesionesTotales, notasCreadas, notasDefinitivas, totalEsperado);

            string? espNombres = especialistas.Count switch
            {
                0 => null,
                1 => especialistas[0],
                2 => $"{especialistas[0]}, {especialistas[1]}",
                _ => $"{especialistas[0]}, {especialistas[1]} + {especialistas.Count - 2}"
            };

            result.Add(new AsignacionTableroKanbanDto(
                a.Id, estado,
                p?.NombreCompleto ?? "?", p?.NumeroDocumento ?? "",
                a.NombreServicio, a.TipoServicio, a.ContratoCodigo,
                a.Cantidad, sesionesTotales, notasDefinitivas,
                turnosCount, espNombres,
                a.FechaInicio, a.FechaFinal));
        }
        return result;
    }

    private static EstadoTablero CalcularEstadoTablero(
        int turnosCount, int sesionesTotales, int notasCreadas, int notasDefinitivas, int totalEsperado)
    {
        // Sin turnos = viene de /asignacion pero nadie le puso profesional aun.
        if (turnosCount == 0) { return EstadoTablero.Asignado; }
        if (totalEsperado > 0 && notasDefinitivas >= totalEsperado) { return EstadoTablero.Terminado; }
        if (notasDefinitivas > 0) { return EstadoTablero.EnProgreso; }
        if (notasCreadas > 0) { return EstadoTablero.Atendido; }
        if (sesionesTotales > 0) { return EstadoTablero.Programado; }
        return EstadoTablero.Coordinado;
    }

    public async Task<IReadOnlyList<ResumenProfesionalDto>> ListarResumenProfesionalesAsync(
        IReadOnlyList<string> modulosPermitidos,
        int anio, int? mesVigencia = null,
        string? sucursalNombre = null,
        string? aseguradoraNombre = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (modulosPermitidos is null || modulosPermitidos.Count == 0)
        {
            return Array.Empty<ResumenProfesionalDto>();
        }

        var permisos = ExpandirSinonimosModulo(modulosPermitidos);

        var asigsQ = db.Asignaciones.AsNoTracking()
            .Where(a => a.AnioServicio == (short)anio)
            .Where(a => (a.Modulo != null && permisos.Contains(a.Modulo.ToUpper()))
                     || permisos.Contains(a.TipoServicio.ToUpper()));
        if (mesVigencia is int mv && mv >= 1 && mv <= 12) { asigsQ = asigsQ.Where(a => a.MesVigencia == (short)mv); }
        if (!string.IsNullOrWhiteSpace(sucursalNombre))
        {
            var s = sucursalNombre.Trim();
            asigsQ = asigsQ.Where(a => a.Sucursal == s);
        }
        if (!string.IsNullOrWhiteSpace(aseguradoraNombre))
        {
            var asg = aseguradoraNombre.Trim();
            asigsQ = asigsQ.Where(a => a.Paciente != null && a.Paciente.Aseguradora != null
                                    && a.Paciente.Aseguradora.Nombre == asg);
        }

        // Turnos vigentes (no anulados por cierre de periodo) con profesional asignado.
        var turnos = await (
            from t in db.AsignacionTurnos.AsNoTracking()
            join a in asigsQ on t.AsignacionId equals a.Id
            where t.CierrePeriodoId == null && t.ProfesionalId != Guid.Empty && t.Cantidad > 0
            select new { t.Id, t.ProfesionalId, a.PacienteId, t.Cantidad })
            .ToListAsync(ct);
        if (turnos.Count == 0) { return Array.Empty<ResumenProfesionalDto>(); }

        // Sesiones completadas de esos turnos (slot = SessionNo dentro de 1..Cantidad).
        var completadas = await (
            from s in db.AsignacionTurnoSesiones.AsNoTracking()
            join t in db.AsignacionTurnos.AsNoTracking() on s.AsignacionTurnoId equals t.Id
            join a in asigsQ on t.AsignacionId equals a.Id
            where s.Completado && t.CierrePeriodoId == null
            select new { s.AsignacionTurnoId, s.SessionNo })
            .ToListAsync(ct);
        var completadasPorTurno = completadas
            .GroupBy(x => x.AsignacionTurnoId)
            .ToDictionary(g => g.Key, g => g.Select(x => x.SessionNo).ToHashSet());

        // Por (profesional, paciente): sesiones pendientes acumuladas en todos sus turnos.
        var pendientesPorProfPac = new Dictionary<(Guid Prof, Guid Pac), int>();
        foreach (var t in turnos)
        {
            var hechas = completadasPorTurno.TryGetValue(t.Id, out var set)
                ? set.Count(n => n >= 1 && n <= t.Cantidad)
                : 0;
            var key = (t.ProfesionalId, t.PacienteId);
            pendientesPorProfPac[key] = (pendientesPorProfPac.TryGetValue(key, out var prev) ? prev : 0)
                                        + (t.Cantidad - hechas);
        }

        var profIds = turnos.Select(t => t.ProfesionalId).Distinct().ToList();
        var profNombres = await db.Profesionales.AsNoTracking()
            .Where(p => profIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto })
            .ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);

        return pendientesPorProfPac
            .GroupBy(kv => kv.Key.Prof)
            .Select(g => new ResumenProfesionalDto(
                g.Key,
                profNombres.TryGetValue(g.Key, out var nm) && !string.IsNullOrWhiteSpace(nm) ? nm : "(profesional no encontrado)",
                PacientesPendientes: g.Count(kv => kv.Value > 0),
                PacientesAtendidos: g.Count(kv => kv.Value <= 0)))
            .OrderByDescending(r => r.PacientesPendientes)
            .ThenBy(r => r.ProfesionalNombre)
            .ToList();
    }

    public async Task<IReadOnlyList<SesionCalendarioDto>> ListarTableroCalendarioAsync(
        IReadOnlyList<string> modulosPermitidos,
        int anio, int mes,
        string? sucursalNombre = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (modulosPermitidos is null || modulosPermitidos.Count == 0)
        {
            return Array.Empty<SesionCalendarioDto>();
        }

        var permisos = ExpandirSinonimosModulo(modulosPermitidos);

        // Rango del mes.
        var desde = new DateOnly(anio, mes, 1);
        var hasta = desde.AddMonths(1).AddDays(-1);

        // Asignaciones cuyos turnos tienen sesiones en el mes + modulo permitido + (opcional) sede.
        var asigsQ = db.Asignaciones.AsNoTracking()
            .Where(a => (a.Modulo != null && permisos.Contains(a.Modulo.ToUpper()))
                     || permisos.Contains(a.TipoServicio.ToUpper()));
        if (!string.IsNullOrWhiteSpace(sucursalNombre))
        {
            var s = sucursalNombre.Trim();
            asigsQ = asigsQ.Where(a => a.Sucursal == s);
        }

        var asigs = await asigsQ.Select(a => new { a.Id, a.PacienteId, a.NombreServicio }).ToListAsync(ct);
        if (asigs.Count == 0) { return Array.Empty<SesionCalendarioDto>(); }

        var asigIds = asigs.Select(a => a.Id).ToList();
        var turnos = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => asigIds.Contains(t.AsignacionId))
            .Select(t => new { t.Id, t.AsignacionId, t.ProfesionalId, t.Cantidad })
            .ToListAsync(ct);

        var turnoIds = turnos.Select(t => t.Id).ToList();
        var sesiones = await db.AsignacionTurnoSesiones.AsNoTracking()
            .Where(s => turnoIds.Contains(s.AsignacionTurnoId))
            .Where(s => s.FechaAtencion >= desde && s.FechaAtencion <= hasta)
            .Select(s => new
            {
                s.Id, s.AsignacionTurnoId, s.SessionNo, s.FechaAtencion,
                s.TipoTurnoCodigo, s.Horas
            })
            .ToListAsync(ct);

        if (sesiones.Count == 0) { return Array.Empty<SesionCalendarioDto>(); }

        // Notas por (turno, session_no).
        var notas = await db.NotasMedicas.AsNoTracking()
            .Where(n => n.AsignacionTurnoId != null && turnoIds.Contains(n.AsignacionTurnoId.Value))
            .Where(n => n.FechaNota >= desde && n.FechaNota <= hasta)
            .Select(n => new { AsignacionTurnoId = n.AsignacionTurnoId!.Value, n.SessionNo, n.Estado })
            .ToListAsync(ct);

        // Notas por asignacion_turno_id para calcular estado agregado del turno.
        var notasPorTurno = notas.GroupBy(n => n.AsignacionTurnoId).ToDictionary(g => g.Key, g => g.ToList());

        var pacIds = asigs.Select(a => a.PacienteId).Distinct().ToList();
        var pacs = await db.Pacientes.AsNoTracking()
            .Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto })
            .ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);

        var profIds = turnos.Select(t => t.ProfesionalId).Distinct().ToList();
        var profs = await db.Profesionales.AsNoTracking()
            .Where(p => profIds.Contains(p.Id))
            .Select(p => new { p.Id, Nombre = ((p.PrimerNombre ?? "") + " " + (p.PrimerApellido ?? "")).Trim() })
            .ToDictionaryAsync(p => p.Id, p => p.Nombre, ct);

        var asigDict = asigs.ToDictionary(a => a.Id, a => a);
        var turnoDict = turnos.ToDictionary(t => t.Id, t => t);

        var result = new List<SesionCalendarioDto>(sesiones.Count);
        foreach (var s in sesiones)
        {
            if (!turnoDict.TryGetValue(s.AsignacionTurnoId, out var t)) { continue; }
            if (!asigDict.TryGetValue(t.AsignacionId, out var a)) { continue; }

            pacs.TryGetValue(a.PacienteId, out var pacNom);
            profs.TryGetValue(t.ProfesionalId, out var profNom);

            // Estado por sesion: si tiene nota Definitivo -> Terminado (para pintar verde).
            // Si tiene nota Parcial -> Atendido. Si no tiene nota -> Programado.
            bool tieneNota = false, notaDefinitiva = false;
            if (notasPorTurno.TryGetValue(t.Id, out var ns))
            {
                var propia = ns.FirstOrDefault(n => n.SessionNo == s.SessionNo);
                if (propia != null)
                {
                    tieneNota = true;
                    notaDefinitiva = propia.Estado == NotaMedicaEstado.Definitivo;
                }
            }
            var estado = notaDefinitiva ? EstadoTablero.Terminado
                        : tieneNota ? EstadoTablero.Atendido
                        : EstadoTablero.Programado;

            result.Add(new SesionCalendarioDto(
                s.Id, s.FechaAtencion,
                s.AsignacionTurnoId, t.AsignacionId,
                estado,
                pacNom ?? "?",
                string.IsNullOrWhiteSpace(profNom) ? "?" : profNom!,
                a.NombreServicio,
                s.TipoTurnoCodigo, s.Horas,
                s.SessionNo, tieneNota, notaDefinitiva));
        }
        return result;
    }

    /// <summary>
    /// Expande cada modulo permitido a todas sus variantes conocidas plural/singular.
    /// El catalogo TS4 normalizo a singular (TERAPIA, INSUMO, etc.) pero en prod
    /// conviven asignaciones antiguas en plural (TERAPIAS, INSUMOS) y coordinadores
    /// que pueden tener registrada cualquiera de las dos formas. Match tolerante
    /// evita que un desfase de una letra oculte 65+ pendientes en /coordinacion.
    /// </summary>
    private static List<string> ExpandirSinonimosModulo(IReadOnlyList<string> modulosPermitidos)
    {
        var salida = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in modulosPermitidos)
        {
            var key = (m ?? "").Trim().ToUpperInvariant();
            if (key.Length == 0) { continue; }
            salida.Add(key);
            if (_sinonimosModulo.TryGetValue(key, out var extras))
            {
                foreach (var e in extras) { salida.Add(e); }
            }
        }
        return salida.ToList();
    }

    /// <summary>Aliases plural &lt;-&gt; singular por modulo. Ambas direcciones para
    /// que el orden de entrada no importe. Ampliar aqui si aparecen mas colisiones.</summary>
    private static readonly Dictionary<string, string[]> _sinonimosModulo = new(StringComparer.OrdinalIgnoreCase)
    {
        ["TERAPIA"] = new[] { "TERAPIAS" },
        ["TERAPIAS"] = new[] { "TERAPIA" },
        ["INSUMO"] = new[] { "INSUMOS" },
        ["INSUMOS"] = new[] { "INSUMO" },
        ["EQUIPO"] = new[] { "EQUIPOS" },
        ["EQUIPOS"] = new[] { "EQUIPO" },
        ["CONSULTA"] = new[] { "CONSULTAS" },
        ["CONSULTAS"] = new[] { "CONSULTA" },
    };

    // ================== TAB "COORDINACIONES" ==================
    // Lista de asignaciones ya coordinadas pero SIN ningun artefacto clinico
    // downstream (HC/nota). La UI las agrupa por asignacion_id y ofrece un
    // boton eliminar. La eliminacion re-valida antes de tocar la BD.

    public async Task<string?> ResolverEpsAsignacionPorHcAsync(Guid historiaId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        // HC -> pivote sesion/HC -> sesion -> turno -> asignacion (AseguradoraNombre).
        return await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(pv => pv.HistoriaClinicaId == historiaId
                      && pv.Sesion != null && pv.Sesion.AsignacionTurno != null
                      && pv.Sesion.AsignacionTurno.Asignacion != null
                      && pv.Sesion.AsignacionTurno.Asignacion.AseguradoraNombre != null)
            .Select(pv => pv.Sesion!.AsignacionTurno!.Asignacion!.AseguradoraNombre)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<CoordinacionEliminableDto>> ListarCoordinacionesEliminablesAsync(
        IReadOnlyList<string> modulosPermitidos,
        string? sucursalNombre = null,
        int? anio = null, int? mesVigencia = null,
        string? noOrden = null, string? documentoPaciente = null,
        string? aseguradoraNombre = null,
        DateOnly? fechaAsignacion = null,
        bool incluirConAtencion = false,
        string? idAsignacion = null,
        string? profesional = null,
        CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (modulosPermitidos is null || modulosPermitidos.Count == 0)
        {
            return Array.Empty<CoordinacionEliminableDto>();
        }
        var permisos = ExpandirSinonimosModulo(modulosPermitidos);

        // Ids de asignaciones que YA tienen algun artefacto clinico downstream
        // (HC ligada por pivote, o nota medica ligada al turno). Se calculan
        // por separado y luego se restan de la lista de "con turnos".
        // NotaMedica no tiene navigation a AsignacionTurno; se usa join manual.
        var asigsConHc = db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Select(pv => pv.Sesion!.AsignacionTurno!.AsignacionId)
            .Distinct();
        var turnosConNota = db.NotasMedicas.AsNoTracking()
            .Where(n => n.AsignacionTurnoId != null)
            .Select(n => n.AsignacionTurnoId!.Value)
            .Distinct();
        var asigsConNota = db.AsignacionTurnos.AsNoTracking()
            .Where(t => turnosConNota.Contains(t.Id))
            .Select(t => t.AsignacionId)
            .Distinct();

        // Base: asignaciones con turnos coordinados que NO estan en las dos listas anteriores.
        var q = db.Asignaciones.AsNoTracking()
            .Where(a => (a.Modulo != null && permisos.Contains(a.Modulo.ToUpper()))
                     || permisos.Contains(a.TipoServicio.ToUpper()))
            .Where(a => a.Estado != AsignacionEstado.Pendiente)
            .Where(a => db.AsignacionTurnos.Any(t => t.AsignacionId == a.Id));
        // Por defecto solo las SIN atencion (borrado seguro). Si el usuario pide incluir
        // las que ya tienen sesiones/atencion, se levantan las exclusiones.
        if (!incluirConAtencion)
        {
            q = q.Where(a => !asigsConHc.Contains(a.Id))
                 .Where(a => !asigsConNota.Contains(a.Id));
        }

        if (!string.IsNullOrWhiteSpace(sucursalNombre))
        {
            var s = sucursalNombre.Trim();
            q = q.Where(a => a.Sucursal == s);
        }
        // Filtros equivalentes a los del tab Solicitudes + fecha de la asignacion.
        if (anio is int ay) { q = q.Where(a => a.AnioServicio == (short)ay); }
        if (mesVigencia is int mv && mv >= 1 && mv <= 12) { q = q.Where(a => a.MesVigencia == (short)mv); }
        if (!string.IsNullOrWhiteSpace(noOrden))
        {
            var n = noOrden.Trim();
            q = q.Where(a => a.CodigoAutorizacion != null && a.CodigoAutorizacion.Contains(n));
        }
        if (!string.IsNullOrWhiteSpace(documentoPaciente))
        {
            var d = documentoPaciente.Trim();
            q = q.Where(a => a.Paciente != null && a.Paciente.NumeroDocumento.Contains(d));
        }
        if (!string.IsNullOrWhiteSpace(aseguradoraNombre))
        {
            var asg = aseguradoraNombre.Trim();
            q = q.Where(a => a.Paciente != null && a.Paciente.Aseguradora != null
                          && a.Paciente.Aseguradora.Nombre == asg);
        }
        if (fechaAsignacion is DateOnly fa) { q = q.Where(a => a.FechaInicio == fa); }
        // Filtro por codigo de asignacion (consecutivo POR SERVICIO). Se toman solo los
        // digitos del texto ("AS-000045"/"45" -> 45). Sin digitos validos no hay match.
        if (!string.IsNullOrWhiteSpace(idAsignacion))
        {
            var digs = new string(idAsignacion.Where(char.IsDigit).ToArray());
            if (!long.TryParse(digs, out var consFiltro)) { return Array.Empty<CoordinacionEliminableDto>(); }
            q = q.Where(a => a.Consecutivo == consFiltro);
        }
        // IMP-83: profesional de cualquiera de los turnos, por nombre o por identificacion.
        if (!string.IsNullOrWhiteSpace(profesional))
        {
            var pf = profesional.Trim().ToUpper();
            var profIdsFiltro = db.Profesionales.AsNoTracking()
                .Where(p => p.NombreCompleto.ToUpper().Contains(pf) || p.NumeroDocumento.Contains(pf))
                .Select(p => p.Id);
            q = q.Where(a => db.AsignacionTurnos.Any(t => t.AsignacionId == a.Id && profIdsFiltro.Contains(t.ProfesionalId)));
        }

        var asigs = await q
            .OrderByDescending(a => a.CreatedAt)
            .Take(500)
            .ToListAsync(ct);

        if (asigs.Count == 0) { return Array.Empty<CoordinacionEliminableDto>(); }

        var asigIds = asigs.Select(a => a.Id).ToList();
        var pacIds = asigs.Select(a => a.PacienteId).Distinct().ToList();

        // Enriquecimiento: paciente + turnos agregados (count + especialistas + fechas + sesiones).
        var pacs = await db.Pacientes.AsNoTracking()
            .Where(p => pacIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NumeroDocumento, p.NombreCompleto })
            .ToDictionaryAsync(p => p.Id, p => p, ct);

        var turnos = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => asigIds.Contains(t.AsignacionId))
            .Select(t => new { t.Id, t.AsignacionId, t.ProfesionalId, t.Cantidad })
            .ToListAsync(ct);

        var profIds = turnos.Where(t => t.ProfesionalId != Guid.Empty).Select(t => t.ProfesionalId).Distinct().ToList();
        var profs = await db.Profesionales.AsNoTracking()
            .Where(p => profIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto })
            .ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);

        // Sesiones + fechas min/max por asignacion (una query, groupby).
        var turnoIds = turnos.Select(t => t.Id).ToList();
        var sesionesInfo = await db.AsignacionTurnoSesiones.AsNoTracking()
            .Where(s => turnoIds.Contains(s.AsignacionTurnoId))
            .Select(s => new { s.AsignacionTurnoId, s.FechaAtencion, s.Completado })
            .ToListAsync(ct);

        // Agrupar turnos por asignacion y sesiones por asignacion
        var turnosPorAsig = turnos.GroupBy(t => t.AsignacionId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var turnoToAsig = turnos.ToDictionary(t => t.Id, t => t.AsignacionId);
        var sesionesPorAsig = sesionesInfo
            .GroupBy(s => turnoToAsig[s.AsignacionTurnoId])
            .ToDictionary(g => g.Key, g => g.Select(x => x.FechaAtencion).ToList());
        // Sesiones marcadas Completado (HC cerrada) por asignacion.
        var completadasPorAsig = sesionesInfo
            .Where(s => s.Completado)
            .GroupBy(s => turnoToAsig[s.AsignacionTurnoId])
            .ToDictionary(g => g.Key, g => g.Count());

        // Set de asignaciones (dentro del lote) que ya tienen HC o nota downstream,
        // para marcar la tarjeta como "con atencion" (borrado forzado + doble confirmacion).
        var atencionAsigs = new HashSet<Guid>();
        foreach (var id in await asigsConHc.Where(x => asigIds.Contains(x)).ToListAsync(ct)) { atencionAsigs.Add(id); }
        foreach (var id in await asigsConNota.Where(x => asigIds.Contains(x)).ToListAsync(ct)) { atencionAsigs.Add(id); }

        var result = new List<CoordinacionEliminableDto>(asigs.Count);
        foreach (var a in asigs)
        {
            pacs.TryGetValue(a.PacienteId, out var pac);
            var tList = turnosPorAsig.TryGetValue(a.Id, out var tl) ? tl : new();
            var sesList = sesionesPorAsig.TryGetValue(a.Id, out var sl) ? sl : new();
            var espNombres = tList
                .Select(t => profs.TryGetValue(t.ProfesionalId, out var n) ? n : null)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct()
                .ToArray();

            result.Add(new CoordinacionEliminableDto(
                AsignacionId: a.Id,
                PacienteDoc: pac?.NumeroDocumento ?? "-",
                PacienteNombre: pac?.NombreCompleto ?? "-",
                ContratoCodigo: a.ContratoCodigo,
                TipoServicio: a.TipoServicio,
                NombreServicio: a.NombreServicio,
                Sucursal: a.Sucursal,
                Cantidad: a.Cantidad,
                TurnosCoordinados: tList.Count,
                SesionesProgramadas: sesList.Count,
                EspecialistasNombres: string.Join(", ", espNombres),
                PrimeraFecha: sesList.Count > 0 ? sesList.Min() : null,
                UltimaFecha: sesList.Count > 0 ? sesList.Max() : null,
                CreadoEn: a.CreatedAt,
                FechaAsignacion: a.FechaInicio,
                SesionesCompletadas: completadasPorAsig.TryGetValue(a.Id, out var cc) ? cc : 0,
                TieneAtencion: atencionAsigs.Contains(a.Id),
                Consecutivo: a.Consecutivo));
        }
        return result;
    }

    public async Task<bool> EliminarCoordinacionAsync(Guid asignacionId, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var asig = await db.Asignaciones.FirstOrDefaultAsync(a => a.Id == asignacionId, ct);
        if (asig is null) { return false; }

        var turnoIds = await db.AsignacionTurnos
            .Where(t => t.AsignacionId == asignacionId)
            .Select(t => t.Id)
            .ToListAsync(ct);

        // IMP-119: rechaza si hay HC Abierta/Cerrada ligada; las Inactivas se conservan desligadas.
        // El chequeo corre justo antes del delete, en el mismo contexto del SaveChanges.
        var conservadas = await BorrarTurnosConCascadaAsync(db, asig, turnoIds, actor, "esta coordinacion", ct);

        // Auditoria de accion destructiva (quien/cuando/que) — se agrega al mismo
        // contexto para persistir dentro de la transaccion del delete.
        var snapshot = await SnapshotCoordinacionAsync(db, asig, turnoIds.Count, conservadas, null, ct);
        audit.Write(db, actor, "coordinacion.delete", nameof(Asignacion), asignacionId,
            previousValue: snapshot, newValue: null, tenantId: tenant.TenantId);

        await EpisodioAsignacion.DesligarAsync(db, asig.Id, ct);
        db.Asignaciones.Remove(asig);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<HcLigadaDto>> ListarHcsLigadasCoordinacionAsync(Guid asignacionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var turnoIds = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => t.AsignacionId == asignacionId)
            .Select(t => t.Id)
            .ToListAsync(ct);
        return await ArtefactosClinicosCleanup.HcsLigadasAsync(db, turnoIds, ct);
    }

    /// <summary>
    /// Borra un conjunto de turnos con su cascada (sesiones -> turnos) SIN destruir historias
    /// clinicas (IMP-119): si alguna HC ligada sigue Abierta o Cerrada LANZA nombrando los
    /// consecutivos; las Inactivas se desligan y se conservan (ver <see cref="ArtefactosClinicosCleanup"/>).
    /// Devuelve cuantas HC se conservaron. NO llama a SaveChanges: el caller compone la transaccion.
    /// </summary>
    private async Task<int> BorrarTurnosConCascadaAsync(
        IApplicationDbContext db, Asignacion asig, IReadOnlyList<Guid> turnoIds, Guid actor, string que, CancellationToken ct)
    {
        if (turnoIds.Count == 0) { return 0; }

        var conservadas = await ArtefactosClinicosCleanup.DesligarHcsDeTurnosAsync(db, turnoIds, actor,
            $"Desligada al eliminar la coordinacion {CodigoPublico.Asignacion(asig.Consecutivo)}", audit, que, ct);

        // Cascada base: sesiones -> turnos (ya sin pivotes que violen RESTRICT).
        var sesiones = await db.AsignacionTurnoSesiones
            .Where(s => turnoIds.Contains(s.AsignacionTurnoId))
            .ToListAsync(ct);
        db.AsignacionTurnoSesiones.RemoveRange(sesiones);

        var turnos = await db.AsignacionTurnos
            .Where(t => turnoIds.Contains(t.Id))
            .ToListAsync(ct);
        db.AsignacionTurnos.RemoveRange(turnos);
        return conservadas;
    }

    public async Task<IReadOnlyList<ProfesionalCoordinacionDto>> ListarProfesionalesDeCoordinacionAsync(
        Guid asignacionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var turnos = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => t.AsignacionId == asignacionId)
            .Select(t => new { t.Id, t.ProfesionalId })
            .ToListAsync(ct);
        if (turnos.Count == 0) { return Array.Empty<ProfesionalCoordinacionDto>(); }

        var turnoIds = turnos.Select(t => t.Id).ToList();
        var turnoToProf = turnos.ToDictionary(t => t.Id, t => t.ProfesionalId);

        // Sesiones (programadas / completadas) por turno.
        var sesiones = await db.AsignacionTurnoSesiones.AsNoTracking()
            .Where(s => turnoIds.Contains(s.AsignacionTurnoId))
            .Select(s => new { s.AsignacionTurnoId, s.Completado })
            .ToListAsync(ct);

        // Turnos con HC (via pivote) y con nota, para marcar atencion por profesional.
        var turnosConHc = (await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(pv => turnoIds.Contains(pv.Sesion!.AsignacionTurnoId))
            .Select(pv => pv.Sesion!.AsignacionTurnoId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();
        var turnosConNota = (await db.NotasMedicas.AsNoTracking()
            .Where(n => n.AsignacionTurnoId != null && turnoIds.Contains(n.AsignacionTurnoId!.Value))
            .Select(n => n.AsignacionTurnoId!.Value)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();

        var profIds = turnos.Where(t => t.ProfesionalId != Guid.Empty)
            .Select(t => t.ProfesionalId).Distinct().ToList();
        var profNombres = await db.Profesionales.AsNoTracking()
            .Where(p => profIds.Contains(p.Id))
            .Select(p => new { p.Id, p.NombreCompleto })
            .ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);

        // Agrupar por profesional.
        var result = new List<ProfesionalCoordinacionDto>();
        foreach (var g in turnos.GroupBy(t => t.ProfesionalId))
        {
            var idsProf = g.Select(x => x.Id).ToHashSet();
            var sesProf = sesiones.Where(s => idsProf.Contains(s.AsignacionTurnoId)).ToList();
            var tieneAtencion = idsProf.Any(id => turnosConHc.Contains(id) || turnosConNota.Contains(id));
            result.Add(new ProfesionalCoordinacionDto(
                ProfesionalId: g.Key,
                ProfesionalNombre: profNombres.TryGetValue(g.Key, out var nm) ? nm : "(sin profesional)",
                TurnosCount: idsProf.Count,
                SesionesProgramadas: sesProf.Count,
                SesionesCompletadas: sesProf.Count(s => s.Completado),
                TieneAtencion: tieneAtencion));
        }
        return result
            .OrderByDescending(x => x.TieneAtencion)
            .ThenBy(x => x.ProfesionalNombre)
            .ToList();
    }

    public async Task<bool> EliminarProfesionalDeCoordinacionAsync(
        Guid asignacionId, Guid profesionalId, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var asig = await db.Asignaciones.FirstOrDefaultAsync(a => a.Id == asignacionId, ct);
        if (asig is null) { return false; }

        // Turnos del profesional dentro de ESTA asignacion.
        var turnoIds = await db.AsignacionTurnos
            .Where(t => t.AsignacionId == asignacionId && t.ProfesionalId == profesionalId)
            .Select(t => t.Id)
            .ToListAsync(ct);
        if (turnoIds.Count == 0) { return false; }

        // IMP-119: HC Abierta/Cerrada bloquea; las Inactivas se conservan desligadas.
        var conservadas = await BorrarTurnosConCascadaAsync(db, asig, turnoIds, actor, "este profesional de la coordinacion", ct);

        var snapshot = await SnapshotCoordinacionAsync(db, asig, turnoIds.Count, conservadas, new[] { profesionalId }, ct);
        audit.Write(db, actor, "coordinacion.delete-profesional", nameof(Asignacion), asignacionId,
            previousValue: snapshot, newValue: null, tenantId: tenant.TenantId);

        // Si el profesional era el ultimo (la coordinacion se queda sin turnos),
        // se elimina tambien la asignacion para no dejar una coordinacion vacia.
        var quedanTurnos = await db.AsignacionTurnos
            .AnyAsync(t => t.AsignacionId == asignacionId && !turnoIds.Contains(t.Id), ct);
        if (!quedanTurnos)
        {
            await EpisodioAsignacion.DesligarAsync(db, asig.Id, ct);
            db.Asignaciones.Remove(asig);
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> EliminarProfesionalesDeCoordinacionAsync(
        Guid asignacionId, IReadOnlyList<Guid> profesionalIds, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (profesionalIds is null || profesionalIds.Count == 0) { return false; }

        var asig = await db.Asignaciones.FirstOrDefaultAsync(a => a.Id == asignacionId, ct);
        if (asig is null) { return false; }

        // Turnos de los profesionales SELECCIONADOS dentro de esta asignacion.
        var idsSel = profesionalIds.Distinct().ToList();
        var turnoIds = await db.AsignacionTurnos
            .Where(t => t.AsignacionId == asignacionId && idsSel.Contains(t.ProfesionalId))
            .Select(t => t.Id)
            .ToListAsync(ct);
        if (turnoIds.Count == 0) { return false; }

        // IMP-119: HC Abierta/Cerrada bloquea; las Inactivas se conservan desligadas.
        var conservadas = await BorrarTurnosConCascadaAsync(db, asig, turnoIds, actor, "los profesionales seleccionados de la coordinacion", ct);

        var snapshot = await SnapshotCoordinacionAsync(db, asig, turnoIds.Count, conservadas, idsSel, ct);
        audit.Write(db, actor, "coordinacion.delete-profesional", nameof(Asignacion), asignacionId,
            previousValue: snapshot, newValue: null, tenantId: tenant.TenantId);

        // Si se eliminaron TODOS los profesionales (no quedan turnos), se borra
        // tambien la asignacion para no dejar una coordinacion vacia.
        var quedanTurnos = await db.AsignacionTurnos
            .AnyAsync(t => t.AsignacionId == asignacionId && !turnoIds.Contains(t.Id), ct);
        if (!quedanTurnos)
        {
            await EpisodioAsignacion.DesligarAsync(db, asig.Id, ct);
            db.Asignaciones.Remove(asig);
        }

        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<EliminacionCoordinacionLogDto>> ListarEliminacionesCoordinacionAsync(
        int limite = 100, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (tenant.TenantId is not Guid tid) { return new List<EliminacionCoordinacionLogDto>(); }
        if (limite <= 0 || limite > 500) { limite = 100; }

        var rows = await db.SuperAdminAuditLogs.AsNoTracking()
            .Where(a => a.TenantId == tid
                && (a.ActionName == "coordinacion.delete" || a.ActionName == "coordinacion.delete-profesional"))
            .OrderByDescending(a => a.CreatedAt)
            .Take(limite)
            .Select(a => new { a.CreatedAt, a.ActorUserId, a.ActionName, a.PreviousValue })
            .ToListAsync(ct);
        if (rows.Count == 0) { return new List<EliminacionCoordinacionLogDto>(); }

        // Resolver nombres de los actores en un solo round-trip.
        var actorIds = rows.Select(r => r.ActorUserId).Distinct().ToList();
        var actores = await db.PlatformUsers.AsNoTracking()
            .Where(u => actorIds.Contains(u.Id))
            .Select(u => new { u.Id, u.DisplayName, u.Email })
            .ToDictionaryAsync(u => u.Id, u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Email : u.DisplayName!, ct);

        var lista = new List<EliminacionCoordinacionLogDto>(rows.Count);
        foreach (var r in rows)
        {
            string? pacNombre = null, pacDoc = null, servicio = null, sede = null;
            int turnos = 0; bool clinicos = false;
            if (!string.IsNullOrWhiteSpace(r.PreviousValue))
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(r.PreviousValue!);
                    var root = doc.RootElement;
                    pacNombre = GetStr(root, "pacienteNombre");
                    pacDoc = GetStr(root, "pacienteDoc");
                    servicio = GetStr(root, "nombreServicio");
                    sede = GetStr(root, "sede");
                    if (root.TryGetProperty("turnosEliminados", out var t) && t.TryGetInt32(out var ti)) { turnos = ti; }
                    if (root.TryGetProperty("conDatosClinicos", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.True) { clinicos = true; }
                }
                catch { /* snapshot ilegible: se muestra la fila con lo que haya */ }
            }
            var tipo = r.ActionName == "coordinacion.delete-profesional"
                ? "Profesional(es) de la coordinacion"
                : "Coordinacion completa";
            var actorNombre = actores.TryGetValue(r.ActorUserId, out var n) && !string.IsNullOrWhiteSpace(n)
                ? n
                : (r.ActorUserId == Guid.Empty ? "(desconocido)" : r.ActorUserId.ToString()[..8]);
            lista.Add(new EliminacionCoordinacionLogDto(
                r.CreatedAt, actorNombre, tipo, pacNombre, pacDoc, servicio, sede, turnos, clinicos));
        }
        return lista;

        static string? GetStr(System.Text.Json.JsonElement root, string prop)
            => root.TryGetProperty(prop, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String
                ? v.GetString() : null;
    }

    public async Task<IReadOnlyList<TurnoReasignableDto>> ListarTurnosReasignablesAsync(
        Guid asignacionId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var turnos = await db.AsignacionTurnos.AsNoTracking()
            .Where(t => t.AsignacionId == asignacionId)
            .OrderBy(t => t.CreatedAt).ThenBy(t => t.Id)
            .ToListAsync(ct);
        if (turnos.Count == 0) { return Array.Empty<TurnoReasignableDto>(); }

        var turnoIds = turnos.Select(t => t.Id).ToList();

        // Estados de las HC vinculadas por turno (turno -> sesion -> pivote HC -> HC).
        var hcLinks = await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(pv => turnoIds.Contains(pv.Sesion!.AsignacionTurnoId))
            .Select(pv => new { pv.Sesion!.AsignacionTurnoId, pv.HistoriaClinica!.Estado })
            .ToListAsync(ct);
        var cerrada = hcLinks.Where(x => x.Estado == HistoriaClinicaEstado.Cerrada)
            .Select(x => x.AsignacionTurnoId).ToHashSet();
        var abierta = hcLinks.Where(x => x.Estado == HistoriaClinicaEstado.Abierta)
            .Select(x => x.AsignacionTurnoId).ToHashSet();

        var profIds = turnos.Select(t => t.ProfesionalId).Distinct().ToList();
        var profDict = await db.Profesionales.AsNoTracking()
            .Where(p => profIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => p.NombreCompleto, ct);

        return turnos.Select((t, idx) => new TurnoReasignableDto(
            t.Id, idx + 1, t.ProfesionalId,
            profDict.TryGetValue(t.ProfesionalId, out var n) ? n : "(desconocido)",
            t.FechaInicio, t.MesAsignar,
            cerrada.Contains(t.Id), abierta.Contains(t.Id))).ToList();
    }

    public async Task<ReasignarTurnosResult> ReasignarTurnosAsync(
        ReasignarTurnosRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        if (req?.TurnoIds is null || req.TurnoIds.Count == 0)
        { throw new InvalidOperationException("No se indicaron turnos para reasignar."); }
        if (req.NuevoProfesionalId == Guid.Empty)
        { throw new InvalidOperationException("Selecciona el doctor destino."); }

        var ids = req.TurnoIds.Distinct().ToList();
        var turnos = await db.AsignacionTurnos.Where(t => ids.Contains(t.Id)).ToListAsync(ct);
        if (turnos.Count == 0)
        { return new ReasignarTurnosResult(0, new[] { "Los turnos indicados ya no existen." }); }

        // El flujo es "por servicio": todos los turnos deben ser de la misma asignacion.
        var asignacionIds = turnos.Select(t => t.AsignacionId).Distinct().ToList();
        if (asignacionIds.Count != 1)
        { throw new InvalidOperationException("Los turnos deben pertenecer al mismo servicio."); }

        var asig = await db.Asignaciones.AsNoTracking()
            .FirstOrDefaultAsync(a => a.Id == asignacionIds[0], ct)
            ?? throw new InvalidOperationException("Asignacion no encontrada.");

        // Doctor destino: existe y es del tipo de profesional compatible con el servicio.
        _ = await db.Profesionales.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == req.NuevoProfesionalId, ct)
            ?? throw new InvalidOperationException("El doctor destino no existe.");
        var elegibles = await ListarEspecialistasPorModuloAsync(asig.Modulo ?? asig.TipoServicio, ct);
        if (!elegibles.Any(e => e.Id == req.NuevoProfesionalId))
        {
            throw new InvalidOperationException(
                $"El doctor destino no es del tipo de profesional requerido para '{asig.TipoServicio}'.");
        }

        // Re-check dentro de la operacion: bloquea los turnos que ya tengan HC cerrada
        // (por si alguno se cerro entre listar y confirmar).
        var cerrados = (await db.AsignacionTurnoSesionHcs.AsNoTracking()
            .Where(pv => ids.Contains(pv.Sesion!.AsignacionTurnoId)
                         && pv.HistoriaClinica!.Estado == HistoriaClinicaEstado.Cerrada)
            .Select(pv => pv.Sesion!.AsignacionTurnoId)
            .ToListAsync(ct)).ToHashSet();

        var omitidos = new List<string>();
        var movidos = 0;
        foreach (var t in turnos)
        {
            if (t.ProfesionalId == req.NuevoProfesionalId)
            { omitidos.Add("Un turno ya estaba asignado a ese doctor."); continue; }
            if (cerrados.Contains(t.Id))
            { omitidos.Add("Un turno ya tiene historia clinica cerrada (atendido) y no se reasigna."); continue; }
            t.ProfesionalId = req.NuevoProfesionalId;
            t.UpdatedAt = DateTimeOffset.UtcNow;
            t.UpdatedBy = actor;
            movidos++;
        }

        if (movidos > 0) { await db.SaveChangesAsync(ct); }
        return new ReasignarTurnosResult(movidos, omitidos);
    }
}
