using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.GobiernoClinico;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;
using Visal.Integration.Tests.Episodios;

namespace Visal.Integration.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8A sobre Postgres 16 real: IMP-94 (dos cierres de alertas compuestos en una transaccion sin guardar en medio
/// conservan el primer motivo) y la O2 de la 5A (dos activaciones concurrentes del mismo codigo de unidad: el
/// SELECT ... FOR UPDATE sobre la unidad las serializa y solo una gana); certificantes por sede (O1 6B) en SQL real.
/// </summary>
public sealed class UrgenciasOla8APgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private sealed class Tenant(Guid tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => EpisodiosPgFixture.Actor;
        public Guid? SucursalId => null;
    }

    private sealed record Montaje(EpisodiosPgFixture.Servicios S, UrgenciasEpisodioService Urgencias, AlertaClinicaService Alertas,
        CodigoActivacionService Codigos);

    private async Task<Montaje> MontarAsync()
    {
        var s = fx.Para(await fx.NuevoTenantAsync());
        var tenant = new Tenant(s.TenantId);
        var audit = new AuditWriter(s.Factory.Create());
        var alertas = new AlertaClinicaService(s.Factory, tenant, audit, TimeProvider.System);
        var aprobacion = new AprobacionClinicaService(s.Factory, tenant, new UsuarioTenantActual(s.Factory, tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, TimeProvider.System);
        var politicas = new UrgenciasPolicyService(s.Factory, tenant, new MemoryCache(new MemoryCacheOptions()), audit, aprobacion);
        var urg = new UrgenciasEpisodioService(s.Factory, tenant, audit, TimeProvider.System, s.Episodios, s.Ubicaciones, s.Consecutivos, alertas, politicas);
        var codigos = new CodigoActivacionService(s.Factory, tenant, audit, TimeProvider.System, politicas, alertas, s.Ubicaciones,
            NotificadorCodigoNulo.Instancia, NullLogger<CodigoActivacionService>.Instance);
        return new Montaje(s, urg, alertas, codigos);
    }

    private static CrearAlertaCmd Alerta(Guid ep, string tipo, Guid? referencia) =>
        new(AlertaModulo.Urgencias, tipo, AlertaSeveridad.Advertencia, "Titulo", "Detalle", ep, null, null, referencia, null, null, null, null);

    [Fact]
    public async Task IMP94_cierres_compuestos_en_una_transaccion_real_conservan_el_primer_motivo()
    {
        var m = await MontarAsync();
        var (suc, unidad, _, pac) = await fx.SembrarAsync(m.S, 1);
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, suc, unidad, pac[0], false, null, "Dolor toracico",
            MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null))).Episodio.Id;
        var r = Guid.NewGuid();
        var x = (await m.Alertas.CrearSiNoExisteAsync(Alerta(ep, "urg.x8a", r)))!;
        var y = (await m.Alertas.CrearSiNoExisteAsync(Alerta(ep, "urg.y8a", null)))!;

        await using (var c = fx.NewContext(m.S.TenantId))
        {
            await using var tx = await c.Database.BeginTransactionAsync();
            Assert.Equal(1, await m.Alertas.CerrarPorReferenciaAsync(c, AlertaModulo.Urgencias, [r], "Primero"));
            Assert.Equal(1, await m.Alertas.CerrarPorEpisodioAsync(c, ep, AlertaModulo.Urgencias, ["urg.x8a", "urg.y8a"], "Segundo"));
            await c.SaveChangesAsync();
            await tx.CommitAsync();
        }

        await using var v = fx.NewContext(m.S.TenantId);
        Assert.Equal("Primero", (await v.AlertasClinicas.AsNoTracking().SingleAsync(a => a.Id == x.Id)).CerradaMotivo);
        Assert.Equal("Segundo", (await v.AlertasClinicas.AsNoTracking().SingleAsync(a => a.Id == y.Id)).CerradaMotivo);
        Assert.Equal(1, await v.SuperAdminAuditLogs.CountAsync(a => a.ActionName == "urgencias.alerta.cerrar" && a.EntityId == x.Id));
    }

    [Fact]
    public async Task O1_6B_certificantes_por_sede_traducen_en_postgres()
    {
        var m = await MontarAsync();
        var (suc, unidad, _, pac) = await fx.SembrarAsync(m.S, 1);
        var ep = (await m.Urgencias.RegistrarLlegadaAsync(new LlegadaCmd(null, suc, unidad, pac[0], false, null, "Dolor toracico",
            MecanismoLlegada.Espontaneo, null, null, null, null, false, false, null))).Episodio.Id;
        Guid enSede, otraSede, otroTipoSede;
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            var nombre = await c.Sucursales.Where(s => s.Id == suc).Select(s => s.Nombre).SingleAsync();
            // R-fix H-R-7: tipo certificante en la politica (columna jsonb certificantes_tipos_json) y en ambos profesionales;
            // un tercero de la sede con otro tipo no entra a la lista.
            var tipo = new TipoProfesional { TenantId = m.S.TenantId, Nombre = "MEDICO 8A" };
            var otroTipo = new TipoProfesional { TenantId = m.S.TenantId, Nombre = "ENFERMERIA 8A" };
            c.TiposProfesional.AddRange(tipo, otroTipo);
            c.UrgenciasPolicies.Add(new UrgenciasPolicy { TenantId = m.S.TenantId, CertificantesTiposJson = $"[\"{tipo.Id}\"]" });
            var a = new Profesional { TenantId = m.S.TenantId, NumeroDocumento = "8A-CERT-1", NombreCompleto = "MEDICO SEDE", TipoProfesionalId = tipo.Id };
            var b = new Profesional { TenantId = m.S.TenantId, NumeroDocumento = "8A-CERT-2", NombreCompleto = "MEDICO OTRA", TipoProfesionalId = tipo.Id };
            var d = new Profesional { TenantId = m.S.TenantId, NumeroDocumento = "8A-CERT-3", NombreCompleto = "ENFERMERA SEDE", TipoProfesionalId = otroTipo.Id };
            c.Profesionales.AddRange(a, b, d);
            c.ProfesionalAgencias.Add(new ProfesionalAgencia { TenantId = m.S.TenantId, ProfesionalId = d.Id, Agencia = nombre });
            otroTipoSede = d.Id;
            c.ProfesionalAgencias.Add(new ProfesionalAgencia { TenantId = m.S.TenantId, ProfesionalId = a.Id, Agencia = " " + nombre.ToLowerInvariant() + " " });
            c.ProfesionalAgencias.Add(new ProfesionalAgencia { TenantId = m.S.TenantId, ProfesionalId = b.Id, Agencia = "OTRA SEDE 8A" });
            await c.SaveChangesAsync();
            (enSede, otraSede) = (a.Id, b.Id);
        }

        var lista = (await m.Urgencias.ListarCertificantesAsync(ep)).Select(p => p.Id).ToList();
        Assert.Contains(enSede, lista);
        Assert.DoesNotContain(otraSede, lista);
        Assert.DoesNotContain(otroTipoSede, lista);
    }

    [Fact]
    public async Task O2_5A_dos_activaciones_concurrentes_del_mismo_codigo_de_unidad_solo_una_gana()
    {
        var m = await MontarAsync();
        var (_, unidad, _, _) = await fx.SembrarAsync(m.S, 0);
        await using (var c = fx.NewContext(m.S.TenantId))
        {
            c.CodigoActivacionTipos.Add(new CodigoActivacionTipo { TenantId = m.S.TenantId, Codigo = "Evacuacion", Nombre = "EVACUACION", RequiereEpisodio = false });
            await c.SaveChangesAsync();
        }

        for (var ronda = 0; ronda < 5; ronda++)
        {
            var intentos = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                try
                {
                    return (Ok: (await m.Codigos.ActivarUnidadAsync(unidad, "Evacuacion", AlertaModulo.Urgencias, UrgenciasAlertaTipos.CodigoActivado,
                        "Simulacro", true)).Id, Error: (string?)null);
                }
                catch (InvalidOperationException ex) { return (Ok: Guid.Empty, Error: ex.Message); }
            })));

            Assert.Single(intentos, i => i.Error is null);
            Assert.Contains("Ya hay un codigo EVACUACION activo", Assert.Single(intentos, i => i.Error is not null).Error!);
            await using (var c = fx.NewContext(m.S.TenantId))
            {
                Assert.Equal(1, await c.CodigosActivacion.CountAsync(x => x.EpisodioId == null && x.UnidadLocationId == unidad && x.CanceladoEn == null
                    && x.CerradoEn == null));
                // Se cancela para la siguiente ronda.
                var vivo = await c.CodigosActivacion.SingleAsync(x => x.EpisodioId == null && x.UnidadLocationId == unidad && x.CanceladoEn == null);
                vivo.CanceladoEn = DateTimeOffset.UtcNow;
                await c.SaveChangesAsync();
            }
        }
    }
}
