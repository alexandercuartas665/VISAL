using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Application.GobiernoClinico;
using Visal.Application.Hospitalizacion;
using Visal.Application.Tenancy;
using Visal.Application.Urgencias;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Domain.Hospitalizacion;
using Visal.Infrastructure.Persistence;
using Kit = Visal.Application.Tests.Urgencias.UrgenciasOperacionTestKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 Ola 3: servicios de hospitalizacion sobre el montaje de urgencias (8.1 y Capa 8 reales, EF InMemory). Una unidad
/// con dos habitaciones dobles (101 y 102) y una individual (103, con monitor), mas una camilla de contingencia.
/// </summary>
internal sealed class HospitalizacionOperacionKit
{
    public static readonly HospitalizacionPermisos Todo = new HospitalizacionPermisos(true, true, false, true, true, true, true, true, true, true, true, true, true,
        true, true, true, true, true, true, true, true) with { AltaMedica = true, Egresar = true, EgresoNoRetorno = true, CierreAdministrativo = true };
    public const string SchemaPlan = """
        {"children":[{"id":"s1","type":"section","label":"Valoracion","children":[
          {"id":"f1","type":"field","name":"riesgo_caidas","label":"Riesgo de caidas","fieldType":"select","required":true},
          {"id":"f2","type":"field","name":"riesgo_ulceras","label":"Riesgo de ulceras","fieldType":"select"},
          {"id":"f3","type":"field","name":"cuidados","label":"Cuidados","fieldType":"textarea","required":true}]}]}
        """;

    public Kit K { get; }
    public Sucursal Suc { get; }
    public HospitalizacionPolicyService Politicas { get; }
    public SolicitudIngresoService Solicitudes { get; }
    public HospitalizacionService Servicio { get; }
    public HospitalizacionTableroService Tablero { get; }
    public HospitalizacionEstanciaService Estancia { get; }
    public PlanCuidadoService Planes { get; }
    public InterconsultaService Interconsultas { get; }
    public PermisoSalidaService Permisos { get; }
    public HospitalizacionVencimientosService Vencimientos { get; }
    public TareaLimpiezaService Limpieza { get; }
    public ConteoFisicoService Conteo { get; }
    /// <summary>Ola 6: egreso con un gancho de salida y un aviso de alta falsos (nunca WhatsApp real).</summary>
    public EgresoHospitalarioService Egresos { get; }
    public List<EgresoHospitalarioDto> Salidas { get; } = [];
    public List<HospitalizacionAltaNotificacion> AvisosAlta { get; } = [];
    public bool GanchoFalla { get; set; }
    /// <summary>Urgencias con el gancho de la Capa 9 registrado, como en la aplicacion.</summary>
    public UrgenciasEpisodioService Urgencias { get; }
    public Guid Medico { get; }
    public Guid Enfermera { get; }
    public Guid Unidad { get; private set; }
    public Dictionary<string, Guid> Camas { get; } = [];

    private readonly MemoryCache _cache = new(new MemoryCacheOptions());

