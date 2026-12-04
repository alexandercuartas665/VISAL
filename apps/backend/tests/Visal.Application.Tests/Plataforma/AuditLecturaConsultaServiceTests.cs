using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;

namespace Visal.Application.Tests.Plataforma;

/// <summary>Capa 20 Ola 1 (H1): grid, resumen por usuario, historial del paciente, Consola SQL, CSV y aislamiento.</summary>
public sealed class AuditLecturaConsultaServiceTests
{
    private static readonly DateTimeOffset Base = new(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);

    private static AuditLecturaFiltro Filtro(DateTimeOffset desde, DateTimeOffset hasta, Guid? paciente = null, Guid? usuario = null,
        bool sinRelacion = false, bool emergencia = false, AccesoClinicoAccion? accion = null, string? pantalla = null, string? texto = null, Guid? sucursal = null) =>
        new(paciente, usuario, null, accion, null, sinRelacion, emergencia, null, pantalla, AuditLecturaFuente.AuditLectura, sucursal, texto, desde, hasta);

    [Fact]
    public async Task Lista_desc_paginada_con_nombre_y_documento_enmascarado()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var u = kit.PlatformUser(nombre: "Dra Diaz");
        var pac = kit.Paciente("1045987654");
        for (var i = 0; i < 5; i++) kit.Fila(u.Id, pac.Id, Base.AddMinutes(i), numero: $"HC-{i}");

