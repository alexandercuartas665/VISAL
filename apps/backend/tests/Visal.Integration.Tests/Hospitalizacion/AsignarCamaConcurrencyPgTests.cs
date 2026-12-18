using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 3 sobre Postgres 16 real: HOS-CA-01 (dos usuarios y una sola cama), las carreras que una cama por si sola no
/// ve (habitacion, contingencia, paciente, urgencias) y la reversion completa del ingreso si falla un paso.
/// </summary>
public sealed class AsignarCamaConcurrencyPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private const int Vueltas = 5;
    private static readonly HospitalizacionPermisos Todo = new(true, true, false, true, true, true, true, true, true, true);

    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private sealed record Montaje(EpisodiosPgFixture.Servicios S, UrgenciasEpisodioService Urgencias, SolicitudIngresoService Solicitudes,
        Guid Sucursal, Guid Unidad, Guid UnidadUrgencias, IReadOnlyList<Guid> Boxes, IReadOnlyList<Guid> Pacientes, Guid Medico);

    private async Task<Montaje> MontarAsync(int pacientes)
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, urgencias, boxes, pac) = await fx.SembrarAsync(s, pacientes);
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var actual = new UsuarioTenantActual(s.Factory, tenant);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, actual, new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
        var alertas = new AlertaClinicaService(s.Factory, tenant, audit, TimeProvider.System);
        var cierre = new SolicitudIngresoCierre(tenant, audit, TimeProvider.System, s.Episodios, s.Locations, alertas);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, TimeProvider.System, s.Episodios, s.Ubicaciones, s.Consecutivos, alertas,
            new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion), cierreHooks: [cierre]);
        var politicas = new HospitalizacionPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, TimeProvider.System, aprobacion, actual);
        var solicitudes = new SolicitudIngresoService(s.Factory, tenant, audit, TimeProvider.System, s.Episodios, s.Ubicaciones, s.Locations, alertas, politicas, urg, cierre);

        var sede = await s.Locations.AsegurarSedeAsync(suc);
        var unidad = (await s.Locations.GuardarAsync(new GuardarLocationCmd(null, sede, LocationNivel.Unidad, "Piso 1", "HOS", null, LocationServicio.Hospitalizacion, null, null, null, false, 2))).Id;
        var medico = new Profesional { TenantId = s.TenantId, NumeroDocumento = "PGH" + Guid.NewGuid().ToString("N")[..6], NombreCompleto = "MEDICO PG" };
        await using (var c = fx.NewContext(s.TenantId))
        {
            c.Profesionales.Add(medico);
            c.HospitalizacionPolicies.Add(new HospitalizacionPolicy { TenantId = s.TenantId, SucursalId = suc, HabilitadoProduccion = true, MaxContingenciaPorUnidad = 1 });
            await c.SaveChangesAsync();
        }
        return new Montaje(s, urg, solicitudes, suc, unidad, urgencias, boxes, pac, medico.Id);
    }

    private static async Task<(Guid A, Guid B)> HabitacionDobleAsync(Montaje m, string codigo)
    {
        var hab = (await m.S.Locations.GuardarAsync(new GuardarLocationCmd(null, m.Unidad, LocationNivel.Habitacion, codigo, "H" + codigo, null, null, null, null, null, false, 1))).Id;
        return (await CamaAsync(m, hab, codigo + "A", aislamiento: LocationAislamiento.Contacto), await CamaAsync(m, hab, codigo + "B"));
    }

    private static async Task<Guid> CamaAsync(Montaje m, Guid padre, string codigo, bool contingencia = false, LocationAislamiento? aislamiento = null) =>
        (await m.S.Locations.GuardarAsync(new GuardarLocationCmd(null, padre, LocationNivel.Cama, codigo, codigo, null, null, aislamiento, null, null, contingencia, 1))).Id;

    private static CrearSolicitudCmd Cmd(Montaje m, Guid paciente, Guid? urgencias = null, LocationAislamiento? aislamiento = null) =>
        new(paciente, m.Sucursal, urgencias is null ? SolicitudOrigen.Programado : SolicitudOrigen.Urgencias, urgencias, null, SolicitudPrioridad.Normal, "Medicina Interna",
            null, aislamiento, false, null, null, null, m.Medico);

    private static async Task<Guid> PedirAsync(Montaje m, int paciente, LocationAislamiento? aislamiento = null) =>
        (await m.Solicitudes.CrearAsync(Cmd(m, m.Pacientes[paciente], aislamiento: aislamiento), Todo)).Id;

    private static IngresarCmd Ingreso(Montaje m, Guid solicitud, Guid? cama) =>
        new(solicitud, cama, null, "Medicina Interna", m.Medico, null, null, null, null, null, false, false, null, null, null, null, null, null, null);

    private async Task<Guid> EnAtencionAsync(Montaje m, Guid paciente, Guid box)
    {
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, m.Sucursal, m.UnidadUrgencias, paciente, false, null, "Dolor abdominal",
            MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null))).Episodio.Id;
        await m.Urgencias.UbicarAsync(new UbicarCmd(ep, box, null));
        await m.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        return ep;
    }

    /// <summary>Lanza las acciones a la vez; exactamente una termina y las demas fallan con un mensaje para el usuario.</summary>
    private static async Task<int> GanaUnaAsync(params Func<Task>[] acciones)
    {
        var r = await Task.WhenAll(acciones.Select(a => Task.Run(async () =>
        {
            try { await a(); return (Exception?)null; }
            catch (Exception ex) { return ex; }
        })));
        Assert.All(r.OfType<Exception>(), ex => Assert.IsType<InvalidOperationException>(ex));
        Assert.Single(r, x => x is null);
        return Array.FindIndex(r, x => x is null);
    }

    [Fact]
    public async Task HOS_CA_01_dos_usuarios_reservan_la_misma_cama_y_gana_uno()
    {
        var m = await MontarAsync(Vueltas * 2);
        for (var i = 0; i < Vueltas; i++)
        {
            var (cama, _) = await HabitacionDobleAsync(m, "10" + i);
            var (a, b) = (await PedirAsync(m, i * 2), await PedirAsync(m, i * 2 + 1));

            await GanaUnaAsync(() => m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(a, cama), Todo), () => m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(b, cama), Todo));

            await using var c = fx.NewContext(m.S.TenantId);
            Assert.Equal(1, await c.EpisodioUbicaciones.CountAsync(u => u.LocationId == cama && u.Hasta == null));
            var estados = await c.SolicitudesIngreso.Where(s => s.Id == a || s.Id == b).Select(s => s.Estado).ToListAsync();
            Assert.Equal([SolicitudEstado.Pendiente, SolicitudEstado.CamaAsignada], estados.Order());
        }
    }

    [Fact]
    public async Task Un_aislado_y_otro_paciente_no_quedan_juntos_en_la_habitacion()
    {
        var m = await MontarAsync(Vueltas * 2);
        for (var i = 0; i < Vueltas; i++)
        {
            var (camaA, camaB) = await HabitacionDobleAsync(m, "20" + i);
            var aislado = await PedirAsync(m, i * 2, LocationAislamiento.Contacto);
            var comun = await PedirAsync(m, i * 2 + 1);

            await GanaUnaAsync(() => m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(aislado, camaA), Todo),
                () => m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(comun, camaB), Todo));
        }
    }

    [Fact]
    public async Task Dos_reservas_a_la_vez_no_pasan_el_maximo_de_contingencia()
    {
        var m = await MontarAsync(2);
        var (c1, c2) = (await CamaAsync(m, m.Unidad, "CT1", true), await CamaAsync(m, m.Unidad, "CT2", true));
        var (a, b) = (await PedirAsync(m, 0), await PedirAsync(m, 1));

        await GanaUnaAsync(() => m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(a, c1, null, true), Todo), () => m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(b, c2, null, true), Todo));
    }

    [Fact]
    public async Task Dos_solicitudes_a_la_vez_del_mismo_paciente_dejan_una()
    {
        var m = await MontarAsync(Vueltas);
        foreach (var p in m.Pacientes)
        {
            await GanaUnaAsync(() => m.Solicitudes.CrearAsync(Cmd(m, p), Todo), () => m.Solicitudes.CrearAsync(Cmd(m, p), Todo));
            await using var c = fx.NewContext(m.S.TenantId);
            Assert.Equal((1, 1), (await c.SolicitudesIngreso.CountAsync(s => s.PacienteId == p), await c.Episodios.CountAsync(e => e.PacienteId == p)));
        }
    }

    [Fact]
    public async Task El_egreso_de_urgencias_y_el_ingreso_a_la_cama_a_la_vez_no_se_pisan()
    {
        var m = await MontarAsync(Vueltas);
        for (var i = 0; i < Vueltas; i++)
        {
            var (cama, _) = await HabitacionDobleAsync(m, "30" + i);
            var ep = await EnAtencionAsync(m, m.Pacientes[i], m.Boxes[0]);
            var s = (await m.Solicitudes.CrearAsync(Cmd(m, m.Pacientes[i], ep), Todo)).Id;
            await m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(s, cama), Todo);

            var gana = await GanaUnaAsync(() => m.Solicitudes.IngresarAsync(Ingreso(m, s, null), Todo),
                () => m.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.Fuga, null, null, null, false, null, null), true, false, false));

            await using var c = fx.NewContext(m.S.TenantId);
            var urg = await c.Episodios.FirstAsync(e => e.Id == ep);
            var sol = await c.SolicitudesIngreso.FirstAsync(x => x.Id == s);
            var hos = await c.Episodios.FirstAsync(e => e.Id == sol.EpisodioId);
            var estadoCama = (await c.Locations.FirstAsync(l => l.Id == cama)).Estado;
            Assert.Equal(gana == 0
                    ? (EpisodioTipoEgreso.Hospitalizacion, SolicitudEstado.Ingresada, EpisodioEstado.Arrived, LocationEstado.Ocupada)
                    : (EpisodioTipoEgreso.Fuga, SolicitudEstado.Cancelada, EpisodioEstado.Cancelled, LocationEstado.Disponible),
                (urg.TipoEgreso!.Value, sol.Estado, hos.Estado, estadoCama));
            await c.Locations.Where(l => l.Id == m.Boxes[0]).ExecuteUpdateAsync(u => u.SetProperty(l => l.Estado, LocationEstado.Disponible));
        }
    }

    [Fact]
    public async Task Si_falla_un_paso_del_ingreso_no_queda_nada_a_medias()
    {
        var m = await MontarAsync(1);
        var (camaA, camaB) = await HabitacionDobleAsync(m, "401");
        var ep = await EnAtencionAsync(m, m.Pacientes[0], m.Boxes[0]);
        var s = (await m.Solicitudes.CrearAsync(Cmd(m, m.Pacientes[0], ep, LocationAislamiento.Contacto), Todo)).Id;
        // El codigo activo se comprueba al cerrar urgencias: para entonces la cama ya estaba ocupada y la vecina bloqueada.
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            c.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = m.S.TenantId, Codigo = "Ictus", Nombre = "ICTUS" });
            c.CodigosActivacion.Add(new CodigoActivacion { TenantId = m.S.TenantId, EpisodioId = ep, UnidadLocationId = m.UnidadUrgencias, Modulo = AlertaModulo.Urgencias, Tipo = "Ictus",
                ActivadoEn = DateTimeOffset.UtcNow, ActivadoPorUsuarioId = EpisodiosPgFixture.Actor });
            await c.SaveChangesAsync();
        }

        var cmd = Ingreso(m, s, camaA) with { AislamientoRequerido = LocationAislamiento.Contacto };
        Assert.Contains("codigos activos", (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Solicitudes.IngresarAsync(cmd, Todo))).Message);

        await using var v = fx.NewContext(m.S.TenantId);
        Assert.Equal([LocationEstado.Disponible, LocationEstado.Disponible], await v.Locations.Where(l => l.Id == camaA || l.Id == camaB).Select(l => l.Estado).ToListAsync());
        Assert.Equal(0, await v.HospitalizacionIngresos.CountAsync());
        Assert.Equal(0, await v.LocationBloqueos.CountAsync());
        Assert.Equal(SolicitudEstado.Pendiente, (await v.SolicitudesIngreso.FirstAsync(x => x.Id == s)).Estado);
        Assert.Equal(EpisodioEstado.InProgress, (await v.Episodios.FirstAsync(e => e.Id == ep)).Estado);
        Assert.Equal(0, await v.SuperAdminAuditLogs.CountAsync(a => a.TenantId == m.S.TenantId && a.ActionName == "hospitalizacion.ingresar"));

        // Cerrado el codigo, el mismo ingreso pasa.
        await v.CodigosActivacion.ExecuteUpdateAsync(u => u.SetProperty(x => x.CerradoEn, DateTimeOffset.UtcNow));
        await m.Solicitudes.IngresarAsync(cmd, Todo);
        await using var f = fx.NewContext(m.S.TenantId);
        Assert.Equal((LocationEstado.Aislamiento, LocationEstado.Bloqueada, LocationEstado.Limpieza), ((await f.Locations.FirstAsync(l => l.Id == camaA)).Estado,
            (await f.Locations.FirstAsync(l => l.Id == camaB)).Estado, (await f.Locations.FirstAsync(l => l.Id == m.Boxes[0])).Estado));
    }

    [Fact]
    public async Task La_cola_la_lista_y_el_mapa_corren_en_Postgres()
    {
        var m = await MontarAsync(2);
        var (cama, _) = await HabitacionDobleAsync(m, "501");
        var a = await PedirAsync(m, 0);
        await m.Solicitudes.IngresarAsync(Ingreso(m, a, cama), Todo);
        await PedirAsync(m, 1);
        var tenant = new Tenant(m.S.TenantId);
        var audit = new AuditWriter(m.S.Factory.Create());
        var actual = new UsuarioTenantActual(m.S.Factory, tenant);
        var politicas = new HospitalizacionPolicyService(m.S.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, TimeProvider.System,
            new AprobacionClinicaService(m.S.Factory, tenant, actual, new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System), actual);
        var servicio = new HospitalizacionService(m.S.Factory, tenant, audit, TimeProvider.System, m.S.Episodios, politicas);
        var tablero = new HospitalizacionTableroService(m.S.Factory, TimeProvider.System, politicas);

        Assert.Equal(2, (await m.Solicitudes.ListarColaAsync(m.Sucursal, m.Unidad, true, Todo)).Count);
        Assert.Empty(await m.Solicitudes.ListarHuerfanosAsync(new HuerfanosFiltro(m.Sucursal, m.Unidad, DateTimeOffset.UtcNow.AddDays(-1)), Todo));
        Assert.NotEmpty(await m.Solicitudes.ListarProfesionalesAsync(m.Sucursal));
        Assert.Null(await m.Solicitudes.GetPorOrigenAsync(a, Todo));
        var filtro = new HospitalizacionFiltro(m.Sucursal, m.Unidad, [EpisodioEstado.Arrived], "interna", m.Medico, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1), "paciente 0");
        Assert.Equal(1, (await servicio.ListarAsync(filtro, Todo)).Total);
        var mapa = await tablero.GetMapaAsync(m.Unidad, Todo);
        Assert.Equal((1, 2, 50m, 1), (mapa.Contadores.Ocupadas, mapa.Contadores.CapacidadActiva, mapa.Contadores.OcupacionPct, mapa.SolicitudesPendientes.Count));
        Assert.Equal(1, Assert.Single(await tablero.GetResumenSedeAsync(m.Sucursal)).Ocupadas);
    }

    // ---------- Ola 9: historial de estados de cama ----------

    [Fact]
    public async Task El_historial_de_estados_se_escribe_con_su_sede_y_el_backfill_hereda_la_sede_del_arbol()
    {
        var m = await MontarAsync(1);
        var (cama, otra) = await HabitacionDobleAsync(m, "901");
        await m.Solicitudes.IngresarAsync(Ingreso(m, await PedirAsync(m, 0), cama), Todo);

        await using (var c = fx.NewContext(m.S.TenantId))
        {
            var filas = await c.LocationEstadosHistorial.Where(h => h.LocationId == cama).OrderBy(h => h.Desde).ThenBy(h => h.CreatedAt).ToListAsync();
            Assert.Equal((LocationEstado?)null, filas[0].EstadoAnterior);
            Assert.Equal(LocationEstado.Ocupada, filas[^1].EstadoNuevo);
            Assert.All(filas, f => Assert.Equal(m.Sucursal, f.SucursalId));
        }

        // Backfill de la migracion en una transaccion que se deshace: una fila por ubicacion del tenant, con la sede heredada.
        string conexion;
        await using (var c = fx.NewContext(m.S.TenantId)) conexion = c.Database.GetConnectionString()!;
        await using var cn = new Npgsql.NpgsqlConnection(conexion);
        await cn.OpenAsync();
        await using var tx = await cn.BeginTransactionAsync();
        async Task<long> Escalar(string sql)
        {
            await using var cmd = new Npgsql.NpgsqlCommand(sql, cn, tx);
            cmd.Parameters.AddWithValue("t", m.S.TenantId);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }
        await Escalar("DELETE FROM location_estado_historial WHERE tenant_id = @t");
        await using (var b = new Npgsql.NpgsqlCommand(Visal.Infrastructure.Persistence.Migrations.AddLocationEstadoHistorial.BackfillSql, cn, tx))
            await b.ExecuteNonQueryAsync();
        var ubicaciones = await Escalar("SELECT count(*) FROM locations WHERE tenant_id = @t");
        Assert.Equal(ubicaciones, await Escalar("SELECT count(*) FROM location_estado_historial WHERE tenant_id = @t AND estado_anterior IS NULL"));
        Assert.Equal(0, await Escalar("SELECT count(*) FROM location_estado_historial h JOIN locations l ON l.id = h.location_id WHERE h.tenant_id = @t AND l.nivel = 3 AND h.sucursal_id IS NULL"));
        Assert.Equal(1, await Escalar($"SELECT count(*) FROM location_estado_historial WHERE tenant_id = @t AND location_id = '{otra}' AND estado_nuevo = 0"));
        await tx.RollbackAsync();
    }

    // ---------- Ola 4 ----------

    private static readonly HospitalizacionPermisos Estancia4 = Todo with { Trasladar = true, PlanCuidado = true, LevantarAislamiento = true };

    private static (HospitalizacionEstanciaService Estancia, HospitalizacionVencimientosService Vencimientos) Ola4(Montaje m)
    {
        var tenant = new Tenant(m.S.TenantId);
        var audit = new AuditWriter(m.S.Factory.Create());
        var actual = new UsuarioTenantActual(m.S.Factory, tenant);
        var alertas = new AlertaClinicaService(m.S.Factory, tenant, audit, TimeProvider.System);
        var politicas = new HospitalizacionPolicyService(m.S.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, TimeProvider.System,
            new AprobacionClinicaService(m.S.Factory, tenant, actual, new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System), actual);
        return (new HospitalizacionEstanciaService(m.S.Factory, tenant, audit, TimeProvider.System, m.S.Episodios, m.S.Ubicaciones, m.S.Locations, alertas, politicas, m.Urgencias),
            new HospitalizacionVencimientosService(m.S.Factory, tenant, audit, TimeProvider.System, m.S.Ubicaciones, m.S.Locations, alertas, politicas,
                Microsoft.Extensions.Logging.Abstractions.NullLogger<HospitalizacionVencimientosService>.Instance));
    }

    private async Task<(Guid Episodio, Guid Otra)> IngresadoAsync(Montaje m, int paciente, string habitacion)
    {
        var (cama, otra) = await HabitacionDobleAsync(m, habitacion);
        var s = await PedirAsync(m, paciente);
        await m.Solicitudes.IngresarAsync(Ingreso(m, s, cama), Todo);
        await using var c = fx.NewContext(m.S.TenantId);
        return ((await c.SolicitudesIngreso.FirstAsync(x => x.Id == s)).EpisodioId, otra);
    }

    [Fact]
    public async Task HOS_CA_04_recibir_el_traslado_dos_veces_a_la_vez_deja_un_solo_movimiento()
    {
        var m = await MontarAsync(Vueltas);
        var (estancia, _) = Ola4(m);
        for (var i = 0; i < Vueltas; i++)
        {
            var (ep, otra) = await IngresadoAsync(m, i, "60" + i);
            await estancia.TrasladarAsync(new TrasladarCmd(ep, otra, UbicacionMotivo.CambioCama, "Cerca de enfermeria"), Estancia4);

            await GanaUnaAsync(() => estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), Estancia4), () => estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), Estancia4));

            await using var c = fx.NewContext(m.S.TenantId);
            Assert.Equal((2, 1), (await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == ep), await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == ep && u.Hasta == null)));
            Assert.Equal(LocationEstado.Ocupada, (await c.Locations.FirstAsync(l => l.Id == otra)).Estado);
        }
    }

    [Fact]
    public async Task Ingresar_cuando_vence_la_reserva_no_deja_al_paciente_sin_cama()
    {
        var m = await MontarAsync(Vueltas);
        var (_, vencimientos) = Ola4(m);
        for (var i = 0; i < Vueltas; i++)
        {
            var (cama, _) = await HabitacionDobleAsync(m, "70" + i);
            var s = await PedirAsync(m, i);
            await m.Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(s, cama), Todo);
            await using (var c = fx.NewContext(m.S.TenantId))
                await c.SolicitudesIngreso.Where(x => x.Id == s).ExecuteUpdateAsync(u => u.SetProperty(x => x.CamaAsignadaEn, DateTimeOffset.UtcNow.AddHours(-5)));

            Exception? fallo = null;
            var barrido = Task.Run(() => vencimientos.ProcesarUnidadAsync(m.Unidad));
            await Task.WhenAll(barrido, Task.Run(async () =>
            {
                try { await m.Solicitudes.IngresarAsync(Ingreso(m, s, null), Todo); } catch (InvalidOperationException ex) { fallo = ex; }
            }));
            Assert.Equal(0, (await barrido).PasosConError);   // todos los plazos corren en Postgres

            await using var v = fx.NewContext(m.S.TenantId);
            var sol = await v.SolicitudesIngreso.FirstAsync(x => x.Id == s);
            var estado = (await v.Locations.FirstAsync(l => l.Id == cama)).Estado;
            Assert.Equal(fallo is null ? (SolicitudEstado.Ingresada, LocationEstado.Ocupada) : (SolicitudEstado.Pendiente, LocationEstado.Disponible), (sol.Estado, estado));
        }
    }

    [Fact]
    public async Task Anular_el_ingreso_y_trasladar_a_la_vez_no_dejan_camas_ocupadas_sin_episodio()
    {
        var m = await MontarAsync(Vueltas);
        var (estancia, _) = Ola4(m);
        for (var i = 0; i < Vueltas; i++)
        {
            var (ep, otra) = await IngresadoAsync(m, i, "80" + i);
            // Cualquier orden vale: si el traslado llega primero, la anulacion tambien suelta la cama apartada.
            var r = await Task.WhenAll(new Func<Task>[] { () => estancia.AnularIngresoAsync(ep, "Paciente equivocado", Estancia4),
                () => estancia.TrasladarAsync(new TrasladarCmd(ep, otra, UbicacionMotivo.CambioCama, "Cerca de enfermeria"), Estancia4) }.Select(a => Task.Run(async () =>
            {
                try { await a(); return (Exception?)null; } catch (Exception ex) { return ex; }
            })));
            Assert.All(r.OfType<Exception>(), ex => Assert.IsType<InvalidOperationException>(ex));

            await using var c = fx.NewContext(m.S.TenantId);
            var anulado = (await c.Episodios.FirstAsync(e => e.Id == ep)).Estado == EpisodioEstado.Cancelled;
            Assert.Equal(r[0] is null, anulado);
            if (anulado)
            {
                Assert.Equal(0, await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == ep && u.Hasta == null));
                Assert.Equal(LocationEstado.Disponible, (await c.Locations.FirstAsync(l => l.Id == otra)).Estado);
            }
        }
    }

    // ---------- Ola 6 (O8 del veredicto) ----------

    private sealed class SinAviso : IHospitalizacionAltaNotifier
    {
        public Task NotificarAltaAsync(HospitalizacionAltaNotificacion n, CancellationToken ct = default) => Task.CompletedTask;
    }

    private static EgresoHospitalarioService Ola6(Montaje m)
    {
        var tenant = new Tenant(m.S.TenantId);
        var audit = new AuditWriter(m.S.Factory.Create());
        var actual = new UsuarioTenantActual(m.S.Factory, tenant);
        var alertas = new AlertaClinicaService(m.S.Factory, tenant, audit, TimeProvider.System);
        var politicas = new HospitalizacionPolicyService(m.S.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, TimeProvider.System,
            new AprobacionClinicaService(m.S.Factory, tenant, actual, new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System), actual);
        return new EgresoHospitalarioService(m.S.Factory, tenant, audit, TimeProvider.System, m.S.Episodios, m.S.Locations, alertas, politicas,
            new Visal.Application.Tenancy.AutorizacionTokenService(m.S.Factory, tenant, audit, TimeProvider.System), [], new SinAviso(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<EgresoHospitalarioService>.Instance);
    }

    [Fact]
    public async Task Dos_salidas_fisicas_a_la_vez_dejan_un_solo_egreso_y_la_cama_libre_una_vez()
    {
        var m = await MontarAsync(Vueltas);
        var egresos = Ola6(m);
        var todo = Todo with { AltaMedica = true, Egresar = true };
        for (var i = 0; i < Vueltas; i++)
        {
            var (ep, _) = await IngresadoAsync(m, i, "90" + i);
            // Fallece antes de que enfermeria lo reciba: alta de fallecimiento en Arrived y salida con nota (O4).
            await egresos.RegistrarAltaMedicaAsync(new AltaMedicaCmd(ep, m.Medico, null, EpisodioTipoEgreso.Fallecimiento, null, "CA40", "Neumonia", null,
                "CA40", "Neumonia", m.Medico), todo);
            var salida = new SalidaFisicaCmd(ep, Nota: "Fallecio antes de recibirlo en piso");

            await GanaUnaAsync(() => egresos.RegistrarSalidaFisicaAsync(salida, todo), () => egresos.RegistrarSalidaFisicaAsync(salida, todo));

            await using var c = fx.NewContext(m.S.TenantId);
            Assert.Equal(1, await c.EgresosHospitalarios.CountAsync(g => g.EpisodioId == ep && g.SalidaFisicaEn != null));
            Assert.Equal(EpisodioEstado.Finished, (await c.Episodios.FirstAsync(e => e.Id == ep)).Estado);
            var ubicaciones = await c.EpisodioUbicaciones.Where(u => u.EpisodioId == ep).ToListAsync();
            Assert.Equal((1, 0), (ubicaciones.Count, ubicaciones.Count(u => u.Hasta == null)));
            Assert.Equal(1, await c.TareasLimpieza.CountAsync(t => t.LocationId == ubicaciones[0].LocationId));
        }
    }
}
