namespace Visal.SuperAdmin.Components.Shared;

/// <summary>
/// IMP-106: marca una pagina enrutable como parte del modulo de Urgencias. Con el interruptor apagado
/// (<see cref="Visal.Application.Urgencias.IUrgenciasFeature"/>) el Router (Routes.razor) NO instancia la pagina: pinta
/// <see cref="ModuloNoHabilitado"/> dentro del layout, sin inyectar servicios ni consultar la base de datos.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ModuloUrgenciasAttribute : Attribute
{
    /// <summary>True si el tipo de pagina lleva el atributo.</summary>
    public static bool Marca(Type? pagina) => pagina is not null && Attribute.IsDefined(pagina, typeof(ModuloUrgenciasAttribute), inherit: false);
}
