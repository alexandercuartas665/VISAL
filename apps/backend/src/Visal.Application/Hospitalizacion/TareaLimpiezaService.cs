using System.Text.Json;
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
/// Cola de limpieza (Capa 9 doc 3 seccion 5, doc 4 seccion 5.5, D10). Toda cama o box en Limpieza de una unidad de
/// hospitalizacion, urgencias u observacion de la sede esta en la cola, tenga o no tarea: la tarea nace al tomarla, al
/// liberarla esta capa o en el worker (decision del usuario 2026-12-17: camas y boxes en una sola cola). Nunca devuelve
/// paciente, numero de episodio ni diagnostico. Las acciones van por la cama: la tarea abierta es una por cama.
/// </summary>
public interface ITareaLimpiezaService
{
    Task<LimpiezaColaDto> ListarColaAsync(Guid sucursalId, Guid? unidadLocationId, bool incluirTerminadasHoy, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<IReadOnlyList<LimpiezaUnidadDto>> ListarUnidadesAsync(Guid sucursalId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>La asigna a quien la toma; crea la tarea si la cama no tenia.</summary>
    Task<TareaLimpiezaDto> TomarAsync(Guid locationId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    Task<TareaLimpiezaDto> IniciarAsync(Guid locationId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Sin verificacion de enfermeria en la politica de la sede, la cama queda Disponible en la misma transaccion.</summary>
    Task<TareaLimpiezaDto> TerminarAsync(TerminarLimpiezaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>Enfermeria verifica una limpieza terminada y la cama queda Disponible.</summary>
    Task<TareaLimpiezaDto> VerificarAsync(Guid tareaId, HospitalizacionPermisos permisos, CancellationToken ct = default);
    /// <summary>La cama pasa a mantenimiento o se bloquea; la limpieza queda pendiente para cuando se libere.</summary>
    Task<TareaLimpiezaDto?> CancelarAsync(CancelarLimpiezaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default);
}

/// <param name="Marcadas">Claves de la lista de la sede que el operario marco.</param>
/// <param name="HoraReal">Hora en que de verdad termino, si se registra tarde (D39); exige MotivoTardio.</param>
public sealed record TerminarLimpiezaCmd(Guid LocationId, IReadOnlyCollection<string> Marcadas, string? Observacion, DateTimeOffset? HoraReal = null, string? MotivoTardio = null);

public sealed record CancelarLimpiezaCmd(Guid LocationId, LocationEstado PasarA, string Motivo);

/// <param name="Id">null = la cama esta en limpieza y todavia nadie la ha tomado (la tarea nace al tomarla).</param>
public sealed record TareaLimpiezaDto(Guid? Id, Guid LocationId, string Cama, string? Habitacion, Guid UnidadId, string Unidad, TareaLimpiezaTipo Tipo,
    TareaLimpiezaEstado Estado, DateTimeOffset SolicitadaEn, Guid? OperarioId, string? Operario, DateTimeOffset? IniciadaEn, DateTimeOffset? TerminadaEn,
    string? TerminadaPor, bool EsperaVerificacion, IReadOnlyList<ChecklistItem> Lista, string? Observacion);

/// <param name="P75HoyMin">Percentil 75 de las limpiezas terminadas hoy (minutos desde que la cama entro a limpieza).</param>
public sealed record LimpiezaColaDto(IReadOnlyList<TareaLimpiezaDto> Filas, int? P75HoyMin, int ObjetivoMin, int AlertaMin, bool RequiereVerificacion,
    int Pendientes, int Vencidas, int EnCurso, int TerminadasHoy, DateTimeOffset GeneradoEn);

public sealed record LimpiezaUnidadDto(Guid Id, string Nombre, LocationServicio Servicio);

public sealed class TareaLimpiezaService(IApplicationDbContextFactory dbFactory, ITenantContext tenant, IAuditWriter audit, TimeProvider clock,
    ILocationService locations, IAlertaClinicaService alertas, IHospitalizacionPolicyService politicas) : ITareaLimpiezaService
{
    public const string OrigenTerminada = "hospitalizacion.limpieza_terminada";
    public const string OrigenVerificada = "hospitalizacion.limpieza_verificada";
    public const string MsgNoEnLimpieza = "La cama ya no esta en limpieza. Actualiza la pantalla.";
    private const string MsgOtraPersona = "Otra persona cambio esta limpieza al mismo tiempo. Actualiza la pantalla.";

    /// <summary>Servicios cuyas camas y boxes entran a la cola.</summary>
    internal static readonly LocationServicio[] Servicios = [LocationServicio.Hospitalizacion, LocationServicio.Urgencias, LocationServicio.Observacion];

    // ---------- lectura ----------

    public async Task<IReadOnlyList<LimpiezaUnidadDto>> ListarUnidadesAsync(Guid sucursalId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirLectura(permisos);
        using var db = dbFactory.Create();
        return (await UnidadesAsync(db, sucursalId, ct)).Select(u => new LimpiezaUnidadDto(u.Id, u.Nombre, u.Servicio!.Value)).ToList();
    }

    public async Task<LimpiezaColaDto> ListarColaAsync(Guid sucursalId, Guid? unidadLocationId, bool incluirTerminadasHoy, HospitalizacionPermisos permisos,
        CancellationToken ct = default)
    {
        ExigirLectura(permisos);
        using var db = dbFactory.Create();
        var ahora = clock.GetUtcNow();
        var politica = await politicas.GetAsync(sucursalId, ct);
        var unidades = (await UnidadesAsync(db, sucursalId, ct)).Where(u => unidadLocationId is null || u.Id == unidadLocationId).ToList();
        var recursos = await RecursosAsync(db, unidades, ct);
        var ids = recursos.Keys.ToList();
        var inicioDia = HospitalizacionCamas.InicioDelDia(ahora);
        var semana = ahora.AddDays(-7);
        var tareas = await db.TareasLimpieza.AsNoTracking().Where(t => ids.Contains(t.LocationId)
            && (t.Estado == TareaLimpiezaEstado.Pendiente || t.Estado == TareaLimpiezaEstado.EnCurso
                || (t.Estado == TareaLimpiezaEstado.Terminada && t.TerminadaEn >= semana)
                || (t.Estado == TareaLimpiezaEstado.Verificada && t.TerminadaEn >= inicioDia))).ToListAsync(ct);
        var listas = ChecklistItems.LeerLimpieza(politica.LimpiezaChecklistJson) ?? [];
        var nombres = await UrgenciasNombres.UsuariosAsync(db, tareas.SelectMany(t => new[] { t.AsignadaAUsuarioId, t.TerminadaPorUsuarioId }), ct);

        var filas = new List<TareaLimpiezaDto>();
        // Por cada cama en limpieza: su tarea abierta, la terminada que espera verificacion, o la que falta crear. Una tarea
        // abierta de una cama que ya salio de limpieza no se ofrece (la cancela el worker).
        var abiertas = tareas.Where(t => TareaLimpiezaReglas.EstaAbierta(t.Estado)).GroupBy(t => t.LocationId).ToDictionary(g => g.Key, g => g.First());
        foreach (var r in recursos.Values.Where(r => r.Recurso.Estado == LocationEstado.Limpieza))
        {
            if ((abiertas.TryGetValue(r.Recurso.Id, out var t) && !DeOtroCiclo(t, r.Recurso)) || (t = EsperandoVerificacion(tareas, r.Recurso)) is not null)
                filas.Add(Dto(t, r, listas, nombres, politica));
            else
            {
                var tipo = await TipoAsync(db, r.Recurso, ahora, ct);
                filas.Add(new TareaLimpiezaDto(null, r.Recurso.Id, r.Codigo, r.Habitacion, r.Unidad.Id, r.Unidad.Nombre, tipo, TareaLimpiezaEstado.Pendiente,
                    r.Recurso.EstadoDesde ?? ahora, null, null, null, null, null, false, TareaLimpiezaReglas.ListaPara(listas, tipo), null));
            }
        }
        if (incluirTerminadasHoy)
            foreach (var t in tareas.Where(t => t.TerminadaEn >= inicioDia && t.Estado is TareaLimpiezaEstado.Terminada or TareaLimpiezaEstado.Verificada))
                if (recursos.TryGetValue(t.LocationId, out var r)) filas.Add(Dto(t, r, listas, nombres, politica));
        filas = filas.DistinctBy(f => (f.Id, f.LocationId)).OrderBy(f => f.Estado switch
        {
            TareaLimpiezaEstado.EnCurso => 0,
            TareaLimpiezaEstado.Pendiente => 1,
            TareaLimpiezaEstado.Terminada => 2,
            _ => 3,
        }).ThenBy(f => f.SolicitadaEn).ToList();

        // KPI del dia: tiempo desde que la cama entro a limpieza hasta que termino (hora real).
        var hoy = await db.TareasLimpieza.AsNoTracking().Where(t => ids.Contains(t.LocationId) && t.TerminadaEn >= inicioDia
                && (t.Estado == TareaLimpiezaEstado.Terminada || t.Estado == TareaLimpiezaEstado.Verificada))
            .Select(t => new { t.SolicitadaEn, t.TerminadaEn }).ToListAsync(ct);
        var abiertasFilas = filas.Where(f => TareaLimpiezaReglas.EstaAbierta(f.Estado)).ToList();
        return new LimpiezaColaDto(filas, TareaLimpiezaReglas.P75(hoy.Select(h => (h.TerminadaEn!.Value - h.SolicitadaEn).TotalMinutes)),
            politica.MinutosLimpiezaVencida, politica.LimpiezaAlertaMin, politica.LimpiezaRequiereVerificacionEnfermeria,
            abiertasFilas.Count(f => f.Estado == TareaLimpiezaEstado.Pendiente),
            abiertasFilas.Count(f => (ahora - f.SolicitadaEn).TotalMinutes > politica.MinutosLimpiezaVencida),
            abiertasFilas.Count(f => f.Estado == TareaLimpiezaEstado.EnCurso), hoy.Count, ahora);
    }

    // ---------- operacion ----------

    public async Task<TareaLimpiezaDto> TomarAsync(Guid locationId, HospitalizacionPermisos permisos, CancellationToken ct = default) =>
        await OperarAsync(locationId, permisos, "hospitalizacion.limpieza_tomar", async (db, t, r) =>
        {
            Asignar(t, r, tomar: true);
            await Task.CompletedTask;
        }, ct);

    public async Task<TareaLimpiezaDto> IniciarAsync(Guid locationId, HospitalizacionPermisos permisos, CancellationToken ct = default) =>
        await OperarAsync(locationId, permisos, "hospitalizacion.limpieza_iniciar", async (db, t, r) =>
        {
            Asignar(t, r, tomar: false);
            Pasar(t, TareaLimpiezaEstado.EnCurso);
            t.IniciadaEn = clock.GetUtcNow();
            await Task.CompletedTask;
        }, ct);

    public async Task<TareaLimpiezaDto> TerminarAsync(TerminarLimpiezaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        var observacion = SolicitudIngresoService.Opcional(cmd.Observacion, 2000, "La observacion");
        var motivoTardio = SolicitudIngresoService.Opcional(cmd.MotivoTardio, 500, "El motivo");
        return await OperarAsync(cmd.LocationId, permisos, "hospitalizacion.limpieza_terminar", async (db, t, r) =>
        {
            Asignar(t, r, tomar: false);
            var politica = await politicas.GetAsync(r.SedeId, ct);
            var lista = TareaLimpiezaReglas.ListaPara(ChecklistItems.LeerLimpieza(politica.LimpiezaChecklistJson) ?? [], t.Tipo);
            var marcadas = (cmd.Marcadas ?? []).Where(m => lista.Any(i => i.Clave == m)).ToHashSet(StringComparer.Ordinal);
            var faltan = TareaLimpiezaReglas.Faltantes(lista, marcadas);
            if (faltan.Count > 0) throw new InvalidOperationException("Falta marcar: " + string.Join(", ", faltan) + ".");
            var ahora = clock.GetUtcNow();
            var fin = cmd.HoraReal?.ToUniversalTime();
            if (fin is not null && (fin > ahora || fin < t.SolicitadaEn))
                throw new InvalidOperationException("La hora en que termino debe estar entre la entrada a limpieza y ahora.");
            if (fin is not null && motivoTardio is null) throw new InvalidOperationException("Escribe por que se registra tarde.");
            Pasar(t, TareaLimpiezaEstado.Terminada);
            t.TerminadaEn = fin ?? ahora;
            t.TerminadaRegistradaEn = fin is null ? null : ahora;
            t.RegistroTardioMotivo = fin is null ? null : motivoTardio;
            t.TerminadaPorUsuarioId = tenant.UserId;
            t.Observacion = observacion;
            t.ChecklistJson = JsonSerializer.Serialize(lista.Where(i => marcadas.Contains(i.Clave)).Select(i => new { clave = i.Clave, hecho = true }));
            if (!r.ExigeVerificacion(politica))
                await locations.CambiarEstadoAsync(db, new CambiarEstadoLocationCmd(r.Recurso.Id, LocationEstado.Disponible, fin is null ? null : motivoTardio, fin),
                    new LocationOperacionContexto(false, false, OrigenTerminada), ct);
            await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Hospitalizacion, [t.Id], "Limpieza terminada", ct);
        }, ct);
    }

    public async Task<TareaLimpiezaDto> VerificarAsync(Guid tareaId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.VerificarLimpieza, "Verificar una limpieza", HospitalizacionPermisos.PermIngresar);
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        var locationId = await db.TareasLimpieza.AsNoTracking().Where(t => t.Id == tareaId).Select(t => (Guid?)t.LocationId).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("La limpieza no existe.");
        await EpisodiosDb.BloquearLocationAsync(db, locationId, tenantId, ct);
        var t = await db.TareasLimpieza.FirstAsync(x => x.Id == tareaId, ct);
        var r = await RecursoAsync(db, locationId, ct);
        Pasar(t, TareaLimpiezaEstado.Verificada);
        if (t.TerminadaPorUsuarioId is Guid quien && quien == tenant.UserId)
            throw new InvalidOperationException("La verifica una persona distinta a quien hizo la limpieza.");
        t.VerificadaEn = clock.GetUtcNow();
        t.VerificadaPorUsuarioId = tenant.UserId;
        if (r.Recurso.Estado == LocationEstado.Limpieza)
            await locations.CambiarEstadoAsync(db, new CambiarEstadoLocationCmd(locationId, LocationEstado.Disponible, null),
                new LocationOperacionContexto(false, false, OrigenVerificada), ct);
        audit.Auditar(db, tenant, "hospitalizacion.limpieza_verificar", nameof(TareaLimpieza), t.Id, new { Estado = nameof(TareaLimpiezaEstado.Terminada) },
            new { Estado = t.Estado.ToString(), t.LocationId }, tenantId);
        await EpisodiosDb.GuardarAsync(db, ct, MsgOtraPersona);
        await tx.CommitAsync(ct);
        return await DtoAsync(db, t, r, ct);
    }

    public async Task<TareaLimpiezaDto?> CancelarAsync(CancelarLimpiezaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.BloquearUbicaciones, "Mandar a mantenimiento o bloquear una cama en limpieza", "ubicaciones.bloquear");
        if (cmd.PasarA is not (LocationEstado.Mantenimiento or LocationEstado.Bloqueada))
            throw new InvalidOperationException("La limpieza solo se suspende para mandar la cama a mantenimiento o bloquearla.");
        var motivo = SolicitudIngresoService.Obligatorio(cmd.Motivo, 500, "Escribe el motivo.", "El motivo");
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        await EpisodiosDb.BloquearLocationAsync(db, cmd.LocationId, tenantId, ct);
        var r = await RecursoAsync(db, cmd.LocationId, ct);
        if (r.Recurso.Estado != LocationEstado.Limpieza) throw new InvalidOperationException(MsgNoEnLimpieza);
        var t = await AbiertaAsync(db, cmd.LocationId, ct);
        if (t is not null)
        {
            Pasar(t, TareaLimpiezaEstado.Cancelada);
            t.CanceladaMotivo = motivo;
            await alertas.CerrarPorReferenciaAsync(db, AlertaModulo.Hospitalizacion, [t.Id], "Limpieza suspendida", ct);
            audit.Auditar(db, tenant, "hospitalizacion.limpieza_cancelar", nameof(TareaLimpieza), t.Id, null,
                new { Estado = t.Estado.ToString(), t.LocationId, PasarA = cmd.PasarA.ToString() }, tenantId, motivo);
        }
        // La 8.1 deja la limpieza debida en el bloqueo: al levantarlo la cama vuelve a limpieza y a la cola.
        await locations.CambiarEstadoAsync(db, new CambiarEstadoLocationCmd(cmd.LocationId, cmd.PasarA, motivo), new LocationOperacionContexto(true, false), ct);
        await EpisodiosDb.GuardarAsync(db, ct, MsgOtraPersona);
        await tx.CommitAsync(ct);
        return t is null ? null : await DtoAsync(db, t, r, ct);
    }

    // ---------- red de seguridad (worker pasos 4 y 5) ----------

    /// <summary>
    /// Paso 5: crea la tarea de cada cama o box en limpieza que no la tenga y cancela las abiertas de recursos que salieron de
    /// limpieza por otra via (urgencias libero el box, se salto la limpieza). Dentro de la transaccion del llamador.
    /// </summary>
    internal static async Task<int> SincronizarAsync(IApplicationDbContext db, ITenantContext tenant, Guid sedeId, DateTimeOffset ahora, CancellationToken ct)
    {
        var tenantId = EpisodiosDb.Tenant(tenant);
        var recursos = await RecursosAsync(db, await UnidadesAsync(db, sedeId, ct), ct);
        var ids = recursos.Keys.ToList();
        var abiertas = await db.TareasLimpieza.Where(t => ids.Contains(t.LocationId)
            && (t.Estado == TareaLimpiezaEstado.Pendiente || t.Estado == TareaLimpiezaEstado.EnCurso)).ToListAsync(ct);
        var n = 0;
        foreach (var t in abiertas.Where(t => recursos[t.LocationId].Recurso.Estado != LocationEstado.Limpieza || DeOtroCiclo(t, recursos[t.LocationId].Recurso)))
            CancelarHuerfana(t);
        var conTarea = abiertas.Where(t => t.Estado != TareaLimpiezaEstado.Cancelada).Select(t => t.LocationId).ToHashSet();
        var terminadas = await db.TareasLimpieza.AsNoTracking().Where(t => ids.Contains(t.LocationId) && t.Estado == TareaLimpiezaEstado.Terminada).ToListAsync(ct);
        conTarea.UnionWith(recursos.Values.Where(r => EsperandoVerificacion(terminadas, r.Recurso) is not null).Select(r => r.Recurso.Id));
        foreach (var r in recursos.Values.Where(r => r.Recurso.Estado == LocationEstado.Limpieza && !conTarea.Contains(r.Recurso.Id)))
        {
            db.TareasLimpieza.Add(await NuevaAsync(db, tenantId, r, ahora, ct));
            n++;
        }
        return n;
    }

    /// <summary>Paso 4: tareas abiertas mas viejas que LimpiezaAlertaMin. Sin datos del paciente.</summary>
    internal static async Task<int> DemoradasAsync(IApplicationDbContext db, IAlertaClinicaService alertas, Guid sedeId, int alertaMin, DateTimeOffset ahora, CancellationToken ct)
    {
        var recursos = await RecursosAsync(db, await UnidadesAsync(db, sedeId, ct), ct);
        var ids = recursos.Keys.ToList();
        var limite = ahora.AddMinutes(-alertaMin);
        var demoradas = await db.TareasLimpieza.Where(t => ids.Contains(t.LocationId) && t.SolicitadaEn < limite
            && (t.Estado == TareaLimpiezaEstado.Pendiente || t.Estado == TareaLimpiezaEstado.EnCurso)).ToListAsync(ct);
        var n = 0;
        foreach (var t in demoradas.Where(t => recursos[t.LocationId].Recurso.Estado == LocationEstado.Limpieza))
        {
            var r = recursos[t.LocationId];
            var a = await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.LimpiezaDemorada,
                AlertaSeveridad.Advertencia, $"Limpieza demorada - {r.Codigo}", $"{r.Unidad.Nombre}: en limpieza hace mas de {alertaMin} minutos.",
                null, null, r.Unidad.Id, t.Id, nameof(TareaLimpieza), null, null, null), ct);
            t.AlertaDemoraId = a.AlertaId;
            if (a.Creada) n++;
        }
        return n;
    }

