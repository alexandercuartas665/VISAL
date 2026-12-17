using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Hospitalizacion;

/// <inheritdoc cref="IHospitalizacionService"/>
public sealed class HospitalizacionService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IEpisodioService episodios,
    IHospitalizacionPolicyService politicas) : IHospitalizacionService
{
    public const string MsgNoExiste = "El episodio de hospitalizacion no existe.";
    public const string MsgSinIngreso = "El paciente todavia no ha llegado a la cama.";

    private async Task<HospitalizacionEpisodioDto> EnTransaccion(Guid episodioId, HospitalizacionPermisos permisos,
        Func<IApplicationDbContext, Episodio, HospitalizacionIngreso, Task> accion, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await SolicitudesDb.BloquearEpisodioAsync(db, episodioId, EpisodiosDb.Tenant(tenant), ct);
        var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Hospitalizacion, ct) ?? throw new InvalidOperationException(MsgNoExiste);
        if (EpisodioTransicionValidator.EsTerminal(e.Estado)) throw new InvalidOperationException("El episodio ya esta cerrado.");
        var ingreso = await db.HospitalizacionIngresos.FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct) ?? throw new InvalidOperationException(MsgSinIngreso);
        await accion(db, e, ingreso);
        await db.SaveChangesAsync(ct);
        var dto = await DtoAsync(db, e, permisos, ct);
        await tx.CommitAsync(ct);
        return dto;
    }

    public Task<HospitalizacionEpisodioDto> RecibirAsync(RecibirCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.Ingresar, "Recibir al paciente", HospitalizacionPermisos.PermIngresar);
        var nota = SolicitudIngresoService.Opcional(cmd.Nota, 1000, "La nota");
        return EnTransaccion(cmd.EpisodioId, permisos, async (db, e, ingreso) =>
        {
            if (e.Estado != EpisodioEstado.Arrived) throw new InvalidOperationException("El paciente ya fue recibido.");
            var politica = await politicas.GetAsync(e.SucursalId, ct);
            var falta = new List<string>();
            if (politica.ExigirBrazaleteParaRecibir && !ingreso.BrazaleteVerificado) falta.Add("verificar el brazalete");
            if (politica.ExigirPlanCuidadoParaRecibir && !await db.PlanesCuidadoEnfermeria.AnyAsync(p => p.EpisodioId == e.Id && p.Vigente && !p.Anulado, ct))
                falta.Add("registrar el plan de cuidados de ingreso");
            if (falta.Count > 0) throw new InvalidOperationException($"Para recibir al paciente falta {string.Join(" y ", falta)}.");
            await SolicitudIngresoService.ValidarProfesionalAsync(db, cmd.EnfermeraProfesionalId, "La enfermera que recibe", ct);

            if (!await db.EpisodioParticipantes.AnyAsync(p => p.EpisodioId == e.Id && p.Rol == ParticipanteRol.EnfermeraJefe && p.ProfesionalId == cmd.EnfermeraProfesionalId && p.Hasta == null, ct))
                await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(e.Id, cmd.EnfermeraProfesionalId, ParticipanteRol.EnfermeraJefe, null), ct);
            await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(e.Id, EpisodioEstado.InProgress, nota), ct);
            audit.Auditar(db, tenant, "hospitalizacion.recibir", nameof(Episodio), e.Id, new { Estado = nameof(EpisodioEstado.Arrived) },
                new { Estado = nameof(EpisodioEstado.InProgress), cmd.EnfermeraProfesionalId }, e.TenantId);
        }, ct);
    }

    public Task<HospitalizacionEpisodioDto> VerificarBrazaleteAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.Ingresar, "Verificar el brazalete", HospitalizacionPermisos.PermIngresar);
        return EnTransaccion(episodioId, permisos, (db, e, ingreso) =>
        {
            if (ingreso.BrazaleteVerificado) return Task.CompletedTask;
            ingreso.BrazaleteVerificado = true;
            ingreso.BrazaleteVerificadoEn = clock.GetUtcNow();
            ingreso.BrazaleteVerificadoPorUsuarioId = tenant.UserId;
            audit.Auditar(db, tenant, "hospitalizacion.brazalete", nameof(HospitalizacionIngreso), ingreso.Id, null, new { BrazaleteVerificado = true }, e.TenantId);
            return Task.CompletedTask;
        }, ct);
    }

    public Task<HospitalizacionEpisodioDto> ActualizarDatosIngresoAsync(ActualizarDatosIngresoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.Ingresar, "Cambiar los datos del ingreso", HospitalizacionPermisos.PermIngresar);
        // Quien no ve los datos los recibio en blanco: guardarlos los borraria.
        if (!permisos.VerNombre) throw new InvalidOperationException("Tu usuario no puede ver estos datos, asi que tampoco cambiarlos.");
        var nombre = SolicitudIngresoService.Opcional(cmd.AcompananteNombre, 200, "El nombre del acompanante");
        var parentesco = SolicitudIngresoService.Opcional(cmd.AcompananteParentesco, 60, "El parentesco");
        var telefono = SolicitudIngresoService.Opcional(cmd.AcompananteTelefono, 40, "El telefono del acompanante");
        var autorizacion = SolicitudIngresoService.Opcional(cmd.AutorizacionNumero, 100, "El numero de autorizacion");
        var observaciones = SolicitudIngresoService.Opcional(cmd.Observaciones, 2000, "Las observaciones");
        SolicitudIngresoService.ExigirAcompanante(cmd.RequiereAcompanantePermanente, cmd.RiesgoFuga, nombre, telefono);
        SolicitudIngresoService.ValidarDias(cmd.DiasAutorizados);
        return EnTransaccion(cmd.EpisodioId, permisos, (db, e, i) =>
        {
            // Sin datos personales en la auditoria: solo que cambio.
            var antes = new { i.RequiereAcompanantePermanente, i.RiesgoFuga, i.DiasAutorizados, i.AutorizacionVenceEn };
            var cambioAcompanante = i.AcompananteNombre != nombre || i.AcompananteParentesco != parentesco || i.AcompananteTelefono != telefono;
            var cambioAutorizacion = i.AutorizacionNumero != autorizacion;
            (i.AcompananteNombre, i.AcompananteParentesco, i.AcompananteTelefono) = (nombre, parentesco, telefono);
            (i.AutorizacionNumero, i.DiasAutorizados, i.AutorizacionVenceEn) = (autorizacion, cmd.DiasAutorizados, cmd.AutorizacionVenceEn?.ToUniversalTime());
            (i.RequiereAcompanantePermanente, i.RiesgoFuga, i.Observaciones) = (cmd.RequiereAcompanantePermanente, cmd.RiesgoFuga, observaciones);
            audit.Auditar(db, tenant, "hospitalizacion.datos_ingreso", nameof(HospitalizacionIngreso), i.Id, antes,
                new { i.RequiereAcompanantePermanente, i.RiesgoFuga, i.DiasAutorizados, i.AutorizacionVenceEn, cambioAcompanante, cambioAutorizacion }, e.TenantId);
            return Task.CompletedTask;
        }, ct);
    }

    public async Task<HospitalizacionEpisodioDto?> GetAsync(Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ExigirVer(permisos);
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Hospitalizacion, ct);
        return e is null ? null : await DtoAsync(db, e, permisos, ct);
    }

    private async Task<HospitalizacionEpisodioDto> DtoAsync(IApplicationDbContext db, Episodio e, HospitalizacionPermisos permisos, CancellationToken ct) =>
        (await HospitalizacionLectura.DtosAsync(db, [e], permisos, await PoliticasAsync([e.SucursalId], ct), clock.GetUtcNow(), ct))[0];

    private async Task<Dictionary<Guid, HospitalizacionPolicyDto>> PoliticasAsync(IEnumerable<Guid> sedes, CancellationToken ct)
    {
        var r = new Dictionary<Guid, HospitalizacionPolicyDto>();
        foreach (var sede in sedes.Distinct()) r[sede] = await politicas.GetAsync(sede, ct); // en cache
        return r;
    }

    public async Task<PaginaDto<HospitalizacionEpisodioDto>> ListarAsync(HospitalizacionFiltro f, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(f);
        ExigirVer(permisos);
        var pagina = Math.Max(1, f.Pagina);
        var tamano = Math.Clamp(f.Tamano, 1, 200);
        using var db = dbFactory.Create();
        var q = db.Episodios.AsNoTracking().Where(e => e.Tipo == EpisodioTipo.Hospitalizacion && e.Activo && e.Estado != EpisodioEstado.EnteredInError);
        if (f.SucursalId is Guid sede) q = q.Where(e => e.SucursalId == sede);
        if (f.UnidadLocationId is Guid unidad) q = q.Where(e => e.UnidadActualId == unidad);
        if (f.SoloAbiertos) q = q.Where(e => e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled);
        if (f.Estados is { Count: > 0 } estados) q = q.Where(e => estados.Contains(e.Estado));
        if (f.Desde is DateTimeOffset desde) { var d = desde.ToUniversalTime(); q = q.Where(e => e.FechaInicio >= d); }
        if (f.Hasta is DateTimeOffset hasta) { var h = hasta.ToUniversalTime(); q = q.Where(e => e.FechaInicio < h); }
        if (!string.IsNullOrWhiteSpace(f.ServicioTratante))
        {
            var servicio = f.ServicioTratante.Trim().ToUpper();
            q = q.Where(e => db.HospitalizacionIngresos.Any(i => i.EpisodioId == e.Id && i.ServicioTratante.ToUpper().Contains(servicio)));
        }
        if (f.MedicoTratanteId is Guid medico)
            q = q.Where(e => db.EpisodioParticipantes.Any(p => p.EpisodioId == e.Id && p.ProfesionalId == medico && p.Rol == ParticipanteRol.MedicoTratante && (p.Hasta == null || e.FechaFin != null)));
        if (!string.IsNullOrWhiteSpace(f.Texto))
        {
            var t = f.Texto.Trim().ToUpper();
            // Sin permiso para ver el nombre tampoco se busca por el: la respuesta lo confirmaria.
            q = permisos.VerNombre
                ? q.Where(e => e.Numero.ToUpper().Contains(t) || db.Pacientes.Any(p => p.Id == e.PacienteId && (p.NombreCompleto.ToUpper().Contains(t) || p.NumeroDocumento.Contains(t))))
                : q.Where(e => e.Numero.ToUpper().Contains(t));
        }
        var total = await q.LongCountAsync(ct);
        var lista = await q.OrderByDescending(e => e.FechaInicio).ThenBy(e => e.Id).Skip((pagina - 1) * tamano).Take(tamano).ToListAsync(ct);
        var dtos = await HospitalizacionLectura.DtosAsync(db, lista, permisos, await PoliticasAsync(lista.Select(e => e.SucursalId), ct), clock.GetUtcNow(), ct);
        return new PaginaDto<HospitalizacionEpisodioDto>(dtos, pagina, tamano, total);
    }

    private static void ExigirVer(HospitalizacionPermisos permisos)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Ver, "Consultar hospitalizacion", HospitalizacionPermisos.PermVer);
    }
}

