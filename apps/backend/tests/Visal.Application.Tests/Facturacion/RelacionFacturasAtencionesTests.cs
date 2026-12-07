using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Visal.Application.Common;
using Visal.Application.Facturacion.Selectors;
using Visal.Application.Tenancy.Reportes;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Facturacion;

/// <summary>
/// IMP-101: modo "atenciones" del selector del Snapshot (todas las HC cerradas, cualquier EPS) y el
/// conjunto virtual "Atenciones (columnas del Snapshot)" del Constructor de Reportes.
/// </summary>
public sealed class RelacionFacturasAtencionesTests
{
    private static readonly Guid TenantId = Guid.Parse("cccccccc-1111-2222-3333-444444444444");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed record Setup(
        VisalDbContext Ctx, Guid EpsA, Guid ContratoA, Guid EpsB, Guid ContratoB,
        Guid SedeRevision, Guid SedeLibre, Guid ProfesionalId, Guid FormId);

    private static async Task<Setup> SembrarAsync()
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var ctx = new VisalDbContext(opts, new FakeTenantContext { TenantId = TenantId, UserId = TenantId });
        var a = new Aseguradora { Id = Guid.NewGuid(), TenantId = TenantId, Codigo = "A", Nombre = "EPS ALFA", Nit = "1" };
        var b = new Aseguradora { Id = Guid.NewGuid(), TenantId = TenantId, Codigo = "B", Nombre = "EPS BETA", Nit = "2" };
        var ca = new ContratoAseguradora { Id = Guid.NewGuid(), TenantId = TenantId, AseguradoraId = a.Id, CodigoContrato = "CA-1", Estado = "Activo" };
        var cb = new ContratoAseguradora { Id = Guid.NewGuid(), TenantId = TenantId, AseguradoraId = b.Id, CodigoContrato = "CB-1", Estado = "Activo" };
        var sRev = new Sucursal { Id = Guid.NewGuid(), TenantId = TenantId, Codigo = "S1", Nombre = "SEDE REVISION", Activo = true, ExigirHcRevisadaParaFacturar = true };
        var sLib = new Sucursal { Id = Guid.NewGuid(), TenantId = TenantId, Codigo = "S2", Nombre = "SEDE LIBRE", Activo = true };
        var prof = new Profesional { Id = Guid.NewGuid(), TenantId = TenantId, NumeroDocumento = "77", NombreCompleto = "DRA PRUEBA" };
        var form = new FormDefinition { Id = Guid.NewGuid(), TenantId = TenantId, Codigo = "HC-FO-01", Nombre = "Historia de prueba" };
        ctx.AddRange(a, b, ca, cb, sRev, sLib, prof, form);
        await ctx.SaveChangesAsync();
        return new Setup(ctx, a.Id, ca.Id, b.Id, cb.Id, sRev.Id, sLib.Id, prof.Id, form.Id);
    }

    private static async Task<Guid> PacienteAsync(Setup s, Guid? contratoId, Guid sedeId, string doc)
    {
        var p = new Paciente { Id = Guid.NewGuid(), TenantId = TenantId, TipoDocumento = "CC", NumeroDocumento = doc, NombreCompleto = "PAC " + doc, SedeAtencionId = sedeId };
        s.Ctx.Pacientes.Add(p);
        if (contratoId is Guid c)
        {
            s.Ctx.PacienteContratos.Add(new PacienteContrato { Id = Guid.NewGuid(), TenantId = TenantId, PacienteId = p.Id, ContratoAseguradoraId = c, Orden = 1 });
        }
        await s.Ctx.SaveChangesAsync();
        return p.Id;
    }

    private static async Task<Guid> HcAsync(Setup s, Guid pacienteId, int dia)
    {
        var hc = new HistoriaClinica
        {
            Id = Guid.NewGuid(), TenantId = TenantId, PacienteId = pacienteId, ProfesionalId = s.ProfesionalId,
            FormDefinitionId = s.FormId, Estado = HistoriaClinicaEstado.Cerrada,
            FechaCierre = new DateTimeOffset(2026, 7, dia, 15, 0, 0, TimeSpan.Zero),
        };
        s.Ctx.HistoriasClinicas.Add(hc);
        await s.Ctx.SaveChangesAsync();
        return hc.Id;
    }

    private static async Task AsignacionFolioAsync(Setup s, Guid pacienteId, Guid hcId)
    {
        var asig = new Asignacion
        {
            TenantId = TenantId, LoteId = Guid.NewGuid(), PacienteId = pacienteId,
            Sucursal = "X", ServicioId = "SV1", NombreServicio = "CONSULTA", TipoServicio = "CONSULTA",
            Cantidad = 1, ContratoCodigo = "CB-1", AseguradoraNombre = "EPS BETA", EsFolio = true,
            MesVigencia = 7, FechaInicio = new DateOnly(2026, 7, 1), Estado = AsignacionEstado.Asignado,
        };
        var turno = new AsignacionTurno { TenantId = TenantId, AsignacionId = asig.Id, ProfesionalId = s.ProfesionalId, Cantidad = 1 };
        var ses = new AsignacionTurnoSesion { TenantId = TenantId, AsignacionTurnoId = turno.Id, SessionNo = 1, FechaAtencion = new DateOnly(2026, 7, 15) };
        s.Ctx.AddRange(asig, turno, ses);
        s.Ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = TenantId, SesionId = ses.Id, HistoriaClinicaId = hcId });
        await s.Ctx.SaveChangesAsync();
    }

    private static RelacionFacturasSelector Selector(Setup s) =>
        new(new TestDbContextFactory(s.Ctx, new FakeTenantContext { TenantId = TenantId }));

    private static readonly DateOnly Ini = new(2026, 7, 1);
    private static readonly DateOnly Fin = new(2026, 7, 31);

    /// <summary>
    /// Escenario: HC de EPS ALFA (sede que exige revision, sin revisar), HC de EPS BETA con folio,
    /// y HC de un paciente SIN contrato.
    /// </summary>
    private static async Task<(Setup S, Guid HcAlfa, Guid HcBetaFolio, Guid HcSinContrato)> EscenarioAsync()
    {
        var s = await SembrarAsync();
        var pA = await PacienteAsync(s, s.ContratoA, s.SedeRevision, "10");
        var pB = await PacienteAsync(s, s.ContratoB, s.SedeLibre, "20");
        var pN = await PacienteAsync(s, null, s.SedeLibre, "30");
        var hA = await HcAsync(s, pA, 10);
        var hB = await HcAsync(s, pB, 11);
        var hN = await HcAsync(s, pN, 12);
        await AsignacionFolioAsync(s, pB, hB);
        return (s, hA, hB, hN);
    }

    [Fact]
    public async Task Modo_atenciones_trae_todas_las_cerradas_de_cualquier_EPS()
    {
        var (s, hA, hB, hN) = await EscenarioAsync();

        var hechos = await Selector(s).SelectAsync(new RelacionFacturasFiltros(Guid.Empty, null, Ini, Fin, ModoAtenciones: true));

        Assert.Equal(3, hechos.Count);
        // Sin revisar en sede que exige revision: igual entra.
        Assert.Equal(s.EpsA, hechos.Single(h => h.Hc.Id == hA).Aseguradora!.Id);
        // Folio: entra, y la EPS sale de la asignacion.
        var beta = hechos.Single(h => h.Hc.Id == hB);
        Assert.Equal(s.EpsB, beta.Aseguradora!.Id);
        Assert.Equal(s.ContratoB, beta.Contrato!.Id);
        // Sin contrato: entra con EPS/contrato vacios.
        var sin = hechos.Single(h => h.Hc.Id == hN);
        Assert.Null(sin.Contrato);
        Assert.Null(sin.Aseguradora);
    }

    [Fact]
    public async Task El_Snapshot_normal_no_cambia()
    {
        var (s, _, _, _) = await EscenarioAsync();

        // EPS ALFA: su unica HC esta en una sede que exige revision y no esta revisada -> fuera.
        var alfa = await Selector(s).SelectAsync(new RelacionFacturasFiltros(s.EpsA, null, Ini, Fin));
        Assert.Empty(alfa);
        // EPS BETA: su HC es folio -> fuera.
        var beta = await Selector(s).SelectAsync(new RelacionFacturasFiltros(s.EpsB, null, Ini, Fin));
        Assert.Empty(beta);
    }

    [Fact]
    public async Task Fuente_del_constructor_proyecta_columnas_filtra_y_ordena()
    {
        var (s, _, _, _) = await EscenarioAsync();
        var fuente = new ReporteAtencionesFuente(
            Selector(s), new TestDbContextFactory(s.Ctx, new FakeTenantContext { TenantId = TenantId }),
            new FakeTenantContext { TenantId = TenantId });

        var hoja = ReporteHojaDef.Detalle(
            "Atenciones", ReporteAtenciones.EntidadKey,
            [
                new ReporteColumnaDef("identificacion"),
                new ReporteColumnaDef("eps", "Entidad"),
                new ReporteColumnaDef("nomprof"),
                new ReporteColumnaDef("hc_n"),
                new ReporteColumnaDef("formato"),
            ],
            [
                new ReporteFiltroDef(ReporteAtenciones.CampoFechaAtencion, ReporteFiltroOp.Between, ["2026-07-01", "2026-07-31"]),
                new ReporteFiltroDef("eps", ReporteFiltroOp.Neq, ["eps alfa"]),
            ],
            [new ReporteOrdenDef("identificacion", Desc: true)]);

        var res = await fuente.EjecutarAsync(hoja, 1000);

        Assert.Equal(["Identificaci\u00f3n", "Entidad", "NomProf", "HC N\u00b0", "Formato"], res.Columnas);
        // EPS ALFA filtrada (Neq sin distinguir mayusculas); la HC sin EPS se conserva.
        Assert.Equal(2, res.TotalFilas);
        Assert.Equal("30", res.Filas[0][0]); // orden descendente por identificacion
        Assert.Null(res.Filas[0][1]);
        Assert.Equal("20", res.Filas[1][0]);
        Assert.Equal("EPS BETA", res.Filas[1][1]);
        Assert.Equal("DRA PRUEBA", res.Filas[1][2]);
        Assert.Equal("Historia de prueba", res.Filas[1][4]);
    }

    [Fact]
    public async Task Fuente_respeta_el_periodo_y_rechaza_modo_agregado()
    {
        var (s, _, _, _) = await EscenarioAsync();
        var fuente = new ReporteAtencionesFuente(
            Selector(s), new TestDbContextFactory(s.Ctx, new FakeTenantContext { TenantId = TenantId }),
            new FakeTenantContext { TenantId = TenantId });

        var soloDia10 = ReporteHojaDef.Detalle("x", ReporteAtenciones.EntidadKey,
            [new ReporteColumnaDef("identificacion")],
            [new ReporteFiltroDef(ReporteAtenciones.CampoFechaAtencion, ReporteFiltroOp.Between, ["2026-07-10", "2026-07-10"])]);
        var res = await fuente.EjecutarAsync(soloDia10, 1000);
        Assert.Equal("10", Assert.Single(res.Filas)[0]);

        var agregado = ReporteHojaDef.Agregado("x", ReporteAtenciones.EntidadKey,
            [new ReporteColumnaDef("nomprof")], [new ReporteAgregadoDef(ReporteAgregadoFunc.Count)]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fuente.EjecutarAsync(agregado, 1000));
    }

    [Fact]
    public void Rango_por_defecto_es_el_mes_en_curso_y_las_claves_son_unicas()
    {
        var (ini, fin) = ReporteAtenciones.RangoDe([], new DateOnly(2026, 12, 7));
        Assert.Equal(new DateOnly(2026, 12, 1), ini);
        Assert.Equal(new DateOnly(2026, 12, 7), fin);

        var (i2, f2) = ReporteAtenciones.RangoDe(
            [new ReporteFiltroDef(ReporteAtenciones.CampoFechaAtencion, ReporteFiltroOp.Gte, ["2026-11-15"])],
            new DateOnly(2026, 12, 7));
        Assert.Equal(new DateOnly(2026, 11, 15), i2);
        Assert.Equal(new DateOnly(2026, 12, 7), f2);

        var claves = ReporteAtenciones.Campos.Select(c => c.Key).ToList();
        Assert.Equal(claves.Count, claves.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(claves, k => Assert.Matches("^[a-z0-9_]+$", k));
        Assert.Equal("cod_asignacion", ReporteAtenciones.Slug("C\u00f3d. Asignaci\u00f3n"));
    }
}
