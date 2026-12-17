using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Conteo fisico de camas por turno (Capa 9 doc 3 seccion 8, doc 4 seccion 5.8, D13, D31). Enfermeria recorre la unidad y
/// confirma cama por cama contra lo que dice el sistema. Una discrepancia se resuelve solo con una accion trazable: la
/// correccion de ubicacion hecha en la ficha del episodio, o una justificacion; nunca se edita la ocupacion a mano.
/// </summary>
public interface IConteoFisicoService
{
    /// <summary>Abre el conteo del turno (o devuelve el abierto). Precarga cada cama con su ocupante segun el sistema.</summary>
    Task<ConteoFisicoDto> IniciarAsync(Guid unidadLocationId, string turno, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<ConteoFisicoDto> RegistrarItemAsync(Guid conteoId, Guid locationId, ConteoFisicoMarca fisico, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Exige todas las camas marcadas; calcula discrepancias y alerta si hay alguna.</summary>
    Task<ConteoFisicoDto> CerrarAsync(Guid conteoId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<ConteoFisicoDto> ResolverDiscrepanciaAsync(ResolverDiscrepanciaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<ConteoFisicoDto?> GetAsync(Guid conteoId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Conteos de la unidad de los ultimos dias, recientes primero, y los turnos de hoy.</summary>
    Task<ConteoFisicoResumenDto> ResumenAsync(Guid unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default);
}

public enum ConteoFisicoMarca { Ocupada = 0, Vacia = 1, OtroPaciente = 2, Desconocido = 3 }

/// <summary>Correccion = la ubicacion ya se corrigio en la ficha del episodio (el sistema ahora coincide); Justificar = nota.</summary>
public enum ConteoFisicoAccion { Correccion = 0, Justificar = 1 }

public sealed record ResolverDiscrepanciaCmd(Guid ConteoId, Guid LocationId, ConteoFisicoAccion Accion, string? Nota);

/// <param name="Paciente">Iniciales del ocupante segun el sistema (nunca el nombre completo).</param>
public sealed record ConteoFisicoItemDto(Guid LocationId, string Codigo, string? Habitacion, Guid? EpisodioId, string? EpisodioNumero, string? Paciente,
    ConteoFisicoMarca? Fisico, string? Nota, bool Discrepancia, string? Resolucion);

public sealed record ConteoFisicoDto(Guid Id, Guid UnidadId, string Turno, DateOnly Fecha, DateTimeOffset IniciadoEn, DateTimeOffset? CerradoEn, string? RealizadoPor,
    int TotalCamas, int Discrepancias, bool Resuelto, IReadOnlyList<ConteoFisicoItemDto> Items)
{
    public bool Cerrado => CerradoEn is not null;
}

/// <param name="TurnoActual">Turno en curso segun la politica; null si la politica no tiene turnos validos.</param>
public sealed record ConteoFisicoResumenDto(string? TurnoActual, DateOnly Hoy, IReadOnlyList<string> Turnos, IReadOnlyList<ConteoFisicoDto> Recientes);

public sealed class ConteoFisicoService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit, TimeProvider clock,
    IAlertaClinicaService alertas, IHospitalizacionPolicyService politicas) : IConteoFisicoService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Esquema de ItemsJson del doc 3 seccion 8.</summary>
    internal sealed class Item
    {
        public Guid LocationId { get; set; }
        public string Codigo { get; set; } = "";
        public Sistema? Sistema { get; set; }
        public string? Fisico { get; set; }
        public Guid? EpisodioFisicoId { get; set; }
        public string? Nota { get; set; }
    }

    internal sealed class Sistema
    {
        public Guid? EpisodioId { get; set; }
        public string? Numero { get; set; }
    }

    internal sealed class Resolucion
    {
        public Guid LocationId { get; set; }
        public string Accion { get; set; } = "";
        public string? Nota { get; set; }
        public Guid? UsuarioId { get; set; }
        public DateTimeOffset En { get; set; }
    }

    public async Task<ConteoFisicoDto> IniciarAsync(Guid unidadLocationId, string turno, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        Exigir(permisos, "Hacer el conteo fisico");
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        await EpisodiosDb.BloquearLocationAsync(db, unidadLocationId, tenantId, ct);
        var unidad = await UnidadAsync(db, unidadLocationId, ct);
        var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct) ?? throw new InvalidOperationException("La unidad no tiene sede.");
        var politica = await politicas.GetAsync(sede, ct);
        var turnos = HospitalizacionHora.Turnos(politica.TurnosJson);
        var nombre = turnos.Select(t => t.Nombre).FirstOrDefault(t => string.Equals(t, turno?.Trim(), StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Elige un turno de la politica de la sede.");
        var ahora = clock.GetUtcNow();
        var fecha = FechaDelTurno(ahora, politica.TurnosJson, nombre);
        var existente = await db.ConteosFisicosCamas.FirstOrDefaultAsync(c => c.UnidadLocationId == unidad.Id && c.Fecha == fecha && c.Turno == nombre, ct);
        if (existente is not null)
        {
            await tx.CommitAsync(ct);
            return await DtoAsync(db, existente, ct);
        }
        var items = await PrecargaAsync(db, unidad, ct);
        var c = new ConteoFisicoCamas
        {
            TenantId = tenantId,
            UnidadLocationId = unidad.Id,
            Turno = nombre,
            Fecha = fecha,
            IniciadoEn = ahora,
            RealizadoPorUsuarioId = tenant.UserId ?? Guid.Empty,
            ItemsJson = JsonSerializer.Serialize(items, Json),
            TotalCamas = items.Count,
        };
        db.ConteosFisicosCamas.Add(c);
        // El conteo del turno ya empezo: el aviso de conteo pendiente sobra.
        await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Hospitalizacion, [ReferenciaPendiente(unidad.Id, fecha, nombre)], "Conteo iniciado", ct);
        audit.Auditar(db, tenant, "hospitalizacion.conteo_fisico_iniciar", nameof(ConteoFisicoCamas), c.Id, null,
            new { c.UnidadLocationId, c.Turno, c.Fecha, c.TotalCamas }, tenantId);
        await EpisodiosDb.GuardarAsync(db, ct, "Otra persona ya inicio el conteo de este turno. Actualiza la pantalla.");
        await tx.CommitAsync(ct);
        return await DtoAsync(db, c, ct);
    }

    public async Task<ConteoFisicoDto> RegistrarItemAsync(Guid conteoId, Guid locationId, ConteoFisicoMarca fisico, string? nota, HospitalizacionPermisos permisos,
        CancellationToken ct = default)
    {
        Exigir(permisos, "Hacer el conteo fisico");
        var texto = SolicitudIngresoService.Opcional(nota, 500, "La nota");
        return await OperarAsync(conteoId, async (db, c, items, _) =>
        {
            if (c.CerradoEn is not null) throw new InvalidOperationException("El conteo ya se cerro.");
            var item = items.FirstOrDefault(i => i.LocationId == locationId) ?? throw new InvalidOperationException("Esa cama no esta en el conteo.");
            // O4 (ola 5): lo que dice el sistema se relee al marcar; un ingreso o traslado legitimo despues de iniciar el conteo
            // no da una discrepancia falsa ni tapa una real.
            var unidad = await UnidadAsync(db, c.UnidadLocationId, ct);
            item.Sistema = (await OcupacionAsync(db, unidad, ct)).TryGetValue(locationId, out var o) && o is { } x
                ? new Sistema { EpisodioId = x.EpisodioId, Numero = x.Numero } : null;
            item.Fisico = Marca(fisico);
            item.Nota = texto;
            c.ItemsJson = JsonSerializer.Serialize(items, Json);
            return null;
        }, ct);
    }

    public async Task<ConteoFisicoDto> CerrarAsync(Guid conteoId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        Exigir(permisos, "Cerrar el conteo fisico");
        return await OperarAsync(conteoId, async (db, c, items, _) =>
        {
            if (c.CerradoEn is not null) throw new InvalidOperationException("El conteo ya se cerro.");
            var faltan = items.Where(i => i.Fisico is null).Select(i => i.Codigo).ToList();
            if (faltan.Count > 0) throw new InvalidOperationException("Falta marcar: " + string.Join(", ", faltan) + ".");
            c.CerradoEn = clock.GetUtcNow();
            c.Discrepancias = items.Count(EsDiscrepancia);
            c.Resuelto = c.Discrepancias == 0;
            if (c.Discrepancias > 0)
            {
                var unidad = await UnidadAsync(db, c.UnidadLocationId, ct);
                var a = await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.DiscrepanciaFisica,
                    AlertaSeveridad.Advertencia, $"Conteo fisico con {c.Discrepancias} discrepancia(s) - {unidad.Nombre}",
                    $"Turno {c.Turno}: " + string.Join(", ", items.Where(EsDiscrepancia).Select(i => i.Codigo)) + ".",
                    null, null, unidad.Id, c.Id, nameof(ConteoFisicoCamas), null, null, null), ct);
                c.AlertaId = a.AlertaId;
            }
            return "hospitalizacion.conteo_fisico_cerrar";
        }, ct);
    }

    public async Task<ConteoFisicoDto> ResolverDiscrepanciaAsync(ResolverDiscrepanciaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        Exigir(permisos, "Resolver una discrepancia del conteo");
        var nota = SolicitudIngresoService.Opcional(cmd.Nota, 1000, "La nota");
        if (cmd.Accion == ConteoFisicoAccion.Justificar && nota is null) throw new InvalidOperationException("Escribe la justificacion.");
        return await OperarAsync(cmd.ConteoId, async (db, c, items, resoluciones) =>
        {
            if (c.CerradoEn is null) throw new InvalidOperationException("Cierra el conteo antes de resolver las discrepancias.");
            var item = items.FirstOrDefault(i => i.LocationId == cmd.LocationId) ?? throw new InvalidOperationException("Esa cama no esta en el conteo.");
            if (!EsDiscrepancia(item)) throw new InvalidOperationException("Esa cama no tiene discrepancia.");
            if (resoluciones.Any(r => r.LocationId == item.LocationId)) throw new InvalidOperationException("Esa discrepancia ya se resolvio.");
            var unidad = await UnidadAsync(db, c.UnidadLocationId, ct);
            if (cmd.Accion == ConteoFisicoAccion.Correccion)
            {
                // Solo si el sistema ya coincide con lo que se vio: la correccion se hizo en la ficha del episodio.
                var ahora = (await OcupacionAsync(db, unidad, ct)).GetValueOrDefault(item.LocationId);
                var fisicoVacia = item.Fisico == Marca(ConteoFisicoMarca.Vacia);
                var coincide = fisicoVacia ? ahora is null : ahora is not null && ahora.Value.EpisodioId != item.Sistema?.EpisodioId;
                if (!coincide)
                    throw new InvalidOperationException("La ocupacion de la cama sigue igual. Corrige la ubicacion desde la ficha del episodio (Mover con correccion) y vuelve a intentar.");
            }
            else if (item.Sistema?.EpisodioId is Guid ep && item.Fisico == Marca(ConteoFisicoMarca.Vacia))
            {
                // D31: la justificacion resuelve el conteo, pero el episodio queda con un pendiente obligatorio hasta registrar su
                // salida fisica o la fuga (egreso, ola 6). La cama no vuelve a Disponible por esto.
                var e = await db.Episodios.AsNoTracking().FirstAsync(x => x.Id == ep, ct);
                if (e.Estado is not (EpisodioEstado.Finished or EpisodioEstado.Cancelled))
                    await alertas.CrearSiNoExisteAsync(db, HospitalizacionAlertas.Cmd(HospitalizacionAlertaTipos.DiscrepanciaFisica, AlertaSeveridad.Critica,
                        $"Registrar salida fisica o fuga - {e.Numero}", $"El conteo del turno {c.Turno} encontro vacia la cama {item.Codigo}.", e, e.Id,
                        nameof(Episodio), null, unidad.Id), ct);
            }
            resoluciones.Add(new Resolucion { LocationId = item.LocationId, Accion = cmd.Accion.ToString(), Nota = nota, UsuarioId = tenant.UserId, En = clock.GetUtcNow() });
            c.ResolucionJson = JsonSerializer.Serialize(resoluciones, Json);
            c.Resuelto = items.Where(EsDiscrepancia).All(i => resoluciones.Any(r => r.LocationId == i.LocationId));
            if (c.Resuelto) await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Hospitalizacion, [c.Id], "Discrepancias resueltas", ct);
            return "hospitalizacion.conteo_fisico_resolver";
        }, ct, auditarConNota: nota);
    }

