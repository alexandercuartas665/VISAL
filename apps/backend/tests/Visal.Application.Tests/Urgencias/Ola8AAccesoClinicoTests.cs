using Visal.Application.Plataforma.Acceso;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Xunit;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Urgencias;

/// <summary>
/// Capa 8 Ola 8A (item 11, Q4 de nivel4): guard de la Capa 20 al abrir el episodio. Permitido registra la lectura
/// (urgencias.episodio, AtencionDirecta) con el episodio y el acceso de emergencia activo; RequiereAccesoEmergencia y
/// Denegado no registran lectura y devuelven el mensaje de la Capa 20. El guard recibe el usuario, el paciente del
/// episodio y el objeto Episodio.
/// </summary>
public sealed class Ola8AAccesoClinicoTests
{
    private sealed class GuardFijo(AccesoClinicoDecision decision) : IClinicalAccessGuard
    {
        public List<(Guid Usuario, Guid Paciente, ObjetoClinicoTipo Objeto)> Llamadas { get; } = [];
        public Task<AccesoClinicoDecision> EvaluarAsync(Guid usuarioId, Guid pacienteId, ObjetoClinicoTipo objetoTipo, CancellationToken ct = default)
        {
            Llamadas.Add((usuarioId, pacienteId, objetoTipo));
            return Task.FromResult(decision);
        }
    }

    private sealed class AuditorEspia : IClinicalReadAuditor
    {
        public List<LecturaClinicaCmd> Lecturas { get; } = [];
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) { Lecturas.Add(cmd); return Task.CompletedTask; }
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static async Task<(Kit K, Guid Episodio, Guid Paciente)> EpisodioAsync(string? dbName = null)
    {
        var k = new Kit(Kit.TenantA, dbName ?? Guid.NewGuid().ToString());
        var s = k.Sucursal();
        var (u, _) = await k.UnidadAsync(s, boxes: 1);
        var pac = k.Paciente("8001");
        var ep = await k.LlegadaAsync(s.Id, u, pac.Id);
        return (k, ep.Episodio.Id, pac.Id);
    }

    [Fact]
    public async Task Permitido_registra_la_lectura_del_episodio()
    {
        var (k, ep, pac) = await EpisodioAsync();
        var emergencia = Guid.NewGuid();
        var guard = new GuardFijo(new AccesoClinicoDecision(AccesoClinicoResultado.Permitido, false, emergencia, null));
        var auditor = new AuditorEspia();
        var svc = new UrgenciasAccesoClinicoService(k.Factory, k.Tenant, guard, auditor);

        var r = await svc.AbrirEpisodioAsync(ep);

        Assert.True(r.Permitido);
        Assert.Equal(pac, r.PacienteId);
        Assert.Equal((k.Tenant.UserId!.Value, pac, ObjetoClinicoTipo.Episodio), Assert.Single(guard.Llamadas));
        var l = Assert.Single(auditor.Lecturas);
        Assert.Equal(pac, l.PacienteId);
        Assert.Equal(ObjetoClinicoTipo.Episodio, l.ObjetoTipo);
        Assert.Equal(ep, l.ObjetoId);
        Assert.Equal(ep, l.EpisodioId);
        Assert.Equal(k.Episodio(ep).Numero, l.ObjetoNumero);
        Assert.Equal(UrgenciasAccesoClinicoService.Pantalla, l.Pantalla);
        Assert.Equal(AccesoClinicoFinalidad.AtencionDirecta, l.Finalidad);
        Assert.Equal(emergencia, l.AccesoEmergenciaId);
        Assert.Null(l.DetalleJson);
    }

    [Fact]
    public async Task Requiere_acceso_de_emergencia_no_registra_lectura_y_devuelve_el_mensaje()
    {
        var (k, ep, pac) = await EpisodioAsync();
        var guard = new GuardFijo(new AccesoClinicoDecision(AccesoClinicoResultado.RequiereAccesoEmergencia, false, null, ClinicalAccessGuard.MensajeRequiere));
        var auditor = new AuditorEspia();

        var r = await new UrgenciasAccesoClinicoService(k.Factory, k.Tenant, guard, auditor).AbrirEpisodioAsync(ep);

        Assert.False(r.Permitido);
        Assert.Equal(AccesoClinicoResultado.RequiereAccesoEmergencia, r.Resultado);
        Assert.Equal(ClinicalAccessGuard.MensajeRequiere, r.Mensaje);
        Assert.Equal(pac, r.PacienteId);
        Assert.Empty(auditor.Lecturas);
    }

    [Fact]
    public async Task Denegado_no_registra_lectura_y_devuelve_el_mensaje()
    {
        var (k, ep, _) = await EpisodioAsync();
        var guard = new GuardFijo(new AccesoClinicoDecision(AccesoClinicoResultado.Denegado, false, null, ClinicalAccessGuard.MensajeDenegado));
        var auditor = new AuditorEspia();

        var r = await new UrgenciasAccesoClinicoService(k.Factory, k.Tenant, guard, auditor).AbrirEpisodioAsync(ep);

        Assert.Equal(AccesoClinicoResultado.Denegado, r.Resultado);
        Assert.Equal(ClinicalAccessGuard.MensajeDenegado, r.Mensaje);
        Assert.Empty(auditor.Lecturas);
    }

    [Fact]
    public async Task Episodio_de_otro_tenant_no_se_evalua()
    {
        var db = Guid.NewGuid().ToString();
        var (_, ep, _) = await EpisodioAsync(db);
        var otro = new Kit(Kit.TenantB, db);
        var guard = new GuardFijo(new AccesoClinicoDecision(AccesoClinicoResultado.Permitido, true, null, null));
        var auditor = new AuditorEspia();

        // Misma base, otro tenant: el query filter oculta el episodio.
        await Assert.ThrowsAsync<InvalidOperationException>(() => new UrgenciasAccesoClinicoService(otro.Factory, otro.Tenant, guard, auditor).AbrirEpisodioAsync(ep));
        Assert.Empty(guard.Llamadas);
        Assert.Empty(auditor.Lecturas);
    }
}
