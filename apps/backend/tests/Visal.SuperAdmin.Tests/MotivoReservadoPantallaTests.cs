using System.Net;
using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Visal.Application.Episodios;
using Visal.Application.Plataforma.Acceso;
using Visal.Application.Tenancy;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Visal.SuperAdmin.Components.Shared;
using Visal.SuperAdmin.Components.Urgencias;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// IMP-159: la Lista de urgencias y la linea de tiempo reales pintan "Reservado" a quien no puede ver el motivo de un caso
/// sensible y el texto a quien atiende o tiene el permiso. El doble responde segun los permisos que le pasa la pantalla.
/// </summary>
public sealed class MotivoReservadoPantallaTests
{
    private const string Motivo = "Texto que revela el caso";

    [Theory]
    [InlineData("urgencias", false)]
    [InlineData("urgencias,urgencias.admitir", false)]
    [InlineData("urgencias,urgencias.ver_casos_sensibles", true)]
    [InlineData("urgencias,urgencias.triaje", true)]
    [InlineData("urgencias,urgencias.atender", true)]
    public async Task Lista_y_linea_de_tiempo_segun_los_permisos(string perms, bool ve)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("perms", perms)], "prueba"));

        var lista = await PintarAsync<UrgenciasLista>(user, new()
        {
            [nameof(UrgenciasLista.SucursalId)] = Guid.NewGuid(), [nameof(UrgenciasLista.UnidadId)] = Guid.NewGuid(),
            [nameof(UrgenciasLista.Permisos)] = UrgenciasPermisos.Desde(user),
        });
        Assert.Contains("URG-PRUEBA-1", lista, StringComparison.Ordinal);
        Assert.Equal(ve, lista.Contains(Motivo, StringComparison.Ordinal));
        Assert.Equal(!ve, lista.Contains(">Reservado<", StringComparison.Ordinal));

        var linea = await PintarAsync<EpisodioTimeline>(user, new() { [nameof(EpisodioTimeline.EpisodioId)] = Guid.NewGuid() });
        Assert.Contains("Inicio del episodio", linea, StringComparison.Ordinal);
        Assert.Equal(ve, linea.Contains(Motivo, StringComparison.Ordinal));
        Assert.Equal(!ve, linea.Contains(EpisodioService.MotivoReservado, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("hospitalizacion,hospitalizacion.ingresar", false)]
    [InlineData("hospitalizacion,urgencias.ver_casos_sensibles", false)]
    [InlineData("hospitalizacion,hospitalizacion.ver_casos_sensibles", true)]
    [InlineData("hospitalizacion,hospitalizacion.plan_cuidado", true)]
    public async Task Linea_de_tiempo_de_hospitalizacion_usa_el_permiso_de_ese_modulo(string perms, bool ve)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim("perms", perms)], "prueba"));
        var linea = await PintarAsync<EpisodioTimeline>(user, new() { [nameof(EpisodioTimeline.EpisodioId)] = Guid.NewGuid() }, EpisodioTipo.Hospitalizacion);
        Assert.Equal(ve, linea.Contains(Motivo, StringComparison.Ordinal));
        Assert.Equal(!ve, linea.Contains(EpisodioService.MotivoReservado, StringComparison.Ordinal));
    }

    private static async Task<string> PintarAsync<T>(ClaimsPrincipal user, Dictionary<string, object?> parametros, EpisodioTipo tipo = EpisodioTipo.Urgencias) where T : IComponent
    {
        await using var sp = new ServiceCollection().AddLogging()
            .AddSingleton(Doble<IUrgenciasEpisodioService>.Crear())
            .AddSingleton(Doble<IEpisodioService>.Crear(tipo))
            .AddSingleton(Doble<IUsuarioAdminService>.Crear())
            .BuildServiceProvider();
        await using var r = new HtmlRenderer(sp, sp.GetRequiredService<ILoggerFactory>());
        RenderFragment hijo = b =>
        {
            b.OpenComponent(0, typeof(T));
            b.AddMultipleAttributes(1, parametros!);
            b.CloseComponent();
        };
        return await r.Dispatcher.InvokeAsync(async () =>
        {
            var raiz = await r.RenderComponentAsync<CascadingValue<Task<AuthenticationState>>>(ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(CascadingValue<int>.Value)] = Task.FromResult(new AuthenticationState(user)),
                [nameof(CascadingValue<int>.ChildContent)] = hijo,
            }));
            return WebUtility.HtmlDecode(raiz.ToHtmlString());
        });
    }

    private static EpisodioDto Episodio(string? motivo, EpisodioTipo tipo = EpisodioTipo.Urgencias) => new(Guid.NewGuid(), Guid.NewGuid(), "PACIENTE DE PRUEBA", "CC 1000",
        tipo, EpisodioEstado.Arrived, default, Guid.NewGuid(), null, null, null, null, DateTimeOffset.UtcNow, null, motivo,
        null, null, null, null, null, "URG-PRUEBA-1", false, null, "{}");

    private static UrgenciasEpisodioDto Urgencia(bool ve) => new(Episodio(ve ? Motivo : null), Guid.NewGuid(), "PACIENTE DE PRUEBA", "CC", "1000", 30, "F", null,
        new UrgenciasIngresoDto(MecanismoLlegada.Espontaneo, null, null, null, null, null, null, null, DateTimeOffset.UtcNow, ve ? Motivo : null,
            null, null, null, false, false, null, true, null, false, null, null, MotivoReservado: !ve),
        null, null, null, null, TimeSpan.FromHours(1));

    /// <summary>Solo responde las lecturas que usan estas dos pantallas; cualquier otra llamada falla.</summary>
    public class Doble<TServicio> : DispatchProxy where TServicio : class
    {
        private EpisodioTipo _tipo;

        public static TServicio Crear(EpisodioTipo tipo = EpisodioTipo.Urgencias)
        {
            var d = Create<TServicio, Doble<TServicio>>();
            ((Doble<TServicio>)(object)d)._tipo = tipo;
            return d;
        }

        protected override object? Invoke(MethodInfo? m, object?[]? a) => (m!.Name, typeof(TServicio).Name) switch
        {
            ("ListarAsync", nameof(IUrgenciasEpisodioService)) => Task.FromResult(new PaginaDto<UrgenciasEpisodioDto>(
                [Urgencia(a!.OfType<UrgenciasPermisos>().SingleOrDefault()?.VerMotivoReservado == true)], 1, 50, 1)),
            ("GetAsync", nameof(IEpisodioService)) => Task.FromResult<EpisodioDto?>(Episodio(null, _tipo)),
            ("GetTimelineAsync", _) => Task.FromResult<IReadOnlyList<EpisodioTimelineItemDto>>([new(DateTimeOffset.UtcNow, "estado",
                "Inicio del episodio URG-PRUEBA-1", a!.OfType<bool>().SingleOrDefault() ? Motivo : EpisodioService.MotivoReservado, null)]),
            _ => throw new NotSupportedException(m.Name),
        };
    }
}
