using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>Residuo del veredicto de la ola 6 (O1, O3, O4, O7 y O8): correcciones con motivo, alertas propias y casos sin prueba.</summary>
public sealed class EgresoHospitalarioResiduoTests
{
    private static async Task<string> ErrorAsync(Func<Task> accion) => (await Assert.ThrowsAsync<InvalidOperationException>(accion)).Message;

    private static AltaMedicaCmd Muerte(H h, Guid ep) => h.CmdAlta(ep, EpisodioTipoEgreso.Fallecimiento) with
    {
        CausaMuerteCodigo = "CA40", CausaMuerteNombre = "Neumonia", MedicoCertificanteProfesionalId = h.Medico, CondicionEgreso = null,
    };

    [Fact]
    public async Task Corregir_el_alta_exige_motivo_conserva_la_hora_y_audita_todo_el_estado_previo()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8101", "101A");
        var alta = (await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo)).AltaMedicaEn;
        h.Avanzar(TimeSpan.FromHours(1));
        var correccion = h.CmdAlta(ep) with { DiagnosticoEgresoCodigo = "CA41", DiagnosticoEgresoNombre = "Bronquitis", CondicionEgreso = "Igual", DestinoEgreso = "Casa" };

        Assert.Equal(EgresoHospitalarioService.MsgMotivoCorreccion, await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(correccion, H.Todo)));
        var dto = await h.Egresos.RegistrarAltaMedicaAsync(correccion with { Motivo = "Diagnostico equivocado" }, H.Todo);

        Assert.Equal((alta, "CA41", "Igual"), (dto.AltaMedicaEn, dto.DiagnosticoEgresoCodigo, dto.CondicionEgreso));
        Assert.Null(h.Leer(db => db.EgresosHospitalarios.Single().RegistroTardioMotivo));
        var log = h.Leer(db => db.SuperAdminAuditLogs.Single(a => a.ActionName == "hospitalizacion.alta_medica_corregir"));
        Assert.Equal("Diagnostico equivocado", log.Reason);
        foreach (var previo in new[] { "CA40", "Neumonia", "Mejorado" }) Assert.Contains(previo, log.PreviousValue);
        Assert.Contains("Bronquitis", log.NewValue);
    }

    [Fact]
    public async Task El_fallecimiento_tardio_pide_motivo_y_lo_guarda()
    {
        var h = await H.CrearAsync(p => p.FallecimientoTardioHoras = 2);
        var ep = await h.IngresadoAsync("8102", "101A");
        h.Avanzar(TimeSpan.FromHours(6));
        var tarde = Muerte(h, ep) with { FallecidoEn = h.K.Clock.GetUtcNow().AddHours(-4) };

        Assert.Contains("fallecimiento se registra tarde", await ErrorAsync(() => h.Egresos.RegistrarAltaMedicaAsync(tarde, H.Todo)));
        await h.Egresos.RegistrarAltaMedicaAsync(tarde with { Motivo = "El turno de la noche no lo registro" }, H.Todo);

        Assert.Equal("El turno de la noche no lo registro", h.Leer(db => db.EgresosHospitalarios.Single().RegistroTardioMotivo));
    }

    [Fact]
    public async Task Fallecido_antes_de_recibirlo_la_salida_pide_la_nota()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8103", "101A", recibido: false);
        await h.Egresos.RegistrarAltaMedicaAsync(Muerte(h, ep), H.Todo);

        Assert.Equal(EgresoHospitalarioService.MsgNotaSinRecibir, await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(new SalidaFisicaCmd(ep), H.Todo)));
        await h.Egresos.RegistrarSalidaFisicaAsync(new SalidaFisicaCmd(ep, Nota: "Fallecio en la cama antes de la recepcion"), H.Todo);

        Assert.Equal((EpisodioEstado.Finished, (EpisodioTipoEgreso?)EpisodioTipoEgreso.Fallecimiento), (h.K.Episodio(ep).Estado, h.K.Episodio(ep).TipoEgreso));
    }

    [Fact]
    public async Task La_lista_que_se_congela_es_la_del_servicio_tratante_si_la_hay()
    {
        var h = await H.CrearAsync();
        h.Lista(1, "gen:Lista general:1");
        var ep = await h.IngresadoAsync("8104", "101A");
        var servicio = h.Leer(db => db.HospitalizacionIngresos.Single(i => i.EpisodioId == ep).ServicioTratante);
        h.Editar(db => db.EgresoChecklistVersiones.Add(new EgresoChecklistVersion
        {
            TenantId = h.K.Tenant.TenantId!.Value, SucursalId = h.Suc.Id, Version = 2, Nombre = "Lista del servicio", ServicioTratante = servicio,
            Estado = Visal.Domain.Enums.ProtocoloEstado.Activo, VigenteDesde = h.K.Clock.GetUtcNow().AddDays(-1),
            ItemsJson = System.Text.Json.JsonSerializer.Serialize(new[] { new ChecklistItem("srv", "Del servicio", true, null) }),
        }));
        var otro = await h.IngresadoAsync("8105", "102A");
        h.Editar(db => db.HospitalizacionIngresos.Single(i => i.EpisodioId == otro).ServicioTratante = "Otro servicio");

        Assert.Equal(["srv"], (await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo)).Checklist.Select(i => i.Clave));
        Assert.Equal(["gen"], (await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(otro), H.Todo)).Checklist.Select(i => i.Clave));
    }

    [Fact]
    public async Task Sin_egresar_ni_trasladar_las_operaciones_se_niegan()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8106", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        var sinEgresar = H.Todo with { Egresar = false };
        var sinTrasladar = H.Todo with { Trasladar = false };

        Assert.Contains(HospitalizacionPermisos.PermEgresar, await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(new SalidaFisicaCmd(ep), sinEgresar)));
        Assert.Contains(HospitalizacionPermisos.PermEgresar, await ErrorAsync(() => h.Egresos.RegistrarCitasControlAsync(ep, [new CitaControlDto("Neumologia", 8, false, null)], sinEgresar)));
        Assert.Contains(HospitalizacionPermisos.PermEgresar, await ErrorAsync(() => h.Egresos.RegistrarEntregaDocumentosAsync(ep, [new DocumentoEntregaCmd("Formula", "Hija", "Hija")], sinEgresar)));
        Assert.Contains(HospitalizacionPermisos.PermTrasladar, await ErrorAsync(() => h.Estancia.SolicitarUnidadCriticaAsync(
            new SolicitarUnidadCriticaCmd(ep, EpisodioTipo.Uci, "Choque septico", false), sinTrasladar)));
        Assert.Contains(HospitalizacionPermisos.PermTrasladar, await ErrorAsync(() => h.Estancia.RetornarAPisoAsync(new RetornarAPisoCmd(ep, null, null), sinTrasladar)));
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task La_fuga_directa_no_cierra_con_el_hijo_de_UCI_abierto()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8107", "101A");
        await h.Estancia.SolicitarUnidadCriticaAsync(new SolicitarUnidadCriticaCmd(ep, EpisodioTipo.Uci, "Choque septico", true), H.Todo);
        var fuga = new SalidaFisicaCmd(ep, Nota: "No esta en la unidad", TipoEgresoNoRetorno: EpisodioTipoEgreso.Fuga, ProfesionalNoRetornoId: h.Medico);

        Assert.Contains("UCI o cirugia abierto", await ErrorAsync(() => h.Egresos.RegistrarSalidaFisicaAsync(fuga, H.Todo)));
        Assert.Equal(EpisodioEstado.InProgress, h.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task El_alta_sin_salida_tiene_alerta_propia_y_no_cierra_la_de_alta_prevista()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8108", "101A");
        h.Editar(db => db.AlertasClinicas.Add(new AlertaClinica
        {
            TenantId = h.K.Tenant.TenantId!.Value, Modulo = AlertaModulo.Hospitalizacion, Tipo = HospitalizacionAlertaTipos.AltaPrevistaVencida,
            Severidad = AlertaSeveridad.Info, Titulo = "Alta prevista vencida", CreadaEn = h.K.Clock.GetUtcNow(), EpisodioId = ep, UnidadLocationId = h.Unidad,
        }));
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        h.Avanzar(TimeSpan.FromHours(7));

        await h.VencerAsync();
        await h.VencerAsync();

        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.AltaSinSalida));
        Assert.Single(h.Alertas(HospitalizacionAlertaTipos.AltaPrevistaVencida));
    }

    [Fact]
    public async Task Las_citas_de_control_auditan_la_lista_anterior_y_la_nueva()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("8109", "101A");
        await h.Egresos.RegistrarAltaMedicaAsync(h.CmdAlta(ep), H.Todo);
        await h.Egresos.RegistrarCitasControlAsync(ep, [new CitaControlDto("Neumologia", 8, false, null)], H.Todo);
        await h.Egresos.RegistrarCitasControlAsync(ep, [new CitaControlDto("Cardiologia", 15, true, null)], H.Todo);

        var ultimo = h.Leer(db => db.SuperAdminAuditLogs.Where(a => a.ActionName == "hospitalizacion.egreso_citas").OrderBy(a => a.CreatedAt).ToList()).Last();
        Assert.Contains("Neumologia", ultimo.PreviousValue);
        Assert.Contains("Cardiologia", ultimo.NewValue);
    }
}
