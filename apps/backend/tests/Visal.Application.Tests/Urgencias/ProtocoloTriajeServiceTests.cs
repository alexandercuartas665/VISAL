using Microsoft.EntityFrameworkCore;
using Visal.Application.GobiernoClinico;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasConfigTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>Capa 8 Ola 2 (doc 5): versiones de protocolo por sede, aprobacion, activacion, retiro y resolucion.</summary>
public sealed class ProtocoloTriajeServiceTests
{
    private static Kit NuevoKit() => new(Kit.TenantA, Guid.NewGuid().ToString(), Guid.NewGuid());

    [Fact]
    public async Task Crear_version_numera_por_sede_codigo_y_poblacion_y_copia_del_tenant_a_la_sede()
    {
        var k = NuevoKit();
        var form = k.FormTriaje();
        var sede = k.Sucursal();
        var delTenant = k.Version(form, null, ProtocoloEstado.Borrador, "SET", 1, esSeed: true);

        var copia = await k.Protocolos.CrearVersionAsync(new CrearVersionProtocoloCmd(delTenant, sede, "set", PoblacionTriaje.General, "SET sede", form, null, null));
        Assert.Equal(sede, copia.SucursalId);
        Assert.Equal("SET", copia.Codigo);
        Assert.Equal(1, copia.Version);                       // primera de la sede
        Assert.Equal(Kit.Definicion, copia.DefinicionJson);   // copiada de la del tenant
        Assert.Equal(ProtocoloEstado.Borrador, copia.Estado);
        Assert.False(copia.EsSeed);

        var v2 = await k.Protocolos.CrearVersionAsync(new CrearVersionProtocoloCmd(copia.Id, sede, "SET", PoblacionTriaje.General, "SET sede v2", form, null, "ajuste"));
        Assert.Equal(2, v2.Version);
        var otraPoblacion = await k.Protocolos.CrearVersionAsync(new CrearVersionProtocoloCmd(null, sede, "SET", PoblacionTriaje.Pediatria, "SET ped", form, Kit.Definicion, null));
        Assert.Equal(1, otraPoblacion.Version);
        Assert.Equal(1, k.Auditorias("urgencias.protocolo.crear_version", copia.Id));
    }