    // ---------- internos ----------

    internal sealed record RecursoLimpieza(Location Recurso, string Codigo, string? Habitacion, Location Unidad, Guid SedeId)
    {
        /// <summary>La verificacion de enfermeria es de las camas de hospitalizacion; un box de Urgencias u Observacion queda
        /// disponible al terminar, como cuando Urgencias lo libera.</summary>
        public bool ExigeVerificacion(HospitalizacionPolicyDto politica) =>
            politica.LimpiezaRequiereVerificacionEnfermeria && Unidad.Servicio == LocationServicio.Hospitalizacion;
    }

    private async Task<TareaLimpiezaDto> OperarAsync(Guid locationId, HospitalizacionPermisos permisos, string accion,
        Func<IApplicationDbContext, TareaLimpieza, RecursoLimpieza, Task> operacion, CancellationToken ct)
    {
        Exigir(permisos);
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var tenantId = EpisodiosDb.Tenant(tenant);
        await EpisodiosDb.BloquearLocationAsync(db, locationId, tenantId, ct);
        var r = await RecursoAsync(db, locationId, ct);
        if (r.Recurso.Estado != LocationEstado.Limpieza) throw new InvalidOperationException(MsgNoEnLimpieza);
        var t = await AbiertaAsync(db, locationId, ct);
        if (t is not null && DeOtroCiclo(t, r.Recurso))
        {
            // O3 (ola 5): la abierta es de un paso anterior por limpieza (el box se libero por otra via y volvio); se cancela
            // y se guarda antes de crear la nueva para no chocar con el indice unico de tarea abierta.
            CancelarHuerfana(t);
            await db.SaveChangesAsync(ct);
            t = null;
        }
        if (t is null)
        {
            if (EsperandoVerificacion(await TerminadasAsync(db, locationId, ct), r.Recurso) is not null)
                throw new InvalidOperationException("Esta limpieza ya se termino; falta que enfermeria la verifique.");
            t = await NuevaAsync(db, tenantId, r, clock.GetUtcNow(), ct);
            db.TareasLimpieza.Add(t);
        }
        var antes = new { Estado = t.Estado.ToString(), t.AsignadaAUsuarioId };
        await operacion(db, t, r);
        // Sin paciente ni episodio en la auditoria de la cola: solo la cama y la tarea.
        audit.Auditar(db, tenant, accion, nameof(TareaLimpieza), t.Id, antes, new { Estado = t.Estado.ToString(), t.AsignadaAUsuarioId, t.LocationId }, tenantId,
            t.RegistroTardioMotivo);
        await EpisodiosDb.GuardarAsync(db, ct, MsgOtraPersona);
        await tx.CommitAsync(ct);
        return await DtoAsync(db, t, r, ct);
    }

