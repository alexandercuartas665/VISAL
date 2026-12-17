using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Montaje de la Capa 8 Ola 2: EF InMemory compartido por nombre, un kit por (tenant, usuario de plataforma) con los
/// servicios reales de gobierno y configuracion. El usuario de plataforma del contexto tiene su TenantUser en el
/// tenant (lo que traduce IUsuarioTenantActual). Los UNIQUE parciales y la transaccion de activacion se prueban en
/// Visal.Integration.Tests.
/// </summary>
internal sealed class UrgenciasConfigTestKit
{
    public static readonly Guid TenantA = Guid.Parse("a8080808-0000-0000-0000-00000000000a");
    public static readonly Guid TenantB = Guid.Parse("b8080808-0000-0000-0000-00000000000b");
    public static readonly DateTimeOffset Ahora = new(2026, 12, 4, 15, 0, 0, TimeSpan.Zero);

    public VisalDbContext Db { get; }
    public string DbName { get; }
    public KitTenant Tenant { get; }
    public IMemoryCache Cache { get; }
    public KitClock Clock { get; } = new(Ahora);
    public IApplicationDbContextFactory Factory { get; }
    public UsuarioTenantActual UsuarioActual { get; }
    public AprobacionClinicaService Aprobacion { get; }
    public AprobadorClinicoService Aprobadores { get; }
    public UrgenciasPolicyService Politicas { get; }
    public ProtocoloTriajeService Protocolos { get; }
    public HospitalizacionPolicyService Hospitalizacion { get; }
    public CodigoActivacionService Codigos { get; }

    /// <param name="platformUserId">Usuario de plataforma del contexto (ITenantContext.UserId).</param>
    public UrgenciasConfigTestKit(Guid tenantId, string dbName, Guid platformUserId, IMemoryCache? cache = null)
    {
        DbName = dbName;
        Tenant = new KitTenant { TenantId = tenantId, UserId = platformUserId };
        Cache = cache ?? new MemoryCache(new MemoryCacheOptions());
        var opts = new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .AddInterceptors(new AuditableTenantInterceptor(Tenant, TimeProvider.System)).Options;
        Db = new VisalDbContext(opts, Tenant);
        Factory = new TestDbContextFactory(Db, Tenant);
        var audit = new AuditWriter(Db);
        var registry = new AmbitoAprobacionRegistry(new[]
        {
            new AmbitoAprobacion(AmbitosAprobacion.TriajeProtocolo, async (db, id, ct) => await db.ProtocolosTriajeVersion.FirstOrDefaultAsync(x => x.Id == id, ct)),
            new AmbitoAprobacion(AmbitosAprobacion.UrgenciasPolicy, async (db, id, ct) => await db.UrgenciasPolicies.FirstOrDefaultAsync(x => x.Id == id, ct)),
            new AmbitoAprobacion(AmbitosAprobacion.HospitalizacionPolicy, async (db, id, ct) => await db.HospitalizacionPolicies.FirstOrDefaultAsync(x => x.Id == id, ct)),
            new AmbitoAprobacion(AmbitosAprobacion.HospitalizacionChecklistEgreso, async (db, id, ct) => await db.EgresoChecklistVersiones.FirstOrDefaultAsync(x => x.Id == id, ct)),
            new AmbitoAprobacion(AmbitosAprobacion.FormularioClinico, (_, _, _) => Task.FromResult<IVersionClinicaAprobable?>(null)),
        });
        UsuarioActual = new UsuarioTenantActual(Factory, Tenant);
        Aprobacion = new AprobacionClinicaService(Factory, Tenant, UsuarioActual, registry, audit, Clock);
        Aprobadores = new AprobadorClinicoService(Factory, Tenant, registry, audit);
        Politicas = new UrgenciasPolicyService(Factory, Tenant, Cache, audit, Aprobacion);
        Hospitalizacion = new HospitalizacionPolicyService(Factory, Tenant, Cache, audit, Clock, Aprobacion, UsuarioActual);
        Protocolos = new ProtocoloTriajeService(Factory, Tenant, audit, Clock, Aprobacion, Politicas);
        Codigos = new CodigoActivacionService(Factory, Tenant, audit, Clock, Politicas, new AlertaClinicaService(Factory, Tenant, audit, Clock),
            new EpisodioUbicacionService(Factory, Tenant, audit, Clock), NotificadorCodigoNulo.Instancia,
            NullLogger<CodigoActivacionService>.Instance);
    }

    public VisalDbContext Nuevo() => (VisalDbContext)Factory.Create();

    /// <summary>PlatformUser + TenantUser (en el tenant del kit) para el usuario del contexto u otro.</summary>
    public Guid TenantUser(Guid? platformUserId = null, PlatformUserStatus estado = PlatformUserStatus.Active, string? nombre = null)
    {
        var pu = platformUserId ?? Tenant.UserId!.Value;
        using var db = Nuevo();
        if (!db.PlatformUsers.Any(p => p.Id == pu))
        {
            db.PlatformUsers.Add(new PlatformUser { Id = pu, Email = pu.ToString("N")[..8] + "@visal.test", DisplayName = nombre ?? "USUARIO " + pu.ToString("N")[..4], Status = PlatformUserStatus.Active });
        }
        var tu = new TenantUser { TenantId = Tenant.TenantId!.Value, PlatformUserId = pu, Email = pu.ToString("N")[..8] + "@visal.test", Status = estado };
        db.TenantUsers.Add(tu);
        db.SaveChanges();
        return tu.Id;
    }

