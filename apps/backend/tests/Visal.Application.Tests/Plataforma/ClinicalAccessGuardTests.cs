using System.Security.Claims;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Plataforma;

/// <summary>
/// Capa 20 Ola 2 recortada (D4): orden del guard observacion -> relacion -> BTG vigente -> !ExigirRelacion ->
/// Requiere/Denegado; un BTG vencido no habilita; aislamiento. Tambien el gate PlataformaPermisos (el permiso de
/// solicitar acceso de emergencia es explicito para todos) y el contador de lecturas del auditor.
/// </summary>
public sealed class ClinicalAccessGuardTests
{
    private static (PlataformaTestKit Kit, Paciente Pac, Guid Uid) Montar(string? db = null, Guid? tenant = null, TenantRole rol = TenantRole.Advisor)
    {
        var uid = Guid.NewGuid();
        var kit = new PlataformaTestKit(tenant ?? PlataformaTestKit.TenantA, db ?? Guid.NewGuid().ToString(), uid);
        kit.PlatformUser(uid, "Enfermera");
        kit.Miembro(uid, rol);
        return (kit, kit.Paciente("900"), uid);
    }

    [Fact]
    public async Task Modo_observacion_permite_e_informa_sin_relacion()
    {
        var (kit, pac, uid) = Montar();
        await kit.Politicas.SaveAsync(PoliticaAccesoClinicoDto.Defaults with { ExigirRelacionAsistencial = true });
        var d = await kit.Guard.EvaluarAsync(uid, pac.Id, ObjetoClinicoTipo.HistoriaClinica);
        Assert.Equal(AccesoClinicoResultado.Permitido, d.Resultado);
        Assert.False(d.TieneRelacionAsistencial);
        Assert.Null(d.AccesoEmergenciaActivoId);
    }

    [Fact]
    public async Task Produccion_exigiendo_relacion_y_sin_relacion_requiere_acceso_de_emergencia()
    {
        var (kit, pac, uid) = Montar();
        await kit.PoliticaProduccionAsync();
        var d = await kit.Guard.EvaluarAsync(uid, pac.Id, ObjetoClinicoTipo.HistoriaClinica);
        Assert.Equal(AccesoClinicoResultado.RequiereAccesoEmergencia, d.Resultado);
        Assert.Equal(ClinicalAccessGuard.MensajeRequiere, d.Mensaje);
    }

    [Fact]
    public async Task Produccion_sin_exigir_relacion_permite()
    {
        var (kit, pac, uid) = Montar();
        await kit.PoliticaProduccionAsync(exigir: false);
        var d = await kit.Guard.EvaluarAsync(uid, pac.Id, ObjetoClinicoTipo.HistoriaClinica);
        Assert.Equal(AccesoClinicoResultado.Permitido, d.Resultado);
        Assert.False(d.TieneRelacionAsistencial);
    }

    [Fact]
    public async Task Con_acceso_de_emergencia_vigente_permite_y_devuelve_su_id()
    {
        var (kit, pac, uid) = Montar();
        await kit.PoliticaProduccionAsync();
        var a = await kit.Accesos.SolicitarAsync(new SolicitarAccesoEmergenciaCmd(pac.Id, null, AccesoEmergenciaMotivo.Interconsulta,
            "Interconsulta urgente pedida por el medico de turno"), true);
        var d = await kit.Guard.EvaluarAsync(uid, pac.Id, ObjetoClinicoTipo.HistoriaClinica);
        Assert.Equal(AccesoClinicoResultado.Permitido, d.Resultado);
        Assert.Equal(a.Id, d.AccesoEmergenciaActivoId);
        Assert.False(d.TieneRelacionAsistencial);
    }

    [Fact]
    public async Task Acceso_vencido_con_estado_activo_vuelve_a_requerir()
    {
        var (kit, pac, uid) = Montar();
        await kit.PoliticaProduccionAsync();
        kit.Acceso(uid, pac.Id, DateTimeOffset.UtcNow.AddSeconds(-1));   // Estado sigue Activo
        var d = await kit.Guard.EvaluarAsync(uid, pac.Id, ObjetoClinicoTipo.HistoriaClinica);
        Assert.Equal(AccesoClinicoResultado.RequiereAccesoEmergencia, d.Resultado);
        Assert.Null(d.AccesoEmergenciaActivoId);
    }

    [Fact]
    public async Task Break_the_glass_deshabilitado_deniega()
    {
        var (kit, pac, uid) = Montar();
        await kit.PoliticaProduccionAsync(btg: false);
        var d = await kit.Guard.EvaluarAsync(uid, pac.Id, ObjetoClinicoTipo.NotaMedica);
        Assert.Equal(AccesoClinicoResultado.Denegado, d.Resultado);
        Assert.Equal(ClinicalAccessGuard.MensajeDenegado, d.Mensaje);
    }

