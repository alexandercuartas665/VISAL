using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Plataforma;

/// <summary>Capa 20 Ola 1 (D3): el auditor escribe una fila por lectura/exportacion/busqueda y nunca lanza.</summary>
public sealed class ClinicalReadAuditorTests
{
    [Fact]
    public async Task Lectura_registra_usuario_profesional_relacion_e_origen()
    {
        var uid = Guid.NewGuid();
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString(), uid);
        kit.PlatformUser(uid, "Dra Diaz");
        var prof = kit.Profesional();
        kit.Miembro(uid, profesionalId: prof.Id);
        var pac = kit.Paciente("1045");
        kit.Turno(pac.Id, prof.Id);
        var hc = Guid.NewGuid();
        var epi = Guid.NewGuid();

        await kit.Auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(pac.Id, ObjetoClinicoTipo.HistoriaClinica, hc, "HC-000123", "/atencion",
            AccesoClinicoFinalidad.AtencionDirecta, epi, null, "{\"tab\":\"evolucion\"}"));

        var f = Assert.Single(kit.Filas());
        Assert.Equal(PlataformaTestKit.TenantA, f.TenantId);
        Assert.Equal(uid, f.UsuarioId);
        Assert.Equal(prof.Id, f.ProfesionalId);
        Assert.Equal(pac.Id, f.PacienteId);
        Assert.Equal(epi, f.EpisodioId);
        Assert.Equal(hc, f.ObjetoId);
        Assert.Equal("HC-000123", f.ObjetoNumero);
        Assert.Equal(AccesoClinicoAccion.Lectura, f.Accion);
        Assert.True(f.TeniaRelacionAsistencial);
        Assert.Equal("10.20.30.40", f.IpAddress);
        Assert.Equal("cid-test", f.CorrelationId);
        Assert.True(f.OcurridoEn > DateTimeOffset.UtcNow.AddMinutes(-1));
    }

    [Fact]
    public async Task Lectura_sin_relacion_queda_marcada_y_con_politica_apagada_no_se_registra()
    {
        var uid = Guid.NewGuid();
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString(), uid);
        kit.Miembro(uid);
        var pac = kit.Paciente("2000");
        var cmd = new LecturaClinicaCmd(pac.Id, ObjetoClinicoTipo.NotaMedica, Guid.NewGuid(), null, "/admision", AccesoClinicoFinalidad.Desconocida, null, null, null);

        await kit.Auditor.RegistrarLecturaAsync(cmd);
        Assert.False(Assert.Single(kit.Filas()).TeniaRelacionAsistencial);

        await kit.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { AuditarLecturaHabilitada = false });
        await kit.Auditor.RegistrarLecturaAsync(cmd);
        Assert.Single(kit.Filas());
    }

    [Fact]
    public async Task Busqueda_solo_con_politica_y_guarda_hash_no_texto()
    {
        var uid = Guid.NewGuid();
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString(), uid);
        var hash = ClinicalReadAuditor.HashBusqueda(" 10525254 ");

        await kit.Auditor.RegistrarBusquedaAsync(uid, hash, 3, "/admin/plataforma");
        Assert.Empty(kit.Filas()); // por defecto no se auditan busquedas (volumen)

        await kit.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { AuditarBusquedasPaciente = true });
        await kit.Auditor.RegistrarBusquedaAsync(uid, hash, 3, "/admin/plataforma");
        var f = Assert.Single(kit.Filas());
        Assert.Equal(AccesoClinicoAccion.BusquedaPaciente, f.Accion);
        Assert.Equal(Guid.Empty, f.PacienteId);
        Assert.Contains(hash, f.DetalleJson);
        Assert.DoesNotContain("10525254", f.DetalleJson);
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, ClinicalReadAuditor.HashBusqueda("10525254"));
    }

    [Fact]
    public async Task Exportacion_registra_filtros_y_filas_siempre()
    {
        var uid = Guid.NewGuid();
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString(), uid);
        await kit.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { AuditarLecturaHabilitada = false });

        await kit.Auditor.RegistrarExportacionAsync(new ExportacionClinicaCmd(null, ObjetoClinicoTipo.Exportacion,
            "GET /admin/plataforma/auditoria-lectura/export.csv", 42, "{\"desde\":\"2026-12-01\"}"));

        var f = Assert.Single(kit.Filas());
        Assert.Equal(AccesoClinicoAccion.Exportacion, f.Accion);
        Assert.Equal(42, f.FilasExportadas);
        Assert.Equal("{\"desde\":\"2026-12-01\"}", f.DetalleJson);
        Assert.Equal(Guid.Empty, f.PacienteId);
        Assert.False(f.TeniaRelacionAsistencial);
    }

    [Fact]
    public async Task Sin_tenant_o_sin_usuario_no_registra()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        var pac = kit.Paciente("3000");
        kit.Tenant.UserId = null;
        await kit.Auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(pac.Id, ObjetoClinicoTipo.HistoriaClinica, Guid.NewGuid(), null, "/atencion",
            AccesoClinicoFinalidad.AtencionDirecta, null, null, null));
        Assert.Empty(kit.Filas());
    }

    [Fact]
    public async Task Nunca_lanza_si_falla_la_base()
    {
        var tenant = new PlataformaTestKit.KitTenant { TenantId = PlataformaTestKit.TenantA, UserId = Guid.NewGuid() };
        var auditor = new ClinicalReadAuditor(new FactoryRota(), tenant, new PoliticaFija(), new ResolverFijo(), new NullClinicalAccessOrigen(),
            NullLogger<ClinicalReadAuditor>.Instance);

        await auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(Guid.NewGuid(), ObjetoClinicoTipo.HistoriaClinica, Guid.NewGuid(), null, "/atencion",
            AccesoClinicoFinalidad.AtencionDirecta, null, null, null));
        await auditor.RegistrarExportacionAsync(new ExportacionClinicaCmd(null, ObjetoClinicoTipo.Exportacion, "x", 1, "{}"));
        await auditor.RegistrarBusquedaAsync(Guid.NewGuid(), "h", 0, "x");
    }

    [Fact]
    public async Task Aislamiento_las_lecturas_de_un_tenant_no_las_ve_otro()
    {
        var db = Guid.NewGuid().ToString();
        var a = new PlataformaTestKit(PlataformaTestKit.TenantA, db);
        var b = new PlataformaTestKit(PlataformaTestKit.TenantB, db);
        var pac = a.Paciente("4000");
        await a.Auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(pac.Id, ObjetoClinicoTipo.HistoriaClinica, Guid.NewGuid(), null, "/atencion",
            AccesoClinicoFinalidad.AtencionDirecta, null, null, null));
        Assert.Single(a.Filas());
        Assert.Empty(b.Filas());
    }

    private sealed class FactoryRota : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => throw new InvalidOperationException("BD caida (simulada)");
    }

    private sealed class PoliticaFija : IPoliticaAccesoClinicoService
    {
        public Task<PoliticaAccesoClinicoDto> GetAsync(CancellationToken ct = default) =>
            Task.FromResult(PoliticaAccesoClinicoDto.Defaults with { AuditarBusquedasPaciente = true });
        public Task<PoliticaAccesoClinicoDto> SaveAsync(PoliticaAccesoClinicoDto dto, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ResolverFijo : IRelacionAsistencialResolver
    {
        public Task<RelacionAsistencialDto> ResolverAsync(Guid usuarioId, Guid pacienteId, CancellationToken ct = default) =>
            Task.FromResult(new RelacionAsistencialDto(false, null));
    }
}
