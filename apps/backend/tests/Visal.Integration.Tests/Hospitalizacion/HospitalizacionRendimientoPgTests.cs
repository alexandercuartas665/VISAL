using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;
using Visal.Integration.Tests.Episodios;
using Xunit.Abstractions;

namespace Visal.Integration.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 8 (doc 5: "mapa de camas con 60 camas y 2.000 episodios en Postgres, menos de 300 ms") y O5 del veredicto de
/// la ola 7 (medir los indicadores antes de encender). Siembra directo en la base, en la forma que dejan los servicios, una
/// unidad con 30 habitaciones de dos camas, 2.000 episodios en 180 dias (1.955 egresados con solicitud, ingreso, cama, medico,
/// egreso y limpieza verificada; 45 abiertos, uno por cama ocupada). Mide el mapa (p50 de 21 corridas tras calentar, umbral
/// 300 ms), el resumen de la sede, la Lista (90 dias, pagina 1), los indicadores (93 dias, sin cache) y el CSV de la Lista
/// (93 dias completo), y deja EXPLAIN (ANALYZE, BUFFERS) del mapa y de los indicadores en el output y en
/// %TEMP%/visal-perf-hos.txt. Corre en su propia coleccion sin paralelismo, como la de Urgencias; no toca la base de desarrollo.
/// Residuo O1 del veredicto de la ola 8: en la suite de rutina solo se afirma lo funcional y los tiempos quedan como dato del
/// informe (en una maquina compartida el p50 llego a 1,2 s con las consultas bien). El umbral de 300 ms se exige solo en la
/// corrida de medicion, con VISAL_PERF_ESTRICTO=1 y el filtro Category=Perf (paso 2 del plan de deploy, doc 6).
/// </summary>
[Trait("Category", "Perf")]
[Collection(HospitalizacionRendimientoColeccion.Nombre)]
public sealed class HospitalizacionRendimientoPgTests(EpisodiosPgFixture fx, ITestOutputHelper output) : IClassFixture<EpisodiosPgFixture>
{
    private const int Episodios = 2000;
    private const int Habitaciones = 30;
    private const int Abiertos = 45;
    private const int DiasHistoria = 180;
    private const double UmbralMapaMs = 300;
    private static bool Estricto => Environment.GetEnvironmentVariable("VISAL_PERF_ESTRICTO") == "1";
    private static readonly string[] Servicios = ["Medicina Interna", "Cirugia General", "Ortopedia", "Pediatria"];
    private static readonly HospitalizacionPermisos Todo = new(true, true, false, true, true, true, true, true, true, true) { Kpis = true };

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
    public async Task Mapa_lista_indicadores_y_csv_con_60_camas_y_2000_episodios()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var (suc, _, _, _) = await fx.SembrarAsync(s, 0);
        var sede = await s.Locations.AsegurarSedeAsync(suc);
        var unidad = (await s.Locations.GuardarAsync(new GuardarLocationCmd(null, sede, LocationNivel.Unidad, "Piso perf", "HPERF", null,
            LocationServicio.Hospitalizacion, null, null, null, false, 2))).Id;
        var camas = new List<Guid>();
        for (var h = 0; h < Habitaciones; h++)
        {
            var codigo = (300 + h).ToString(CultureInfo.InvariantCulture);
            var hab = (await s.Locations.GuardarAsync(new GuardarLocationCmd(null, unidad, LocationNivel.Habitacion, codigo, "H" + codigo, null, null, null,
                null, null, false, 1))).Id;
            foreach (var letra in new[] { "A", "B" })
                camas.Add((await s.Locations.GuardarAsync(new GuardarLocationCmd(null, hab, LocationNivel.Cama, codigo + letra, codigo + letra, null, null, null,
                    null, null, false, 1))).Id);
        }
        string conexion;
        await using (var c = fx.NewContext(s.TenantId)) conexion = c.Database.GetConnectionString()!;
        var ahora = DateTimeOffset.UtcNow;
        await SembrarAsync(s.TenantId, suc, unidad, camas, ahora);

