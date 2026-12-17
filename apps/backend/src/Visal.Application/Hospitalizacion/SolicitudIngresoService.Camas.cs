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
    public async Task<IReadOnlyList<CamaPropuestaDto>> ProponerCamasAsync(Guid solicitudId, Guid? unidadLocationId, HospitalizacionPermisos permisos, CancellationToken ct = default)
    {
        HospitalizacionPermisos.Exigir(permisos.AsignarCama || permisos.Ingresar, "Elegir cama", HospitalizacionPermisos.PermAsignarCama);
        using var db = dbFactory.Create();
        var s = await db.SolicitudesIngreso.AsNoTracking().FirstOrDefaultAsync(x => x.Id == solicitudId, ct) ?? throw new InvalidOperationException(SolicitudesDb.MsgNoExiste);
        ExigirAbierta(s);
        var unidades = await HospitalizacionCamas.UnidadesAsync(db, s.SucursalId, ct);
        if (unidadLocationId is Guid u) unidades = unidades.Where(x => x.Id == u).ToList();
        var politica = await politicas.GetAsync(s.SucursalId, ct);
        var evaluadas = await EvaluarAsync(db, unidades, s, s.AislamientoRequerido, politica, politica.PermitirContingencia, ct);
        return evaluadas.OrderByDescending(x => x.Resultado.Compatible).ThenByDescending(x => x.Resultado.Puntaje)
            .Select(x => new CamaPropuestaDto(EpisodiosDb.ToDto(x.Cama.Cama), x.Cama.Habitacion?.Nombre, x.Cama.Unidad.Nombre, x.Resultado.Compatible,
                x.Resultado.Motivos, x.Resultado.Puntaje)).ToList();
    }

    private static async Task<List<(CamaUbicada Cama, CompatibilidadResultado Resultado)>> EvaluarAsync(IApplicationDbContext db, IReadOnlyCollection<Location> unidades,
        SolicitudIngreso s, LocationAislamiento? aislamiento, HospitalizacionPolicyDto politica, bool permitirContingencia, CancellationToken ct)
    {
        var camas = await HospitalizacionCamas.CamasAsync(db, unidades, ct);
        var usos = await HospitalizacionCamas.UsosAsync(db, camas.Select(c => c.Cama.Id).ToList(), ct);
        // El sexo actual del paciente, que es el que vuelve a validar la 8.1; el de la solicitud es una copia.
        var sexo = await db.Pacientes.AsNoTracking().Where(p => p.Id == s.PacienteId).Select(p => p.Sexo).FirstOrDefaultAsync(ct);
        return HospitalizacionCamas.Evaluar(camas, usos, new RequisitosCama(aislamiento, sexo, s.RequiereMonitoreo, permitirContingencia),
            s.UnidadSolicitadaId, s.EpisodioId, politica.MaxContingenciaPorUnidad);
    }

    /// <summary>
    /// Bloquea lo que decide la cama y la vuelve a evaluar con los datos ya confirmados por los demas. Sin esto, dos pacientes
    /// podrian quedar juntos en una habitacion que solo era compatible para cada uno por separado.
    /// </summary>
    private async Task<CamaUbicada> CamaValidadaAsync(IApplicationDbContext db, SolicitudIngreso s, Guid camaId, LocationAislamiento? aislamiento,
        HospitalizacionPolicyDto politica, bool permitirContingencia, Guid? camaAnteriorId, CancellationToken ct)
    {
        var unidades = await HospitalizacionCamas.UnidadesAsync(db, s.SucursalId, ct);
        var cama = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == camaId && l.Nivel == LocationNivel.Cama && l.Activo, ct)
            ?? throw new InvalidOperationException("La cama no existe o esta inactiva.");
        var unidadId = (await EpisodiosDb.UnidadDeAsync(db, cama, ct))?.Id;
        var unidad = unidades.FirstOrDefault(u => u.Id == unidadId) ?? throw new InvalidOperationException("La cama no es de una unidad de hospitalizacion de esta sede.");
        if (cama.EsContingencia) await SolicitudesDb.BloquearNodoAsync(db, unidad.Id, s.TenantId, ct);
        var anterior = camaAnteriorId is Guid a ? await db.Locations.AsNoTracking().Where(l => l.Id == a).Select(l => l.ParentId).FirstOrDefaultAsync(ct) : null;
        foreach (var padre in new[] { cama.ParentId, anterior }.OfType<Guid>().Distinct().Order())
            await SolicitudesDb.BloquearNodoAsync(db, padre, s.TenantId, ct);

        var (ubicada, resultado) = (await EvaluarAsync(db, [unidad], s, aislamiento, politica, permitirContingencia, ct)).First(x => x.Cama.Cama.Id == camaId);
        if (!resultado.Compatible)
            throw new InvalidOperationException($"La cama {cama.Codigo ?? cama.Nombre} no es compatible. {string.Join(" ", resultado.Motivos)}");
        return ubicada;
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
            var cama = await CamaValidadaAsync(db, s, cmd.CamaLocationId, s.AislamientoRequerido, politica, politica.PermitirContingencia, null, ct);
            if (cama.Cama.EsContingencia && !cmd.ForzarContingencia) throw new InvalidOperationException(MsgContingenciaSinConfirmar);

            await ubicaciones.ReservarAsync(db, new ReservarUbicacionCmd(s.EpisodioId, cama.Cama.Id, nota), ct);
            if (s.AislamientoRequerido is not null && politica.AislamientoBloqueaHermanas)
                await HospitalizacionCamas.BloquearVecinasAsync(db, locations, cama, s.EpisodioId, HospitalizacionCamas.OrigenAsignar, ct);

            s.Estado = SolicitudEstado.CamaAsignada;
            s.CamaAsignadaId = cama.Cama.Id;
            s.CamaAsignadaEn = clock.GetUtcNow();
            s.CamaAsignadaPorUsuarioId = tenant.UserId;
            await alertas.CerrarPorEpisodioAsync(db, s.EpisodioId, AlertaModulo.Hospitalizacion, [HospitalizacionAlertaTipos.SolicitudSinCama], "Cama asignada", ct);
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
            audit.Auditar(db, tenant, "hospitalizacion.liberar_reserva", nameof(SolicitudIngreso), s.Id,
                new { Estado = nameof(SolicitudEstado.CamaAsignada), CamaLocationId = cama }, new { Estado = s.Estado.ToString() }, s.TenantId, texto);
            await db.SaveChangesAsync(ct);
            return await DtoAsync(db, s, permisos, ct);
        }, ct);
    }

    private async Task SoltarReservaAsync(IApplicationDbContext db, SolicitudIngreso s, string motivo, CancellationToken ct)
    {
        await ubicaciones.CancelarReservaAsync(db, new CancelarReservaCmd(s.EpisodioId, motivo), ct);
        await HospitalizacionCamas.LevantarVecinasAsync(db, locations, s.EpisodioId, "Reserva liberada", HospitalizacionCamas.OrigenLiberar, ct);
        s.CamaAsignadaId = null;
        s.CamaAsignadaEn = null;
        s.CamaAsignadaPorUsuarioId = null;
    }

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
            if (!politica.HabilitadoProduccion && !politica.PermitirIngresoDirectoSinSolicitud) throw new InvalidOperationException(MsgSedeNoHabilitada);
            await ValidarProfesionalAsync(db, cmd.MedicoTratanteProfesionalId, "El medico tratante", ct);
            if (cmd.EnfermeraJefeProfesionalId is Guid jefe) await ValidarProfesionalAsync(db, jefe, "La enfermera jefe", ct);

            var camaId = cmd.CamaLocationId ?? s.CamaAsignadaId ?? throw new InvalidOperationException("Elige la cama del paciente.");
            var reservada = s.CamaAsignadaId;
            var cama = await CamaValidadaAsync(db, s, camaId, cmd.AislamientoRequerido, politica, politica.PermitirContingencia || camaId == reservada, reservada, ct);
            if (cama.Cama.EsContingencia && camaId != reservada) throw new InvalidOperationException(MsgContingenciaSinReserva);
            if (reservada is not null && reservada != camaId) await SoltarReservaAsync(db, s, "Ingreso en otra cama", ct);

            // La 8.1 lee el aislamiento del episodio al ubicarlo.
            await episodios.ActualizarDatosExtraAsync(db, new ActualizarDatosExtraCmd(s.EpisodioId,
                JsonSerializer.Serialize(new { aislamiento = cmd.AislamientoRequerido?.ToString(), servicioTratante = datos.Servicio })), ct);
            var ubicacion = await ubicaciones.OcuparAsync(db, new OcuparUbicacionCmd(s.EpisodioId, camaId, UbicacionMotivo.Ingreso, llegadaMotivo, cmd.LlegadaEn), ct);
            await AislarAsync(db, cama, s.EpisodioId, cmd.AislamientoRequerido, politica.AislamientoBloqueaHermanas, ct);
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
            await alertas.CerrarPorEpisodioAsync(db, s.EpisodioId, AlertaModulo.Hospitalizacion, [HospitalizacionAlertaTipos.SolicitudSinCama], "Paciente ingresado", ct);
            if (cama.Cama.EsContingencia)
                await alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.ContingenciaActiva, AlertaSeveridad.Advertencia,
                    "Paciente en un espacio de contingencia", $"Ocupa {cama.Cama.Codigo ?? cama.Cama.Nombre}; debe pasar a una cama habilitada.", s.EpisodioId, s.PacienteId,
                    cama.Unidad.Id, null, null, null, null, null), ct);
            audit.Auditar(db, tenant, "hospitalizacion.ingresar", nameof(SolicitudIngreso), s.Id, new { Estado = antes.ToString(), CamaReservadaId = reservada },
                new { Estado = s.Estado.ToString(), s.EpisodioId, CamaLocationId = camaId, s.IngresadaEn, Aislamiento = cmd.AislamientoRequerido?.ToString(),
                    CerroUrgencias = urgenciasAbierta }, tenantId, llegadaMotivo);
            await EpisodiosDb.GuardarAsync(db, ct, "El paciente ya fue ingresado. Actualiza la pantalla.");
            return s.EpisodioId;
        }, ct);
    }

    /// <summary>
    /// Con el paciente en la cama, la cama pasa a Aislamiento y las vecinas quedan bloqueadas debiendo limpieza: al
    /// levantarlas ya no basta con liberarlas. Si el ingreso quito el aislamiento pedido, se sueltan.
    /// </summary>
    private async Task AislarAsync(IApplicationDbContext db, CamaUbicada cama, Guid episodioId, LocationAislamiento? aislamiento, bool bloquearVecinas, CancellationToken ct)
    {
        if (aislamiento is null)
        {
            await HospitalizacionCamas.LevantarVecinasAsync(db, locations, episodioId, "Ingreso sin aislamiento", HospitalizacionCamas.OrigenIngresar, ct);
            return;
        }
        await locations.CambiarEstadoAsync(db, new CambiarEstadoLocationCmd(cama.Cama.Id, LocationEstado.Aislamiento, $"Aislamiento {CamaCompatibilidad.NombreAislamiento(aislamiento.Value)}"),
            new LocationOperacionContexto(false, false, HospitalizacionCamas.OrigenIngresar), ct);
        if (!bloquearVecinas) return;
        await HospitalizacionCamas.BloquearVecinasAsync(db, locations, cama, episodioId, HospitalizacionCamas.OrigenIngresar, ct);
        foreach (var b in await db.LocationBloqueos.Where(b => b.EpisodioOrigenId == episodioId && b.Tipo == LocationBloqueoTipo.AislamientoVecino && b.Hasta == null).ToListAsync(ct))
            b.RequiereLimpieza = true;
        await db.SaveChangesAsync(ct);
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
