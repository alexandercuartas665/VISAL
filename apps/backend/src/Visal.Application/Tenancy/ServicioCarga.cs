namespace Visal.Application.Tenancy;

/// <summary>IMP-118: modo de la carga de servicios por Excel. El usuario SIEMPRE lo escoge; no hay valor por defecto.</summary>
public enum ServicioCargaModo
{
    /// <summary>Crea servicios nuevos. No toca los existentes.</summary>
    Agregar = 1,
    /// <summary>Cambia servicios existentes. No crea ninguno.</summary>
    Actualizar = 2,
}

public enum ServicioCargaEstado { Nuevo, Cambia, SinCambios, Omitida }

/// <param name="Llamativo">Cambio de tarifa de mas del 50%: casi siempre un cero o un punto mal puesto.</param>
public sealed record ServicioCargaCambio(string Campo, string? Antes, string? Despues, bool Llamativo = false);

/// <param name="Fila">Numero de fila en la hoja de Excel.</param>
/// <param name="Motivo">Por que se omite (solo en Omitida).</param>
public sealed record ServicioCargaFila(int Fila, ServicioCargaEstado Estado, Guid? ServicioId, string? Codigo, string? Descripcion,
    IReadOnlyList<ServicioCargaCambio> Cambios, string? Motivo = null);

/// <summary>Lo que haria (vista previa) o lo que hizo (aplicada) una carga.</summary>
public sealed record ServicioCargaResultado(ServicioCargaModo Modo, IReadOnlyList<ServicioCargaFila> Filas, IReadOnlyList<string> Avisos)
{
    public int Nuevos => Filas.Count(f => f.Estado == ServicioCargaEstado.Nuevo);
    public int Cambian => Filas.Count(f => f.Estado == ServicioCargaEstado.Cambia);
    public int SinCambios => Filas.Count(f => f.Estado == ServicioCargaEstado.SinCambios);
    public int Omitidas => Filas.Count(f => f.Estado == ServicioCargaEstado.Omitida);
    /// <summary>Servicios que se van a escribir.</summary>
    public int Efectivos => Modo == ServicioCargaModo.Agregar ? Nuevos : Cambian;
}
