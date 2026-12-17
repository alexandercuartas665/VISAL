using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.HtmlRendering.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Visal.Application.Hospitalizacion;
using Visal.Application.Tenancy;
using Visal.Application.Urgencias;
using Visal.SuperAdmin.Components.Pages;

namespace Visal.SuperAdmin.Tests;

/// <summary>
/// Capa 9 Ola 1: la pantalla real de Roles (/cfg-roles) con un rol abierto pinta las 24 casillas de Hospitalizacion con el
/// interruptor encendido y ninguna con el interruptor apagado, sin cambiar las de Urgencias. Los servicios son dobles:
/// aqui solo se prueba lo que se ve.
/// </summary>
public sealed class HospitalizacionRolesPantallaTests
{
    [Theory]
    [InlineData(true, 24)]
    [InlineData(false, 0)]
    public async Task Roles_muestra_los_permisos_de_hospitalizacion_solo_con_el_interruptor(bool encendida, int esperados)
    {
        var html = await PintarAsync(encendida);

        var etiquetas = ModuloCatalogo.Todos.Where(m => HospitalizacionFeature.EsClaveDeHospitalizacion(m.Key)).Select(m => m.Label).ToList();
        Assert.Equal(24, etiquetas.Count);
        Assert.Equal(esperados, etiquetas.Count(l => html.Contains("<td>" + l + "</td>", StringComparison.Ordinal)));
        Assert.Contains("<td>" + ModuloCatalogo.Todos.Single(m => m.Key == "urgencias.triaje").Label + "</td>", html, StringComparison.Ordinal);
        Assert.Contains("<td>" + ModuloCatalogo.Todos.Single(m => m.Key == "ubicaciones.bloquear").Label + "</td>", html, StringComparison.Ordinal);
    }

    private static async Task<string> PintarAsync(bool hospitalizacion)
    {
        await using var sp = new ServiceCollection().AddLogging()
            .AddSingleton<IRolService, RolFake>()
            .AddSingleton<IUrgenciasFeature>(new UrgenciasFeature(true))
            .AddSingleton<IHospitalizacionFeature>(new HospitalizacionFeature(hospitalizacion))
            .BuildServiceProvider();
        await using var r = new Pintor(sp, sp.GetRequiredService<ILoggerFactory>());
        return await r.Dispatcher.InvokeAsync(async () =>
        {
            var raiz = r.BeginRenderingComponent(typeof(CfgRoles), ParameterView.Empty);
            await raiz.QuiescenceTask;
            // Igual que el clic en el rol de la lista.
            await (Task)typeof(CfgRoles).GetMethod("Select", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r.Pagina, [RolFake.Id])!;
            typeof(ComponentBase).GetMethod("StateHasChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(r.Pagina, null);
            using var w = new StringWriter();
            raiz.WriteHtmlTo(w);
            return WebUtility.HtmlDecode(w.ToString());
        });
    }

    /// <summary>Pinta la pagina a HTML aunque declare InteractiveServer y guarda la instancia para abrir el rol.</summary>
    private sealed class Pintor(IServiceProvider sp, ILoggerFactory log) : StaticHtmlRenderer(sp, log)
    {
        public IComponent? Pagina { get; private set; }

        protected override IComponent ResolveComponentForRenderMode(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)] Type componentType, int? parentComponentId,
            IComponentActivator componentActivator, IComponentRenderMode renderMode) =>
            Pagina = componentActivator.CreateInstance(componentType);
    }

    private sealed class RolFake : IRolService
    {
        public static readonly Guid Id = Guid.NewGuid();
        public Task<IReadOnlyList<RolDto>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<RolDto>>([new RolDto(Id, "Jefe de piso", null, true)]);
        public Task<RolDetailDto?> GetAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult<RolDetailDto?>(new RolDetailDto(Id, "Jefe de piso", null, true, []));
        public Task<RolDto?> SaveAsync(Guid? id, string nombre, string? descripcion, bool activo, Guid actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(Guid id, Guid actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SavePermisosAsync(Guid rolId, IReadOnlyList<PermisoDto> permisos, Guid actor, bool puedeGestionar, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
