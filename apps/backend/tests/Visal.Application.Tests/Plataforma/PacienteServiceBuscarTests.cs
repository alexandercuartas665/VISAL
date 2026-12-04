using Visal.Application.Tenancy;

namespace Visal.Application.Tests.Plataforma;

/// <summary>Capa 20 Ola 1 (H9, IMP-10): IPacienteService.BuscarAsync para PacienteBuscador.</summary>
public sealed class PacienteServiceBuscarTests
{
    private static PacienteService Svc(PlataformaTestKit kit) => new(kit.Factory, kit.Tenant, new Visal.Application.Common.AuditWriter(kit.Db));

    [Fact]
    public async Task Menos_de_3_caracteres_no_busca()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        kit.Paciente("10525254", "ANA MARIA PEREZ");
        Assert.Empty(await Svc(kit).BuscarAsync("10"));
        Assert.Empty(await Svc(kit).BuscarAsync("  a "));
    }

    [Fact]
    public async Task Busca_por_documento_y_por_palabras_del_nombre_solo_activos()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        kit.Paciente("10525254", "ANA MARIA PEREZ GOMEZ");
        kit.Paciente("87570448", "JUAN PEREZ RUIZ");
        kit.Paciente("99999999", "ANA PEREZ INACTIVA", activo: false);

        Assert.Equal("10525254", Assert.Single(await Svc(kit).BuscarAsync("105252")).NumeroDocumento);
        var anaPerez = await Svc(kit).BuscarAsync("ana  perez");
        Assert.Equal("ANA MARIA PEREZ GOMEZ", Assert.Single(anaPerez).NombreCompleto);
        Assert.Equal(2, (await Svc(kit).BuscarAsync("perez")).Count);
        Assert.Equal(1, (await Svc(kit).BuscarAsync("perez", max: 1)).Count);
        var dto = Assert.Single(await Svc(kit).BuscarAsync("juan"));
        Assert.Equal("CC", dto.TipoDocumento);
        Assert.True(dto.Activo);
    }

    [Fact]
    public async Task Coincidencia_exacta_de_documento_primero()
    {
        var kit = new PlataformaTestKit(PlataformaTestKit.TenantA, Guid.NewGuid().ToString());
        kit.Paciente("1234567", "AAA PRIMERO POR NOMBRE");
        kit.Paciente("123", "ZZZ DOCUMENTO EXACTO");
        var r = await Svc(kit).BuscarAsync("123");
        Assert.Equal("123", r[0].NumeroDocumento);
    }

    [Fact]
    public async Task Aislamiento_no_trae_pacientes_de_otro_tenant()
    {
        var db = Guid.NewGuid().ToString();
        var a = new PlataformaTestKit(PlataformaTestKit.TenantA, db);
        var b = new PlataformaTestKit(PlataformaTestKit.TenantB, db);
        a.Paciente("55555555", "PACIENTE DE A");
        Assert.Single(await Svc(a).BuscarAsync("55555"));
        Assert.Empty(await Svc(b).BuscarAsync("55555"));
    }
}
