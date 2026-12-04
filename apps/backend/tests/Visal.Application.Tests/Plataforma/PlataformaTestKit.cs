using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;

namespace Visal.Application.Tests.Plataforma;

/// <summary>
/// Montaje comun de la Capa 20 Ola 1: EF InMemory compartido por nombre, un kit por tenant (el query filter por
/// TenantId aplica igual que en Postgres), cache propia y servicios reales. La particion mensual de
/// audit_lecturas_hc y los indices se prueban en Visal.Integration.Tests (AuditLecturaParticionPgTests).
/// </summary>
internal sealed class PlataformaTestKit
{
    public static readonly Guid TenantA = Guid.Parse("a2020202-0000-0000-0000-00000000000a");
    public static readonly Guid TenantB = Guid.Parse("b2020202-0000-0000-0000-00000000000b");

    public VisalDbContext Db { get; }
    public KitTenant Tenant { get; }
    public KitOrigen Origen { get; } = new();
    public IMemoryCache Cache { get; } = new MemoryCache(new MemoryCacheOptions());
    public PoliticaAccesoClinicoService Politicas { get; }
    public RelacionAsistencialResolver Resolver { get; }
    public ClinicalReadAuditor Auditor { get; }
    public AuditLecturaConsultaService Consulta { get; }
    public KitNotifier Notifier { get; } = new();
    public AccesoEmergenciaService Accesos { get; }
    public ClinicalAccessGuard Guard { get; }
    public TestDbContextFactory Factory { get; }

    public PlataformaTestKit(Guid tenantId, string dbName, Guid? usuarioId = null)
    {
        Tenant = new KitTenant { TenantId = tenantId, UserId = usuarioId ?? Guid.NewGuid() };
        // Mismo interceptor que la app (created_at, tenant): el rate limit del aviso al Owner lee created_at.
        var opts = new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(new AuditableTenantInterceptor(Tenant, TimeProvider.System)).Options;
        Db = new VisalDbContext(opts, Tenant);
        Factory = new TestDbContextFactory(Db, Tenant);
        Politicas = new PoliticaAccesoClinicoService(Factory, Tenant, Cache, new AuditWriter(Db));
        Resolver = new RelacionAsistencialResolver(Factory, Tenant, Cache);
        Auditor = new ClinicalReadAuditor(Factory, Tenant, Politicas, Resolver, Origen, NullLogger<ClinicalReadAuditor>.Instance);
        Consulta = new AuditLecturaConsultaService(Factory, Tenant);
        Accesos = new AccesoEmergenciaService(Factory, Tenant, Politicas, new AuditWriter(Db), Origen, Notifier, NullLogger<AccesoEmergenciaService>.Instance);
        Guard = new ClinicalAccessGuard(Resolver, Politicas, Accesos);
    }

