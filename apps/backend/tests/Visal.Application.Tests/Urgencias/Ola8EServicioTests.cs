using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence.Etl;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8E (alcance aprobado por nivel4 con R1-R12): concordancia entre observadores (U12: muestreo, evaluacion
/// ciega, kappa ponderado lineal) y export agregado de indicadores (U13). InMemory; la migracion, el indice unico, la
/// carrera de dos registros y el aislamiento en Postgres van en UrgenciasOla8EPgTests.
/// </summary>
public sealed class Ola8EServicioTests
{
    private static readonly DateOnly Dia = new(2026, 12, 4);
    /// <summary>2026-12-04 09:00 hora Colombia.</summary>
    private static readonly DateTimeOffset T = new(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
    private const string DocPaciente = "8E77001";

    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, Paciente Paciente, Guid Protocolo, AuditorFalso Auditor,
        TriajeConcordanciaService Svc, UrgenciasKpiService Kpi);

    private static async Task<Montaje> MontarAsync(string? dbName = null, Guid? tenantId = null, string doc = DocPaciente)
    {
        var k = new Kit(tenantId ?? Kit.TenantA, dbName ?? Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s, boxes: 2);
        var p = k.Paciente(doc);
        var prot = k.Protocolo(s.Id);
        using (var db = k.Nuevo())
        {
            // Formato real sembrado (TRIAJE-ADULTO): la lista blanca sale de sus campos.
            var f = await db.ProtocolosTriajeVersion.Where(x => x.Id == prot).Select(x => x.FormDefinitionId).FirstAsync();
            var fd = await db.FormDefinitions.FirstAsync(x => x.Id == f);
            fd.SchemaJson = SeedProtocolosTriaje.SchemaAdulto;
            await db.SaveChangesAsync();
        }
        var auditor = new AuditorFalso();
        var svc = new TriajeConcordanciaService(k.Factory, k.Tenant, new Visal.Application.Common.AuditWriter(k.Db), k.Clock, auditor);
        var kpi = new UrgenciasKpiService(k.Factory, k.Tenant, k.Clock, new MemoryCache(new MemoryCacheOptions()), k.Politicas, k.Urgencias, auditor);
        return new Montaje(k, s, u, p, prot, auditor, svc, kpi);
    }

    /// <summary>Episodio de urgencias sembrado con su triaje Inicial (y opcionalmente una reevaluacion).</summary>
    private static (Guid Episodio, Guid Triaje) Ep(Montaje m, int nivel, Guid? profesional = null, EpisodioEstado estado = EpisodioEstado.Finished,
        bool sensible = false, string? respuestas = null, DateTimeOffset? llegada = null)
    {
        using var db = m.K.Nuevo();
        var tenantId = m.K.Tenant.TenantId!.Value;
        var e = new Episodio
        {
            TenantId = tenantId, PacienteId = m.Paciente.Id, Tipo = EpisodioTipo.Urgencias, Estado = estado, SucursalId = m.Suc.Id,
            UnidadActualId = m.Unidad, FechaInicio = llegada ?? T, FechaFin = estado == EpisodioEstado.Finished ? (llegada ?? T).AddHours(3) : null,
            TipoEgreso = estado == EpisodioEstado.Finished ? EpisodioTipoEgreso.AltaMedica : null,
            Numero = "URG-8E-" + Guid.NewGuid().ToString("N")[..6], DatosExtraJson = "{}",
        };
        db.Episodios.Add(e);
        db.UrgenciasIngresos.Add(new UrgenciasIngreso
        {
            TenantId = tenantId, EpisodioId = e.Id, MecanismoLlegada = MecanismoLlegada.Espontaneo, LlegadaEn = llegada ?? T, SospechaViolencia = sensible,
        });
        var t = new Triaje
        {
            TenantId = tenantId, EpisodioId = e.Id, ProtocoloVersionId = m.Protocolo, Secuencia = 1, Tipo = TriajeTipo.Inicial,
            RespuestasJson = respuestas ?? Kit.Respuestas(), NivelCalculado = nivel, NivelFinal = nivel, ProfesionalId = profesional ?? Guid.NewGuid(),
            OcurridoEn = (llegada ?? T).AddMinutes(5), TiempoObjetivoMin = 30,
        };
        db.Triajes.Add(t);
        db.SaveChanges();
        return (e.Id, t.Id);
    }

    private static void Reevaluacion(Montaje m, Guid episodio)
    {
        using var db = m.K.Nuevo();
        db.Triajes.Add(new Triaje
        {
            TenantId = m.K.Tenant.TenantId!.Value, EpisodioId = episodio, ProtocoloVersionId = m.Protocolo, Secuencia = 2, Tipo = TriajeTipo.Reevaluacion,
            NivelCalculado = 2, NivelFinal = 2, ProfesionalId = Guid.NewGuid(), OcurridoEn = T.AddMinutes(60), TiempoObjetivoMin = 15,
        });
        db.SaveChanges();
    }

    private static List<TriajeMuestraConcordancia> MuestrasDb(Montaje m)
    {
        using var db = m.K.Nuevo();
        return db.TriajeMuestrasConcordancia.AsNoTracking().ToList();
    }

    private static void TenantUser(Montaje m, Guid? profesionalId)
    {
        using var db = m.K.Nuevo();
        db.TenantUsers.Add(new TenantUser
        {
            TenantId = m.K.Tenant.TenantId!.Value, PlatformUserId = m.K.Tenant.UserId!.Value, Email = "evaluador@prueba.test", ProfesionalId = profesionalId,
        });
        db.SaveChanges();
    }

    private static Task<MuestraGeneradaDto> GenerarAsync(Montaje m, int cantidad = 10) =>
        m.Svc.GenerarMuestraAsync(m.Unidad, Dia, Dia, cantidad, true);

    private static string? NuevoValor(Montaje m, string accion)
    {
        using var db = m.K.Nuevo();
        return db.SuperAdminAuditLogs.AsNoTracking().Where(a => a.ActionName == accion).Select(a => a.NewValue).FirstOrDefault();
    }

    // ---------- R5: kappa ponderado lineal (funcion pura) ----------

    [Fact]
    public void Kappa_acuerdo_perfecto_es_1()
    {
        var k = TriajeConcordancia.KappaPonderadoLineal([(1, 1), (2, 2), (3, 3), (4, 4), (5, 5), (3, 3)]);
        Assert.Equal(1.00m, k.Kappa);
        Assert.Equal(6, k.N);
        Assert.Null(k.Nota);
    }

    [Fact]
    public void Kappa_ejemplo_calculado_a_mano_076()
    {
        // Pares (original, ciego): (1,1) (2,2) (3,3) (3,4) (4,4) (5,4); pesos w = 1 - |i-j|/4.
        // Po = (4 * 1 + 2 * 0.75) / 6 = 5.5 / 6.
        // Marginales: originales [1,1,2,1,1]; ciegos [1,1,1,3,0].
        // Suma_j w(i,j) * ciegos_j = 3, 4, 4.5, 4.5, 3 -> Pe = (3 + 4 + 2*4.5 + 4.5 + 3) / 36 = 23.5 / 36.
        // kappa = (33/36 - 23.5/36) / (12.5/36) = 9.5 / 12.5 = 0.76.
        var k = TriajeConcordancia.KappaPonderadoLineal([(1, 1), (2, 2), (3, 3), (3, 4), (4, 4), (5, 4)]);
        Assert.Equal(0.76m, k.Kappa);
        Assert.Equal(6, k.N);
        Assert.Equal(new[] { 0, 0, 1, 1, 0 }, k.Matriz[2]);
        Assert.Equal(new[] { 0, 0, 0, 1, 0 }, k.Matriz[4]);
    }

    [Fact]
    public void Kappa_sin_datos_indeterminado_y_fuera_de_escala()
    {
        var vacio = TriajeConcordancia.KappaPonderadoLineal([]);
        Assert.Null(vacio.Kappa);
        Assert.Equal((0, TriajeConcordancia.NotaSinDatos), (vacio.N, vacio.Nota));

        var mismo = TriajeConcordancia.KappaPonderadoLineal([(3, 3), (3, 3), (3, 3)]);   // Pe = 1
        Assert.Null(mismo.Kappa);
        Assert.Equal((3, TriajeConcordancia.NotaIndeterminado), (mismo.N, mismo.Nota));

        var fuera = TriajeConcordancia.KappaPonderadoLineal([(0, 1), (6, 2), (2, 7), (1, 1), (2, 2)]);
        Assert.Equal((2, 3), (fuera.N, fuera.FueraDeEscala));
        Assert.Equal(1.00m, fuera.Kappa);
    }

    // ---------- R2: permiso explicito y gate por metodo ----------

    private static UrgenciasPermisos Permisos(string? tenantRole, params string[] perms)
    {
        var claims = new List<Claim> { new("perms", string.Join(',', perms)) };
        if (tenantRole is not null) claims.Add(new Claim("tenant_role", tenantRole));
        return UrgenciasPermisos.Desde(new ClaimsPrincipal(new ClaimsIdentity(claims, "test")));
    }

    [Fact]
    public void R2_urgencias_kappa_es_explicito_sin_implicito_por_rol()
    {
        Assert.False(Permisos("Owner").Kappa);
        Assert.False(Permisos("Admin", "urgencias.kpis").Kappa);
        Assert.True(Permisos("Owner").Kpis);
        Assert.True(Permisos(null, "urgencias.kappa").Kappa);
        Assert.Contains(Visal.Application.Tenancy.ModuloCatalogo.Todos, p => p.Key == UrgenciasPermisos.PermKappa && p.Grupo == "Operacion Hospitalaria");
    }

    [Fact]
    public async Task R2_cada_metodo_sin_permiso_falla_cerrado()
    {
        var m = await MontarAsync();
        Ep(m, 3);
        await GenerarAsync(m);
        var id = MuestrasDb(m).Single().Id;
        var msgs = new[]
        {
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.GenerarMuestraAsync(m.Unidad, Dia, Dia, 5, false))).Message,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.PanelAsync(m.Unidad, false))).Message,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.ParaEvaluarAsync(id, false))).Message,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.RegistrarAsync(id, 3, false))).Message,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.DescartarAsync(id, "prueba", false))).Message,
        };
        Assert.All(msgs, x => Assert.Equal(TriajeConcordanciaService.MsgSinPermiso, x));
        Assert.Null(MuestrasDb(m).Single().NivelCiego);
        Assert.Empty(m.Auditor.Lecturas);
    }

    // ---------- Q-8E-1/2/3: muestreo ----------

    [Fact]
    public async Task Muestreo_solo_Inicial_de_Finished_sin_sensibles_y_sin_repetir()
    {
        var m = await MontarAsync();
        var (ok1, t1) = Ep(m, 3);
        var (ok2, t2) = Ep(m, 2);
        Reevaluacion(m, ok2);                                   // la reevaluacion no se muestrea
        Ep(m, 4, estado: EpisodioEstado.InProgress);           // abierto
        Ep(m, 1, sensible: true);                               // caso sensible
        Ep(m, 3, llegada: T.AddDays(-3));                       // fuera del rango

        var r = await GenerarAsync(m);
        Assert.Equal((10, 2, 2), (r.Pedidas, r.Creadas, r.Disponibles));
        var muestras = MuestrasDb(m);
        Assert.Equal(new[] { t1, t2 }.Order(), muestras.Select(x => x.TriajeId).Order());
        Assert.All(muestras, x => Assert.Equal((m.Unidad, (int?)null, (int?)null), (x.UnidadLocationId, x.NivelCiego, x.NivelOriginal)));
        Assert.All(muestras, x => Assert.Equal(Kit.UsuarioA, x.MuestreadaPorUsuarioId));

        var otra = await GenerarAsync(m);                       // no repite triajes ya muestreados
        Assert.Equal((0, 0), (otra.Creadas, otra.Disponibles));
        Assert.Equal(2, MuestrasDb(m).Count);
        Assert.Contains("\"creadas\":2", NuevoValor(m, "urgencias.kappa_muestra"));
    }

    [Fact]
    public async Task Muestreo_respeta_la_cantidad_pedida_y_sus_limites()
    {
        var m = await MontarAsync();
        for (var i = 0; i < 6; i++) Ep(m, 1 + i % 5);
        Assert.Equal(4, (await GenerarAsync(m, 4)).Creadas);
        Assert.Equal(TriajeConcordanciaService.MsgCantidad,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => GenerarAsync(m, 0))).Message);
        Assert.Equal(TriajeConcordanciaService.MsgCantidad,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => GenerarAsync(m, 51))).Message);
        Assert.Equal(UrgenciasKpiService.MsgRango, (await Assert.ThrowsAsync<InvalidOperationException>(
            () => m.Svc.GenerarMuestraAsync(m.Unidad, Dia, Dia.AddDays(-1), 5, true))).Message);
        var panel = await m.Svc.PanelAsync(m.Unidad, true);
        Assert.Equal(new[] { 1, 2, 3, 4 }, panel.Pendientes.Select(p => p.Orden));
        Assert.Equal(Kit.Ahora, panel.UltimaMuestra);
    }

    // ---------- R3: evaluacion ciega por lista blanca ----------

    [Fact]
    public async Task R3_el_DTO_ciego_no_lleva_nivel_episodio_ni_paciente_y_recorta_por_lista_blanca()
    {
        var m = await MontarAsync();
        var respuestas = Kit.Respuestas(glasgow: 14, extra: ",\"nivel\":\"2\",\"documento\":\"" + DocPaciente + "\",\"clave_libre\":\"x\"");
        var (ep, _) = Ep(m, 2, respuestas: respuestas);
        await GenerarAsync(m);
        var muestra = MuestrasDb(m).Single();

        var dto = await m.Svc.ParaEvaluarAsync(muestra.Id, true);
        var json = JsonSerializer.Serialize(dto);
        Assert.DoesNotContain("nivel", json);
        Assert.DoesNotContain("Nivel", json);
        Assert.DoesNotContain(DocPaciente, json);
        Assert.DoesNotContain(m.Paciente.NombreCompleto, json);
        Assert.DoesNotContain(m.K.Episodio(ep).Numero, json);
        Assert.DoesNotContain(ep.ToString(), json);
        Assert.DoesNotContain(typeof(MuestraCiegaDto).GetProperties(), p => p.Name.Contains("Nivel", StringComparison.OrdinalIgnoreCase)
            || p.Name.Contains("Profesional") || p.Name.Contains("Ocurrido") || p.Name.Contains("Secuencia") || p.Name.Contains("Episodio")
            || p.Name.Contains("Paciente"));

        using var r = JsonDocument.Parse(dto.RespuestasJson);
        Assert.Equal(new[] { "dolor_eva", "fc", "glasgow", "motivo_consulta", "spo2" }, r.RootElement.EnumerateObject().Select(x => x.Name).Order());
        Assert.Equal("14", r.RootElement.GetProperty("glasgow").GetString());

        // R8: lectura en la Capa 20 con el paciente del episodio (que no viaja), finalidad Auditoria y solo {muestraId}.
        var lectura = Assert.Single(m.Auditor.Lecturas);
        Assert.Equal((m.Paciente.Id, ObjetoClinicoTipo.Episodio, ep, AccesoClinicoFinalidad.Auditoria, TriajeConcordanciaService.Pantalla),
            (lectura.PacienteId, lectura.ObjetoTipo, lectura.ObjetoId, lectura.Finalidad, lectura.Pantalla));
        Assert.Equal("{\"muestraId\":\"" + muestra.Id + "\"}", lectura.DetalleJson);
    }

    [Fact]
    public void R3_recorte_quita_campos_de_identificacion_o_nivel_texto_y_encabezado()
    {
        const string schema = """
            {"header":{"institucion":"IPS"},"children":[{"type":"section","label":"Datos","children":[
              {"type":"field","name":"fc","label":"FC","fieldType":"number"},
              {"type":"field","name":"nombre_paciente","label":"Nombre","fieldType":"text"},
              {"type":"field","name":"x1","label":"Nivel sugerido","fieldType":"text"},
              {"type":"field","id":"ab12","label":"Peso","fieldType":"number"},
              {"type":"text","content":"Nivel 1 = rojo"}]}]}
            """;
        var (s, r) = TriajeConcordancia.RecortarCiego(schema, """{"fc":"90","nombre_paciente":"ANA","x1":"2","fld:ab12":"60","otra":"1"}""");
        Assert.Equal("""{"fc":"90","fld:ab12":"60"}""", r);
        Assert.DoesNotContain("IPS", s);
        Assert.DoesNotContain("Nivel", s);
        Assert.DoesNotContain("nombre_paciente", s);
        // Los formatos sembrados SET/ESI no pierden ningun campo (D-8E: lista de exclusiones vacia para ellos).
        foreach (var sembrado in new[] { SeedProtocolosTriaje.SchemaAdulto, SeedProtocolosTriaje.SchemaPediatria })
        {
            var (recortado, _) = TriajeConcordancia.RecortarCiego(sembrado, "{}");
            Assert.Equal(Regex.Matches(sembrado, "\"type\":\"field\"").Count, Regex.Matches(recortado, "\"type\":\"field\"").Count);
        }
    }

    // ---------- R4: registro ----------

    [Fact]
    public async Task R4_registrar_copia_el_original_solo_al_registrar_y_es_inmutable()
    {
        var m = await MontarAsync();
        Ep(m, 2);
        await GenerarAsync(m);
        var id = MuestrasDb(m).Single().Id;
        Assert.Null(MuestrasDb(m).Single().NivelOriginal);   // al muestrear no se copia

        var res = await m.Svc.RegistrarAsync(id, 3, true);
        Assert.Equal((3, 2, 1), (res.NivelCiego, res.NivelOriginal, res.Diferencia));
        var db = MuestrasDb(m).Single();
        Assert.Equal((3, 2, Kit.UsuarioA, Kit.Ahora), (db.NivelCiego!.Value, db.NivelOriginal!.Value, db.EvaluadorUsuarioId!.Value, db.EvaluadaEn!.Value));

        Assert.Equal(TriajeConcordanciaService.MsgYaEvaluada,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.RegistrarAsync(id, 2, true))).Message);
        Assert.Equal(TriajeConcordanciaService.MsgYaEvaluada,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.ParaEvaluarAsync(id, true))).Message);
        Assert.Equal(TriajeConcordanciaService.MsgYaEvaluada,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.DescartarAsync(id, "ya no", true))).Message);
        Assert.Equal(3, MuestrasDb(m).Single().NivelCiego);
        var audit = NuevoValor(m, "urgencias.kappa_evaluar")!;
        Assert.Contains("\"nivelCiego\":3", audit);
        Assert.Contains("\"nivelOriginal\":2", audit);
        Assert.DoesNotContain(m.Unidad.ToString(), audit);
    }

    [Fact]
    public async Task R4_el_mismo_profesional_no_evalua_y_un_evaluador_sin_profesional_si()
    {
        var m = await MontarAsync();
        var prof = m.K.Profesional("ENFERMERA TRIAJE").Id;
        Ep(m, 3, profesional: prof);
        await GenerarAsync(m);
        var id = MuestrasDb(m).Single().Id;
        TenantUser(m, prof);
        Assert.Equal(TriajeConcordanciaService.MsgMismoProfesional,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.RegistrarAsync(id, 3, true))).Message);
        Assert.Null(MuestrasDb(m).Single().NivelCiego);

        m.K.Tenant.UserId = Kit.UsuarioB;                      // Calidad: usuario sin profesional vinculado
        TenantUser(m, null);
        Assert.Equal(0, (await m.Svc.RegistrarAsync(id, 3, true)).Diferencia);
        Assert.Equal(TriajeConcordanciaService.MsgNivel,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.RegistrarAsync(id, 6, true))).Message);
    }

    // ---------- Q-8E-8: descartar ----------

    [Fact]
    public async Task Descartar_exige_motivo_borra_la_pendiente_y_audita()
    {
        var m = await MontarAsync();
        Ep(m, 3);
        await GenerarAsync(m);
        var id = MuestrasDb(m).Single().Id;
        Assert.Equal(TriajeConcordanciaService.MsgMotivo,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.DescartarAsync(id, "  ", true))).Message);
        await m.Svc.DescartarAsync(id, "Triaje de prueba", true);
        Assert.Empty(MuestrasDb(m));
        Assert.Equal(1, m.K.Auditorias("urgencias.kappa_descartar", id));
        using var db = m.K.Nuevo();
        Assert.Equal("Triaje de prueba", db.SuperAdminAuditLogs.AsNoTracking().Single(a => a.ActionName == "urgencias.kappa_descartar").Reason);
        Assert.Equal(TriajeConcordanciaService.MsgNoExiste,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => m.Svc.ParaEvaluarAsync(id, true))).Message);
    }

    // ---------- L10: aislamiento entre tenants (InMemory; tambien en Pg) ----------

    [Fact]
    public async Task Aislamiento_el_tenant_B_no_ve_no_evalua_ni_cuenta_las_muestras_de_A()
    {
        var db = Guid.NewGuid().ToString();
        var a = await MontarAsync(db);
        Ep(a, 3);
        await GenerarAsync(a);
        var id = MuestrasDb(a).Single().Id;
        var b = await MontarAsync(db, Kit.TenantB, "8E77002");
        Assert.Empty(MuestrasDb(b));
        Assert.Empty((await b.Svc.PanelAsync(a.Unidad, true)).Pendientes);
        Assert.Equal(TriajeConcordanciaService.MsgNoExiste,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => b.Svc.ParaEvaluarAsync(id, true))).Message);
        Assert.Equal(TriajeConcordanciaService.MsgNoExiste,
            (await Assert.ThrowsAsync<InvalidOperationException>(() => b.Svc.RegistrarAsync(id, 3, true))).Message);
        Assert.Null(MuestrasDb(a).Single().NivelCiego);
        Assert.Empty(b.Auditor.Lecturas);
    }

    // ---------- R5/R6: kappa en los indicadores ----------

    [Fact]
    public async Task R6_indicadores_muestran_kappa_matriz_pendientes_y_color_por_la_clave()
    {
        var m = await MontarAsync();
        foreach (var n in new[] { 1, 2, 3, 3, 4, 5 }) Ep(m, n);
        await GenerarAsync(m);
        var muestras = MuestrasDb(m);
        // Ciegos que reproducen el ejemplo calculado a mano (kappa 0.76) sobre 6 muestras.
        var original = new Dictionary<Guid, int>();
        using (var db = m.K.Nuevo())
            foreach (var x in muestras) original[x.Id] = db.Triajes.AsNoTracking().Single(t => t.Id == x.TriajeId).NivelFinal;
        var tresUsado = false;
        foreach (var x in muestras)
        {
            var o = original[x.Id];
            var ciego = o switch { 3 when !tresUsado => 3, 3 => 4, 5 => 4, _ => o };
            if (o == 3) tresUsado = true;
            await m.Svc.RegistrarAsync(x.Id, ciego, true);
        }
        Ep(m, 2);
        await GenerarAsync(m);                                  // una pendiente
        await m.K.PoliticaAsync(m.Suc.Id, p => p with { KpiUmbralesJson = """{"concordanciaKappa":{"objetivo":0.70,"alerta":0.70}}""" });

        var c = (await m.Kpi.GetResumenAsync(m.Unidad, Dia, Dia, true, true)).Calidad.Concordancia!;
        Assert.Equal((0.76m, 6, true), (c.Kappa.Valor!.Value, c.Kappa.N, c.Kappa.MuestraPequena));
        Assert.Equal((KpiSentido.MayorEsMejor, KpiSemaforo.Cumple, UrgenciasKpiClaves.ConcordanciaKappa), (c.Kappa.Sentido, c.Kappa.Semaforo, c.Kappa.Clave));
        Assert.Equal((1, 0), (c.Pendientes, c.FueraDeEscala));
        Assert.Equal(new[] { 0, 0, 1, 1, 0 }, c.Matriz[2]);

        await m.K.PoliticaAsync(m.Suc.Id, p => p with { KpiUmbralesJson = "{}" });
        var sin = (await m.Kpi.GetResumenAsync(m.Unidad, Dia, Dia, true, true)).Calidad.Concordancia!;
        Assert.Equal(KpiSemaforo.SinUmbral, sin.Kappa.Semaforo);
    }

    // ---------- R7/R8: export agregado de indicadores ----------

    [Fact]
    public async Task R7_CSV_agregado_sin_datos_de_paciente_ni_ids_con_auditoria_de_exportacion()
    {
        var m = await MontarAsync();
        var prof = m.K.Profesional("=CMD ENFERMERA").Id;   // defensa de formulas en el nombre del profesional
        var guids = new List<Guid> { m.Paciente.Id, m.Unidad, m.Suc.Id, m.Protocolo, prof };
        for (var i = 0; i < 3; i++)
        {
            var (e, t) = Ep(m, 3, profesional: prof);
            guids.Add(e);
            guids.Add(t);
        }
        await GenerarAsync(m);
        foreach (var x in MuestrasDb(m)) { guids.Add(x.Id); await m.Svc.RegistrarAsync(x.Id, 3, true); }

        var lineas = new List<string>();
        await foreach (var l in m.Kpi.ExportarIndicadoresCsvAsync(m.Unidad, Dia, Dia, true)) lineas.Add(l);
        var texto = string.Join("\n", lineas);

        Assert.Equal(UrgenciasKpiCsv.Encabezado, lineas[0]);
        Assert.All(lineas, l => Assert.Equal(10, l.Count(ch => ch == ';') - Regex.Matches(l, "\"[^\"]*\"").Sum(x => x.Value.Count(ch => ch == ';'))));
        Assert.StartsWith("15.3;Aviso de uso etico;;", lineas[^1]);
        Assert.Contains(lineas, l => l.StartsWith("15.1;"));
        Assert.Contains(lineas, l => l.StartsWith("15.3;Concordancia entre observadores (kappa);concordanciaKappa;"));
        Assert.Contains(lineas, l => l.StartsWith("15.3;Cambios de nivel por profesional;;\"'=CMD ENFERMERA; cambios 0\";"));
        foreach (var g in guids) Assert.DoesNotContain(g.ToString(), texto, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}", texto);
        Assert.DoesNotContain(DocPaciente, texto);
        Assert.DoesNotContain(m.Paciente.NombreCompleto, texto);
        Assert.DoesNotContain("URG-8E-", texto);

        var exp = Assert.Single(m.Auditor.Exportaciones);
        Assert.Equal((null, ObjetoClinicoTipo.Exportacion, UrgenciasKpiExportHttp.Pantalla, lineas.Count - 1),
            ((Guid?)exp.PacienteId, exp.ObjetoTipo, exp.Pantalla, exp.FilasExportadas));
        Assert.Equal("{\"unidadLocationId\":\"" + m.Unidad + "\",\"desde\":\"2026-12-04\",\"hasta\":\"2026-12-04\"}", exp.FiltrosJson);
    }

    [Fact]
    public async Task R7_export_sin_urgencias_kpis_no_escribe_ni_audita()
    {
        var m = await MontarAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var _ in m.Kpi.ExportarIndicadoresCsvAsync(m.Unidad, Dia, Dia, false)) { }
        });
        Assert.Empty(m.Auditor.Exportaciones);
    }

    [Fact]
    public void R7_plan_HTTP_403_400_y_ok_con_rango_por_defecto_y_nombre()
    {
        var ahora = new DateTimeOffset(2026, 12, 6, 15, 4, 5, TimeSpan.Zero);   // 10:04:05 en Colombia
        var unidad = Guid.NewGuid();
        var sin = UrgenciasKpiExportHttp.Preparar(Permisos(null, "urgencias", "urgencias.kappa"), new(unidad, null, null), ahora);
        Assert.Equal((UrgenciasExportResultado.Prohibido, UrgenciasKpiService.MsgSinPermisoKpis), (sin.Resultado, sin.Mensaje));
        Assert.Equal(UrgenciasExportResultado.Invalido,
            UrgenciasKpiExportHttp.Preparar(Permisos(null, "urgencias.kpis"), new(null, null, null), ahora).Resultado);
        var largo = UrgenciasKpiExportHttp.Preparar(Permisos(null, "urgencias.kpis"), new(unidad, new DateOnly(2026, 1, 1), new DateOnly(2026, 6, 1)), ahora);
        Assert.Equal((UrgenciasExportResultado.Invalido, UrgenciasKpiService.MsgRango), (largo.Resultado, largo.Mensaje));
        Assert.Equal(UrgenciasExportResultado.Invalido, UrgenciasKpiExportHttp.Preparar(Permisos(null, "urgencias.kpis"),
            new(unidad, new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 1)), ahora).Resultado);
        var ok = UrgenciasKpiExportHttp.Preparar(Permisos("Owner"), new(unidad, null, null), ahora);
        Assert.Equal((UrgenciasExportResultado.Ok, unidad, new DateOnly(2026, 11, 30), new DateOnly(2026, 12, 6)), (ok.Resultado, ok.UnidadId, ok.Desde, ok.Hasta));
        Assert.Equal("urgencias-indicadores-URG-20261130-20261206-100405.csv", UrgenciasKpiExportHttp.NombreArchivo("URG", ok.Desde, ok.Hasta, ahora));
    }

    private sealed class AuditorFalso : IClinicalReadAuditor
    {
        public List<LecturaClinicaCmd> Lecturas { get; } = [];
        public List<ExportacionClinicaCmd> Exportaciones { get; } = [];
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default)
        {
            Lecturas.Add(cmd);
            return Task.CompletedTask;
        }
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default)
        {
            Exportaciones.Add(cmd);
            return Task.CompletedTask;
        }
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
