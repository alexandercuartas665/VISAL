using Visal.Application.Common.Auth;
using Visal.Application.Tenancy;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Visal.Infrastructure.Persistence;

/// <summary>
/// Siembra datos iniciales de desarrollo de forma idempotente: un Super Admin, un plan,
/// una agencia demo con su administrador y una suscripcion. Solo crea si la base esta vacia.
/// </summary>
public sealed class DatabaseSeeder
{
    public const string SuperAdminEmail = "admin@visal.travels";
    public const string SuperAdminPassword = "Admin123*";
    public const string TenantAdminEmail = "demo-admin@visal.travels";
    public const string TenantAdminPassword = "Demo123*";

    private readonly VisalDbContext _db;
    private readonly IPasswordHasher _hasher;
    private readonly ILogger<DatabaseSeeder> _logger;

    public DatabaseSeeder(VisalDbContext db, IPasswordHasher hasher, ILogger<DatabaseSeeder> logger)
    {
        _db = db;
        _hasher = hasher;
        _logger = logger;
    }

    public async Task SeedAsync(CancellationToken cancellationToken = default)
    {
        if (await _db.PlatformUsers.IgnoreQueryFilters().AnyAsync(cancellationToken))
        {
            return;
        }

        var superAdmin = new PlatformUser
        {
            Email = SuperAdminEmail,
            EmailVerified = true,
            DisplayName = "Super Admin",
            Status = PlatformUserStatus.Active,
            PlatformRole = PlatformRole.SuperAdmin,
            PasswordHash = _hasher.Hash(SuperAdminPassword)
        };

        var plan = new SaasPlan
        {
            Name = "Plan Inicial",
            Description = "Plan de arranque para agencias pequenas.",
            MonthlyPrice = 99000m,
            YearlyPrice = 990000m,
            Currency = "COP",
            IsActive = true,
            Limits =
            [
                new SaasPlanLimit { LimitKey = "max_users", LimitValue = 10, LimitUnit = "users", EnforcementMode = LimitEnforcementMode.Hard },
                new SaasPlanLimit { LimitKey = "max_whatsapp_lines", LimitValue = 2, LimitUnit = "lines", EnforcementMode = LimitEnforcementMode.Hard },
                new SaasPlanLimit { LimitKey = "max_ai_tokens_monthly", LimitValue = 100000, LimitUnit = "tokens", EnforcementMode = LimitEnforcementMode.Soft }
            ]
        };

        var tenant = new Tenant
        {
            Name = "Agencia Demo",
            LegalName = "Agencia Demo SAS",
            TaxId = "900123456-7",
            Country = "CO",
            Currency = "COP",
            Status = TenantStatus.Active,
            Kind = TenantKind.Demo
        };

        var tenantAdmin = new PlatformUser
        {
            Email = TenantAdminEmail,
            EmailVerified = true,
            DisplayName = "Administrador Agencia Demo",
            Status = PlatformUserStatus.Active,
            PasswordHash = _hasher.Hash(TenantAdminPassword)
        };

        _db.PlatformUsers.AddRange(superAdmin, tenantAdmin);
        _db.SaasPlans.Add(plan);
        _db.Tenants.Add(tenant);

        _db.TenantSubscriptions.Add(new TenantSubscription
        {
            TenantId = tenant.Id,
            PlanId = plan.Id,
            Status = SubscriptionStatus.Active,
            BillingFrequency = BillingFrequency.Monthly,
            StartsAt = DateTimeOffset.UtcNow,
            CurrentPeriodEndsAt = DateTimeOffset.UtcNow.AddMonths(1)
        });

        _db.TenantUsers.Add(new TenantUser
        {
            TenantId = tenant.Id,
            PlatformUserId = tenantAdmin.Id,
            Email = TenantAdminEmail,
            TenantRole = TenantRole.Owner,
            Status = PlatformUserStatus.Active
        });

        _db.TenantConfigurations.AddRange(
            new TenantConfiguration { TenantId = tenant.Id, ConfigKey = "tono", ConfigValue = "cordial" },
            new TenantConfiguration { TenantId = tenant.Id, ConfigKey = "horario", ConfigValue = "8-18" });

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogWarning(
            "Seed inicial creado. Super Admin: {SuperAdmin} / {SuperPass}. Admin agencia: {TenantAdmin} / {TenantPass}",
            SuperAdminEmail, SuperAdminPassword, TenantAdminEmail, TenantAdminPassword);
    }

    // Recursos de ejemplo (imagenes) de la galeria de plantillas para la agencia demo. Idempotente:
    // solo registra si la agencia aun no tiene recursos. Se llama en cada arranque de Desarrollo.
    public async Task EnsureDemoTemplateAssetsAsync(CancellationToken cancellationToken = default)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
        if (tenant is null) { return; }

        if (await _db.TemplateAssets.IgnoreQueryFilters().AnyAsync(a => a.TenantId == tenant.Id, cancellationToken))
        {
            return;
        }

