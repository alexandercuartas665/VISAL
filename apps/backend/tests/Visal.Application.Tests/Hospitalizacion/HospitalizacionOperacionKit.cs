using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 3: servicios de hospitalizacion sobre el montaje de urgencias (8.1 y Capa 8 reales, EF InMemory). Una unidad
/// con dos habitaciones dobles (101 y 102) y una individual (103, con monitor), mas una camilla de contingencia.
/// </summary>
internal sealed class HospitalizacionOperacionKit
{
    public static readonly HospitalizacionPermisos Todo = new(true, true, false, true, true, true, true, true, true, true, true, true, true);

    public Kit K { get; }
    public Sucursal Suc { get; }
    public HospitalizacionPolicyService Politicas { get; }
    public SolicitudIngresoService Solicitudes { get; }
    public HospitalizacionService Servicio { get; }
    public HospitalizacionTableroService Tablero { get; }
    /// <summary>Urgencias con el gancho de la Capa 9 registrado, como en la aplicacion.</summary>
    public UrgenciasEpisodioService Urgencias { get; }
    public Guid Medico { get; }
    public Guid Enfermera { get; }
    public Guid Unidad { get; private set; }
    public Dictionary<string, Guid> Camas { get; } = [];

    private HospitalizacionOperacionKit(string db, Guid? tenantId)
    {
        K = new Kit(tenantId ?? Kit.TenantA, db);
        Suc = K.Sucursal();
        Medico = K.Profesional("MEDICO TRATANTE").Id;
        Enfermera = K.Profesional("ENFERMERA JEFE").Id;
        var audit = new AuditWriter(K.Db);
        var aprobacion = new AprobacionClinicaService(K.Factory, K.Tenant, new UsuarioTenantActual(K.Factory, K.Tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, K.Clock);
        Politicas = new HospitalizacionPolicyService(K.Factory, K.Tenant, new MemoryCache(new MemoryCacheOptions()), audit, K.Clock, aprobacion,
            new UsuarioTenantActual(K.Factory, K.Tenant));
        var cierre = new SolicitudIngresoCierre(K.Tenant, audit, K.Clock, K.Episodios, K.Locations, K.Alertas);
        Urgencias = new UrgenciasEpisodioService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Ubicaciones, new Visal.Application.Tests.Common.InMemoryConsecutivoService(K.Tenant),
            K.Alertas, K.Politicas, cierreHooks: [cierre]);
        Solicitudes = new SolicitudIngresoService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Ubicaciones, K.Locations, K.Alertas, Politicas, Urgencias, cierre);
        Servicio = new HospitalizacionService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, Politicas);
        Tablero = new HospitalizacionTableroService(K.Factory, K.Clock, Politicas);
    }

    public static async Task<HospitalizacionOperacionKit> CrearAsync(Action<HospitalizacionPolicy>? politica = null, string? db = null, Guid? tenantId = null)
    {
        var h = new HospitalizacionOperacionKit(db ?? Guid.NewGuid().ToString(), tenantId);
        var sede = await h.K.Locations.AsegurarSedeAsync(h.Suc.Id);
        h.Unidad = await h.NodoAsync(sede, LocationNivel.Unidad, "Piso 1", "HOS", LocationServicio.Hospitalizacion);
        foreach (var hab in new[] { "101", "102" })
        {
            var id = await h.NodoAsync(h.Unidad, LocationNivel.Habitacion, hab, "H" + hab);
            foreach (var letra in new[] { "A", "B" }) h.Camas[hab + letra] = await h.NodoAsync(id, LocationNivel.Cama, hab + letra, hab + letra);
        }
        var individual = await h.NodoAsync(h.Unidad, LocationNivel.Habitacion, "103", "H103");
        h.Camas["103"] = await h.NodoAsync(individual, LocationNivel.Cama, "103", "103", atributos: """{"tieneMonitor":true}""");
        h.Camas["CT1"] = await h.NodoAsync(h.Unidad, LocationNivel.Cama, "Camilla pasillo", "CT1", contingencia: true);

        using var ctx = h.K.Nuevo();
        // Sede ya habilitada: el flujo de aprobacion se prueba en HospitalizacionPolicyServiceTests.
        var p = new HospitalizacionPolicy { TenantId = h.K.Tenant.TenantId!.Value, SucursalId = h.Suc.Id, HabilitadoProduccion = true, ExigirPlanCuidadoParaRecibir = false };
        politica?.Invoke(p);
        ctx.HospitalizacionPolicies.Add(p);
        await ctx.SaveChangesAsync();
        return h;
    }

    private async Task<Guid> NodoAsync(Guid padre, LocationNivel nivel, string nombre, string codigo, LocationServicio? servicio = null, bool contingencia = false, string? atributos = null) =>
        (await K.Locations.GuardarAsync(new GuardarLocationCmd(null, padre, nivel, nombre, codigo, null, servicio, null, null, null, contingencia, 1, atributos))).Id;

    public CrearSolicitudCmd Cmd(Guid paciente, SolicitudOrigen origen = SolicitudOrigen.Programado, Guid? episodioOrigen = null,
        SolicitudPrioridad prioridad = SolicitudPrioridad.Normal, LocationAislamiento? aislamiento = null, bool monitoreo = false, string? referencia = null) =>
        new(paciente, Suc.Id, origen, episodioOrigen, referencia, prioridad, "Medicina Interna", Unidad, aislamiento, monitoreo, "Neumonia", "CA40", "Neumonia", Medico);

    public async Task<SolicitudIngresoDto> PedirAsync(string doc, LocationAislamiento? aislamiento = null, bool monitoreo = false, string? sexo = null)
    {
        var p = K.Paciente(doc);
        if (sexo is not null) Editar(db => db.Pacientes.Single(x => x.Id == p.Id).Sexo = sexo);
        return await Solicitudes.CrearAsync(Cmd(p.Id, aislamiento: aislamiento, monitoreo: monitoreo), Todo);
    }

    public Task<SolicitudIngresoDto> ReservarAsync(Guid solicitud, string cama, bool contingencia = false) =>
        Solicitudes.AsignarCamaAsync(new AsignarCamaCmd(solicitud, Camas[cama], null, contingencia), Todo);

    public IngresarCmd CmdIngreso(Guid solicitud, string? cama = null, LocationAislamiento? aislamiento = null) =>
        new(solicitud, cama is null ? null : Camas[cama], null, "Medicina Interna", Medico, null, "CA40", "Neumonia", aislamiento, null, false, false,
            null, null, null, null, null, null, null);

    /// <summary>Paciente atendido en urgencias, en un box, al que el medico decide hospitalizar.</summary>
    public async Task<(Guid Episodio, Guid Box, SolicitudIngresoDto Solicitud)> DesdeUrgenciasAsync(LocationAislamiento? aislamiento = null)
    {
        var (ep, box) = await EnAtencionUrgenciasAsync();
        var s = await Solicitudes.CrearAsync(Cmd(K.Episodio(ep).PacienteId, SolicitudOrigen.Urgencias, ep, SolicitudPrioridad.Prioritaria, aislamiento), Todo);
        return (ep, box, s);
    }

    public async Task<(Guid Episodio, Guid Box)> EnAtencionUrgenciasAsync()
    {
        var (u, b) = await K.UnidadAsync(Suc, boxes: 2);
        var protocolo = K.Protocolo(Suc.Id);
        var ep = await K.LlegadoAsync(Suc.Id, u);
        await K.TriarAsync(ep, protocolo, Enfermera);
        await K.Urgencias.UbicarAsync(new UbicarCmd(ep, b[0], null));
        await K.Urgencias.IniciarAtencionAsync(ep, Medico, true);
        return (ep, b[0]);
    }

    public void Editar(Action<VisalDbContext> cambio)
    {
        using var db = K.Nuevo();
        cambio(db);
        db.SaveChanges();
    }

    public T Leer<T>(Func<VisalDbContext, T> consulta)
    {
        using var db = K.Nuevo();
        return consulta(db);
    }

    public void Avanzar(TimeSpan cuanto) => K.Clock.Now += cuanto;

    public LocationEstado Estado(string cama) => K.Location(Camas[cama]).Estado;
}
