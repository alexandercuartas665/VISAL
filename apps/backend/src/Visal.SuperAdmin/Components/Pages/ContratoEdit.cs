using Visal.Application.Tenancy;
using Visal.Domain.Entities;

namespace Visal.SuperAdmin.Components.Pages;

/// <summary>
/// Fila editable de la tabla de contratos de Entidades Aseguradoras. IMP-125: sabe si tiene cambios sin guardar y lleva
/// el resultado de su ultimo guardado, para mostrarlo en la misma fila.
/// </summary>
internal sealed class ContratoEdit
{
    private Datos? _guardado;

    public Guid? Id { get; set; }
    public string CodigoContrato { get; set; } = "";
    public string? Cucon { get; set; }
    public TipoContrato? TipoContrato { get; set; }
    public DateOnly? FechaInicial { get; set; }
    public DateOnly? FechaFinal { get; set; }
    public string Estado { get; set; } = "ACTIVO";
    public bool Prorroga { get; set; }
    public bool RequierePdfAutorizacion { get; set; }

    public bool Guardando { get; set; }
    public string? Aviso { get; set; }
    public bool AvisoEsError { get; private set; }

    /// <summary>True si la fila difiere de lo que hay en la base. Un contrato nuevo siempre esta sin guardar.</summary>
    public bool SinGuardar => _guardado != Actual();

    // Binding auxiliar para el <select>: string vacio = null; parseo case-insensitive.
    public string TipoContratoStr
    {
        get => TipoContrato?.ToString() ?? "";
        set => TipoContrato = string.IsNullOrWhiteSpace(value)
            ? null
            : Enum.TryParse<TipoContrato>(value, ignoreCase: true, out var t) ? t : null;
    }

    public static ContratoEdit From(ContratoDto d)
    {
        var c = new ContratoEdit();
        c.Cargar(d);
        return c;
    }

    public void Aceptar(ContratoDto guardado)
    {
        Cargar(guardado);
        Aviso = "Contrato guardado.";
        AvisoEsError = false;
    }

    /// <summary>Deja el motivo en la fila y conserva lo que el usuario escribio.</summary>
    public void Rechazar(string motivo)
    {
        Aviso = motivo;
        AvisoEsError = true;
    }

    private void Cargar(ContratoDto d)
    {
        Id = d.Id; CodigoContrato = d.CodigoContrato; Cucon = d.Cucon; TipoContrato = d.TipoContrato;
        FechaInicial = d.FechaInicial; FechaFinal = d.FechaFinal; Estado = d.Estado; Prorroga = d.Prorroga;
        RequierePdfAutorizacion = d.RequierePdfAutorizacion;
        _guardado = Actual();
    }

    private Datos Actual() => new(CodigoContrato, string.IsNullOrWhiteSpace(Cucon) ? null : Cucon, TipoContrato,
        FechaInicial, FechaFinal, Estado, Prorroga, RequierePdfAutorizacion);

    private sealed record Datos(string Codigo, string? Cucon, TipoContrato? Tipo, DateOnly? Inicial, DateOnly? Final,
        string Estado, bool Prorroga, bool RequierePdf);
}