/// <summary>
/// La solicitud guarda el paciente para pintar la cola: al identificar a un NN pasa al paciente real con el resto del
/// episodio (la 8.1 ya mueve el episodio hijo, sus historias y notas).
/// </summary>
public sealed class SolicitudIngresoReconciliacion : IReconciliacionNnListener
{
    public async Task OnPacienteReconciliadoAsync(IApplicationDbContext db, Guid episodioId, Guid pacienteProvisionalId, Guid pacienteRealId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var lista = await db.SolicitudesIngreso.Where(s => s.PacienteId == pacienteProvisionalId).ToListAsync(ct);
        if (lista.Count == 0) return;
        var sexo = await db.Pacientes.AsNoTracking().Where(p => p.Id == pacienteRealId).Select(p => p.Sexo).FirstOrDefaultAsync(ct);
        foreach (var s in lista) (s.PacienteId, s.SexoPaciente) = (pacienteRealId, sexo is { Length: > 20 } ? sexo[..20] : sexo);
    }
}

/// <summary>
/// Control de acceso de la Capa 20 al abrir la ficha, igual que en urgencias: con permiso deja la lectura registrada; sin
/// el, la pantalla no muestra la ficha y ofrece el acceso de emergencia.
/// </summary>
public interface IHospitalizacionAccesoClinicoService
{
    Task<UrgenciasAccesoClinicoDto> AbrirEpisodioAsync(Guid episodioId, CancellationToken ct = default);
}

