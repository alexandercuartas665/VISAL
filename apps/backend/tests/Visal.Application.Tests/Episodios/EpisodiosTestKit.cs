using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.Tests.Common;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;

namespace Visal.Application.Tests.Episodios;

/// <summary>
/// Montaje comun de los tests de la Fase 8.1 Ola 2: EF InMemory compartido por nombre, un contexto de
/// servicios por tenant (el query filter por TenantId aplica igual que en Postgres), reloj fijo,
/// InMemoryConsecutivoService y AuditWriter real. InMemory no tiene transacciones ni FOR UPDATE: la
/// concurrencia y el contrato D16 real se prueban en Visal.Integration.Tests.
/// </summary>
internal sealed class EpisodiosTestKit
{
    public static readonly Guid TenantA = Guid.Parse("a1111111-1111-1111-1111-111111111111");
    public static readonly Guid TenantB = Guid.Parse("b2222222-2222-2222-2222-222222222222");
    public static readonly Guid UsuarioA = Guid.Parse("c3333333-3333-3333-3333-333333333333");
    public static readonly DateTimeOffset Ahora = new(2026, 12, 3, 15, 0, 0, TimeSpan.Zero);

    public VisalDbContext Db { get; }
    public KitTenant Tenant { get; }
    public KitClock Clock { get; } = new(Ahora);
    public LocationService Locations { get; }
    public EpisodioUbicacionService Ubicaciones { get; }
    public EpisodioService Episodios { get; }
    public EpisodioNumeroService Numeros { get; }
    public EpisodiosDomiciliariosCierreService Cierre { get; }
    public List<(Guid Episodio, Guid Provisional, Guid Real)> Reconciliaciones { get; } = new();

    public EpisodiosTestKit(Guid tenantId, string dbName, InMemoryConsecutivoService? consecutivos = null)
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>()
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        Tenant = new KitTenant { TenantId = tenantId, UserId = UsuarioA };
        Db = new VisalDbContext(opts, Tenant);
        var factory = new TestDbContextFactory(Db, Tenant);
        var audit = new AuditWriter(Db);
        Numeros = new EpisodioNumeroService(factory, consecutivos ?? new InMemoryConsecutivoService(Tenant));
        Locations = new LocationService(factory, Tenant, audit, Clock);
        Ubicaciones = new EpisodioUbicacionService(factory, Tenant, audit, Clock);
        Episodios = new EpisodioService(factory, Tenant, audit, Clock, Numeros, Ubicaciones,
            new IReconciliacionNnListener[] { new ListenerFake(Reconciliaciones) });
        Cierre = new EpisodiosDomiciliariosCierreService(factory, Episodios, Clock);
    }

    /// <summary>Contexto nuevo sobre el mismo store (lectura fresca sin cache de tracking).</summary>
    public VisalDbContext Nuevo() =>
        new((DbContextOptions<VisalDbContext>)Db.GetService<IDbContextOptions>(), Tenant);

    public Sucursal Sucursal(string codigo = "SCL", string nombre = "SANTIAGO DE CALI")
    {
        var s = new Sucursal { TenantId = Tenant.TenantId!.Value, Codigo = codigo, Nombre = nombre };
        Db.Sucursales.Add(s);
        Db.SaveChanges();
        return s;
    }

    public Paciente Paciente(string doc = "1000", string? sexo = "FEMENINO", string tipoDoc = "CC")
    {
        var p = new Paciente { TenantId = Tenant.TenantId!.Value, NumeroDocumento = doc, TipoDocumento = tipoDoc, NombreCompleto = "PACIENTE " + doc, Sexo = sexo };
        Db.Pacientes.Add(p);
        Db.SaveChanges();
        return p;
    }

    public Profesional Profesional(string nombre = "MEDICO UNO")
    {
        var p = new Profesional { TenantId = Tenant.TenantId!.Value, NumeroDocumento = Guid.NewGuid().ToString("N")[..10], NombreCompleto = nombre };
        Db.Profesionales.Add(p);
        Db.SaveChanges();
        return p;
    }

    public Asignacion Asignacion(Guid pacienteId)
    {
        var a = new Asignacion
        {
            TenantId = Tenant.TenantId!.Value, LoteId = Guid.NewGuid(), PacienteId = pacienteId, Sucursal = "SANTIAGO DE CALI",
            ServicioId = "S1", NombreServicio = "TERAPIA", TipoServicio = "TERAPIA", ContratoCodigo = "C1", Cantidad = 1,
        };
        Db.Asignaciones.Add(a);
        Db.SaveChanges();
        return a;
    }

    /// <summary>Sede -> Unidad Urgencias -> 3 boxes y Habitacion (cohorte) -> 2 camas.</summary>
    public async Task<Arbol> ArbolAsync(Sucursal suc, LocationSexoCohorte? cohorteHab = LocationSexoCohorte.F)
    {
        var sedeId = await Locations.AsegurarSedeAsync(suc.Id);
        var unidad = await Locations.GuardarAsync(new GuardarLocationCmd(null, sedeId, LocationNivel.Unidad, "Urgencias", "URG-" + suc.Codigo,
            null, LocationServicio.Urgencias, null, null, 12, false, 1));
        var boxes = await Locations.GuardarVariosAsync(new GuardarLocationCmd(null, unidad.Id, LocationNivel.Box, "Box", "BOX-" + suc.Codigo,
            null, null, null, null, null, false, 1, Cantidad: 3));
        var hab = await Locations.GuardarAsync(new GuardarLocationCmd(null, unidad.Id, LocationNivel.Habitacion, "Hab 1", "H1-" + suc.Codigo,
            null, null, null, cohorteHab, null, false, 10));
        var camas = await Locations.GuardarVariosAsync(new GuardarLocationCmd(null, hab.Id, LocationNivel.Cama, "Cama", "C1-" + suc.Codigo,
            null, null, null, null, null, false, 1, Cantidad: 2));
        return new Arbol(sedeId, unidad.Id, boxes.Select(b => b.Id).ToList(), hab.Id, camas.Select(c => c.Id).ToList());
    }

    public Task<EpisodioDto> AbrirUrgenciasAsync(Guid pacienteId, Guid sucursalId, Guid? location = null, EpisodioEstado inicial = EpisodioEstado.Arrived) =>
        Episodios.AbrirAsync(new AbrirEpisodioCmd(pacienteId, EpisodioTipo.Urgencias, sucursalId, inicial, EpisodioPrioridad.Urgente,
            "Dolor toracico", EpisodioTipoIngreso.Urgencias, null, null, false, null, location, null));

    public Location Location(Guid id) { using var c = Nuevo(); return c.Locations.AsNoTracking().First(l => l.Id == id); }
    public Episodio Episodio(Guid id) { using var c = Nuevo(); return c.Episodios.AsNoTracking().First(e => e.Id == id); }

    public sealed record Arbol(Guid SedeId, Guid UnidadId, List<Guid> Boxes, Guid HabitacionId, List<Guid> Camas);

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

    private sealed class ListenerFake(List<(Guid, Guid, Guid)> destino) : IReconciliacionNnListener
    {
        public Task OnPacienteReconciliadoAsync(IApplicationDbContext db, Guid episodioId, Guid pacienteProvisionalId, Guid pacienteRealId, CancellationToken ct)
        {
            destino.Add((episodioId, pacienteProvisionalId, pacienteRealId));
            return Task.CompletedTask;
        }
    }
}
