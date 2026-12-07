using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 3A sobre Postgres 16 real: la composicion de las sobrecargas D16 de la 8.1 dentro de la transaccion del
/// servicio de urgencias (prealerta NN -> llegada identificada -> box -> mover -> sala), el consecutivo NN-yyyy por
/// tenant, el rollback completo cuando una regla falla a mitad de camino, y que Listar (texto) y el tablero traducen a
/// SQL en Npgsql (B1/B2).
/// </summary>
public sealed class UrgenciasOperacionPgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private sealed record Montaje(EpisodiosPgFixture.Servicios S, UrgenciasEpisodioService Urgencias, UrgenciasTableroService Tablero);

    private async Task<Montaje> MontarAsync()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, TimeProvider.System, s.Episodios, s.Ubicaciones, s.Consecutivos,
            new AlertaClinicaService(s.Factory, tenant, audit, TimeProvider.System), politicas);
        return new Montaje(s, urg, new UrgenciasTableroService(s.Factory, TimeProvider.System, politicas));
    }

    private static PrealertaCmd Prealerta(Guid suc, Guid unidad, Guid? paciente) =>
        new(suc, unidad, paciente, paciente is null, "Herido por arma blanca", 10, MecanismoLlegada.AmbulanciaBasica, "CRUZ ROJA", "xyz987", null, "Hombre joven");

    private static LlegadaCmd Llegada(Guid suc, Guid unidad, Guid? paciente, Guid? prealerta = null, bool esNn = false) =>
        new(prealerta, suc, unidad, paciente, esNn, esNn ? "Sin documentos" : null, "Herida en abdomen", MecanismoLlegada.AmbulanciaBasica,
            null, null, null, null, false, false, null);

    [Fact]
    public async Task Flujo_completo_en_transacciones_reales()
    {
        var m = await MontarAsync();
        var (suc, unidad, boxes, pac) = await fx.SembrarAsync(m.S, 1);

        var pre = await m.Urgencias.PrealertarAsync(Prealerta(suc, unidad, null));
        Assert.Matches(@"^NN-\d{4}-00001$", pre.NumeroDocumento!);
        var lleg = await m.Urgencias.RegistrarLlegadaAsync(Llegada(suc, unidad, pac[0], pre.Episodio.Id));
        Assert.Equal(EpisodioEstado.Arrived, lleg.Episodio.Estado);
        Assert.Equal(pac[0], lleg.PacienteId);
        await m.Urgencias.UbicarAsync(new UbicarCmd(lleg.Episodio.Id, boxes[0], null));
        await m.Urgencias.MoverAsync(new MoverBoxCmd(lleg.Episodio.Id, boxes[1], UbicacionMotivo.Traslado, null));

        var t = await m.Tablero.GetTableroAsync(unidad);
        Assert.Equal(lleg.Episodio.Id, t.Boxes.Single(b => b.LocationId == boxes[1]).Ocupante!.EpisodioId);
        Assert.Equal(LocationEstado.Limpieza, t.Boxes.Single(b => b.LocationId == boxes[0]).Estado);

        await m.Urgencias.LiberarASalaAsync(lleg.Episodio.Id, "Espera de imagenes");
        t = await m.Tablero.GetTableroAsync(unidad);
        Assert.Equal(lleg.Episodio.Id, Assert.Single(t.PendientesTriaje).EpisodioId);

        var lista = await m.Urgencias.ListarAsync(new UrgenciasFiltro(suc, unidad, null, null, null, null, null, "paciente 0"));
        Assert.Equal(lleg.Episodio.Id, Assert.Single(lista.Items).Episodio.Id);

        await using var c = fx.NewContext(m.S.TenantId);
        Assert.False((await c.Pacientes.FirstAsync(p => p.Id == pre.PacienteId)).Activo);
        Assert.Equal(1, await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == lleg.Episodio.Id && u.LocationId == boxes[0] && u.Hasta != null));
        foreach (var accion in new[] { "urgencias.prealerta.crear", "urgencias.prealerta.identificar", "urgencias.llegada", "urgencias.ubicar", "urgencias.mover", "urgencias.liberar" })
            Assert.Equal(1, await c.SuperAdminAuditLogs.CountAsync(a => a.ActionName == accion && a.EntityId == lleg.Episodio.Id));
    }

    [Fact]
    public async Task Regla_que_falla_a_mitad_de_la_llegada_no_deja_nada()
    {
        var m = await MontarAsync();
        var (suc, unidad, _, pac) = await fx.SembrarAsync(m.S, 1);
        var pre = await m.Urgencias.PrealertarAsync(Prealerta(suc, unidad, null));
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            var p = await c.Pacientes.FirstAsync(x => x.Id == pac[0]);
            p.Activo = false;
            await c.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => m.Urgencias.RegistrarLlegadaAsync(Llegada(suc, unidad, pac[0], pre.Episodio.Id)));

        await using var v = fx.NewContext(m.S.TenantId);
        var e = await v.Episodios.FirstAsync(x => x.Id == pre.Episodio.Id);
        Assert.Equal(EpisodioEstado.Planned, e.Estado);
        Assert.True(e.EsNn);
        Assert.Null((await v.UrgenciasIngresos.FirstAsync(i => i.EpisodioId == e.Id)).LlegadaEn);
        Assert.True((await v.Pacientes.FirstAsync(p => p.Id == pre.PacienteId)).Activo);
        Assert.Equal(0, await v.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.llegada" && a.EntityId == pre.Episodio.Id));
    }

    [Fact]
    public async Task Consecutivo_NN_es_por_tenant_y_no_se_repite()
    {
        var a = await MontarAsync();
        var b = await MontarAsync();
        var (sucA, uniA, _, _) = await fx.SembrarAsync(a.S, 0);
        var (sucB, uniB, _, _) = await fx.SembrarAsync(b.S, 0);

        var nnA = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => a.Urgencias.RegistrarLlegadaAsync(Llegada(sucA, uniA, null, esNn: true)))));
        var nnB = await b.Urgencias.RegistrarLlegadaAsync(Llegada(sucB, uniB, null, esNn: true));

        Assert.Equal(4, nnA.Select(x => x.NumeroDocumento).Distinct().Count());
        Assert.Equal(4, nnA.Select(x => x.Episodio.Numero).Distinct().Count());
        Assert.Matches(@"^NN-\d{4}-00001$", nnB.NumeroDocumento!);   // otro tenant arranca en 1
        Assert.Empty((await b.Tablero.GetTableroAsync(uniB)).PendientesTriaje.Where(x => nnA.Any(n => n.Episodio.Id == x.EpisodioId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => b.Tablero.GetTableroAsync(uniA));   // B1
    }

    /// <summary>
    /// Ola 6A (G2, G12, G11): el cierre compone la 8.1 (Finished + box a Limpieza) en UNA transaccion real, deja viva la
    /// notificacion por violencia, el aviso posterior la cierra, y la nueva llegada del paciente se marca como reconsulta.
    /// </summary>
    [Fact]
    public async Task Ola6A_cierre_en_transaccion_real_aviso_posterior_y_reconsulta()
    {
        var m = await MontarAsync();
        var (suc, unidad, boxes, pac) = await fx.SembrarAsync(m.S, 1);
        Guid medico;
        await using (var c0 = fx.NewContext(m.S.TenantId))
        {
            var p = new Profesional { TenantId = m.S.TenantId, NumeroDocumento = "PG6A" + Guid.NewGuid().ToString("N")[..6], NombreCompleto = "MEDICO PG" };
            c0.Profesionales.Add(p);
            await c0.SaveChangesAsync();
            medico = p.Id;
        }
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(Llegada(suc, unidad, pac[0]) with { SospechaViolencia = true, PermisoCasosSensibles = true })).Episodio.Id;
        await m.Urgencias.UbicarAsync(new UbicarCmd(ep, boxes[0], null));
        await m.Urgencias.IniciarAtencionAsync(ep, medico, true);

        var dto = await m.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.AltaMedica, null, null, "Sale estable", false, null, null),
            true, false, false);

        Assert.Equal(EpisodioEstado.Finished, dto.Episodio.Estado);
        Assert.Contains("reporteViolencia", dto.Egreso!.Pendientes);
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            Assert.Equal(LocationEstado.Limpieza, (await c.Locations.FirstAsync(l => l.Id == boxes[0])).Estado);
            Assert.Equal(1, await c.AlertasClinicas.CountAsync(a => a.EpisodioId == ep && a.Tipo == UrgenciasAlertaTipos.NotificacionObligatoria
                && a.Estado != AlertaEstado.Cerrada));
            Assert.Equal(1, await c.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.cerrar" && a.EntityId == ep));
        }

        await m.Urgencias.RegistrarAvisoAutoridadAsync(new RegistrarAvisoAutoridadCmd(ep, AvisoAutoridadMotivo.Violencia, "SIVIGILA", "SIV-PG",
            DateTimeOffset.UtcNow, null), true);
        var segundo = await m.Urgencias.RegistrarLlegadaAsync(Llegada(suc, unidad, pac[0]));

        Assert.Equal(ep, segundo.ReconsultaDe!.EpisodioId);
        await using var v = fx.NewContext(m.S.TenantId);
        Assert.Equal(0, await v.AlertasClinicas.CountAsync(a => a.EpisodioId == ep && a.Estado != AlertaEstado.Cerrada));
        Assert.Equal(1, await v.AlertasClinicas.CountAsync(a => a.EpisodioId == segundo.Episodio.Id && a.Tipo == UrgenciasEgresoAlertaTipos.Reconsulta));
    }
    /// <summary>
    /// R-fix D50 (IMP-100): el cierre por fallecimiento conserva el box (tercera excepcion de la 8.1) en la transaccion real,
    /// el tablero lo muestra con el cuerpo pendiente y la entrega lo pasa a Limpieza; la politica lee la columna jsonb
    /// certificantes_tipos_json.
    /// </summary>
    [Fact]
    public async Task RF_D50_cierre_retiene_el_box_y_la_entrega_lo_libera_en_transaccion_real()
    {
        var m = await MontarAsync();
        var (suc, unidad, boxes, pac) = await fx.SembrarAsync(m.S, 1);
        Guid medico;
        await using (var c0 = fx.NewContext(m.S.TenantId))
        {
            var nombre = await c0.Sucursales.Where(x => x.Id == suc).Select(x => x.Nombre).SingleAsync();
            var tipo = new TipoProfesional { TenantId = m.S.TenantId, Nombre = "MEDICO D50" };
            c0.TiposProfesional.Add(tipo);
            c0.UrgenciasPolicies.Add(new UrgenciasPolicy { TenantId = m.S.TenantId, CertificantesTiposJson = $"[\"{tipo.Id}\"]" });
            var p = new Profesional { TenantId = m.S.TenantId, NumeroDocumento = "PGD50" + Guid.NewGuid().ToString("N")[..6], NombreCompleto = "MEDICO PG",
                TipoProfesionalId = tipo.Id };
            c0.Profesionales.Add(p);
            c0.ProfesionalAgencias.Add(new ProfesionalAgencia { TenantId = m.S.TenantId, ProfesionalId = p.Id, Agencia = nombre });
            await c0.SaveChangesAsync();
            medico = p.Id;
        }
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(Llegada(suc, unidad, pac[0]))).Episodio.Id;
        await m.Urgencias.UbicarAsync(new UbicarCmd(ep, boxes[0], null));
        await m.Urgencias.IniciarAtencionAsync(ep, medico, true);

        await m.Urgencias.CerrarAsync(new CerrarUrgenciasCmd(ep, EpisodioTipoEgreso.Fallecimiento, null, null, null, false, null, null)
            with { CausaMuerteCodigo = "BA41", CausaMuerteNombre = "Infarto agudo de miocardio", MedicoCertificanteProfesionalId = medico }, true, false, false);

        var t = await m.Tablero.GetTableroAsync(unidad);
        Assert.Equal(ep, t.Boxes.Single(b => b.LocationId == boxes[0]).CuerpoPendiente!.EpisodioId);
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            Assert.Equal(LocationEstado.Ocupada, (await c.Locations.FirstAsync(l => l.Id == boxes[0])).Estado);
            Assert.Equal(1, await c.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == ep && u.Hasta == null));
        }

        await m.Urgencias.RegistrarEntregaCuerpoAsync(new RegistrarEntregaCuerpoCmd(ep, DateTimeOffset.UtcNow, "FAMILIAR PG", null,
            EntregaCuerpoCalidad.Familiar, null, null), true);

        await using var v = fx.NewContext(m.S.TenantId);
        Assert.Equal(LocationEstado.Limpieza, (await v.Locations.FirstAsync(l => l.Id == boxes[0])).Estado);
        Assert.Equal(0, await v.EpisodioUbicaciones.CountAsync(u => u.EpisodioId == ep && u.Hasta == null));
        Assert.Equal(1, await v.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.entrega_cuerpo" && a.EntityId == ep));
        Assert.Null((await m.Tablero.GetTableroAsync(unidad)).Boxes.Single(b => b.LocationId == boxes[0]).CuerpoPendiente);
    }
}
