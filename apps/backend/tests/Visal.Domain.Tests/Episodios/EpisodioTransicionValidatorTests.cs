using Visal.Domain.Entities;
using Visal.Domain.Episodios;

namespace Visal.Domain.Tests.Episodios;

public class EpisodioTransicionValidatorTests
{
    [Theory]
    // Urgencias (doc 3 seccion 2 + D46 Capa 8)
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Planned, EpisodioEstado.Arrived)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Planned, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioEstado.Triaged)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioEstado.Finished)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Triaged, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Triaged, EpisodioEstado.Finished)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, EpisodioEstado.Finished)]
    // Hospitalizacion
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Planned, EpisodioEstado.Arrived)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Planned, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioEstado.Finished)]   // Capa 9, decision 4
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioEstado.Cancelled)]  // ingreso anulado antes de recibir
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.InProgress, EpisodioEstado.OnLeave)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.OnLeave, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.InProgress, EpisodioEstado.Finished)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.OnLeave, EpisodioEstado.Finished)]
    // Uci / Quirofano / Observacion / ConsultaExterna
    [InlineData(EpisodioTipo.Uci, EpisodioEstado.Planned, EpisodioEstado.Arrived)]
    [InlineData(EpisodioTipo.Uci, EpisodioEstado.Arrived, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Quirofano, EpisodioEstado.Arrived, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.Quirofano, EpisodioEstado.InProgress, EpisodioEstado.Finished)]
    [InlineData(EpisodioTipo.Observacion, EpisodioEstado.Planned, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.ConsultaExterna, EpisodioEstado.Planned, EpisodioEstado.Arrived)]
    [InlineData(EpisodioTipo.ConsultaExterna, EpisodioEstado.Arrived, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.ConsultaExterna, EpisodioEstado.InProgress, EpisodioEstado.Finished)]
    // Domiciliario
    [InlineData(EpisodioTipo.Domiciliario, EpisodioEstado.Planned, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Domiciliario, EpisodioEstado.InProgress, EpisodioEstado.Finished)]
    [InlineData(EpisodioTipo.Domiciliario, EpisodioEstado.Planned, EpisodioEstado.Cancelled)]
    // Anular desde cualquier no terminal
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Triaged, EpisodioEstado.EnteredInError)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.OnLeave, EpisodioEstado.EnteredInError)]
    [InlineData(EpisodioTipo.Domiciliario, EpisodioEstado.Planned, EpisodioEstado.EnteredInError)]
    // Reapertura (permiso y motivo en el servicio)
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Finished, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Finished, EpisodioEstado.InProgress)]
    public void Transiciones_validas(EpisodioTipo tipo, EpisodioEstado desde, EpisodioEstado hacia)
    {
        Assert.Null(EpisodioTransicionValidator.Validar(tipo, desde, hacia));
    }

    [Theory]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Planned, EpisodioEstado.Triaged)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Planned, EpisodioEstado.Finished)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, EpisodioEstado.OnLeave)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Triaged, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, EpisodioEstado.Triaged)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioEstado.Triaged)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.InProgress, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Planned, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Uci, EpisodioEstado.InProgress, EpisodioEstado.OnLeave)]
    [InlineData(EpisodioTipo.Uci, EpisodioEstado.Arrived, EpisodioEstado.Finished)]
    [InlineData(EpisodioTipo.Domiciliario, EpisodioEstado.Planned, EpisodioEstado.Arrived)]
    [InlineData(EpisodioTipo.Domiciliario, EpisodioEstado.InProgress, EpisodioEstado.Cancelled)]
    [InlineData(EpisodioTipo.ConsultaExterna, EpisodioEstado.Arrived, EpisodioEstado.Triaged)]
    // Terminales no admiten cambios (salvo reapertura Finished -> InProgress)
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Cancelled, EpisodioEstado.Arrived)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Cancelled, EpisodioEstado.EnteredInError)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.EnteredInError, EpisodioEstado.InProgress)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Finished, EpisodioEstado.OnLeave)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Finished, EpisodioEstado.EnteredInError)]
    // Mismo estado
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioEstado.Arrived)]
    public void Transiciones_invalidas(EpisodioTipo tipo, EpisodioEstado desde, EpisodioEstado hacia)
    {
        var msg = EpisodioTransicionValidator.Validar(tipo, desde, hacia);
        Assert.False(string.IsNullOrWhiteSpace(msg));
    }

    [Theory]
    [InlineData(EpisodioEstado.Finished, true)]
    [InlineData(EpisodioEstado.Cancelled, true)]
    [InlineData(EpisodioEstado.EnteredInError, true)]
    [InlineData(EpisodioEstado.Planned, false)]
    [InlineData(EpisodioEstado.InProgress, false)]
    [InlineData(EpisodioEstado.OnLeave, false)]
    public void Terminales(EpisodioEstado estado, bool esperado)
    {
        Assert.Equal(esperado, EpisodioTransicionValidator.EsTerminal(estado));
    }

    [Fact]
    public void Siguientes_permitidos_urgencias_desde_triaged()
    {
        var sig = EpisodioTransicionValidator.SiguientesPermitidos(EpisodioTipo.Urgencias, EpisodioEstado.Triaged);
        Assert.Equal(
            new[] { EpisodioEstado.InProgress, EpisodioEstado.Finished, EpisodioEstado.EnteredInError }.OrderBy(x => x),
            sig.OrderBy(x => x));
    }

    [Fact]
    public void Siguientes_permitidos_desde_cancelado_es_vacio()
    {
        Assert.Empty(EpisodioTransicionValidator.SiguientesPermitidos(EpisodioTipo.Uci, EpisodioEstado.Cancelled));
    }

    [Theory]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, EpisodioTipoEgreso.AltaMedica, null, true)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, null, null, false)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, EpisodioTipoEgreso.Remision, null, false)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, EpisodioTipoEgreso.Remision, "Hospital Universitario", true)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.InProgress, EpisodioTipoEgreso.Traslado, " ", false)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Triaged, EpisodioTipoEgreso.Abandono, null, true)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Triaged, EpisodioTipoEgreso.AltaMedica, null, false)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioTipoEgreso.Fallecimiento, null, true)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioTipoEgreso.Abandono, null, false)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Arrived, EpisodioTipoEgreso.AltaMedica, null, false)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.OnLeave, EpisodioTipoEgreso.Fuga, null, true)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.OnLeave, EpisodioTipoEgreso.AltaMedica, null, false)]
    [InlineData(EpisodioTipo.Domiciliario, EpisodioEstado.InProgress, EpisodioTipoEgreso.CierreContractual, null, true)]
    // Capa 9 (decision 4): antes de recibir al paciente solo fallecimiento, fuga o abandono.
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioTipoEgreso.Fallecimiento, null, true)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioTipoEgreso.Fuga, null, true)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioTipoEgreso.Abandono, null, true)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioTipoEgreso.AltaMedica, null, false)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.Arrived, EpisodioTipoEgreso.Remision, "Hospital", false)]
    // Cierre de la Ola 8 (C1, D21): Hospitalizacion solo para urgencias en atencion.
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.InProgress, EpisodioTipoEgreso.Hospitalizacion, null, true)]
    [InlineData(EpisodioTipo.Urgencias, EpisodioEstado.Triaged, EpisodioTipoEgreso.Hospitalizacion, null, false)]
    [InlineData(EpisodioTipo.Hospitalizacion, EpisodioEstado.InProgress, EpisodioTipoEgreso.Hospitalizacion, null, false)]
    [InlineData(EpisodioTipo.Observacion, EpisodioEstado.InProgress, EpisodioTipoEgreso.Hospitalizacion, null, false)]
    public void Reglas_de_egreso(EpisodioTipo tipo, EpisodioEstado desde, EpisodioTipoEgreso? egreso, string? destino, bool valido)
    {
        var msg = EpisodioTransicionValidator.ValidarEgreso(tipo, desde, egreso, destino);
        Assert.Equal(valido, msg is null);
    }
}
