using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Visal.Application.Common;
using Visal.Application.Tenancy.Reportes;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Reportes;

/// <summary>Servicios prestados por tipo de historia y mes: conteo, filtros por sede y fechas, y Excel.</summary>
public sealed class ReporteServiciosPrestadosTests
{
    private static readonly Guid TenantA = Guid.Parse("a1a1a1a1-6666-2222-3333-444444444444");
    private static readonly Guid TenantB = Guid.Parse("b2b2b2b2-6666-2222-3333-444444444444");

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
        public Guid General = Guid.NewGuid();
        public Guid Notas = Guid.NewGuid();

        public ReporteServiciosPrestadosFuente Fuente() => new(new TestDbContextFactory(Ctx, Tenant), Tenant);

        public Paciente Paciente(string doc, bool prueba = false, Guid? sede = null)
        {
            var p = new Paciente
            {
                Id = Guid.NewGuid(), TenantId = TenantA, TipoDocumento = "CC", NumeroDocumento = doc, NombreCompleto = doc,
                EsPrueba = prueba, SedeAtencionId = sede,
            };
            Ctx.Pacientes.Add(p);
            return p;
        }

        // sede null = HC sin sesion de agenda.
        public void Hc(Paciente p, Guid formato, DateTimeOffset fecha, string? sede, HistoriaClinicaEstado estado = HistoriaClinicaEstado.Cerrada)
        {
            var h = new HistoriaClinica
            {
                Id = Guid.NewGuid(), TenantId = TenantA, PacienteId = p.Id, FormDefinitionId = formato,
                ValoresJson = "{}", Estado = estado, FechaApertura = fecha, FechaAtencion = fecha,
            };
            Ctx.HistoriasClinicas.Add(h);
            if (sede is null) { return; }
            var a = new Asignacion
            {
                Id = Guid.NewGuid(), TenantId = TenantA, LoteId = Guid.NewGuid(), PacienteId = p.Id, Sucursal = sede,
                ServicioId = "S", NombreServicio = "S", TipoServicio = "T", Cantidad = 1, ContratoCodigo = "C",
                MesVigencia = 9, FechaInicio = new DateOnly(2026, 9, 1),
            };
            var t = new AsignacionTurno { Id = Guid.NewGuid(), TenantId = TenantA, AsignacionId = a.Id, ProfesionalId = Guid.NewGuid(), Cantidad = 1 };
            var s = new AsignacionTurnoSesion { Id = Guid.NewGuid(), TenantId = TenantA, AsignacionTurnoId = t.Id };
            Ctx.AddRange(a, t, s, new AsignacionTurnoSesionHc { Id = Guid.NewGuid(), TenantId = TenantA, SesionId = s.Id, HistoriaClinicaId = h.Id });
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
            new FormDefinition { Id = e.General, TenantId = TenantA, Codigo = "HC-FO-08", Nombre = "HC GENERAL", SchemaJson = "{}" },
            new FormDefinition { Id = e.Notas, TenantId = TenantA, Codigo = "PP-FO-84", Nombre = "NOTAS DE ENFERMERIA", SchemaJson = "{}" });
        return e;
    }

    private static DateTimeOffset Dia(int mes, int dia, int hora = 10) => new(2026, mes, dia, hora, 0, 0, TimeSpan.FromHours(-5));

    private static ReporteHojaDef Hoja(string ini, string fin, Guid? sede = null) =>
        ServiciosPrestadosBlueprint.Crear().Hojas[0] with
        {
            Filtros =
            [
                new(ReporteServiciosPrestados.CampoFechaAtencion, ReporteFiltroOp.Between, [ini, fin]),
                new(ReporteServiciosPrestados.CampoSedeId, ReporteFiltroOp.Eq, sede is Guid s ? [s.ToString()] : []),
            ],
        };

    [Fact]
    public async Task Cuenta_cada_hc_cerrada_por_formato_y_mes_local()
    {
        var e = Crear();
        var p = e.Paciente("1");
        e.Hc(p, e.Notas, Dia(9, 1), "PASTO");
        e.Hc(p, e.Notas, Dia(9, 1, 20), "PASTO"); // mismo paciente y dia: son dos servicios
        e.Hc(p, e.Notas, Dia(9, 30, 23), "PASTO"); // 11 p.m. de Colombia = octubre en UTC
        e.Hc(p, e.Notas, Dia(10, 2), "PASTO");
        e.Hc(p, e.General, Dia(10, 3), "PASTO");
        e.Hc(p, e.General, Dia(10, 4), "PASTO", HistoriaClinicaEstado.Abierta);
        e.Hc(p, e.General, Dia(10, 5), "PASTO", HistoriaClinicaEstado.Inactiva);
        e.Hc(e.Paciente("2", prueba: true), e.General, Dia(10, 5), "PASTO");
        await e.Ctx.SaveChangesAsync();

        var r = await e.Fuente().EjecutarAsync(Hoja("2026-09-01", "2026-10-31"));

        Assert.Equal(["Tipo de historia", "Septiembre 2026", "Octubre 2026", "Total"], r.Columnas);
        Assert.Equal(3, r.Filas.Count);
        Assert.Equal(["NOTAS DE ENFERMERIA", 3, 1, 4], r.Filas[0]);
        Assert.Equal(["HC GENERAL", 0, 1, 1], r.Filas[1]);
        Assert.Equal(["Total", 3, 2, 5], r.Filas[2]);
    }

    [Fact]
    public async Task Filtra_por_sede_de_la_asignacion_y_por_fechas()
    {
        var e = Crear();
        var p = e.Paciente("1", sede: e.Cali); // la ficha dice Cali, pero se atendio en Pasto
        e.Hc(p, e.Notas, Dia(9, 1), "Pasto");
        e.Hc(p, e.Notas, Dia(9, 15), "SANTIAGO DE CALI");
        e.Hc(p, e.General, Dia(9, 16), null); // sin sesion: cuenta en la sede de la ficha
        await e.Ctx.SaveChangesAsync();
        var f = e.Fuente();

        async Task<object?> Total(ReporteHojaDef h) => (await f.EjecutarAsync(h)).Filas[^1][^1];
        Assert.Equal(3, await Total(Hoja("2026-09-01", "2026-09-30")));
        Assert.Equal(1, await Total(Hoja("2026-09-01", "2026-09-30", e.Pasto)));
        Assert.Equal(2, await Total(Hoja("2026-09-01", "2026-09-30", e.Cali)));
        Assert.Equal(1, await Total(Hoja("2026-09-02", "2026-09-15")));
        Assert.Equal(0, await Total(Hoja("2026-10-01", "2026-10-31")));
    }

    [Fact]
    public async Task No_ve_historias_de_otro_tenant()
    {
        var e = Crear();
        e.Hc(e.Paciente("1"), e.Notas, Dia(9, 1), "PASTO");
        await e.Ctx.SaveChangesAsync();

        var otro = new Tc { TenantId = TenantB };
        var r = await new ReporteServiciosPrestadosFuente(new TestDbContextFactory(e.Ctx, otro), otro).EjecutarAsync(Hoja("2026-09-01", "2026-09-30"));
        Assert.Equal(["Total", 0, 0], Assert.Single(r.Filas));
    }

    [Fact]
    public async Task Rechaza_filtros_que_no_puede_aplicar()
    {
        var e = Crear();
        var hoja = ServiciosPrestadosBlueprint.Crear().Hojas[0] with { Filtros = [new("eps_id", ReporteFiltroOp.Eq, [Guid.NewGuid().ToString()])] };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => e.Fuente().EjecutarAsync(hoja));
        Assert.Contains("servicios prestados", ex.Message);
    }

    [Fact]
    public void Sin_rango_omite_los_meses_iniciales_sin_datos()
    {
        var r = ReporteServiciosPrestados.Armar(ServiciosPrestadosBlueprint.Crear().Hojas[0],
            [new(202611, "X", 2)], new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 21), explicito: false);
        Assert.Equal(["Tipo de historia", "Noviembre 2026", "Diciembre 2026", "Total"], r.Columnas);
    }

    [Fact]
    public void Excel_resalta_el_total_y_fija_encabezado()
    {
        var r = ReporteServiciosPrestados.Armar(ServiciosPrestadosBlueprint.Crear().Hojas[0],
            [new(202609, "NOTAS", 1200), new(202609, "HC", 3)], new DateOnly(2026, 9, 1), new DateOnly(2026, 9, 30), true);
        var bytes = new ReportePackService(null!, new Tc(), null!, null!).ExportarExcel(new ReportePackResultado("x", [r]));

        using var wb = new XLWorkbook(new MemoryStream(bytes));
        var ws = wb.Worksheet("Servicios prestados");
        Assert.Equal("Septiembre 2026", ws.Cell("B1").GetString());
        Assert.Equal(1200, ws.Cell("B2").GetValue<int>());
        Assert.Equal("#,##0", ws.Cell("B2").Style.NumberFormat.Format);
        Assert.False(ws.Cell("A3").Style.Font.Bold);
        Assert.Equal("Total", ws.Cell("A4").GetString());
        Assert.True(ws.Cell("C4").Style.Font.Bold);
        Assert.Equal(1203, ws.Cell("C4").GetValue<int>());
        Assert.Equal((1, 1), (ws.SheetView.SplitRow, ws.SheetView.SplitColumn));
    }

    [Fact]
    public void Blueprint_pide_sede_y_rango()
    {
        var b = ServiciosPrestadosBlueprint.Crear();
        Assert.Equal([ReporteParametroFuente.Sedes, ReporteParametroFuente.Ninguna], b.Parametros!.Select(p => p.Fuente));
        var claves = b.Parametros!.Select(p => p.Clave).ToHashSet();
        Assert.All(b.Hojas[0].Filtros, f => Assert.Contains(f.ParamClave!, claves));
        Assert.All(b.Hojas[0].Columnas, c => Assert.Contains(ReporteServiciosPrestados.Campos, x => x.Key == c.CampoRef));
    }
}