        var captura = new Captura();
        var factory = new FactoryConCaptura(conexion, s.TenantId, captura);
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(factory.Create());
        var actual = new UsuarioTenantActual(factory, tenant);
        var aprobacion = new AprobacionClinicaService(factory, tenant, actual, new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit,
            TimeProvider.System);
        var politicas = new HospitalizacionPolicyService(factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, TimeProvider.System, aprobacion, actual);
        var servicio = new HospitalizacionService(factory, tenant, audit, TimeProvider.System, s.Episodios, politicas);
        var tablero = new HospitalizacionTableroService(factory, TimeProvider.System, politicas);
        var kpis = new HospitalizacionKpiService(factory, tenant, TimeProvider.System, new MemoryCache(new MemoryCacheOptions()), politicas, servicio,
            new AuditorNulo());

        var informe = new StringBuilder();
        informe.AppendLine(Inv($"Rendimiento Capa 9 ola 8 - {camas.Count} camas, {Episodios} episodios ({Abiertos} abiertos) en {DiasHistoria} dias, Postgres 16 Testcontainers, {ahora:yyyy-MM-dd HH:mm} UTC"));

        // Mapa: calentar y medir 21 corridas; luego un refresco capturado para contar consultas y explicarlas.
        var m0 = await tablero.GetMapaAsync(unidad, Todo);
        Assert.Equal((Abiertos, camas.Count), (m0.Contadores.Ocupadas, m0.Contadores.CapacidadActiva));
        var tiempos = new List<double>();
        for (var i = 0; i < 21; i++)
        {
            var sw = Stopwatch.StartNew();
            await tablero.GetMapaAsync(unidad, Todo);
            tiempos.Add(sw.Elapsed.TotalMilliseconds);
        }
        tiempos.Sort();
        var p50 = tiempos[tiempos.Count / 2];
        captura.Capturando = true;
        await tablero.GetMapaAsync(unidad, Todo);
        captura.Capturando = false;
        var mapa = captura.Comandos.ToList();
        captura.Comandos.Clear();
        informe.AppendLine(Inv($"GetMapaAsync: p50 {p50:F1} ms, min {tiempos[0]:F1} ms, max {tiempos[^1]:F1} ms (21 corridas), {mapa.Count} consultas por refresco"));

        var swSede = Stopwatch.StartNew();
        var resumenSede = await tablero.GetResumenSedeAsync(suc);
        swSede.Stop();
        Assert.Equal(Abiertos, Assert.Single(resumenSede).Ocupadas);
        informe.AppendLine(Inv($"GetResumenSedeAsync: {swSede.Elapsed.TotalMilliseconds:F1} ms"));

        var swLista = Stopwatch.StartNew();
        var pagina = await servicio.ListarAsync(new HospitalizacionFiltro(suc, unidad, Desde: ahora.AddDays(-90), Hasta: ahora, SoloAbiertos: false), Todo);
        swLista.Stop();
        Assert.True(pagina.Total > 900, Inv($"La lista de 90 dias trajo {pagina.Total}."));
        informe.AppendLine(Inv($"ListarAsync (90 dias, pagina 1 de {Math.Ceiling(pagina.Total / 50m)}): {swLista.Elapsed.TotalMilliseconds:F1} ms, {pagina.Total} episodios"));

        var hoy = DateOnly.FromDateTime(ahora.ToOffset(TimeSpan.FromHours(-5)).DateTime);
        var swKpi = Stopwatch.StartNew();
        captura.Capturando = true;
        var resumen = await kpis.GetResumenAsync(suc, null, hoy.AddDays(-92), hoy, Todo, refrescar: true);
        captura.Capturando = false;
        swKpi.Stop();
        var kpi = captura.Comandos.ToList();
        captura.Comandos.Clear();
        var giro = resumen.Operativos.Single(f => f.Clave == "giroCamaMes");
        Assert.True(giro.DenominadorN > 900, Inv($"El giro conto {giro.DenominadorN} egresos."));
        informe.AppendLine(Inv($"GetResumenAsync (93 dias, sin cache): {swKpi.Elapsed.TotalMilliseconds:F1} ms, {kpi.Count} consultas"));
        foreach (var f in resumen.Operativos.Concat(resumen.Nuevos).Concat(resumen.Clinicos))
            informe.AppendLine(Inv($"  {f.Clave}: {f.Valor} ({f.Denominador})"));