    public async Task<ConteoFisicoDto?> GetAsync(Guid conteoId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        Exigir(permisos, "Ver el conteo fisico");
        using var db = dbFactory.Create();
        var c = await db.ConteosFisicosCamas.AsNoTracking().FirstOrDefaultAsync(x => x.Id == conteoId, ct);
        return c is null ? null : await DtoAsync(db, c, ct);
    }

    public async Task<ConteoFisicoResumenDto> ResumenAsync(Guid unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        Exigir(permisos, "Ver el conteo fisico");
        using var db = dbFactory.Create();
        var unidad = await UnidadAsync(db, unidadLocationId, ct);
        var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct) ?? throw new InvalidOperationException("La unidad no tiene sede.");
        var politica = await politicas.GetAsync(sede, ct);
        var ahora = clock.GetUtcNow();
        var actual = HospitalizacionHora.TurnoEn(ahora, politica.TurnosJson);
        // O2: la "fecha de hoy" del conteo es la del turno en curso (a las 00:30 sigue la noche de ayer).
        var hoy = actual?.Fecha ?? DateOnly.FromDateTime(HospitalizacionHora.Local(ahora).DateTime);
        var desde = hoy.AddDays(-2);
        var lista = await db.ConteosFisicosCamas.AsNoTracking().Where(c => c.UnidadLocationId == unidad.Id && c.Fecha >= desde)
            .OrderByDescending(c => c.IniciadoEn).ToListAsync(ct);
        var dtos = new List<ConteoFisicoDto>();
        foreach (var c in lista) dtos.Add(await DtoAsync(db, c, ct));
        return new ConteoFisicoResumenDto(actual?.Turno, hoy,
            HospitalizacionHora.Turnos(politica.TurnosJson).Select(t => t.Nombre).ToList(), dtos);
    }

    /// <summary>
    /// Worker paso 12: por cada turno ya iniciado hoy sin conteo, pasado MinutosConteoFisicoTrasTurno, alerta Info. La clave
    /// estable (unidad, fecha, turno) evita repetirla; se cierra al iniciar el conteo.
    /// </summary>
    internal static async Task<int> PendientesAsync(IApplicationDbContext db, IAlertaClinicaService alertas, Location unidad, HospitalizacionPolicyDto politica,
        DateTimeOffset ahora, CancellationToken ct)
    {
        if (!politica.ConteoFisicoPorTurno) return 0;
        var hoy = DateOnly.FromDateTime(HospitalizacionHora.Local(ahora).DateTime);
        var turnos = HospitalizacionHora.Turnos(politica.TurnosJson);
        // Los turnos que empezaron hoy y, O2, el turno en curso aunque haya empezado ayer (la noche que cruza la medianoche).
        var candidatos = turnos.Select(t => (Fecha: hoy, t.Nombre, t.Inicio)).ToList();
        if (HospitalizacionHora.TurnoEn(ahora, politica.TurnosJson) is { } actual && actual.Fecha != hoy)
            candidatos.Add((actual.Fecha, actual.Turno, turnos.First(t => t.Nombre == actual.Turno).Inicio));
        var desde = hoy.AddDays(-1);
        var hechos = (await db.ConteosFisicosCamas.AsNoTracking().Where(c => c.UnidadLocationId == unidad.Id && c.Fecha >= desde)
            .Select(c => new { c.Fecha, c.Turno }).ToListAsync(ct)).Select(c => (c.Fecha, c.Turno)).ToHashSet();
        var n = 0;
        foreach (var (fecha, nombre, inicio) in candidatos)
        {
            if (hechos.Contains((fecha, nombre)) || HospitalizacionHora.InicioTurno(fecha, inicio).AddMinutes(politica.MinutosConteoFisicoTrasTurno) > ahora) continue;
            var a = await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.ConteoFisicoPendiente,
                AlertaSeveridad.Info, $"Conteo fisico pendiente - {unidad.Nombre}", $"Turno {nombre} del {fecha:dd/MM} sin conteo de camas.", null, null, unidad.Id,
                ReferenciaPendiente(unidad.Id, fecha, nombre), nameof(ConteoFisicoCamas), null, null, null), ct);
            if (a.Creada) n++;
        }
        return n;
    }

    /// <summary>
    /// O2 (ola 5): fecha del conteo. Si el turno elegido es el que esta en curso, la de su inicio (la noche que empezo ayer
    /// sigue siendo de ayer a las 00:30); si no, la fecha local de hoy.
    /// </summary>
    internal static DateOnly FechaDelTurno(DateTimeOffset ahora, string? turnosJson, string turno) =>
        HospitalizacionHora.TurnoEn(ahora, turnosJson) is { } actual && string.Equals(actual.Turno, turno, StringComparison.OrdinalIgnoreCase)
            ? actual.Fecha
            : DateOnly.FromDateTime(HospitalizacionHora.Local(ahora).DateTime);

    /// <summary>Id estable del aviso de conteo pendiente de una unidad, fecha y turno.</summary>
    internal static Guid ReferenciaPendiente(Guid unidadId, DateOnly fecha, string turno) =>
        new(MD5.HashData(Encoding.UTF8.GetBytes($"conteo|{unidadId:N}|{fecha:yyyy-MM-dd}|{turno.ToUpperInvariant()}")));

    // ---------- internos ----------

    private async Task<ConteoFisicoDto> OperarAsync(Guid conteoId, Func<IApplicationDbContext, ConteoFisicoCamas, List<Item>, List<Resolucion>, Task<string?>> operacion,
        CancellationToken ct, string? auditarConNota = null)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var unidadId = await db.ConteosFisicosCamas.AsNoTracking().Where(c => c.Id == conteoId).Select(c => (Guid?)c.UnidadLocationId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("El conteo no existe.");
        await EpisodiosDb.BloquearLocationAsync(db, unidadId, tenantId, ct);
        var c = await db.ConteosFisicosCamas.FirstAsync(x => x.Id == conteoId, ct);
        var items = Items(c.ItemsJson);
        var resoluciones = Resoluciones(c.ResolucionJson);
        var accion = await operacion(db, c, items, resoluciones);
        if (accion is not null)
            audit.Auditar(db, tenant, accion, nameof(ConteoFisicoCamas), c.Id, null,
                new { c.UnidadLocationId, c.Turno, c.Fecha, c.Discrepancias, c.Resuelto }, tenantId, auditarConNota);
        await EpisodiosDb.GuardarAsync(db, ct);
        await tx.CommitAsync(ct);
        return await DtoAsync(db, c, ct);
    }

    private static async Task<List<Item>> PrecargaAsync(IApplicationDbContext db, Location unidad, CancellationToken ct)
    {
        var ocupacion = await OcupacionAsync(db, unidad, ct);
        var camas = await CamasAsync(db, unidad, ct);
        return camas.Select(c => new Item
        {
            LocationId = c.Cama.Id,
            Codigo = c.Cama.Codigo ?? c.Cama.Nombre,
            Sistema = ocupacion.TryGetValue(c.Cama.Id, out var o) && o is { } x ? new Sistema { EpisodioId = x.EpisodioId, Numero = x.Numero } : null,
        }).ToList();
    }

    /// <summary>Camas activas de la unidad (por habitacion) y boxes directos, en orden.</summary>
    private static async Task<List<(Location Cama, string? Habitacion)>> CamasAsync(IApplicationDbContext db, Location unidad, CancellationToken ct)
    {
        var hijos = await db.Locations.AsNoTracking().Where(l => l.Activo && l.ParentId == unidad.Id).OrderBy(l => l.Orden).ThenBy(l => l.Nombre).ToListAsync(ct);
        var habIds = hijos.Where(h => !LocationTransicionValidator.EsOcupable(h.Nivel)).Select(h => h.Id).ToList();
        var nietos = await db.Locations.AsNoTracking().Where(l => l.Activo && l.ParentId != null && habIds.Contains(l.ParentId.Value))
            .OrderBy(l => l.Orden).ThenBy(l => l.Nombre).ToListAsync(ct);
        var r = new List<(Location, string?)>();
        foreach (var h in hijos)
        {
            if (LocationTransicionValidator.EsOcupable(h.Nivel)) r.Add((h, null));
            else r.AddRange(nietos.Where(n => n.ParentId == h.Id && LocationTransicionValidator.EsOcupable(n.Nivel)).Select(n => (n, (string?)h.Nombre)));
        }
        return r;
    }

    /// <summary>Paciente en cada cama segun el sistema (ubicacion abierta que no es reserva).</summary>
    private static async Task<Dictionary<Guid, (Guid EpisodioId, string Numero, string Paciente)?>> OcupacionAsync(IApplicationDbContext db, Location unidad, CancellationToken ct)
    {
        var camas = (await CamasAsync(db, unidad, ct)).Select(c => c.Cama.Id).ToList();
        var filas = await (from u in db.EpisodioUbicaciones.AsNoTracking()
                           join e in db.Episodios.AsNoTracking() on u.EpisodioId equals e.Id
                           join p in db.Pacientes.AsNoTracking() on e.PacienteId equals p.Id
                           where camas.Contains(u.LocationId) && u.Hasta == null && !u.EsReserva
                           select new { u.LocationId, u.EpisodioId, e.Numero, p.NombreCompleto }).ToListAsync(ct);
        var r = camas.ToDictionary(c => c, _ => ((Guid, string, string)?)null);
        foreach (var f in filas) r[f.LocationId] = (f.EpisodioId, f.Numero, SolicitudesLectura.Iniciales(f.NombreCompleto));
        return r;
    }

    private static async Task<Location> UnidadAsync(IApplicationDbContext db, Guid unidadLocationId, CancellationToken ct) =>
        await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == unidadLocationId && l.Activo && l.Nivel == LocationNivel.Unidad
            && l.Servicio == LocationServicio.Hospitalizacion, ct)
        ?? throw new InvalidOperationException("La unidad de hospitalizacion no existe.");

    /// <summary>Ocupada con el paciente del sistema no es discrepancia, ni vacia una cama vacia. Lo demas si.</summary>
    internal static bool EsDiscrepancia(Item i) => i.Fisico switch
    {
        null => false,
        "ocupada" => i.Sistema is null,
        "vacia" => i.Sistema is not null,
        _ => true,
    };

    private static string Marca(ConteoFisicoMarca m) => m switch
    {
        ConteoFisicoMarca.Ocupada => "ocupada",
        ConteoFisicoMarca.Vacia => "vacia",
        ConteoFisicoMarca.OtroPaciente => "otro_paciente",
        _ => "desconocido",
    };

    private static ConteoFisicoMarca? DeMarca(string? s) => s switch
    {
        "ocupada" => ConteoFisicoMarca.Ocupada,
        "vacia" => ConteoFisicoMarca.Vacia,
        "otro_paciente" => ConteoFisicoMarca.OtroPaciente,
        "desconocido" => ConteoFisicoMarca.Desconocido,
        _ => null,
    };

    private static List<Item> Items(string? json) => string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<Item>>(json, Json) ?? [];
    private static List<Resolucion> Resoluciones(string? json) => string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<Resolucion>>(json, Json) ?? [];

    private async Task<ConteoFisicoDto> DtoAsync(IApplicationDbContext db, ConteoFisicoCamas c, CancellationToken ct)
    {
        var items = Items(c.ItemsJson);
        var resoluciones = Resoluciones(c.ResolucionJson);
        var unidad = await db.Locations.AsNoTracking().FirstAsync(l => l.Id == c.UnidadLocationId, ct);
        var camas = (await CamasAsync(db, unidad, ct)).ToDictionary(x => x.Cama.Id, x => x.Habitacion);
        var epIds = items.Select(i => i.Sistema?.EpisodioId).OfType<Guid>().ToList();
        var iniciales = await (from e in db.Episodios.AsNoTracking()
                               join p in db.Pacientes.AsNoTracking() on e.PacienteId equals p.Id
                               where epIds.Contains(e.Id)
                               select new { e.Id, p.NombreCompleto }).ToDictionaryAsync(x => x.Id, x => SolicitudesLectura.Iniciales(x.NombreCompleto), ct);
        var nombres = await UrgenciasNombres.UsuariosAsync(db, [c.RealizadoPorUsuarioId], ct);
        return new ConteoFisicoDto(c.Id, c.UnidadLocationId, c.Turno, c.Fecha, c.IniciadoEn, c.CerradoEn, nombres.GetValueOrDefault(c.RealizadoPorUsuarioId),
            c.TotalCamas, c.Discrepancias, c.Resuelto,
            items.Select(i => new ConteoFisicoItemDto(i.LocationId, i.Codigo, camas.GetValueOrDefault(i.LocationId), i.Sistema?.EpisodioId, i.Sistema?.Numero,
                i.Sistema?.EpisodioId is Guid ep ? iniciales.GetValueOrDefault(ep) : null, DeMarca(i.Fisico), i.Nota, c.CerradoEn is not null && EsDiscrepancia(i),
                resoluciones.FirstOrDefault(r => r.LocationId == i.LocationId) is { } r
                    ? (r.Accion == nameof(ConteoFisicoAccion.Correccion) ? "Corregida en la ficha del episodio" : "Justificada: " + r.Nota) : null)).ToList());
    }

    private static void Exigir(HospitalizacionPermisos permisos, string accion)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.ConteoFisico, accion, HospitalizacionPermisos.PermConteoFisico);
    }
}