public sealed class HospitalizacionAccesoClinicoService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IClinicalAccessGuard guard,
    IClinicalReadAuditor auditor) : IHospitalizacionAccesoClinicoService
{
    public const string Pantalla = "hospitalizacion.episodio";

    public async Task<UrgenciasAccesoClinicoDto> AbrirEpisodioAsync(Guid episodioId, CancellationToken ct = default)
    {
        _ = EpisodiosDb.Tenant(tenant);
        var usuarioId = tenant.UserId ?? throw new InvalidOperationException(UrgenciasAccesoClinicoService.MsgSinUsuario);
        using var db = dbFactory.Create();
        var e = await db.Episodios.AsNoTracking().Where(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Hospitalizacion)
            .Select(x => new { x.PacienteId, x.Numero }).FirstOrDefaultAsync(ct) ?? throw new InvalidOperationException(HospitalizacionService.MsgNoExiste);
        var d = await guard.EvaluarAsync(usuarioId, e.PacienteId, ObjetoClinicoTipo.Episodio, ct);
        if (d.Resultado == AccesoClinicoResultado.Permitido)
            await auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(e.PacienteId, ObjetoClinicoTipo.Episodio, episodioId, e.Numero, Pantalla,
                AccesoClinicoFinalidad.AtencionDirecta, episodioId, d.AccesoEmergenciaActivoId, null), ct);
        return new UrgenciasAccesoClinicoDto(d.Resultado, d.Mensaje, e.PacienteId, d.AccesoEmergenciaActivoId, d.TieneRelacionAsistencial);
    }
}