    /// <summary>Politica con produccion habilitada y relacion asistencial exigida (lo que activa el break-the-glass).</summary>
    public Task<PoliticaAccesoClinicoDto> PoliticaProduccionAsync(bool exigir = true, bool btg = true, bool notificar = true) =>
        Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { HabilitadoProduccion = true, ExigirRelacionAsistencial = exigir, BreakTheGlassHabilitado = btg, BreakTheGlassNotificarOwnerEmail = notificar });

    /// <summary>Acceso sembrado directo (para estados que el servicio no produce de inmediato, como un vencido).</summary>
    public AccesoEmergencia Acceso(Guid usuarioId, Guid pacienteId, DateTimeOffset venceEn, AccesoEmergenciaEstado estado = AccesoEmergenciaEstado.Activo,
        AccesoEmergenciaRevision revision = AccesoEmergenciaRevision.Pendiente, DateTimeOffset? revisionVenceEn = null)
    {
        var a = new AccesoEmergencia
        {
            TenantId = TenantId, UsuarioId = usuarioId, PacienteId = pacienteId, Motivo = AccesoEmergenciaMotivo.Interconsulta,
            Justificacion = "Paciente trasladado de otra sede sin asignacion", SolicitadoEn = venceEn.AddHours(-4), VenceEn = venceEn,
            Estado = estado, Revision = revision, RevisionVenceEn = revisionVenceEn ?? venceEn.AddHours(68),
        };
        Db.AccesosEmergencia.Add(a);
        Db.SaveChanges();
        return a;
    }

    public VisalDbContext Nuevo() => new((DbContextOptions<VisalDbContext>)Db.GetService<IDbContextOptions>(), Tenant);

    public Guid TenantId => Tenant.TenantId!.Value;

    public PlatformUser PlatformUser(Guid? id = null, string nombre = "Usuario", PlatformRole? rol = null)
    {
        var u = new PlatformUser { Id = id ?? Guid.NewGuid(), Email = nombre.Replace(' ', '.').ToLowerInvariant() + "@visal.test", DisplayName = nombre, PlatformRole = rol };
        Db.PlatformUsers.Add(u);
        Db.SaveChanges();
        return u;
    }

    public TenantUser Miembro(Guid platformUserId, TenantRole rol = TenantRole.Advisor, Guid? profesionalId = null, Guid? rolId = null, Guid? sucursalId = null)
    {
        var tu = new TenantUser
        {
            TenantId = TenantId, PlatformUserId = platformUserId, Email = platformUserId.ToString("N")[..8] + "@visal.test",
            TenantRole = rol, ProfesionalId = profesionalId, RolId = rolId, SucursalId = sucursalId,
        };
        Db.TenantUsers.Add(tu);
        Db.SaveChanges();
        return tu;
    }

    public Paciente Paciente(string doc, string nombre = "PACIENTE", bool activo = true)
    {
        var p = new Paciente { TenantId = TenantId, NumeroDocumento = doc, TipoDocumento = "CC", NombreCompleto = nombre, Activo = activo };
        Db.Pacientes.Add(p);
        Db.SaveChanges();
        return p;
    }

    public Profesional Profesional()
    {
        var p = new Profesional { TenantId = TenantId, NumeroDocumento = Guid.NewGuid().ToString("N")[..10], NombreCompleto = "MEDICO" };
        Db.Profesionales.Add(p);
        Db.SaveChanges();
        return p;
    }

    public AsignacionTurno Turno(Guid pacienteId, Guid profesionalId, Guid? cierrePeriodoId = null)
    {
        var a = new Asignacion
        {
            TenantId = TenantId, LoteId = Guid.NewGuid(), PacienteId = pacienteId, Sucursal = "SANTIAGO DE CALI",
            ServicioId = "S1", NombreServicio = "TERAPIA", TipoServicio = "TERAPIA", ContratoCodigo = "C1", Cantidad = 1,
        };
        Db.Asignaciones.Add(a);
        var t = new AsignacionTurno { TenantId = TenantId, AsignacionId = a.Id, ProfesionalId = profesionalId, Cantidad = 1, CierrePeriodoId = cierrePeriodoId };
        Db.AsignacionTurnos.Add(t);
        Db.SaveChanges();
        return t;
    }

    public EpisodioParticipante Participante(Guid pacienteId, Guid profesionalId, DateTimeOffset? hasta = null)
    {
        var e = new Episodio { TenantId = TenantId, PacienteId = pacienteId, Tipo = EpisodioTipo.Urgencias, SucursalId = Guid.NewGuid(), Numero = "URG-" + Guid.NewGuid().ToString("N")[..6] };
        Db.Episodios.Add(e);
        var p = new EpisodioParticipante { TenantId = TenantId, EpisodioId = e.Id, ProfesionalId = profesionalId, Rol = ParticipanteRol.MedicoTratante, Desde = DateTimeOffset.UtcNow.AddHours(-1), Hasta = hasta };
        Db.EpisodioParticipantes.Add(p);
        Db.SaveChanges();
        return p;
    }

    /// <summary>Fila sembrada directo (sin pasar por el auditor), para probar la consulta.</summary>
    public AuditLecturaHc Fila(Guid usuarioId, Guid pacienteId, DateTimeOffset cuando, AccesoClinicoAccion accion = AccesoClinicoAccion.Lectura,
        bool relacion = true, Guid? emergencia = null, string pantalla = "/atencion", string? numero = "HC-000001",
        ObjetoClinicoTipo objeto = ObjetoClinicoTipo.HistoriaClinica, AccesoClinicoFinalidad finalidad = AccesoClinicoFinalidad.AtencionDirecta)
    {
        var f = new AuditLecturaHc
        {
            TenantId = TenantId, UsuarioId = usuarioId, PacienteId = pacienteId, ObjetoTipo = objeto, ObjetoId = Guid.NewGuid(),
            ObjetoNumero = numero, Accion = accion, Finalidad = finalidad, Pantalla = pantalla, TeniaRelacionAsistencial = relacion,
            AccesoEmergenciaId = emergencia, OcurridoEn = cuando,
        };
        Db.AuditLecturasHc.Add(f);
        Db.SaveChanges();
        return f;
    }

    public List<AuditLecturaHc> Filas()
    {
        using var c = Nuevo();
        return c.AuditLecturasHc.AsNoTracking().OrderBy(x => x.OcurridoEn).ToList();
    }

    internal sealed class KitTenant : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    internal sealed class KitNotifier : IPlataformaAlertNotifier
    {
        public List<PlataformaAlerta> Alertas { get; } = new();
        public Task NotificarAsync(PlataformaAlerta alerta, CancellationToken ct = default)
        {
            Alertas.Add(alerta);
            return Task.CompletedTask;
        }
    }

    internal sealed class KitOrigen : IClinicalAccessOrigen
    {
        public string? IpAddress { get; set; } = "10.20.30.40";
        public string? CorrelationId { get; set; } = "cid-test";
        public string? SesionId { get; set; }
    }
}
