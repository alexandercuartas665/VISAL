using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Visal.Application.Common;
using Visal.Application.Tenancy.Reportes;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Reportes;

/// <summary>Indice de Morbilidad por mes: conteo, filtros por sede/EPS/contrato y diseno del Excel.</summary>
public sealed class ReporteMorbilidadTests
{
    private static readonly Guid TenantA = Guid.Parse("a1a1a1a1-5555-2222-3333-444444444444");
    private static readonly Guid TenantB = Guid.Parse("b2b2b2b2-5555-2222-3333-444444444444");

    private sealed class Tc : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class Escena
    {
        public required VisalDbContext Ctx { get; init; }
        public required Tc Tenant { get; init; }
        public Guid Pasto = Guid.NewGuid();
        public Guid Cali = Guid.NewGuid();
        public Guid Famisanar = Guid.NewGuid();
        public Guid OtraEps = Guid.NewGuid();
        public Guid Contributivo = Guid.NewGuid();
        public Guid Subsidiado = Guid.NewGuid();
        public Guid ContratoOtra = Guid.NewGuid();
        public Guid ServicioContributivo = Guid.NewGuid();

        public ReporteMorbilidadFuente Fuente() => new(new TestDbContextFactory(Ctx, Tenant), Tenant);

        public Paciente Paciente(string doc, string? cie = "I698", string? dx = "SECUELAS", bool prueba = false, Guid? sede = null, Guid? eps = null)
        {
            var p = new Paciente
            {
                Id = Guid.NewGuid(), TenantId = Tenant.TenantId!.Value, TipoDocumento = "CC", NumeroDocumento = doc, NombreCompleto = doc,
                Cie10Codigo = cie, DiagnosticoPrincipal = dx, EsPrueba = prueba, SedeAtencionId = sede, AseguradoraId = eps,
            };
            Ctx.Pacientes.Add(p);
            return p;
        }

        public HistoriaClinica Hc(Paciente p, DateTimeOffset fecha, HistoriaClinicaEstado estado = HistoriaClinicaEstado.Cerrada)
        {
            var h = new HistoriaClinica
            {
                Id = Guid.NewGuid(), TenantId = p.TenantId, PacienteId = p.Id, FormDefinitionId = Guid.NewGuid(),
                ValoresJson = "{}", Estado = estado, FechaApertura = fecha, FechaAtencion = fecha,
            };
            Ctx.HistoriasClinicas.Add(h);
            return h;
        }

        public void Atender(Paciente p, DateTimeOffset fecha, string sede, string eps, string contrato, Guid? servicio = null,
            HistoriaClinicaEstado estado = HistoriaClinicaEstado.Cerrada)
        {
            var h = Hc(p, fecha, estado);
            var a = new Asignacion
            {
                Id = Guid.NewGuid(), TenantId = p.TenantId, LoteId = Guid.NewGuid(), PacienteId = p.Id, Sucursal = sede,
                ServicioId = (servicio ?? Guid.NewGuid()).ToString(), NombreServicio = "S", TipoServicio = "T", Cantidad = 1,
                ContratoCodigo = contrato, AseguradoraNombre = eps, MesVigencia = 9, FechaInicio = new DateOnly(2026, 9, 1),
            };
            var t = new AsignacionTurno { Id = Guid.NewGuid(), TenantId = p.TenantId, AsignacionId = a.Id, ProfesionalId = Guid.NewGuid(), Cantidad = 1 };
            var s = new AsignacionTurnoSesion { Id = Guid.NewGuid(), TenantId = p.TenantId, AsignacionTurnoId = t.Id };
            Ctx.AddRange(a, t, s, new AsignacionTurnoSesionHc { Id = Guid.NewGuid(), TenantId = p.TenantId, SesionId = s.Id, HistoriaClinicaId = h.Id });
        }
    }

