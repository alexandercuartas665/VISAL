using Visal.Application.Common;
using Visal.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace Visal.Application.Tenancy;

// Ola 4c (P0): contexto corto por operacion (using var db = ...Create();) en vez del IApplicationDbContext scoped.
public sealed class PacienteService : IPacienteService
{
    private readonly IApplicationDbContextFactory _dbFactory;
    private readonly ITenantContext _tenant;
    private readonly IAuditWriter _audit;

    public PacienteService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit)
    {
        _dbFactory = dbFactory;
        _tenant = tenant;
        _audit = audit;
    }

    public async Task<IReadOnlyList<PacienteDto>> ListAsync(string? filtro, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var q = db.Pacientes.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(filtro))
        {
            var f = filtro.Trim().ToLower();
            q = q.Where(p => p.NombreCompleto.ToLower().Contains(f) || p.NumeroDocumento.ToLower().Contains(f));
        }
        // Ola 8F (S2): la misma consulta trae tipo de documento y activo; EsNn sale de la regla unica PacienteNn.
        var filas = await q.OrderBy(p => p.NombreCompleto)
            .Select(p => new
            {
                Dto = new PacienteDto(
                    p.Id, p.NumeroDocumento, p.NombreCompleto, p.Ciudad, p.Telefono,
                    p.Aseguradora != null ? p.Aseguradora.Nombre : null,
                    p.SedeAtencion != null ? p.SedeAtencion.Nombre : null,
                    p.Estado, p.FechaIngresoPad, false, true, false),
                p.TipoDocumento,
                p.Activo,
                p.CamposDinamicosJson,
            })
            .ToListAsync(ct);
        return filas.Select(x => x.Dto with
        {
            EsNn = PacienteNn.Es(x.TipoDocumento),
            Activo = x.Activo,
            Desafiliado = PacienteDesafiliado.Es(x.CamposDinamicosJson),
        }).ToList();
    }

    public const int BuscarMinCaracteres = 3;
    public const int BuscarMaxResultados = 50;

    public async Task<IReadOnlyList<PacienteBuscadorDto>> BuscarAsync(string texto, int max = 20, CancellationToken ct = default)
    {
        var t = (texto ?? "").Trim();
        if (t.Length < BuscarMinCaracteres) { return Array.Empty<PacienteBuscadorDto>(); }
        max = Math.Clamp(max <= 0 ? 20 : max, 1, BuscarMaxResultados);
        var palabras = t.ToLower().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(6).ToList();

        using var db = _dbFactory.Create();
        var q = db.Pacientes.AsNoTracking().Where(p => p.Activo);
        foreach (var w in palabras)
        {
            q = q.Where(p => p.NumeroDocumento.ToLower().Contains(w) || p.NombreCompleto.ToLower().Contains(w));
        }
        var exacto = t;
        return await q
            .OrderBy(p => p.NumeroDocumento == exacto ? 0 : 1)
            .ThenBy(p => p.NombreCompleto)
            .Take(max)
            .Select(p => new PacienteBuscadorDto(p.Id, p.TipoDocumento, p.NumeroDocumento, p.NombreCompleto, p.FechaNacimiento, p.Activo))
            .ToListAsync(ct);
    }

    public async Task<PacienteDetailDto?> GetAsync(Guid id, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var p = await db.Pacientes.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return null; }
        var contactos = await db.PacienteContactosEmergencia.AsNoTracking()
            .Where(c => c.PacienteId == id)
            .OrderBy(c => c.Orden).ThenBy(c => c.Nombre)
            .Select(c => new PacienteContactoEmergenciaDto(c.Id, c.Nombre, c.Parentesco, c.CodigoPais, c.Telefono, c.Orden, c.FirmaUrl))
            .ToListAsync(ct);
        // Traigo la lista N de contratos con nombre/codigo del contrato+aseguradora
        // (no solo el Id) para pintarlos en la tabla mini de /admision sin round-trips.
        var contratos = await (from pc in db.PacienteContratos.AsNoTracking()
                               join c in db.ContratosAseguradora.AsNoTracking() on pc.ContratoAseguradoraId equals c.Id
                               join a in db.Aseguradoras.AsNoTracking() on c.AseguradoraId equals a.Id
                               where pc.PacienteId == id
                               orderby pc.Orden
                               select new PacienteContratoDto(
                                   pc.Id, pc.ContratoAseguradoraId,
                                   a.Id, a.Nombre, c.CodigoContrato,
                                   pc.Orden))
                              .ToListAsync(ct);
        return new PacienteDetailDto(
            p.Id, p.NumeroDocumento, p.TipoDocumento,
            p.PrimerNombre, p.SegundoNombre, p.PrimerApellido, p.SegundoApellido,
            p.NombreCompleto, p.FechaNacimiento, p.Edad,
            p.IpsComentaId, p.CodigoAceptacion, p.FechaComentan,
            p.AseguradoraId, p.FechaIngresoPad, p.FechaEgresoPad,
            p.DiasEstancia, p.OpIngresoDias,
            p.Incapacidad, p.GrupoRh, p.TipoUsuarioId, p.Estado,
            p.ClasificacionPacienteId, p.ClasificacionGrupoPatologiaId,
            p.EstratoSocial, p.Sexo, p.EstadoCivil, p.Zona,
            p.Ocupacion, p.Regimen,
            contratos,
            p.Cie10Id, p.Cie10Codigo, p.DiagnosticoPrincipal,
            p.Tutela, p.TipoTutelaId, p.MedContratadoId,
            p.PaisResidenciaId, p.PaisOrigenId, p.DepartamentoId, p.MunicipioId,
            p.Direccion, p.Barrio, p.Ciudad,
            p.CodigoPaisTelefono, p.Telefono, p.Email,
            p.SedeAtencionId,
            p.ContactoEmergencia, p.Parentesco, p.TelefonoEmergencia,
            contactos,
            p.Activo,
            p.EstadoAdmision,
            p.CamposDinamicosJson,
            p.Ingreso, p.MotivoNoIngreso,
            p.FechaAtencion,
            p.UsuarioIngresoId, p.UsuarioIngresoNombre,
            p.ContratoPrincipal,
            p.Condicion, p.SlaIngresoMinutos,
            p.BarthelTotal, p.BarthelClasificacion, p.BarthelDatosJson, p.BarthelActualizadoEn,
            p.FechaFallecimiento, p.FallecimientoReportadoPor, p.CertificadoVisal, p.MotivoFallecimiento,
            p.MotivoIngresoId, p.DireccionDetalle);
    }

    /// <summary>Nombre legible de un usuario de plataforma: DisplayName, o la concatenacion de sus
    /// nombres/apellidos, o el correo como ultimo recurso.</summary>
    internal static string NombreUsuario(PlatformUser u)
    {
        if (!string.IsNullOrWhiteSpace(u.DisplayName)) { return u.DisplayName.Trim(); }
        var concat = string.Join(' ', new[] { u.PrimerNombre, u.SegundoNombre, u.PrimerApellido, u.SegundoApellido }
            .Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
        return concat.Length > 0 ? concat : u.Email;
    }

    public async Task<PacienteDetailDto?> SaveAsync(SavePacienteRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var doc = (req.NumeroDocumento ?? "").Trim();
        if (doc.Length == 0) { throw new InvalidOperationException("El numero de documento es obligatorio."); }
        var nombre = string.IsNullOrWhiteSpace(req.NombreCompleto)
            ? string.Join(' ', new[] { req.PrimerNombre, req.SegundoNombre, req.PrimerApellido, req.SegundoApellido }
                .Where(s => !string.IsNullOrWhiteSpace(s))).Trim()
            : req.NombreCompleto.Trim();
        if (nombre.Length == 0) { nombre = doc; }

        Paciente p;
        if (req.Id is Guid id)
        {
            p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new InvalidOperationException("Paciente no encontrado.");
            // Ola 8F (S5, IMP-97): el NN provisional solo se identifica en Urgencias (reconciliacion D17).
            if (PacienteNn.Es(p.TipoDocumento)) { throw new InvalidOperationException(PacienteNn.MsgNoModificar); }
            if (await db.Pacientes.AnyAsync(x => x.NumeroDocumento == doc && x.Id != id, ct)) { throw new InvalidOperationException($"Ya existe un paciente con documento '{doc}'."); }
        }
        else
        {
            if (_tenant.TenantId is not Guid tid) { return null; }
            if (await db.Pacientes.AnyAsync(x => x.NumeroDocumento == doc, ct)) { throw new InvalidOperationException($"Ya existe un paciente con documento '{doc}'."); }
            p = new Paciente { TenantId = tid };
            db.Pacientes.Add(p);
        }
        // Ola 8F (S5, IMP-97): Admision (ficha o importacion) no crea NN ni convierte un paciente en NN.
        if (PacienteNn.Es(req.TipoDocumento)) { throw new InvalidOperationException(PacienteNn.MsgSoloUrgencias); }

        // Identificacion
        p.NumeroDocumento = doc;
        p.TipoDocumento = string.IsNullOrWhiteSpace(req.TipoDocumento) ? "CC" : req.TipoDocumento.Trim();
        p.PrimerNombre = req.PrimerNombre?.Trim();
        p.SegundoNombre = req.SegundoNombre?.Trim();
        p.PrimerApellido = req.PrimerApellido?.Trim();
        p.SegundoApellido = req.SegundoApellido?.Trim();
        p.NombreCompleto = nombre;
        p.FechaNacimiento = req.FechaNacimiento;
        p.Edad = req.Edad ?? CalcularEdad(req.FechaNacimiento);

        // IMP-81: referencia e ingreso PAD viven en su HISTORICO (PacienteReferencia / PacienteIngresoPad)
        // y el paciente guarda copia del vigente. Si el paciente ya tiene historico, la ficha NO pisa esos
        // campos (los maneja el modal "Referencias e ingresos"). Sin historico (paciente nuevo, importacion
        // o legado) se toman de la request y, tras guardar, se siembra el primer registro del historico.
        var tieneRefs = req.Id is Guid && await db.PacienteReferencias.AnyAsync(x => x.PacienteId == p.Id, ct);
        var tieneIngs = req.Id is Guid && await db.PacienteIngresosPad.AnyAsync(x => x.PacienteId == p.Id, ct);

        // Admin PAD
        p.AseguradoraId = req.AseguradoraId;
        if (!tieneRefs)
        {
            p.IpsComentaId = req.IpsComentaId;
            p.CodigoAceptacion = req.CodigoAceptacion?.Trim();
            p.FechaComentan = req.FechaComentan;
        }
        if (!tieneIngs)
        {
            p.FechaIngresoPad = req.FechaIngresoPad;
            p.FechaEgresoPad = req.FechaEgresoPad;
            // IMP-79: Dias Estancia es DERIVADO de Ingreso/Egreso PAD (sin ingreso se respeta lo que venga, ej. importacion).
            p.DiasEstancia = req.Ingreso == false ? null : CalcularDiasEstancia(req.FechaIngresoPad, req.FechaEgresoPad) ?? req.DiasEstancia;
            p.OpIngresoDias = req.OpIngresoDias;
        }

        // Clasificaciones
        p.Incapacidad = req.Incapacidad?.Trim();
        p.GrupoRh = req.GrupoRh?.Trim();
        p.TipoUsuarioId = req.TipoUsuarioId;
        p.Estado = req.Estado?.Trim();
        p.ClasificacionPacienteId = req.ClasificacionPacienteId;
        p.ClasificacionGrupoPatologiaId = req.ClasificacionGrupoPatologiaId;
        p.EstratoSocial = req.EstratoSocial?.Trim();
        p.Sexo = Common.PacienteSexoHelper.ANombreCompleto(req.Sexo);
        p.EstadoCivil = req.EstadoCivil?.Trim();
        p.Zona = req.Zona?.Trim();
        p.Ocupacion = req.Ocupacion?.Trim();
        p.Regimen = req.Regimen?.Trim();

        // Contratos: la sincronizacion de la tabla N ocurre post-SaveChanges
        // del paciente (mas abajo). Ya no hay slots fijos que actualizar.

        // Diagnostico
        p.Cie10Id = req.Cie10Id;
        p.Cie10Codigo = req.Cie10Codigo?.Trim();
        p.DiagnosticoPrincipal = req.DiagnosticoPrincipal?.Trim();

        // Tutela
        p.Tutela = req.Tutela?.Trim();
        p.TipoTutelaId = req.TipoTutelaId;
        p.MedContratadoId = req.MedContratadoId;

        // Geografia
        p.PaisResidenciaId = req.PaisResidenciaId;
        p.PaisOrigenId = req.PaisOrigenId;
        p.DepartamentoId = req.DepartamentoId;
        p.MunicipioId = req.MunicipioId;
        p.Direccion = req.Direccion?.Trim();
        p.DireccionDetalle = string.IsNullOrWhiteSpace(req.DireccionDetalle) ? null : req.DireccionDetalle.Trim();
        p.Barrio = req.Barrio?.Trim();
        p.Ciudad = req.Ciudad?.Trim();

        // Contacto
        p.CodigoPaisTelefono = string.IsNullOrWhiteSpace(req.CodigoPaisTelefono) ? "+57" : req.CodigoPaisTelefono.Trim();
        p.Telefono = req.Telefono?.Trim();
        p.Email = req.Email?.Trim();

        // Sede
        p.SedeAtencionId = req.SedeAtencionId;

        // Campos dinamicos del tenant (jsonb plano). La UI envia el documento ya serializado.
        p.CamposDinamicosJson = string.IsNullOrWhiteSpace(req.CamposDinamicosJson) ? null : req.CamposDinamicosJson;

        // Decision de ingreso (CENSO). El motivo solo tiene sentido cuando NO ingresa: si ingresa
        // (true) o esta sin definir (null) se limpia para no dejar un motivo colgando.
        if (!tieneIngs)
        {
            p.Ingreso = req.Ingreso;
            p.MotivoNoIngreso = req.Ingreso == false
                ? (string.IsNullOrWhiteSpace(req.MotivoNoIngreso) ? null : req.MotivoNoIngreso.Trim())
                : null;
        }
        if (!tieneRefs)
        {
            p.FechaAtencion = req.FechaAtencion;
            // SLA del ingreso: minutos entre que la IPS comenta y la fecha de respuesta. Derivado
            // (no editable). Null si falta alguna fecha; se descartan negativos (datos invertidos) a 0.
            p.SlaIngresoMinutos = PacienteHistorialService.Sla(p.FechaComentan, p.FechaAtencion);
        }
        if (!tieneIngs)
        {
            // Condicion del paciente (CENSO): valor de una lista fija (se guarda el texto elegido).
            p.Condicion = string.IsNullOrWhiteSpace(req.Condicion) ? null : req.Condicion.Trim();
            // Motivo de ingreso (CENSO): FK a catalogos_paciente (tipo=MotivoIngreso).
            p.MotivoIngresoId = req.MotivoIngresoId;
            // Usuario del ingreso (CENSO): se guarda el Id del usuario elegido y se desnormaliza su
            // nombre al momento de guardar, para que el reporte lo muestre directo y quede estable.
            p.UsuarioIngresoId = req.UsuarioIngresoId;
            if (req.UsuarioIngresoId is Guid uid)
            {
                var u = await db.PlatformUsers.AsNoTracking().IgnoreQueryFilters()
                    .FirstOrDefaultAsync(x => x.Id == uid, ct);
                p.UsuarioIngresoNombre = u is null ? null : NombreUsuario(u);
            }
            else
            {
                p.UsuarioIngresoNombre = null;
            }
        }

        // Emergencia (campos legacy: el primer contacto de la lista pisa estos)
        var primero = req.ContactosEmergencia.FirstOrDefault();
        if (primero is not null && !string.IsNullOrWhiteSpace(primero.Nombre))
        {
            p.ContactoEmergencia = primero.Nombre.Trim();
            p.Parentesco = primero.Parentesco?.Trim();
            p.TelefonoEmergencia = primero.Telefono?.Trim();
        }
        else
        {
            p.ContactoEmergencia = req.ContactoEmergencia?.Trim();
            p.Parentesco = req.Parentesco?.Trim();
            p.TelefonoEmergencia = req.TelefonoEmergencia?.Trim();
        }

        p.Activo = req.Activo;
        await db.SaveChangesAsync(ct);

        // IMP-81: sin historico y con datos -> se siembra el primer registro (paciente nuevo / importacion).
        Guid? refSembradaId = null;
        if (!tieneRefs && (p.IpsComentaId is not null || !string.IsNullOrWhiteSpace(p.CodigoAceptacion) || p.FechaComentan is not null
                || p.FechaAtencion is not null))
        {
            var refSemilla = new PacienteReferencia
            {
                TenantId = p.TenantId, PacienteId = p.Id, IpsComentaId = p.IpsComentaId,
                CodigoAceptacion = string.IsNullOrWhiteSpace(p.CodigoAceptacion) ? null : p.CodigoAceptacion,
                FechaComentan = p.FechaComentan, FechaRespuesta = p.FechaAtencion, SlaMinutos = p.SlaIngresoMinutos,
                // Contrato del evento: el de la ficha al sembrar (primer registro del historico).
                ContratoAseguradoraId = p.AseguradoraId,
            };
            db.PacienteReferencias.Add(refSemilla);
            await db.SaveChangesAsync(ct);
            refSembradaId = refSemilla.Id;
        }
        if (!tieneIngs && (p.Ingreso is not null || !string.IsNullOrWhiteSpace(p.MotivoNoIngreso)
                || p.FechaIngresoPad is not null || p.FechaEgresoPad is not null || p.OpIngresoDias is not null
                || p.MotivoIngresoId is not null || p.UsuarioIngresoId is not null || !string.IsNullOrWhiteSpace(p.Condicion)))
        {
            db.PacienteIngresosPad.Add(new PacienteIngresoPad
            {
                TenantId = p.TenantId, PacienteId = p.Id, Ingreso = p.Ingreso, MotivoNoIngreso = p.MotivoNoIngreso,
                FechaIngreso = p.FechaIngresoPad, FechaEgreso = p.FechaEgresoPad,
                DiasEstancia = p.Ingreso == false ? null : CalcularDiasEstancia(p.FechaIngresoPad, p.FechaEgresoPad), OpIngresoDias = p.OpIngresoDias,
                MotivoIngresoId = p.MotivoIngresoId, UsuarioIngresoId = p.UsuarioIngresoId,
                UsuarioIngresoNombre = p.UsuarioIngresoNombre, Condicion = p.Condicion,
                // El ingreso sembrado cuelga de la referencia vigente (la recien sembrada o la que ya habia).
                ReferenciaId = refSembradaId ?? await db.PacienteReferencias.Where(x => x.PacienteId == p.Id)
                    .OrderByDescending(x => x.FechaComentan.HasValue).ThenByDescending(x => x.FechaComentan).ThenByDescending(x => x.CreatedAt)
                    .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(ct),
            });
            await db.SaveChangesAsync(ct);
        }

        // Sincronizar lista de contactos. Estrategia simple: borrar todos los
        // existentes y reescribir desde la request. Es seguro porque la entidad
        // no tiene FKs entrantes (no rompe datos clinicos).
        if (_tenant.TenantId is Guid tidSync)
        {
            var anteriores = await db.PacienteContactosEmergencia
                .Where(c => c.PacienteId == p.Id)
                .ToListAsync(ct);
            if (anteriores.Count > 0) { db.PacienteContactosEmergencia.RemoveRange(anteriores); }

            var nuevos = req.ContactosEmergencia
                .Where(c => !string.IsNullOrWhiteSpace(c.Nombre))
                .Select((c, i) => new PacienteContactoEmergencia
                {
                    TenantId = tidSync,
                    PacienteId = p.Id,
                    Nombre = c.Nombre.Trim(),
                    Parentesco = c.Parentesco?.Trim(),
                    CodigoPais = string.IsNullOrWhiteSpace(c.CodigoPais) ? "+57" : c.CodigoPais.Trim(),
                    Telefono = c.Telefono?.Trim(),
                    Orden = c.Orden > 0 ? c.Orden : i + 1,
                    FirmaUrl = string.IsNullOrWhiteSpace(c.FirmaUrl) ? null : c.FirmaUrl
                })
                .ToList();
            if (nuevos.Count > 0) { db.PacienteContactosEmergencia.AddRange(nuevos); }
            await db.SaveChangesAsync(ct);
        }

        // Sincronizar lista N de contratos. Estrategia simple: borrar todos
        // los existentes y reescribir desde la request. Es seguro porque
        // no hay FKs entrantes a paciente_contratos.
        if (_tenant.TenantId is Guid tidCtr)
        {
            var anteriores = await db.PacienteContratos
                .Where(x => x.PacienteId == p.Id)
                .ToListAsync(ct);
            if (anteriores.Count > 0) { db.PacienteContratos.RemoveRange(anteriores); }

            var nuevos = req.Contratos
                .Where(c => c.ContratoAseguradoraId != Guid.Empty)
                .Select((c, i) => new PacienteContrato
                {
                    TenantId = tidCtr,
                    PacienteId = p.Id,
                    ContratoAseguradoraId = c.ContratoAseguradoraId,
                    Orden = c.Orden > 0 ? c.Orden : i + 1
                })
                .GroupBy(c => c.ContratoAseguradoraId) // dedup por unique (paciente, contrato)
                .Select(g => g.First())
                .ToList();
            if (nuevos.Count > 0) { db.PacienteContratos.AddRange(nuevos); }

            // Contrato principal (CENSO): nombre de la aseguradora del contrato de Orden 1. La tabla
            // pivote no se puede cruzar como un FK en el constructor, asi que se desnormaliza aqui.
            var principalId = nuevos
                .OrderBy(c => c.Orden)
                .Select(c => (Guid?)c.ContratoAseguradoraId)
                .FirstOrDefault();
            p.ContratoPrincipal = principalId is Guid pcid
                ? await (from c in db.ContratosAseguradora.AsNoTracking()
                         join a in db.Aseguradoras.AsNoTracking() on c.AseguradoraId equals a.Id
                         where c.Id == pcid
                         select a.Nombre).FirstOrDefaultAsync(ct)
                : null;

            await db.SaveChangesAsync(ct);
        }

        return await GetAsync(p.Id, ct);
    }

    public async Task<bool> DeleteAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return false; }

        // Las FK a pacientes en asignaciones / historias_clinicas / notas_medicas
        // estan en ON DELETE RESTRICT, asi que el hard delete revienta con un
        // error crudo de Postgres si el paciente ya tiene datos clinicos. Aqui
        // lo chequeamos antes y devolvemos un mensaje legible. Si necesita
        // desactivarlo, el usuario tiene el flag Activo en la UI.
        var hcs    = await db.HistoriasClinicas.AsNoTracking().CountAsync(x => x.PacienteId == id, ct);
        var notas  = await db.NotasMedicas.AsNoTracking().CountAsync(x => x.PacienteId == id, ct);
        var asigs  = await db.Asignaciones.AsNoTracking().CountAsync(x => x.PacienteId == id, ct);
        // IMP-117: los episodios nunca se borran (tambien son FK RESTRICT a pacientes).
        var episodios = await db.Episodios.AsNoTracking().CountAsync(x => x.PacienteId == id, ct);
        if (hcs + notas + asigs + episodios > 0)
        {
            var partes = new List<string>();
            if (hcs   > 0) { partes.Add($"{hcs} historia(s) clinica(s)"); }
            if (notas > 0) { partes.Add($"{notas} nota(s) medica(s)"); }
            if (asigs > 0) { partes.Add($"{asigs} asignacion(es)"); }
            if (episodios > 0) { partes.Add($"{episodios} episodio(s) de atencion"); }
            throw new InvalidOperationException(
                $"No se puede eliminar el paciente \"{p.NombreCompleto}\" porque tiene datos clinicos asociados: "
                + string.Join(", ", partes)
                + ". Usa el switch \"Activo\" para desactivarlo.");
        }

        db.Pacientes.Remove(p);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> DesactivarAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return false; }
        if (!p.Activo) { return true; }
        // Cierre de la Ola 8, C2.1 (Q-C-2 a): un NN con su episodio de urgencias abierto lo inactiva Urgencias.
        if (PacienteNn.Es(p.TipoDocumento) && await EpisodioUrgenciasAbiertoAsync(db, p.Id, ct))
            throw new InvalidOperationException(PacienteNn.MsgNnConEpisodioAbierto);
        p.Activo = false;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<bool> NnConEpisodioUrgenciasAbiertoAsync(Guid id, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var tipo = await db.Pacientes.AsNoTracking().Where(x => x.Id == id).Select(x => x.TipoDocumento).FirstOrDefaultAsync(ct);
        return PacienteNn.Es(tipo) && await EpisodioUrgenciasAbiertoAsync(db, id, ct);
    }

    /// <summary>Episodio de urgencias activo y no terminal del paciente (misma regla que la 8.1 para "abierto").</summary>
    private static Task<bool> EpisodioUrgenciasAbiertoAsync(IApplicationDbContext db, Guid pacienteId, CancellationToken ct) =>
        db.Episodios.AsNoTracking().AnyAsync(e => e.PacienteId == pacienteId && e.Tipo == EpisodioTipo.Urgencias && e.Activo
            && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled
            && e.Estado != EpisodioEstado.EnteredInError, ct);

    public async Task<string?> UpdateTelefonoAsync(Guid pacienteId, string telefono, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == pacienteId, ct);
        if (p is null) { return null; }
        // Normalizamos a solo digitos (descartamos +, espacios, guiones).
        var digits = new string((telefono ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length == 0) { return null; }

        // El telefono entrante viene como {codigoPais}{local}. Separamos para que
        // p.Telefono guarde solo los locales (multi-valor separados por "; ") y el
        // codigo pais viva en p.CodigoPaisTelefono. Evita corromper el formato
        // multi-telefono: "Actualizar" solo reemplaza el PRINCIPAL, preserva los demas.
        var codigoPais = (p.CodigoPaisTelefono ?? "+57").TrimStart('+');
        var local = digits;
        if (codigoPais.Length > 0 && local.StartsWith(codigoPais) && local.Length > codigoPais.Length)
        {
            local = local.Substring(codigoPais.Length);
        }
        if (local.Length == 0) { local = digits; }

        var existentes = PacienteTelefonoHelper.Enumerar(p.Telefono)
            .Select(t => new string(t.Where(char.IsDigit).ToArray()))
            .Where(t => t.Length > 0 && t != local)
            .ToList();
        var nuevaLista = new List<string> { local };
        nuevaLista.AddRange(existentes);
        p.Telefono = PacienteTelefonoHelper.Empaquetar(nuevaLista);

        await db.SaveChangesAsync(ct);
        // Devolvemos {codigoPaisSinPlus}{local} para que el chat lo use como ContactPhone.
        return codigoPais + local;
    }

    public async Task<IReadOnlyList<PacienteContactoEmergenciaDto>> ListContactosEmergenciaAsync(Guid pacienteId, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        return await db.PacienteContactosEmergencia.AsNoTracking()
            .Where(c => c.PacienteId == pacienteId)
            .OrderBy(c => c.Orden).ThenBy(c => c.Nombre)
            .Select(c => new PacienteContactoEmergenciaDto(
                c.Id, c.Nombre, c.Parentesco, c.CodigoPais, c.Telefono, c.Orden, c.FirmaUrl))
            .ToListAsync(ct);
    }

    public async Task<PacienteContactoEmergenciaDto?> UpsertContactoEmergenciaAsync(Guid pacienteId, PacienteContactoEmergenciaDto contacto, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        if (_tenant.TenantId is not Guid tenantId) { return null; }
        var paciente = await db.Pacientes.FirstOrDefaultAsync(p => p.Id == pacienteId, ct);
        if (paciente is null) { return null; }

        PacienteContactoEmergencia entidad;
        if (contacto.Id is Guid existingId)
        {
            entidad = await db.PacienteContactosEmergencia
                .FirstOrDefaultAsync(c => c.Id == existingId && c.PacienteId == pacienteId, ct)
                ?? throw new InvalidOperationException("Contacto no encontrado.");
        }
        else
        {
            // Nuevo contacto: le damos el siguiente Orden libre.
            var siguienteOrden = 1 + (await db.PacienteContactosEmergencia
                .Where(c => c.PacienteId == pacienteId)
                .Select(c => (int?)c.Orden)
                .MaxAsync(ct) ?? 0);
            entidad = new PacienteContactoEmergencia
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                PacienteId = pacienteId,
                Orden = siguienteOrden
            };
            db.PacienteContactosEmergencia.Add(entidad);
        }
        entidad.Nombre = (contacto.Nombre ?? string.Empty).Trim();
        entidad.Parentesco = string.IsNullOrWhiteSpace(contacto.Parentesco) ? null : contacto.Parentesco!.Trim();
        entidad.CodigoPais = string.IsNullOrWhiteSpace(contacto.CodigoPais) ? "+57" : contacto.CodigoPais!;
        entidad.Telefono = string.IsNullOrWhiteSpace(contacto.Telefono)
            ? null
            : new string(contacto.Telefono!.Where(char.IsDigit).ToArray());
        if (contacto.FirmaUrl is not null) { entidad.FirmaUrl = contacto.FirmaUrl; }
        await db.SaveChangesAsync(ct);
        return new PacienteContactoEmergenciaDto(
            entidad.Id, entidad.Nombre, entidad.Parentesco, entidad.CodigoPais,
            entidad.Telefono, entidad.Orden, entidad.FirmaUrl);
    }

    private static int? CalcularEdad(DateOnly? fechaNacimiento)
    {
        if (fechaNacimiento is not DateOnly fn) { return null; }
        var hoy = DateOnly.FromDateTime(DateTime.UtcNow);
        var edad = hoy.Year - fn.Year;
        if (fn > hoy.AddYears(-edad)) { edad--; }
        return edad < 0 || edad > 130 ? null : edad;
    }

    /// <summary>IMP-79: Dias Estancia = Egreso PAD - Ingreso PAD + 1 (cuenta ambos dias; mismo dia = 1).
    /// Sin egreso cuenta hasta HOY en hora Colombia (UTC-5). Egreso anterior al ingreso o sin ingreso = null.
    /// La usa tambien la pantalla de Admision para mostrar el valor al vuelo.</summary>
    public static int? CalcularDiasEstancia(DateOnly? ingreso, DateOnly? egreso, DateTime? utcAhora = null)
    {
        if (ingreso is not DateOnly i) { return null; }
        var fin = egreso ?? DateOnly.FromDateTime((utcAhora ?? DateTime.UtcNow).AddHours(-5));
        var dias = fin.DayNumber - i.DayNumber;
        return dias >= 0 ? dias + 1 : null;
    }

    // =========================================================================
    // Cerrar / Reabrir admision del paciente
    // =========================================================================

    /// <summary>
    /// Valida los campos obligatorios y cambia el estado a Cerrado. Los campos
    /// EXCLUIDOS de la validacion son (por decision de negocio): DiasEstancia,
    /// OpIngresoDias, GrupoRh, Email. El resto (identificacion, fechas basicas,
    /// admin PAD, contactos, geografia, contactos de emergencia) es obligatorio
    /// para permitir el cierre. Un paciente Cerrado ya no se puede editar ni
    /// eliminar hasta que un admin lo reabra.
    /// </summary>
    public async Task<CerrarPacienteResult> CerrarAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var p = await db.Pacientes
            .Include(x => x.ContactosEmergencia)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return new CerrarPacienteResult(false, new[] { "Paciente no existe" }); }
        // Ola 8F (S5, IMP-97): la admision de un NN provisional no se cierra desde Admision.
        if (PacienteNn.Es(p.TipoDocumento)) { throw new InvalidOperationException(PacienteNn.MsgNoModificar); }

        // PC-4: al menos un contrato en paciente_contratos (reemplaza check Contrato1Id).
        var tieneContrato = await db.PacienteContratos.AsNoTracking()
            .AnyAsync(pc => pc.PacienteId == p.Id, ct);
        var faltantes = ValidarCamposObligatorios(p, tieneContrato);
        if (faltantes.Count > 0)
        {
            return new CerrarPacienteResult(false, faltantes);
        }

        var estadoPrev = p.EstadoAdmision;
        p.EstadoAdmision = "Cerrado";
        p.FechaCierreAdmision = DateTimeOffset.UtcNow;
        _audit.Write(db, actor, "paciente.cerrar", nameof(Paciente), p.Id,
            previousValue: new { estadoAdmision = estadoPrev },
            newValue: new { estadoAdmision = p.EstadoAdmision, fechaCierre = p.FechaCierreAdmision, documento = p.NumeroDocumento, nombre = p.NombreCompleto },
            tenantId: p.TenantId);
        await db.SaveChangesAsync(ct);
        return new CerrarPacienteResult(true, Array.Empty<string>());
    }

    /// <summary>Vuelve el paciente a estado Abierto. Auditoria obligatoria: la
    /// reapertura permite editar y eliminar de nuevo — es una accion administrativa.</summary>
    public async Task<bool> ReabrirAsync(Guid id, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) { return false; }
        if (!string.Equals(p.EstadoAdmision, "Cerrado", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Solo se puede reabrir un paciente que este Cerrado.");
        }
        var fechaCierrePrev = p.FechaCierreAdmision;
        p.EstadoAdmision = "Abierto";
        p.FechaCierreAdmision = null;
        _audit.Write(db, actor, "paciente.reabrir", nameof(Paciente), p.Id,
            previousValue: new { estadoAdmision = "Cerrado", fechaCierre = fechaCierrePrev },
            newValue: new { estadoAdmision = p.EstadoAdmision, documento = p.NumeroDocumento, nombre = p.NombreCompleto },
            tenantId: p.TenantId);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Registra el deceso: fija Estado "FALLECIMIENTO" + datos del fallecimiento y cierra la
    /// admision automaticamente (sin exigir los obligatorios del cierre normal; el deceso manda).
    /// El PDF del certificado se adjunta por separado desde la UI (mecanismo de documentos).
    /// </summary>
    public async Task<bool> RegistrarDecesoAsync(RegistrarDecesoRequest req, Guid actor, CancellationToken ct = default)
    {
        using var db = _dbFactory.Create();
        var p = await db.Pacientes.FirstOrDefaultAsync(x => x.Id == req.PacienteId, ct);
        if (p is null) { return false; }

        var estadoPrev = p.Estado;
        var estadoAdmPrev = p.EstadoAdmision;

        p.Estado = "FALLECIMIENTO";
        p.FechaFallecimiento = req.FechaFallecimiento;
        p.FallecimientoReportadoPorId = req.ReportadoPorId;
        p.FallecimientoReportadoPor = string.IsNullOrWhiteSpace(req.ReportadoPorNombre) ? null : req.ReportadoPorNombre.Trim();
        p.CertificadoVisal = req.CertificadoVisal ? "SI" : "NO";
        p.MotivoFallecimiento = string.IsNullOrWhiteSpace(req.Motivo) ? null : req.Motivo.Trim();

        // Cierre automatico: no se agregan mas servicios. El deceso cierra aunque falten
        // campos obligatorios del cierre normal.
        if (!string.Equals(p.EstadoAdmision, "Cerrado", StringComparison.OrdinalIgnoreCase))
        {
            p.EstadoAdmision = "Cerrado";
            p.FechaCierreAdmision = DateTimeOffset.UtcNow;
        }

        _audit.Write(db, actor, "paciente.deceso", nameof(Paciente), p.Id,
            previousValue: new { estado = estadoPrev, estadoAdmision = estadoAdmPrev },
            newValue: new
            {
                estado = p.Estado,
                estadoAdmision = p.EstadoAdmision,
                fechaFallecimiento = p.FechaFallecimiento,
                certificadoVisal = p.CertificadoVisal,
                reportadoPor = p.FallecimientoReportadoPor,
                documento = p.NumeroDocumento,
                nombre = p.NombreCompleto,
            },
            tenantId: p.TenantId);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Retorna la lista de campos obligatorios que NO estan diligenciados. Si
    /// esta vacia, el paciente esta listo para cerrarse. Los nombres devueltos
    /// son legibles para mostrarlos al usuario en el modal de error.
    /// EXCLUIDOS (opcionales): DiasEstancia, OpIngresoDias, GrupoRh, Email.
    /// </summary>
    private static List<string> ValidarCamposObligatorios(Paciente p, bool tieneContrato)
    {
        var faltantes = new List<string>();
        // Identificacion
        if (string.IsNullOrWhiteSpace(p.NumeroDocumento)) { faltantes.Add("Numero de documento"); }
        if (string.IsNullOrWhiteSpace(p.TipoDocumento)) { faltantes.Add("Tipo de documento"); }
        if (string.IsNullOrWhiteSpace(p.NombreCompleto)) { faltantes.Add("Nombre completo"); }
        if (string.IsNullOrWhiteSpace(p.PrimerNombre)) { faltantes.Add("Primer nombre"); }
        if (string.IsNullOrWhiteSpace(p.PrimerApellido)) { faltantes.Add("Primer apellido"); }
        if (p.FechaNacimiento is null) { faltantes.Add("Fecha de nacimiento"); }
        if (string.IsNullOrWhiteSpace(p.Sexo)) { faltantes.Add("Sexo"); }
        if (string.IsNullOrWhiteSpace(p.EstadoCivil)) { faltantes.Add("Estado civil"); }
        // Admin PAD (IPS que remite / codigo aceptacion / fechas / aseguradora / diagnostico)
        if (p.IpsComentaId is null) { faltantes.Add("IPS que comenta"); }
        if (string.IsNullOrWhiteSpace(p.CodigoAceptacion)) { faltantes.Add("Codigo de aceptacion"); }
        if (p.FechaComentan is null) { faltantes.Add("Fecha comentan"); }
        if (p.AseguradoraId is null) { faltantes.Add("Aseguradora"); }
        if (p.FechaIngresoPad is null) { faltantes.Add("Fecha ingreso PAD"); }
        if (!tieneContrato) { faltantes.Add("Contrato del paciente (al menos uno)"); }
        if (string.IsNullOrWhiteSpace(p.Cie10Codigo)) { faltantes.Add("Codigo CIE-10 / diagnostico"); }
        if (string.IsNullOrWhiteSpace(p.DiagnosticoPrincipal)) { faltantes.Add("Diagnostico principal"); }
        // Clasificaciones
        if (p.TipoUsuarioId is null) { faltantes.Add("Tipo de usuario"); }
        if (string.IsNullOrWhiteSpace(p.Estado)) { faltantes.Add("Estado clinico"); }
        if (string.IsNullOrWhiteSpace(p.Regimen)) { faltantes.Add("Regimen"); }
        // Geografia
        if (p.PaisResidenciaId is null) { faltantes.Add("Pais de residencia"); }
        if (p.DepartamentoId is null) { faltantes.Add("Departamento"); }
        if (p.MunicipioId is null) { faltantes.Add("Municipio"); }
        if (string.IsNullOrWhiteSpace(p.Direccion)) { faltantes.Add("Direccion"); }
        // Contacto (Telefono obligatorio; Email opcional)
        if (string.IsNullOrWhiteSpace(p.Telefono)) { faltantes.Add("Telefono"); }
        // Sede
        if (p.SedeAtencionId is null) { faltantes.Add("Sede de atencion"); }
        // Contacto de emergencia: al menos uno con nombre + parentesco + telefono
        var tieneEmergencia = !string.IsNullOrWhiteSpace(p.ContactoEmergencia)
                           && !string.IsNullOrWhiteSpace(p.Parentesco)
                           && !string.IsNullOrWhiteSpace(p.TelefonoEmergencia);
        if (!tieneEmergencia && p.ContactosEmergencia.Count == 0)
        {
            faltantes.Add("Contacto de emergencia (nombre, parentesco y telefono)");
        }
        return faltantes;
    }
}