    private void Asignar(TareaLimpieza t, RecursoLimpieza r, bool tomar)
    {
        var yo = tenant.UserId ?? throw new InvalidOperationException("No hay un usuario en la sesion.");
        if (t.AsignadaAUsuarioId is Guid otro && otro != yo)
            throw new InvalidOperationException($"La limpieza de {r.Codigo} ya la tomo otra persona.");
        if (tomar && t.AsignadaAUsuarioId == yo) throw new InvalidOperationException("Ya tomaste esta limpieza.");
        if (t.AsignadaAUsuarioId is null) (t.AsignadaAUsuarioId, t.AsignadaEn) = (yo, clock.GetUtcNow());
    }

    private static void Pasar(TareaLimpieza t, TareaLimpiezaEstado nuevo)
    {
        if (TareaLimpiezaReglas.Validar(t.Estado, nuevo) is { } error) throw new InvalidOperationException(error);
        t.Estado = nuevo;
    }

    /// <summary>La terminada en el mismo paso por limpieza de la cama (sigue en limpieza porque falta verificarla).</summary>
    internal static TareaLimpieza? EsperandoVerificacion(IEnumerable<TareaLimpieza> tareas, Location cama) =>
        cama.Estado != LocationEstado.Limpieza ? null
        : tareas.Where(t => t.LocationId == cama.Id && t.Estado == TareaLimpiezaEstado.Terminada
                && t.SolicitadaEn >= (cama.EstadoDesde ?? DateTimeOffset.MinValue).AddSeconds(-1))
            .OrderByDescending(t => t.TerminadaEn).FirstOrDefault();