    [Fact]
    public async Task Owner_y_profesional_con_turno_permiten()
    {
        var db = Guid.NewGuid().ToString();
        var (kit, pac, _) = Montar(db);
        await kit.PoliticaProduccionAsync();
        var owner = kit.PlatformUser(); kit.Miembro(owner.Id, TenantRole.Owner);
        var d = await kit.Guard.EvaluarAsync(owner.Id, pac.Id, ObjetoClinicoTipo.HistoriaClinica);
        Assert.Equal(AccesoClinicoResultado.Permitido, d.Resultado);
        Assert.True(d.TieneRelacionAsistencial);

        var med = kit.PlatformUser(); var prof = kit.Profesional();
        kit.Miembro(med.Id, profesionalId: prof.Id);
        kit.Turno(pac.Id, prof.Id);
        Assert.Equal(AccesoClinicoResultado.Permitido, (await kit.Guard.EvaluarAsync(med.Id, pac.Id, ObjetoClinicoTipo.HistoriaClinica)).Resultado);
    }

    [Fact]
    public async Task Acceso_de_otro_tenant_no_cuenta()
    {
        var db = Guid.NewGuid().ToString();
        var (kitA, pac, uid) = Montar(db, PlataformaTestKit.TenantA);
        kitA.Acceso(uid, pac.Id, DateTimeOffset.UtcNow.AddHours(2));
        var kitB = new PlataformaTestKit(PlataformaTestKit.TenantB, db, uid);
        kitB.Miembro(uid);
        await kitB.PoliticaProduccionAsync();
        var d = await kitB.Guard.EvaluarAsync(uid, pac.Id, ObjetoClinicoTipo.HistoriaClinica);
        Assert.Equal(AccesoClinicoResultado.RequiereAccesoEmergencia, d.Resultado);
        Assert.Null(d.AccesoEmergenciaActivoId);
    }

    [Fact]
    public async Task Lectura_bajo_acceso_de_emergencia_suma_lecturas_registradas()
    {
        var (kit, pac, uid) = Montar();
        var a = kit.Acceso(uid, pac.Id, DateTimeOffset.UtcNow.AddHours(1));
        for (var i = 0; i < 2; i++)
        {
            await kit.Auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(pac.Id, ObjetoClinicoTipo.HistoriaClinica, Guid.NewGuid(), "HC-1", "/x",
                AccesoClinicoFinalidad.Emergencia, null, a.Id, null));
        }
        using var c = kit.Nuevo();
        Assert.Equal(2, c.AccesosEmergencia.Single(x => x.Id == a.Id).LecturasRegistradas);
        Assert.All(kit.Filas(), f => Assert.Equal(a.Id, f.AccesoEmergenciaId));
    }

    private static ClaimsPrincipal Usuario(params (string Tipo, string Valor)[] claims) =>
        new(new ClaimsIdentity(claims.Select(c => new Claim(c.Tipo, c.Valor)), "test"));

    [Fact]
    public void Permisos_solicitar_es_explicito_incluso_para_owner_y_superadmin()
    {
        var owner = PlataformaPermisos.Desde(Usuario(("tenant_role", "Owner")));
        Assert.True(owner.AccesosEmergenciaRevisar);
        Assert.False(owner.AccesoEmergenciaSolicitar);
        var super = PlataformaPermisos.Desde(Usuario(("platform_role", "SuperAdmin"), ("rol_nombre", "Administrador")));
        Assert.False(super.AccesoEmergenciaSolicitar);

        var ownerConPermiso = PlataformaPermisos.Desde(Usuario(("tenant_role", "Owner"), ("perms", "historias,historias.acceso_emergencia")));
        Assert.True(ownerConPermiso.AccesoEmergenciaSolicitar);
    }

    [Fact]
    public void Permisos_fail_closed_y_cada_seccion_por_su_permiso()
    {
        var nada = PlataformaPermisos.Desde(Usuario());
        Assert.False(nada.Plataforma);
        Assert.False(nada.AccesosEmergencia);

        var medico = PlataformaPermisos.Desde(Usuario(("tenant_role", "Advisor"), ("perms", "historias.acceso_emergencia")));
        Assert.True(medico.Plataforma);
        Assert.True(medico.AccesosEmergencia);
        Assert.True(medico.AccesoEmergenciaSolicitar);
        Assert.False(medico.AccesosEmergenciaRevisar);
        Assert.False(medico.AuditoriaLectura);

        var auditor = PlataformaPermisos.Desde(Usuario(("perms", "plataforma.accesos_emergencia.revisar")));
        Assert.True(auditor.AccesosEmergenciaRevisar);
        Assert.False(auditor.AccesoEmergenciaSolicitar);
        Assert.False(auditor.CfgAccesoClinico);
    }
}
