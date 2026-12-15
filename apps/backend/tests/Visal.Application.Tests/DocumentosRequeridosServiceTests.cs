using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-122: documentos que exige el formulario (lista de firmas): deuda por profesional y servicio, y
/// bloqueo del cierre de la ultima sesion.
/// </summary>
public sealed class DocumentosRequeridosServiceTests
{
    private static readonly Guid Tenant = Guid.Parse("dededede-dede-dede-dede-dededededede");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class AuditEspia : IAuditWriter
    {
        public List<(string Accion, string? Motivo)> Escritos { get; } = new();
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Escritos.Add((actionName, reason));
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) => Escritos.Add((actionName, reason));
    }

    private sealed class RelojFijo(DateTimeOffset ahora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ahora;
    }

    private sealed class Escenario : IAsyncDisposable
    {
        public VisalDbContext Ctx { get; }
        public AuditEspia Audit { get; } = new();
        public DocumentosRequeridosService Svc { get; }
        public HistoriaClinicaService Hc { get; }
        public Guid Profesional { get; } = Guid.NewGuid();
        public Guid Admin { get; private set; }
        public Guid FormId { get; private set; }
        public Guid TipologiaId { get; private set; }
        public Dictionary<string, Guid> Subs { get; } = new();

        private Escenario(DateTimeOffset ahora)
        {
            var tc = new FakeTenantContext { TenantId = Tenant };
            Ctx = new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options, tc);
            var fab = new TestDbContextFactory(Ctx, tc);
            Svc = new DocumentosRequeridosService(fab, tc, Audit, new RelojFijo(ahora));
            Hc = new HistoriaClinicaService(tc, Audit, null!, null!, null!, null!, null!, null!, fab, TimeProvider.System,
                docsRequeridos: Svc);
        }

        public static async Task<Escenario> CrearAsync(DateTimeOffset? ahora = null)
        {
            var e = new Escenario(ahora ?? new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero));
            var form = new FormDefinition { TenantId = Tenant, Codigo = "HC-FO-11", Nombre = "TO", FormatoEvolucionCodigo = "PP-FO-85_O" };
            e.Ctx.FormDefinitions.Add(form);
            var tip = new TipologiaArchivo { TenantId = Tenant, Nombre = "Lista de firmas" };
            e.Ctx.TipologiaArchivos.Add(tip);
            foreach (var n in new[] { "TERAPIA FISICA", "TERAPIA OCUPACIONAL" })
            {
                var s = new TipologiaArchivoSubcategoria { TenantId = Tenant, TipologiaArchivoId = tip.Id, Nombre = n };
                e.Ctx.TipologiaArchivoSubcategorias.Add(s);
                e.Subs[n] = s.Id;
            }
            await e.Ctx.SaveChangesAsync();
            e.FormId = form.Id;
            e.TipologiaId = tip.Id;
            e.Admin = await e.UsuarioAsync(rol: "Administrador");
            return e;
        }

        public async Task<Guid> UsuarioAsync(string rol = "Atencion", string? permiso = null, Guid? profesionalId = null)
        {
            var r = new Rol { TenantId = Tenant, Nombre = rol, Activo = true };
            Ctx.Roles.Add(r);
            if (permiso is not null) { Ctx.RolPermisos.Add(new RolPermiso { TenantId = Tenant, RolId = r.Id, Modulo = permiso, Ver = true }); }
            var uid = Guid.NewGuid();
            Ctx.TenantUsers.Add(new TenantUser
            {
                TenantId = Tenant, PlatformUserId = uid, Email = $"{uid:N}@x.co", TenantRole = TenantRole.Advisor, RolId = r.Id, ProfesionalId = profesionalId,
            });
            await Ctx.SaveChangesAsync();
            return uid;
        }

        public Task ExigirAsync(MomentoDocumentoRequerido momento = MomentoDocumentoRequerido.AlTerminar, params string[] subs) =>
            Svc.GuardarPorFormularioAsync(FormId, new[]
            {
                new GuardarDocumentoRequeridoRequest(null, TipologiaId, subs.Select(s => Subs[s]).ToList(), momento),
            }, Admin);

        /// <summary>Servicio con una sesion por turno. Las primeras <paramref name="cerradas"/> quedan
        /// atendidas; si <paramref name="abrir"/>, la siguiente tiene una historia abierta.</summary>
        public async Task<(Guid Asignacion, List<Guid> Hcs)> ServicioAsync(int sesiones, int cerradas, bool abrir = false,
            string? formato = "HC-FO-11", Guid? profesional = null, Guid? asignacion = null, DateOnly? inicio = null)
        {
            var asigId = asignacion ?? Guid.Empty;
            var pac = Guid.NewGuid();
            if (asignacion is null)
            {
                var asig = new Asignacion
                {
                    TenantId = Tenant, LoteId = Guid.NewGuid(), PacienteId = pac, Sucursal = "CALI", ServicioId = "SV1",
                    NombreServicio = "TERAPIA", TipoServicio = "TERAPIAS", Cantidad = sesiones, ContratoCodigo = "C1", MesVigencia = 11,
                    FechaInicio = inicio ?? new DateOnly(2026, 11, 1), Estado = AsignacionEstado.Pendiente, FormatoHistoria = formato,
                };
                Ctx.Asignaciones.Add(asig);
                asigId = asig.Id;
            }
            var hcs = new List<Guid>();
            for (var n = 1; n <= sesiones; n++)
            {
                var turno = new AsignacionTurno { TenantId = Tenant, AsignacionId = asigId, ProfesionalId = profesional ?? Profesional, Cantidad = 1, NumeroSesion = n };
                Ctx.AsignacionTurnos.Add(turno);
                if (n > cerradas + (abrir ? 1 : 0)) { continue; }
                var hc = new HistoriaClinica
                {
                    TenantId = Tenant, PacienteId = pac, FormDefinitionId = FormId, FechaApertura = DateTimeOffset.UtcNow,
                    Estado = n <= cerradas ? HistoriaClinicaEstado.Cerrada : HistoriaClinicaEstado.Abierta,
                    FechaCierre = n <= cerradas ? new DateTimeOffset(2026, 11, 2 + n, 12, 0, 0, TimeSpan.Zero) : null,
                };
                Ctx.HistoriasClinicas.Add(hc);
                var ses = new AsignacionTurnoSesion { TenantId = Tenant, AsignacionTurnoId = turno.Id, SessionNo = 1, Completado = n <= cerradas };
                Ctx.AsignacionTurnoSesiones.Add(ses);
                Ctx.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = Tenant, SesionId = ses.Id, HistoriaClinicaId = hc.Id });
                hcs.Add(hc.Id);
            }
            await Ctx.SaveChangesAsync();
            return (asigId, hcs);
        }

        public async Task SubirAsync(Guid hc, string categoria = "Lista de firmas", string? sub = null)
        {
            Ctx.NotaMedicaDocumentos.Add(new NotaMedicaDocumento
            {
                TenantId = Tenant, HistoriaClinicaId = hc, PacienteId = Guid.NewGuid(), NombreOriginal = "f.pdf", RutaArchivo = "/f.pdf",
                Categoria = categoria, Subcategoria = sub,
            });
            await Ctx.SaveChangesAsync();
        }

        public Task<DeudaDocumentosDto> DeudaAsync(Guid? usuario = null) => Svc.GetDeudaAsync(usuario ?? Admin, 2026, 11);

        public ValueTask DisposeAsync() => Ctx.DisposeAsync();
    }

    [Fact]
    public async Task Sin_configuracion_no_exige_nada()
    {
        await using var e = await Escenario.CrearAsync();
        var (_, hcs) = await e.ServicioAsync(1, 0, abrir: true);

        Assert.False((await e.DeudaAsync()).HayConfiguracion);
        Assert.Empty(await e.Svc.FaltantesAlCerrarAsync(hcs[0]));
        Assert.True(await e.Hc.CerrarAsync(hcs[0], "{}", e.Admin));
    }

    [Fact]
    public async Task Servicio_terminado_sin_lista_se_debe_en_la_ultima_historia_hasta_subirla()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync();
        var (_, hcs) = await e.ServicioAsync(3, 3);

        var d = await e.DeudaAsync();
        var p = Assert.Single(d.Pendientes);
        Assert.Equal(EstadoDocumentoRequerido.Debe, p.Estado);
        Assert.Equal(hcs[2], p.HistoriaClinicaId);
        Assert.Equal(15, p.Dias); // cerrada el 5, hoy es 20
        Assert.Equal(3, d.Celdas.Count);
        Assert.All(d.Celdas.Values, c => Assert.Equal(EstadoDocumentoRequerido.Debe, c.Estado));

        await e.SubirAsync(hcs[0], "LISTA DE FIRMAS "); // en cualquier historia del servicio, sin importar mayusculas
        d = await e.DeudaAsync();
        Assert.Empty(d.Pendientes);
        Assert.All(d.Celdas.Values, c => Assert.Equal(EstadoDocumentoRequerido.Entregado, c.Estado));
    }

    [Fact]
    public async Task Varias_sesiones_van_en_gris_y_la_ultima_en_ambar()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync();
        await e.ServicioAsync(3, 1);
        var d = await e.DeudaAsync();
        Assert.Empty(d.Pendientes);
        Assert.All(d.Celdas.Values, c => Assert.Equal("Al final (1/3)", c.Texto));

        await using var e2 = await Escenario.CrearAsync();
        await e2.ExigirAsync();
        await e2.ServicioAsync(3, 2);
        var d2 = await e2.DeudaAsync();
        Assert.Equal(EstadoDocumentoRequerido.EnEstaVisita, Assert.Single(d2.Pendientes).Estado);
        Assert.Single(d2.Celdas.Values, c => c.Estado == EstadoDocumentoRequerido.EnEstaVisita);
    }

    [Fact]
    public async Task Servicio_a_medias_con_periodo_vencido_se_debe_y_sin_atender_no()
    {
        await using var e = await Escenario.CrearAsync(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
        await e.ExigirAsync();
        var (asig, _) = await e.ServicioAsync(5, 2);
        await e.ServicioAsync(5, 0);

        var p = Assert.Single((await e.DeudaAsync()).Pendientes);
        Assert.Equal(asig, p.AsignacionId);
        Assert.True(p.ServicioIncompleto);
        Assert.Equal(9, p.Dias); // debe desde el 1 de diciembre
    }

    [Fact]
    public async Task Cada_profesional_debe_la_suya_y_solo_ve_la_propia()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync();
        var otro = Guid.NewGuid();
        var (asig, hcs) = await e.ServicioAsync(2, 2);
        await e.ServicioAsync(2, 2, profesional: otro, asignacion: asig);
        await e.SubirAsync(hcs[1]);

        Assert.Equal(otro, Assert.Single((await e.DeudaAsync()).Pendientes).ProfesionalId);
        Assert.Empty((await e.DeudaAsync(await e.UsuarioAsync(profesionalId: e.Profesional))).Pendientes);
        Assert.Single((await e.DeudaAsync(await e.UsuarioAsync(profesionalId: otro))).Pendientes);
        Assert.Empty((await e.DeudaAsync(await e.UsuarioAsync())).Pendientes); // sin profesional vinculado
    }

    [Fact]
    public async Task Subcategoria_restringida_no_acepta_otra_y_lo_avisa()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync(MomentoDocumentoRequerido.AlTerminar, "TERAPIA OCUPACIONAL");
        var (_, hcs) = await e.ServicioAsync(1, 1);
        await e.SubirAsync(hcs[0], sub: "TERAPIA FISICA");
        Assert.Equal(1, Assert.Single((await e.DeudaAsync()).Pendientes).ArchivosOtraSubcategoria);

        await e.SubirAsync(hcs[0], sub: "Terapia Ocupacional");
        Assert.Empty((await e.DeudaAsync()).Pendientes);
    }

    [Fact]
    public async Task Cierre_bloquea_solo_la_ultima_sesion()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync();
        var prof = await e.UsuarioAsync(profesionalId: e.Profesional);
        var (_, media) = await e.ServicioAsync(3, 1, abrir: true);
        Assert.True(await e.Hc.CerrarAsync(media[1], "{}", prof));

        var (_, ultima) = await e.ServicioAsync(3, 2, abrir: true);
        await Assert.ThrowsAsync<CierreSinDocumentosException>(() => e.Hc.CerrarAsync(ultima[2], "{}", prof));
        Assert.Equal(HistoriaClinicaEstado.Abierta, (await e.Ctx.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == ultima[2])).Estado);

        await e.SubirAsync(ultima[2]);
        Assert.True(await e.Hc.CerrarAsync(ultima[2], "{}", prof));
    }

    [Fact]
    public async Task Cerrar_sin_documento_exige_permiso_y_motivo_y_queda_en_auditoria()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync();
        var sinPermiso = await e.UsuarioAsync();
        var conPermiso = await e.UsuarioAsync("Coordinador", PermisosUsuario.CerrarSinFirmas);
        var (_, hcs) = await e.ServicioAsync(1, 0, abrir: true);

        Task<bool> Cerrar(Guid actor, string? motivo) => e.Hc.CerrarAsync(hcs[0], "{}", actor, PreRevisionAlCerrar.SegunPolitica, motivo);
        await Assert.ThrowsAsync<CierreSinDocumentosException>(() => Cerrar(sinPermiso, "paciente fallecido"));
        await Assert.ThrowsAsync<CierreSinDocumentosException>(() => Cerrar(conPermiso, " "));
        Assert.True(await Cerrar(conPermiso, " paciente fallecido "));
        Assert.Contains(("historia-clinica.cerrar-sin-documentos", "paciente fallecido"), e.Audit.Escritos);
        Assert.Equal(EstadoDocumentoRequerido.Debe, Assert.Single((await e.DeudaAsync()).Pendientes).Estado);
    }

    [Fact]
    public async Task Historia_reabierta_para_corregir_no_se_bloquea()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync();
        var (_, hcs) = await e.ServicioAsync(1, 0, abrir: true);
        e.Ctx.SuperAdminAuditLogs.Add(new SuperAdminAuditLog
        {
            ActorUserId = e.Admin, ActionName = "historia-clinica.reabrir", EntityName = nameof(HistoriaClinica), EntityId = hcs[0], TenantId = Tenant,
        });
        await e.Ctx.SaveChangesAsync();

        Assert.True(await e.Hc.CerrarAsync(hcs[0], "{}", await e.UsuarioAsync()));
        Assert.Single((await e.DeudaAsync()).Pendientes);
    }

    [Fact]
    public async Task Cada_sesion_y_primera_sesion()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync(MomentoDocumentoRequerido.CadaSesion);
        var (_, hcs) = await e.ServicioAsync(3, 2, abrir: true);
        await e.SubirAsync(hcs[0]);
        Assert.Single(await e.Svc.FaltantesAlCerrarAsync(hcs[2]));
        var d = await e.DeudaAsync();
        Assert.Equal(hcs[1], Assert.Single(d.Pendientes, p => p.Estado == EstadoDocumentoRequerido.Debe).HistoriaClinicaId);
        Assert.Single(d.Pendientes, p => p.Estado == EstadoDocumentoRequerido.EnEstaVisita);

        await using var e2 = await Escenario.CrearAsync();
        await e2.ExigirAsync(MomentoDocumentoRequerido.PrimeraSesion);
        var (_, primera) = await e2.ServicioAsync(3, 0, abrir: true);
        Assert.Single(await e2.Svc.FaltantesAlCerrarAsync(primera[0]));
        var (_, segunda) = await e2.ServicioAsync(3, 1, abrir: true);
        Assert.Empty(await e2.Svc.FaltantesAlCerrarAsync(segunda[1]));
    }

    [Fact]
    public async Task Formato_base_hereda_lo_configurado_en_su_evolucion_y_otros_formatos_no_deben()
    {
        await using var e = await Escenario.CrearAsync();
        var evol = new FormDefinition { TenantId = Tenant, Codigo = "PP-FO-85_O", Nombre = "Evolucion TO" };
        e.Ctx.FormDefinitions.Add(evol);
        await e.Ctx.SaveChangesAsync();
        await e.Svc.GuardarPorFormularioAsync(evol.Id, new[]
        {
            new GuardarDocumentoRequeridoRequest(null, e.TipologiaId, Array.Empty<Guid>(), MomentoDocumentoRequerido.AlTerminar),
        }, e.Admin);
        var (asig, _) = await e.ServicioAsync(1, 1, formato: "hc-fo-11");
        await e.ServicioAsync(1, 1, formato: "OTRO");

        Assert.Equal(asig, Assert.Single((await e.DeudaAsync()).Pendientes).AsignacionId);
    }

    [Fact]
    public async Task Guardar_reemplaza_la_lista_y_rechaza_repetidos()
    {
        await using var e = await Escenario.CrearAsync();
        await e.ExigirAsync(MomentoDocumentoRequerido.AlTerminar, "TERAPIA FISICA");
        var fila = Assert.Single(await e.Svc.ListarPorFormularioAsync(e.FormId));
        Assert.Equal("Lista de firmas", fila.Categoria);
        Assert.Equal(e.Subs["TERAPIA FISICA"], Assert.Single(fila.SubcategoriaIds));

        var req = new GuardarDocumentoRequeridoRequest(fila.Id, e.TipologiaId, Array.Empty<Guid>(), MomentoDocumentoRequerido.CadaSesion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => e.Svc.GuardarPorFormularioAsync(e.FormId, new[] { req, req with { Id = null } }, e.Admin));
        await e.Svc.GuardarPorFormularioAsync(e.FormId, new[] { req }, e.Admin);
        var nueva = Assert.Single(await e.Svc.ListarPorFormularioAsync(e.FormId));
        Assert.Equal((fila.Id, MomentoDocumentoRequerido.CadaSesion, 0), (nueva.Id, nueva.Momento, nueva.SubcategoriaIds.Count));

        await e.Svc.GuardarPorFormularioAsync(e.FormId, Array.Empty<GuardarDocumentoRequeridoRequest>(), e.Admin);
        Assert.Empty(await e.Svc.ListarPorFormularioAsync(e.FormId));
    }

    [Fact]
    public void Permiso_de_excepcion_es_asignable_en_roles()
        => Assert.Single(ModuloCatalogo.Todos, m => m.Key == PermisosUsuario.CerrarSinFirmas);
}