    private static Task<List<TareaLimpieza>> TerminadasAsync(IApplicationDbContext db, Guid locationId, CancellationToken ct) =>
        db.TareasLimpieza.AsNoTracking().Where(t => t.LocationId == locationId && t.Estado == TareaLimpiezaEstado.Terminada).ToListAsync(ct);

    private static Task<TareaLimpieza?> AbiertaAsync(IApplicationDbContext db, Guid locationId, CancellationToken ct) =>
        db.TareasLimpieza.FirstOrDefaultAsync(t => t.LocationId == locationId
            && (t.Estado == TareaLimpiezaEstado.Pendiente || t.Estado == TareaLimpiezaEstado.EnCurso), ct);

    /// <summary>O3: tarea abierta solicitada antes de que la cama entrara a limpieza esta vez (quedo de un ciclo anterior).</summary>
    internal static bool DeOtroCiclo(TareaLimpieza t, Location cama) =>
        cama.EstadoDesde is { } desde && t.SolicitadaEn < desde.AddSeconds(-1);

    private static void CancelarHuerfana(TareaLimpieza t)
    {
        t.Estado = TareaLimpiezaEstado.Cancelada;
        t.CanceladaMotivo = "La cama salio de limpieza por otra via";
    }

    private static async Task<TareaLimpieza> NuevaAsync(IApplicationDbContext db, Guid tenantId, RecursoLimpieza r, DateTimeOffset ahora, CancellationToken ct)
    {
        var (episodio, aislamiento, vecina) = await OrigenAsync(db, r.Recurso, ahora, ct);
        return new TareaLimpieza
        {
            TenantId = tenantId,
            LocationId = r.Recurso.Id,
            UnidadLocationId = r.Unidad.Id,
            EpisodioOrigenId = episodio,
            AislamientoPrevio = aislamiento,
            Tipo = TareaLimpiezaReglas.TipoPara(aislamiento, vecina),
            SolicitadaEn = r.Recurso.EstadoDesde ?? ahora,
            Estado = TareaLimpiezaEstado.Pendiente,
        };
    }

