using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 5A (doc 4 seccion 3, F3, F4, F5, F11): operacion de los codigos tiempo-dependientes. Cada accion abre UNA
/// transaccion propia; la alerta, la reserva del box (D29) y la auditoria van en ella. La notificacion WhatsApp es
/// best-effort despues del commit. Ninguna regla clinica vive aqui: el checklist sale de la politica de la sede de la
/// unidad (foto al activar) y el disparador de D24 de la regla codigosSugeridos del protocolo del triaje vigente.
/// </summary>
public sealed partial class CodigoActivacionService
{
    public const string ReferenciaTipoCodigo = nameof(CodigoActivacion);
    public const int MotivoCriterioMin = 10;
    public const int MotivoMin = 5;
    public const int HitoMaxLength = 60;
    private static readonly TimeSpan ToleranciaReloj = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan HoraColombia = TimeSpan.FromHours(-5);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string MsgYaActivo(string tipoNombre) => $"Ya hay un codigo {tipoNombre} activo en este episodio: cierralo o cancelalo antes de activar otro.";

    // ---------- activar ----------

    public async Task<CodigoActivacionDto> ActivarAsync(ActivarCodigoCmd cmd, bool tienePermiso, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        if (!tienePermiso) throw new InvalidOperationException("Activar un codigo requiere el permiso de codigos del modulo (urgencias.codigos u hospitalizacion.codigos).");
        var actor = Actor();
        var alertaTipo = Txt(cmd.AlertaTipo) ?? throw new InvalidOperationException("Indica el tipo de alerta del codigo.");
        CodigoActivacion codigo;
        CodigoActivacionTipo tipo;
        UrgenciasPolicyDto politica;
        Guid sede;
        using (var db = dbFactory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var tenantId = EpisodiosDb.Tenant(tenant);
            tipo = await TipoActivoAsync(db, cmd.Tipo, ct);
            if (!tipo.RequiereEpisodio)
                throw new InvalidOperationException($"El codigo {tipo.Nombre} es de unidad: se activa desde la unidad, sin episodio.");
            var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == cmd.EpisodioId, ct)
                ?? throw new InvalidOperationException("El episodio no existe.");
            if (!e.Activo || EpisodioTransicionValidator.EsTerminal(e.Estado))
                throw new InvalidOperationException("El episodio esta cerrado: no se puede activar un codigo.");
            if (cmd.Modulo == AlertaModulo.Urgencias && e.Tipo != EpisodioTipo.Urgencias)
                throw new InvalidOperationException("El episodio no es de urgencias.");
            var (unidad, box) = await UnidadYBoxAsync(db, cmd.LocationId ?? e.UnidadActualId, cmd.Modulo, ct);
            // O7 (Capa 9 ola 5): si se indica la cama o el box, debe ser donde esta el paciente ahora (la ficha pudo quedar vieja tras un traslado).
            if (box is not null && await db.EpisodioUbicaciones.Where(u => u.EpisodioId == e.Id && u.Hasta == null && !u.EsReserva)
                    .Select(u => (Guid?)u.LocationId).FirstOrDefaultAsync(ct) is Guid dondeEsta && dondeEsta != box.Id)
                throw new InvalidOperationException("El paciente ya no esta en esa ubicacion: vuelve a abrir la ficha.");
            sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct) ?? e.SucursalId;
            if (sede != e.SucursalId) throw new InvalidOperationException("La unidad del codigo es de otra sede.");
            if (await db.CodigosActivacion.AnyAsync(c => c.EpisodioId == e.Id && c.Tipo == tipo.Codigo && c.CanceladoEn == null && c.CerradoEn == null, ct))
                throw new InvalidOperationException(MsgYaActivo(tipo.Nombre));

            // F3 (D24 generalizado): el disparador es la regla codigosSugeridos del protocolo del triaje vigente.
            var (sinTriaje, criterioClinico) = await DisparadorAsync(db, e.Id, tipo.Codigo, ct);
            var motivo = Txt(cmd.Observacion);
            if (criterioClinico && (motivo is null || motivo.Length < MotivoCriterioMin))
                throw new InvalidOperationException(
                    $"El triaje no cumple el disparador del codigo {tipo.Nombre}: para activarlo por criterio clinico indica el motivo (minimo {MotivoCriterioMin} caracteres).");