    private HospitalizacionOperacionKit(string db, Guid? tenantId)
    {
        K = new Kit(tenantId ?? Kit.TenantA, db);
        Suc = K.Sucursal();
        Medico = K.Profesional("MEDICO TRATANTE").Id;
        Enfermera = K.Profesional("ENFERMERA JEFE").Id;
        var audit = new AuditWriter(K.Db);
        var aprobacion = new AprobacionClinicaService(K.Factory, K.Tenant, new UsuarioTenantActual(K.Factory, K.Tenant),
            new AmbitoAprobacionRegistry(Array.Empty<AmbitoAprobacion>()), audit, K.Clock);
        Politicas = new HospitalizacionPolicyService(K.Factory, K.Tenant, _cache, audit, K.Clock, aprobacion,
            new UsuarioTenantActual(K.Factory, K.Tenant));
        var cierre = new SolicitudIngresoCierre(K.Tenant, audit, K.Clock, K.Episodios, K.Locations, K.Alertas);
        Urgencias = new UrgenciasEpisodioService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Ubicaciones, new Visal.Application.Tests.Common.InMemoryConsecutivoService(K.Tenant),
            K.Alertas, K.Politicas, cierreHooks: [cierre]);
        Solicitudes = new SolicitudIngresoService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Ubicaciones, K.Locations, K.Alertas, Politicas, Urgencias, cierre);
        Servicio = new HospitalizacionService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, Politicas);
        Tablero = new HospitalizacionTableroService(K.Factory, K.Clock, Politicas);
        Estancia = new HospitalizacionEstanciaService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Ubicaciones, K.Locations, K.Alertas, Politicas, Urgencias);
        Planes = new PlanCuidadoService(K.Factory, K.Tenant, audit, K.Clock, K.Alertas, Politicas);
        Interconsultas = new InterconsultaService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Alertas, Politicas);
        Egresos = new EgresoHospitalarioService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Locations, K.Alertas, Politicas,
            new AutorizacionTokenService(K.Factory, K.Tenant, audit, K.Clock), [new Gancho(this)], new Aviso(this), NullLogger<EgresoHospitalarioService>.Instance);
        Permisos = new PermisoSalidaService(K.Factory, K.Tenant, audit, K.Clock, K.Episodios, K.Ubicaciones, K.Locations, K.Alertas, Politicas, Egresos);
        Limpieza = new TareaLimpiezaService(K.Factory, K.Tenant, audit, K.Clock, K.Locations, K.Alertas, Politicas);
        Conteo = new ConteoFisicoService(K.Factory, K.Tenant, audit, K.Clock, K.Alertas, Politicas);
        Vencimientos = new HospitalizacionVencimientosService(K.Factory, K.Tenant, audit, K.Clock, K.Ubicaciones, K.Locations, K.Alertas, Politicas,
            NullLogger<HospitalizacionVencimientosService>.Instance);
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
        // Sin reporte diario: lo prueba la ola 6 encendiendolo; asi no cambia el conteo de las otras pruebas del vigilante.
        var p = new HospitalizacionPolicy { TenantId = h.K.Tenant.TenantId!.Value, SucursalId = h.Suc.Id, HabilitadoProduccion = true, ExigirPlanCuidadoParaRecibir = false,
            HoraReporteDiario = null };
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

    /// <summary>Paciente en su cama; con <paramref name="recibido"/>, ya recibido por enfermeria.</summary>
    public async Task<Guid> IngresadoAsync(string doc, string cama, LocationAislamiento? aislamiento = null, bool recibido = true, string? sexo = null)
    {
        var s = await PedirAsync(doc, aislamiento, sexo: sexo);
        var ep = await Solicitudes.IngresarAsync(CmdIngreso(s.Id, cama, aislamiento), Todo);
        if (!recibido) return ep;
        await Servicio.VerificarBrazaleteAsync(ep, Todo);
        await Servicio.RecibirAsync(new RecibirCmd(ep, Enfermera), Todo);
        return ep;
    }

    public void CambiarPolitica(Action<HospitalizacionPolicy> cambio)
    {
        Editar(db => cambio(db.HospitalizacionPolicies.Single()));
        _cache.Clear();
    }

    /// <summary>Camas aptas para aislamiento por contacto.</summary>
    public void DeContacto(params string[] camas) =>
        Editar(db => db.Locations.Where(l => camas.Contains(l.Codigo)).ToList().ForEach(l => l.AislamientoTipo = LocationAislamiento.Contacto));

    /// <summary>Historia del episodio, o con <paramref name="tipo"/> un documento de una historia suya.</summary>
    public Guid Historia(Guid episodio, string? tipo = null, bool cerrada = true)
    {
        Guid id = Guid.Empty;
        Editar(db =>
        {
            var (t, ahora) = (K.Tenant.TenantId!.Value, K.Clock.GetUtcNow());
            var form = db.FormDefinitions.FirstOrDefault(f => f.Codigo == "HC") ?? db.FormDefinitions.Add(new FormDefinition { TenantId = t, Codigo = "HC", Nombre = "Historia" }).Entity;
            var hc = new HistoriaClinica
            {
                TenantId = t, EpisodioId = episodio, PacienteId = db.Episodios.Single(e => e.Id == episodio).PacienteId, FormDefinitionId = form.Id, FechaApertura = ahora,
                Estado = cerrada ? HistoriaClinicaEstado.Cerrada : HistoriaClinicaEstado.Abierta, FechaCierre = cerrada ? ahora : null,
            };
            db.HistoriasClinicas.Add(hc);
            id = hc.Id;
            if (tipo is null) return;
            var doc = new HistoriaClinicaDocumento { TenantId = t, HistoriaClinicaId = hc.Id, FormDefinitionId = form.Id, Tipo = tipo, Estado = hc.Estado, FechaApertura = ahora, FechaCierre = hc.FechaCierre };
            db.HistoriaClinicaDocumentos.Add(doc);
            id = doc.Id;
        });
        return id;
    }

    public List<AlertaClinica> Alertas(string tipo, bool abiertas = true) =>
        Leer(db => db.AlertasClinicas.Where(a => a.Tipo == tipo && (a.Estado != AlertaEstado.Cerrada) == abiertas).ToList());

    public Task<HospitalizacionVencimientosResultado> VencerAsync() => Vencimientos.ProcesarUnidadAsync(Unidad);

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

    /// <summary>Ola 5: la cama queda en limpieza como si su paciente acabara de salir.</summary>
    public void EnLimpieza(params string[] camas) => Editar(db => db.Locations.Where(l => camas.Contains(l.Codigo)).ToList()
        .ForEach(l => (l.Estado, l.EstadoDesde) = (LocationEstado.Limpieza, K.Clock.GetUtcNow())));

    /// <summary>Otra persona en la sesion (la verificacion y la concurrencia lo necesitan).</summary>
    public void ComoUsuario(Guid usuario) => K.Tenant.UserId = usuario;

    // ---------- ola 6 ----------

    public AltaMedicaCmd CmdAlta(Guid episodio, EpisodioTipoEgreso tipo = EpisodioTipoEgreso.AltaMedica) =>
        new(episodio, Medico, null, tipo, tipo == EpisodioTipoEgreso.Traslado ? "Hospital Universitario" : null, "CA40", "Neumonia", "Mejorado",
            null, null, null, null, false, null, null, null, null, null, null, false, null, null);

    /// <summary>Lista de egreso activa de la sede: items "clave:etiqueta:obligatorio[:automatico]".</summary>
    public void Lista(int version, params string[] items) => Editar(db => db.EgresoChecklistVersiones.Add(new EgresoChecklistVersion
    {
        TenantId = K.Tenant.TenantId!.Value, SucursalId = Suc.Id, Version = version, Nombre = "Lista de egreso", Estado = ProtocoloEstado.Activo,
        VigenteDesde = K.Clock.GetUtcNow().AddDays(-1),
        ItemsJson = System.Text.Json.JsonSerializer.Serialize(items.Select(i => i.Split(':')).Select(p => new ChecklistItem(p[0], p[1], p[2] == "1", p.Length > 3 ? p[3] : null))),
    }));

    /// <summary>Alta, epicrisis vinculada y salida: el paciente sale por la puerta.</summary>
    public async Task<EgresoHospitalarioDto> EgresadoAsync(Guid episodio)
    {
        await Egresos.RegistrarAltaMedicaAsync(CmdAlta(episodio), Todo);
        await Egresos.VincularEpicrisisAsync(episodio, Historia(episodio, "EPICRISIS"), Todo);
        return await Egresos.RegistrarSalidaFisicaAsync(new SalidaFisicaCmd(episodio), Todo);
    }

    private sealed class Gancho(HospitalizacionOperacionKit h) : IHospitalizacionEgresoListener
    {
        public Task OnSalidaFisicaAsync(EgresoHospitalarioDto egreso, Guid episodioId, Guid sucursalId, CancellationToken ct)
        {
            h.Salidas.Add(egreso);
            return h.GanchoFalla ? throw new InvalidOperationException("gancho de prueba") : Task.CompletedTask;
        }
    }

    private sealed class Aviso(HospitalizacionOperacionKit h) : IHospitalizacionAltaNotifier
    {
        public Task NotificarAltaAsync(HospitalizacionAltaNotificacion aviso, CancellationToken ct = default)
        {
            h.AvisosAlta.Add(aviso);
            return Task.CompletedTask;
        }
    }
}