    internal static Task<TareaLimpiezaTipo> TipoDeAsync(IApplicationDbContext db, Location l, DateTimeOffset ahora, CancellationToken ct) => TipoAsync(db, l, ahora, ct);

    private static async Task<TareaLimpiezaTipo> TipoAsync(IApplicationDbContext db, Location l, DateTimeOffset ahora, CancellationToken ct)
    {
        var (_, aislamiento, vecina) = await OrigenAsync(db, l, ahora, ct);
        return TareaLimpiezaReglas.TipoPara(aislamiento, vecina);
    }

    /// <summary>
    /// Quien dejo la cama en limpieza: el ultimo episodio que la ocupo hasta ese momento (con el aislamiento que pidio su
    /// ingreso), o un aislamiento vecino que se levanto. Solo para el tipo de limpieza; no se muestra en la cola.
    /// </summary>
    private static async Task<(Guid? Episodio, LocationAislamiento? Aislamiento, bool Vecina)> OrigenAsync(IApplicationDbContext db, Location l,
        DateTimeOffset ahora, CancellationToken ct)
    {
        var desde = (l.EstadoDesde ?? ahora).AddMinutes(-2);
        var ultima = await db.EpisodioUbicaciones.AsNoTracking().Where(u => u.LocationId == l.Id && !u.EsReserva && u.Hasta != null && u.Hasta >= desde)
            .OrderByDescending(u => u.Hasta).Select(u => (Guid?)u.EpisodioId).FirstOrDefaultAsync(ct);
        LocationAislamiento? aislamiento = null;
        if (ultima is Guid ep)
            aislamiento = await db.HospitalizacionIngresos.AsNoTracking().Where(i => i.EpisodioId == ep).Select(i => i.AislamientoRequerido).FirstOrDefaultAsync(ct);
        var vecina = ultima is null && await db.LocationBloqueos.AsNoTracking().AnyAsync(b => b.LocationId == l.Id && b.Tipo == LocationBloqueoTipo.AislamientoVecino
            && b.RequiereLimpieza && b.Hasta != null && b.Hasta >= desde, ct);
        return (ultima, aislamiento, vecina);
    }