    public Guid Sucursal(string codigo = "SCL")
    {
        using var db = Nuevo();
        var s = new Sucursal { TenantId = Tenant.TenantId!.Value, Codigo = codigo, Nombre = "SEDE " + codigo };
        db.Sucursales.Add(s);
        db.SaveChanges();
        return s.Id;
    }

    public Guid FormTriaje(string codigo = "TRIAJE-ADULTO", string? tipo = "TRIAJE")
    {
        using var db = Nuevo();
        var f = new FormDefinition { TenantId = Tenant.TenantId!.Value, Codigo = codigo, Nombre = codigo, Tipo = tipo };
        db.FormDefinitions.Add(f);
        db.SaveChanges();
        return f.Id;
    }

    public void Aprobador(Guid tenantUserId, string ambito, Guid? sucursalId, bool activo = true)
    {
        using var db = Nuevo();
        db.AprobadoresClinicos.Add(new AprobadorClinico { TenantId = Tenant.TenantId!.Value, UsuarioId = tenantUserId, Ambito = ambito, SucursalId = sucursalId, Activo = activo });
        db.SaveChanges();
    }

    /// <summary>Version sembrada directo (para estados que el servicio no produce en un paso).</summary>
    public Guid Version(Guid form, Guid? sucursalId, ProtocoloEstado estado, string codigo = "SET", int version = 1,
        PoblacionTriaje poblacion = PoblacionTriaje.General, bool esSeed = false, bool aprobado = false)
    {
        using var db = Nuevo();
        var p = new ProtocoloTriajeVersion
        {
            TenantId = Tenant.TenantId!.Value, SucursalId = sucursalId, Codigo = codigo, Version = version, Nombre = codigo + " v" + version,
            Poblacion = poblacion, FormDefinitionId = form, DefinicionJson = Definicion, Estado = estado, EsSeed = esSeed,
            AprobadoEn = aprobado ? Ahora : null,
        };
        db.ProtocolosTriajeVersion.Add(p);
        db.SaveChanges();
        return p.Id;
    }

    /// <summary>Politica Borrador sembrada directo (p. ej. con HabilitadoProduccion, que SaveAsync no deja en Borrador).</summary>
    public Guid PoliticaSembrada(Guid? sucursalId, bool produccion)
    {
        using var db = Nuevo();
        var p = new UrgenciasPolicy { TenantId = Tenant.TenantId!.Value, SucursalId = sucursalId, HabilitadoProduccion = produccion };
        db.UrgenciasPolicies.Add(p);
        db.SaveChanges();
        return p.Id;
    }

    /// <summary>Ola 8B-2 (U5): SaveAsync ya no cambia HabilitadoProduccion; produccion va por HabilitarProduccionAsync.</summary>
    public Task<UrgenciasPolicyDto> PoliticaAsync(Guid? sucursalId, bool permitirNoAprobado = false, int nivelCritico = 2) =>
        Politicas.SaveAsync(UrgenciasPolicyDto.Defaults(sucursalId) with
        {
            PermitirProtocoloNoAprobado = permitirNoAprobado, NivelCriticoMax = nivelCritico,
        });

    /// <summary>Ola 8B-2: deja la politica Aprobado directo (el ciclo de aprobacion lo prueban los tests de la Ola 2).</summary>
    public void Aprobada(Guid policyId)
    {
        using var db = Nuevo();
        db.UrgenciasPolicies.Single(p => p.Id == policyId).Estado = ProtocoloEstado.Aprobado;
        db.SaveChanges();
    }

    public const string Definicion = """
{"niveles":[{"nivel":1,"nombre":"Rojo","color":"#dc2626","tiempoObjetivoMin":0,"reevaluacionCadaMin":0,"circuito":"Reanimacion"},
{"nivel":5,"nombre":"Azul","color":"#2563eb","tiempoObjetivoMin":120,"reevaluacionCadaMin":120,"circuito":"Rapido"}],
"reglas":[{"id":"R01","nivel":1,"cuando":{"campo":"glasgow","op":"<=","valor":8},"etiqueta":"Glasgow"},
{"id":"R90","nivel":5,"cuando":{"default":true},"etiqueta":"Sin discriminador"}],
"modoResolucion":"nivelMasUrgente","camposObligatorios":["glasgow"]}
""";

    public int Auditorias(string accion, Guid? entidad = null)
    {
        using var db = Nuevo();
        return db.SuperAdminAuditLogs.Count(a => a.ActionName == accion && (entidad == null || a.EntityId == entidad));
    }

    internal sealed class KitTenant : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    internal sealed class KitClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
