using Microsoft.Extensions.DependencyInjection;
using Visal.Application;
using Visal.Application.AlertasClinicas;
using Visal.Application.Episodios;
using Visal.Application.Hospitalizacion;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Capa 9 ola 6: egreso en tres hitos, no retorno, UCI y retorno a piso, vigilante y dia-cama (doc 5, ola 6).</summary>
public sealed class EgresoHospitalarioServiceTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static SalidaFisicaCmd Salida(Guid ep) => new(ep);

    // ---------- alta medica ----------

    [Fact]
    public async Task El_alta_exige_lo_de_cada_tipo_de_egreso()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8001", "101A");

        Assert.Contains("diagnostico de egreso", await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep) with { DiagnosticoEgresoCodigo = null }, H.Todo)));
        Assert.Contains("destino", await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep, EpisodioTipoEgreso.Traslado) with { DestinoEgreso = null }, H.Todo)));
        var muerte = await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep, EpisodioTipoEgreso.Fallecimiento), H.Todo));
        Assert.Contains("causa de la muerte", muerte);
        Assert.Contains("certifica", muerte);
        Assert.Contains("alta voluntaria", await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep, EpisodioTipoEgreso.AltaVoluntaria), H.Todo)));
        Assert.Contains("no llevan alta medica", await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep, EpisodioTipoEgreso.Fuga), H.Todo)));
        Assert.Contains("lista de la sede", await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep) with { CondicionEgreso = "Curado" }, H.Todo)));
        Assert.Contains("otra hora", await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep) with { AltaMedicaEn = h.K.Clock.GetUtcNow() }, H.Todo)));
        Assert.Contains(HospitalizacionPermisos.PermAltaMedica, await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo with { AltaMedica = false })));

        var alta = await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        Assert.Equal((h.K.Clock.GetUtcNow(), EpisodioTipoEgreso.AltaMedica, "MEDICO TRATANTE"), (alta.AltaMedicaEn!.Value, alta.TipoEgreso, alta.MedicoAltaNombre));
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task La_lista_de_egreso_se_congela_al_alta_y_sin_lista_activa_el_alta_sigue_con_aviso()
    {
        var h = await H.CrearAsync();
        var sinLista = await h.IngresadoAsync("8002", "101A");
        // Decision del usuario 2026-12-17: sede sin lista activa -> alta con lista vacia y aviso; la salida no se bloquea por la lista.
        var vista = await h.Egresos.GetAsync(sinLista, H.Todo);
        Assert.Null(vista.ListaActiva);
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(sinLista), H.Todo);
        Assert.Empty((await h.Egresos.GetAsync(sinLista, H.Todo)).Egreso!.Checklist);

        h.Lista(1, "educ:Educacion al paciente:1:EducacionPacienteRegistrada", "docs:Documentos entregados:1:DocumentosEntregadosJson", "taxi:Transporte:0");
        var ep = await h.IngresadoAsync("8003", "102A");
        Assert.Equal("Lista de egreso (v1)", (await h.Egresos.GetAsync(ep, H.Todo)).ListaActiva);
        var dto = await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        Assert.Equal(["educ", "docs", "taxi"], dto.Checklist.Select(i => i.Clave));
        Assert.False(dto.ChecklistCompleto);

        // Una version nueva de la lista no cambia la del paciente.
        h.Editar(db => db.EgresoChecklistVersiones.Single().Estado = Visal.Domain.Enums.ProtocoloEstado.Retirado);
        h.Lista(2, "nada:Otro item:1");
        Assert.Equal(3, (await h.Egresos.GetAsync(ep, H.Todo)).Egreso!.Checklist.Count);
    }

    [Fact]
    public async Task La_lista_incompleta_bloquea_la_salida_y_dice_que_falta()
    {
        var h = await H.CrearAsync();
        h.Lista(1, "educ:Educacion al paciente:1:EducacionPacienteRegistrada", "docs:Documentos entregados:1:DocumentosEntregadosJson", "taxi:Transporte:0");
        var ep = await h.IngresadoAsync("8004", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        await h.Egresos.VincularEpicrisisAsync(ep, h.Historia(ep, "EPICRISIS"), H.Todo);

        var faltan = await h.Egresos.ValidarSalidaAsync(ep, H.Todo);
        var linea = Assert.Single(faltan);
        Assert.Contains("Educacion al paciente", linea);
        Assert.Contains("Documentos entregados", linea);
        Assert.DoesNotContain("Transporte", linea);
        Assert.Contains("Educacion al paciente", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo)));
        Assert.Contains("se marca solo", await ErrorAsync(() => h.Egresos.ActualizarChecklistAsync(ep, "docs", true, null, H.Todo)));

        await h.Egresos.ActualizarChecklistAsync(ep, "educ", true, "Se explico la formula", H.Todo);
        // Decision del usuario 2026-12-17: entrega registrada (documento, a quien, hora), sin firma remota.
        var dto = await h.Egresos.RegistrarEntregaDocumentosAsync(ep, [new DocumentoEntregaCmd("Formula medica", "ANA PEREZ", "Hija")], H.Todo);
        Assert.True(dto.ChecklistCompleto);
        var entregado = Assert.Single(dto.Documentos);
        Assert.Equal(("Formula medica", "ANA PEREZ", h.K.Clock.GetUtcNow()), (entregado.Documento, entregado.EntregadoA, entregado.En));
        Assert.Empty(await h.Egresos.ValidarSalidaAsync(ep, H.Todo));
    }

    [Fact]
    public async Task Sin_epicrisis_la_salida_falla_si_la_sede_la_exige_y_pasa_si_no()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8005", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        Assert.Contains("epicrisis", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo)));
        h.CambiarPolitica(p => p.ExigirEpicrisisParaSalida = false);
        var dto = await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo);

        Assert.True(dto.EpicrisisPendiente);
        Assert.Equal("Epicrisis", dto.Pendientes);
    }

    [Fact]
    public async Task La_epicrisis_es_una_historia_epicrisis_cerrada_del_episodio()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8006", "101A");
        var otro = await h.IngresadoAsync("8007", "102A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        Assert.Contains("EPICRISIS cerrada", await ErrorAsync(() => h.Egresos.VincularEpicrisisAsync(ep, h.Historia(ep, "EPICRISIS", cerrada: false), H.Todo)));
        Assert.Contains("EPICRISIS cerrada", await ErrorAsync(() => h.Egresos.VincularEpicrisisAsync(ep, h.Historia(otro, "EPICRISIS"), H.Todo)));
        Assert.Contains("EPICRISIS cerrada", await ErrorAsync(() => h.Egresos.VincularEpicrisisAsync(ep, h.Historia(ep, "EVOLUCION"), H.Todo)));
        var doc = h.Historia(ep, "EPICRISIS");
        Assert.Contains(doc, (await h.Egresos.GetAsync(ep, H.Todo)).Epicrisis.Select(x => x.DocumentoId));
        Assert.Equal(doc, (await h.Egresos.VincularEpicrisisAsync(ep, doc, H.Todo)).EpicrisisDocumentoId);
    }

    // ---------- salida fisica ----------

    [Fact]
    public async Task La_salida_cierra_el_episodio_deja_la_cama_en_limpieza_con_tarea_cierra_alertas_y_llama_los_ganchos()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8010", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        h.Avanzar(TimeSpan.FromHours(7));
        await h.VencerAsync();
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.AltaSinSalida));
        await h.Egresos.VincularEpicrisisAsync(ep, h.Historia(ep, "EPICRISIS"), H.Todo);
        h.GanchoFalla = true;

        var dto = await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { MedioSalida = "Caminando" }, H.Todo);

        var e = h.K.Episodio(ep);
        Assert.Equal((EpisodioEstado.Finished, (EpisodioTipoEgreso?)EpisodioTipoEgreso.AltaMedica), (e.Estado, e.TipoEgreso));
        Assert.Equal(LocationEstado.Limpieza, h.Estado("101A"));
        Assert.Single(h.Leer(db => db.TareasLimpieza.Where(t => t.LocationId == h.Camas["101A"]).ToList()));
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.AltaSinSalida));
        // El gancho que falla no deshace la salida.
        Assert.Equal(dto.Id, Assert.Single(h.Salidas).Id);
        Assert.Contains("ya salio", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo)));
        Assert.Contains("ya salio", await ErrorAsync(() => h.Egresos.ActualizarChecklistAsync(ep, "x", true, null, H.Todo)));
    }

    [Fact]
    public async Task Sin_alta_no_hay_salida_y_la_hora_tardia_pide_motivo()
    {
        var h = await H.CrearAsync(p => p.ExigirEpicrisisParaSalida = false);
        var ep = await h.IngresadoAsync("8011", "101A");

        Assert.Contains(EgresoHospitalarioService.MsgSinAlta, await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo)));
        h.Avanzar(TimeSpan.FromHours(1));
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        h.Avanzar(TimeSpan.FromHours(2));
        var antes = h.K.Clock.GetUtcNow().AddHours(-1);
        Assert.Contains("otra hora", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { SalidaEn = antes }, H.Todo)));
        Assert.Contains("anterior al alta", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { SalidaEn = antes.AddMinutes(-90), MotivoTardio = "Se olvido" }, H.Todo)));

        var dto = await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { SalidaEn = antes, MotivoTardio = "Se registra al cambio de turno" }, H.Todo);
        Assert.Equal((antes, (DateTimeOffset?)h.K.Clock.GetUtcNow()), (dto.SalidaFisicaEn!.Value, dto.SalidaRegistradaEn));
        Assert.Equal(antes, h.K.Episodio(ep).FechaFin);
    }

    [Fact]
    public async Task Saltar_la_limpieza_pide_permiso_y_motivo_y_se_audita()
    {
        var h = await H.CrearAsync(p => p.ExigirEpicrisisParaSalida = false);
        var ep = await h.IngresadoAsync("8012", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        Assert.Contains("ubicaciones.saltar_limpieza", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { SaltarLimpieza = true, SaltoLimpiezaMotivo = "x" },
            H.Todo with { SaltarLimpieza = false })));
        var conPermiso = H.Todo with { SaltarLimpieza = true };
        Assert.Contains("sin limpieza", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { SaltarLimpieza = true }, conPermiso)));

        await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { SaltarLimpieza = true, SaltoLimpiezaMotivo = "Cama recien limpiada" }, conPermiso);

        Assert.Equal(LocationEstado.Disponible, h.Estado("101A"));
        Assert.True(h.Leer(db => db.SuperAdminAuditLogs.Any(a => a.ActionName == "hospitalizacion.saltar_limpieza")));
    }

    [Fact]
    public async Task Un_menor_sale_con_acudiente_o_con_codigo_de_coordinacion()
    {
        var h = await H.CrearAsync(p => p.ExigirEpicrisisParaSalida = false);
        var ep = await h.IngresadoAsync("8013", "101A");
        h.Editar(db => db.Pacientes.Single(p => p.Id == db.Episodios.Single(e => e.Id == ep).PacienteId).FechaNacimiento = new DateOnly(2015, 3, 1));
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        Assert.Contains("acudiente", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo)));
        Assert.Contains("codigo", (await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { CodigoAutorizacionMenor = "NOEXISTE" }, H.Todo))).ToLowerInvariant());

        // IMP-138: la operacion nueva del catalogo de IMP-34; el codigo lo genera otra persona con permiso.
        var tokens = new AutorizacionTokenService(h.K.Factory, h.K.Tenant, new Visal.Application.Common.AuditWriter(h.K.Db), h.K.Clock);
        var codigo = await tokens.GenerarAsync("Menor sin acudiente", "COORDINADOR", Guid.NewGuid(), AutorizacionOperaciones.HospitalizacionEgresoMenor, true);
        var dto = await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { CodigoAutorizacionMenor = codigo }, H.Todo);

        Assert.True(dto.AutorizacionMenor);
        Assert.Equal(EpisodioEstado.Finished, h.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task IMP152_con_la_politica_el_menor_sin_acudiente_exige_codigo_y_documento_firmado()
    {
        var h = await H.CrearAsync(p => (p.ExigirEpicrisisParaSalida, p.EgresoMenorExigeDocumento) = (false, true));
        var ep = await h.IngresadoAsync("8113", "101A");
        h.Editar(db => db.Pacientes.Single(p => p.Id == db.Episodios.Single(e => e.Id == ep).PacienteId).FechaNacimiento = new DateOnly(2015, 3, 1));
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        Assert.True((await h.Egresos.GetAsync(ep, H.Todo)).ExigeDocumentoMenor);
        var tokens = new AutorizacionTokenService(h.K.Factory, h.K.Tenant, new Visal.Application.Common.AuditWriter(h.K.Db), h.K.Clock);
        var codigo = await tokens.GenerarAsync("Menor sin acudiente", "COORDINADOR", Guid.NewGuid(), AutorizacionOperaciones.HospitalizacionEgresoMenor, true);
        var doc = h.Historia(ep, "CONSENTIMIENTO");

        // Los dos motivos juntos; con uno solo falta el otro.
        var nada = await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo));
        Assert.Contains("acudiente identificado", nada);
        Assert.Contains(EgresoValidator.MsgDocumentoMenor, nada);
        Assert.Equal(EgresoValidator.MsgDocumentoMenor, await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { CodigoAutorizacionMenor = codigo }, H.Todo)));
        Assert.Contains("acudiente identificado", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { AutorizacionMenorDocumentoId = doc }, H.Todo)));
        Assert.Contains("consentimiento cerrado", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(
            Salida(ep) with { CodigoAutorizacionMenor = codigo, AutorizacionMenorDocumentoId = Guid.NewGuid() }, H.Todo)));

        var dto = await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { CodigoAutorizacionMenor = codigo, AutorizacionMenorDocumentoId = doc }, H.Todo);

        Assert.True(dto is { AutorizacionMenor: true, AutorizacionMenorDocumento: true });
        Assert.Equal(doc, h.Leer(db => db.EgresosHospitalarios.Single(x => x.EpisodioId == ep).AutorizacionMenorDocumentoId));
    }

    [Fact]
    public async Task IMP152_con_la_politica_el_menor_con_acudiente_sale_sin_codigo_ni_documento()
    {
        var h = await H.CrearAsync(p => (p.ExigirEpicrisisParaSalida, p.EgresoMenorExigeDocumento) = (false, true));
        var ep = await h.IngresadoAsync("8114", "101A");
        h.Editar(db => db.Pacientes.Single(p => p.Id == db.Episodios.Single(e => e.Id == ep).PacienteId).FechaNacimiento = new DateOnly(2015, 3, 1));
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        var dto = await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { AcudienteNombre = "ANA PEREZ", AcudienteDocumento = "123", AcudienteParentesco = "Madre" }, H.Todo);

        Assert.True(dto is { AutorizacionMenor: false, AutorizacionMenorDocumento: false });
    }

    [Fact]
    public async Task El_menor_con_acudiente_identificado_sale_sin_codigo()
    {
        var h = await H.CrearAsync(p => p.ExigirEpicrisisParaSalida = false);
        var ep = await h.IngresadoAsync("8014", "101A");
        h.Editar(db => db.Pacientes.Single(p => p.Id == db.Episodios.Single(e => e.Id == ep).PacienteId).FechaNacimiento = new DateOnly(2015, 3, 1));
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        var dto = await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep) with { AcudienteNombre = "ANA PEREZ", AcudienteDocumento = "123", AcudienteParentesco = "Madre" }, H.Todo);

        Assert.Equal(("ANA PEREZ", false), (dto.AcudienteNombre, dto.AutorizacionMenor));
    }

    [Fact]
    public async Task Con_permiso_de_salida_abierto_no_hay_salida()
    {
        var h = await H.CrearAsync(p => (p.ExigirEpicrisisParaSalida, p.PermisoSalidaExigeConsentimiento) = (false, false));
        var ep = await h.IngresadoAsync("8015", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        var p = await h.Permisos.RegistrarSalidaAsync(new(ep, null, h.K.Clock.GetUtcNow().AddHours(2), "Diligencia", h.Medico, null, null, null, null), H.Todo);
        await h.Permisos.RegistrarRetornoAsync(new(p.Id), H.Todo);
        // El regreso deja salir; un permiso abierto no (el episodio esta OnLeave mientras tanto).
        h.Editar(db => db.PermisosSalida.Add(new PermisoSalida
        {
            TenantId = h.K.Tenant.TenantId!.Value, EpisodioId = ep, Estado = PermisoSalidaEstado.Vigente, Motivo = "x", SalidaEn = h.K.Clock.GetUtcNow(),
            RetornoEsperadoEn = h.K.Clock.GetUtcNow().AddHours(1), AutorizadoPorProfesionalId = h.Medico,
        }));
        Assert.Contains("permiso de salida abierto", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo)));
    }

    // ---------- no retorno ----------

    [Fact]
    public async Task El_no_retorno_cierra_por_fuga_con_permiso_y_motivo_y_avisa()
    {
        var h = await H.CrearAsync(p => p.PermisoSalidaExigeConsentimiento = false);
        var ep = await h.IngresadoAsync("8020", "101A");
        var p = await h.Permisos.RegistrarSalidaAsync(new(ep, null, h.K.Clock.GetUtcNow().AddHours(2), "Diligencia", h.Medico, null, null, null, null), H.Todo);
        var cmd = new MarcarNoRetornoCmd(p.Id, EpisodioTipoEgreso.Fuga, h.Medico, "No regreso ni contesta");

        Assert.Contains("ya vencio", await ErrorAsync(() => h.Permisos.MarcarNoRetornoAsync(cmd, H.Todo)));
        h.Avanzar(TimeSpan.FromHours(3));
        Assert.Contains(HospitalizacionPermisos.PermEgresoNoRetorno, await ErrorAsync(() => h.Permisos.MarcarNoRetornoAsync(cmd, H.Todo with { EgresoNoRetorno = false })));
        Assert.Contains("fuga o abandono", await ErrorAsync(() => h.Permisos.MarcarNoRetornoAsync(cmd with { TipoEgreso = EpisodioTipoEgreso.AltaMedica }, H.Todo)));
        await Assert.ThrowsAnyAsync<Exception>(() => h.Permisos.MarcarNoRetornoAsync(cmd with { Motivo = " " }, H.Todo));

        var dto = await h.Permisos.MarcarNoRetornoAsync(cmd, H.Todo);

        var e = h.K.Episodio(ep);
        Assert.Equal((EpisodioEstado.Finished, (EpisodioTipoEgreso?)EpisodioTipoEgreso.Fuga), (e.Estado, e.TipoEgreso));
        Assert.Equal(PermisoSalidaEstado.NoRetorno, h.Leer(db => db.PermisosSalida.Single().Estado));
        Assert.True(dto.EsNoRetorno);
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.Fuga));
        Assert.Single(h.Salidas);

        // Sin epicrisis, el vigilante avisa pasado el plazo de la sede; vincularla cierra el aviso.
        h.Avanzar(TimeSpan.FromHours(25));
        await h.VencerAsync();
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.EpicrisisPendiente));
        await h.Egresos.VincularEpicrisisAsync(ep, h.Historia(ep, "EPICRISIS"), H.Todo);
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.EpicrisisPendiente));
    }

    [Fact]
    public async Task El_no_retorno_por_la_salida_exige_permiso_medico_y_motivo()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8021", "101A");
        var abandono = Salida(ep) with { TipoEgresoNoRetorno = EpisodioTipoEgreso.Abandono, Nota = "Se fue sin avisar", ProfesionalNoRetornoId = h.Medico };

        Assert.Contains(HospitalizacionPermisos.PermEgresoNoRetorno, await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(abandono, H.Todo with { EgresoNoRetorno = false })));
        Assert.Contains("motivo", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(abandono with { Nota = null }, H.Todo)));
        Assert.Contains("medico", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(abandono with { ProfesionalNoRetornoId = null }, H.Todo)));

        await h.Egresos.RegistrarSalidaFisicaAsync(abandono, H.Todo);

        Assert.Equal(EpisodioTipoEgreso.Abandono, h.K.Episodio(ep).TipoEgreso);
        Assert.Equal(AlertaSeveridad.Advertencia, Assert.Single(h.Alertas(HospitalizacionAlertaTipos.Fuga)).Severidad);
    }

    // ---------- UCI y retorno a piso ----------

    [Fact]
    public async Task El_paso_a_UCI_abre_el_hijo_libera_la_cama_y_bloquea_la_salida_hasta_el_retorno()
    {
        var h = await H.CrearAsync(p => p.ExigirEpicrisisParaSalida = false);
        var ep = await h.IngresadoAsync("8030", "101A");

        var dto = await h.Estancia.SolicitarUnidadCriticaAsync(new SolicitarUnidadCriticaCmd(ep, EpisodioTipo.Uci, "Choque septico", false), H.Todo);

        var hijo = h.Leer(db => db.Episodios.Single(e => e.EpisodioPadreId == ep));
        Assert.Equal((EpisodioTipo.Uci, EpisodioEstado.Planned), (hijo.Tipo, hijo.Estado));
        Assert.Equal(hijo.Numero, dto.HijoCriticoNumero);
        Assert.Equal(LocationEstado.Limpieza, h.Estado("101A"));
        Assert.Contains(HospitalizacionEstanciaService.MsgHijoAbierto, await ErrorAsync(() => h.Estancia.SolicitarUnidadCriticaAsync(
            new SolicitarUnidadCriticaCmd(ep, EpisodioTipo.Quirofano, "Laparotomia", true), H.Todo)));
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        Assert.Contains("UCI o cirugia abierto", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo)));
        await h.Egresos.AnularAltaMedicaAsync(ep, "Se paso a UCI", H.Todo);

        Assert.Contains("elige la cama", await ErrorAsync(() => h.Estancia.RetornarAPisoAsync(new RetornarAPisoCmd(ep, null, null), H.Todo)));
        h.EnLimpieza();
        h.Editar(db => db.Locations.Single(l => l.Codigo == "101A").Estado = LocationEstado.Disponible);
        await h.Estancia.RetornarAPisoAsync(new RetornarAPisoCmd(ep, h.Camas["102A"], "Estable"), H.Todo);

        // Decision del usuario 2026-12-17: sin la Capa 10 el retorno cierra el hijo como traslado.
        hijo = h.K.Episodio(hijo.Id);
        Assert.Equal((EpisodioEstado.Finished, (EpisodioTipoEgreso?)EpisodioTipoEgreso.Traslado), (hijo.Estado, hijo.TipoEgreso));
        Assert.Equal(LocationEstado.Ocupada, h.Estado("102A"));
        Assert.Contains(HospitalizacionEstanciaService.MsgSinHijo, await ErrorAsync(() => h.Estancia.RetornarAPisoAsync(new RetornarAPisoCmd(ep, null, null), H.Todo)));
    }

    [Fact]
    public async Task Quien_conserva_la_cama_vuelve_a_ella()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8031", "101A");
        await h.Estancia.SolicitarUnidadCriticaAsync(new SolicitarUnidadCriticaCmd(ep, EpisodioTipo.Quirofano, "Colecistectomia", true), H.Todo);
        Assert.Equal(LocationEstado.Ocupada, h.Estado("101A"));

        Assert.Contains("conservo su cama", await ErrorAsync(() => h.Estancia.RetornarAPisoAsync(new RetornarAPisoCmd(ep, h.Camas["102A"], null), H.Todo)));
        await h.Estancia.RetornarAPisoAsync(new RetornarAPisoCmd(ep, null, null), H.Todo);

        Assert.Equal(LocationEstado.Ocupada, h.Estado("101A"));
        Assert.Equal(EpisodioEstado.Finished, h.Leer(db => db.Episodios.Single(e => e.EpisodioPadreId == ep).Estado));
    }

    // ---------- cierre administrativo, reapertura y vigilante ----------

    [Fact]
    public async Task El_cierre_administrativo_va_despues_de_la_salida_y_cierra_su_aviso()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8040", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        Assert.Contains("salida fisica", await ErrorAsync(() => h.Egresos.CierreAdministrativoAsync(ep, null, H.Todo)));
        await h.Egresos.VincularEpicrisisAsync(ep, h.Historia(ep, "EPICRISIS"), H.Todo);
        await h.Egresos.RegistrarSalidaFisicaAsync(Salida(ep), H.Todo);
        h.Avanzar(TimeSpan.FromHours(49));
        await h.VencerAsync();
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.EgresoSinCierreAdministrativo));
        Assert.Contains(HospitalizacionPermisos.PermCierreAdministrativo, await ErrorAsync(() => h.Egresos.CierreAdministrativoAsync(ep, null, H.Todo with { CierreAdministrativo = false })));

        var dto = await h.Egresos.CierreAdministrativoAsync(ep, "Cuenta revisada", H.Todo);

        Assert.Equal(h.K.Clock.GetUtcNow(), dto.CierreAdministrativoEn);
        Assert.Empty(h.Alertas(HospitalizacionAlertaTipos.EgresoSinCierreAdministrativo));
        Assert.Contains("ya tiene cierre", await ErrorAsync(() => h.Egresos.CierreAdministrativoAsync(ep, null, H.Todo)));
    }

    [Fact]
    public async Task Reabrir_el_episodio_anula_el_egreso_sin_borrarlo()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8041", "101A");
        await h.EgresadoAsync(ep);

        await h.K.Episodios.ReabrirAsync(new ReabrirEpisodioCmd(ep, "Salida registrada por error"), true);

        var egreso = h.Leer(db => db.EgresosHospitalarios.Single());
        Assert.True(egreso.Anulado);
        Assert.Contains("Salida registrada por error", egreso.AnuladoMotivo);
        Assert.Null((await h.Egresos.GetAsync(ep, H.Todo)).Egreso);
    }

    [Fact]
    public async Task Anular_el_alta_antes_de_la_salida_deja_registrar_otra()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8042", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        await h.Egresos.AnularAltaMedicaAsync(ep, "Fiebre nueva", H.Todo);
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep, EpisodioTipoEgreso.Traslado), H.Todo);

        Assert.Equal(2, h.Leer(db => db.EgresosHospitalarios.Count()));
        Assert.Equal(EpisodioTipoEgreso.Traslado, (await h.Egresos.GetAsync(ep, H.Todo)).Egreso!.TipoEgreso);
    }

    [Fact]
    public async Task El_reporte_diario_sale_una_vez_al_dia_por_unidad()
    {
        var h = await H.CrearAsync(p => p.HoraReporteDiario = new TimeOnly(7, 0));
        var ep = await h.IngresadoAsync("8043", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);

        await h.VencerAsync();
        await h.VencerAsync();
        var r = Assert.Single(h.Alertas(HospitalizacionAlertaTipos.ReporteDiario));
        Assert.Contains("altasMedicasSinSalida\":1", r.PayloadJson);
        // O6 (veredicto ola 6): la referencia del reporte no depende del UUID del dia-cama.
        var hoy = new DateOnly(2026, 12, 5);
        Assert.Equal(HospitalizacionVencimientosService.ReferenciaReporte(h.Unidad, hoy), r.ReferenciaId);
        Assert.NotEqual(EpisodioEstanciaCargoSource.OrigenIdDe(h.Unidad, hoy), r.ReferenciaId);

        h.Avanzar(TimeSpan.FromDays(1));
        await h.VencerAsync();
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.ReporteDiario));
        Assert.Equal(2, h.Leer(db => db.AlertasClinicas.Count(a => a.Tipo == HospitalizacionAlertaTipos.ReporteDiario)));
    }

    [Fact]
    public async Task Las_altas_previstas_del_dia_muestran_lo_que_falta()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8044", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        await h.IngresadoAsync("8045", "102A");

        var hoy = DateOnly.FromDateTime(HospitalizacionHora.Local(h.K.Clock.GetUtcNow()).DateTime);
        var alta = Assert.Single(await h.Egresos.ListarAltasPrevistasAsync(h.Suc.Id, null, hoy, H.Todo));

        Assert.Equal(ep, alta.Episodio.Episodio.Id);
        Assert.Contains(alta.Faltantes, f => f.Contains("epicrisis", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(await h.Egresos.ListarAltasPrevistasAsync(h.Suc.Id, null, hoy.AddDays(1), H.Todo));
    }

    // ---------- aviso de alta por WhatsApp (decision del usuario 2026-12-17: construirla ahora) ----------

    [Fact]
    public async Task El_aviso_de_alta_sale_una_vez_solo_si_la_sede_lo_pide_y_no_en_fallecimiento()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8050", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        Assert.Empty(h.AvisosAlta);

        h.CambiarPolitica(p => p.NotificarAltaWhatsApp = true);
        var otro = await h.IngresadoAsync("8051", "102A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(otro), H.Todo);
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(otro) with { CondicionEgreso = "Igual", Motivo = "Condicion mal registrada" }, H.Todo);
        Assert.Equal(otro, Assert.Single(h.AvisosAlta).EpisodioId);

        var muere = await h.IngresadoAsync("8052", "103");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(muere, EpisodioTipoEgreso.Fallecimiento) with
        {
            CausaMuerteCodigo = "1A00", CausaMuerteNombre = "Sepsis", MedicoCertificanteProfesionalId = h.Medico, CondicionEgreso = "Fallecido",
        }, H.Todo);
        Assert.Single(h.AvisosAlta);
    }

    [Theory]
    [InlineData("3001234567", "573001234567")]
    [InlineData("+57 300 123 4567", "573001234567")]
    [InlineData("6012345678", null)]
    [InlineData("", null)]
    public void El_telefono_del_acompanante_se_normaliza(string texto, string? esperado) =>
        Assert.Equal(esperado, HospitalizacionAltaNotifierWhatsApp.Telefono(texto));

    [Fact]
    public void El_texto_del_aviso_no_lleva_datos_clinicos()
    {
        var texto = HospitalizacionAltaNotifierWhatsApp.Texto("Sede Norte", "Piso 1", new DateTimeOffset(2026, 12, 5, 20, 30, 0, TimeSpan.Zero));
        Assert.Contains("15:30", texto);
        Assert.DoesNotContain("Neumonia", texto);
    }

    // ---------- aislamiento de tenant ----------

    [Fact]
    public async Task Otro_tenant_no_ve_ni_toca_el_egreso()
    {
        var nombre = Guid.NewGuid().ToString();
        var h = await H.CrearAsync(db: nombre);
        var ep = await h.IngresadoAsync("8060", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        var b = await H.CrearAsync(db: nombre, tenantId: Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit.TenantB);

        await Assert.ThrowsAnyAsync<Exception>(() => b.Egresos.GetAsync(ep, H.Todo));
        await Assert.ThrowsAnyAsync<Exception>(() => b.Egresos.AnularAltaMedicaAsync(ep, "intento", H.Todo));
        Assert.Empty(await b.Egresos.ListarAltasPrevistasAsync(h.Suc.Id, null,
            DateOnly.FromDateTime(HospitalizacionHora.Local(h.K.Clock.GetUtcNow()).DateTime), H.Todo));
    }

    // ---------- dia-cama (D22) ----------

    [Fact]
    public async Task Tres_noches_son_tres_hechos_estables_y_solo_con_cierre_administrativo()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8070", "101A");
        h.Avanzar(TimeSpan.FromDays(3));
        await h.EgresadoAsync(ep);
        var fuente = new EpisodioEstanciaCargoSource(h.K.Factory);
        var rango = (new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31));

        Assert.Empty(await Todos(fuente, rango));
        await h.Egresos.CierreAdministrativoAsync(ep, null, H.Todo);

        var hechos = await Todos(fuente, rango);
        Assert.Equal([new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 6), new DateOnly(2026, 12, 7)], hechos.Select(x => x.FechaNoche));
        Assert.All(hechos, x => Assert.Equal(1m, x.Cantidad));
        Assert.Equal(hechos.Select(x => x.OrigenId), (await Todos(fuente, rango)).Select(x => x.OrigenId));
        Assert.Equal(3, hechos.Select(x => x.OrigenId).Distinct().Count());
        Assert.Equal(new DateTimeOffset(2026, 12, 6, 5, 0, 0, TimeSpan.Zero), hechos[0].FechaHecho);
        Assert.StartsWith("Dia-cama Piso 1 101A noche 2026-12-05", hechos[0].Descripcion);

        h.Editar(db => db.EgresosHospitalarios.Single().Anulado = true);
        Assert.Empty(await Todos(fuente, rango));
    }

    [Fact]
    public void Un_cambio_de_cama_a_medianoche_no_cuenta_la_noche_dos_veces()
    {
        var medianoche = new DateTimeOffset(2026, 12, 6, 5, 0, 0, TimeSpan.Zero);
        var primera = EpisodioEstanciaCargoSource.Noches(medianoche.AddHours(-10), medianoche).ToList();
        var segunda = EpisodioEstanciaCargoSource.Noches(medianoche, medianoche.AddHours(20)).ToList();

        Assert.Single(primera);
        Assert.Empty(segunda);
        Assert.Empty(EpisodioEstanciaCargoSource.Noches(medianoche.AddHours(1), medianoche.AddHours(10)));
    }

    [Fact]
    public void El_dia_cama_no_se_registra_hasta_que_exista_la_capa_17()
    {
        // Exigencia de nivel4 (ola 6): queda fuera de DI y sin ICargoSource; la Capa 17 lo registra a proposito.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApplication();
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(EpisodioEstanciaCargoSource) || d.ImplementationType == typeof(EpisodioEstanciaCargoSource));
        Assert.Empty(typeof(EpisodioEstanciaCargoSource).GetInterfaces());
    }

    private static async Task<List<HechoEstanciaNoche>> Todos(EpisodioEstanciaCargoSource fuente, (DateOnly Desde, DateOnly Hasta) rango)
    {
        var r = new List<HechoEstanciaNoche>();
        await foreach (var x in fuente.DescubrirAsync(null, rango.Desde, rango.Hasta, null)) r.Add(x);
        return r;
    }
}
