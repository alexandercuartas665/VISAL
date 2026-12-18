using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

public sealed partial class HospitalizacionEstanciaService
{
    public const string MsgHijoAbierto = "El paciente ya tiene un paso a UCI o quirofano abierto.";
    public const string MsgSinHijo = "El paciente no tiene un paso a UCI o quirofano abierto.";

    public Task<HospitalizacionEpisodioDto> SolicitarUnidadCriticaAsync(SolicitarUnidadCriticaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Trasladar, "Pasar al paciente a UCI o quirofano", HospitalizacionPermisos.PermTrasladar);
        if (cmd.TipoHijo is not (EpisodioTipo.Uci or EpisodioTipo.Quirofano)) throw new InvalidOperationException("El paso es a UCI o a quirofano.");
        var motivo = SolicitudIngresoService.Motivo(cmd.Motivo, "pasar al paciente a otra unidad");
        return EnTransaccion(cmd.EpisodioId, permisos, async (db, e, ingreso) =>
        {
            if (e.Estado != EpisodioEstado.InProgress)
                throw new InvalidOperationException(e.Estado == EpisodioEstado.OnLeave ? "El paciente esta de permiso." : "Enfermeria todavia no ha recibido al paciente.");
            if (await EgresoHospitalarioService.HijoAbiertoAsync(db, e.Id, ct) is not null) throw new InvalidOperationException(MsgHijoAbierto);
            if (await EstanciaDb.TrasladoAbiertoAsync(db, e.Id, ct) is not null) throw new InvalidOperationException(MsgTrasladoAbierto);
            var hijo = await episodios.AbrirAsync(db, new AbrirEpisodioCmd(e.PacienteId, cmd.TipoHijo, e.SucursalId, EpisodioEstado.Planned, e.Prioridad,
                motivo, EpisodioTipoIngreso.Traslado, e.Id, null, e.EsNn, null, null, null), ct);
            if (!cmd.ConservarCamaPiso && await EstanciaDb.CamaActualAsync(db, e.Id, ct) is not null)
            {
                await ubicaciones.LiberarAsync(db, new LiberarUbicacionCmd(e.Id, UbicacionMotivo.Traslado, $"Paso a {Nombre(cmd.TipoHijo)}", false), false, ct);
                await HospitalizacionCamas.LevantarVecinasAsync(db, locations, e.Id, $"Paso a {Nombre(cmd.TipoHijo)}", HospitalizacionCamas.OrigenTraslado, ct);
                await HospitalizacionAlertas.CerrarAsync(alertas, db, e.Id, "El paciente salio de la cama", ct, HospitalizacionAlertaTipos.ContingenciaActiva);
            }
            audit.Auditar(db, tenant, "hospitalizacion.unidad_critica", nameof(Episodio), e.Id, null,
                new { EpisodioHijoId = hijo.Id, TipoHijo = cmd.TipoHijo.ToString(), cmd.ConservarCamaPiso }, e.TenantId, motivo);
        }, ct);
    }

    public Task<HospitalizacionEpisodioDto> RetornarAPisoAsync(RetornarAPisoCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        ArgumentNullException.ThrowIfNull(permisos);
        HospitalizacionPermisos.Exigir(permisos.Trasladar, "Retornar al paciente a piso", HospitalizacionPermisos.PermTrasladar);
        var nota = SolicitudIngresoService.Opcional(cmd.Nota, 2000, "La nota");
        return EnTransaccion(cmd.EpisodioId, permisos, async (db, e, ingreso) =>
        {
            var hijo = await EgresoHospitalarioService.HijoAbiertoAsync(db, e.Id, ct) ?? throw new InvalidOperationException(MsgSinHijo);
            var actual = await EstanciaDb.CamaActualAsync(db, e.Id, ct);
            if (actual is null && cmd.CamaLocationId is null) throw new InvalidOperationException("La cama de piso se libero: elige la cama a la que regresa.");
            if (actual is not null && cmd.CamaLocationId is Guid otra && otra != actual.LocationId)
                throw new InvalidOperationException("El paciente conservo su cama de piso: regresa a ella; si debe ir a otra, trasladalo despues.");

            // Decision del usuario 2026-12-17: sin la Capa 10, el retorno cierra el hijo como traslado a piso.
            var regreso = $"Retorno a piso ({e.Numero})";
            if (hijo.Estado == EpisodioEstado.Planned)
                await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(hijo.Id, EpisodioEstado.Arrived, regreso), ct);
            if (hijo.Estado is EpisodioEstado.Planned or EpisodioEstado.Arrived)
                await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(hijo.Id, EpisodioEstado.InProgress, regreso), ct);
            await episodios.CerrarAsync(db, new CerrarEpisodioCmd(hijo.Id, EpisodioTipoEgreso.Traslado, e.Numero, null, nota ?? regreso, false), false, ct);

            if (actual is null)
            {
                var politica = await politicas.GetAsync(e.SucursalId, ct);
                var cama = await HospitalizacionCamas.ValidarDestinoAsync(db, NecesidadCama.De(e, ingreso), cmd.CamaLocationId!.Value, politica,
                    politica.PermitirContingencia, null, ct);
                if (cama.Cama.EsContingencia && !cmd.ForzarContingencia) throw new InvalidOperationException(SolicitudIngresoService.MsgContingenciaSinConfirmar);
                await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(e.Id, cama.Cama.Id, UbicacionMotivo.Retorno, regreso), ct);
                if (ingreso.AislamientoRequerido is { } aislamiento)
                    await HospitalizacionCamas.AislarAsync(db, locations, cama, e.Id, aislamiento, politica.AislamientoBloqueaHermanas, HospitalizacionCamas.OrigenTraslado, ct);
                if (cama.Cama.EsContingencia) await HospitalizacionAlertas.ContingenciaAsync(alertas, db, e.Id, e.PacienteId, cama.Unidad.Id, cama.Cama, ct);
            }
            audit.Auditar(db, tenant, "hospitalizacion.retorno_piso", nameof(Episodio), e.Id, null,
                new { EpisodioHijoId = hijo.Id, CamaLocationId = cmd.CamaLocationId ?? actual?.LocationId, ConservoCama = actual is not null }, e.TenantId, nota);
        }, ct);
    }

    private static string Nombre(EpisodioTipo tipo) => tipo == EpisodioTipo.Uci ? "UCI" : "quirofano";
}