        var p1 = await kit.Consulta.ListarAsync(Filtro(Base.AddDays(-1), Base.AddDays(1)), 1, 2);
        Assert.Equal(5, p1.Total);
        Assert.Equal(new[] { "HC-4", "HC-3" }, p1.Items.Select(x => x.ObjetoNumero));
        Assert.Equal("Dra Diaz", p1.Items[0].UsuarioNombre);
        Assert.Equal("CC 10********", p1.Items[0].PacienteDocumentoEnmascarado);
        var p3 = await kit.Consulta.ListarAsync(Filtro(Base.AddDays(-1), Base.AddDays(1)), 3, 2);
        Assert.Equal("HC-0", Assert.Single(p3.Items).ObjetoNumero);
    }

    [Fact]
    public async Task Filtros_sin_relacion_excluye_filas_sin_paciente_emergencia_usuario_pantalla_y_texto()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var u1 = kit.PlatformUser(nombre: "U1");
        var u2 = kit.PlatformUser(nombre: "U2");
        var pac = kit.Paciente("555");
        kit.Fila(u1.Id, pac.Id, Base, relacion: false, numero: "HC-SINREL");
        kit.Fila(u1.Id, Guid.Empty, Base, accion: AccesoClinicoAccion.Exportacion, relacion: false, numero: null, pantalla: "GET /export.csv", objeto: ObjetoClinicoTipo.Exportacion);
        kit.Fila(u2.Id, pac.Id, Base, emergencia: Guid.NewGuid(), relacion: false, numero: "HC-BTG", pantalla: "/urgencias");
        kit.Fila(u2.Id, pac.Id, Base, numero: "HC-OK");
        var d = Base.AddHours(-1);
        var h = Base.AddHours(1);

        var sinRel = await kit.Consulta.ListarAsync(Filtro(d, h, sinRelacion: true), 1, 50);
        Assert.Equal(new[] { "HC-BTG", "HC-SINREL" }, sinRel.Items.Select(x => x.ObjetoNumero).OrderBy(x => x));
        Assert.Equal("HC-BTG", Assert.Single((await kit.Consulta.ListarAsync(Filtro(d, h, emergencia: true), 1, 50)).Items).ObjetoNumero);
        Assert.Equal(2, (await kit.Consulta.ListarAsync(Filtro(d, h, usuario: u1.Id), 1, 50)).Total);
        Assert.Equal("HC-BTG", Assert.Single((await kit.Consulta.ListarAsync(Filtro(d, h, pantalla: "URGEN"), 1, 50)).Items).ObjetoNumero);
        Assert.Equal(3, (await kit.Consulta.ListarAsync(Filtro(d, h, texto: "555"), 1, 50)).Total);   // documento exacto
        Assert.Equal("HC-OK", Assert.Single((await kit.Consulta.ListarAsync(Filtro(d, h, texto: "hc-ok"), 1, 50)).Items).ObjetoNumero);
        Assert.Equal(1, (await kit.Consulta.ListarAsync(Filtro(d, h, accion: AccesoClinicoAccion.Exportacion), 1, 50)).Total);
    }

    [Fact]
    public async Task Filtro_por_sede_usa_los_usuarios_asignados()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var sede = Guid.NewGuid();
        var otra = Guid.NewGuid();
        var uSede = kit.PlatformUser(); kit.Miembro(uSede.Id, sucursalId: sede);
        var uAdicional = kit.PlatformUser();
        var tuAd = kit.Miembro(uAdicional.Id, sucursalId: otra);
        kit.Db.TenantUserSucursales.Add(new TenantUserSucursal { TenantId = kit.TenantId, TenantUserId = tuAd.Id, SucursalId = sede });
        kit.Db.SaveChanges();
        var uOtra = kit.PlatformUser(); kit.Miembro(uOtra.Id, sucursalId: otra);
        var pac = kit.Paciente("777");
        kit.Fila(uSede.Id, pac.Id, Base);
        kit.Fila(uAdicional.Id, pac.Id, Base);
        kit.Fila(uOtra.Id, pac.Id, Base);

        var r = await kit.Consulta.ListarAsync(Filtro(Base.AddHours(-1), Base.AddHours(1), sucursal: sede), 1, 50);
        Assert.Equal(2, r.Total);
        Assert.DoesNotContain(r.Items, x => x.UsuarioId == uOtra.Id);
    }

    [Fact]
    public async Task Rango_mayor_a_93_dias_se_rechaza_pero_el_historial_del_paciente_no_tiene_tope()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var u = kit.PlatformUser();
        var pac = kit.Paciente("888");
        kit.Fila(u.Id, pac.Id, Base.AddDays(-400));
        kit.Fila(u.Id, pac.Id, Base);
        kit.Fila(u.Id, kit.Paciente("889").Id, Base);

        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Consulta.ListarAsync(Filtro(Base.AddDays(-94), Base), 1, 50));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Consulta.ResumenPorUsuarioAsync(Base.AddDays(-94), Base));
        await Assert.ThrowsAsync<InvalidOperationException>(() => kit.Consulta.ListarAsync(Filtro(Base, Base.AddDays(-1)), 1, 50));
        Assert.Equal(2, (await kit.Consulta.ListarAsync(Filtro(Base.AddDays(-93), Base), 1, 50)).Total); // 93 dias exactos si

        var hist = await kit.Consulta.GetHistorialPacienteAsync(pac.Id, 1, 50);
        Assert.Equal(2, hist.Total);
    }

    [Fact]
    public async Task Resumen_por_usuario_cuenta_lecturas_sin_relacion_emergencia_exportaciones_y_pacientes()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var u = kit.PlatformUser(nombre: "Enf Rojas");
        var p1 = kit.Paciente("1");
        var p2 = kit.Paciente("2");
        kit.Fila(u.Id, p1.Id, Base);
        kit.Fila(u.Id, p1.Id, Base, relacion: false);
        kit.Fila(u.Id, p2.Id, Base, relacion: false, emergencia: Guid.NewGuid());
        kit.Fila(u.Id, Guid.Empty, Base, accion: AccesoClinicoAccion.Exportacion, relacion: false, objeto: ObjetoClinicoTipo.Exportacion);

        var r = Assert.Single(await kit.Consulta.ResumenPorUsuarioAsync(Base.AddHours(-1), Base.AddHours(1)));
        Assert.Equal("Enf Rojas", r.UsuarioNombre);
        Assert.Equal(3, r.Lecturas);
        Assert.Equal(2, r.SinRelacion);
        Assert.Equal(1, r.BajoEmergencia);
        Assert.Equal(1, r.Exportaciones);
        Assert.Equal(2, r.PacientesDistintos);
    }

    [Fact]
    public async Task Consola_sql_solo_trae_las_del_tenant()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var u = Guid.NewGuid();
        kit.Db.SqlConsoleLogs.Add(new SqlConsoleLog { Id = Guid.NewGuid(), TenantId = PlataformaTestKit.TenantA, UserId = u, UserName = "a", Query = "select 1", ExecutedAt = Base });
        kit.Db.SqlConsoleLogs.Add(new SqlConsoleLog { Id = Guid.NewGuid(), TenantId = PlataformaTestKit.TenantB, UserId = u, UserName = "b", Query = "select 2", ExecutedAt = Base });
        kit.Db.SqlConsoleLogs.Add(new SqlConsoleLog { Id = Guid.NewGuid(), TenantId = null, UserId = u, UserName = "sa", Query = "select 3", ExecutedAt = Base });
        kit.Db.SaveChanges();

        var r = await kit.Consulta.ListarConsolaSqlAsync(Base.AddHours(-1), Base.AddHours(1), null);
        Assert.Equal("select 1", Assert.Single(r).Query);
        Assert.Empty(await kit.Consulta.ListarConsolaSqlAsync(Base.AddHours(-1), Base.AddHours(1), Guid.NewGuid()));
    }

    [Fact]
    public async Task Csv_tiene_encabezado_y_una_linea_por_fila_con_etiquetas_de_usuario()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var u = kit.PlatformUser(nombre: "Dr; Perez");
        var pac = kit.Paciente("1045");
        kit.Fila(u.Id, pac.Id, Base, relacion: false, finalidad: AccesoClinicoFinalidad.Desconocida, numero: "HC-1");
        kit.Fila(u.Id, Guid.Empty, Base.AddMinutes(1), accion: AccesoClinicoAccion.Intercambio, objeto: ObjetoClinicoTipo.Exportacion, numero: null);

        var lineas = new List<string>();
        await foreach (var l in kit.Consulta.ExportarCsvAsync(Filtro(Base.AddHours(-1), Base.AddHours(1)))) lineas.Add(l);

        Assert.Equal(3, lineas.Count);
        Assert.StartsWith("Ocurrido;Usuario;Paciente;", lineas[0]);
        Assert.Contains("Envio a otra entidad", lineas[1]);
        Assert.Contains(";-;", lineas[1]); // sin paciente -> relacion "-"
        Assert.Contains("\"Dr; Perez\"", lineas[2]);
        Assert.Contains("Sin finalidad declarada", lineas[2]);
        Assert.Contains("CC 10**", lineas[2]);
        Assert.DoesNotContain("1045", lineas[2]);
    }

    [Fact]
    public async Task Aislamiento_otro_tenant_no_ve_las_lecturas()
    {
        var db = Guid.NewGuid().ToString();
        var a = new PlataformaTestKit(PlataformaTestKit.TenantA, db);
        var b = new PlataformaTestKit(PlataformaTestKit.TenantB, db);
        var u = a.PlatformUser();
        var pac = a.Paciente("123");
        a.Fila(u.Id, pac.Id, Base);

        Assert.Equal(1, (await a.Consulta.ListarAsync(Filtro(Base.AddHours(-1), Base.AddHours(1)), 1, 50)).Total);
        Assert.Equal(0, (await b.Consulta.ListarAsync(Filtro(Base.AddHours(-1), Base.AddHours(1)), 1, 50)).Total);
        Assert.Equal(0, (await b.Consulta.GetHistorialPacienteAsync(pac.Id, 1, 50)).Total);
        Assert.Empty(await b.Consulta.ResumenPorUsuarioAsync(Base.AddHours(-1), Base.AddHours(1)));
    }

    [Theory]
    [InlineData("CC", "1045987654", "CC 10********")]
    [InlineData("TI", "12", "TI 12**")]
    [InlineData(null, "7", "7**")]
    public void Enmascarar_documento(string? tipo, string numero, string esperado) =>
        Assert.Equal(esperado, AuditLecturaConsultaService.Enmascarar(tipo, numero));
}
