using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>IMP-118: carga de servicios por Excel en modo Agregar o Actualizar.</summary>
public sealed class CargaServiciosTests
{
    private static readonly Guid Tenant = Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddd18");
    private static readonly Guid Actor = Guid.NewGuid();

    private sealed class FakeTenant : ITenantContext
    {
        public Guid? TenantId => Tenant;
        public Guid? UserId => Actor;
        public Guid? SucursalId => null;
    }

    private readonly VisalDbContext _db = new(new DbContextOptionsBuilder<VisalDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, new FakeTenant());
    private readonly AseguradoraService _svc;
    private readonly Guid _contrato;

    public CargaServiciosTests()
    {
        _svc = new AseguradoraService(new TestDbContextFactory(_db, new FakeTenant()), new FakeTenant());
        var ase = new Aseguradora { TenantId = Tenant, Codigo = "EPS1", Tipo = "EPS", Nombre = "EPS UNO" };
        _db.Aseguradoras.Add(ase);
        var c = new ContratoAseguradora { TenantId = Tenant, AseguradoraId = ase.Id, CodigoContrato = "CT-1", Estado = "ACTIVO" };
        _db.ContratosAseguradora.Add(c);
        _db.SaveChanges();
        _contrato = c.Id;
    }

    private ServicioContrato Servicio(string? codigo, decimal? tarifa, string desc = "SERVICIO", Guid? contrato = null, Guid? paquete = null)
    {
        var s = new ServicioContrato { TenantId = Tenant, ContratoId = contrato ?? _contrato, CodigoServicio = codigo, Descripcion = desc, Tarifa = tarifa, Sede = "CALI", PaqueteId = paquete };
        _db.ServiciosContrato.Add(s);
        _db.SaveChanges();
        return s;
    }

    private static ServicioImportRow Fila(string? codigo = null, string? desc = null, decimal? tarifa = null, Guid? id = null, string? sede = null,
        string? paquete = null, string? contrato = null, string? invalida = null, int fila = 2) =>
        new(contrato, sede, null, paquete, codigo, null, desc, tarifa, null, null, null, null, null, IdServicio: id?.ToString(), Fila: fila, TarifaInvalida: invalida);

    private Task<ServicioCargaResultado> Aplicar(ServicioCargaModo modo, params ServicioImportRow[] filas) => _svc.AplicarCargaServiciosAsync(_contrato, modo, filas, Actor);
    private Task<ServicioCargaResultado> Previa(ServicioCargaModo modo, params ServicioImportRow[] filas) => _svc.PrevisualizarCargaServiciosAsync(_contrato, modo, filas);
    private ServicioContrato Leer(Guid id) => _db.ServiciosContrato.AsNoTracking().Single(s => s.Id == id);
    private int Total => _db.ServiciosContrato.AsNoTracking().Count();