    /// <summary>Unidades de la sede cuyas camas y boxes entran a la cola, en orden.</summary>
    internal static async Task<List<Location>> UnidadesAsync(IApplicationDbContext db, Guid sedeId, CancellationToken ct)
    {
        var unidades = await db.Locations.AsNoTracking().Where(l => l.Activo && l.Nivel == LocationNivel.Unidad && l.Servicio != null
            && Servicios.Contains(l.Servicio.Value)).OrderBy(l => l.Orden).ThenBy(l => l.Nombre).ToListAsync(ct);
        var deLaSede = new List<Location>();
        foreach (var u in unidades)
            if (await UrgenciasEpisodioService.SedeDeAsync(db, u, ct) == sedeId) deLaSede.Add(u);
        return deLaSede;
    }

    /// <summary>Camas y boxes activos de esas unidades, con habitacion y unidad.</summary>
    internal static async Task<Dictionary<Guid, RecursoLimpieza>> RecursosAsync(IApplicationDbContext db, IReadOnlyCollection<Location> unidades, CancellationToken ct)
    {
        if (unidades.Count == 0) return [];
        var uIds = unidades.Select(u => u.Id).ToList();
        var hijos = await db.Locations.AsNoTracking().Where(l => l.Activo && l.ParentId != null && uIds.Contains(l.ParentId.Value)).ToListAsync(ct);
        var habIds = hijos.Where(h => !LocationTransicionValidator.EsOcupable(h.Nivel)).Select(h => h.Id).ToList();
        var nietos = await db.Locations.AsNoTracking().Where(l => l.Activo && l.ParentId != null && habIds.Contains(l.ParentId.Value)).ToListAsync(ct);
        var porId = unidades.ToDictionary(u => u.Id);
        var sedes = new Dictionary<Guid, Guid>();
        foreach (var u in unidades) sedes[u.Id] = await UrgenciasEpisodioService.SedeDeAsync(db, u, ct) ?? Guid.Empty;
        var r = new Dictionary<Guid, RecursoLimpieza>();
        foreach (var h in hijos.Where(h => LocationTransicionValidator.EsOcupable(h.Nivel)))
            r[h.Id] = new RecursoLimpieza(h, h.Codigo ?? h.Nombre, null, porId[h.ParentId!.Value], sedes[h.ParentId!.Value]);
        var habs = hijos.ToDictionary(h => h.Id);
        foreach (var n in nietos.Where(n => LocationTransicionValidator.EsOcupable(n.Nivel)))
        {
            var hab = habs[n.ParentId!.Value];
            r[n.Id] = new RecursoLimpieza(n, n.Codigo ?? n.Nombre, hab.Nombre, porId[hab.ParentId!.Value], sedes[hab.ParentId!.Value]);
        }
        return r;
    }

