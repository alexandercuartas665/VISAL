using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Application.Hospitalizacion;

/// <summary>Lo que comparten los servicios de la estancia: cargar el episodio para cambiarlo y volver a leerlo.</summary>
internal static class EstanciaDb
{
    /// <summary>Bloquea el episodio y lo trae con su ingreso. Dos acciones sobre el mismo paciente se hacen una detras de otra.</summary>
    internal static async Task<(Episodio Episodio, HospitalizacionIngreso Ingreso)> BloquearAsync(IApplicationDbContext db, Guid episodioId, Guid tenantId, CancellationToken ct)
    {
        await SolicitudesDb.BloquearEpisodioAsync(db, episodioId, tenantId, ct);
        var e = await db.Episodios.FirstOrDefaultAsync(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Hospitalizacion, ct)
            ?? throw new InvalidOperationException(HospitalizacionService.MsgNoExiste);
        if (EpisodioTransicionValidator.EsTerminal(e.Estado)) throw new InvalidOperationException("El episodio ya esta cerrado.");
        var ingreso = await db.HospitalizacionIngresos.FirstOrDefaultAsync(i => i.EpisodioId == e.Id, ct)
            ?? throw new InvalidOperationException(HospitalizacionService.MsgSinIngreso);
        return (e, ingreso);
    }

    /// <summary>Episodio de hospitalizacion para leer lo que cuelga de el; existe aunque ya este cerrado.</summary>
    internal static async Task<Episodio> LeerAsync(IApplicationDbContext db, Guid episodioId, HospitalizacionPermisos permisos, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Ver, "Consultar hospitalizacion", HospitalizacionPermisos.PermVer);
        if (!permisos.VerNombre) throw new InvalidOperationException("Tu usuario no puede ver los datos clinicos del paciente.");
        return await db.Episodios.AsNoTracking().FirstOrDefaultAsync(x => x.Id == episodioId && x.Tipo == EpisodioTipo.Hospitalizacion, ct)
            ?? throw new InvalidOperationException(HospitalizacionService.MsgNoExiste);
    }

    internal static Task<EpisodioUbicacion?> CamaActualAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        db.EpisodioUbicaciones.AsNoTracking().FirstOrDefaultAsync(u => u.EpisodioId == episodioId && u.Hasta == null && !u.EsReserva, ct);

    internal static Task<TrasladoPendiente?> TrasladoAbiertoAsync(IApplicationDbContext db, Guid episodioId, CancellationToken ct) =>
        db.TrasladosPendientes.FirstOrDefaultAsync(t => t.EpisodioId == episodioId
            && (t.Estado == TrasladoPendienteEstado.EnCola || t.Estado == TrasladoPendienteEstado.EnTraslado), ct);

    /// <summary>Hora clinica de un hecho: ahora, o una pasada que no sea anterior al ingreso.</summary>
    internal static DateTimeOffset Hora(DateTimeOffset? pedida, DateTimeOffset ahora, DateTimeOffset noAntesDe, string que)
    {
        if (pedida is not DateTimeOffset p) return ahora;
        var hora = p.ToUniversalTime();
        if (hora > ahora.AddMinutes(1)) throw new InvalidOperationException($"La hora de {que} no puede ser futura.");
        // La pantalla no manda segundos: el mismo minuto del ingreso vale.
        return hora >= noAntesDe.AddMinutes(-1) ? hora : throw new InvalidOperationException($"La hora de {que} no puede ser anterior al ingreso.");
    }

    internal static async Task<DateTimeOffset> IngresoEnAsync(IApplicationDbContext db, Episodio e, CancellationToken ct) =>
        await db.EpisodioUbicaciones.AsNoTracking().Where(u => u.EpisodioId == e.Id && !u.EsReserva).MinAsync(u => (DateTimeOffset?)u.Desde, ct) ?? e.FechaInicio;

    internal static async Task<HospitalizacionEpisodioDto> DtoAsync(IApplicationDbContext db, Episodio e, HospitalizacionPermisos permisos,
        IHospitalizacionPolicyService politicas, DateTimeOffset ahora, CancellationToken ct) =>
        (await HospitalizacionLectura.DtosAsync(db, [e], permisos,
            new Dictionary<Guid, HospitalizacionPolicyDto> { [e.SucursalId] = await politicas.GetAsync(e.SucursalId, ct) }, ahora, ct))[0];
}
