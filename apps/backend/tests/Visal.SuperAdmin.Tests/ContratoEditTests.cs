using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.SuperAdmin.Components.Pages;
using Xunit;

namespace Visal.SuperAdmin.Tests;

/// <summary>IMP-125: la fila del contrato avisa lo que falta guardar y no pierde lo escrito si se rechaza.</summary>
public sealed class ContratoEditTests
{
    private static ContratoDto Dto(DateOnly? fin, TipoContrato? tipo = TipoContrato.Subsidiado) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "CTO-1", new DateOnly(2026, 1, 1), fin, "ACTIVO", false, false, null, tipo);

    [Fact]
    public void Recien_cargado_no_tiene_cambios() =>
        Assert.False(ContratoEdit.From(Dto(new DateOnly(2026, 12, 15))).SinGuardar);

    [Fact]
    public void Cambiar_la_fecha_lo_marca_y_volver_atras_lo_desmarca()
    {
        var c = ContratoEdit.From(Dto(new DateOnly(2026, 12, 15)));

        c.FechaFinal = new DateOnly(2027, 12, 31);
        Assert.True(c.SinGuardar);

        c.FechaFinal = new DateOnly(2026, 12, 15);
        Assert.False(c.SinGuardar);
    }

    [Fact]
    public void Contrato_nuevo_esta_sin_guardar() => Assert.True(new ContratoEdit().SinGuardar);

    [Fact]
    public void Rechazado_conserva_la_fecha_escrita_y_sigue_sin_guardar()
    {
        var c = ContratoEdit.From(Dto(new DateOnly(2026, 12, 15), tipo: null));
        c.FechaFinal = new DateOnly(2027, 12, 31);

        c.Rechazar("El tipo de contrato es obligatorio.");

        Assert.Equal(new DateOnly(2027, 12, 31), c.FechaFinal);
        Assert.True(c.SinGuardar);
        Assert.True(c.AvisoEsError);
        Assert.Equal("El tipo de contrato es obligatorio.", c.Aviso);
    }

    [Fact]
    public void Aceptado_queda_al_dia_con_lo_guardado()
    {
        var c = ContratoEdit.From(Dto(new DateOnly(2026, 12, 15)));
        c.FechaFinal = new DateOnly(2027, 12, 31);

        c.Aceptar(Dto(new DateOnly(2027, 12, 31)));

        Assert.False(c.SinGuardar);
        Assert.False(c.AvisoEsError);
        Assert.Equal("Contrato guardado.", c.Aviso);
    }
}
