using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-127: aviso "Paciente desafiliado" de Admision. La marca vive en los campos propios de la ficha; la lista la
/// trae por paciente, guardar la conserva y quitarla la borra. No bloquea el guardado.
/// </summary>
public sealed class PacienteDesafiliadoTests
{
    private static readonly Guid TenantA = Guid.Parse("8f8f8f8f-0000-0000-0000-00000000000a");
    private static readonly Guid TenantB = Guid.Parse("8f8f8f8f-0000-0000-0000-00000000000b");
    private static readonly Guid Actor = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class NoopAudit : IAuditWriter
    {
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue,
            Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue,
            Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
    }

    private static VisalDbContext NewCtx(string dbName, Guid tenant) =>
        new(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(dbName).Options,
            new FakeTenantContext { TenantId = tenant });

    private static PacienteService Svc(VisalDbContext db, Guid tenant) =>
        new(new TestDbContextFactory(db, new FakeTenantContext { TenantId = tenant }),
            new FakeTenantContext { TenantId = tenant }, new NoopAudit());

    private static Paciente Pac(Guid tenant, string tipo, string doc, string nombre, bool activo = true) => new()
    {
        Id = Guid.NewGuid(), TenantId = tenant, TipoDocumento = tipo, NumeroDocumento = doc,
        NombreCompleto = nombre, Activo = activo,
    };

    private static SavePacienteRequest Req(Guid? id, string doc, string tipo) => new(
        id, doc, tipo,
        "PACIENTE", null, "TEST", null, null,
        null, null,
        null, null, null,
        null, null, null,
        null, null,
        null, null, null, null,
        null, null,
        null, null, null, null, null, null,
        Array.Empty<PacienteContratoDto>(),
        null, null, null,
        null, null, null,
        null, null, null, null,
        null, null, null,
        null, null, null,
        null,
        null, null, null,
        Array.Empty<PacienteContactoEmergenciaDto>(),
        true);

    private const string Marcado = "{\"paciente_desafiliado\":\"true\",\"fecha_desafiliacion\":\"2026-12-01\"}";

    [Theory]
    [InlineData(Marcado, true)]
    [InlineData("{\"paciente_desafiliado\": \"True\"}", true)]
    [InlineData("{\"paciente_desafiliado\":\"false\"}", false)]
    [InlineData("{\"fecha_desafiliacion\":\"2026-12-01\"}", false)]
    [InlineData("{\"observacion\":\"paciente_desafiliado true\"}", false)]
    [InlineData("[\"paciente_desafiliado\"]", false)]
    [InlineData("paciente_desafiliado roto", false)]
    [InlineData("{}", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Es_lee_solo_la_casilla(string? json, bool esperado) => Assert.Equal(esperado, PacienteDesafiliado.Es(json));

    [Fact]
    public void Es_sobre_los_valores_de_la_ficha()
    {
        Assert.True(PacienteDesafiliado.Es(new Dictionary<string, string> { [PacienteDesafiliado.CampoMarca] = "true" }));
        Assert.False(PacienteDesafiliado.Es(new Dictionary<string, string> { [PacienteDesafiliado.CampoFecha] = "2026-12-01" }));
        Assert.False(PacienteDesafiliado.Es(new Dictionary<string, string>()));
    }

    [Fact]
    public async Task List_marca_solo_al_desafiliado()
    {
        using var db = NewCtx(nameof(List_marca_solo_al_desafiliado), TenantA);
        var des = Pac(TenantA, "CC", "2001", "PACIENTE TEST UNO");
        des.CamposDinamicosJson = Marcado;
        db.Pacientes.AddRange(des, Pac(TenantA, "CC", "2002", "PACIENTE TEST DOS"));
        await db.SaveChangesAsync();

        var lista = await Svc(db, TenantA).ListAsync(null);
        Assert.True(lista.Single(p => p.NumeroDocumento == "2001").Desafiliado);
        Assert.False(lista.Single(p => p.NumeroDocumento == "2002").Desafiliado);
    }

    [Fact]
    public async Task Guardar_marca_y_desmarca_sin_bloquear_al_paciente()
    {
        var nombre = nameof(Guardar_marca_y_desmarca_sin_bloquear_al_paciente);
        using var db = NewCtx(nombre, TenantA);
        var svc = Svc(db, TenantA);
        var creado = await svc.SaveAsync(Req(null, "2003", "CC") with { CamposDinamicosJson = Marcado }, Actor);
        Assert.NotNull(creado);
        Assert.True(Assert.Single(await svc.ListAsync("2003")).Desafiliado);

        var editado = await svc.SaveAsync(Req(creado!.Id, "2003", "CC") with { CamposDinamicosJson = null }, Actor);
        Assert.NotNull(editado);
        Assert.False(Assert.Single(await svc.ListAsync("2003")).Desafiliado);
    }
}