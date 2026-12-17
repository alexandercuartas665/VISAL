using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>Reserva de cama e ingreso fisico (D14, D23, D28).</summary>
public sealed partial class SolicitudIngresoService
{
    /// <summary>Avisos que dejan de importar cuando la solicitud consigue cama o el paciente llega.</summary>
    private static readonly string[] AlertasDeCola = [HospitalizacionAlertaTipos.SolicitudSinCama, HospitalizacionAlertaTipos.ReservaVencida];

    public async Task<IReadOnlyList<CamaPropuestaDto>> ProponerCamasAsync(Guid solicitudId, Guid? unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.AsignarCama || permisos.Ingresar, "Elegir cama", HospitalizacionPermisos.PermAsignarCama);
        using var db = dbFactory.Create();
        var s = await db.SolicitudesIngreso.AsNoTracking().FirstOrDefaultAsync(x => x.Id == solicitudId, ct) ?? throw new InvalidOperationException(SolicitudesDb.MsgNoExiste);
        ExigirAbierta(s);
        var unidades = await HospitalizacionCamas.UnidadesAsync(db, s.SucursalId, ct);
        if (unidadLocationId is Guid u) unidades = unidades.Where(x => x.Id == u).ToList();
        var politica = await politicas.GetAsync(s.SucursalId, ct);
        return HospitalizacionCamas.Propuestas(await HospitalizacionCamas.EvaluarParaAsync(db, unidades, NecesidadCama.De(s, s.AislamientoRequerido), politica,
            politica.PermitirContingencia, ct));
    }

    public Task<SolicitudIngresoDto> AsignarCamaAsync(AsignarCamaCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.AsignarCama, "Reservar una cama", HospitalizacionPermisos.PermAsignarCama);
        var nota = Opcional(cmd.Nota, MotivoMax, "La nota");
        return EnTransaccion(async db =>
        {
            var s = await SolicitudesDb.BloquearAsync(db, cmd.SolicitudId, EpisodiosDb.Tenant(tenant), ct);
            if (SolicitudIngresoTransicionValidator.Validar(s.Estado, SolicitudEstado.CamaAsignada) is { } err) throw new InvalidOperationException(err);
            var politica = await politicas.GetAsync(s.SucursalId, ct);
            var cama = await HospitalizacionCamas.ValidarDestinoAsync(db, NecesidadCama.De(s, s.AislamientoRequerido), cmd.CamaLocationId, politica,
                politica.PermitirContingencia, null, ct);
            if (cama.Cama.EsContingencia && !cmd.ForzarContingencia) throw new InvalidOperationException(MsgContingenciaSinConfirmar);

            await ubicaciones.ReservarAsync(db, new ReservarUbicacionCmd(s.EpisodioId, cama.Cama.Id, nota), ct);
            if (s.AislamientoRequerido is not null && politica.AislamientoBloqueaHermanas)
                await HospitalizacionCamas.BloquearVecinasAsync(db, locations, cama, s.EpisodioId, HospitalizacionCamas.OrigenAsignar, ct);

            s.Estado = SolicitudEstado.CamaAsignada;
            s.CamaAsignadaId = cama.Cama.Id;
            s.CamaAsignadaEn = clock.GetUtcNow();
            s.CamaAsignadaPorUsuarioId = tenant.UserId;
            await HospitalizacionAlertas.CerrarAsync(alertas, db, s.EpisodioId, "Cama asignada", ct, AlertasDeCola);
            if (cama.Cama.EsContingencia)
                audit.Auditar(db, tenant, "hospitalizacion.contingencia_forzada", nameof(SolicitudIngreso), s.Id, null,
                    new { CamaLocationId = cama.Cama.Id, UnidadLocationId = cama.Unidad.Id }, s.TenantId, nota);
            audit.Auditar(db, tenant, "hospitalizacion.asignar_cama", nameof(SolicitudIngreso), s.Id, new { Estado = nameof(SolicitudEstado.Pendiente) },
                new { Estado = s.Estado.ToString(), CamaLocationId = cama.Cama.Id }, s.TenantId, nota);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(db, s, permisos, ct);
        }, ct);
    }

    public Task<SolicitudIngresoDto> LiberarReservaAsync(Guid solicitudId, string motivo, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.AsignarCama, "Liberar la reserva", HospitalizacionPermisos.PermAsignarCama);
        var texto = Motivo(motivo, "liberar la reserva");
        return EnTransaccion(async db =>
        {
            var s = await SolicitudesDb.BloquearAsync(db, solicitudId, EpisodiosDb.Tenant(tenant), ct);
            if (s.Estado != SolicitudEstado.CamaAsignada) throw new InvalidOperationException("La solicitud no tiene una cama reservada.");
            var cama = s.CamaAsignadaId;
            await SoltarReservaAsync(db, s, texto, ct);
            s.Estado = SolicitudEstado.Pendiente;
            await HospitalizacionAlertas.CerrarAsync(alertas, db, s.EpisodioId, "Reserva liberada", ct, HospitalizacionAlertaTipos.ReservaVencida);
            audit.Auditar(db, tenant, "hospitalizacion.liberar_reserva", nameof(SolicitudIngreso), s.Id,
                new { Estado = nameof(SolicitudEstado.CamaAsignada), CamaLocationId = cama }, new { Estado = s.Estado.ToString() }, s.TenantId, texto);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(db, s, permisos, ct);
        }, ct);
    }

    /// <summary>
    /// La reserva vence si el paciente no llega (aviso y despues liberacion, usuario 2026-12-17): renovarla vuelve a contar
    /// el plazo desde ahora.
    /// </summary>
    public Task<SolicitudIngresoDto> RenovarReservaAsync(Guid solicitudId, string? nota, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.AsignarCama, "Renovar la reserva", HospitalizacionPermisos.PermAsignarCama);
        var texto = Opcional(nota, MotivoMax, "La nota");
        return EnTransaccion(async db =>
        {
            var s = await SolicitudesDb.BloquearAsync(db, solicitudId, EpisodiosDb.Tenant(tenant), ct);
            if (s.Estado != SolicitudEstado.CamaAsignada) throw new InvalidOperationException("La solicitud ya no tiene una cama reservada.");
            var antes = s.CamaAsignadaEn;
            (s.CamaAsignadaEn, s.CamaAsignadaPorUsuarioId) = (clock.GetUtcNow(), tenant.UserId);
            await HospitalizacionAlertas.CerrarAsync(alertas, db, s.EpisodioId, "Reserva renovada", ct, HospitalizacionAlertaTipos.ReservaVencida);
            audit.Auditar(db, tenant, "hospitalizacion.renovar_reserva", nameof(SolicitudIngreso), s.Id, new { CamaAsignadaEn = antes },
                new { s.CamaAsignadaEn, CamaLocationId = s.CamaAsignadaId }, s.TenantId, texto);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(db, s, permisos, ct);
        }, ct);
    }

    private Task SoltarReservaAsync(IApplicationDbContext db, SolicitudIngreso s, string motivo, CancellationToken ct) =>
        SolicitudesDb.SoltarReservaAsync(db, ubicaciones, locations, s, motivo, ct);

    public Task<Guid> IngresarAsync(IngresarCmd cmd, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cmd);
        HospitalizacionPermisos.Exigir(permisos.Ingresar, "Ingresar al paciente", HospitalizacionPermisos.PermIngresar);
        var datos = ValidarIngreso(cmd);
        var llegadaMotivo = cmd.LlegadaEn is null ? Opcional(cmd.LlegadaMotivo, MotivoMax, "El motivo") : Motivo(cmd.LlegadaMotivo, "registrar la llegada con otra hora");
        return EnTransaccion(async db =>
        {
            var tenantId = EpisodiosDb.Tenant(tenant);
            var s = await SolicitudesDb.BloquearAsync(db, cmd.SolicitudId, tenantId, ct);
            if (SolicitudIngresoTransicionValidator.Validar(s.Estado, SolicitudEstado.Ingresada) is { } err) throw new InvalidOperationException(err);
            var politica = await politicas.GetAsync(s.SucursalId, ct);
            if (!politica.HabilitadoProduccion) throw new InvalidOperationException(MsgSedeNoHabilitada);
            await ValidarProfesionalAsync(db, cmd.MedicoTratanteProfesionalId, "El medico tratante", ct);
            if (cmd.EnfermeraJefeProfesionalId is Guid jefe) await ValidarProfesionalAsync(db, jefe, "La enfermera jefe", ct);

            var camaId = cmd.CamaLocationId ?? s.CamaAsignadaId ?? throw new InvalidOperationException("Elige la cama del paciente.");
            var reservada = s.CamaAsignadaId;
            var cama = await HospitalizacionCamas.ValidarDestinoAsync(db, NecesidadCama.De(s, cmd.AislamientoRequerido), camaId, politica,
                politica.PermitirContingencia || camaId == reservada, reservada, ct);
            if (cama.Cama.EsContingencia && camaId != reservada) throw new InvalidOperationException(MsgContingenciaSinReserva);
            if (reservada is not null && reservada != camaId) await SoltarReservaAsync(db, s, "Ingreso en otra cama", ct);

            // La 8.1 lee el aislamiento del episodio al ubicarlo.
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(s.EpisodioId,
                JsonSerializer.Serialize(new { aislamiento = cmd.AislamientoRequerido?.ToString(), servicioTratante = datos.Servicio })), ct);
            var ubicacion = await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(s.EpisodioId, camaId, UbicacionMotivo.Ingreso, llegadaMotivo, cmd.LlegadaEn), ct);
            // Si el ingreso quito el aislamiento pedido, se sueltan las vecinas que bloqueo la reserva.
            if (cmd.AislamientoRequerido is { } aislamiento)
                await HospitalizacionCamas.AislarAsync(db, locations, cama, s.EpisodioId, aislamiento, politica.AislamientoBloqueaHermanas, HospitalizacionCamas.OrigenIngresar, ct);
            else await HospitalizacionCamas.LevantarVecinasAsync(db, locations, s.EpisodioId, "Ingreso sin aislamiento", HospitalizacionCamas.OrigenIngresar, ct);
            await episodios.CambiarEstadoAsync(db, new CambiarEstadoEpisodioCmd(s.EpisodioId, EpisodioEstado.Arrived, null), ct);

            db.HospitalizacionIngresos.Add(new HospitalizacionIngreso
            {
                TenantId = tenantId,
                EpisodioId = s.EpisodioId,
                SolicitudIngresoId = s.Id,
                ServicioTratante = datos.Servicio,
                UnidadDestinoId = s.UnidadSolicitadaId ?? cama.Unidad.Id,
                DiagnosticoIngresoCodigo = datos.DxCodigo,
                DiagnosticoIngresoNombre = datos.DxNombre,
                AislamientoRequerido = cmd.AislamientoRequerido,
                AislamientoMotivo = datos.AislamientoMotivo,
                RequiereMonitoreo = s.RequiereMonitoreo,
                RequiereAcompanantePermanente = cmd.RequiereAcompanantePermanente,
                RiesgoFuga = cmd.RiesgoFuga,
                AcompananteNombre = datos.AcompananteNombre,
                AcompananteParentesco = datos.AcompananteParentesco,
                AcompananteTelefono = datos.AcompananteTelefono,
                AutorizacionNumero = datos.AutorizacionNumero,
                DiasAutorizados = cmd.DiasAutorizados,
                AutorizacionVenceEn = cmd.AutorizacionVenceEn?.ToUniversalTime(),
                Observaciones = datos.Observaciones,
            });
            await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(s.EpisodioId, cmd.MedicoTratanteProfesionalId, ParticipanteRol.MedicoTratante, ubicacion.Desde), ct);
            if (cmd.EnfermeraJefeProfesionalId is Guid enfermera)
                await episodios.AgregarParticipanteAsync(db, new AgregarParticipanteCmd(s.EpisodioId, enfermera, ParticipanteRol.EnfermeraJefe, ubicacion.Desde), ct);

            // D28: el paciente que esperaba en urgencias sale de alli en este momento; su box pasa a limpieza.
            var urgenciasAbierta = s.EpisodioOrigenId is Guid o && await db.Episodios.AsNoTracking().AnyAsync(e => e.Id == o && e.Tipo == EpisodioTipo.Urgencias
                && e.Estado != EpisodioEstado.Finished && e.Estado != EpisodioEstado.Cancelled && e.Estado != EpisodioEstado.EnteredInError, ct);
            if (urgenciasAbierta) await urgencias.CerrarPorIngresoAsync(db, s.EpisodioOrigenId!.Value, s.EpisodioId, cmd.LlegadaEn, ct);

            var antes = s.Estado;
            s.Estado = SolicitudEstado.Ingresada;
            s.CamaAsignadaId = camaId;
            s.CamaAsignadaEn ??= clock.GetUtcNow();
            s.CamaAsignadaPorUsuarioId ??= tenant.UserId;
            s.IngresadaEn = ubicacion.Desde;
            s.CerradaEn = clock.GetUtcNow();
            await HospitalizacionAlertas.CerrarAsync(alertas, db, s.EpisodioId, "Paciente ingresado", ct, AlertasDeCola);
            if (cama.Cama.EsContingencia)
                await HospitalizacionAlertas.ContingenciaAsync(alertas, db, s.EpisodioId, s.PacienteId, cama.Unidad.Id, cama.Cama, ct);
            audit.Auditar(db, tenant, "hospitalizacion.ingresar", nameof(SolicitudIngreso), s.Id, new { Estado = antes.ToString(), CamaReservadaId = reservada },
                new { Estado = s.Estado.ToString(), s.EpisodioId, CamaLocationId = camaId, s.IngresadaEn, Aislamiento = cmd.AislamientoRequerido?.ToString(),
                    CerroUrgencias = urgenciasAbierta }, tenantId, llegadaMotivo);
            await EpisodiosDb.GuardarAsync(db, ct, "El paciente ya fue ingresado. Actualiza la pantalla.");
            return s.EpisodioId;
        }, ct);
    }

    private sealed record DatosIngreso(string Servicio, string? DxCodigo, string? DxNombre, string? AislamientoMotivo, string? AcompananteNombre,
        string? AcompananteParentesco, string? AcompananteTelefono, string? AutorizacionNumero, string? Observaciones);

    private DatosIngreso ValidarIngreso(IngresarCmd cmd)
    {
        var datos = new DatosIngreso(Obligatorio(cmd.ServicioTratante, 200, "Indica el servicio tratante.", "El servicio"),
            Opcional(cmd.DiagnosticoIngresoCodigo, 40, "El codigo del diagnostico"), Opcional(cmd.DiagnosticoIngresoNombre, 500, "El diagnostico"),
            Opcional(cmd.AislamientoMotivo, 500, "El motivo del aislamiento"), Opcional(cmd.AcompananteNombre, 200, "El nombre del acompanante"),
            Opcional(cmd.AcompananteParentesco, 60, "El parentesco"), Opcional(cmd.AcompananteTelefono, 40, "El telefono del acompanante"),
            Opcional(cmd.AutorizacionNumero, 100, "El numero de autorizacion"), Opcional(cmd.Observaciones, NotaMax, "Las observaciones"));
        ExigirAcompanante(cmd.RequiereAcompanantePermanente, cmd.RiesgoFuga, datos.AcompananteNombre, datos.AcompananteTelefono);
        ValidarDias(cmd.DiasAutorizados);
        return datos;
    }

    internal static void ValidarDias(int? dias)
    {
        if (dias is < 0 or > 365) throw new InvalidOperationException("Los dias autorizados van de 0 a 365.");
    }

    internal static void ExigirAcompanante(bool permanente, bool riesgoFuga, string? nombre, string? telefono)
    {
        if ((permanente || riesgoFuga) && (nombre is null || telefono is null))
            throw new InvalidOperationException("Con acompanante permanente o riesgo de fuga, indica el nombre y el telefono del acompanante.");
    }
}