        var swCsv = Stopwatch.StartNew();
        var lineas = 0;
        await foreach (var _ in kpis.ExportarEpisodiosCsvAsync(new HospitalizacionFiltro(suc, unidad, Desde: ahora.AddDays(-93), Hasta: ahora,
            SoloAbiertos: false), Todo))
            lineas++;
        swCsv.Stop();
        informe.AppendLine(Inv($"ExportarEpisodiosCsvAsync (93 dias): {swCsv.Elapsed.TotalMilliseconds:F1} ms, {lineas - 1} filas"));

        await ExplicarAsync(conexion, "GetMapaAsync", mapa, informe);
        await ExplicarAsync(conexion, "GetResumenAsync", kpi, informe);

        informe.Insert(informe.ToString().IndexOf('\n') + 1, Inv($"Umbral del mapa: p50 < {UmbralMapaMs} ms -> {(p50 < UmbralMapaMs ? "CUMPLE" : "NO CUMPLE")} ({(Estricto ? "exigido: VISAL_PERF_ESTRICTO=1" : "solo dato; se exige con VISAL_PERF_ESTRICTO=1")})\n"));
        var texto = informe.ToString();
        output.WriteLine(texto);
        await File.WriteAllTextAsync(Path.Combine(Path.GetTempPath(), "visal-perf-hos.txt"), texto);
        if (Estricto) Assert.True(p50 < UmbralMapaMs, Inv($"p50 del mapa {p50:F1} ms (umbral {UmbralMapaMs} ms)."));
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