    private static Escena Crear()
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var tc = new Tc { TenantId = TenantA };
        var e = new Escena { Ctx = new VisalDbContext(opts, tc), Tenant = tc };
        e.Ctx.AddRange(
            new Sucursal { Id = e.Pasto, TenantId = TenantA, Codigo = "P", Nombre = "PASTO", Activo = true },
            new Sucursal { Id = e.Cali, TenantId = TenantA, Codigo = "C", Nombre = "SANTIAGO DE CALI", Activo = true },
            new Aseguradora { Id = e.Famisanar, TenantId = TenantA, Codigo = "F", Nombre = "FAMISANAR", Nit = "1" },
            new Aseguradora { Id = e.OtraEps, TenantId = TenantA, Codigo = "O", Nombre = "OTRA EPS", Nit = "2" },
            new ContratoAseguradora { Id = e.Contributivo, TenantId = TenantA, AseguradoraId = e.Famisanar, CodigoContrato = "Famisanar Contributivo", Estado = "ACTIVO" },
            new ContratoAseguradora { Id = e.Subsidiado, TenantId = TenantA, AseguradoraId = e.Famisanar, CodigoContrato = "Famisanar subsidiado", Estado = "ACTIVO" },
            new ContratoAseguradora { Id = e.ContratoOtra, TenantId = TenantA, AseguradoraId = e.OtraEps, CodigoContrato = "OTRO-1", Estado = "ACTIVO" },
            new ServicioContrato { Id = e.ServicioContributivo, TenantId = TenantA, ContratoId = e.Contributivo, CodigoServicio = "S1", Descripcion = "S" },
            new Diagnostico { Id = Guid.NewGuid(), TenantId = TenantA, Codigo = "I698", Nombre = "SECUELAS OFICIAL", Habilitado = true });
        return e;
    }

    private static DateTimeOffset Dia(int mes, int dia, int hora = 10) => new(2026, mes, dia, hora, 0, 0, TimeSpan.FromHours(-5));

    private static ReporteHojaDef Hoja(params ReporteFiltroDef[] filtros)
    {
        var def = MorbilidadBlueprint.Crear().Hojas[0];
        return def with { Filtros = [new(ReporteMorbilidad.CampoFechaAtencion, ReporteFiltroOp.Between, ["2026-09-01", "2026-10-31"]), .. filtros] };
    }

    private static ReporteFiltroDef Eq(string campo, Guid id) => new(campo, ReporteFiltroOp.Eq, [id.ToString()]);

    private static int Total(ReporteHojaResultado r, int bloque) =>
        (int)r.Filas.Single(f => Equals(f[bloque * 3], ReporteMorbilidad.SumaTotal))[(bloque * 3) + 1]!;

    [Fact]
    public async Task Cuenta_una_vez_al_paciente_por_mes_y_solo_hc_cerradas()
    {
        var e = Crear();
        var p1 = e.Paciente("1");
        var p2 = e.Paciente("2", "G20X", "PARKINSON");
        e.Atender(p1, Dia(9, 1), "PASTO", "FAMISANAR", "Famisanar Contributivo");
        e.Atender(p1, Dia(9, 20), "PASTO", "FAMISANAR", "Famisanar Contributivo");
        e.Atender(p1, Dia(9, 30, 23), "PASTO", "FAMISANAR", "Famisanar Contributivo"); // 11 p.m. de Colombia = octubre en UTC
        e.Atender(p2, Dia(9, 5), "PASTO", "FAMISANAR", "Famisanar Contributivo", estado: HistoriaClinicaEstado.Abierta);
        e.Atender(p2, Dia(9, 6), "PASTO", "FAMISANAR", "Famisanar Contributivo", estado: HistoriaClinicaEstado.Inactiva);
        e.Atender(e.Paciente("3", prueba: true), Dia(9, 6), "PASTO", "FAMISANAR", "Famisanar Contributivo");
        await e.Ctx.SaveChangesAsync();

        var r = await e.Fuente().EjecutarAsync(Hoja());

        Assert.Equal(["Septiembre 2026", "", "Octubre 2026"], r.GruposColumna!.Select(g => g.Titulo));
        Assert.Equal(["CIE10 principal", "Px's Atendidos", "", "CIE10 principal", "Px's Atendidos"], r.Columnas);
        Assert.Equal("SECUELAS OFICIAL", r.Filas[0][0]); // nombre del catalogo, no el texto de la ficha
        Assert.Equal(1, Total(r, 0));
        Assert.Equal(0, Total(r, 1));
    }

    [Fact]
    public async Task Filtra_por_sede_eps_y_contrato_de_la_asignacion()
    {
        var e = Crear();
        e.Atender(e.Paciente("1"), Dia(9, 1), "PASTO", "FAMISANAR", "Famisanar Contributivo");
        // Contrato renombrado: la asignacion vieja guarda "Contributivo"; se ubica por el servicio.
        e.Atender(e.Paciente("2"), Dia(9, 2), "Pasto", "FAMISANAR", "Contributivo", e.ServicioContributivo);
        e.Atender(e.Paciente("3"), Dia(9, 3), "PASTO", "FAMISANAR", "Famisanar subsidiado");
        e.Atender(e.Paciente("4"), Dia(9, 4), "SANTIAGO DE CALI", "FAMISANAR", "Famisanar Contributivo");
        e.Atender(e.Paciente("5"), Dia(9, 5), "PASTO", "OTRA EPS", "OTRO-1");
        await e.Ctx.SaveChangesAsync();
        var f = e.Fuente();

        Assert.Equal(5, Total(await f.EjecutarAsync(Hoja()), 0));
        Assert.Equal(4, Total(await f.EjecutarAsync(Hoja(Eq("sede_id", e.Pasto))), 0));
        Assert.Equal(3, Total(await f.EjecutarAsync(Hoja(Eq("sede_id", e.Pasto), Eq("eps_id", e.Famisanar))), 0));
        Assert.Equal(2, Total(await f.EjecutarAsync(Hoja(Eq("sede_id", e.Pasto), Eq("eps_id", e.Famisanar), Eq("contrato_id", e.Contributivo))), 0));
        Assert.Equal(0, Total(await f.EjecutarAsync(Hoja(Eq("eps_id", e.OtraEps), Eq("contrato_id", e.Contributivo))), 0));
    }

    [Fact]
    public async Task Sede_eps_y_contrato_deben_cumplirse_en_la_misma_atencion()
    {
        var e = Crear();
        var p = e.Paciente("1");
        e.Atender(p, Dia(9, 1), "PASTO", "OTRA EPS", "OTRO-1");
        e.Atender(p, Dia(9, 2), "SANTIAGO DE CALI", "FAMISANAR", "Famisanar Contributivo");
        await e.Ctx.SaveChangesAsync();

        Assert.Equal(0, Total(await e.Fuente().EjecutarAsync(Hoja(Eq("sede_id", e.Pasto), Eq("eps_id", e.Famisanar))), 0));
    }

    [Fact]
    public async Task Hc_sin_sesion_usa_los_datos_de_la_ficha()
    {
        var e = Crear();
        var p = e.Paciente("1", sede: e.Pasto, eps: e.Famisanar);
        e.Hc(p, Dia(9, 1));
        await e.Ctx.SaveChangesAsync();

        Assert.Equal(1, Total(await e.Fuente().EjecutarAsync(Hoja(Eq("sede_id", e.Pasto), Eq("eps_id", e.Famisanar))), 0));
        Assert.Equal(0, Total(await e.Fuente().EjecutarAsync(Hoja(Eq("sede_id", e.Cali))), 0));
    }

    [Fact]
    public async Task No_ve_pacientes_de_otro_tenant()
    {
        var e = Crear();
        e.Atender(e.Paciente("1"), Dia(9, 1), "PASTO", "FAMISANAR", "Famisanar Contributivo");
        await e.Ctx.SaveChangesAsync();

        var otro = new Tc { TenantId = TenantB };
        var r = await new ReporteMorbilidadFuente(new TestDbContextFactory(e.Ctx, otro), otro).EjecutarAsync(Hoja());
        Assert.Equal(0, Total(r, 0));
    }

    [Fact]
    public void Ordena_por_cantidad_y_empates_de_la_Z_a_la_A()
    {
        MorbilidadHecho H(string dx) => new(202609, Guid.NewGuid(), dx);
        var r = ReporteMorbilidad.Armar(Hoja(), [H("AUTISMO"), H("TUMOR"), H("DEMENCIA"), H("DEMENCIA")],
            new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), true);
        Assert.Equal(["DEMENCIA", "TUMOR", "AUTISMO", "Suma total"], r.Filas.Select(f => (string)f[0]!));
        Assert.Equal([2, 1, 1, 4], r.Filas.Select(f => (int)f[1]!));
    }

    [Fact]
    public void Sin_rango_sale_el_ano_en_curso_desde_el_primer_mes_con_datos()
    {
        var (ini, fin, explicito) = ReporteMorbilidad.RangoDe([], new DateOnly(2026, 12, 21));
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 21), false), (ini, fin, explicito));

        var r = ReporteMorbilidad.Armar(Hoja(), [new(202609, Guid.NewGuid(), "X")], ini, fin, explicito);
        Assert.Equal("Septiembre 2026", r.GruposColumna![0].Titulo);
        Assert.Equal("Diciembre 2026", r.GruposColumna![^1].Titulo);

        var vacio = ReporteMorbilidad.Armar(Hoja(), [], ini, fin, explicito);
        Assert.Equal(12, vacio.GruposColumna!.Count(g => g.Titulo.Length > 0));
    }

    [Fact]
    public void Rechaza_filtros_que_no_puede_aplicar()
    {
        Assert.Throws<InvalidOperationException>(() => ReporteMorbilidad.ValidarFiltros([new("estado", ReporteFiltroOp.Eq, ["X"])]));
        Assert.Throws<InvalidOperationException>(() => ReporteMorbilidad.IdsDe([new("sede_id", ReporteFiltroOp.Eq, ["PASTO"])], "sede_id"));
        Assert.Throws<InvalidOperationException>(() => ReporteMorbilidad.RangoDe(
            [new("fecha_atencion", ReporteFiltroOp.Between, ["2026-10-01", "2026-09-01"])], new DateOnly(2026, 12, 1)));
        Assert.Null(ReporteMorbilidad.IdsDe([new("sede_id", ReporteFiltroOp.Eq, [])], "sede_id"));
    }

    [Fact]
    public void Excel_queda_con_el_diseno_del_informe()
    {
        var r = ReporteMorbilidad.Armar(Hoja(), [new(202609, Guid.NewGuid(), "DEMENCIA"), new(202610, Guid.NewGuid(), "TUMOR")],
            new DateOnly(2026, 9, 1), new DateOnly(2026, 10, 31), true);
        // Exportar no toca la base: el servicio solo necesita sus dependencias para ejecutar.
        var bytes = new ReportePackService(null!, new Tc(), null!, null!).ExportarExcel(new ReportePackResultado("x", [r]));

        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet("Indice de Morbilidad");
        Assert.Equal("Septiembre 2026", ws.Cell("A1").GetString());
        Assert.Equal("Octubre 2026", ws.Cell("D1").GetString());
        Assert.Equal("CIE10 principal", ws.Cell("A3").GetString());
        Assert.Equal("Px's Atendidos", ws.Cell("E3").GetString());
        Assert.Equal("DEMENCIA", ws.Cell("A4").GetString());
        Assert.Equal(1, ws.Cell("B4").GetValue<int>());
        Assert.Equal("Suma total", ws.Cell("A5").GetString());
        Assert.True(ws.Cell("C1").IsEmpty());
        Assert.Equal(3, ws.SheetView.SplitRow);
    }

    [Fact]
    public void Blueprint_pide_sede_eps_contrato_y_rango()
    {
        var b = MorbilidadBlueprint.Crear();
        Assert.Equal(
            [ReporteParametroFuente.Sedes, ReporteParametroFuente.Aseguradoras, ReporteParametroFuente.Contratos, ReporteParametroFuente.Ninguna],
            b.Parametros!.Select(p => p.Fuente));
        var claves = b.Parametros!.Select(p => p.Clave).ToHashSet();
        Assert.All(b.Hojas[0].Filtros, f => Assert.Contains(f.ParamClave!, claves));
        Assert.All(b.Hojas[0].Columnas, c => Assert.Contains(ReporteMorbilidad.Campos, x => x.Key == c.CampoRef));
    }
}