            politica = await politicas.GetAsync(sede, ct);
            codigo = new CodigoActivacion
            {
                TenantId = tenantId,
                EpisodioId = e.Id,
                UnidadLocationId = unidad.Id,
                Tipo = tipo.Codigo,
                Modulo = cmd.Modulo,
                ActivadoEn = clock.GetUtcNow(),
                ActivadoPorUsuarioId = actor,
                MotivoActivacion = Cortar(motivo),
                ChecklistJson = ChecklistDe(politica.CodigosChecklistJson, tipo.Codigo),
            };
            db.CodigosActivacion.Add(codigo);
            await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(cmd.Modulo, alertaTipo, AlertaSeveridad.Critica,
                $"{TituloCodigo(tipo.Nombre)} activado - {e.Numero}", $"{TituloCodigo(tipo.Nombre)} activado en {unidad.Nombre}.", e.Id, e.PacienteId, unidad.Id,
                codigo.Id, ReferenciaTipoCodigo, JsonSerializer.Serialize(new { codigoId = codigo.Id, tipo = tipo.Codigo }), null, null), ct);

            // D29 (F4): sobre una prealerta con box elegido, el box queda reservado (8.1 ReservarAsync).
            Guid? reservado = null;
            if (e.Estado == EpisodioEstado.Planned && box is not null)
            {
                var actual = await UrgenciasEpisodioService.ReservaAbiertaAsync(db, e.Id, ct);
                if (actual is null)
                {
                    await ubicaciones.ReservarAsync(db, new ReservarUbicacionCmd(e.Id, box.Id, $"Reservado (codigo {tipo.Nombre}) - prealerta {e.Numero}"), ct);
                    reservado = box.Id;
                }
                else if (actual != box.Id)
                    throw new InvalidOperationException("La prealerta ya tiene otro box reservado: cancela esa reserva o activa el codigo sobre ese box.");
            }
            audit.Auditar(db, tenant, "urgencias.codigo_activar", nameof(CodigoActivacion), codigo.Id, null,
                new { codigo.Tipo, Modulo = codigo.Modulo.ToString(), codigo.EpisodioId, codigo.UnidadLocationId, SinTriaje = sinTriaje,
                    CriterioClinico = criterioClinico, BoxReservado = reservado, ConChecklist = codigo.ChecklistJson is not null },
                tenantId, codigo.MotivoActivacion);
            await EpisodiosDb.GuardarAsync(db, ct, MsgYaActivo(tipo.Nombre));
            await tx.CommitAsync(ct);
        }
        await NotificarAsync(politica, new CodigoActivacionNotificacion(codigo.TenantId, sede, codigo.Id, tipo.Codigo, tipo.Nombre, codigo.UnidadLocationId,
            codigo.EpisodioId, codigo.ActivadoEn), ct);
        return await GetCodigoAsync(codigo.Id, ct);
    }

    public async Task<CodigoActivacionDto> ActivarUnidadAsync(Guid unidadLocationId, string tipoCodigo, AlertaModulo modulo, string alertaTipo, string? observacion,
        bool tienePermiso, CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException("Activar un codigo requiere el permiso de codigos del modulo (urgencias.codigos u hospitalizacion.codigos).");
        var actor = Actor();
        var tipoAlerta = Txt(alertaTipo) ?? throw new InvalidOperationException("Indica el tipo de alerta del codigo.");
        CodigoActivacion codigo;
        CodigoActivacionTipo tipo;
        UrgenciasPolicyDto politica;
        Guid sede;
        using (var db = dbFactory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var tenantId = EpisodiosDb.Tenant(tenant);
            tipo = await TipoActivoAsync(db, tipoCodigo, ct);
            if (tipo.RequiereEpisodio)
                throw new InvalidOperationException($"El codigo {tipo.Nombre} se activa sobre un episodio, no sobre la unidad.");
            var (unidad, box) = await UnidadYBoxAsync(db, unidadLocationId, modulo, ct);
            if (box is not null) throw new InvalidOperationException("Un codigo de unidad se activa sobre la unidad, no sobre un box.");
            sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct)
                ?? throw new InvalidOperationException("La unidad no tiene sede.");
            // Codigo de unidad: el indice unico no aplica (EpisodioId null); la regla la impone el servicio.
            // Ola 8A (O2 de la 5A): SELECT ... FOR UPDATE sobre la fila de la unidad antes del precheck: dos activaciones
            // concurrentes de la misma unidad se serializan y la segunda ve la primera ya confirmada (sin esquema).
            await EpisodiosDb.BloquearLocationAsync(db, unidad.Id, tenantId, ct);
            if (await db.CodigosActivacion.AnyAsync(c => c.EpisodioId == null && c.UnidadLocationId == unidad.Id && c.Tipo == tipo.Codigo
                    && c.CanceladoEn == null && c.CerradoEn == null, ct))
                throw new InvalidOperationException($"Ya hay un codigo {tipo.Nombre} activo en la unidad: cierralo o cancelalo antes de activar otro.");
            politica = await politicas.GetAsync(sede, ct);
            codigo = new CodigoActivacion
            {
                TenantId = tenantId,
                EpisodioId = null,
                UnidadLocationId = unidad.Id,
                Tipo = tipo.Codigo,
                Modulo = modulo,
                ActivadoEn = clock.GetUtcNow(),
                ActivadoPorUsuarioId = actor,
                MotivoActivacion = Cortar(Txt(observacion)),
                ChecklistJson = ChecklistDe(politica.CodigosChecklistJson, tipo.Codigo),
            };
            db.CodigosActivacion.Add(codigo);
            await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(modulo, tipoAlerta, AlertaSeveridad.Critica,
                $"{TituloCodigo(tipo.Nombre)} activado en {unidad.Nombre}", null, null, null, unidad.Id, codigo.Id, ReferenciaTipoCodigo,
                JsonSerializer.Serialize(new { codigoId = codigo.Id, tipo = tipo.Codigo }), null, null), ct);
            audit.Auditar(db, tenant, "urgencias.codigo_activar", nameof(CodigoActivacion), codigo.Id, null,
                new { codigo.Tipo, Modulo = codigo.Modulo.ToString(), EpisodioId = (Guid?)null, codigo.UnidadLocationId, DeUnidad = true,
                    ConChecklist = codigo.ChecklistJson is not null },
                tenantId, codigo.MotivoActivacion);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        await NotificarAsync(politica, new CodigoActivacionNotificacion(codigo.TenantId, sede, codigo.Id, tipo.Codigo, tipo.Nombre, codigo.UnidadLocationId,
            null, codigo.ActivadoEn), ct);
        return await GetCodigoAsync(codigo.Id, ct);
    }

    // ---------- hitos, cancelar, cerrar ----------

    public async Task<CodigoActivacionDto> RegistrarHitoAsync(Guid codigoId, string hito, DateTimeOffset? en, Guid usuarioId, bool tienePermiso,
        CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException("Registrar hitos de un codigo requiere el permiso de codigos del modulo (urgencias.codigos u hospitalizacion.codigos).");
        var nombre = Txt(hito) ?? throw new InvalidOperationException("Indica el hito.");
        if (nombre.Length > HitoMaxLength) throw new InvalidOperationException($"El nombre del hito admite maximo {HitoMaxLength} caracteres.");
        using (var db = dbFactory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var tenantId = EpisodiosDb.Tenant(tenant);
            var c = await CodigoActivoAsync(db, codigoId, ct);
            var ahora = clock.GetUtcNow();
            var cuando = (en ?? ahora).ToUniversalTime();
            if (cuando > ahora + ToleranciaReloj) throw new InvalidOperationException("La hora del hito no puede ser futura.");
            if (cuando < c.ActivadoEn) throw new InvalidOperationException("La hora del hito no puede ser anterior a la activacion del codigo.");
            var checklist = LeerChecklist(c.ChecklistJson);
            var item = checklist.FirstOrDefault(i => string.Equals(i.Hito, nombre, StringComparison.OrdinalIgnoreCase));
            if (item is not null) nombre = item.Hito;   // grafia del checklist
            var hitos = LeerHitos(c.HitosJson);
            if (item is not null && hitos.Any(h => string.Equals(h.Hito, nombre, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"El hito {nombre} ya esta registrado.");
            hitos.Add(new CodigoHitoDto(nombre, cuando, usuarioId));
            c.HitosJson = JsonSerializer.Serialize(hitos.OrderBy(h => h.En).ToList(), Json);
            await alertas.CerrarPorReferenciaAsync(db, c.Modulo, [ReferenciaHito(c.Id, nombre)], "Hito registrado", ct);
            audit.Auditar(db, tenant, "urgencias.codigo_hito", nameof(CodigoActivacion), c.Id, null, new { Hito = nombre, En = cuando, Por = usuarioId }, tenantId);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return await GetCodigoAsync(codigoId, ct);
    }

    public async Task<CodigoActivacionDto> CancelarAsync(Guid codigoId, string motivo, Guid usuarioId, bool tienePermiso, CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException("Cancelar un codigo requiere el permiso de codigos del modulo (urgencias.codigos u hospitalizacion.codigos).");
        var m = Txt(motivo);
        if (m is null || m.Length < MotivoMin) throw new InvalidOperationException($"Indica el motivo de la cancelacion (minimo {MotivoMin} caracteres).");
        using (var db = dbFactory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var tenantId = EpisodiosDb.Tenant(tenant);
            var c = await CodigoActivoAsync(db, codigoId, ct);
            c.CanceladoEn = clock.GetUtcNow();
            c.CanceladoPorUsuarioId = usuarioId;
            c.MotivoCancelacion = Cortar(m);
            await alertas.CerrarPorReferenciaAsync(db, c.Modulo, ReferenciasDe(c), "Codigo cancelado", ct);
            var triajePendiente = await AlertarTriajeCompletoPendienteAsync(db, c, ct);   // 8G, Q-8G-5 (a)
            Guid? liberado = null;
            if (c.EpisodioId is Guid episodioId)
                liberado = await LiberarReservaSiCorrespondeAsync(db, episodioId, c.Id, "Codigo cancelado", tenantId, ct);
            audit.Auditar(db, tenant, "urgencias.codigo_cancelar", nameof(CodigoActivacion), c.Id, new { Activo = true },
                new { Activo = false, c.CanceladoEn, BoxLiberado = liberado, TriajeCompletoPendiente = triajePendiente }, tenantId, c.MotivoCancelacion);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return await GetCodigoAsync(codigoId, ct);
    }

    public async Task<CodigoActivacionDto> CerrarAsync(Guid codigoId, string? resultado, string? motivo, Guid usuarioId, bool tienePermiso,
        CancellationToken ct = default)
    {
        if (!tienePermiso) throw new InvalidOperationException("Cerrar un codigo requiere el permiso de codigos del modulo (urgencias.codigos u hospitalizacion.codigos).");
        var r = Txt(resultado);
        var m = Txt(motivo);
        using (var db = dbFactory.Create())
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var tenantId = EpisodiosDb.Tenant(tenant);
            var c = await CodigoActivoAsync(db, codigoId, ct);
            var hitos = LeerHitos(c.HitosJson);
            var sinMarcar = LeerChecklist(c.ChecklistJson)
                .Where(i => i.Obligatorio && !hitos.Any(h => string.Equals(h.Hito, i.Hito, StringComparison.OrdinalIgnoreCase)))
                .Select(i => i.Hito).ToList();
            // D23: con un hito obligatorio sin marcar se cierra con resultado y motivo (p. ej. "sin trombolisis").
            if (sinMarcar.Count > 0 && (r is null || m is null || m.Length < MotivoMin))
                throw new InvalidOperationException(
                    $"El codigo tiene hitos obligatorios sin marcar ({string.Join(", ", sinMarcar)}): indica el resultado y el motivo (minimo {MotivoMin} caracteres) para cerrarlo.");
            c.CerradoEn = clock.GetUtcNow();
            c.Resultado = Cortar(m is null ? r : r is null ? m : $"{r} - {m}");
            await alertas.CerrarPorReferenciaAsync(db, c.Modulo, ReferenciasDe(c), "Codigo cerrado", ct);
            var triajePendiente = await AlertarTriajeCompletoPendienteAsync(db, c, ct);   // 8G, Q-C-6
            audit.Auditar(db, tenant, "urgencias.codigo_cerrar", nameof(CodigoActivacion), c.Id, new { Activo = true },
                new { Activo = false, c.CerradoEn, Resultado = r, HitosObligatoriosSinMarcar = sinMarcar, CerradoPor = usuarioId,
                    TriajeCompletoPendiente = triajePendiente }, tenantId, m);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        return await GetCodigoAsync(codigoId, ct);
    }

    // ---------- lecturas ----------

    public async Task<IReadOnlyList<CodigoActivacionDto>> ListarActivosAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var lista = await db.CodigosActivacion.AsNoTracking()
            .Where(c => c.UnidadLocationId == unidadLocationId && c.CanceladoEn == null && c.CerradoEn == null)
            .OrderByDescending(c => c.ActivadoEn).ToListAsync(ct);
        return await DtosAsync(db, lista, ct);
    }

    public async Task<IReadOnlyList<CodigoActivacionDto>> ListarPorEpisodioAsync(Guid episodioId, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var lista = await db.CodigosActivacion.AsNoTracking().Where(c => c.EpisodioId == episodioId)
            .OrderByDescending(c => c.ActivadoEn).ToListAsync(ct);
        return await DtosAsync(db, lista, ct);
    }

    public async Task<IReadOnlyList<CodigoActivacionDto>> ListarDelDiaAsync(Guid unidadLocationId, CancellationToken ct = default)
    {
        var inicio = InicioDelDia(clock.GetUtcNow());
        using var db = dbFactory.Create();
        var lista = await db.CodigosActivacion.AsNoTracking()
            .Where(c => c.UnidadLocationId == unidadLocationId && (c.ActivadoEn >= inicio || (c.CanceladoEn == null && c.CerradoEn == null)))
            .OrderByDescending(c => c.ActivadoEn).ToListAsync(ct);
        return await DtosAsync(db, lista, ct);
    }

    /// <summary>00:00 de hoy en Colombia (UTC-5 sin horario de verano), en UTC.</summary>
    internal static DateTimeOffset InicioDelDia(DateTimeOffset ahora)
    {
        var local = ahora.ToOffset(HoraColombia);
        return new DateTimeOffset(local.Date, HoraColombia).ToUniversalTime();
    }

    private async Task<CodigoActivacionDto> GetCodigoAsync(Guid codigoId, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var c = await db.CodigosActivacion.AsNoTracking().FirstOrDefaultAsync(x => x.Id == codigoId, ct)
            ?? throw new InvalidOperationException("El codigo no existe.");
        return (await DtosAsync(db, [c], ct))[0];
    }

    private async Task<IReadOnlyList<CodigoActivacionDto>> DtosAsync(IApplicationDbContext db, IReadOnlyList<CodigoActivacion> lista, CancellationToken ct)
    {
        if (lista.Count == 0) return [];
        var codigos = lista.Select(c => c.Tipo).Distinct().ToList();
        var tipos = await db.CodigoActivacionTipos.AsNoTracking().Where(t => codigos.Contains(t.Codigo))
            .Select(t => new { t.Codigo, t.Nombre, t.Color }).ToListAsync(ct);
        var epIds = lista.Where(c => c.EpisodioId != null).Select(c => c.EpisodioId!.Value).Distinct().ToList();
        var numeros = await db.Episodios.AsNoTracking().Where(e => epIds.Contains(e.Id)).Select(e => new { e.Id, e.Numero }).ToDictionaryAsync(e => e.Id, e => e.Numero, ct);
        // R-fix H-R-5: el cierre no tiene columna de usuario; sale de su auditoria (una consulta por lote).
        var cerradosIds = lista.Where(c => c.CerradoEn != null).Select(c => (Guid?)c.Id).ToList();
        var tenantCodigos = lista[0].TenantId;
        var cerradoPor = cerradosIds.Count == 0 ? new Dictionary<Guid, Guid>()
            : (await db.SuperAdminAuditLogs.AsNoTracking()
                .Where(a => a.TenantId == tenantCodigos && a.ActionName == "urgencias.codigo_cerrar" && a.EntityName == nameof(CodigoActivacion) && cerradosIds.Contains(a.EntityId))
                .Select(a => new { EntityId = a.EntityId!.Value, a.ActorUserId, a.CreatedAt }).ToListAsync(ct))
                .GroupBy(a => a.EntityId).ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.CreatedAt).First().ActorUserId);
        var hitosPor = lista.ToDictionary(c => c.Id, c => LeerHitos(c.HitosJson));
        var nombres = await UrgenciasNombres.UsuariosAsync(db, lista.SelectMany(c => new[] { (Guid?)c.ActivadoPorUsuarioId, c.CanceladoPorUsuarioId,
                cerradoPor.TryGetValue(c.Id, out var cp) ? (Guid?)cp : null })
            .Concat(hitosPor.Values.SelectMany(h => h.Select(x => x.Por))), ct);
        var ahora = clock.GetUtcNow();
        return lista.Select(c =>
        {
            var t = tipos.FirstOrDefault(x => x.Codigo == c.Tipo);
            var hitos = hitosPor[c.Id];
            var activo = c.CanceladoEn is null && c.CerradoEn is null;
            var checklist = LeerChecklist(c.ChecklistJson).Select(i =>
            {
                var h = hitos.FirstOrDefault(h => string.Equals(h.Hito, i.Hito, StringComparison.OrdinalIgnoreCase));
                var marcado = h?.En;
                var vencido = activo && marcado is null && i.ObjetivoMin is int min && c.ActivadoEn.AddMinutes(min) < ahora;
                return new CodigoChecklistItemDto(i.Hito, i.ObjetivoMin, i.Obligatorio, marcado, vencido, h?.Por);
            }).ToList();
            return new CodigoActivacionDto(c.Id, c.EpisodioId, c.EpisodioId is Guid ep ? numeros.GetValueOrDefault(ep) : null, c.UnidadLocationId, c.Tipo,
                t?.Nombre ?? c.Tipo, t?.Color, c.Modulo, c.ActivadoEn, c.ActivadoPorUsuarioId, c.MotivoActivacion, c.CanceladoEn, c.MotivoCancelacion,
                c.CerradoEn, c.Resultado, hitos, checklist, c.CanceladoPorUsuarioId, cerradoPor.TryGetValue(c.Id, out var porCierre) ? porCierre : null,
                nombres);
        }).ToList();
    }

    // ---------- helpers ----------

    /// <summary>Ola 5B: los nombres del catalogo ya traen "Codigo ..." (seed); no se repite la palabra en el titulo de la alerta.</summary>
    public static string TituloCodigo(string nombre) =>
        nombre.StartsWith("Codigo", StringComparison.OrdinalIgnoreCase) ? nombre : "Codigo " + nombre;

    private Guid Actor() => tenant.UserId is Guid u && u != Guid.Empty ? u : throw new InvalidOperationException("No hay un usuario autenticado.");

    private static async Task<CodigoActivacionTipo> TipoActivoAsync(IApplicationDbContext db, string? tipo, CancellationToken ct)
    {
        var clave = Txt(tipo) ?? throw new InvalidOperationException("Indica el tipo de codigo.");
        var t = await db.CodigoActivacionTipos.AsNoTracking().FirstOrDefaultAsync(x => x.Codigo == clave, ct)
            ?? throw new InvalidOperationException($"El tipo de codigo \"{clave}\" no existe en el catalogo.");
        if (!t.Activo) throw new InvalidOperationException($"El tipo de codigo {t.Nombre} esta inactivo.");
        return t;
    }

    /// <summary>
    /// 8G (Q-C-6, Q-8G-5 a, V5): al cerrar o cancelar un Desastre, en la misma transaccion, una alerta "triaje completo
    /// pendiente" por cada episodio no terminal de la unidad (y de su observacion) cuyo triaje vigente es abreviado. No
    /// convierte nada. Texto con numero de episodio y color, sin datos del paciente. Devuelve cuantas creo.
    /// </summary>
    private async Task<int> AlertarTriajeCompletoPendienteAsync(IApplicationDbContext db, CodigoActivacion c, CancellationToken ct)
    {
        if (c.Tipo != UrgenciasEpisodioService.CodigoDesastre) return 0;
        var unidadId = c.UnidadLocationId;
        var unidad = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadId, ct);
        if (unidad is null) return 0;
        var ids = new List<Guid> { unidadId };
        ids.AddRange((await UrgenciasTableroService.UnidadesObservacionAsync(db, await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct), ct))
            .Select(u => u.Id));
        var eps = (await db.Episodios.AsNoTracking()
                .Where(e => e.Tipo == EpisodioTipo.Urgencias && e.Activo && e.UnidadActualId != null && ids.Contains(e.UnidadActualId.Value))
                .ToListAsync(ct))
            .Where(e => !EpisodioTransicionValidator.EsTerminal(e.Estado)).ToList();
        if (eps.Count == 0) return 0;
        var epIds = eps.Select(e => e.Id).ToList();
        var vigentes = (await db.Triajes.AsNoTracking().Where(t => epIds.Contains(t.EpisodioId))
                .Select(t => new { t.EpisodioId, t.Secuencia, t.Tipo, t.RespuestasJson, t.NivelFinal }).ToListAsync(ct))
            .GroupBy(t => t.EpisodioId).ToDictionary(g => g.Key, g => g.OrderByDescending(t => t.Secuencia).First());
        var creadas = 0;
        foreach (var e in eps.OrderBy(x => x.Numero, StringComparer.Ordinal))
        {
            if (!vigentes.TryGetValue(e.Id, out var t) || TriajeAbreviado.Leer(t.Tipo, t.RespuestasJson) is not ColorAbreviado color) continue;
            var a = await alertas.CrearSiNoExisteAsync(db, UrgenciasAlertas.Cmd(UrgenciasAlertaTipos.TriajeCompletoPendiente, AlertaSeveridad.Advertencia,
                $"Triaje completo pendiente - {e.Numero} (abreviado {TriajeAbreviado.Etiqueta(color)})", null, e,
                payload: new { color = TriajeAbreviado.Codigo(color), nivel = t.NivelFinal, codigoDesastreId = c.Id }), ct);
            if (a.Creada) creadas++;
        }
        return creadas;
    }

    private static async Task<CodigoActivacion> CodigoActivoAsync(IApplicationDbContext db, Guid codigoId, CancellationToken ct)
    {
        var c = await db.CodigosActivacion.FirstOrDefaultAsync(x => x.Id == codigoId, ct)
            ?? throw new InvalidOperationException("El codigo no existe.");
        if (c.CanceladoEn is not null || c.CerradoEn is not null) throw new InvalidOperationException("El codigo ya esta cerrado o cancelado.");
        return c;
    }

    /// <summary>Unidad (Location de nivel Unidad, activa) y, si se eligio un box, el box. Urgencias exige unidad de urgencias.</summary>
    private static async Task<(Location Unidad, Location? Box)> UnidadYBoxAsync(IApplicationDbContext db, Guid? locationId, AlertaModulo modulo,
        CancellationToken ct)
    {
        if (locationId is not Guid id) throw new InvalidOperationException("Indica la unidad o el box donde se activa el codigo.");
        var loc = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, ct)
            ?? throw new InvalidOperationException("La ubicacion del codigo no existe.");
        var unidad = loc.Nivel == LocationNivel.Unidad ? loc : await EpisodiosDb.UnidadDeAsync(db, loc, ct)
            ?? throw new InvalidOperationException("La ubicacion del codigo no pertenece a una unidad.");
        if (!unidad.Activo || !loc.Activo) throw new InvalidOperationException("La ubicacion del codigo esta inactiva.");
        if (modulo == AlertaModulo.Urgencias && unidad.Servicio != LocationServicio.Urgencias)
            throw new InvalidOperationException("La ubicacion no es de una unidad de urgencias.");
        return (unidad, loc.Nivel == LocationNivel.Unidad ? null : loc);
    }

    /// <summary>
    /// F3 (D24 generalizado). Sin triaje: (sinTriaje = true, criterio = false). Con triaje vigente cuyo protocolo tiene regla
    /// codigosSugeridos para el tipo y la evaluacion no lo sugirio: criterio clinico. Sin regla: nada.
    /// </summary>
    internal static async Task<(bool SinTriaje, bool CriterioClinico)> DisparadorAsync(IApplicationDbContext db, Guid episodioId, string tipo, CancellationToken ct)
    {
        var t = await db.Triajes.AsNoTracking().Where(x => x.EpisodioId == episodioId).OrderByDescending(x => x.Secuencia)
            .Select(x => new { x.ProtocoloVersionId, x.CodigosSugeridosJson }).FirstOrDefaultAsync(ct);
        if (t is null) return (true, false);
        var definicion = await db.ProtocolosTriajeVersion.AsNoTracking().Where(v => v.Id == t.ProtocoloVersionId)
            .Select(v => v.DefinicionJson).FirstOrDefaultAsync(ct);
        if (!TieneRegla(definicion, tipo)) return (false, false);
        var sugeridos = Leer<List<string>>(t.CodigosSugeridosJson) ?? [];
        return (false, !sugeridos.Contains(tipo, StringComparer.OrdinalIgnoreCase));
    }

    internal static bool TieneRegla(string? definicionJson, string tipo)
    {
        if (string.IsNullOrWhiteSpace(definicionJson)) return false;
        try
        {
            using var doc = JsonDocument.Parse(definicionJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("codigosSugeridos", out var cs) || cs.ValueKind != JsonValueKind.Array) return false;
            return cs.EnumerateArray().Any(c => c.ValueKind == JsonValueKind.Object && c.TryGetProperty("codigo", out var k)
                && k.ValueKind == JsonValueKind.String && string.Equals(k.GetString(), tipo, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    /// <summary>F11: foto del checklist del tipo en CodigosChecklistJson de la politica (arreglo JSON tal cual), o null.</summary>
    internal static string? ChecklistDe(string? codigosChecklistJson, string tipo)
    {
        if (string.IsNullOrWhiteSpace(codigosChecklistJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(codigosChecklistJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var p in doc.RootElement.EnumerateObject())
                if (string.Equals(p.Name, tipo, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0)
                    return p.Value.GetRawText();
        }
        catch (JsonException) { }
        return null;
    }

    internal sealed record ChecklistItem(string Hito, int? ObjetivoMin, bool Obligatorio);

    internal static IReadOnlyList<ChecklistItem> LeerChecklist(string? checklistJson)
    {
        if (string.IsNullOrWhiteSpace(checklistJson)) return [];
        var r = new List<ChecklistItem>();
        try
        {
            using var doc = JsonDocument.Parse(checklistJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];
            foreach (var i in doc.RootElement.EnumerateArray())
            {
                if (i.ValueKind != JsonValueKind.Object || !i.TryGetProperty("hito", out var h) || h.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(h.GetString())) continue;
                int? objetivo = i.TryGetProperty("objetivoMin", out var o) && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var n) && n > 0 ? n : null;
                var obligatorio = i.TryGetProperty("obligatorio", out var ob) && ob.ValueKind == JsonValueKind.True;
                r.Add(new ChecklistItem(h.GetString()!.Trim(), objetivo, obligatorio));
            }
        }
        catch (JsonException) { return []; }
        return r;
    }

    internal static List<CodigoHitoDto> LeerHitos(string? hitosJson) => Leer<List<CodigoHitoDto>>(hitosJson) ?? [];

    /// <summary>ReferenciaId estable de la alerta de un hito vencido (idempotencia por codigo e hito, F11).</summary>
    public static Guid ReferenciaHito(Guid codigoId, string hito)
    {
        var bytes = Encoding.UTF8.GetBytes($"{codigoId:N}|{hito.Trim().ToLowerInvariant()}");
        return new Guid(MD5.HashData(bytes));
    }

    private static List<Guid> ReferenciasDe(CodigoActivacion c) =>
        [c.Id, .. LeerChecklist(c.ChecklistJson).Select(i => ReferenciaHito(c.Id, i.Hito))];

    /// <summary>
    /// D29 (F4): si el episodio sigue en prealerta con una reserva y no queda otro codigo activo, libera la reserva (8.1) y lo
    /// deja en la bitacora. Devuelve el box liberado.
    /// </summary>
    private async Task<Guid?> LiberarReservaSiCorrespondeAsync(IApplicationDbContext db, Guid episodioId, Guid codigoId, string motivo, Guid tenantId,
        CancellationToken ct)
    {
        var e = await db.Episodios.AsNoTracking().Where(x => x.Id == episodioId).Select(x => new { x.Estado }).FirstOrDefaultAsync(ct);
        if (e is null || e.Estado != EpisodioEstado.Planned) return null;
        if (await UrgenciasEpisodioService.ReservaAbiertaAsync(db, episodioId, ct) is not Guid box) return null;
        if (await db.CodigosActivacion.AnyAsync(c => c.EpisodioId == episodioId && c.Id != codigoId && c.CanceladoEn == null && c.CerradoEn == null, ct))
            return null;
        await ubicaciones.CancelarReservaAsync(db, new CancelarReservaCmd(episodioId, motivo), ct);
        audit.Auditar(db, tenant, "urgencias.reserva_liberada", nameof(Episodio), episodioId, new { BoxReservado = box }, new { BoxReservado = (Guid?)null },
            tenantId, motivo);
        return box;
    }

    private async Task NotificarAsync(UrgenciasPolicyDto politica, CodigoActivacionNotificacion n, CancellationToken ct)
    {
        if (!politica.NotificarCodigosWhatsApp) return;
        try
        {
            await notifier.NotificarActivacionAsync(n, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // F5: best-effort; nunca aborta la activacion. Sin datos del paciente ni telefonos.
            log.LogWarning("La notificacion del codigo {CodigoId} ({Tipo}) fallo: {Error}", n.CodigoId, n.Tipo, ex.GetType().Name);
        }
    }

    private static T? Leer<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static string? Txt(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private static string? Cortar(string? s) => s is { Length: > 2000 } ? s[..2000] : s;
}