    [Fact]
    public async Task Crear_version_valida_formulario_TRIAJE_definicion_y_sede()
    {
        var k = NuevoKit();
        var noTriaje = k.FormTriaje("HC-GENERAL", "GENERAL");
        var form = k.FormTriaje();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Protocolos.CrearVersionAsync(new CrearVersionProtocoloCmd(null, null, "SET", PoblacionTriaje.General, "x", noTriaje, Kit.Definicion, null)));
        Assert.Contains("TRIAJE", ex.Message);
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Protocolos.CrearVersionAsync(new CrearVersionProtocoloCmd(null, null, "SET", PoblacionTriaje.General, "x", form, "{ roto", null)));
        Assert.Contains("no es valida", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Protocolos.CrearVersionAsync(new CrearVersionProtocoloCmd(null, Guid.NewGuid(), "SET", PoblacionTriaje.General, "x", form, Kit.Definicion, null)));
    }

    [Fact]
    public async Task Version_con_triajes_o_no_borrador_no_se_edita()
    {
        var k = NuevoKit();
        var form = k.FormTriaje();
        var usada = k.Version(form, null, ProtocoloEstado.Borrador);
        using (var db = k.Nuevo())
        {
            db.Triajes.Add(new Triaje { TenantId = Kit.TenantA, EpisodioId = Guid.NewGuid(), ProtocoloVersionId = usada, Secuencia = 1, ProfesionalId = Guid.NewGuid(), OcurridoEn = Kit.Ahora });
            await db.SaveChangesAsync();
        }
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Protocolos.ActualizarBorradorAsync(new ActualizarProtocoloCmd(usada, "x", form, Kit.Definicion, null)));
        Assert.Contains("triajes", ex.Message);
        Assert.True((await k.Protocolos.GetAsync(usada))!.TieneTriajes);

        var aprobada = k.Version(form, null, ProtocoloEstado.Aprobado, "ESI");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Protocolos.ActualizarBorradorAsync(new ActualizarProtocoloCmd(aprobada, "x", form, Kit.Definicion, null)));

        var libre = k.Version(form, null, ProtocoloEstado.Borrador, "MTS");
        var editada = await k.Protocolos.ActualizarBorradorAsync(new ActualizarProtocoloCmd(libre, "MTS editado", form, Kit.Definicion, "nota"));
        Assert.Equal("MTS editado", editada.Nombre);
    }

    [Fact]
    public async Task Aprobar_sin_ser_aprobador_falla_aunque_edite_protocolos()
    {
        var k = NuevoKit();
        k.TenantUser(); // editor con cfg-urgencias (el permiso no hace aprobador)
        var v = k.Version(k.FormTriaje(), null, ProtocoloEstado.Borrador);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Protocolos.AprobarAsync(v, "/uploads/acta.pdf"));
        Assert.Equal(ProtocoloEstado.Borrador, (await k.Protocolos.GetAsync(v))!.Estado);
    }

    [Fact]
    public async Task Aprobar_con_aprobador_de_la_sede_y_activar_retira_la_activa_anterior_de_la_misma_sede_y_poblacion()
    {
        var k = NuevoKit();
        var tu = k.TenantUser(nombre: "DR APROBADOR");
        var (s1, s2) = (k.Sucursal("S1"), k.Sucursal("S2"));
        k.Aprobador(tu, AmbitosAprobacion.TriajeProtocolo, s1);
        var form = k.FormTriaje();
        var vieja = k.Version(form, s1, ProtocoloEstado.Activo, "SET", 1);
        var otraSede = k.Version(form, s2, ProtocoloEstado.Activo, "SET", 1);
        var otraPoblacion = k.Version(form, s1, ProtocoloEstado.Activo, "SET", 1, PoblacionTriaje.Pediatria);
        var nueva = k.Version(form, s1, ProtocoloEstado.Borrador, "ESI", 1);

        var aprobada = await k.Protocolos.AprobarAsync(nueva, "/uploads/acta.pdf");
        Assert.Equal(ProtocoloEstado.Aprobado, aprobada.Estado);
        Assert.Equal(tu, aprobada.AprobadoPorUsuarioId);
        Assert.Equal("DR APROBADOR", aprobada.AprobadoPorNombre);

        var activa = await k.Protocolos.ActivarAsync(nueva);
        Assert.Equal(ProtocoloEstado.Activo, activa.Estado);
        Assert.Equal(Kit.Ahora, activa.VigenteDesde);
        var v = await k.Protocolos.GetAsync(vieja);
        Assert.Equal(ProtocoloEstado.Retirado, v!.Estado);
        Assert.Equal(Kit.Ahora, v.VigenteHasta);
        Assert.Equal(ProtocoloEstado.Activo, (await k.Protocolos.GetAsync(otraSede))!.Estado);
        Assert.Equal(ProtocoloEstado.Activo, (await k.Protocolos.GetAsync(otraPoblacion))!.Estado);
        Assert.Equal(1, k.Auditorias("urgencias.protocolo.activar", nueva));
        Assert.Equal(1, k.Auditorias("urgencias.protocolo.retirar", vieja));
    }

    [Fact]
    public async Task Activar_borrador_depende_de_la_politica_de_la_sede()
    {
        var k = NuevoKit();
        var sede = k.Sucursal();
        var form = k.FormTriaje();
        var seed = k.Version(form, sede, ProtocoloEstado.Borrador, esSeed: true);

        // Sin politica (defaults): PermitirProtocoloNoAprobado = false -> bloqueado.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Protocolos.ActivarAsync(seed));
        Assert.Contains("no aprobado", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Politica del TENANT permisiva sin produccion: la sede la hereda.
        await k.PoliticaAsync(null, permitirNoAprobado: true);
        Assert.Equal(ProtocoloEstado.Activo, (await k.Protocolos.ActivarAsync(seed)).Estado);

        // La combinacion permitir + produccion no se puede habilitar (Ola 8B-2, U5: HabilitarProduccionAsync).
        var pSede = await k.PoliticaAsync(sede, permitirNoAprobado: true);
        k.Aprobada(pSede.Id);
        var rechazo = await Assert.ThrowsAsync<InvalidOperationException>(() => k.Politicas.HabilitarProduccionAsync(pSede.Id, true, true));
        Assert.Contains("no aprobados", rechazo.Message);
    }

    [Fact]
    public async Task Retirar_solo_desde_activo_y_con_motivo()
    {
        var k = NuevoKit();
        var form = k.FormTriaje();
        var activa = k.Version(form, null, ProtocoloEstado.Activo);
        var aprobada = k.Version(form, null, ProtocoloEstado.Aprobado, "ESI");
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Protocolos.RetirarAsync(activa, " "));
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Protocolos.RetirarAsync(aprobada, "no se usa")); // doc 3 seccion 2
        var r = await k.Protocolos.RetirarAsync(activa, "Cambio de escala");
        Assert.Equal(ProtocoloEstado.Retirado, r.Estado);
        await Assert.ThrowsAsync<InvalidOperationException>(() => k.Protocolos.ActivarAsync(activa)); // terminal
    }

    [Fact]
    public async Task Resolver_activo_cae_de_sede_a_tenant_y_de_poblacion_a_General_sin_mezclar_sedes()
    {
        var k = NuevoKit();
        var form = k.FormTriaje();
        var (s1, s2) = (k.Sucursal("S1"), k.Sucursal("S2"));
        var generalTenant = k.Version(form, null, ProtocoloEstado.Activo, "SET");
        var pedS1 = k.Version(form, s1, ProtocoloEstado.Activo, "SET", 1, PoblacionTriaje.Pediatria);
        var generalS2 = k.Version(form, s2, ProtocoloEstado.Activo, "ESI");
        k.Version(form, s1, ProtocoloEstado.Aprobado, "MTS"); // aprobada pero no activa: no resuelve

        Assert.Equal(pedS1, (await k.Protocolos.ResolverActivoAsync(s1, PoblacionTriaje.Pediatria))!.Id);
        Assert.Equal(generalTenant, (await k.Protocolos.ResolverActivoAsync(s1, PoblacionTriaje.General))!.Id);   // sede sin General -> tenant
        Assert.Equal(generalS2, (await k.Protocolos.ResolverActivoAsync(s2, PoblacionTriaje.Pediatria))!.Id);    // Pediatria -> General de la sede
        Assert.Equal(generalS2, (await k.Protocolos.ResolverActivoAsync(s2, PoblacionTriaje.General))!.Id);
        Assert.Equal(generalTenant, (await k.Protocolos.ResolverActivoAsync(s1, PoblacionTriaje.Obstetricia))!.Id);

        var listaS1 = await k.Protocolos.ListarAsync(s1, soloActivos: false);
        Assert.DoesNotContain(listaS1, p => p.Id == generalS2);
        Assert.Contains(listaS1, p => p.Id == generalTenant);
    }

    [Fact]
    public async Task Resolver_sin_activos_devuelve_null_y_otro_tenant_no_ve_nada()
    {
        var db = Guid.NewGuid().ToString();
        var a = new Kit(Kit.TenantA, db, Guid.NewGuid());
        var b = new Kit(Kit.TenantB, db, Guid.NewGuid());
        var s = a.Sucursal();
        Assert.Null(await a.Protocolos.ResolverActivoAsync(s, PoblacionTriaje.General));
        var v = a.Version(a.FormTriaje(), null, ProtocoloEstado.Activo);
        Assert.NotNull(await a.Protocolos.ResolverActivoAsync(s, PoblacionTriaje.General));
        Assert.Empty(await b.Protocolos.ListarAsync(null, false));
        Assert.Null(await b.Protocolos.GetAsync(v));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Protocolos.RetirarAsync(v, "x"));
    }
}
