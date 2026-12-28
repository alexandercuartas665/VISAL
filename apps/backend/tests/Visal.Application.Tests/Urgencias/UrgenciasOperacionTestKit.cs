using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Tenancy;
using Visal.Application.Tests.Common;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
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
    public AlertaClinicaService Alertas { get; }
    public UrgenciasPolicyService Politicas { get; }
    public ProtocoloTriajeService Protocolos { get; }
    public TriajeService Triaje { get; }
    public UrgenciasVencimientosService Vencimientos { get; }
    public CodigoActivacionService Codigos { get; }
    public SaturacionService Saturacion { get; }
    /// <summary>Ola 8B-2: solo con conAutorizaciones (sin el servicio, override con politica y Negra quedan fail-closed).</summary>
    public AutorizacionTokenService? Autorizaciones { get; }
    public KitNotifier Notifier { get; } = new();
    public IApplicationDbContextFactory Factory { get; }

    public UrgenciasOperacionTestKit(Guid tenantId, string dbName, InMemoryConsecutivoService? consecutivos = null,
        IEnumerable<IUrgenciasEgresoListener>? egresoListeners = null, bool conAutorizaciones = false)
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)).Options;
        Tenant = new KitTenant { TenantId = tenantId, UserId = UsuarioA };
        Db = new VisalDbContext(opts, Tenant);
        var factory = new TestDbContextFactory(Db, Tenant);
        Factory = factory;
        var audit = new AuditWriter(Db);
        Alertas = new AlertaClinicaService(factory, Tenant, audit, Clock);
        var cons = consecutivos ?? new InMemoryConsecutivoService(Tenant);
        var numeros = new EpisodioNumeroService(factory, cons);
        Locations = new LocationService(factory, Tenant, audit, Clock);
        Ubicaciones = new EpisodioUbicacionService(factory, Tenant, audit, Clock);
        Episodios = new EpisodioService(factory, Tenant, audit, Clock, numeros, Ubicaciones, Array.Empty<IReconciliacionNnListener>());
        Autorizaciones = conAutorizaciones ? new AutorizacionTokenService(factory, Tenant, audit, Clock) : null;
        var registry = new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>());
        var aprobacion = new AprobacionClinicaService(factory, Tenant, new UsuarioTenantActual(factory, Tenant), registry, audit, Clock);
        Politicas = new UrgenciasPolicyService(factory, Tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        Urgencias = new UrgenciasEpisodioService(factory, Tenant, audit, Clock, Episodios, Ubicaciones, cons, Alertas, Politicas,
            egresoListeners, NullLogger<UrgenciasEpisodioService>.Instance, autorizaciones: Autorizaciones);
        Tablero = new UrgenciasTableroService(factory, Clock, Politicas);
        Protocolos = new ProtocoloTriajeService(factory, Tenant, audit, Clock, aprobacion, Politicas);
        Triaje = new TriajeService(factory, Tenant, audit, Clock, Episodios, Protocolos, Politicas, Alertas, Autorizaciones);
        Codigos = new CodigoActivacionService(factory, Tenant, audit, Clock, Politicas, Alertas, Ubicaciones, Notifier,
            NullLogger<CodigoActivacionService>.Instance);
        Saturacion = new SaturacionService(factory, Tenant, audit, Clock, Politicas, Alertas, Autorizaciones);
        Vencimientos = NuevoVencimientos();
    }

    /// <summary>Worker de la unidad con los servicios del kit (tambien para simular un reinicio).</summary>
    public UrgenciasVencimientosService NuevoVencimientos()
    {
        var audit = new AuditWriter(Db);
        return new UrgenciasVencimientosService(Factory, Clock, Politicas, Alertas, NullLogger<UrgenciasVencimientosService>.Instance,
            Ubicaciones, audit, Tenant, Saturacion);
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

    /// <summary>Ola 8A (item 12): por defecto vinculado a la sede de Cali (Profesionales > Sedes), como el certificante exige.</summary>
    public Profesional Profesional(string nombre = "ADMISOR UNO", string? agencia = "SANTIAGO DE CALI")
    {
        using var db = Nuevo();
        var p = new Profesional { TenantId = Tenant.TenantId!.Value, NumeroDocumento = Guid.NewGuid().ToString("N")[..10], NombreCompleto = nombre };
        db.Profesionales.Add(p);
        if (agencia is not null) db.ProfesionalAgencias.Add(new ProfesionalAgencia { TenantId = p.TenantId, ProfesionalId = p.Id, Agencia = agencia });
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

    // ---------- Ola 4A: protocolo, politica y triaje ----------

    /// <summary>
    /// Protocolo de prueba (5 niveles, SET-like): N1 Glasgow &lt;= 8 (cadencia 0), N2 SpO2 &lt; 90 (15 min), N3 EVA &gt;= 7
    /// (30 min), N5 por defecto (120 min). Obligatorios: glasgow y fc.
    /// </summary>
    public const string Definicion = """
{"niveles":[{"nivel":1,"nombre":"Reanimacion","color":"#dc2626","tiempoObjetivoMin":0,"reevaluacionCadaMin":0,"circuito":"Reanimacion"},
{"nivel":2,"nombre":"Emergencia","color":"#ea580c","tiempoObjetivoMin":15,"reevaluacionCadaMin":15,"circuito":"Reanimacion"},
{"nivel":3,"nombre":"Urgencia","color":"#ca8a04","tiempoObjetivoMin":30,"reevaluacionCadaMin":30,"circuito":"Consulta"},
{"nivel":4,"nombre":"Menos urgente","color":"#16a34a","tiempoObjetivoMin":60,"reevaluacionCadaMin":60,"circuito":"Rapido"},
{"nivel":5,"nombre":"No urgente","color":"#2563eb","tiempoObjetivoMin":120,"reevaluacionCadaMin":120,"circuito":"Rapido"}],
"reglas":[{"id":"R01","nivel":1,"cuando":{"campo":"glasgow","op":"<=","valor":8},"etiqueta":"Glasgow <= 8"},
{"id":"R10","nivel":2,"cuando":{"campo":"spo2","op":"<","valor":90},"etiqueta":"SpO2 < 90"},
{"id":"R20","nivel":3,"cuando":{"campo":"dolor_eva","op":">=","valor":7},"etiqueta":"Dolor severo"},
{"id":"R90","nivel":5,"cuando":{"default":true},"etiqueta":"Sin discriminador"}],
"modoResolucion":"nivelMasUrgente","camposObligatorios":["glasgow","fc"]}
""";

    /// <summary>Respuestas del FormViewer (todo string, como las entrega la UI).</summary>
    public static string Respuestas(int glasgow = 15, int fc = 80, int spo2 = 97, int eva = 0, string? extra = null) =>
        $"{{\"glasgow\":\"{glasgow}\",\"fc\":\"{fc}\",\"spo2\":\"{spo2}\",\"dolor_eva\":\"{eva}\",\"motivo_consulta\":\"dolor\"{extra}}}";

    /// <summary>Version Activo sembrada directo (el ciclo de aprobacion lo prueban los tests de la Ola 2).</summary>
    public Guid Protocolo(Guid? sucursalId, PoblacionTriaje poblacion = PoblacionTriaje.General, bool aprobado = true, string definicion = Definicion,
        string codigo = "SET", int version = 1)
    {
        using var db = Nuevo();
        var f = new FormDefinition { TenantId = Tenant.TenantId!.Value, Codigo = "TRIAJE-" + Guid.NewGuid().ToString("N")[..6], Nombre = "Triaje", Tipo = "TRIAJE" };
        db.FormDefinitions.Add(f);
        var p = new ProtocoloTriajeVersion
        {
            TenantId = Tenant.TenantId!.Value, SucursalId = sucursalId, Codigo = codigo, Version = version, Nombre = codigo, Poblacion = poblacion,
            FormDefinitionId = f.Id, DefinicionJson = definicion, Estado = ProtocoloEstado.Activo, AprobadoEn = aprobado ? Ahora : null,
        };
        db.ProtocolosTriajeVersion.Add(p);
        db.SaveChanges();
        return p.Id;
    }

    /// <summary>Politica de la sede (o del tenant) por el servicio, que invalida su cache.</summary>
    public Task<UrgenciasPolicyDto> PoliticaAsync(Guid? sucursalId, Func<UrgenciasPolicyDto, UrgenciasPolicyDto> cambio) =>
        Politicas.SaveAsync(cambio(UrgenciasPolicyDto.Defaults(sucursalId)));

    /// <summary>
    /// R-fix H-R-7: un tipo de profesional certificante en la politica de la sede, asignado a los profesionales dados
    /// (sin tipos configurados el fallecimiento se rechaza, fail-closed).
    /// </summary>
    public async Task<Guid> CertificantesAsync(Guid sucursalId, params Guid[] profesionales)
    {
        Guid tipo;
        using (var db = Nuevo())
        {
            var t = new TipoProfesional { TenantId = Tenant.TenantId!.Value, Nombre = "MEDICO " + Guid.NewGuid().ToString("N")[..4] };
            db.TiposProfesional.Add(t);
            foreach (var id in profesionales) db.Profesionales.Single(p => p.Id == id).TipoProfesionalId = t.Id;
            db.SaveChanges();
            tipo = t.Id;
        }
        await PoliticaAsync(sucursalId, d => d with { CertificantesTiposJson = System.Text.Json.JsonSerializer.Serialize(new[] { tipo }) });
        return tipo;
    }

    /// <summary>Paciente llegado (Arrived) en la unidad.</summary>
    public async Task<Guid> LlegadoAsync(Guid sucursalId, Guid unidadId, string doc = "1000")
    {
        var p = Paciente(doc);
        return (await LlegadaAsync(sucursalId, unidadId, p.Id)).Episodio.Id;
    }

    public Task<TriajeDto> TriarAsync(Guid episodioId, Guid protocoloId, Guid profesionalId, string? respuestas = null,
        TriajeTipo tipo = TriajeTipo.Inicial, DateTimeOffset? ocurrido = null) =>
        Triaje.RegistrarAsync(new RegistrarTriajeCmd(episodioId, protocoloId, respuestas ?? Respuestas(), profesionalId, ocurrido, tipo), true);

    public List<AlertaClinica> AlertasDb(Guid? episodioId = null)
    {
        using var db = Nuevo();
        return db.AlertasClinicas.AsNoTracking().Where(a => episodioId == null || a.EpisodioId == episodioId).ToList();
    }

    public List<ReevaluacionProgramada> ReevaluacionesDb(Guid episodioId)
    {
        using var db = Nuevo();
        return db.ReevaluacionesProgramadas.AsNoTracking().Where(r => r.EpisodioId == episodioId).OrderBy(r => r.VenceEn).ToList();
    }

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

    /// <summary>Notificador de codigos de prueba (F5): cuenta las llamadas y puede lanzar para probar el best-effort.</summary>
    internal sealed class KitNotifier : ICodigoActivacionNotifier
    {
        public bool Lanzar { get; set; }
        public List<CodigoActivacionNotificacion> Enviadas { get; } = [];
        public Task NotificarActivacionAsync(CodigoActivacionNotificacion n, CancellationToken ct = default)
        {
            Enviadas.Add(n);
            if (Lanzar) throw new InvalidOperationException("Proveedor de WhatsApp caido");
            return Task.CompletedTask;
        }
    }
}
