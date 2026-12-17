using Microsoft.EntityFrameworkCore;
using Visal.Application.Tenancy;
using Visal.Domain.Common;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 1: las 13 tablas son TenantEntity con query filter. Una fila por tabla en dos tenants sobre el mismo store:
/// cada contexto solo ve la suya y sin tenant no se ve nada. Fija tambien los 24 permisos del doc 3 secciones 14 y 17.5.
/// </summary>
public sealed class HospitalizacionAislamientoTests
{
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-2222-2222-222222222222");
    private static readonly DateTimeOffset Ahora = new(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);

    private static VisalDbContext Ctx(string db, Guid? tenant) =>
        new(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(db).Options, new Tenant(tenant));

    private static IQueryable<TenantEntity>[] Tablas(VisalDbContext c) =>
    [
        c.HospitalizacionIngresos, c.SolicitudesIngreso, c.PlanesCuidadoEnfermeria, c.Interconsultas, c.TareasLimpieza,
        c.PermisosSalida, c.EgresosHospitalarios, c.ConteosFisicosCamas, c.HospitalizacionPolicies, c.EgresoChecklistVersiones,
        c.LocationBloqueos, c.TrasladosPendientes, c.EpisodioBitacoras,
    ];

    [Fact]
    public async Task Cada_tenant_ve_solo_sus_filas_en_las_13_tablas()
    {
        var db = Guid.NewGuid().ToString();
        await SembrarAsync(db, TenantA);
        await SembrarAsync(db, TenantB);

        foreach (var tenant in new[] { TenantA, TenantB })
        {
            await using var c = Ctx(db, tenant);
            var tablas = Tablas(c);
            Assert.Equal(13, tablas.Length);
            foreach (var t in tablas)
            {
                Assert.Equal(tenant, Assert.Single(await t.ToListAsync()).TenantId);
                Assert.NotNull(c.Model.FindEntityType(t.ElementType)!.GetQueryFilter());
            }
        }

        // Sin tenant activo no se ve nada; con IgnoreQueryFilters se confirma que las dos filas existen.
        await using var sin = Ctx(db, null);
        foreach (var t in Tablas(sin)) Assert.Empty(await t.ToListAsync());
        Assert.Equal(2, await sin.SolicitudesIngreso.IgnoreQueryFilters().CountAsync());
        Assert.Equal(2, await sin.EgresosHospitalarios.IgnoreQueryFilters().CountAsync());
    }

    [Fact]
    public void Catalogo_trae_los_24_permisos_del_doc3()
    {
        string[] operacion =
        [
            "hospitalizacion", "hospitalizacion.solicitar", "hospitalizacion.asignar_cama", "hospitalizacion.ingresar",
            "hospitalizacion.trasladar", "hospitalizacion.cambiar_tratante", "hospitalizacion.plan_cuidado",
            "hospitalizacion.interconsulta", "hospitalizacion.interconsulta.responder", "hospitalizacion.permiso_salida",
            "hospitalizacion.limpieza", "hospitalizacion.conteo_fisico", "hospitalizacion.alta_medica", "hospitalizacion.egresar",
            "hospitalizacion.egreso_no_retorno", "hospitalizacion.cierre_administrativo", "hospitalizacion.policy_aprobar",
            "hospitalizacion.codigos", "hospitalizacion.alertas", "hospitalizacion.kpis",
            "hospitalizacion.levantar_aislamiento", "hospitalizacion.egreso_menor_autorizar", "hospitalizacion.ver_casos_sensibles",
        ];
        foreach (var key in operacion)
            Assert.Equal("Operacion Hospitalaria", Assert.Single(ModuloCatalogo.Todos, m => m.Key == key).Grupo);
        Assert.Equal("Configuracion de la Entidad", Assert.Single(ModuloCatalogo.Todos, m => m.Key == "cfg-hospitalizacion").Grupo);
        // Exactamente 24: un permiso nuevo de la capa se pregunta antes.
        Assert.Equal(24, ModuloCatalogo.Todos.Count(m => Visal.Application.Hospitalizacion.HospitalizacionFeature.EsClaveDeHospitalizacion(m.Key)));
        Assert.Equal(ModuloCatalogo.Todos.Count, ModuloCatalogo.Todos.Select(x => x.Key).Distinct().Count());
    }

    private static async Task SembrarAsync(string db, Guid t)
    {
        await using var c = Ctx(db, t);
        var ep = Guid.NewGuid();
        var prof = Guid.NewGuid();
        c.SolicitudesIngreso.Add(new SolicitudIngreso { TenantId = t, EpisodioId = ep, PacienteId = Guid.NewGuid(), SucursalId = Guid.NewGuid(), ServicioSolicitado = "Medicina interna", SolicitadaPorProfesionalId = prof, SolicitadaEn = Ahora });
        c.HospitalizacionIngresos.Add(new HospitalizacionIngreso { TenantId = t, EpisodioId = ep, ServicioTratante = "Medicina interna" });
        c.PlanesCuidadoEnfermeria.Add(new PlanCuidadoEnfermeria { TenantId = t, EpisodioId = ep, FormDefinitionId = Guid.NewGuid(), Secuencia = 1, ProfesionalId = prof, OcurridoEn = Ahora });
        c.Interconsultas.Add(new Interconsulta { TenantId = t, EpisodioId = ep, EspecialidadNombre = "Cardiologia", Motivo = "Concepto", SolicitadaPorProfesionalId = prof, SolicitadaEn = Ahora, VenceEn = Ahora.AddHours(24) });
        c.TareasLimpieza.Add(new TareaLimpieza { TenantId = t, LocationId = Guid.NewGuid(), UnidadLocationId = Guid.NewGuid(), SolicitadaEn = Ahora });
        c.PermisosSalida.Add(new PermisoSalida { TenantId = t, EpisodioId = ep, SalidaEn = Ahora, RetornoEsperadoEn = Ahora.AddHours(4), Motivo = "Tramite", AutorizadoPorProfesionalId = prof, RegistradoPorUsuarioId = Guid.NewGuid() });
        c.EgresosHospitalarios.Add(new EgresoHospitalario { TenantId = t, EpisodioId = ep });
        c.ConteosFisicosCamas.Add(new ConteoFisicoCamas { TenantId = t, UnidadLocationId = Guid.NewGuid(), Turno = "Manana", Fecha = new(2026, 12, 16), IniciadoEn = Ahora, RealizadoPorUsuarioId = Guid.NewGuid() });
        c.HospitalizacionPolicies.Add(new HospitalizacionPolicy { TenantId = t });
        c.EgresoChecklistVersiones.Add(new EgresoChecklistVersion { TenantId = t, Version = 1, Nombre = "Egreso" });
        c.LocationBloqueos.Add(new LocationBloqueo { TenantId = t, LocationId = Guid.NewGuid(), Motivo = "Obra", Desde = Ahora });
        c.TrasladosPendientes.Add(new TrasladoPendiente { TenantId = t, EpisodioId = ep, LocationOrigenId = Guid.NewGuid(), LocationDestinoId = Guid.NewGuid(), UnidadDestinoId = Guid.NewGuid(), Justificacion = "Cambio de unidad", SolicitadoEn = Ahora, SolicitadoPorUsuarioId = Guid.NewGuid() });
        c.EpisodioBitacoras.Add(new EpisodioBitacora { TenantId = t, EpisodioId = ep, Detalle = "Aviso a la familia", OcurridoEn = Ahora, RegistradoPorUsuarioId = Guid.NewGuid() });
        await c.SaveChangesAsync();
    }

    private sealed class Tenant(Guid? tenantId) : Visal.Application.Common.ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }
}