        (string name, string file)[] assets =
        {
            ("Logo agencia", "demo-logo.svg"),
            ("Hotel (foto)", "demo-hotel.svg"),
            ("Avianca (aerolinea)", "demo-avianca.svg"),
            ("Icono Vuelos", "demo-icon-vuelo.svg"),
            ("Icono Traslados", "demo-icon-traslado.svg"),
            ("Icono Hotel", "demo-icon-hotel.svg"),
            ("Icono Asistencia", "demo-icon-salud.svg")
        };
        foreach (var (name, file) in assets)
        {
            _db.TemplateAssets.Add(new TemplateAsset
            {
                TenantId = tenant.Id,
                FileName = name,
                Url = $"/uploads/templates/{file}",
                MimeType = "image/svg+xml",
                SizeBytes = 600
            });
        }
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Recursos demo de la galeria de plantillas registrados ({Count}).", assets.Length);
    }

    // Permisos que el seeder de desarrollo nunca marca solo: se conceden a mano en /cfg-roles.
    public const string PermisoAccesoEmergencia = "historias.acceso_emergencia";
    public static readonly IReadOnlySet<string> PermisosSinAutoAsignarAdministrador =
        new HashSet<string>(StringComparer.Ordinal) { "atencion.saltar-orden", PermisoAccesoEmergencia };

    // Garantiza que cada tenant tenga un rol "Administrador" con TODOS los permisos de TODOS
    // los modulos del catalogo, y lo asigna a los TenantUsers que sean Owner (o no tengan rol).
    // Tambien marca como global a los usuarios admin@visal.travels y demo-admin@visal.travels.
    // Idempotente: se ejecuta en cada arranque de desarrollo sin duplicar datos.
    public async Task EnsureAdministradorRolAsync(CancellationToken cancellationToken = default)
    {
        var tenants = await _db.Tenants.IgnoreQueryFilters().ToListAsync(cancellationToken);
        foreach (var tenant in tenants)
        {
            // 1) Asegurar rol "Administrador" para el tenant.
            var rol = await _db.Roles.IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.TenantId == tenant.Id && r.Nombre == "Administrador", cancellationToken);
            if (rol is null)
            {
                rol = new Rol
                {
                    TenantId = tenant.Id,
                    Nombre = "Administrador",
                    Descripcion = "Acceso total a todos los modulos del sistema.",
                    Activo = true
                };
                _db.Roles.Add(rol);
                await _db.SaveChangesAsync(cancellationToken);
            }

            // 2) Sincronizar permisos: borrar y reinsertar con todo en true.
            // Excepcion: "atencion.saltar-orden" NO se marca por default en
            // Administrador — es un escape de politica clinica que debe
            // habilitarse explicitamente en /config/roles. Sin esto, cualquier
            // rol admin del tenant sorteaba el orden secuencial de sesiones.
            // IMP-89 (Capa 20 Ola 2): "historias.acceso_emergencia" tampoco; el acceso de
            // emergencia es explicito para todos (incluido el Administrador).
            var permisosSinAutoAsignar = PermisosSinAutoAsignarAdministrador;
            var existentes = await _db.RolPermisos.IgnoreQueryFilters()
                .Where(p => p.RolId == rol.Id).ToListAsync(cancellationToken);
            _db.RolPermisos.RemoveRange(existentes);
            foreach (var modulo in ModuloCatalogo.Todos)
            {
                if (permisosSinAutoAsignar.Contains(modulo.Key)) { continue; }
                _db.RolPermisos.Add(new RolPermiso
                {
                    TenantId = tenant.Id,
                    RolId = rol.Id,
                    Modulo = modulo.Key,
                    Ver = true, Crear = true, Editar = true, Eliminar = true
                });
            }
            await _db.SaveChangesAsync(cancellationToken);

            // 3) Asignar el rol a los TenantUsers Owner o sin rol del tenant.
            var users = await _db.TenantUsers.IgnoreQueryFilters()
                .Where(tu => tu.TenantId == tenant.Id)
                .ToListAsync(cancellationToken);
            foreach (var u in users)
            {
                if (u.RolId is null || u.TenantRole == TenantRole.Owner)
                {
                    u.RolId = rol.Id;
                }
            }
            await _db.SaveChangesAsync(cancellationToken);
        }

        // 4) Marcar admin@visal.travels y demo-admin@visal.travels como globales y asignarles cedula demo.
        var globales = await _db.PlatformUsers.IgnoreQueryFilters()
            .Where(u => u.Email == SuperAdminEmail || u.Email == TenantAdminEmail)
            .ToListAsync(cancellationToken);
        foreach (var u in globales)
        {
            u.EsGlobal = true;
            // La cedula 13069774 pertenece a JESUS ALBERTO TORO (owner real de Visal IPS RT)
            // y se carga via EnsureVisalRealUsersAsync. Si demo-admin la tenia, liberarla.
            if (u.Email == TenantAdminEmail && u.Documento == "13069774")
            {
                u.Documento = null;
            }
        }
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Rol 'Administrador' garantizado con todos los permisos en {N} tenant(s).", tenants.Count);
    }

    // Capa 8 Ola 8 (U4, decision del USUARIO 2026-12-05): cuenta de prueba e2e SOLO en la base de desarrollo de
    // urgencias. Rol minimo "E2E Minimo" con un unico permiso sin datos de pacientes (capacitaciones): sin permisos de
    // Urgencias. Un rol sin ningun permiso no sirve para la prueba: no abre ningun modulo (IMP-99 H-HB-1, fail-closed).
    // Solo crea (idempotente): si la cuenta o el rol ya existen no los toca, asi el USUARIO puede ampliar el rol en
    // /config/roles para otras pruebas sin que el arranque lo revierta. La clave vive aqui y no se escribe en el log.
    public const string E2EBaseDatos = "visal_urg_dev";
    public const string E2EEmail = "e2e@visal.local";
    public const string E2ERol = "E2E Minimo";
    public const string E2EPermiso = "capacitaciones";
    public const string E2ESede = "SCL";
    internal const string E2EPassword = "E2e-PGOagKMnCDG9Q2cXjHG7-9x";

    // Capa 9 (decision 19, USUARIO 2026-12-16): una cuenta por rol para recorrer Hospitalizacion, con los permisos del doc 3
    // seccion 15. Misma guarda de base, misma clave y mismo trato (solo crea) que la cuenta e2e.
    public sealed record CuentaE2E(string Email, string Nombre, string Rol, string Descripcion, string[] Permisos);

    public static readonly CuentaE2E[] CuentasHospitalizacion =
    [
        new("e2e.camas@visal.local", "E2E Gestion de camas", "E2E Gestion de Camas", DescripcionRolHospitalizacion,
            ["hospitalizacion", "hospitalizacion.solicitar", "hospitalizacion.asignar_cama", "hospitalizacion.trasladar", "hospitalizacion.conteo_fisico",
             "hospitalizacion.alertas", "ubicaciones.operar", "ubicaciones.bloquear"]),
        new("e2e.enfermeria@visal.local", "E2E Enfermeria hospitalizacion", "E2E Enfermeria Hospitalizacion", DescripcionRolHospitalizacion,
            ["hospitalizacion", "hospitalizacion.ingresar", "hospitalizacion.plan_cuidado", "hospitalizacion.permiso_salida", "hospitalizacion.egresar",
             "hospitalizacion.conteo_fisico", "hospitalizacion.codigos", "hospitalizacion.alertas", "ubicaciones.operar", "historias", "notas"]),
        new("e2e.medico@visal.local", "E2E Medico hospitalario", "E2E Medico Hospitalario", DescripcionRolHospitalizacion,
            ["hospitalizacion", "hospitalizacion.solicitar", "hospitalizacion.trasladar", "hospitalizacion.cambiar_tratante", "hospitalizacion.interconsulta",
             "hospitalizacion.interconsulta.responder", "hospitalizacion.permiso_salida", "hospitalizacion.alta_medica", "hospitalizacion.egreso_no_retorno",
             "hospitalizacion.codigos", "hospitalizacion.alertas", "historias", "notas", "ordenes"]),
        new("e2e.servicios@visal.local", "E2E Servicios generales", "E2E Servicios Generales", DescripcionRolHospitalizacion,
            ["hospitalizacion.limpieza"]),
        // Todos los de hospitalizacion menos aprobar la politica: quien configura no aprueba.
        new("e2e.coordinacion@visal.local", "E2E Coordinacion medica", "E2E Coordinador Hospitalizacion", DescripcionRolHospitalizacion,
            [.. ModuloCatalogo.Todos.Select(m => m.Key).Where(k => k == "hospitalizacion" || k.StartsWith("hospitalizacion.", StringComparison.Ordinal)
                    || k.StartsWith("ubicaciones.", StringComparison.Ordinal)).Where(k => k != "hospitalizacion.policy_aprobar"),
             "cfg-hospitalizacion", "episodios.reabrir"]),
    ];

    /// <summary>
    /// Roles aparte para quien trabaja en Urgencias y Hospitalizacion (USUARIO, 2026-12-17: uno de medicos y otro de
    /// enfermeria). Son el modelo de los que el administrador creara en produccion. Un usuario tiene un solo rol, asi que
    /// conservan lo del rol "Atencion" (profesionales). Traen la operacion diaria; no configuran, no aprueban, no autorizan
    /// como segunda persona ni ven casos sensibles o indicadores.
    /// </summary>
    public const string RolMedicoHospitalario = "Medico Urgencias y Hospitalizacion";
    public const string RolEnfermeriaHospitalaria = "Enfermeria Urgencias y Hospitalizacion";

    public static readonly string[] PermisosRolMedicoHospitalario =
    [
        "profesionales",
        "urgencias", "urgencias.triaje", "urgencias.atender", "urgencias.codigos", "urgencias.cerrar", "urgencias.alertas",
        "hospitalizacion", "hospitalizacion.solicitar", "hospitalizacion.trasladar", "hospitalizacion.cambiar_tratante",
        "hospitalizacion.interconsulta", "hospitalizacion.interconsulta.responder", "hospitalizacion.permiso_salida", "hospitalizacion.alta_medica",
        // USUARIO 2026-12-17 (veredicto ola 6): el no retorno lo registran medico y coordinacion.
        "hospitalizacion.egreso_no_retorno",
        "hospitalizacion.codigos", "hospitalizacion.alertas", "historias", "notas", "ordenes",
    ];

    public static readonly string[] PermisosRolEnfermeriaHospitalaria =
    [
        "profesionales",
        "urgencias", "urgencias.admitir", "urgencias.triaje", "urgencias.ubicar", "urgencias.codigos", "urgencias.alertas",
        "hospitalizacion", "hospitalizacion.ingresar", "hospitalizacion.plan_cuidado", "hospitalizacion.permiso_salida", "hospitalizacion.egresar",
        "hospitalizacion.conteo_fisico", "hospitalizacion.codigos", "hospitalizacion.alertas", "ubicaciones.operar", "historias", "notas",
    ];

    private const string DescripcionRolHospitalizacion = "Cuenta de prueba e2e de Hospitalizacion (solo desarrollo).";

    /// <summary>
    /// IMP-139: bases extra (separadas por coma) donde tambien se crean las cuentas e2e. Solo la lee el arranque de
    /// Development (Program.cs). Sin la variable, solo <see cref="E2EBaseDatos"/>.
    /// </summary>
    public const string E2EBasesExtraVariable = "VISAL_E2E_BASES";

    /// <summary>Regla pura: la base es la de urgencias o esta en la lista extra.</summary>
    public static bool EsBaseE2E(string? baseDatos, string? basesExtra)
    {
        if (string.IsNullOrWhiteSpace(baseDatos)) { return false; }
        if (string.Equals(baseDatos, E2EBaseDatos, StringComparison.Ordinal)) { return true; }
        return (basesExtra ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(b => string.Equals(b, baseDatos, StringComparison.Ordinal));
    }

    /// <summary>Crea las cuentas e2e si <paramref name="baseDatos"/> es <see cref="E2EBaseDatos"/> o esta en
    /// <see cref="E2EBasesExtraVariable"/>; en cualquier otra base no hace nada.</summary>
    public async Task EnsureCuentaE2EAsync(string? baseDatos, CancellationToken cancellationToken = default)
    {
        if (!EsBaseE2E(baseDatos, Environment.GetEnvironmentVariable(E2EBasesExtraVariable))) { return; }
        var tenant = await _db.Tenants.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
        if (tenant is null) { return; }
        var sede = await _db.Sucursales.IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.TenantId == tenant.Id && s.Codigo == E2ESede && s.Activo, cancellationToken);
        if (sede is null) { return; }

        await CrearCuentaE2EAsync(tenant.Id, sede.Id, new CuentaE2E(E2EEmail, "E2E Prueba (sin permisos de urgencias)", E2ERol,
            "Cuenta de prueba e2e (solo desarrollo). Sin permisos de Urgencias.", [E2EPermiso]), cancellationToken);
        foreach (var cuenta in CuentasHospitalizacion)
            await CrearCuentaE2EAsync(tenant.Id, sede.Id, cuenta, cancellationToken);
        const string descripcion = "Modelo del rol aparte para Urgencias y Hospitalizacion (solo desarrollo).";
        await RolE2EAsync(tenant.Id, RolMedicoHospitalario, descripcion, PermisosRolMedicoHospitalario, cancellationToken);
        await RolE2EAsync(tenant.Id, RolEnfermeriaHospitalaria, descripcion, PermisosRolEnfermeriaHospitalaria, cancellationToken);
    }

    /// <summary>Crea el rol si no existe; si ya existe no lo toca.</summary>
    private async Task<Rol> RolE2EAsync(Guid tenantId, string nombre, string descripcion, string[] permisos, CancellationToken cancellationToken)
    {
        if (await _db.Roles.IgnoreQueryFilters().FirstOrDefaultAsync(r => r.TenantId == tenantId && r.Nombre == nombre, cancellationToken) is { } ya) { return ya; }
        var rol = new Rol { TenantId = tenantId, Nombre = nombre, Descripcion = descripcion, Activo = true };
        _db.Roles.Add(rol);
        foreach (var permiso in permisos)
            _db.RolPermisos.Add(new RolPermiso { TenantId = tenantId, RolId = rol.Id, Modulo = permiso, Ver = true });
        await _db.SaveChangesAsync(cancellationToken);
        return rol;
    }

    private async Task CrearCuentaE2EAsync(Guid tenantId, Guid sedeId, CuentaE2E cuenta, CancellationToken cancellationToken)
    {
        var rol = await RolE2EAsync(tenantId, cuenta.Rol, cuenta.Descripcion, cuenta.Permisos, cancellationToken);

        if (await _db.PlatformUsers.IgnoreQueryFilters().AnyAsync(p => p.Email == cuenta.Email, cancellationToken)) { return; }
        var pu = new PlatformUser
        {
            Email = cuenta.Email,
            DisplayName = cuenta.Nombre,
            EmailVerified = true,
            AuthProvider = "local",
            PasswordHash = _hasher.Hash(E2EPassword),
            Status = PlatformUserStatus.Active,
            EsGlobal = false
        };
        _db.PlatformUsers.Add(pu);
        var tu = new TenantUser
        {
            TenantId = tenantId,
            PlatformUserId = pu.Id,
            Email = cuenta.Email,
            TenantRole = TenantRole.Advisor,
            Status = PlatformUserStatus.Active,
            RolId = rol.Id
        };
        _db.TenantUsers.Add(tu);
        _db.TenantUserSucursales.Add(new TenantUserSucursal { TenantId = tenantId, TenantUserId = tu.Id, SucursalId = sedeId });
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Cuenta e2e de desarrollo creada en {Base} (rol {Rol}, sede {Sede}).", E2EBaseDatos, cuenta.Rol, E2ESede);
    }

    // Asegura las sedes principales de Visal IPS RT (IBAGUE, NARIÑO, PASTO, POPAYAN, SANTIAGO DE CALI)
    // en el tenant demo. Desactiva las sedes legacy S001 "Sede Cali" y S002 "Sede Bogota" si existen
    // con esos nombres. Idempotente: solo agrega las que faltan, no toca otras sedes del cliente.
    public async Task EnsureSedesVisalAsync(CancellationToken cancellationToken = default)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
        if (tenant is null) { return; }

        // Desactivar sedes legacy del seed inicial.
        var legacy = await _db.Sucursales.IgnoreQueryFilters()
            .Where(s => s.TenantId == tenant.Id && (
                (s.Codigo == "S001" && s.Nombre == "Sede Cali") ||
                (s.Codigo == "S002" && s.Nombre == "Sede Bogota")))
            .ToListAsync(cancellationToken);
        foreach (var s in legacy) { s.Activo = false; }

        (string codigo, string nombre, string ciudad)[] visalSedes =
        {
            ("IBA", "IBAGUE", "IBAGUE"),
            ("NAR", "NARIÑO", "PASTO"),
            ("PAS", "PASTO", "PASTO"),
            ("POP", "POPAYAN", "POPAYAN"),
            ("SCL", "SANTIAGO DE CALI", "SANTIAGO DE CALI")
        };
        foreach (var (codigo, nombre, ciudad) in visalSedes)
        {
            var existente = await _db.Sucursales.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.TenantId == tenant.Id && s.Codigo == codigo, cancellationToken);
            if (existente is null)
            {
                _db.Sucursales.Add(new Sucursal
                {
                    TenantId = tenant.Id,
                    Codigo = codigo,
                    Nombre = nombre,
                    Ciudad = ciudad,
                    Activo = true
                });
            }
            else if (!existente.Activo)
            {
                existente.Activo = true;
                existente.Nombre = nombre;
                existente.Ciudad = ciudad;
            }
        }
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Sedes Visal IPS aseguradas en el tenant demo ({N}).", visalSedes.Length);
    }

    // Carga los usuarios reales del archivo maestro de Visal IPS RT con rol "Coordinador"
    // (V/C/E sobre todos los modulos) y acceso a TODAS las sedes activas. Idempotente:
    // identifica usuarios por cedula y los omite si ya existen. Clave inicial = cedula.
    public async Task EnsureVisalRealUsersAsync(CancellationToken cancellationToken = default)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
        if (tenant is null) { return; }

        // 1) Rol "Coordinador" con V/C/E (sin eliminar) en todos los modulos.
        var coord = await _db.Roles.IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => r.TenantId == tenant.Id && r.Nombre == "Coordinador", cancellationToken);
        if (coord is null)
        {
            coord = new Rol
            {
                TenantId = tenant.Id,
                Nombre = "Coordinador",
                Descripcion = "Coordinador de operacion clinica. V/C/E en todos los modulos.",
                Activo = true
            };
            _db.Roles.Add(coord);
            await _db.SaveChangesAsync(cancellationToken);
        }

        var existentes = await _db.RolPermisos.IgnoreQueryFilters()
            .Where(p => p.RolId == coord.Id).ToListAsync(cancellationToken);
        _db.RolPermisos.RemoveRange(existentes);
        foreach (var modulo in ModuloCatalogo.Todos)
        {
            // IMP-89: el acceso de emergencia (break-the-glass) nunca se concede por seed.
            if (modulo.Key == PermisoAccesoEmergencia) { continue; }
            _db.RolPermisos.Add(new RolPermiso
            {
                TenantId = tenant.Id,
                RolId = coord.Id,
                Modulo = modulo.Key,
                Ver = true, Crear = true, Editar = true, Eliminar = false
            });
        }
        await _db.SaveChangesAsync(cancellationToken);

        // 2) Sedes activas del tenant (se asignaran TODAS a cada usuario).
        var sedes = await _db.Sucursales.IgnoreQueryFilters()
            .Where(s => s.TenantId == tenant.Id && s.Activo)
            .ToListAsync(cancellationToken);

        // 3) Lista maestra: (nombre, cedula, email, usuario).
        (string nombre, string cedula, string? email, string usuario)[] usuarios =
        {
            ("ANA MATILDE TORO ANDRADE", "59177247", "visalrtsas@gmail.com", "ANA.TORO"),
            ("ANDRES EDUARDO BRAVO VELASQUEZ", "1085257309", "acuartas@bitcode.com.co", "ANDRES.BRAVO"),
            ("Angela Maria Lopez Benavides", "1086133424", "homecarevisalrtsas.pasto@gmail.com", "ANGELA.LOPEZ"),
            ("CAROLINA ROMERO CHAPARRO", "1022969566", "visalequiposmedicos@gmail.com", "CAROLINA.CHAPARRO"),
            ("CHRISTIAN LINARES GOMEZ", "1130636792", "usuario@visal.com.co", "CHRISTIAN.GOMEZ"),
            ("CLON JESUS ALBERTO TORO", "C80001976", null, "CLON.JESUS.TORO"),
            ("CLON VALERIA URIBE RESTREPO", "C1002924632", "CamiloTDH24@gmail.com", "CLON.VALERIA.RESTREPO"),
            ("DANIELA LOPEZ", "1059915437", "autorizaciones.visalrt@gmail.com", "DANIELA.LOPEZ"),
            ("DAYANA ROSERO", "1085335046", "homecarevisalrtsas.pasto@gmail.com", "DAYANA.ROSERO"),
            ("FERNANDA ZAMBRANO", "1086137278", "correo@visal.com.co", "FERNANDA.ZAMBRANO"),
            ("JESUS ALBERTO TORO", "13069774", "talentohumano@visalrtsas.com.co", "JESUS.TORO"),
            ("LILIANA TORO", "1023003747", "visaltesoreria@gmail.com", "LILIANA.TORO"),
            ("LUISA TORO", "1006009064", "homecare.visalrtsas@gmail.com", "LUISA.TORO"),
            ("MAIRA ALEJANDRA USCATEGUI", "1085291717", "terapiasvisalpasto@gmail.com", "MAIRA.USCATEGUI"),
            ("MARIO SEBASTIAN RUBIO TORO", "1031171951", "visalrtsas@gmail.com", "MARIO.RUBIO"),
            ("MARTHA ORTIZ", "59835952", "coordinacionpad.visalrt@gmail.com", "MARTHA.ORTIZ"),
            ("MERLIN MOSQUERA", "1105368044", "terapiasvisalrt2@gmail.com", "MERLIN.MOSQUERA"),
            ("MONICA GUERRERO", "1086133758", "insumovisalpasto@gmail.com", "MONICA.GUERRERO"),
            ("NATALY ARTEGA", "1085921101", "atencionalusuario.visalrt@gmail.com", "NATALY.ARTEGA"),
            ("NATHALIA MAZO", "1005867637", "gestionpositivavisalcali@gmail.com", "NATHALIA.MAZO"),
            ("NATHALIA ISABEL CAICEDO ROJAS", "1086133791", "correo@visal.com.co", "NATHALIA.CAICEDO"),
            ("NORVI ORLANDI MUÑOZ CORDOBA", "1085662574", "homecarevisalrt.popayan@gmail.com", "NORVI.MUNOZ"),
            ("PAOLA ANDREA BURGOS MENESES", "1125180774", "correo@visal.com.co", "PAOLA.BURGOS"),
            ("VALERIA URIBE RESTREPO", "1109661916", "valeriauribecbo@gmail.com", "VALERIA.RESTREPO"),
            ("VICKY MUÑOZ", "1088970257", "fact.visalrtsas@gmail.com", "VICKY.MUNOZ"),
            ("Yenifer Astrid Burbano Erazo", "1085315888", "asignacion.visal.arl.pasto@gmail.com", "YENIFER.BURBANO"),
            ("YESSICA GUERRERO", "1088976322", "enfvisrt@outlook.com", "YESSICA.GUERRERO")
        };

        // Set de emails ya en BD para evitar colisiones (constraint unique).
        var emailsEnBd = (await _db.PlatformUsers.IgnoreQueryFilters()
            .Select(p => p.Email).ToListAsync(cancellationToken))
            .Select(e => e.ToLowerInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        int agregados = 0;
        foreach (var (nombre, cedula, emailRaw, usuario) in usuarios)
        {
            // Idempotencia: si ya existe por cedula, saltar.
            var existePorDoc = await _db.PlatformUsers.IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.Documento == cedula, cancellationToken);
            if (existePorDoc is not null) { continue; }

            // Resolver email evitando colisiones.
            var emailLower = (emailRaw ?? "").Trim().ToLowerInvariant();
            string email;
            if (string.IsNullOrEmpty(emailLower) || emailsEnBd.Contains(emailLower))
            {
                var slug = usuario.ToLowerInvariant().Trim('.').Replace(' ', '.');
                email = $"{slug}@visal.local";
                int n = 1;
                var baseEmail = email;
                while (emailsEnBd.Contains(email))
                {
                    email = baseEmail.Replace("@", $"{n}@");
                    n++;
                }
            }
            else
            {
                email = emailLower;
            }
            emailsEnBd.Add(email);

            // PlatformUser (identidad). Clave inicial = cedula.
            var pu = new PlatformUser
            {
                Email = email,
                DisplayName = nombre,
                Documento = cedula,
                EmailVerified = true,
                AuthProvider = "local",
                PasswordHash = _hasher.Hash(cedula),
                Status = PlatformUserStatus.Active,
                EsGlobal = false
            };
            _db.PlatformUsers.Add(pu);
            await _db.SaveChangesAsync(cancellationToken);

            // TenantUser (membresia) con rol Coordinador.
            var tu = new TenantUser
            {
                TenantId = tenant.Id,
                PlatformUserId = pu.Id,
                Email = email,
                TenantRole = TenantRole.Advisor,
                Status = PlatformUserStatus.Active,
                RolId = coord.Id
            };
            _db.TenantUsers.Add(tu);
            await _db.SaveChangesAsync(cancellationToken);

            // Asignar TODAS las sedes activas del tenant.
            foreach (var s in sedes)
            {
                _db.TenantUserSucursales.Add(new TenantUserSucursal
                {
                    TenantId = tenant.Id,
                    TenantUserId = tu.Id,
                    SucursalId = s.Id
                });
            }
            await _db.SaveChangesAsync(cancellationToken);
            agregados++;
        }

        _logger.LogInformation("Usuarios reales Visal cargados: {N} nuevos (de {T} en archivo maestro). Rol: Coordinador. Sedes: todas ({S}).",
            agregados, usuarios.Length, sedes.Count);
    }

    // Siembra valores por defecto de los catalogos del modulo Configuracion Pacientes
    // segun el sistema original de Visal IPS RT. Idempotente: solo agrega los que no
    // existan (verificacion por tenant + tipo + codigo).
    public async Task EnsureCatalogosPacienteDefaultAsync(CancellationToken cancellationToken = default)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
        if (tenant is null) { return; }

        // Datos extraidos de las capturas del sistema legacy Visal.
        (Visal.Domain.Enums.CatalogoPacienteTipo tipo, string codigo, string nombre)[] items =
        {
            // ===== TIPO USUARIO =====
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "COT", "Cotizante"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "BEN", "Beneficiario"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "SUB", "Subsidiado"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "VIN", "Vinculado"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "PAR", "Particular"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "PRE", "Prepagada"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "RES", "Regimen Especial"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "MIG", "Poblacion Migrante"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "NAF", "No afiliado"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, "EXC", "Excepcion"),

            // ===== CLASIFICACION PACIENTE =====
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionPaciente, "AGU", "AGUDO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionPaciente, "CRO", "CRONICO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionPaciente, "CRV", "CRONICO CON VENTILADOR"),

            // ===== CLASIFICACION GRUPO DE PATOLOGIA =====
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "RES", "RESPIRATORIO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "CAR", "CARDIOVASCULAR"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "HEP", "HEPATICA"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "REN", "RENAL Y METABOLICA"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "NEU", "NEUROLOGICA"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "OST", "OSTEOARTICULAR"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "INF", "INFECCIOSAS"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "ONC", "ONCOLOGICA"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, "MEN", "MENTAL"),

            // ===== TIPO TUTELA =====
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoTutela, "INT", "INTEGRAL"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoTutela, "PAR", "PARCIAL"),

            // ===== MED CONTRATADO =====
            (Visal.Domain.Enums.CatalogoPacienteTipo.MedContratado, "SI", "SI"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.MedContratado, "NO", "NO"),

            // ===== REGIMEN =====
            // El campo Paciente.Regimen es string, se guarda el Nombre del catalogo.
            // Los valores por defecto son los que estaban hardcodeados en Admision.razor.
            (Visal.Domain.Enums.CatalogoPacienteTipo.Regimen, "CON", "CONTRIBUTIVO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.Regimen, "SUB", "SUBSIDIADO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.Regimen, "PAR", "PARTICULAR"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.Regimen, "ESP", "ESPECIAL"),

            // ===== ESTADO PACIENTE =====
            // El campo Paciente.Estado es string, se guarda el Nombre del catalogo.
            // Los valores por defecto son los que estaban hardcodeados en Admision.razor.
            (Visal.Domain.Enums.CatalogoPacienteTipo.Estado, "ACT", "ACTIVO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.Estado, "INA", "INACTIVO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.Estado, "EGR", "EGRESADO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.Estado, "FAL", "FALLECIDO"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.Estado, "RET", "RETIRADO"),

            // ===== TIPO INCAPACIDAD =====
            // Alimenta el select "Tipo" del tab Ordenes de Incapacidad. Se guarda el Nombre
            // como snapshot en HistoriaClinicaIncapacidad.Tipo. Cada tenant agrega los suyos
            // desde /cfg-pacientes.
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoIncapacidad, "EG", "ENFERMEDAD GENERAL"),
            (Visal.Domain.Enums.CatalogoPacienteTipo.TipoIncapacidad, "AT", "ACCIDENTE DE TRABAJO")
        };

        int agregados = 0;
        foreach (var (tipo, codigo, nombre) in items)
        {
            var existe = await _db.CatalogosPaciente.IgnoreQueryFilters()
                .AnyAsync(c => c.TenantId == tenant.Id && c.Tipo == tipo && c.Codigo == codigo, cancellationToken);
            if (existe) { continue; }
            _db.CatalogosPaciente.Add(new CatalogoPaciente
            {
                TenantId = tenant.Id,
                Tipo = tipo,
                Codigo = codigo,
                Nombre = nombre,
                Activo = true
            });
            agregados++;
        }
        if (agregados > 0) { await _db.SaveChangesAsync(cancellationToken); }
        _logger.LogInformation("Catalogos Paciente: {N} items por defecto (de {T} en lista maestra).", agregados, items.Length);
    }

    /// <summary>
    /// Siembra los tipos de documento estandar (CC, CE, TI, RC, PA, MS) en el
    /// catalogo de pacientes para TODOS los tenants, idempotente. A diferencia de
    /// <see cref="EnsureCatalogosPacienteDefaultAsync"/> (solo el tenant Demo), el
    /// tipo de documento es OBLIGATORIO en cada admision, asi que cada tenant debe
    /// tener disponibles los estandar. Luego cada tenant agrega/edita/inactiva los
    /// suyos desde /cfg-pacientes. Antes estos valores estaban hardcodeados en el
    /// &lt;select&gt; de Admision.razor. Idempotente por (TenantId, Tipo, Codigo).
    /// </summary>
    public async Task EnsureTipoDocumentoDefaultAsync(CancellationToken cancellationToken = default)
    {
        (string codigo, string nombre)[] estandar =
        {
            ("CC", "Cedula de Ciudadania"),
            ("CE", "Cedula de Extranjeria"),
            ("TI", "Tarjeta de Identidad"),
            ("RC", "Registro Civil"),
            ("PA", "Pasaporte"),
            ("MS", "Menor Sin Identificacion")
        };

        const Visal.Domain.Enums.CatalogoPacienteTipo tipo =
            Visal.Domain.Enums.CatalogoPacienteTipo.TipoDocumento;

        var tenantIds = await _db.Tenants.IgnoreQueryFilters()
            .Select(t => t.Id)
            .ToListAsync(cancellationToken);
        if (tenantIds.Count == 0) { return; }

        // Codigos de tipo-documento ya presentes por tenant, para no duplicar.
        var existentes = (await _db.CatalogosPaciente.IgnoreQueryFilters()
                .Where(c => c.Tipo == tipo)
                .Select(c => new { c.TenantId, c.Codigo })
                .ToListAsync(cancellationToken))
            .Select(x => (x.TenantId, x.Codigo))
            .ToHashSet();

        int agregados = 0;
        foreach (var tenantId in tenantIds)
        {
            foreach (var (codigo, nombre) in estandar)
            {
                if (existentes.Contains((tenantId, codigo))) { continue; }
                _db.CatalogosPaciente.Add(new CatalogoPaciente
                {
                    TenantId = tenantId,
                    Tipo = tipo,
                    Codigo = codigo,
                    Nombre = nombre,
                    Activo = true
                });
                agregados++;
            }
        }
        if (agregados > 0) { await _db.SaveChangesAsync(cancellationToken); }
        _logger.LogInformation("Tipos de documento por defecto: {N} agregados en {T} tenant(s).", agregados, tenantIds.Count);
    }

    /// <summary>
    /// Siembra los 6 tipos de turno base (Capa 6 - Gestion de Turnos) para el tenant
    /// demo si no los tiene. Colores identicos a los hardcoded del legacy vis_admturnos
    /// para que la migracion de plantillas antiguas mantenga la paleta familiar.
    ///
    /// Codigos: M, T, N, D, DN, L. Editables por tenant desde /config/tipos-turno
    /// (fase posterior). Idempotente por (TenantId, Codigo).
    /// </summary>
    public async Task EnsureTiposTurnoDefaultAsync(CancellationToken cancellationToken = default)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
        if (tenant is null) { return; }

        (string codigo, string etiqueta, decimal horas, string fondo, string texto, string borde, int orden)[] items =
        {
            ("M",  "Manana",    8m,  "#FEF9C3", "#713F12", "#FCD34D", 1),
            ("T",  "Tarde",     8m,  "#DBEAFE", "#1E40AF", "#60A5FA", 2),
            ("N",  "Noche",     8m,  "#1E1B4B", "#C7D2FE", "#4338CA", 3),
            ("D",  "Dia",       8m,  "#D1FAE5", "#065F46", "#34D399", 4),
            ("DN", "Dia-Noche", 12m, "#EDE9FE", "#4C1D95", "#8B5CF6", 5),
            ("L",  "Libre",     0m,  "#F3F4F6", "#6B7280", "#D1D5DB", 6)
        };

        int agregados = 0;
        foreach (var (codigo, etiqueta, horas, fondo, texto, borde, orden) in items)
        {
            var existe = await _db.TiposTurno.IgnoreQueryFilters()
                .AnyAsync(t => t.TenantId == tenant.Id && t.Codigo == codigo, cancellationToken);
            if (existe) { continue; }
            _db.TiposTurno.Add(new TipoTurno
            {
                TenantId = tenant.Id,
                Codigo = codigo,
                Etiqueta = etiqueta,
                HorasDefault = horas,
                ColorFondo = fondo,
                ColorTexto = texto,
                ColorBorde = borde,
                Orden = orden,
                Activo = true
            });
            agregados++;
        }
        if (agregados > 0) { await _db.SaveChangesAsync(cancellationToken); }
        _logger.LogInformation("Tipos de Turno: {N} tipos sembrados en tenant demo (de {T} base).", agregados, items.Length);
    }

    // Configura el cliente WHO ICD-11 API en el tenant demo si no existe. Las credenciales
    // las proporciono el cliente y son las del entorno PRODUCCION del sistema legacy Visal.
    public async Task EnsureCie11ConfigAsync(CancellationToken cancellationToken = default)
    {
        var tenant = await _db.Tenants.IgnoreQueryFilters()
            .FirstOrDefaultAsync(t => t.Kind == TenantKind.Demo, cancellationToken);
        if (tenant is null) { return; }

        var existe = await _db.Cie11Configs.IgnoreQueryFilters()
            .AnyAsync(c => c.TenantId == tenant.Id, cancellationToken);
        if (existe) { return; }

        _db.Cie11Configs.Add(new Cie11Config
        {
            TenantId = tenant.Id,
            TokenUrl = "https://icdaccessmanagement.who.int/connect/token",
            ClientId = "85afc027-5129-4c55-be33-9efba1dcc798_21ba80c1-bc3c-454b-8838-338beca0d571",
            ClientSecret = "TrtrpZCc3KDIXbLDfugX9XZkIcPa6QZeOlaD0avCDrQ=",
            SearchUrl = "https://id.who.int/icd/entity/search",
            MmsUrlBase = "https://id.who.int/icd/release/11/2024-01/mms/",
            Activo = true
        });
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("CIE-11 config sembrada en tenant demo (WHO ICD-11 API PRODUCCION).");
    }
}
