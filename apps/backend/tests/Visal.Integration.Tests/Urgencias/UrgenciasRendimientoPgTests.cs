using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;
using Visal.Integration.Tests.Episodios;
using Xunit.Abstractions;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8A (Q3/L5 de nivel4): rendimiento sobre Postgres 16 real (Testcontainers) con 1.000 episodios de urgencias
/// en 90 dias (950 egresados, 50 abiertos) con ingreso, triaje, medico tratante y ubicacion. Mide el tablero (p50 menor a
/// 300 ms, 21 corridas tras calentar) y deja EXPLAIN (ANALYZE, BUFFERS) de cada SELECT de ListarAsync (90 dias) y de
/// GetResumenAsync (93 dias, sin cache) en el output del test y en %TEMP%/visal-perf-8a.txt. Los datos se siembran directo
/// en la base (misma forma que dejan los servicios) para no tardar minutos. Solo corre con el filtro Category=Perf o en la
/// suite completa; no toca la base de desarrollo. Corre en su propia coleccion sin paralelismo: en paralelo con las demas
/// clases (varios contenedores a la vez) el p50 medido fue 330 ms; solo, 83 ms.
/// </summary>
[Trait("Category", "Perf")]
[Collection(UrgenciasRendimientoColeccion.Nombre)]
public sealed class UrgenciasRendimientoPgTests(EpisodiosPgFixture fx, ITestOutputHelper output) : IClassFixture<EpisodiosPgFixture>
{
    private const int Episodios = 1000;
    private const int Abiertos = 50;

    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    /// <summary>Guarda el texto y los parametros de cada lector que EF ejecuta mientras <see cref="Capturando"/> es true.</summary>
    private sealed class Captura : DbCommandInterceptor
    {
        public bool Capturando { get; set; }
        public List<(string Sql, List<NpgsqlParameter> Parametros)> Comandos { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Capturando)
                lock (Comandos) Comandos.Add((command.CommandText, command.Parameters.Cast<NpgsqlParameter>().Select(p => p.Clone()).ToList()));
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class FactoryConCaptura(string conexion, Guid tenantId, Captura captura) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create()
        {
            var tenant = new Tenant(tenantId);
            var options = new DbContextOptionsBuilder<VisalDbContext>()
                .UseNpgsql(conexion)
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(new AuditableTenantInterceptor(tenant, TimeProvider.System), captura)
                .Options;
            return new VisalDbContext(options, tenant);
        }
    }

    private sealed class AuditorNulo : IClinicalReadAuditor
    {
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    [Fact]
    public async Task Tablero_lista_e_indicadores_con_1000_episodios()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, unidad, boxes, _) = await fx.SembrarAsync(s, 0);
        string conexion;
        await using (var c = fx.NewContext(s.TenantId)) conexion = c.Database.GetConnectionString()!;
        var ahora = DateTimeOffset.UtcNow;
        await SembrarAsync(s.TenantId, suc, unidad, boxes, ahora);

