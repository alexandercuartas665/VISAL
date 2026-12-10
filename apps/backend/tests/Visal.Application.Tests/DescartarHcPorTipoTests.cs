using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-110: el tipo de servicio puede bloquear el Descartar (inactivar) de la HC abierta en Atencion.
/// Excepciones: Owner/Admin, rol "Administrador" y el permiso historias.descartar-bloqueado.
/// </summary>
public sealed class DescartarHcPorTipoTests
{
    private static readonly Guid Tenant = Guid.Parse("dededede-dede-dede-dede-dededededede");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class NoopAudit : IAuditWriter
    {
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
    }

    private static VisalDbContext NewCtx() =>
        new(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FakeTenantContext { TenantId = Tenant });

    private static HistoriaClinicaService HcSvc(VisalDbContext ctx) =>
        new(new FakeTenantContext { TenantId = Tenant }, new NoopAudit(),
            null!, null!, null!, null!, null!, null!, new TestDbContextFactory(ctx, new FakeTenantContext { TenantId = Tenant }), TimeProvider.System);

    /// <summary>HC abierta ligada a una sesion de una asignacion del tipo dado (o suelta si tipoAsig es null).</summary>
    private static async Task<Guid> SembrarHcAsync(VisalDbContext ctx, string? tipoAsig, string codigoCatalogo, bool permiteDescartar,
        HistoriaClinicaEstado estado = HistoriaClinicaEstado.Abierta)
    {
        ctx.CatalogosTipoServicio.Add(new CatalogoTipoServicio
        {
            TenantId = Tenant, Codigo = codigoCatalogo, Nombre = codigoCatalogo, Orden = 1, Activo = true,
            PermiteDescartarHc = permiteDescartar,
        });
        var hc = new HistoriaClinica
        {
            TenantId = Tenant, PacienteId = Guid.NewGuid(), FormDefinitionId = Guid.NewGuid(),
            FechaApertura = DateTimeOffset.UtcNow, Estado = estado,
        };
        ctx.HistoriasClinicas.Add(hc);
        if (tipoAsig is not null)
        {
            var asig = new Asignacion
            {
                TenantId = Tenant, LoteId = Guid.NewGuid(), PacienteId = hc.PacienteId,
                Sucursal = "CALI", ServicioId = "SV1", NombreServicio = "SERVICIO", TipoServicio = tipoAsig,
                Cantidad = 1, ContratoCodigo = "C1", MesVigencia = 11, FechaInicio = new DateOnly(2026, 11, 1),
                Estado = AsignacionEstado.Pendiente,
            };
            ctx.Asignaciones.Add(asig);
            var turno = new AsignacionTurno { TenantId = Tenant, AsignacionId = asig.Id, ProfesionalId = Guid.NewGuid(), Cantidad = 1, NumeroSesion = 1 };
            ctx.AsignacionTurnos.Add(turno);
            var ses = new AsignacionTurnoSesion { TenantId = Tenant, AsignacionTurnoId = turno.Id, SessionNo = 1, FechaAtencion = new DateOnly(2026, 11, 1) };
            ctx.AsignacionTurnoSesiones.Add(ses);
            ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = Tenant, SesionId = ses.Id, HistoriaClinicaId = hc.Id });
        }
        await ctx.SaveChangesAsync();
        return hc.Id;
    }

    private static async Task<Guid> SembrarUsuarioAsync(VisalDbContext ctx, string? permiso, string rolNombre = "Atencion",
        TenantRole tr = TenantRole.Advisor)
    {
        var rol = new Rol { TenantId = Tenant, Nombre = rolNombre, Activo = true };
        ctx.Roles.Add(rol);
        if (permiso is not null)
        {
            ctx.RolPermisos.Add(new RolPermiso { TenantId = Tenant, RolId = rol.Id, Modulo = permiso, Ver = true });
        }
        var uid = Guid.NewGuid();
        ctx.TenantUsers.Add(new TenantUser { TenantId = Tenant, PlatformUserId = uid, Email = $"{uid:N}@x.co", TenantRole = tr, RolId = rol.Id });
        await ctx.SaveChangesAsync();
        return uid;
    }

    [Fact]
    public async Task Tipo_bloqueado_rechaza_descartar_a_usuario_sin_permiso()
    {
        await using var ctx = NewCtx();
        // Asignacion en plural ("TERAPIAS") resuelve el catalogo singular, igual que el control de cierre.
        var hc = await SembrarHcAsync(ctx, "TERAPIAS", "TERAPIA", permiteDescartar: false);
        var prof = await SembrarUsuarioAsync(ctx, permiso: null);
        var svc = HcSvc(ctx);

        Assert.NotNull(await svc.MotivoBloqueoDescartarAsync(hc, prof));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DescartarAsync(hc, "error", prof));
        Assert.Contains("no permite descartar", ex.Message);
        Assert.Equal(HistoriaClinicaEstado.Abierta, (await ctx.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == hc)).Estado);
    }

    [Theory]
    [InlineData(PermisosUsuario.DescartarBloqueado, "Coordinador", TenantRole.Advisor)]
    [InlineData(null, "Administrador", TenantRole.Advisor)]
    [InlineData(null, "Atencion", TenantRole.Admin)]
    public async Task Tipo_bloqueado_permite_a_permiso_de_excepcion_y_administradores(string? permiso, string rol, TenantRole tr)
    {
        await using var ctx = NewCtx();
        var hc = await SembrarHcAsync(ctx, "TERAPIA", "TERAPIA", permiteDescartar: false);
        var actor = await SembrarUsuarioAsync(ctx, permiso, rol, tr);
        var svc = HcSvc(ctx);

        Assert.Null(await svc.MotivoBloqueoDescartarAsync(hc, actor));
        Assert.True(await svc.DescartarAsync(hc, "error", actor));
        Assert.Equal(HistoriaClinicaEstado.Inactiva, (await ctx.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == hc)).Estado);
    }

    [Fact]
    public async Task Tipo_permitido_y_hc_suelta_descartan_normal()
    {
        await using var ctx = NewCtx();
        var permitida = await SembrarHcAsync(ctx, "CONSULTA", "CONSULTA", permiteDescartar: true);
        var suelta = await SembrarHcAsync(ctx, tipoAsig: null, "ENFERMERIA", permiteDescartar: false);
        var prof = await SembrarUsuarioAsync(ctx, permiso: null);
        var svc = HcSvc(ctx);

        Assert.True(await svc.DescartarAsync(permitida, "error", prof));
        Assert.True(await svc.DescartarAsync(suelta, "error", prof));
    }

    [Fact]
    public async Task Inactivar_una_hc_cerrada_desde_ordenes_no_se_bloquea()
    {
        await using var ctx = NewCtx();
        var hc = await SembrarHcAsync(ctx, "TERAPIA", "TERAPIA", permiteDescartar: false, estado: HistoriaClinicaEstado.Cerrada);
        var coord = await SembrarUsuarioAsync(ctx, "historias.reabrir", "Coordinador");

        Assert.True(await HcSvc(ctx).DescartarAsync(hc, "correccion de facturacion", coord));
    }

    [Fact]
    public void Permiso_de_excepcion_es_asignable_en_roles()
        => Assert.Single(ModuloCatalogo.Todos, m => m.Key == PermisosUsuario.DescartarBloqueado);
}