    /// <summary>
    /// Cada cama tiene una linea de tiempo de estancias seguidas (de 5 a 6 dias, con unas horas de limpieza entre una y
    /// otra) que termina antes de hoy; las primeras 45 camas tienen ademas un paciente desde hace unas horas.
    /// </summary>
    private async Task SembrarAsync(Guid tenantId, Guid suc, Guid unidad, IReadOnlyList<Guid> camas, DateTimeOffset ahora)
    {
        var rnd = new Random(9);
        await using var c = fx.NewContext(tenantId);
        var med = new Profesional { TenantId = tenantId, NumeroDocumento = "PERF-HOS-MED", NombreCompleto = "MEDICO PERF" };
        c.Add(med);
        var egresados = Episodios - Abiertos;
        var porCama = (int)Math.Ceiling(egresados / (double)camas.Count);
        var franja = TimeSpan.FromDays(DiasHistoria - 1) / porCama;
        for (var i = 0; i < Episodios; i++)
        {
            var abierto = i >= egresados;
            var cama = abierto ? camas[i - egresados] : camas[i % camas.Count];
            var inicio = abierto
                ? ahora.AddHours(-rnd.Next(1, 7))
                : ahora.AddDays(-DiasHistoria) + franja * (i / camas.Count);
            DateTimeOffset? fin = abierto ? null : inicio + franja - TimeSpan.FromHours(rnd.Next(2, 10));
            var servicio = Servicios[rnd.Next(Servicios.Length)];
            var pac = new Paciente
            {
                TenantId = tenantId, NumeroDocumento = "H" + i.ToString("00000", CultureInfo.InvariantCulture), TipoDocumento = "CC",
                NombreCompleto = "PACIENTE PERF " + i,
            };
            var tipoEgreso = rnd.Next(100) < 3 ? EpisodioTipoEgreso.Fallecimiento : EpisodioTipoEgreso.AltaMedica;
            var ep = new Episodio
            {
                TenantId = tenantId, PacienteId = pac.Id, Tipo = EpisodioTipo.Hospitalizacion, SucursalId = suc, UnidadActualId = unidad,
                Estado = abierto ? EpisodioEstado.InProgress : EpisodioEstado.Finished, Prioridad = EpisodioPrioridad.Electivo,
                TipoIngreso = EpisodioTipoIngreso.Planeado, FechaInicio = inicio, FechaFin = fin, TipoEgreso = abierto ? null : tipoEgreso,
                Numero = "HOS-PERF-" + (i + 1).ToString("00000", CultureInfo.InvariantCulture), MotivoConsulta = "Motivo perf",
            };
            var solicitada = inicio.AddMinutes(-rnd.Next(30, 600));
            var sol = new SolicitudIngreso
            {
                TenantId = tenantId, EpisodioId = ep.Id, PacienteId = pac.Id, SucursalId = suc, Origen = SolicitudOrigen.Programado,
                ServicioSolicitado = servicio, SolicitadaPorProfesionalId = med.Id, SolicitadaEn = solicitada, UnidadSolicitadaId = unidad,
                Estado = SolicitudEstado.Ingresada, CamaAsignadaId = cama, CamaAsignadaEn = inicio.AddMinutes(-rnd.Next(5, 30)), IngresadaEn = inicio,
                CerradaEn = inicio,
            };
            c.AddRange(pac, ep, sol);
            c.Add(new HospitalizacionIngreso { TenantId = tenantId, EpisodioId = ep.Id, SolicitudIngresoId = sol.Id, ServicioTratante = servicio, UnidadDestinoId = unidad });
            c.Add(new EpisodioParticipante { TenantId = tenantId, EpisodioId = ep.Id, ProfesionalId = med.Id, Rol = ParticipanteRol.MedicoTratante, Desde = inicio });
            c.Add(new EpisodioUbicacion { TenantId = tenantId, EpisodioId = ep.Id, LocationId = cama, Desde = inicio, Hasta = fin, Motivo = UbicacionMotivo.Ingreso });
            if (fin is { } salida)
            {
                c.Add(new EgresoHospitalario
                {
                    TenantId = tenantId, EpisodioId = ep.Id, TipoEgreso = tipoEgreso, AltaMedicaEn = salida.AddHours(-3), MedicoAltaProfesionalId = med.Id,
                    ChecklistCompleto = true, SalidaFisicaEn = salida, SalidaRegistradaEn = salida,
                });
                var terminada = salida.AddMinutes(rnd.Next(30, 120));
                c.Add(new TareaLimpieza
                {
                    TenantId = tenantId, LocationId = cama, UnidadLocationId = unidad, Tipo = TareaLimpiezaTipo.Terminal, EpisodioOrigenId = ep.Id,
                    SolicitadaEn = salida, Estado = TareaLimpiezaEstado.Verificada, IniciadaEn = salida.AddMinutes(rnd.Next(5, 25)), TerminadaEn = terminada,
                    TerminadaRegistradaEn = terminada, VerificadaEn = terminada.AddMinutes(10),
                });
            }
        }
        await c.SaveChangesAsync();
        var ocupadas = camas.Take(Abiertos).ToList();
        await c.Locations.Where(l => ocupadas.Contains(l.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(l => l.Estado, LocationEstado.Ocupada).SetProperty(l => l.EstadoDesde, ahora.AddHours(-6)));
        // Ola 9: las camas existen desde antes de la historia sembrada (creacion y fila inicial del historial), y dos se
        // bloquean a mitad del rango para que el denominador por hora lea el historial con cambios reales.
        var antes = ahora.AddDays(-DiasHistoria - 1);
        await c.Locations.ExecuteUpdateAsync(u => u.SetProperty(l => l.CreatedAt, antes));
        await c.LocationEstadosHistorial.ExecuteUpdateAsync(u => u.SetProperty(h => h.Desde, antes));
        foreach (var bloqueada in camas.TakeLast(2))
            c.LocationEstadosHistorial.Add(new LocationEstadoHistorial
            {
                TenantId = tenantId, SucursalId = suc, LocationId = bloqueada, EstadoAnterior = LocationEstado.Disponible, EstadoNuevo = LocationEstado.Bloqueada,
                Desde = ahora.AddDays(-45), Motivo = "Bloqueo perf",
            });
        await c.SaveChangesAsync();
        await c.Database.ExecuteSqlRawAsync("ANALYZE");
    }
}

/// <summary>xUnit corre esta coleccion sola, despues de las paralelas, para que la medicion no compita por CPU.</summary>
[CollectionDefinition(Nombre, DisableParallelization = true)]
public sealed class HospitalizacionRendimientoColeccion
{
    public const string Nombre = "Hospitalizacion rendimiento";
}