    [Fact]
    public async Task Sin_modo_no_se_carga_nada()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Aplicar(default, Fila("890201", "X", 1)));
        Assert.Equal(0, Total);
    }

    [Fact]
    public async Task Previsualizar_no_guarda()
    {
        var s = Servicio("890201", 45000);
        var act = await Previa(ServicioCargaModo.Actualizar, Fila("890201", tarifa: 48000));
        Assert.Equal(1, act.Cambian);
        var agr = await Previa(ServicioCargaModo.Agregar, Fila("999", "NUEVO", 10));
        Assert.Equal(1, agr.Nuevos);
        Assert.Equal(45000, Leer(s.Id).Tarifa);
        Assert.Equal(1, Total);
    }

    [Fact]
    public async Task Actualizar_por_codigo_unico_cambia_solo_lo_que_trae_y_no_crea()
    {
        var s = Servicio("890201", 45000, "CONSULTA");
        var otro = Servicio("890301", 10000, "CONTROL");

        var r = await Aplicar(ServicioCargaModo.Actualizar, Fila(" 890201 ", tarifa: 48000), Fila("777777", "NO ESTA", 5, fila: 3));

        Assert.Equal((1, 1, 0), (r.Cambian, r.Omitidas, r.Nuevos));
        var ok = Leer(s.Id);
        Assert.Equal((48000m, "CONSULTA", "CALI"), (ok.Tarifa, ok.Descripcion, ok.Sede)); // celda vacia = no cambia
        Assert.Equal(10000, Leer(otro.Id).Tarifa);
        Assert.Equal(2, Total);
        var c = Assert.Single(r.Filas.Single(f => f.Estado == ServicioCargaEstado.Cambia).Cambios);
        Assert.Equal(("Tarifa", "$ 45.000", "$ 48.000", false), (c.Campo, c.Antes, c.Despues, c.Llamativo));
    }

    [Fact]
    public async Task Codigo_repetido_no_se_toca_por_codigo_pero_si_por_identificador()
    {
        var a = Servicio("890101", 91481, "PAQUETE A");
        var b = Servicio("890101", 318994, "PAQUETE B");

        var r = await Aplicar(ServicioCargaModo.Actualizar, Fila("890101", tarifa: 1));
        Assert.Equal((0, 1), (r.Cambian, r.Omitidas));
        Assert.Contains("repetido 2 veces", r.Filas[0].Motivo);

        r = await Aplicar(ServicioCargaModo.Actualizar, Fila("890101", tarifa: 320000, id: b.Id));
        Assert.Equal(1, r.Cambian);
        Assert.Equal((91481m, 320000m), (Leer(a.Id).Tarifa, Leer(b.Id).Tarifa));
    }

    [Fact]
    public async Task Identificador_de_otro_contrato_no_se_actualiza()
    {
        var c2 = new ContratoAseguradora { TenantId = Tenant, AseguradoraId = _db.Aseguradoras.Single().Id, CodigoContrato = "CT-2", Estado = "ACTIVO" };
        _db.ContratosAseguradora.Add(c2);
        _db.SaveChanges();
        var ajeno = Servicio("890201", 100, contrato: c2.Id);
        Servicio("890201", 200);

        var r = await Aplicar(ServicioCargaModo.Actualizar, Fila("890201", tarifa: 999, id: ajeno.Id, contrato: "CT-2"));

        Assert.Equal((0, 1), (r.Cambian, r.Omitidas));
        Assert.Equal(100, Leer(ajeno.Id).Tarifa);
        Assert.Contains(r.Avisos, a => a.Contains("CT-2"));
    }

    [Fact]
    public async Task Dos_filas_sobre_el_mismo_servicio_no_se_aplican()
    {
        var s = Servicio("890201", 100);
        var r = await Aplicar(ServicioCargaModo.Actualizar, Fila("890201", tarifa: 200), Fila("890201", tarifa: 300, id: s.Id, fila: 3));
        Assert.Equal((0, 2), (r.Cambian, r.Omitidas));
        Assert.Equal(100, Leer(s.Id).Tarifa);
    }

    [Fact]
    public async Task Tarifa_ilegible_paquete_inexistente_y_texto_largo_se_omiten_con_motivo()
    {
        var s = Servicio("890201", 100);
        var r = await Aplicar(ServicioCargaModo.Actualizar, Fila("890201", invalida: "abc"));
        Assert.Contains("abc", r.Filas[0].Motivo);
        r = await Aplicar(ServicioCargaModo.Actualizar, Fila("890201", tarifa: 5, paquete: "NOEXISTE"));
        Assert.Contains("NOEXISTE", r.Filas[0].Motivo);
        r = await Aplicar(ServicioCargaModo.Actualizar, Fila("890201", desc: new string('x', 301), tarifa: 5));
        Assert.Contains("muy largo", r.Filas[0].Motivo);
        Assert.Equal(100, Leer(s.Id).Tarifa);
    }

    [Fact]
    public async Task Cambio_de_tarifa_grande_se_marca()
    {
        Servicio("890201", 45000);
        var r = await Previa(ServicioCargaModo.Actualizar, Fila("890201", tarifa: 450000));
        Assert.True(r.Filas[0].Cambios[0].Llamativo);
    }

    [Fact]
    public async Task Agregar_crea_lo_nuevo_y_no_duplica_lo_que_ya_esta()
    {
        var paq = new Paquete { TenantId = Tenant, Codigo = "P1", Nombre = "PAQUETE 1" };
        _db.Paquetes.Add(paq);
        _db.SaveChanges();
        var s = Servicio("890201", 45000, "CONSULTA");

        var r = await Aplicar(ServicioCargaModo.Agregar,
            Fila("890201", "consulta", 99999, sede: "CALI"),                       // igual, solo cambia la tarifa
            Fila("890201", "CONSULTA", 1, id: s.Id, fila: 3),                      // trae el identificador de uno que ya esta
            Fila("890201", "CONSULTA", 70000, sede: "CALI", paquete: "p1", fila: 4), // mismo codigo en un paquete: es otro
            Fila("890301", "CONTROL", 30000, fila: 5));

        Assert.Equal((2, 2, 0), (r.Nuevos, r.Omitidas, r.Cambian));
        Assert.Equal(3, Total);
        Assert.Equal(45000, Leer(s.Id).Tarifa);
        Assert.Contains(r.Avisos, a => a.Contains("modo Actualizar"));
        Assert.Equal(paq.Id, _db.ServiciosContrato.AsNoTracking().Single(x => x.Tarifa == 70000).PaqueteId);
    }

    [Fact]
    public async Task El_archivo_de_servicios_actuales_vuelve_a_entrar_sin_cambios_y_con_los_que_se_editen()
    {
        var a = Servicio("890101", 91481.5m, "VISITA A");
        var b = Servicio("890101", 318994, "VISITA B");
        var sinCodigo = Servicio(null, 20, "SIN CODIGO");
        var lista = await _svc.ListServiciosAsync(_contrato, null);
        var excel = ServicioCargaExcel.Exportar(lista, "CT-1");

        var igual = await _svc.PrevisualizarCargaServiciosAsync(_contrato, ServicioCargaModo.Actualizar, ServicioCargaExcel.Leer(new MemoryStream(excel)));
        Assert.Equal((0, 3, 0), (igual.Cambian, igual.SinCambios, igual.Omitidas));
        Assert.Empty(igual.Avisos);

        using var wb = new XLWorkbook(new MemoryStream(excel));
        var ws = wb.Worksheet(1);
        var col = ws.Row(1).CellsUsed().ToDictionary(c => c.GetString(), c => c.Address.ColumnNumber);
        var fila = ws.RowsUsed().Skip(1).Single(r => r.Cell(col[ServicioCargaExcel.ColId]).GetString() == b.Id.ToString());
        fila.Cell(col["TARIFA"]).Value = "$ 320.000";
        fila.Cell(col["COD MODALIDAD ATENCION"]).Value = "03";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;

        var r = await _svc.AplicarCargaServiciosAsync(_contrato, ServicioCargaModo.Actualizar, ServicioCargaExcel.Leer(ms), Actor);
        Assert.Equal(1, r.Cambian);
        Assert.Equal((320000m, "03"), (Leer(b.Id).Tarifa, Leer(b.Id).ModalidadFacturacion));
        Assert.Equal((91481.5m, 20m), (Leer(a.Id).Tarifa, Leer(sinCodigo.Id).Tarifa));
    }

    [Fact]
    public void Plantilla_se_puede_leer_y_un_archivo_ajeno_no()
    {
        Assert.Equal(65000, Assert.Single(ServicioCargaExcel.Leer(new MemoryStream(ServicioCargaExcel.Plantilla()))).Tarifa);
        using var wb = new XLWorkbook();
        wb.Worksheets.Add("X").Cell(1, 1).Value = "OTRA COSA";
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        ms.Position = 0;
        Assert.Throws<InvalidOperationException>(() => ServicioCargaExcel.Leer(ms));
    }

    [Theory]
    [InlineData("65000", 65000)]
    [InlineData("$ 318.994", 318994)]
    [InlineData("1.343.504", 1343504)]
    [InlineData("318994,50", 318994.50)]
    [InlineData("1.234.567,89", 1234567.89)]
    [InlineData("65,000.00", 65000)]
    [InlineData("91481.5", 91481.5)]
    public void Tarifa_en_texto(string texto, double esperado) => Assert.Equal((decimal)esperado, ServicioCargaExcel.ParseTarifa(texto));

    [Theory]
    [InlineData("abc")]
    [InlineData("12 pesos")]
    [InlineData(".")]
    public void Tarifa_que_no_es_numero(string texto) => Assert.Null(ServicioCargaExcel.ParseTarifa(texto));
}
