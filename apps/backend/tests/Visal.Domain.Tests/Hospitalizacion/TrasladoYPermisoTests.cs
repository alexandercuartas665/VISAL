using Visal.Domain.Entities;
using Visal.Domain.Episodios;
using Visal.Domain.Hospitalizacion;
using E = Visal.Domain.Entities.TrasladoPendienteEstado;

namespace Visal.Domain.Tests.Hospitalizacion;

/// <summary>Capa 9 doc 3 seccion 17: traslado por recibir (D27, D37), permiso de salida en salud mental (D32) y bloqueos acumulados.</summary>
public class TrasladoYPermisoTests
{
    [Theory]
    [InlineData(E.EnCola, E.EnTraslado, true)]
    [InlineData(E.EnCola, E.Vencido, true)]
    [InlineData(E.EnCola, E.Recibido, false)]
    [InlineData(E.EnTraslado, E.Recibido, true)]
    [InlineData(E.EnTraslado, E.Vencido, false)]   // se avisa a la unidad, no se pierde el traslado
    [InlineData(E.EnTraslado, E.EnCola, false)]
    [InlineData(E.Recibido, E.Cancelado, false)]
    [InlineData(E.Cancelado, E.EnTraslado, false)]
    [InlineData(E.Vencido, E.EnTraslado, false)]
    public void Transiciones_del_traslado(E desde, E hacia, bool valida) =>
        Assert.Equal(valida, TrasladoPendienteTransicionValidator.Validar(desde, hacia, "Motivo") is null);

    [Fact]
    public void Cancelar_exige_motivo_y_la_cadena_va_un_paso_a_la_vez()
    {
        Assert.NotNull(TrasladoPendienteTransicionValidator.Validar(E.EnTraslado, E.Cancelado, " "));
        Assert.Null(TrasladoPendienteTransicionValidator.Validar(E.EnTraslado, E.Cancelado, "Se suspende"));
        Assert.NotNull(TrasladoPendienteTransicionValidator.Validar(E.EnCola, E.EnTraslado, pasoAnteriorAbierto: true));
    }

    [Fact]
    public void D32_permiso_de_salida_con_marca_de_conducta_suicida()
    {
        Assert.Empty(PermisoSalidaValidator.Validar(new PermisoSalidaContexto()));
        Assert.Single(PermisoSalidaValidator.Validar(new(ConductaSuicida: true, EvaluacionPsiquiatricaPendiente: true, TieneAcompanante: true, TieneAvalPsiquiatria: true)));
        Assert.Equal(2, PermisoSalidaValidator.Validar(new(ConductaSuicida: true)).Count);
        Assert.Empty(PermisoSalidaValidator.Validar(new(ConductaSuicida: true, TieneAcompanante: true, TieneAvalPsiquiatria: true)));
    }

    [Fact]
    public void El_mantenimiento_manda_sobre_las_demas_causas_y_la_ultima_decide_la_limpieza()
    {
        var t = new DateTimeOffset(2026, 12, 16, 15, 0, 0, TimeSpan.Zero);
        LocationBloqueo B(LocationBloqueoTipo tipo, int h) => new() { Tipo = tipo, Motivo = tipo.ToString(), Desde = t.AddHours(h) };
        Assert.Equal((LocationEstado.Mantenimiento, "Mantenimiento"),
            LocationBloqueoRegla.AlLevantar([B(LocationBloqueoTipo.Mantenimiento, 0), B(LocationBloqueoTipo.Cohorte, 1)], true));
        Assert.Equal((LocationEstado.Bloqueada, "Cohorte"),
            LocationBloqueoRegla.AlLevantar([B(LocationBloqueoTipo.AislamientoVecino, 0), B(LocationBloqueoTipo.Cohorte, 1)], false));
        Assert.Equal((LocationEstado.Limpieza, null), LocationBloqueoRegla.AlLevantar([], true));
        Assert.Equal((LocationEstado.Disponible, null), LocationBloqueoRegla.AlLevantar([], false));
    }
}
