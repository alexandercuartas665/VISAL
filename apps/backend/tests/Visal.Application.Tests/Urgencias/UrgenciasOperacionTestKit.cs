using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Tests.Common;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Montaje de la Capa 8 Ola 3A: servicios reales de la Fase 8.1 + urgencias sobre EF InMemory compartido por
/// nombre (un kit por tenant). El usuario del contexto es mutable para los casos de dos usuarios (P4). InMemory no
/// tiene transacciones: la composicion transaccional real se prueba en Visal.Integration.Tests.
/// </summary>
internal sealed class UrgenciasOperacionTestKit
{
    public static readonly Guid TenantA = Guid.Parse("a3030303-0000-0000-0000-00000000000a");
    public static readonly Guid TenantB = Guid.Parse("b3030303-0000-0000-0000-00000000000b");
    public static readonly Guid UsuarioA = Guid.Parse("c3030303-0000-0000-0000-0000000000a1");
    public static readonly Guid UsuarioB = Guid.Parse("c3030303-0000-0000-0000-0000000000b2");
    public static readonly DateTimeOffset Ahora = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);

    public VisalDbContext Db { get; }
    public KitTenant Tenant { get; }
    public KitClock Clock { get; } = new(Ahora);
    public LocationService Locations { get; }
    public EpisodioService Episodios { get; }
    public EpisodioUbicacionService Ubicaciones { get; }
    public UrgenciasEpisodioService Urgencias { get; }
    public UrgenciasTableroService Tablero { get; }

    public UrgenciasOperacionTestKit(Guid tenantId, string dbName, InMemoryConsecutivoService? consecutivos = null)
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        Tenant = new KitTenant { TenantId = tenantId, UserId = UsuarioA };
        Db = new VisalDbContext(opts, Tenant);
        var factory = new TestDbContextFactory(Db, Tenant);
        var audit = new AuditWriter(Db);
        var cons = consecutivos ?? new InMemoryConsecutivoService(Tenant);
        var numeros = new EpisodioNumeroService(factory, cons);
        Locations = new LocationService(factory, Tenant, audit, Clock);
        Ubicaciones = new EpisodioUbicacionService(factory, Tenant, audit, Clock);
        Episodios = new EpisodioService(factory, Tenant, audit, Clock, numeros, Ubicaciones, Array.Empty<IReconciliacionNnListener>());
        Urgencias = new UrgenciasEpisodioService(factory, Tenant, audit, Clock, Episodios, Ubicaciones, cons);
        var registry = new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>());
        var aprobacion = new AprobacionClinicaService(factory, Tenant, new UsuarioTenantActual(factory, Tenant), registry, audit, Clock);
        var politicas = new UrgenciasPolicyService(factory, Tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        Tablero = new UrgenciasTableroService(factory, Clock, politicas);
    }

    public VisalDbContext Nuevo() => new((DbContextOptions<VisalDbContext>)Db.GetService<IDbContextOptions>(), Tenant);

    public Sucursal Sucursal(string codigo = "SCL", string nombre = "SANTIAGO DE CALI")
    {
        using var db = Nuevo();
        var s = new Sucursal { TenantId = Tenant.TenantId!.Value, Codigo = codigo, Nombre = nombre };
        db.Sucursales.Add(s);
        db.SaveChanges();
        return s;
    }

    public Paciente Paciente(string doc = "1000", string tipoDoc = "CC", bool activo = true)
    {
        using var db = Nuevo();
        var p = new Paciente
        {
            TenantId = Tenant.TenantId!.Value, NumeroDocumento = doc, TipoDocumento = tipoDoc, NombreCompleto = "PACIENTE " + doc,
            Sexo = "FEMENINO", FechaNacimiento = new DateOnly(1990, 6, 1), Activo = activo,
        };
        db.Pacientes.Add(p);
        db.SaveChanges();
        return p;
    }

    public Profesional Profesional(string nombre = "ADMISOR UNO")
    {
        using var db = Nuevo();
        var p = new Profesional { TenantId = Tenant.TenantId!.Value, NumeroDocumento = Guid.NewGuid().ToString("N")[..10], NombreCompleto = nombre };
        db.Profesionales.Add(p);
        db.SaveChanges();
        return p;
    }

    /// <summary>Sede de la sucursal -> unidad (servicio indicado) -> N boxes.</summary>
    public async Task<(Guid UnidadId, List<Guid> Boxes)> UnidadAsync(Sucursal suc, string codigo = "URG", LocationServicio servicio = LocationServicio.Urgencias, int boxes = 3)
    {
        var sedeId = await Locations.AsegurarSedeAsync(suc.Id);
        var unidad = await Locations.GuardarAsync(new GuardarLocationCmd(null, sedeId, LocationNivel.Unidad, "Unidad " + codigo, codigo + "-" + suc.Codigo,
            null, servicio, null, null, null, false, 1));
        var b = await Locations.GuardarVariosAsync(new GuardarLocationCmd(null, unidad.Id, LocationNivel.Box, "Box", "B" + codigo + "-" + suc.Codigo,
            null, null, null, null, null, false, 1, Cantidad: boxes));
        return (unidad.Id, b.Select(x => x.Id).ToList());
    }

    public Task<UrgenciasEpisodioDto> PrealertaAsync(Guid sucursalId, Guid unidadId, Guid? pacienteId = null, string? nnDescripcion = null) =>
        Urgencias.PrealertarAsync(new PrealertaCmd(sucursalId, unidadId, pacienteId, pacienteId is null, "Politraumatizado en moto", 15,
            MecanismoLlegada.AmbulanciaMedicalizada, "AMBULANCIAS DEL VALLE", "abc123", null, nnDescripcion));

    public Task<UrgenciasEpisodioDto> LlegadaAsync(Guid sucursalId, Guid unidadId, Guid? pacienteId, Guid? prealertaId = null,
        DateTimeOffset? llegadaEn = null, bool esNn = false, string motivo = "Dolor toracico") =>
        Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(prealertaId, sucursalId, unidadId, pacienteId, esNn, esNn ? "Hombre de unos 40 anos" : null,
            motivo, MecanismoLlegada.Espontaneo, llegadaEn, "MARIA PEREZ", "Hija", "3001234567", false, false, null));

    public Episodio Episodio(Guid id) { using var c = Nuevo(); return c.Episodios.AsNoTracking().First(e => e.Id == id); }
    public Location Location(Guid id) { using var c = Nuevo(); return c.Locations.AsNoTracking().First(l => l.Id == id); }
    public Paciente PacienteDb(Guid id) { using var c = Nuevo(); return c.Pacientes.AsNoTracking().First(p => p.Id == id); }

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
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