    private static async Task<RecursoLimpieza> RecursoAsync(IApplicationDbContext db, Guid locationId, CancellationToken ct)
    {
        var l = await db.Locations.FirstOrDefaultAsync(x => x.Id == locationId, ct) ?? throw new InvalidOperationException("La cama no existe.");
        var padre = l.ParentId is Guid p ? await db.Locations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == p, ct) : null;
        var unidad = padre?.Nivel == LocationNivel.Unidad ? padre
            : padre?.ParentId is Guid pp ? await db.Locations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == pp, ct) : null;
        if (!LocationTransicionValidator.EsOcupable(l.Nivel) || unidad is not { Nivel: LocationNivel.Unidad, Servicio: { } s } || !Servicios.Contains(s))
            throw new InvalidOperationException("Ese recurso no esta en la cola de limpieza.");
        var sede = await UrgenciasEpisodioService.SedeDeAsync(db, unidad, ct) ?? throw new InvalidOperationException("La unidad no tiene sede.");
        return new RecursoLimpieza(l, l.Codigo ?? l.Nombre, padre?.Nivel == LocationNivel.Unidad ? null : padre?.Nombre, unidad, sede);
    }

    private async Task<TareaLimpiezaDto> DtoAsync(IApplicationDbContext db, TareaLimpieza t, RecursoLimpieza r, CancellationToken ct)
    {
        var politica = await politicas.GetAsync(r.SedeId, ct);
        var nombres = await UrgenciasNombres.UsuariosAsync(db, [t.AsignadaAUsuarioId, t.TerminadaPorUsuarioId], ct);
        return Dto(t, r, ChecklistItems.LeerLimpieza(politica.LimpiezaChecklistJson) ?? [], nombres, politica);
    }

    private static TareaLimpiezaDto Dto(TareaLimpieza t, RecursoLimpieza r, IReadOnlyDictionary<TareaLimpiezaTipo, List<ChecklistItem>> listas,
        IReadOnlyDictionary<Guid, string> nombres, HospitalizacionPolicyDto politica) =>
        new(t.Id, t.LocationId, r.Codigo, r.Habitacion, r.Unidad.Id, r.Unidad.Nombre, t.Tipo, t.Estado, t.SolicitadaEn, t.AsignadaAUsuarioId,
            t.AsignadaAUsuarioId is Guid a ? nombres.GetValueOrDefault(a) : null, t.IniciadaEn, t.TerminadaEn,
            t.TerminadaPorUsuarioId is Guid tp ? nombres.GetValueOrDefault(tp) : null,
            t.Estado == TareaLimpiezaEstado.Terminada && r.ExigeVerificacion(politica) && r.Recurso.Estado == LocationEstado.Limpieza,
            TareaLimpiezaReglas.ListaPara(listas, t.Tipo), t.Observacion);

    private static void Exigir(HospitalizacionPermisos permisos)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Limpieza || permisos.OperarUbicaciones, "Operar la cola de limpieza", HospitalizacionPermisos.PermLimpieza);
    }

    /// <summary>O1 (ola 5): quien verifica (enfermeria con hospitalizacion.ingresar) tambien lee la cola; operarla sigue siendo de limpieza.</summary>
    private static void ExigirLectura(HospitalizacionPermisos permisos)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Limpieza || permisos.VerificarLimpieza, "Ver la cola de limpieza", HospitalizacionPermisos.PermLimpieza);
    }
}