        var captura = new Captura();
        var factory = new FactoryConCaptura(conexion, s.TenantId, captura);
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(factory.Create());
        var alertas = new AlertaClinicaService(factory, tenant, audit, TimeProvider.System);
        var aprobacion = new AprobacionClinicaService(factory, tenant, new UsuarioTenantActual(factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
        var politicas = new UrgenciasPolicyService(factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(factory, tenant, audit, TimeProvider.System, s.Episodios, s.Ubicaciones, s.Consecutivos, alertas, politicas);
        var tablero = new UrgenciasTableroService(factory, TimeProvider.System, politicas);
        var kpis = new UrgenciasKpiService(factory, tenant, TimeProvider.System, new MemoryCache(new MemoryCacheOptions()), politicas, urg, new AuditorNulo());

        var informe = new StringBuilder();
        informe.AppendLine(Inv($"Rendimiento 8A - {Episodios} episodios ({Abiertos} abiertos), Postgres 16 Testcontainers, {ahora:yyyy-MM-dd HH:mm} UTC"));

        // Tablero: calentar y medir 21 corridas.
        var t0 = await tablero.GetTableroAsync(unidad);
        Assert.NotEmpty(t0.PendientesTriaje);
        var tiempos = new List<double>();
        for (var i = 0; i < 21; i++)
        {
            var sw = Stopwatch.StartNew();
            await tablero.GetTableroAsync(unidad);
            tiempos.Add(sw.Elapsed.TotalMilliseconds);
        }
        tiempos.Sort();
        var p50 = tiempos[tiempos.Count / 2];
        // R-fix-perf (H-RF-1): consultas de un refresco del tablero (se cuentan aparte de las 21 corridas medidas).
        captura.Capturando = true;
        await tablero.GetTableroAsync(unidad);
        captura.Capturando = false;
        var consultasTablero = captura.Comandos.Count;
        captura.Comandos.Clear();
        informe.AppendLine(Inv($"GetTableroAsync: p50 {p50:F1} ms, min {tiempos[0]:F1} ms, max {tiempos[^1]:F1} ms (21 corridas), {consultasTablero} consultas por refresco"));

        // Lista 90 dias (primera pagina) y resumen 93 dias sin cache: tiempo + EXPLAIN de cada SELECT.
        var swLista = Stopwatch.StartNew();
        captura.Capturando = true;
        var pagina = await urg.ListarAsync(new UrgenciasFiltro(null, unidad, null, null, null, ahora.AddDays(-90), ahora, null, SoloAbiertos: false));
        captura.Capturando = false;
        swLista.Stop();
        Assert.Equal(Episodios, pagina.Total);
        var lista = captura.Comandos.ToList();
        captura.Comandos.Clear();

        var hoy = DateOnly.FromDateTime(ahora.ToOffset(TimeSpan.FromHours(-5)).DateTime);
        var swKpi = Stopwatch.StartNew();
        captura.Capturando = true;
        var resumen = await kpis.GetResumenAsync(unidad, hoy.AddDays(-92), hoy, true, refrescar: true);
        captura.Capturando = false;
        swKpi.Stop();
        Assert.NotNull(resumen);
        var kpi = captura.Comandos.ToList();

        informe.AppendLine(Inv($"ListarAsync (90 dias, pagina 1 de 50): {swLista.Elapsed.TotalMilliseconds:F1} ms, {lista.Count} consultas"));
        informe.AppendLine(Inv($"GetResumenAsync (93 dias, sin cache): {swKpi.Elapsed.TotalMilliseconds:F1} ms, {kpi.Count} consultas"));
        await ExplicarAsync(conexion, "ListarAsync", lista, informe);
        await ExplicarAsync(conexion, "GetResumenAsync", kpi, informe);

        var texto = informe.ToString();
        output.WriteLine(texto);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "visal-perf-8a.txt"), texto);
        Assert.True(p50 < 300, Inv($"p50 del tablero {p50:F1} ms (umbral 300 ms)."));
    }

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    private static async Task ExplicarAsync(string conexion, string titulo, List<(string Sql, List<NpgsqlParameter> Parametros)> comandos, StringBuilder informe)
    {
        await using var cn = new NpgsqlConnection(conexion);
        await cn.OpenAsync();
        for (var i = 0; i < comandos.Count; i++)
        {
            var (sql, ps) = comandos[i];
            await using var cmd = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS) " + sql, cn);
            foreach (var p in ps) cmd.Parameters.Add(p.Clone());
            informe.AppendLine();
            informe.AppendLine($"--- {titulo} consulta {i + 1}/{comandos.Count}");
            informe.AppendLine(sql);
            informe.AppendLine("-- plan:");
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) informe.AppendLine(r.GetString(0));
        }
    }

    private async Task SembrarAsync(Guid tenantId, Guid suc, Guid unidad, IReadOnlyList<Guid> boxes, DateTimeOffset ahora)
    {
        var rnd = new Random(8);
        await using var c = fx.NewContext(tenantId);
        var enf = new Profesional { TenantId = tenantId, NumeroDocumento = "PERF-ENF", NombreCompleto = "ENFERMERA PERF" };
        var med = new Profesional { TenantId = tenantId, NumeroDocumento = "PERF-MED", NombreCompleto = "MEDICO PERF" };
        var form = new FormDefinition { TenantId = tenantId, Codigo = "TRIAJE-PERF", Nombre = "Triaje", Tipo = "TRIAJE" };
        var prot = new ProtocoloTriajeVersion
        {
            TenantId = tenantId, SucursalId = suc, Codigo = "SET", Version = 1, Nombre = "SET", Poblacion = PoblacionTriaje.General,
            FormDefinitionId = form.Id, DefinicionJson = "{}", Estado = ProtocoloEstado.Activo, AprobadoEn = ahora.AddDays(-120),
        };
        c.AddRange(enf, med, form, prot);

        for (var i = 0; i < Episodios; i++)
        {
            var abierto = i >= Episodios - Abiertos;
            var llegada = abierto
                ? ahora.AddMinutes(-rnd.Next(10, 360))
                : ahora.AddDays(-rnd.Next(1, 90)).AddMinutes(-rnd.Next(0, 1440));
            var pac = new Paciente { TenantId = tenantId, NumeroDocumento = "P" + i.ToString("00000"), TipoDocumento = "CC", NombreCompleto = "PACIENTE PERF " + i };
            var nivel = 1 + rnd.Next(5);
            var ep = new Episodio
            {
                TenantId = tenantId, PacienteId = pac.Id, Tipo = EpisodioTipo.Urgencias, SucursalId = suc, UnidadActualId = unidad,
                Estado = abierto ? (i % 3 == 0 ? EpisodioEstado.Arrived : i % 3 == 1 ? EpisodioEstado.Triaged : EpisodioEstado.InProgress) : EpisodioEstado.Finished,
                Prioridad = EpisodioPrioridad.Urgente, TipoIngreso = EpisodioTipoIngreso.Urgencias, FechaInicio = llegada,
                FechaFin = abierto ? null : llegada.AddMinutes(rnd.Next(60, 720)), TipoEgreso = abierto ? null : EpisodioTipoEgreso.AltaMedica,
                Numero = "URG-SCL-2026-" + (i + 1).ToString("00000"), MotivoConsulta = "Motivo perf",
            };
            c.Add(pac);
            c.Add(ep);
            c.Add(new UrgenciasIngreso { TenantId = tenantId, EpisodioId = ep.Id, MecanismoLlegada = MecanismoLlegada.Espontaneo, LlegadaEn = llegada });
            if (!abierto || ep.Estado != EpisodioEstado.Arrived)
            {
                c.Add(new Triaje
                {
                    TenantId = tenantId, EpisodioId = ep.Id, ProtocoloVersionId = prot.Id, Secuencia = 1, Tipo = TriajeTipo.Inicial,
                    NivelCalculado = nivel, NivelFinal = nivel, ProfesionalId = enf.Id, OcurridoEn = llegada.AddMinutes(rnd.Next(2, 30)),
                    TiempoObjetivoMin = nivel * 30,
                });
            }
            if (!abierto || ep.Estado == EpisodioEstado.InProgress)
            {
                var desde = llegada.AddMinutes(rnd.Next(20, 120));
                c.Add(new EpisodioParticipante { TenantId = tenantId, EpisodioId = ep.Id, ProfesionalId = med.Id, Rol = ParticipanteRol.MedicoTratante, Desde = desde });
                // Los abiertos quedan en sala de espera: un box tiene una sola ubicacion vigente.
                if (!abierto)
                    c.Add(new EpisodioUbicacion
                    {
                        TenantId = tenantId, EpisodioId = ep.Id, LocationId = boxes[rnd.Next(boxes.Count)], Desde = desde, Hasta = ep.FechaFin,
                        Motivo = UbicacionMotivo.Ingreso,
                    });
            }
        }
        await c.SaveChangesAsync();
        // Estadisticas como las deja el autovacuum en una base viva; sin esto el planner estima 1 fila tras la carga masiva y
        // elige nested loop (medido: 109 ms en la consulta de episodios del resumen).
        await c.Database.ExecuteSqlRawAsync("ANALYZE");
    }
}

/// <summary>xUnit corre esta coleccion sola, despues de las paralelas, para que la medicion no compita por CPU.</summary>
[CollectionDefinition(Nombre, DisableParallelization = true)]
public sealed class UrgenciasRendimientoColeccion
{
    public const string Nombre = "Urgencias rendimiento";
}
