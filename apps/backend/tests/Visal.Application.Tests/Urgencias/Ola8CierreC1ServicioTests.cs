using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Urgencias;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 cierre de la Ola 8, C1 (D21, IMP-98): CerrarPorIngresoAsync compone el egreso de urgencias en la transaccion de
/// quien llama (Capa 9) con la segunda excepcion de la 8.1. El egreso comun no ofrece Hospitalizacion. InMemory no tiene
/// transacciones: la composicion real (commit / rollback) va en UrgenciasOla8CierrePgTests.
/// </summary>
public sealed class Ola8CierreC1ServicioTests
{
    private sealed record Montaje(Kit K, Sucursal Suc, Guid Unidad, List<Guid> Boxes, Guid Enfermera, Guid Medico, Guid Prot);

    private static async Task<Montaje> MontarAsync()
    {
        var k = new Kit(Kit.TenantA, Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, b) = await k.UnidadAsync(s, boxes: 2);
        await k.PoliticaAsync(s.Id, p => p with { SeguirReevaluandoEnAtencion = true });   // hay reevaluaciones que cerrar
        return new Montaje(k, s, u, b, k.Profesional("ENFERMERA").Id, k.Profesional("MEDICO URGENCIAS").Id, k.Protocolo(s.Id));
    }

    /// <summary>Llegada, triaje, box 0 e inicio de atencion: InProgress, mas su hijo de hospitalizacion en Planned (D21).</summary>
    private static async Task<(Guid Ep, EpisodioDto Hijo)> EnEsperaDeCamaAsync(Montaje m)
    {
        var ep = await m.K.LlegadoAsync(m.Suc.Id, m.Unidad);
        await m.K.TriarAsync(ep, m.Prot, m.Enfermera);
        await m.K.Urgencias.UbicarAsync(new UbicarCmd(ep, m.Boxes[0], null));
        await m.K.Urgencias.IniciarAtencionAsync(ep, m.Medico, true);
        var hijo = await m.K.Episodios.AbrirAsync(new AbrirEpisodioCmd(m.K.Episodio(ep).PacienteId, EpisodioTipo.Hospitalizacion, m.Suc.Id,
            EpisodioEstado.Planned, EpisodioPrioridad.Urgente, null, EpisodioTipoIngreso.Urgencias, ep, null, false, null, null, null));
        return (ep, hijo);
    }

    private static async Task CerrarPorIngresoAsync(Montaje m, Guid ep, Guid hijo)
    {
        using var db = m.K.Nuevo();
        await m.K.Urgencias.CerrarPorIngresoAsync(db, ep, hijo, null);
    }

    [Fact]
    public async Task Ingreso_a_cama_cierra_urgencias_con_el_egreso_comun_y_deja_el_hijo_abierto()
    {
        var m = await MontarAsync();
        var (ep, hijo) = await EnEsperaDeCamaAsync(m);
        Assert.NotEmpty(m.K.ReevaluacionesDb(ep).Where(r => r.Estado == ReevaluacionEstado.Pendiente));

        await CerrarPorIngresoAsync(m, ep, hijo.Id);

        var e = m.K.Episodio(ep);
        Assert.Equal(EpisodioEstado.Finished, e.Estado);
        Assert.Equal(EpisodioTipoEgreso.Hospitalizacion, e.TipoEgreso);
        Assert.Equal(hijo.Numero, e.DestinoEgreso);
        Assert.Equal(EpisodioEstado.Planned, m.K.Episodio(hijo.Id).Estado);
        Assert.Equal(LocationEstado.Limpieza, m.K.Location(m.Boxes[0]).Estado);
        Assert.DoesNotContain(m.K.ReevaluacionesDb(ep), r => r.Estado == ReevaluacionEstado.Pendiente);
        Assert.Equal(1, m.K.Auditorias("urgencias.cerrar", ep));
        Assert.Equal(1, m.K.Auditorias("urgencias.cerrar_ingreso_cama", ep));
        Assert.Equal(1, m.K.Auditorias("episodio.cerrar", ep));
    }

    [Fact]
    public async Task El_egreso_comun_de_urgencias_no_ofrece_Hospitalizacion()
    {
        var m = await MontarAsync();
        var (ep, _) = await EnEsperaDeCamaAsync(m);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.CerrarAsync(
            new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.Hospitalizacion, null, null, null, false, null, null), true, false, false));
        Assert.Equal(UrgenciasEpisodioService.MsgHospitalizacionSoloIngreso, ex.Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);
        // y el comun con su hijo de hospitalizacion abierto sigue rechazando (8.1)
        await Assert.ThrowsAsync<InvalidOperationException>(() => m.K.Urgencias.CerrarAsync(
            new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.AltaMedica, null, null, null, false, null, null), true, false, false));
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);
    }

    [Fact]
    public async Task Ingreso_a_cama_rechaza_con_codigos_activos()
    {
        var m = await MontarAsync();
        using (var db = m.K.Nuevo())
        {
            db.CodigoActivacionTipos.Add(new CodigoActivacionTipo
            {
                TenantId = m.K.Tenant.TenantId!.Value, Codigo = "Sepsis", Nombre = "CODIGO SEPSIS", RequiereEpisodio = true, Activo = true,
            });
            db.SaveChanges();
        }
        var (ep, hijo) = await EnEsperaDeCamaAsync(m);
        await m.K.Codigos.ActivarAsync(new ActivarCodigoCmd(ep, "Sepsis", null, AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado, null), true);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => CerrarPorIngresoAsync(m, ep, hijo.Id));
        Assert.StartsWith("Cierra o cancela primero los codigos activos del episodio", ex.Message);
        Assert.Equal(EpisodioEstado.InProgress, m.K.Episodio(ep).Estado);
    }
}
