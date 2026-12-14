using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>
/// IMP-81: historico de referencias e ingresos PAD. El registro VIGENTE se copia a la ficha del
/// paciente; la ficha no pisa el historico; sin historico, guardar la ficha siembra el primer registro.
/// </summary>
public sealed class PacienteHistorialTests
{
    private static readonly Guid Tenant = Guid.Parse("efefefef-efef-efef-efef-efefefefefef");

    private sealed class FakeTenantContext : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class NoopAudit : IAuditWriter
    {
        public void Write(Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
        public void Write(IApplicationDbContext db, Guid actorUserId, string actionName, string entityName, Guid? entityId,
            object? previousValue, object? newValue, Guid? tenantId = null, string? reason = null,
            AuditActorType actorType = AuditActorType.Human) { }
    }

    private static VisalDbContext NewCtx() =>
        new(new DbContextOptionsBuilder<VisalDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new FakeTenantContext { TenantId = Tenant });

    private static TestDbContextFactory F(VisalDbContext db) => new(db, new FakeTenantContext { TenantId = Tenant });
    private static PacienteHistorialService Hist(VisalDbContext db) => new(F(db));
    private static PacienteService Pac(VisalDbContext db) =>
        new(F(db), new FakeTenantContext { TenantId = Tenant }, new NoopAudit());

    private static DateTimeOffset Utc(int y, int m, int d, int h = 5) => new(y, m, d, h, 0, 0, TimeSpan.Zero);

