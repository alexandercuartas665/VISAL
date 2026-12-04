using Visal.Domain.Enums;
using Visal.Domain.GobiernoClinico;

namespace Visal.Domain.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 1 (doc 3 seccion 2): tabla completa de transiciones de ProtocoloEstado. Borrador -> Activo solo con
/// politica permisiva y produccion apagada; Borrador -> Aprobado solo via aprobacion clinica; Retirado terminal.
/// </summary>
public sealed class ProtocoloEstadoValidatorTests
{
    private static readonly ContextoTransicionProtocolo Nada = new();

    public static TheoryData<ProtocoloEstado, ProtocoloEstado, bool> TablaSinContexto => new()
    {
        { ProtocoloEstado.Borrador, ProtocoloEstado.Borrador, false },
        { ProtocoloEstado.Borrador, ProtocoloEstado.Aprobado, false },   // sin aprobacion clinica
        { ProtocoloEstado.Borrador, ProtocoloEstado.Activo, false },     // politica no permisiva
        { ProtocoloEstado.Borrador, ProtocoloEstado.Retirado, false },
        { ProtocoloEstado.Aprobado, ProtocoloEstado.Borrador, true },    // edicion sin usos
        { ProtocoloEstado.Aprobado, ProtocoloEstado.Aprobado, false },
        { ProtocoloEstado.Aprobado, ProtocoloEstado.Activo, true },
        { ProtocoloEstado.Aprobado, ProtocoloEstado.Retirado, false },
        { ProtocoloEstado.Activo, ProtocoloEstado.Borrador, false },
        { ProtocoloEstado.Activo, ProtocoloEstado.Aprobado, false },
        { ProtocoloEstado.Activo, ProtocoloEstado.Activo, false },
        { ProtocoloEstado.Activo, ProtocoloEstado.Retirado, true },
        { ProtocoloEstado.Retirado, ProtocoloEstado.Borrador, false },
        { ProtocoloEstado.Retirado, ProtocoloEstado.Aprobado, false },
        { ProtocoloEstado.Retirado, ProtocoloEstado.Activo, false },
        { ProtocoloEstado.Retirado, ProtocoloEstado.Retirado, false },
    };

    [Theory]
    [MemberData(nameof(TablaSinContexto))]
    public void Tabla_completa_sin_contexto(ProtocoloEstado desde, ProtocoloEstado hacia, bool valida)
    {
        var error = ProtocoloEstadoValidator.Validar(desde, hacia, Nada);
        Assert.Equal(valida, error is null);
    }

    [Fact]
    public void Aprobar_solo_via_aprobacion_clinica()
    {
        Assert.Null(ProtocoloEstadoValidator.Validar(ProtocoloEstado.Borrador, ProtocoloEstado.Aprobado, new(ViaAprobacionClinica: true)));
        Assert.Contains("aprobador clinico", ProtocoloEstadoValidator.Validar(ProtocoloEstado.Borrador, ProtocoloEstado.Aprobado, Nada));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void Activar_borrador_solo_con_politica_permisiva_y_produccion_apagada(bool permitir, bool produccion, bool valida)
    {
        var error = ProtocoloEstadoValidator.Validar(ProtocoloEstado.Borrador, ProtocoloEstado.Activo,
            new(PermitirNoAprobado: permitir, HabilitadoProduccion: produccion));
        Assert.Equal(valida, error is null);
    }

    [Fact]
    public void Version_con_usos_no_vuelve_a_borrador()
    {
        Assert.Contains("version nueva", ProtocoloEstadoValidator.Validar(ProtocoloEstado.Aprobado, ProtocoloEstado.Borrador, new(TieneUsos: true)));
    }

    [Fact]
    public void Retirado_es_terminal_aun_con_todo_el_contexto()
    {
        var todo = new ContextoTransicionProtocolo(true, true, false, false);
        foreach (var hacia in Enum.GetValues<ProtocoloEstado>())
        {
            Assert.NotNull(ProtocoloEstadoValidator.Validar(ProtocoloEstado.Retirado, hacia, todo));
        }
    }
}
