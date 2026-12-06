using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Visal.Application.Common;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Tenancy;

/// <summary>
/// Capa 8 Ola 8B-1 (IMP-34, revision nivel4 N1-N4, Q1): codigo de segunda persona para una operacion. InMemory con el
/// query filter por tenant; la transaccion real y el rollback se prueban en Visal.Integration.Tests.
/// </summary>
public class AutorizacionOperacionTests
{
    private static readonly Guid TenantA = Guid.Parse("a1111111-1111-1111-1111-111111111111");
    private static readonly Guid TenantB = Guid.Parse("b2222222-2222-2222-2222-222222222222");
    private static readonly Guid Generador = Guid.Parse("c3333333-3333-3333-3333-333333333333");
    private static readonly Guid Consumidor = Guid.Parse("d4444444-4444-4444-4444-444444444444");
    private static readonly DateTimeOffset Ahora = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);
    private const string Negra = AutorizacionOperaciones.UrgenciasSaturacionNegra;
    private const string Override = AutorizacionOperaciones.UrgenciasOverrideTriaje;

    private sealed class Tenant : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }

    private sealed class Reloj(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Kit
    {
        public required DbContextOptions<VisalDbContext> Opts { get; init; }
        public required Tenant Tenant { get; init; }
        public required Reloj Reloj { get; init; }
        public required AutorizacionTokenService Svc { get; init; }

        public VisalDbContext Nuevo() => new(Opts, Tenant);

        public static Kit Para(Guid tenantId, string? store = null, Reloj? reloj = null)
        {
            var opts = new DbContextOptionsBuilder<VisalDbContext>()
                .UseInMemoryDatabase(store ?? Guid.NewGuid().ToString())
                .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            var tenant = new Tenant { TenantId = tenantId, UserId = Generador };
            var db = new VisalDbContext(opts, tenant);
            var r = reloj ?? new Reloj(Ahora);
            var svc = new AutorizacionTokenService(new TestDbContextFactory(db, tenant), tenant, new AuditWriter(db), r);
            return new Kit { Opts = opts, Tenant = tenant, Reloj = r, Svc = svc };
        }

        public Task<string> GenerarAsync(string tipo = Negra, Guid? actor = null) =>
            Svc.GenerarAsync("Aval de Direccion Medica", "DIRECTORA", actor ?? Generador, tipo, tienePermisoOperacion: true);

        public async Task<UsarTokenResult> ConsumirAsync(string codigo, string tipo = Negra, Guid? consumidor = null, Guid? referencia = null)
        {
            using var db = Nuevo();
            var r = await Svc.ConsumirParaOperacionAsync(db, codigo, tipo, referencia ?? Guid.NewGuid(), "Declaracion", consumidor ?? Consumidor, "MEDICO", default);
            if (r.Ok) await db.SaveChangesAsync();
            return r;
        }

        public AutorizacionToken Token(string codigo)
        {
            using var db = Nuevo();
            return db.AutorizacionTokens.AsNoTracking().Single(t => t.Codigo == codigo);
        }
    }

    [Fact]
    public async Task Generar_con_operacion_guarda_tipo_nombre_y_generador()
    {
        var k = Kit.Para(TenantA);
        k.Tenant.UserId = Guid.NewGuid();   // N1: el generador es el actor del comando, no el usuario del contexto

        var codigo = await k.GenerarAsync();

        var t = k.Token(codigo);
        Assert.Equal(Negra, t.OperacionTipo);
        Assert.Equal("Urgencias - Saturacion negra (Direccion Medica)", t.ConceptoNombre);
        Assert.Equal(Generador, t.CreatedBy);
        Assert.Null(t.OperacionRef);
        Assert.Equal(AutorizacionTokenEstado.Activo, t.Estado);
    }

    [Fact]
    public async Task Generar_con_operacion_sin_permiso_se_rechaza()
    {
        var k = Kit.Para(TenantA);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Svc.GenerarAsync("Aval", "X", Generador, Negra, tienePermisoOperacion: false));
        Assert.Contains("urgencias.autorizar_saturacion_negra", ex.Message);
        using var db = k.Nuevo();
        Assert.Empty(db.AutorizacionTokens);
    }

    [Fact]
    public async Task Generar_con_operacion_inexistente_se_rechaza()
    {
        var k = Kit.Para(TenantA);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            k.Svc.GenerarAsync("Aval", "X", Generador, "farmacia.doble_control", tienePermisoOperacion: true));
        Assert.Equal("La operacion para la que se pide el codigo no existe.", ex.Message);
    }

    [Fact]
    public async Task Generar_sin_operacion_queda_como_token_de_fecha()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.Svc.GenerarAsync("Fecha fuera de limite", "Autorizo la fecha", "COORD", Generador);
        var t = k.Token(codigo);
        Assert.Null(t.OperacionTipo);
        Assert.Equal("Fecha fuera de limite", t.ConceptoNombre);
        Assert.Equal(Generador, t.CreatedBy);
    }

    [Fact]
    public async Task Consumir_marca_el_uso_y_devuelve_el_generador()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.GenerarAsync();
        var referencia = Guid.NewGuid();

        var r = await k.ConsumirAsync(codigo, referencia: referencia);

        Assert.True(r.Ok, r.Mensaje);
        Assert.Equal(Generador, r.GeneradoPorUsuarioId);
        var t = k.Token(codigo);
        Assert.Equal(AutorizacionTokenEstado.Usado, t.Estado);
        Assert.Equal(Ahora, t.UsadoEn);
        Assert.Equal(Consumidor, t.UsadoPorUserId);
        Assert.Equal("MEDICO", t.UsadoPorNombre);
        Assert.Equal("Declaracion", t.MotivoUso);
        Assert.Equal(referencia, t.OperacionRef);
        Assert.Null(t.HistoriaClinicaId);
        using var db = k.Nuevo();
        var a = db.SuperAdminAuditLogs.AsNoTracking().Single(x => x.ActionName == "autorizacion-token.usar");
        Assert.Contains(referencia.ToString(), a.NewValue);
        Assert.DoesNotContain("Declaracion", a.NewValue);
    }

    [Fact]
    public async Task Consumir_vacio_y_no_encontrado()
    {
        var k = Kit.Para(TenantA);
        Assert.Equal("Ingresa el codigo de autorizacion.", (await k.ConsumirAsync("  ")).Mensaje);
        Assert.Equal("Codigo de autorizacion no encontrado.", (await k.ConsumirAsync("ZZZZZZ")).Mensaje);
    }

    [Fact]
    public async Task Consumir_dos_veces_rechaza_el_segundo_uso()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.GenerarAsync();
        Assert.True((await k.ConsumirAsync(codigo)).Ok);

        var r = await k.ConsumirAsync(codigo);

        Assert.False(r.Ok);
        Assert.Equal("Este codigo ya fue usado.", r.Mensaje);
    }

    [Fact]
    public async Task Consumir_vencido_se_rechaza()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.GenerarAsync();
        k.Reloj.Now = Ahora.AddMinutes(31);

        var r = await k.ConsumirAsync(codigo);

        Assert.Equal("El codigo esta vencido (vigencia de 30 minutos).", r.Mensaje);
        Assert.Equal(AutorizacionTokenEstado.Activo, k.Token(codigo).Estado);
    }

    [Fact]
    public async Task Consumir_para_otra_operacion_se_rechaza()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.GenerarAsync(Negra);

        var r = await k.ConsumirAsync(codigo, Override);

        Assert.Equal(AutorizacionTokenService.MsgOtraOperacion, r.Mensaje);
    }

    [Fact]
    public async Task Consumir_un_token_de_fecha_sin_tipo_se_rechaza()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.Svc.GenerarAsync(null, "Autorizo la fecha", "COORD", Generador);

        var r = await k.ConsumirAsync(codigo);

        Assert.Equal(AutorizacionTokenService.MsgOtraOperacion, r.Mensaje);
    }

    [Fact]
    public async Task Consumir_con_generador_desconocido_se_rechaza()
    {
        var k = Kit.Para(TenantA);
        using (var db = k.Nuevo())
        {
            db.AutorizacionTokens.Add(new AutorizacionToken
            {
                TenantId = TenantA, Codigo = "SNGEN2", Observacion = "Sembrado sin generador", ExpiresAt = Ahora.AddMinutes(30),
                OperacionTipo = Negra, CreatedBy = null,
            });
            db.SaveChanges();
        }

        var r = await k.ConsumirAsync("SNGEN2");

        Assert.Equal(AutorizacionTokenService.MsgGeneradorDesconocido, r.Mensaje);
    }

    [Fact]
    public async Task Quien_genero_el_codigo_no_puede_usarlo()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.GenerarAsync();

        var r = await k.ConsumirAsync(codigo, consumidor: Generador);

        Assert.Equal(AutorizacionTokenService.MsgMismoUsuario, r.Mensaje);
        Assert.Equal(AutorizacionTokenEstado.Activo, k.Token(codigo).Estado);
    }

    [Fact]
    public async Task Otro_tenant_no_encuentra_el_codigo()
    {
        var store = Guid.NewGuid().ToString();
        var a = Kit.Para(TenantA, store);
        var b = Kit.Para(TenantB, store);
        var codigo = await a.GenerarAsync();

        var r = await b.ConsumirAsync(codigo);

        Assert.Equal("Codigo de autorizacion no encontrado.", r.Mensaje);
        Assert.Equal(AutorizacionTokenEstado.Activo, a.Token(codigo).Estado);
    }

    [Fact]
    public async Task Token_con_operacion_no_sirve_para_autorizar_una_fecha()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.GenerarAsync();

        var r = await k.Svc.ValidarYMarcarUsoAsync(codigo, Guid.NewGuid(), null, "PROFESIONAL", Consumidor, "Fecha fuera de limite");

        Assert.False(r.Ok);
        Assert.Equal(AutorizacionTokenService.MsgOtraOperacion, r.Mensaje);
        Assert.Equal(AutorizacionTokenEstado.Activo, k.Token(codigo).Estado);
    }

    [Fact]
    public async Task Token_sin_operacion_sigue_autorizando_una_fecha()
    {
        var k = Kit.Para(TenantA);
        var codigo = await k.Svc.GenerarAsync(null, "Autorizo la fecha", "COORD", Generador);
        var hc = Guid.NewGuid();

        var r = await k.Svc.ValidarYMarcarUsoAsync(codigo, hc, null, "PROFESIONAL", Generador, "Fecha fuera de limite");

        Assert.True(r.Ok, r.Mensaje);   // el flujo de fecha no exige otra persona (comportamiento de hoy)
        var t = k.Token(codigo);
        Assert.Equal(AutorizacionTokenEstado.Usado, t.Estado);
        Assert.Equal(hc, t.HistoriaClinicaId);
    }

    [Fact]
    public async Task Listado_muestra_la_operacion()
    {
        var k = Kit.Para(TenantA);
        var conOp = await k.GenerarAsync(Override);
        var sinOp = await k.Svc.GenerarAsync(null, "Autorizo la fecha", "COORD", Generador);

        var filas = await k.Svc.ListarAsync();

        Assert.Equal("Urgencias - Cambio de nivel de triaje", filas.Single(f => f.Codigo == conOp).OperacionNombre);
        Assert.Equal(Override, filas.Single(f => f.Codigo == conOp).OperacionTipo);
        Assert.Null(filas.Single(f => f.Codigo == sinOp).OperacionNombre);
    }

    [Fact]
    public void Permitidas_solo_con_el_permiso_generador_explicito()
    {
        Assert.Empty(AutorizacionOperaciones.Permitidas(["urgencias", "urgencias.saturacion", "autorizaciones"]));
        var ops = AutorizacionOperaciones.Permitidas(["URGENCIAS.AUTORIZAR_CAMBIO_TRIAJE"]);
        Assert.Equal(Override, Assert.Single(ops).Clave);
    }
}
