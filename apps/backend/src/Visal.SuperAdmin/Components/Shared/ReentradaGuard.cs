namespace Visal.SuperAdmin.Components.Shared;

/// <summary>
/// IMP-107 (O-S1-2): candado de reentrada para un manejador de clic asincrono de Blazor Server.
/// Se toma de forma SINCRONA antes del primer await; un segundo clic que llega mientras el primero
/// espera (ida y vuelta JS, servicio) sale sin hacer nada. El dispatcher del circuito ejecuta los
/// eventos de a uno, por eso basta un bool. Se libera en el finally del manejador.
/// </summary>
internal sealed class ReentradaGuard
{
    public bool EnCurso { get; private set; }

    /// <summary>true si tomo el candado; false si ya habia una ejecucion en curso.</summary>
    public bool Entrar()
    {
        if (EnCurso) { return false; }
        EnCurso = true;
        return true;
    }

    public void Salir() => EnCurso = false;
}
