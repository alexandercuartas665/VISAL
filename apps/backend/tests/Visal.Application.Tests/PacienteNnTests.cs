using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// Capa 8 Ola 8F (IMP-97, S1/S2/S5/S7): regla unica "paciente NN provisional" en Admision.
///   - PacienteNn.Es: NN sin distinguir mayusculas ni espacios.
///   - ListAsync marca EsNn/Activo solo en los NN; el filtro por texto y el orden siguen igual.
///   - SaveAsync rechaza editar un NN, crear uno con tipo NN y convertir un paciente a NN; CerrarAsync rechaza un NN.
///   - Un paciente que no es NN se guarda y se cierra como antes.
///   - Aislamiento: el NN del tenant B no sale en la lista del tenant A.
/// </summary>
public sealed class PacienteNnTests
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

    [Theory]
    [InlineData("NN", true)]
    [InlineData("nn", true)]
    [InlineData(" Nn ", true)]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("CC", false)]
    [InlineData("NNX", false)]
    public void Es_reconoce_NN_sin_distinguir_mayusculas(string? tipo, bool esperado) =>
        Assert.Equal(esperado, PacienteNn.Es(tipo));

    [Fact]
    public async Task List_marca_EsNn_y_Activo_solo_en_los_NN_y_el_filtro_sigue_igual()
    {
        using var db = NewCtx(nameof(List_marca_EsNn_y_Activo_solo_en_los_NN_y_el_filtro_sigue_igual), TenantA);
        db.Pacientes.AddRange(
            Pac(TenantA, "CC", "1001", "PACIENTE TEST UNO"),
            Pac(TenantA, "CC", "1002", "PACIENTE TEST DOS", activo: false),
            Pac(TenantA, "NN", "NN-2026-00091", "NN hombre de unos 40 anos"),
            Pac(TenantA, "NN", "NN-2026-00092", "NN NN-2026-00092", activo: false));
        await db.SaveChangesAsync();
        var svc = Svc(db, TenantA);

        var todos = await svc.ListAsync(null);
        Assert.Equal(4, todos.Count);
        Assert.Equal(todos.OrderBy(p => p.NombreCompleto).Select(p => p.Id), todos.Select(p => p.Id));
        var nn = todos.Where(p => p.EsNn).ToList();
        Assert.Equal(new[] { "NN-2026-00091", "NN-2026-00092" }, nn.Select(p => p.NumeroDocumento).OrderBy(x => x));
        Assert.True(nn.Single(p => p.NumeroDocumento == "NN-2026-00091").Activo);
        Assert.False(nn.Single(p => p.NumeroDocumento == "NN-2026-00092").Activo);
        Assert.False(todos.Single(p => p.NumeroDocumento == "1001").EsNn);
        Assert.False(todos.Single(p => p.NumeroDocumento == "1002").Activo);

        var filtrado = await svc.ListAsync("test uno");
        Assert.Equal("1001", Assert.Single(filtrado).NumeroDocumento);
        var porDoc = await svc.ListAsync("nn-2026-00091");
        Assert.True(Assert.Single(porDoc).EsNn);
    }

    [Fact]
    public async Task List_aislada_el_NN_del_tenant_B_no_sale_en_el_tenant_A()
    {
        var nombre = nameof(List_aislada_el_NN_del_tenant_B_no_sale_en_el_tenant_A);
        using (var dbB = NewCtx(nombre, TenantB))
        {
            dbB.Pacientes.Add(Pac(TenantB, "NN", "NN-2026-00093", "NN mujer de unos 30 anos"));
            await dbB.SaveChangesAsync();
        }
        using var dbA = NewCtx(nombre, TenantA);
        dbA.Pacientes.Add(Pac(TenantA, "NN", "NN-2026-00094", "NN NN-2026-00094"));
        await dbA.SaveChangesAsync();

        var lista = await Svc(dbA, TenantA).ListAsync(null);
        Assert.Equal("NN-2026-00094", Assert.Single(lista).NumeroDocumento);
        Assert.Empty(await Svc(dbA, TenantA).ListAsync("00093"));
    }

    [Fact]
    public async Task Save_rechaza_editar_un_NN_existente_sin_tocar_sus_datos()
    {
        using var db = NewCtx(nameof(Save_rechaza_editar_un_NN_existente_sin_tocar_sus_datos), TenantA);
        var nn = Pac(TenantA, "NN", "NN-2026-00095", "NN hombre de unos 40 anos");
        db.Pacientes.Add(nn);
        await db.SaveChangesAsync();
        var svc = Svc(db, TenantA);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SaveAsync(Req(nn.Id, "NN-2026-00095", "NN"), Actor));
        Assert.Equal(PacienteNn.MsgNoModificar, ex.Message);
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SaveAsync(Req(nn.Id, "123456", "CC"), Actor));
        Assert.Equal(PacienteNn.MsgNoModificar, ex2.Message);

        using var check = NewCtx(nameof(Save_rechaza_editar_un_NN_existente_sin_tocar_sus_datos), TenantA);
        var p = await check.Pacientes.AsNoTracking().SingleAsync(x => x.Id == nn.Id);
        Assert.Equal(("NN", "NN-2026-00095", "NN hombre de unos 40 anos"), (p.TipoDocumento, p.NumeroDocumento, p.NombreCompleto));
    }

    [Fact]
    public async Task Save_rechaza_crear_o_convertir_a_tipo_NN()
    {
        using var db = NewCtx(nameof(Save_rechaza_crear_o_convertir_a_tipo_NN), TenantA);
        var normal = Pac(TenantA, "CC", "2001", "PACIENTE TEST TRES");
        db.Pacientes.Add(normal);
        await db.SaveChangesAsync();
        var svc = Svc(db, TenantA);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SaveAsync(Req(null, "NN-2026-00096", "nn"), Actor));
        Assert.Equal(PacienteNn.MsgSoloUrgencias, ex.Message);
        var ex2 = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.SaveAsync(Req(normal.Id, "2001", "NN"), Actor));
        Assert.Equal(PacienteNn.MsgSoloUrgencias, ex2.Message);

        using var check = NewCtx(nameof(Save_rechaza_crear_o_convertir_a_tipo_NN), TenantA);
        Assert.Equal(1, await check.Pacientes.CountAsync());
        Assert.Equal("CC", (await check.Pacientes.AsNoTracking().SingleAsync()).TipoDocumento);
    }

    [Fact]
    public async Task Cerrar_rechaza_un_NN_y_lo_deja_abierto()
    {
        using var db = NewCtx(nameof(Cerrar_rechaza_un_NN_y_lo_deja_abierto), TenantA);
        var nn = Pac(TenantA, "NN", "NN-2026-00097", "NN NN-2026-00097");
        db.Pacientes.Add(nn);
        await db.SaveChangesAsync();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Svc(db, TenantA).CerrarAsync(nn.Id, Actor));
        Assert.Equal(PacienteNn.MsgNoModificar, ex.Message);
        using var check = NewCtx(nameof(Cerrar_rechaza_un_NN_y_lo_deja_abierto), TenantA);
        Assert.Equal("Abierto", (await check.Pacientes.AsNoTracking().SingleAsync()).EstadoAdmision);
    }

    [Fact]
    public async Task Paciente_no_NN_se_guarda_y_se_cierra_como_antes()
    {
        using var db = NewCtx(nameof(Paciente_no_NN_se_guarda_y_se_cierra_como_antes), TenantA);
        var svc = Svc(db, TenantA);

        var creado = await svc.SaveAsync(Req(null, "3001", "CC"), Actor);
        Assert.NotNull(creado);
        Assert.Equal("CC", creado!.TipoDocumento);
        var editado = await svc.SaveAsync(Req(creado.Id, "3001", "TI"), Actor);
        Assert.Equal("TI", editado!.TipoDocumento);

        // Sin contrato ni datos obligatorios: el cierre responde como siempre (lista de faltantes, sin excepcion).
        var r = await svc.CerrarAsync(creado.Id, Actor);
        Assert.False(r.Ok);
        Assert.NotEmpty(r.CamposFaltantes);
        Assert.Contains(await svc.ListAsync(null), p => p.Id == creado.Id && !p.EsNn && p.Activo);
    }
    // ---------- Cierre de la Ola 8, C2.1 (O1 de la 8F, Q-C-2 a): Desactivar un NN con episodio de urgencias abierto ----------

    private static Episodio Ep(Guid tenant, Guid pacienteId, EpisodioTipo tipo, EpisodioEstado estado, bool activo = true) => new()
    {
        Id = Guid.NewGuid(), TenantId = tenant, PacienteId = pacienteId, Tipo = tipo, Estado = estado, Activo = activo,
        SucursalId = Guid.NewGuid(), Numero = "URG-T-" + Guid.NewGuid().ToString("N")[..6], FechaInicio = DateTimeOffset.UtcNow,
    };

    [Theory]
    [InlineData(EpisodioEstado.Planned)]
    [InlineData(EpisodioEstado.Arrived)]
    [InlineData(EpisodioEstado.Triaged)]
    [InlineData(EpisodioEstado.InProgress)]
    [InlineData(EpisodioEstado.OnLeave)]
    public async Task C2_1_NN_con_episodio_de_urgencias_abierto_no_se_desactiva(EpisodioEstado estado)
    {
        var nombre = nameof(C2_1_NN_con_episodio_de_urgencias_abierto_no_se_desactiva) + estado;
        using var db = NewCtx(nombre, TenantA);
        var nn = Pac(TenantA, "NN", "NN-2026-00098", "NN NN-2026-00098");
        db.Pacientes.Add(nn);
        db.Episodios.Add(Ep(TenantA, nn.Id, EpisodioTipo.Urgencias, EpisodioEstado.Finished));
        db.Episodios.Add(Ep(TenantA, nn.Id, EpisodioTipo.Urgencias, estado));
        await db.SaveChangesAsync();
        var svc = Svc(db, TenantA);

        Assert.True(await svc.NnConEpisodioUrgenciasAbiertoAsync(nn.Id));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => svc.DesactivarAsync(nn.Id, Actor));
        Assert.Equal(PacienteNn.MsgNnConEpisodioAbierto, ex.Message);
        using var check = NewCtx(nombre, TenantA);
        Assert.True((await check.Pacientes.AsNoTracking().SingleAsync()).Activo);
    }

    [Fact]
    public async Task C2_1_NN_con_episodios_cerrados_anulados_o_de_otro_tipo_se_desactiva_como_hoy()
    {
        using var db = NewCtx(nameof(C2_1_NN_con_episodios_cerrados_anulados_o_de_otro_tipo_se_desactiva_como_hoy), TenantA);
        var nn = Pac(TenantA, "nn", "NN-2026-00099", "NN NN-2026-00099");
        db.Pacientes.Add(nn);
        db.Episodios.Add(Ep(TenantA, nn.Id, EpisodioTipo.Urgencias, EpisodioEstado.Finished));
        db.Episodios.Add(Ep(TenantA, nn.Id, EpisodioTipo.Urgencias, EpisodioEstado.Cancelled));
        db.Episodios.Add(Ep(TenantA, nn.Id, EpisodioTipo.Urgencias, EpisodioEstado.EnteredInError));
        db.Episodios.Add(Ep(TenantA, nn.Id, EpisodioTipo.Urgencias, EpisodioEstado.Arrived, activo: false));
        db.Episodios.Add(Ep(TenantA, nn.Id, EpisodioTipo.Hospitalizacion, EpisodioEstado.InProgress));
        await db.SaveChangesAsync();
        var svc = Svc(db, TenantA);

        Assert.False(await svc.NnConEpisodioUrgenciasAbiertoAsync(nn.Id));
        Assert.True(await svc.DesactivarAsync(nn.Id, Actor));
        using var check = NewCtx(nameof(C2_1_NN_con_episodios_cerrados_anulados_o_de_otro_tipo_se_desactiva_como_hoy), TenantA);
        Assert.False((await check.Pacientes.AsNoTracking().SingleAsync()).Activo);
    }

    [Fact]
    public async Task C2_1_no_regresion_paciente_no_NN_con_urgencias_abierto_se_desactiva_como_antes()
    {
        using var db = NewCtx(nameof(C2_1_no_regresion_paciente_no_NN_con_urgencias_abierto_se_desactiva_como_antes), TenantA);
        var p = Pac(TenantA, "CC", "3002", "PACIENTE TEST");
        db.Pacientes.Add(p);
        db.Episodios.Add(Ep(TenantA, p.Id, EpisodioTipo.Urgencias, EpisodioEstado.InProgress));
        await db.SaveChangesAsync();
        var svc = Svc(db, TenantA);

        Assert.False(await svc.NnConEpisodioUrgenciasAbiertoAsync(p.Id));
        Assert.True(await svc.DesactivarAsync(p.Id, Actor));
        Assert.True(await svc.DesactivarAsync(p.Id, Actor));
        Assert.False(await svc.DesactivarAsync(Guid.NewGuid(), Actor));
        using var check = NewCtx(nameof(C2_1_no_regresion_paciente_no_NN_con_urgencias_abierto_se_desactiva_como_antes), TenantA);
        Assert.False((await check.Pacientes.AsNoTracking().SingleAsync()).Activo);
    }

    [Fact]
    public async Task C2_1_aislamiento_el_NN_del_tenant_B_no_se_desactiva_ni_se_consulta_desde_A()
    {
        var nombre = nameof(C2_1_aislamiento_el_NN_del_tenant_B_no_se_desactiva_ni_se_consulta_desde_A);
        using (var dbB = NewCtx(nombre, TenantB))
        {
            var nnB = Pac(TenantB, "NN", "NN-2026-00100", "NN NN-2026-00100");
            dbB.Pacientes.Add(nnB);
            dbB.Episodios.Add(Ep(TenantB, nnB.Id, EpisodioTipo.Urgencias, EpisodioEstado.Arrived));
            await dbB.SaveChangesAsync();
            using var dbA = NewCtx(nombre, TenantA);
            var svcA = Svc(dbA, TenantA);
            Assert.False(await svcA.NnConEpisodioUrgenciasAbiertoAsync(nnB.Id));
            Assert.False(await svcA.DesactivarAsync(nnB.Id, Actor));
            Assert.True(await Svc(dbB, TenantB).NnConEpisodioUrgenciasAbiertoAsync(nnB.Id));
        }
    }
}
