using System.Text.Json;
using Visal.Application.Episodios;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 ola 5 (doc 3 seccion 7, doc 4 seccion 5.5): cola de limpieza por cama, verificacion y suspension.</summary>
public sealed class TareaLimpiezaServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    /// <summary>Solo el permiso de la cola, como el rol de servicios generales.</summary>
    private static readonly HospitalizacionPermisos SoloLimpieza = new(false, false, false, false, false, false, false, false, false, false, false, false, false,
        false, false, false, false, false, false, false, false, Limpieza: true);

    /// <summary>Enfermeria de piso: solo ver e ingresar (O1 del veredicto de la ola 5).</summary>
    private static readonly HospitalizacionPermisos Enfermeria = new(false, false, false, Ver: true, Ingresar: true);

    private static readonly Guid OtroUsuario = Guid.NewGuid();

    private const string Listas = """{"Rutinaria":[{"clave":"sabanas","etiqueta":"Cambio de sabanas","obligatorio":true},{"clave":"piso","etiqueta":"Piso","obligatorio":false}]}""";

    private static Task<H> CrearAsync(bool verificar = false) =>
        H.CrearAsync(p => (p.LimpiezaChecklistJson, p.LimpiezaRequiereVerificacionEnfermeria) = (Listas, verificar));

    private static async Task<TareaLimpiezaDto> FilaAsync(H h, string cama) =>
        Assert.Single((await h.Limpieza.ListarColaAsync(h.Suc.Id, null, true, SoloLimpieza)).Filas, f => f.Cama == cama);

    [Fact]
    public async Task La_cama_que_deja_un_paciente_entra_a_la_cola_sin_datos_del_paciente_y_al_terminar_queda_disponible()
    {
        var h = await CrearAsync();
        var ep = await h.IngresadoAsync("5001", "101A");
        await h.Estancia.TrasladarAsync(new TrasladarCmd(ep, h.Camas["102A"], UbicacionMotivo.CambioCama, "Cambio por ruido", false), H.Todo);
        h.Avanzar(TimeSpan.FromMinutes(5));
        await h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), H.Todo);

        var cola = await h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, SoloLimpieza);
        var f = Assert.Single(cola.Filas);
        Assert.Equal(("101A", (Guid?)null, TareaLimpiezaEstado.Pendiente, TareaLimpiezaTipo.Rutinaria, 1), (f.Cama, f.Id, f.Estado, f.Tipo, cola.Pendientes));
        // Nunca paciente, numero de episodio ni diagnostico.
        var json = JsonSerializer.Serialize(cola);
        var e = h.K.Episodio(ep);
        Assert.DoesNotContain(e.Numero, json);
        Assert.DoesNotContain("Neumonia", json);
        Assert.DoesNotContain("PACIENTE", json, StringComparison.OrdinalIgnoreCase);

        var yo = h.K.Tenant.UserId!.Value;
        f = await h.Limpieza.TomarAsync(h.Camas["101A"], SoloLimpieza);
        Assert.Equal(h.K.Tenant.UserId, f.OperarioId);
        Assert.Equal("Ya tomaste esta limpieza.", await ErrorAsync(() => h.Limpieza.TomarAsync(h.Camas["101A"], SoloLimpieza)));
        h.ComoUsuario(OtroUsuario);
        Assert.Contains("ya la tomo otra persona", await ErrorAsync(() => h.Limpieza.IniciarAsync(h.Camas["101A"], SoloLimpieza)));
        h.ComoUsuario(yo);

        await h.Limpieza.IniciarAsync(h.Camas["101A"], SoloLimpieza);
        Assert.Equal("Falta marcar: Cambio de sabanas.", await ErrorAsync(() => h.Limpieza.TerminarAsync(new(h.Camas["101A"], ["piso"], null), SoloLimpieza)));
        h.Avanzar(TimeSpan.FromMinutes(20));
        var t = await h.Limpieza.TerminarAsync(new(h.Camas["101A"], ["sabanas", "piso", "inventada"], "Todo bien"), SoloLimpieza);

        Assert.Equal((TareaLimpiezaEstado.Terminada, false), (t.Estado, t.EsperaVerificacion));
        Assert.Equal(LocationEstado.Disponible, h.Estado("101A"));
        Assert.Equal(1, h.K.Auditorias("hospitalizacion.limpieza_terminar"));
        cola = await h.Limpieza.ListarColaAsync(h.Suc.Id, null, true, SoloLimpieza);
        // El tiempo corre desde que la cama entro a limpieza (al recibir el traslado).
        Assert.Equal((0, 1, 20), (cola.Pendientes, cola.TerminadasHoy, cola.P75HoyMin));
        Assert.Empty((await h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, SoloLimpieza)).Filas);
    }

    [Fact]
    public async Task Con_verificacion_la_cama_espera_a_enfermeria_y_la_verifica_otra_persona()
    {
        var h = await CrearAsync(verificar: true);
        h.EnLimpieza("103");
        await h.Limpieza.TerminarAsync(new(h.Camas["103"], ["sabanas"], null), SoloLimpieza);

        Assert.Equal(LocationEstado.Limpieza, h.Estado("103"));
        var f = await FilaAsync(h, "103");
        Assert.True(f.EsperaVerificacion);
        Assert.Contains("falta que enfermeria la verifique", await ErrorAsync(() => h.Limpieza.TomarAsync(h.Camas["103"], SoloLimpieza)));
        Assert.Contains("Verificar una limpieza", await ErrorAsync(() => h.Limpieza.VerificarAsync(f.Id!.Value, SoloLimpieza)));
        Assert.Contains("persona distinta", await ErrorAsync(() => h.Limpieza.VerificarAsync(f.Id!.Value, H.Todo)));
        // El trabajador no la vuelve a meter en la cola mientras espera.
        await h.VencerAsync();
        Assert.Single((await h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, SoloLimpieza)).Filas);

        h.ComoUsuario(OtroUsuario);
        // O1: enfermeria con solo hospitalizacion.ingresar lee la cola y verifica, pero no la opera.
        var fila = Assert.Single((await h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, Enfermeria)).Filas);
        Assert.True(fila.EsperaVerificacion);
        Assert.NotEmpty(await h.Limpieza.ListarUnidadesAsync(h.Suc.Id, Enfermeria));
        Assert.Contains("Operar la cola", await ErrorAsync(() => h.Limpieza.TomarAsync(h.Camas["103"], Enfermeria)));
        var v = await h.Limpieza.VerificarAsync(f.Id!.Value, Enfermeria);

        Assert.Equal(TareaLimpiezaEstado.Verificada, v.Estado);
        Assert.Equal(LocationEstado.Disponible, h.Estado("103"));
    }

    [Fact]
    public async Task Sin_permiso_no_ve_la_cola_y_suspender_exige_bloquear_ubicaciones()
    {
        var h = await CrearAsync();
        h.EnLimpieza("102B");
        var nada = new HospitalizacionPermisos(true, false, false, false, false, false, false, false, false, false, false, false, false,
            false, false, false, false, false, false, false, false);

        Assert.Contains("hospitalizacion.limpieza", await ErrorAsync(() => h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, nada)));
        Assert.Contains("ubicaciones.bloquear", await ErrorAsync(() => h.Limpieza.CancelarAsync(new(h.Camas["102B"], LocationEstado.Mantenimiento, "Fuga de agua"), SoloLimpieza)));
        Assert.Contains("mantenimiento o bloquearla",
            await ErrorAsync(() => h.Limpieza.CancelarAsync(new(h.Camas["102B"], LocationEstado.Disponible, "x"), H.Todo)));

        await h.Limpieza.TomarAsync(h.Camas["102B"], SoloLimpieza);
        await h.Limpieza.CancelarAsync(new(h.Camas["102B"], LocationEstado.Mantenimiento, "Fuga de agua en el bano"), H.Todo);

        Assert.Equal(LocationEstado.Mantenimiento, h.Estado("102B"));
        Assert.Equal(TareaLimpiezaEstado.Cancelada, h.Leer(db => db.TareasLimpieza.Single()).Estado);
        Assert.Empty((await h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, SoloLimpieza)).Filas);
        Assert.Equal(TareaLimpiezaService.MsgNoEnLimpieza, await ErrorAsync(() => h.Limpieza.TomarAsync(h.Camas["102B"], SoloLimpieza)));
    }

    [Fact]
    public async Task La_cola_incluye_los_boxes_de_urgencias_en_limpieza_y_no_esperan_verificacion()
    {
        var h = await CrearAsync(verificar: true);
        var (_, box) = await h.EnAtencionUrgenciasAsync();
        var codigo = h.K.Location(box).Codigo!;
        h.Editar(db => db.Locations.Where(l => l.Codigo != null && l.Codigo.StartsWith("B") && l.Id != box && l.Nivel == LocationNivel.Box).ToList()
            .ForEach(l => (l.Estado, l.EstadoDesde) = (LocationEstado.Limpieza, h.K.Clock.GetUtcNow())));

        var unidades = await h.Limpieza.ListarUnidadesAsync(h.Suc.Id, SoloLimpieza);
        Assert.Contains(unidades, u => u.Servicio == LocationServicio.Urgencias);
        var filas = (await h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, SoloLimpieza)).Filas;
        var f = Assert.Single(filas);
        Assert.NotEqual(codigo, f.Cama);
        Assert.Equal(unidades.Single(u => u.Servicio == LocationServicio.Urgencias).Id, f.UnidadId);

        // La lista de la sede aplica tambien a los boxes.
        await h.Limpieza.TerminarAsync(new(f.LocationId, ["sabanas"], null), SoloLimpieza);
        Assert.Equal(LocationEstado.Disponible, h.K.Location(f.LocationId).Estado);
    }

    [Fact]
    public async Task El_trabajador_crea_la_tarea_avisa_si_se_demora_y_cancela_la_de_una_cama_que_salio_por_otra_via()
    {
        var h = await CrearAsync();
        h.EnLimpieza("101A", "101B");

        await h.VencerAsync();
        Assert.Equal(2, h.Leer(db => db.TareasLimpieza.Count(t => t.Estado == TareaLimpiezaEstado.Pendiente)));
        Assert.All((await h.Limpieza.ListarColaAsync(h.Suc.Id, null, false, SoloLimpieza)).Filas, f => Assert.NotNull(f.Id));

        h.Avanzar(TimeSpan.FromMinutes(121));
        var r = await h.VencerAsync();
        Assert.Equal(0, r.PasosConError);
        Assert.Equal(2, h.Alertas(HospitalizacionAlertaTipos.LimpiezaDemorada).Count);
        Assert.Equal(0, (await h.VencerAsync()).AlertasCreadas);
        Assert.All(h.Alertas(HospitalizacionAlertaTipos.LimpiezaDemorada), a => Assert.Null(a.EpisodioId));

        await h.Limpieza.TerminarAsync(new(h.Camas["101A"], ["sabanas"], null), SoloLimpieza);
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.LimpiezaDemorada));

        // Alguien con permiso salta la limpieza desde el mapa: la tarea abierta se cancela en la siguiente pasada.
        await h.K.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(h.Camas["101B"], LocationEstado.Disponible, "Limpia, revisada"),
            new LocationOperacionContexto(true, true));
        await h.VencerAsync();
        Assert.Equal(TareaLimpiezaEstado.Cancelada, h.Leer(db => db.TareasLimpieza.Single(t => t.LocationId == h.Camas["101B"])).Estado);
    }

    [Fact]
    public async Task El_aislamiento_del_ultimo_paciente_pide_limpieza_terminal_y_el_mapa_la_muestra()
    {
        var h = await CrearAsync();
        h.DeContacto("101A", "102A");
        var ep = await h.IngresadoAsync("5002", "101A", LocationAislamiento.Contacto);
        await h.Estancia.TrasladarAsync(new TrasladarCmd(ep, h.Camas["102A"], UbicacionMotivo.CambioCama, "Cambio por ruido", false), H.Todo);
        await h.Estancia.ConfirmarRecepcionAsync(new RecibirTrasladoCmd(ep), H.Todo);

        // La cama del aislado y su vecina bloqueada piden limpieza terminal.
        Assert.Equal((TareaLimpiezaTipo.TerminalAislamiento, TareaLimpiezaTipo.TerminalAislamiento), ((await FilaAsync(h, "101A")).Tipo, (await FilaAsync(h, "101B")).Tipo));
        var cama = (await h.Tablero.GetMapaAsync(h.Unidad, H.Todo)).Habitaciones.SelectMany(x => x.Camas).Single(c => c.Cama.Codigo == "101A");
        Assert.Equal(new CamaLimpiezaDto(TareaLimpiezaTipo.TerminalAislamiento, null, null, false), cama.Limpieza);
    }

    [Fact]
    public async Task O3_la_tarea_abierta_de_un_paso_anterior_por_limpieza_no_se_reusa()
    {
        var h = await CrearAsync();
        h.EnLimpieza("103");
        await h.Limpieza.TomarAsync(h.Camas["103"], SoloLimpieza);
        // Urgencias (o quien salta la limpieza) deja la cama disponible sin pasar por la cola y el worker no alcanza a correr.
        h.Avanzar(TimeSpan.FromHours(3));
        h.EnLimpieza("103");

        var f = await FilaAsync(h, "103");
        Assert.Equal((TareaLimpiezaEstado.Pendiente, (Guid?)null, h.K.Clock.GetUtcNow()), (f.Estado, f.OperarioId, f.SolicitadaEn));

        var t = await h.Limpieza.TomarAsync(h.Camas["103"], SoloLimpieza);

        Assert.Equal(h.K.Clock.GetUtcNow(), t.SolicitadaEn);
        var tareas = h.Leer(db => db.TareasLimpieza.OrderBy(x => x.SolicitadaEn).ToList());
        Assert.Equal([TareaLimpiezaEstado.Cancelada, TareaLimpiezaEstado.Pendiente], tareas.Select(x => x.Estado));
        Assert.Equal("La cama salio de limpieza por otra via", tareas[0].CanceladaMotivo);
    }

    [Fact]
    public async Task Dos_operarios_no_terminan_la_misma_cama()
    {
        var h = await CrearAsync();
        h.EnLimpieza("103");
        await h.Limpieza.TerminarAsync(new(h.Camas["103"], ["sabanas"], null), SoloLimpieza);
        h.ComoUsuario(OtroUsuario);

        Assert.Equal(TareaLimpiezaService.MsgNoEnLimpieza, await ErrorAsync(() => h.Limpieza.TerminarAsync(new(h.Camas["103"], ["sabanas"], null), SoloLimpieza)));
        Assert.Equal(1, h.Leer(db => db.TareasLimpieza.Count()));
    }

    [Fact]
    public async Task El_registro_tardio_exige_hora_en_la_ventana_y_motivo()
    {
        var h = await CrearAsync();
        h.EnLimpieza("103");
        h.Avanzar(TimeSpan.FromMinutes(40));
        var antes = h.K.Clock.GetUtcNow().AddMinutes(-60);

        Assert.Contains("entre la entrada a limpieza y ahora",
            await ErrorAsync(() => h.Limpieza.TerminarAsync(new(h.Camas["103"], ["sabanas"], null, antes, "Se me olvido"), SoloLimpieza)));
        Assert.Equal("Escribe por que se registra tarde.",
            await ErrorAsync(() => h.Limpieza.TerminarAsync(new(h.Camas["103"], ["sabanas"], null, h.K.Clock.GetUtcNow().AddMinutes(-10)), SoloLimpieza)));

        var t = await h.Limpieza.TerminarAsync(new(h.Camas["103"], ["sabanas"], null, h.K.Clock.GetUtcNow().AddMinutes(-10), "Sin senal en el piso"), SoloLimpieza);
        Assert.Equal(h.K.Clock.GetUtcNow().AddMinutes(-10), t.TerminadaEn);
    }
}
