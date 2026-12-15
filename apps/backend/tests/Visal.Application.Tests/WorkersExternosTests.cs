using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Alertas;
using Visal.Application.Tenancy.Email;
using Visal.Domain.Entities;
using Visal.Infrastructure.Alertas;
using Visal.Infrastructure.Email;
using Visal.Infrastructure.Interoperabilidad;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-123: un VISAL local (copia de PROD) no debe enviar alertas, RDA ni leer buzones. Cada worker se prueba con una
/// configuracion que SI dispararia: apagado no toca nada; encendido llama a su servicio como siempre.
/// </summary>
public sealed class WorkersExternosTests
{
    private static readonly Guid Tenant = Guid.Parse("dededede-dede-dede-dede-dededededede");

    [Theory]
    // Sin variable: decide el entorno (PRUEBAS y PROD corren en Production y siguen encendidos).
    [InlineData(null, false, true)]
    [InlineData("", false, true)]
    [InlineData(null, true, false)]
    [InlineData("", true, false)]
    // La variable manda en cualquier entorno.
    [InlineData("false", false, false)]
    [InlineData(" FALSE ", false, false)]
    [InlineData("true", true, true)]
    [InlineData("True", true, true)]
    // Un valor que no se entiende no cambia el valor por defecto.
    [InlineData("1", true, false)]
    [InlineData("no", false, true)]
    public void Regla_por_variable_y_entorno(string? valor, bool esDevelopment, bool esperado)
        => Assert.Equal(esperado, WorkersExternosFeature.Desde(valor, esDevelopment).Habilitados);

    public static TheoryData<string> Workers => new() { nameof(AlertasWorker), nameof(RdaReintentoWorker), nameof(EmailIngestWorker) };

    [Theory]
    [MemberData(nameof(Workers))]
    public async Task Apagado_termina_al_arrancar_sin_llamar_al_servicio(string worker)
    {
        await using var e = await Escenario.CrearAsync(worker, habilitados: false);
        await e.Worker.StartAsync(CancellationToken.None);
        await e.Worker.ExecuteTask!.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(e.Worker.ExecuteTask.IsCompletedSuccessfully);
        Assert.Empty(e.Llamadas);
        Assert.Contains(e.Log, l => l.Contains(worker) && l.Contains("APAGADO"));
    }

    [Theory]
    [MemberData(nameof(Workers))]
    public async Task Encendido_llama_al_servicio_del_tenant(string worker)
    {
        await using var e = await Escenario.CrearAsync(worker, habilitados: true);
        await e.Worker.StartAsync(CancellationToken.None);
        var tenant = await e.PrimeraLlamada.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.False(e.Worker.ExecuteTask!.IsCompleted); // sigue en su ciclo
        await e.Worker.StopAsync(CancellationToken.None);

        Assert.Equal(Tenant, tenant);
        Assert.Contains(e.Log, l => l.Contains(worker) && l.Contains("ENCENDIDO"));
    }

    private sealed class Escenario : IAsyncDisposable
    {
        public BackgroundService Worker { get; private set; } = null!;
        public List<Guid?> Llamadas { get; } = new();
        public TaskCompletionSource<Guid?> PrimeraLlamada { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string> Log { get; } = new();
        private ServiceProvider _sp = null!;

        private void Registrar()
        {
            lock (Llamadas) { Llamadas.Add(TenantAmbient.TenantId); }
            PrimeraLlamada.TrySetResult(TenantAmbient.TenantId);
        }

        public static async Task<Escenario> CrearAsync(string worker, bool habilitados)
        {
            var e = new Escenario();
            var bd = Guid.NewGuid().ToString();
            var sc = new ServiceCollection();
            sc.AddScoped(_ => new VisalDbContext(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(bd).Options, new SinTenant()));
            sc.AddScoped<IAlertaService>(_ => Doble<IAlertaService>.Crear(e.Registrar, new AlertaEvaluacionResult(0, 0, 0, Array.Empty<string>())));
            sc.AddScoped<IRdaReintentoService>(_ => Doble<IRdaReintentoService>.Crear(e.Registrar, 0));
            sc.AddScoped<IEmailIngestProcessor>(_ => Doble<IEmailIngestProcessor>.Crear(e.Registrar, null));
            e._sp = sc.BuildServiceProvider();

            using (var s = e._sp.CreateScope())
            {
                var db = s.ServiceProvider.GetRequiredService<VisalDbContext>();
                db.AlertaReglas.Add(new AlertaRegla { TenantId = Tenant, Nombre = "R", Activa = true });
                db.InteroperabilidadConfigs.Add(new InteroperabilidadConfig { TenantId = Tenant, ReintentoActivo = true });
                db.TenantEmailIngestConfigs.Add(new TenantEmailIngestConfig
                {
                    TenantId = Tenant, Nombre = "B", EmailAddress = "b@x.co", IsEnabled = true, ModoPrueba = false,
                    AppPasswordEncrypted = "x", ClassifierAgentId = Guid.NewGuid(), TargetBoardId = Guid.NewGuid(),
                });
                await db.SaveChangesAsync();
            }

            var scopes = e._sp.GetRequiredService<IServiceScopeFactory>();
            var feature = new WorkersExternosFeature(habilitados, "prueba");
            e.Worker = worker switch
            {
                nameof(AlertasWorker) => new AlertasWorker(scopes, new LogEspia<AlertasWorker>(e.Log), feature) { EsperaInicial = TimeSpan.Zero },
                nameof(RdaReintentoWorker) => new RdaReintentoWorker(scopes, new LogEspia<RdaReintentoWorker>(e.Log), feature) { EsperaInicial = TimeSpan.Zero },
                _ => new EmailIngestWorker(scopes, new LogEspia<EmailIngestWorker>(e.Log), feature) { EsperaInicial = TimeSpan.Zero },
            };
            return e;
        }

        public async ValueTask DisposeAsync()
        {
            Worker.Dispose();
            await _sp.DisposeAsync();
        }
    }

    private sealed class SinTenant : ITenantContext
    {
        public Guid? TenantId => null;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }

    private sealed class LogEspia<T>(List<string> lineas) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (lineas) { lineas.Add(formatter(state, exception)); }
        }
    }
}

/// <summary>Doble de una interfaz de servicio: cada llamada avisa y devuelve una tarea con el resultado dado.</summary>
public class Doble<T> : System.Reflection.DispatchProxy where T : class
{
    private Action _alLlamar = null!;
    private object? _resultado;

    public static T Crear(Action alLlamar, object? resultado)
    {
        var p = Create<T, Doble<T>>();
        var d = (Doble<T>)(object)p;
        d._alLlamar = alLlamar;
        d._resultado = resultado;
        return p;
    }

    protected override object? Invoke(System.Reflection.MethodInfo? metodo, object?[]? args)
    {
        _alLlamar();
        var tipo = metodo!.ReturnType.GetGenericArguments()[0];
        return typeof(Task).GetMethod(nameof(Task.FromResult))!.MakeGenericMethod(tipo).Invoke(null, new[] { _resultado });
    }
}