    private static SavePacienteRequest Req(Guid? id, string doc) => new(
        id, doc, "CC", "ANA", null, "RUIZ", null, "ANA RUIZ",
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

    private static async Task<Paciente> NuevoPaciente(VisalDbContext db)
    {
        var p = new Paciente { TenantId = Tenant, NumeroDocumento = Guid.NewGuid().ToString("N")[..8], NombreCompleto = "P" };
        db.Pacientes.Add(p);
        await db.SaveChangesAsync();
        return p;
    }

    [Fact]
    public async Task La_referencia_mas_reciente_se_copia_a_la_ficha()
    {
        await using var db = NewCtx();
        var p = await NuevoPaciente(db);
        var h = Hist(db);
        await h.GuardarReferenciaAsync(new GuardarReferenciaRequest(null, p.Id, null, "A1", Utc(2026, 9, 1), Utc(2026, 9, 1, 7)));
        await h.GuardarReferenciaAsync(new GuardarReferenciaRequest(null, p.Id, null, "A2", Utc(2026, 11, 3), Utc(2026, 11, 4)));
        // Una referencia vieja cargada despues NO desplaza a la vigente.
        await h.GuardarReferenciaAsync(new GuardarReferenciaRequest(null, p.Id, null, "A0", Utc(2026, 1, 1), null));

        var pac = await db.Pacientes.AsNoTracking().FirstAsync(x => x.Id == p.Id);
        Assert.Equal("A2", pac.CodigoAceptacion);
        Assert.Equal(Utc(2026, 11, 3), pac.FechaComentan);
        Assert.Equal(Utc(2026, 11, 4), pac.FechaAtencion);
        Assert.Equal(24 * 60, pac.SlaIngresoMinutos);

        var lista = await h.ListarReferenciasAsync(p.Id);
        Assert.Equal(3, lista.Count);
        Assert.True(lista[0].Vigente);
        Assert.Equal("A2", lista[0].CodigoAceptacion);
    }

    [Fact]
    public async Task Eliminar_la_vigente_pasa_la_anterior_a_la_ficha()
    {
        await using var db = NewCtx();
        var p = await NuevoPaciente(db);
        var h = Hist(db);
        await h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, true, null, new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 10), 2, null, null, "AGUDO"));
        var nuevo = await h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, true, null, new DateOnly(2026, 9, 3), new DateOnly(2026, 9, 5), null, null, null, "CRONICO"));

        var pac = await db.Pacientes.AsNoTracking().FirstAsync(x => x.Id == p.Id);
        Assert.Equal(new DateOnly(2026, 9, 3), pac.FechaIngresoPad);
        Assert.Equal(3, pac.DiasEstancia);
        Assert.Equal("CRONICO", pac.Condicion);

        await h.EliminarIngresoAsync(nuevo);
        pac = await db.Pacientes.AsNoTracking().FirstAsync(x => x.Id == p.Id);
        Assert.Equal(new DateOnly(2026, 3, 1), pac.FechaIngresoPad);
        Assert.Equal(10, pac.DiasEstancia);
        Assert.Equal(2, pac.OpIngresoDias);
        Assert.Equal("AGUDO", pac.Condicion);
    }

    [Fact]
    public async Task No_ingresa_sin_fecha_registrado_hoy_queda_vigente_y_va_a_la_ficha()
    {
        await using var db = NewCtx();
        var p = await NuevoPaciente(db);
        var h = Hist(db);
        await h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, true, null, new DateOnly(2025, 6, 1), new DateOnly(2025, 6, 30), null, null, null, "AGUDO"));
        await h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, false, "Familia rechaza el programa", null, null, null, null, null, null));

        var pac = await db.Pacientes.AsNoTracking().FirstAsync(x => x.Id == p.Id);
        Assert.False(pac.Ingreso);
        Assert.Equal("Familia rechaza el programa", pac.MotivoNoIngreso);
        Assert.Null(pac.FechaIngresoPad);
        var lista = await h.ListarIngresosAsync(p.Id);
        Assert.True(lista[0].Vigente);
        Assert.False(lista[0].Ingreso);
    }

    [Fact]
    public async Task No_ingresa_con_fecha_no_cuenta_dias_de_estancia()
    {
        await using var db = NewCtx();
        var p = await NuevoPaciente(db);
        var h = Hist(db);
        await h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, false, "No acepta", new DateOnly(2026, 9, 26), null, null, null, null, null));

        var pac = await db.Pacientes.AsNoTracking().FirstAsync(x => x.Id == p.Id);
        Assert.Null(pac.DiasEstancia);
        var lista = await h.ListarIngresosAsync(p.Id);
        Assert.Null(lista[0].DiasEstancia);
        Assert.Null((await db.PacienteIngresosPad.AsNoTracking().FirstAsync(x => x.PacienteId == p.Id)).DiasEstancia);
    }

    [Fact]
    public async Task Validaciones_motivo_no_ingreso_y_egreso_anterior()
    {
        await using var db = NewCtx();
        var p = await NuevoPaciente(db);
        var h = Hist(db);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, false, " ", null, null, null, null, null, null)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, true, null, new DateOnly(2026, 9, 5), new DateOnly(2026, 9, 3), null, null, null, null)));
    }

    [Fact]
    public async Task Ficha_sin_historico_siembra_el_primer_registro()
    {
        await using var db = NewCtx();
        var req = Req(null, "900") with
        {
            CodigoAceptacion = "C-9", FechaComentan = Utc(2026, 10, 1), FechaAtencion = Utc(2026, 10, 2),
            FechaIngresoPad = new DateOnly(2026, 10, 3), Condicion = "CRONICO", Ingreso = true,
        };
        var saved = await Pac(db).SaveAsync(req, Guid.Empty);

        var refs = await db.PacienteReferencias.AsNoTracking().Where(x => x.PacienteId == saved!.Id).ToListAsync();
        var ings = await db.PacienteIngresosPad.AsNoTracking().Where(x => x.PacienteId == saved!.Id).ToListAsync();
        Assert.Single(refs);
        Assert.Equal("C-9", refs[0].CodigoAceptacion);
        Assert.Equal(24 * 60, refs[0].SlaMinutos);
        Assert.Single(ings);
        Assert.Equal(new DateOnly(2026, 10, 3), ings[0].FechaIngreso);
        Assert.Equal("CRONICO", ings[0].Condicion);
        Assert.True(ings[0].Ingreso);
    }

    [Fact]
    public async Task Ficha_con_historico_no_pisa_los_campos_espejo()
    {
        await using var db = NewCtx();
        var saved = await Pac(db).SaveAsync(Req(null, "901") with { CodigoAceptacion = "VIEJO", FechaIngresoPad = new DateOnly(2026, 1, 1) }, Guid.Empty);
        var h = Hist(db);
        await h.GuardarReferenciaAsync(new GuardarReferenciaRequest(null, saved!.Id, null, "NUEVO", Utc(2026, 11, 1), null));

        // La ficha se guarda con valores distintos (p.ej. una importacion): no debe pisar el espejo.
        await Pac(db).SaveAsync(Req(saved.Id, "901") with { CodigoAceptacion = "OTRO", FechaIngresoPad = new DateOnly(2020, 1, 1) }, Guid.Empty);

        var pac = await db.Pacientes.AsNoTracking().FirstAsync(x => x.Id == saved.Id);
        Assert.Equal("NUEVO", pac.CodigoAceptacion);
        Assert.Equal(new DateOnly(2026, 1, 1), pac.FechaIngresoPad);
        Assert.Equal(2, await db.PacienteReferencias.CountAsync(x => x.PacienteId == saved.Id));
        Assert.Equal(1, await db.PacienteIngresosPad.CountAsync(x => x.PacienteId == saved.Id));
    }
    [Fact]
    public async Task Un_ingreso_nuevo_se_enlaza_a_la_referencia_vigente_y_guarda_el_contrato_del_evento()
    {
        await using var db = NewCtx();
        var p = await NuevoPaciente(db);
        var h = Hist(db);
        var eps = Guid.NewGuid();
        await h.GuardarReferenciaAsync(new GuardarReferenciaRequest(null, p.Id, null, "A1", Utc(2026, 3, 1), null));
        var r2 = await h.GuardarReferenciaAsync(new GuardarReferenciaRequest(null, p.Id, null, "A2", Utc(2026, 9, 1), null, eps));

        var ing = await h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, true, null, new DateOnly(2026, 9, 2), null, null, null, null, null));

        var ings = await h.ListarIngresosAsync(p.Id);
        var x = Assert.Single(ings);
        Assert.Equal(ing, x.Id);
        Assert.Equal(r2, x.ReferenciaId);                 // la vigente (Fecha Comentan mas reciente)
        Assert.Equal(Utc(2026, 9, 1), x.ReferenciaFechaComentan);
        var refs = await h.ListarReferenciasAsync(p.Id);
        Assert.Equal(eps, refs.Single(r => r.Id == r2).ContratoAseguradoraId);
    }

    [Fact]
    public async Task No_se_puede_enlazar_un_ingreso_a_la_referencia_de_otro_paciente()
    {
        await using var db = NewCtx();
        var p = await NuevoPaciente(db);
        var otro = await NuevoPaciente(db);
        var h = Hist(db);
        var refOtro = await h.GuardarReferenciaAsync(new GuardarReferenciaRequest(null, otro.Id, null, "B1", Utc(2026, 9, 1), null));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            h.GuardarIngresoAsync(new GuardarIngresoPadRequest(null, p.Id, true, null, null, null, null, null, null, null, refOtro)));
    }
}
