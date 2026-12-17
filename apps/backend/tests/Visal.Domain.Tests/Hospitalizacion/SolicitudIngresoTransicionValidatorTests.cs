using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 doc 3 seccion 2: tabla completa de la solicitud de ingreso (los 25 pares).</summary>
public class SolicitudIngresoTransicionValidatorTests
{
    private static readonly HashSet<(SolicitudEstado, SolicitudEstado)> Validas =
    [
        (SolicitudEstado.Pendiente, SolicitudEstado.CamaAsignada),
        (SolicitudEstado.Pendiente, SolicitudEstado.Ingresada),
        (SolicitudEstado.Pendiente, SolicitudEstado.Cancelada),
        (SolicitudEstado.Pendiente, SolicitudEstado.Rechazada),
        (SolicitudEstado.CamaAsignada, SolicitudEstado.Pendiente),
        (SolicitudEstado.CamaAsignada, SolicitudEstado.Ingresada),
        (SolicitudEstado.CamaAsignada, SolicitudEstado.Cancelada),
    ];

    public static TheoryData<SolicitudEstado, SolicitudEstado> Pares()
    {
        var data = new TheoryData<SolicitudEstado, SolicitudEstado>();
        foreach (var desde in Enum.GetValues<SolicitudEstado>())
            foreach (var hacia in Enum.GetValues<SolicitudEstado>())
                data.Add(desde, hacia);
        return data;
    }

    [Theory]
    [MemberData(nameof(Pares))]
    public void Tabla_completa(SolicitudEstado desde, SolicitudEstado hacia)
    {
        var msg = SolicitudIngresoTransicionValidator.Validar(desde, hacia);
        Assert.Equal(Validas.Contains((desde, hacia)), msg is null);
        if (msg is not null) Assert.False(string.IsNullOrWhiteSpace(msg));
    }

    [Theory]
    [InlineData(SolicitudEstado.Pendiente, false)]
    [InlineData(SolicitudEstado.CamaAsignada, false)]
    [InlineData(SolicitudEstado.Ingresada, true)]
    [InlineData(SolicitudEstado.Cancelada, true)]
    [InlineData(SolicitudEstado.Rechazada, true)]
    public void Terminales(SolicitudEstado estado, bool esperado) =>
        Assert.Equal(esperado, SolicitudIngresoTransicionValidator.EsTerminal(estado));

    [Theory]
    [InlineData(SolicitudOrigen.Urgencias, SolicitudPrioridad.Inmediata, true)]
    [InlineData(SolicitudOrigen.Quirofano, SolicitudPrioridad.Inmediata, true)]
    [InlineData(SolicitudOrigen.Uci, SolicitudPrioridad.Inmediata, true)]
    [InlineData(SolicitudOrigen.Programado, SolicitudPrioridad.Inmediata, false)]
    [InlineData(SolicitudOrigen.Referencia, SolicitudPrioridad.Inmediata, false)]
    [InlineData(SolicitudOrigen.ConsultaExterna, SolicitudPrioridad.Inmediata, false)]
    [InlineData(SolicitudOrigen.Programado, SolicitudPrioridad.Prioritaria, true)]
    public void Prioridad_inmediata_solo_desde_urgencias_quirofano_o_uci(SolicitudOrigen origen, SolicitudPrioridad prioridad, bool valida) =>
        Assert.Equal(valida, SolicitudIngresoTransicionValidator.ValidarPrioridad(origen, prioridad) is null);

    [Theory]
    [InlineData(SolicitudEstado.Ingresada, true)]
    [InlineData(SolicitudEstado.CamaAsignada, false)]
    [InlineData(SolicitudEstado.Cancelada, false)]
    public void Solo_una_solicitud_ingresada_se_anula(SolicitudEstado estado, bool valida) =>
        Assert.Equal(valida, SolicitudIngresoTransicionValidator.ValidarAnulacion(estado) is null);
}
