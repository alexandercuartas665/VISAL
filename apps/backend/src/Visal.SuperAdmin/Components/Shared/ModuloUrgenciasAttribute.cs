namespace Visal.SuperAdmin.Components.Shared;

/// <summary>
/// IMP-106: marca una pagina enrutable como parte del modulo de Urgencias. Con el interruptor apagado
/// (<see cref="Visal.Application.Urgencias.IUrgenciasFeature"/>) el Router (Routes.razor) NO instancia la pagina: pinta
/// <see cref="ModuloNoHabilitado"/> dentro del layout, sin inyectar servicios ni consultar la base de datos.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ModuloUrgenciasAttribute : Attribute
{
    /// <summary>Capa 9: la pagina tambien la usa Hospitalizacion (Ubicaciones, Aprobadores); abre si cualquiera esta encendido.</summary>
    public bool CompartidaConHospitalizacion { get; init; }

    /// <summary>Capa 9: la pagina es solo de Hospitalizacion; no depende del interruptor de Urgencias.</summary>
    public bool SoloHospitalizacion { get; init; }

    /// <summary>True si el Router debe pintar el aviso en vez de la pagina.</summary>
    public static bool Apagada(Type? pagina, bool urgencias, bool hospitalizacion)
    {
        if (pagina is null) return false;
        var attr = (ModuloUrgenciasAttribute?)Attribute.GetCustomAttribute(pagina, typeof(ModuloUrgenciasAttribute), inherit: false);
        if (attr is null) return false;
        if (attr.SoloHospitalizacion) return !hospitalizacion;
        return !urgencias && !(attr.CompartidaConHospitalizacion && hospitalizacion);
    }

    /// <summary>True si el tipo de pagina lleva el atributo.</summary>
    public static bool Marca(Type? pagina) => pagina is not null && Attribute.IsDefined(pagina, typeof(ModuloUrgenciasAttribute), inherit: false);
}
