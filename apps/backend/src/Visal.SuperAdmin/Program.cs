using System.Globalization;
using System.Security.Claims;
using Visal.Application;
using Visal.Application.Common;
using Visal.Application.Common.Auth;
using Visal.Domain.Entities;
using Visal.Domain.Enums;
using Visal.Infrastructure;
using Visal.Infrastructure.Persistence;
using Visal.SuperAdmin.Auth;
using Visal.SuperAdmin.Components;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Serilog;

// Serilog: log estructurado a archivo rotativo diario + console. Configurado
// ANTES de builder para captar tambien los eventos de startup. Nivel default
// Information; Microsoft.AspNetCore a Warning (para que aparezcan los errores
// de circuito Blazor que se logean por default en la categoria
// Microsoft.AspNetCore.Components.Server.Circuits.CircuitHost a nivel Error).
// Archivos en logs/visal-YYYYMMDD.log, retencion 30 dias, 100 MB por archivo.
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .MinimumLevel.Override("Microsoft.AspNetCore", Serilog.Events.LogEventLevel.Warning)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        path: Path.Combine(AppContext.BaseDirectory, "logs", "visal-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 30,
        fileSizeLimitBytes: 100L * 1024 * 1024,
        rollOnFileSizeLimit: true,
        shared: true,
        outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] ({SourceContext}) {Message:lj}{NewLine}{Exception}")
    .CreateLogger();

// Modo warmup de build (Dockerfile): descarga el Chromium compatible con esta version
// de PuppeteerSharp y termina, SIN levantar la app (no toca BD). Se invoca como
//   dotnet Visal.SuperAdmin.dll --download-chromium <ruta>
// para hornear el navegador en la imagen y no depender del chromium del sistema ni de
// una descarga en runtime. Ver Dockerfile.superadmin.
if (args.Contains("--download-chromium"))
{
    var destino = args.SkipWhile(a => a != "--download-chromium").Skip(1).FirstOrDefault()
                  ?? "/opt/visal-chromium";
    var exe = await Visal.Infrastructure.Rendering.PuppeteerQuotePdfRenderer.DownloadBrowserAsync(destino);
    Console.WriteLine($"CHROMIUM_EXECUTABLE={exe}");
    Log.CloseAndFlush();
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Host.UseSerilog();

// Formato numerico uniforme en todo el sistema, independiente del locale del servidor (dev o Railway):
// coma = separador de miles, punto = decimal (ej. 3,500,000.50). Evita que el host cambie como se ven los montos.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents(options =>
    {
        // Prod y dev: enviamos el mensaje real de excepciones al circuito Blazor para
        // que el banner "Ha ocurrido un error" traiga texto util. El texto sensible
        // ya se filtra en el hoster (nunca serializamos secretos), y Serilog registra
        // el stack completo. Sin esto el usuario solo ve "unhandled exception" y hay
        // que ir al log del servidor para cada bug.
        options.DetailedErrors = true;
    })
    // Sube el limite de mensajes del circuito SignalR: al arrastrar y soltar archivos al chat,
    // el contenido viaja como base64 por invokeMethodAsync y el limite por defecto (32 KB) lo
    // rechazaba en silencio. 32 MB cubre el tope de 16 MB del archivo (~21 MB en base64).
    .AddHubOptions(options => options.MaximumReceiveMessageSize = 32L * 1024 * 1024);

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.LoginPath = "/login";
        options.AccessDeniedPath = "/login";
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorizationBuilder()
    // Operador de plataforma (Super Admin / roles internos): tiene claim platform_role.
    .AddPolicy("PlatformOperator", p => p.RequireClaim("platform_role"))
    // Miembro de una agencia: tiene claim tenant_id.
    .AddPolicy("TenantMember", p => p.RequireClaim("tenant_id"));

// IMP-106: interruptor de Urgencias por entorno. Encendido con VISAL_URGENCIAS_HABILITADO=true o en Development; en
// Production sin la variable queda APAGADO (menu, rutas, CSV, worker y filtros de Roles/Autorizaciones).
builder.Services.AddSingleton<Visal.Application.Urgencias.IUrgenciasFeature>(
    Visal.Application.Urgencias.UrgenciasFeature.DesdeEntorno(builder.Environment.IsDevelopment()));
// Capa 9: interruptor propio de Hospitalizacion (VISAL_HOSPITALIZACION_HABILITADO=true o Development); apagado por defecto.
builder.Services.AddSingleton<Visal.Application.Hospitalizacion.IHospitalizacionFeature>(
    Visal.Application.Hospitalizacion.HospitalizacionFeature.DesdeEntorno(builder.Environment.IsDevelopment()));
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddApplication();
builder.Services.AddScoped<ITenantContext, CookieUserContext>();
// Capa 20 Ola 1: IP / correlation id de la peticion para la auditoria de lectura clinica (reemplaza al Null de Application).
builder.Services.AddScoped<Visal.Application.Plataforma.Acceso.IClinicalAccessOrigen, Visal.SuperAdmin.Auth.HttpClinicalAccessOrigen>();

// Chat en tiempo real (SignalR): reemplaza el broadcaster no-op por el real.
builder.Services.AddSignalR();
builder.Services.AddScoped<Visal.Application.Tenancy.IChatBroadcaster, Visal.SuperAdmin.RealTime.SignalRChatBroadcaster>();
builder.Services.AddScoped<Visal.SuperAdmin.Facturacion.ITipologiaZipService, Visal.SuperAdmin.Facturacion.TipologiaZipService>();
// Generacion de ZIP de tipologia EN BACKGROUND (singleton: jobs en memoria del proceso).
// Desacopla la generacion del request para que archivos grandes no mueran por timeout.
builder.Services.AddSingleton<Visal.SuperAdmin.Facturacion.ITipologiaZipJobService, Visal.SuperAdmin.Facturacion.TipologiaZipJobService>();
// Tokens de un solo uso para render de HC a PDF (Cuenta medica -> Formulario por tipo).
builder.Services.AddSingleton<Visal.SuperAdmin.Facturacion.IHcPrintTokenStore, Visal.SuperAdmin.Facturacion.HcPrintTokenStore>();
// Lotes de reproceso del auditor IA (API /api/bitacora-ia/reprocesos; en memoria del proceso).
builder.Services.AddSingleton<Visal.SuperAdmin.Revision.ReprocesoIaJobs>();
// Tunel de desarrollo real (cloudflared); reemplaza el no-op de Application.
builder.Services.AddSingleton<Visal.Application.Tenancy.IDevTunnel, Visal.SuperAdmin.RealTime.CloudflaredTunnel>();
// Storage de archivos servibles (wwwroot/uploads) para que servicios de Application
// puedan persistir binarios (ej. firmas remotas) sin acoplarse a IWebHostEnvironment.
builder.Services.AddSingleton<Visal.Application.Common.IUploadStorage, Visal.SuperAdmin.RealTime.WwwRootUploadStorage>();
// CircuitHandler propio: agrega contexto (usuario + tenant + path) a los logs de
// Blazor Server cuando un circuito se abre, cae o se cierra. Correla con los
// Error que el framework loguea automaticamente cuando una excepcion tumba el
// circuito y dispara el banner "Ha ocurrido un error. Recargar." en el cliente.
builder.Services.AddScoped<CircuitHandler, Visal.SuperAdmin.RealTime.VisalCircuitHandler>();
// Modulo Copias de seguridad: inventario de los .dump del host (bind-mount en el
// contenedor) + export tenant-safe de los datos de una agencia.
builder.Services.AddScoped<Visal.SuperAdmin.Infra.IBackupsService, Visal.SuperAdmin.Infra.BackupsService>();
builder.Services.AddScoped<Visal.SuperAdmin.Infra.ITenantExportService, Visal.SuperAdmin.Infra.TenantExportService>();

var app = builder.Build();

// Log request/response de cada peticion HTTP (method, path, status, duracion).
// Sirve para diagnosticar si el error de circuito viene precedido de un 500 en
// una peticion normal (ej. autosave POST).
app.UseSerilogRequestLogging();

// Detras del proxy de Railway (TLS en el borde, HTTP al contenedor): leer
// X-Forwarded-Proto/For para que Request.Scheme sea "https". Asi las cookies
// seguras del login y UseHttpsRedirection funcionan sin bucles de redireccion.
// Debe ir lo antes posible en el pipeline.
var forwardedOptions = new ForwardedHeadersOptions
{
    ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto
};
forwardedOptions.KnownNetworks.Clear();
forwardedOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedOptions);

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();

    // En produccion las migraciones NO se aplican solas. Si VISAL_RUN_MIGRATIONS=true
    // (variable de Railway), aplicar las migraciones pendientes al arrancar. Es seguro
    // con una sola instancia web; el seed de demo no corre en produccion.
    if (string.Equals(Environment.GetEnvironmentVariable("VISAL_RUN_MIGRATIONS"), "true", StringComparison.OrdinalIgnoreCase))
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VisalDbContext>();
        // Las migraciones de DATOS (p. ej. EtlEpisodiosDomiciliariosHomecare) pueden pasar los 30 s por
        // defecto sobre la base de produccion; sin esto la app no arrancaria. Solo afecta a este contexto.
        db.Database.SetCommandTimeout(TimeSpan.FromMinutes(15));
        await db.Database.MigrateAsync();
    }
}
else
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<VisalDbContext>();
    await db.Database.MigrateAsync();
    var seeder = scope.ServiceProvider.GetRequiredService<DatabaseSeeder>();
    await seeder.SeedAsync();
    await seeder.EnsureDemoTemplateAssetsAsync();
    await seeder.EnsureAdministradorRolAsync();
    await seeder.EnsureSedesVisalAsync();
    await seeder.EnsureVisalRealUsersAsync();
    // U4 Capa 8 Ola 8: cuenta e2e solo si la base de este arranque es la de desarrollo de urgencias.
    await seeder.EnsureCuentaE2EAsync(db.Database.GetDbConnection().Database);
    await seeder.EnsureCatalogosPacienteDefaultAsync();
    await seeder.EnsureTipoDocumentoDefaultAsync();
    await seeder.EnsureCie11ConfigAsync();
    await seeder.EnsureTiposTurnoDefaultAsync();

    // Geografia (Pais/Departamento/Municipio) via api-colombia.com. Idempotente.
    // Si la API esta caida, solo registra warning y sigue.
    var geoSeeder = scope.ServiceProvider.GetRequiredService<Visal.Infrastructure.Geo.ApiColombiaSeeder>();
    await geoSeeder.EnsureColombiaAsync();
}

app.UseHttpsRedirection();
// Sirve archivos subidos en tiempo de ejecucion (logos de agencias en wwwroot/uploads).
app.UseStaticFiles();
app.UseAuthentication();
// IMP-149: retoma la autorizacion OAuth del MCP despues del login (antes de la autorizacion).
Visal.SuperAdmin.Mcp.McpOAuthEndpoints.UseMcpOAuthRetomar(app);
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.MapHub<Visal.SuperAdmin.RealTime.ChatHub>("/hubs/chat");

app.MapPost("/auth/login", async (
    HttpContext http,
    [FromForm] string usuario,
    [FromForm] string password,
    [FromForm] string? sede,
    IApplicationDbContext db,
    IPasswordHasher hasher) =>
{
    // Aceptar email o documento (cedula). Si trae '@' lo tratamos como correo.
    var raw = (usuario ?? string.Empty).Trim();
    var lower = raw.ToLowerInvariant();
    PlatformUser? user;
    if (raw.Contains('@'))
    {
        user = await db.PlatformUsers.FirstOrDefaultAsync(u => u.Email == lower);
    }
    else
    {
        user = await db.PlatformUsers.FirstOrDefaultAsync(u => u.Documento == raw);
    }

    if (user is null
        || user.Status != PlatformUserStatus.Active
        || string.IsNullOrEmpty(user.PasswordHash)
        || !hasher.Verify(user.PasswordHash, password ?? string.Empty))
    {
        return Results.Redirect("/login?error=1");
    }

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, user.Id.ToString()),
        // Alias explicito del id de plataforma. Varias paginas (Tableros, Ordenes, revision
        // clinica) resuelven el actor con FindFirst("user_id"); sin este claim ese id quedaba
        // en Guid.Empty y rompia el gate owner/miembro de los tableros.
        new("user_id", user.Id.ToString()),
        new(ClaimTypes.Name, user.DisplayName ?? user.Email),
        new(ClaimTypes.Email, user.Email)
    };

    // Super Admin: ignora la sede seleccionada y va al panel SaaS.
    if (user.PlatformRole is PlatformRole role)
    {
        claims.Add(new Claim("platform_role", role.ToString()));
        var idSuper = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(idSuper));
        return Results.Redirect("/");
    }

    // Memberships del usuario.
    var memberships = await db.TenantUsers.IgnoreQueryFilters()
        .Where(tu => tu.PlatformUserId == user.Id && tu.Status == PlatformUserStatus.Active)
        .OrderBy(tu => tu.CreatedAt)
        .ToListAsync();

    var sedeStr = (sede ?? "").Trim();

    // GLOBAL: solo permitido para usuarios marcados globales. Entra sin sede pero con tenant_id.
    if (string.Equals(sedeStr, "GLOBAL", StringComparison.OrdinalIgnoreCase))
    {
        if (!user.EsGlobal) { return Results.Redirect("/login?error=2"); }
        Guid tenantId;
        TenantRole rol = TenantRole.Owner;
        if (memberships.Count > 0)
        {
            tenantId = memberships[0].TenantId;
            rol = memberships[0].TenantRole;
        }
        else
        {
            // Sin membresia: tomar el primer tenant activo del SaaS.
            var first = await db.Tenants.IgnoreQueryFilters()
                .Where(t => t.Status == TenantStatus.Active || t.Status == TenantStatus.Trial)
                .OrderBy(t => t.Name)
                .FirstOrDefaultAsync();
            if (first is null) { return Results.Redirect("/login?error=3"); }
            tenantId = first.Id;
        }
        claims.Add(new Claim("tenant_id", tenantId.ToString()));
        claims.Add(new Claim("tenant_role", rol.ToString()));
        claims.Add(new Claim("global_access", "1"));
        // IMP-99 H-HB-1: el usuario global tambien lleva el rol y los permisos de su membresia (antes no llevaba
        // "perms" y el menu lo dejaba ver todo). Sin membresia entra como Owner (bypass).
        await Visal.SuperAdmin.Auth.ClaimsDeRol.AgregarAsync(db, claims, memberships.Count > 0 ? memberships[0].RolId : null);
        // NOTA: No agregamos profesional_id en el flujo global. Ese claim
        // tiene un side-effect (NavMenu lo interpreta como "perfil de campo"
        // y oculta el resto de los modulos). Para firmas se resuelve via
        // FirmaResolverService.ResolverFirmaProfesionalPorPlatformUserAsync
        // a partir del NameIdentifier (platform_user_id) + tenant_id.
        var idGlobal = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(idGlobal));
        return Results.Redirect("/admision");
    }

    // Sede especifica: el usuario eligio en que sucursal trabajar.
    if (Guid.TryParse(sedeStr, out var sucursalId))
    {
        var suc = await db.Sucursales.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.Id == sucursalId && s.Activo);
        if (suc is null) { return Results.Redirect("/login?error=4"); }

        var membership = memberships.FirstOrDefault(m => m.TenantId == suc.TenantId);
        // Verificar que la sede este dentro de las asignadas al usuario, salvo que sea global.
        if (membership is null && !user.EsGlobal) { return Results.Redirect("/login?error=5"); }
        if (membership is not null)
        {
            var asignadas = await db.TenantUserSucursales.IgnoreQueryFilters()
                .Where(x => x.TenantUserId == membership.Id)
                .Select(x => x.SucursalId)
                .ToListAsync();
            if (asignadas.Count > 0 && !asignadas.Contains(sucursalId) && !user.EsGlobal)
            {
                return Results.Redirect("/login?error=6");
            }
        }

        claims.Add(new Claim("tenant_id", suc.TenantId.ToString()));
        claims.Add(new Claim("tenant_role", (membership?.TenantRole ?? TenantRole.Owner).ToString()));
        claims.Add(new Claim("sucursal_id", sucursalId.ToString()));
        if (user.EsGlobal) { claims.Add(new Claim("global_access", "1")); }
        // Si el TenantUser esta vinculado a un Profesional, el claim "profesional_id"
        // marca al usuario como perfil de campo (solo Atencion en el menu lateral).
        if (membership?.ProfesionalId is Guid pidSede)
        {
            claims.Add(new Claim("profesional_id", pidSede.ToString()));
        }
        // Rol + permisos (IMP-99 H-HB-1): rol_id, rol_nombre y SIEMPRE "perms" (vacio si no hay rol o el rol no
        // tiene permisos). Lectura fail-closed: sin permisos no se abre ningun modulo (salvo bypass admin).
        await Visal.SuperAdmin.Auth.ClaimsDeRol.AgregarAsync(db, claims, membership?.RolId);
        var idSede = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(idSede));
        // Profesionales van directo a Atencion; el resto (admin/coordinador), a Admision
        // que es el punto de partida natural del flujo clinico.
        return Results.Redirect(membership?.ProfesionalId is not null ? "/atencion" : "/admision");
    }

    // Sin sede valida: fallback al flujo anterior (compatibilidad).
    if (memberships.Count == 1 && !user.EsGlobal)
    {
        var m = memberships[0];
        claims.Add(new Claim("tenant_id", m.TenantId.ToString()));
        claims.Add(new Claim("tenant_role", m.TenantRole.ToString()));
        if (m.ProfesionalId is Guid pidFb) { claims.Add(new Claim("profesional_id", pidFb.ToString())); }
        await Visal.SuperAdmin.Auth.ClaimsDeRol.AgregarAsync(db, claims, m.RolId); // IMP-99 H-HB-1
    }
    else
    {
        claims.Add(new Claim("needs_tenant", "1"));
        if (user.EsGlobal) { claims.Add(new Claim("is_global", "1")); }
    }
    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    return Results.Redirect(memberships.Count == 1 && !user.EsGlobal ? "/admision" : "/seleccionar-empresa");
}).DisableAntiforgery();

// Selector de empresa: el usuario eligio un tenant tras el login. Validamos que pueda entrar
// (membership activo, o usuario global con tenant activo), enriquecemos el cookie con
// tenant_id + tenant_role y devolvemos al panel.
app.MapPost("/auth/select-empresa", async (
    HttpContext http,
    [FromForm] Guid tenantId,
    IApplicationDbContext db,
    Visal.Application.Tenancy.IEmpresaSelectorService selector,
    Visal.Application.Tenancy.ISedeSelectorService sedes) =>
{
    if (http.User?.Identity?.IsAuthenticated != true)
    {
        return Results.Redirect("/login");
    }
    if (!Guid.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
    {
        return Results.Redirect("/login");
    }

    var resultado = await selector.ResolverAsync(userId, tenantId);
    if (resultado is null)
    {
        return Results.Redirect("/seleccionar-empresa?error=1");
    }

    // Reconstruir claims preservando identidad y agregando tenant_id + tenant_role.
    // Tambien limpiamos los claims por-tenant que dependen del membership del tenant
    // ANTERIOR (profesional_id, rol_id, rol_nombre, perms) — los recalculamos abajo
    // desde el membership del tenant elegido. Sin este reset, un usuario que cambia
    // de agencia arrastraria los permisos/rol de la anterior.
    var keep = new List<Claim>();
    foreach (var c in http.User.Claims)
    {
        if (c.Type is "tenant_id" or "tenant_role" or "needs_tenant" or "sucursal_id"
            or "profesional_id" or "rol_id" or "rol_nombre" or "perms") { continue; }
        keep.Add(c);
    }
    keep.Add(new Claim("tenant_id", resultado.TenantId.ToString()));
    keep.Add(new Claim("tenant_role", resultado.TenantRole));
    if (resultado.EsGlobalAccess) { keep.Add(new Claim("global_access", "1")); }

    // Cargar membership del tenant elegido para emitir los mismos claims que el
    // flujo /auth/login (profesional_id / rol_id / rol_nombre / perms). Sin esto,
    // un especialista que entra via el selector no aparece vinculado en /atencion
    // y un admin cuyo rol vive en la tabla Roles pierde su menu completo.
    var membership = await db.TenantUsers.IgnoreQueryFilters()
        .Where(tu => tu.PlatformUserId == userId
                  && tu.TenantId == resultado.TenantId
                  && tu.Status == PlatformUserStatus.Active)
        .FirstOrDefaultAsync();
    if (membership?.ProfesionalId is Guid pidSel)
    {
        keep.Add(new Claim("profesional_id", pidSel.ToString()));
    }
    // IMP-99 H-HB-1: rol_id, rol_nombre y SIEMPRE "perms" (vacio si no hay rol o el rol no tiene permisos).
    await Visal.SuperAdmin.Auth.ClaimsDeRol.AgregarAsync(db, keep, membership?.RolId);

    // Si el usuario tiene exactamente una sede a su alcance, entrar directo con sucursal_id.
    // Si tiene varias o ninguna, dejarlo en el selector de sede (o seguir sin sede si no hay).
    var disponibles = await sedes.GetSedesAsync(userId, resultado.TenantId);
    string destino = "/admision";
    if (disponibles.Count == 1)
    {
        keep.Add(new Claim("sucursal_id", disponibles[0].Id.ToString()));
    }
    else if (disponibles.Count > 1)
    {
        keep.Add(new Claim("needs_sucursal", "1"));
        destino = "/seleccionar-sede";
    }

    var identity = new ClaimsIdentity(keep, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    return Results.Redirect(destino);
}).DisableAntiforgery();

// Selector de sede: el usuario eligio en que sucursal va a trabajar dentro del tenant activo.
app.MapPost("/auth/select-sede", async (
    HttpContext http,
    [FromForm] Guid sucursalId,
    [FromForm] string? returnUrl,
    Visal.Application.Tenancy.ISedeSelectorService sedes) =>
{
    if (http.User?.Identity?.IsAuthenticated != true)
    {
        return Results.Redirect("/login");
    }
    if (!Guid.TryParse(http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var userId))
    {
        return Results.Redirect("/login");
    }
    if (!Guid.TryParse(http.User.FindFirst("tenant_id")?.Value, out var tenantId))
    {
        return Results.Redirect("/seleccionar-empresa");
    }
    if (!await sedes.PuedeAccederAsync(userId, tenantId, sucursalId))
    {
        return Results.Redirect("/seleccionar-sede?error=1");
    }

    var keep = new List<Claim>();
    foreach (var c in http.User.Claims)
    {
        if (c.Type is "sucursal_id" or "needs_sucursal") { continue; }
        keep.Add(c);
    }
    keep.Add(new Claim("sucursal_id", sucursalId.ToString()));

    var identity = new ClaimsIdentity(keep, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    // Si viene un returnUrl local (selector de sede en la barra superior), volver a esa misma
    // pagina para no interrumpir la tarea; si no (flujo de login), al destino por defecto.
    if (!string.IsNullOrWhiteSpace(returnUrl)
        && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//") && !returnUrl.StartsWith("/\\"))
    {
        return Results.LocalRedirect(returnUrl);
    }
    return Results.Redirect("/admision");
}).DisableAntiforgery();

// Auto-registro (autogestion): un visitante crea su propia agencia + usuario Owner y queda
// con sesion iniciada. La agencia nace activa sin plan; elige plan luego en "Mi cuenta".
app.MapPost("/auth/register", async (
    HttpContext http,
    [FromForm] string agencyName,
    [FromForm] string displayName,
    [FromForm] string email,
    [FromForm] string password,
    Visal.Application.Auth.ISelfSignupService signup) =>
{
    var result = await signup.SignUpAsync(
        new Visal.Application.Auth.SelfSignupRequest(agencyName, displayName, email, password));

    if (!result.Success)
    {
        var msg = Uri.EscapeDataString(result.Error ?? "No se pudo crear la cuenta.");
        return Results.Redirect($"/login?mode=signup&regerror={msg}");
    }

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, result.AdminUserId.ToString()),
        new(ClaimTypes.Name, string.IsNullOrWhiteSpace(displayName) ? result.Email : displayName.Trim()),
        new(ClaimTypes.Email, result.Email),
        new("tenant_id", result.TenantId.ToString()),
        new("tenant_role", TenantRole.Owner.ToString())
    };

    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    return Results.Redirect("/mi-cuenta");
}).DisableAntiforgery();

// Recuperar contrasena (autogestion): envia un enlace de reseteo por correo. Nunca revela si el
// correo existe. El enlace usa el host de la peticion (sirve en dev y en prod tras forwarded headers).
app.MapPost("/auth/forgot", async (
    HttpContext http,
    [FromForm] string email,
    Visal.Application.Auth.IPasswordResetService reset) =>
{
    var baseUrl = $"{http.Request.Scheme}://{http.Request.Host}";
    var result = await reset.RequestAsync(email, baseUrl);
    if (!result.Success)
    {
        return Results.Redirect($"/recuperar?error={Uri.EscapeDataString(result.Error ?? "No se pudo procesar la solicitud.")}");
    }
    return Results.Redirect("/recuperar?sent=1");
}).DisableAntiforgery();

// Aplica la nueva contrasena usando el token del enlace del correo.
app.MapPost("/auth/reset", async (
    [FromForm] string token,
    [FromForm] string password,
    Visal.Application.Auth.IPasswordResetService reset) =>
{
    var result = await reset.ResetAsync(token, password);
    if (!result.Success)
    {
        return Results.Redirect($"/restablecer?token={Uri.EscapeDataString(token)}&error={Uri.EscapeDataString(result.Error ?? "No se pudo restablecer la contrasena.")}");
    }
    return Results.Redirect("/login?reset=1");
}).DisableAntiforgery();

// Inicia el flujo OIDC con Google: arma la URL de challenge y guarda un state (proteccion CSRF).
// Con mode=signup se recuerda el nombre de la agencia para crear el tenant al volver del callback.
// Feed anonimo del dropdown SEDE del login. El cliente lo consulta cuando el usuario
// termina de escribir su correo/documento para reducir el listado a solo las sedes
// asignadas. Ver ISedeCatalogoPublicoService.ListParaUsuarioAsync para la regla de
// fallback anti-enumeracion.
app.MapGet("/api/login/sedes", async (
    [FromQuery] string? usuario,
    Visal.Application.Tenancy.ISedeCatalogoPublicoService sedes,
    CancellationToken ct) =>
{
    var data = await sedes.ListParaUsuarioAsync(usuario ?? string.Empty, ct);
    return Results.Json(new
    {
        mostrarGlobal = data.MostrarGlobal,
        sedes = data.Sedes.Select(s => new { id = s.Id, nombre = s.Nombre })
    });
}).AllowAnonymous();

app.MapGet("/connect/google", async (
    HttpContext http,
    [FromQuery] string? mode,
    [FromQuery] string? agency,
    Visal.Application.Auth.IGoogleSignInService google) =>
{
    var redirectUri = $"{http.Request.Scheme}://{http.Request.Host}/signin-google";
    var state = Guid.NewGuid().ToString("N");
    var url = await google.BuildAuthorizeUrlAsync(redirectUri, state);
    if (url is null) { return Results.Redirect("/login?gerror=" + Uri.EscapeDataString("El ingreso con Google no esta habilitado.")); }

    var cookieOpts = new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = http.Request.IsHttps,
        MaxAge = TimeSpan.FromMinutes(10),
        Path = "/"
    };
    http.Response.Cookies.Append("g_oauth_state", state, cookieOpts);

    var isSignup = string.Equals(mode, "signup", StringComparison.OrdinalIgnoreCase);
    if (isSignup && !string.IsNullOrWhiteSpace(agency))
    {
        http.Response.Cookies.Append("g_signup_agency", Uri.EscapeDataString(agency.Trim()), cookieOpts);
    }
    else
    {
        http.Response.Cookies.Delete("g_signup_agency");
    }
    return Results.Redirect(url);
}).AllowAnonymous();

// Callback de Google: valida el state, intercambia el code y, si el usuario existe y esta activo,
// inicia sesion por cookie. No hay auto-registro: usuarios desconocidos reciben un mensaje claro.
app.MapGet("/signin-google", async (
    HttpContext http,
    [FromQuery] string? code,
    [FromQuery] string? state,
    [FromQuery] string? error,
    Visal.Application.Auth.IGoogleSignInService google,
    IApplicationDbContext db) =>
{
    if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
    {
        return Results.Redirect("/login?gerror=" + Uri.EscapeDataString("No se completo el ingreso con Google."));
    }

    var expectedState = http.Request.Cookies["g_oauth_state"];
    http.Response.Cookies.Delete("g_oauth_state");

    var signupAgencyRaw = http.Request.Cookies["g_signup_agency"];
    http.Response.Cookies.Delete("g_signup_agency");
    var signupAgency = string.IsNullOrWhiteSpace(signupAgencyRaw) ? null : Uri.UnescapeDataString(signupAgencyRaw);

    if (string.IsNullOrEmpty(state) || !string.Equals(state, expectedState, StringComparison.Ordinal))
    {
        return Results.Redirect("/login?gerror=" + Uri.EscapeDataString("Sesion de ingreso invalida. Intenta de nuevo."));
    }

    var redirectUri = $"{http.Request.Scheme}://{http.Request.Host}/signin-google";
    var result = await google.ResolveAsync(code, redirectUri, signupAgency);
    if (!result.Success)
    {
        // Si venia del formulario de registro, mostramos el error dentro del panel "Crear cuenta".
        if (signupAgency is not null)
        {
            return Results.Redirect("/login?mode=signup&regerror=" + Uri.EscapeDataString(result.Error ?? "No se pudo crear la cuenta con Google."));
        }
        return Results.Redirect("/login?gerror=" + Uri.EscapeDataString(result.Error ?? "No se pudo iniciar sesion con Google."));
    }

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, result.UserId.ToString()),
        new(ClaimTypes.Name, result.DisplayName ?? result.Email ?? string.Empty),
        new(ClaimTypes.Email, result.Email ?? string.Empty)
    };

    string redirect;
    if (result.PlatformRole is not null)
    {
        claims.Add(new Claim("platform_role", result.PlatformRole));
        redirect = "/";
    }
    else
    {
        claims.Add(new Claim("tenant_id", result.TenantId!.Value.ToString()));
        claims.Add(new Claim("tenant_role", result.TenantRole ?? string.Empty));
        // IMP-99 H-HB-1: mismos claims de rol que el login por clave (antes Google no llevaba "perms").
        var tenantGoogle = result.TenantId!.Value;
        var membershipGoogle = await db.TenantUsers.IgnoreQueryFilters()
            .Where(tu => tu.PlatformUserId == result.UserId && tu.TenantId == tenantGoogle && tu.Status == PlatformUserStatus.Active)
            .FirstOrDefaultAsync();
        await Visal.SuperAdmin.Auth.ClaimsDeRol.AgregarAsync(db, claims, membershipGoogle?.RolId);
        redirect = "/admision";
    }

    var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
    await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    return Results.Redirect(redirect);
}).AllowAnonymous();

app.MapPost("/auth/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
}).DisableAntiforgery();

// IMP-146: servidor MCP de VISAL (token personal "Conectar IA"; Formularios y Snapshots).
Visal.SuperAdmin.Mcp.McpVisalEndpoints.MapMcpVisalEndpoints(app);
Visal.SuperAdmin.Mcp.McpOAuthEndpoints.MapMcpOAuthEndpoints(app);

// Cerebros (portado de ECOREX): adjuntos embebidos en las notas y descarga del vault de Obsidian. Sesion + permiso
// "cerebros" (403) + filtro de tenant del servicio (404 si el cerebro es de otra entidad).
Visal.SuperAdmin.Cerebros.CerebroEndpoints.MapCerebroEndpoints(app);

// API publica de ingestion de leads por agencia. Auth por API key (header X-Api-Key) que resuelve
// el tenant. Permite crear un lead y llenar cualquier campo del embudo desde sistemas externos.
app.MapPost("/api/public/leads", async (
    HttpRequest request,
    Visal.Application.Tenancy.ITenantApiService api,
    Visal.Application.Tenancy.ApiCreateLeadRequest body,
    CancellationToken ct) =>
{
    var apiKey = request.Headers["X-Api-Key"].ToString();
    if (string.IsNullOrWhiteSpace(apiKey))
    {
        return Results.Json(new { error = "Falta el header X-Api-Key." }, statusCode: 401);
    }
    var tenantId = await api.ResolveTenantAsync(apiKey, ct);
    if (tenantId is null)
    {
        return Results.Json(new { error = "API key invalida o deshabilitada." }, statusCode: 401);
    }
    var result = await api.CreateLeadAsync(tenantId.Value, body, ct);
    return result.Ok
        ? Results.Json(new { ok = true, leadId = result.LeadId }, statusCode: 201)
        : Results.Json(new { ok = false, error = result.Error }, statusCode: 400);
}).AllowAnonymous().DisableAntiforgery();

// IMP-72: API de SOLO LECTURA de la bitacora del auditor IA (revision_agente_logs). Auth por la
// llave del modulo /revision/bitacora-ia (header X-Api-Key), distinta a la de leads. Cada consulta
// queda en auditoria (endpoint + parametros, sin datos). Limite: 120 consultas/min por llave.
// Devuelve datos clinicos completos (decision del usuario): la llave solo la genera Owner/Admin.
var bitacoraApi = app.MapGroup("/api/bitacora-ia").AllowAnonymous().DisableAntiforgery();
bitacoraApi.AddEndpointFilter(async (ctx, next) =>
{
    var http = ctx.HttpContext;
    var key = http.Request.Headers["X-Api-Key"].ToString();
    if (string.IsNullOrWhiteSpace(key))
    {
        return Results.Json(new { error = "Falta el header X-Api-Key." }, statusCode: 401);
    }
    var cache = http.RequestServices.GetRequiredService<Microsoft.Extensions.Caching.Memory.IMemoryCache>();
    var keyHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key.Trim())))[..16];
    var rlKey = $"bitacora-ia-rl:{keyHash}:{DateTimeOffset.UtcNow:yyyyMMddHHmm}";
    var count = cache.TryGetValue(rlKey, out var existing) && existing is int c ? c : 0;
    if (count >= 120) { return Results.Json(new { error = "Demasiadas consultas; espera un minuto." }, statusCode: 429); }
    using (var rlEntry = cache.CreateEntry(rlKey))
    {
        rlEntry.Value = count + 1;
        rlEntry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
    }
    var svc = http.RequestServices.GetRequiredService<Visal.Application.Revision.Bitacora.IBitacoraIaService>();
    var tenantId = await svc.ResolverLlaveAsync(key, http.Request.Path.Value ?? "", http.Request.QueryString.Value, http.RequestAborted);
    if (tenantId is null)
    {
        return Results.Json(new { error = "Llave invalida o deshabilitada." }, statusCode: 401);
    }
    http.Items["bitacora-ia-tenant"] = tenantId.Value;
    return await next(ctx);
});
static Guid BitacoraTenant(HttpContext http) => (Guid)http.Items["bitacora-ia-tenant"]!;
static Visal.Application.Revision.Bitacora.BitacoraFiltro BitacoraFiltroDe(HttpRequest r)
{
    string? Q(string k) => r.Query.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v) ? v.ToString() : null;
    DateOnly? D(string k) => DateOnly.TryParse(Q(k), System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
    bool B(string k) => Q(k) is string x && (x == "1" || x.Equals("true", StringComparison.OrdinalIgnoreCase));
    return new Visal.Application.Revision.Bitacora.BitacoraFiltro(
        D("desde"), D("hasta"), Q("resultado"), Q("origen"), Q("profesional"), Q("hc"), Q("formato"),
        B("soloAlertas"), B("soloPulgarAbajo"));
}
static int BitacoraInt(HttpRequest r, string k, int def) => int.TryParse(r.Query[k], out var n) ? n : def;

// Indice: que endpoints hay y que parametros aceptan (para descubrir la API sin documentacion aparte).
bitacoraApi.MapGet("/", () => Results.Json(new
{
    api = "Bitacora del auditor IA (lectura; solo /reprocesos consume tokens)",
    filtros = "desde, hasta (yyyy-MM-dd, dia local Colombia), resultado (Aprobado|Rechazado|Neutral|Fallida), origen (Cierre|Revision), profesional, hc (HC-000123 | consecutivo | documento paciente | id), formato, soloAlertas, soloPulgarAbajo",
    endpoints = new[]
    {
        "GET /api/bitacora-ia/resumen?{filtros}",
        "GET /api/bitacora-ia/historias?{filtros}&page=1&size=50   (agrupado por HC con senales de incoherencia)",
        "GET /api/bitacora-ia/historias/{hc}   (intentos de la HC + comparacion entre intentos)",
        "GET /api/bitacora-ia/corridas?{filtros}&page=1&size=50   (corridas sueltas, sin textos pesados)",
        "GET /api/bitacora-ia/corridas/{id}   (corrida completa: prompt, contexto enviado, HC legible, tools, respuesta cruda)",
        "POST /api/bitacora-ia/reprocesos   body {corridas:[ids], instrucciones?:texto, conMemoria?:false}   (reenvia el MISMO contexto con las instrucciones actuales o las indicadas; consume tokens; max 300; no toca la HC)",
        "GET /api/bitacora-ia/reprocesos/{id}?crudo=1   (avance + matriz original -> nuevo + detalle por corrida)",
        "DELETE /api/bitacora-ia/reprocesos/{id}   (cancela el lote en curso)",
    },
    alertas = new
    {
        NuevoSinCambio = "Incoherencia: hallazgo nuevo sobre algo que no cambio (no lo marco en intentos anteriores)",
        ContradiceSugerencia = "Incoherencia: vuelve a marcar un campo donde el profesional copio su propia sugerencia",
        RepiteTrasCorregir = "Para revisar (no cuenta como incoherencia): insiste en el hallazgo aunque el campo se corrigio",
        nota = "senales.total = NuevoSinCambio + ContradiceSugerencia",
    },
}));
bitacoraApi.MapGet("/resumen", async (HttpContext http, Visal.Application.Revision.Bitacora.IBitacoraIaService svc, CancellationToken ct)
    => Results.Json(await svc.ResumenAsync(BitacoraTenant(http), BitacoraFiltroDe(http.Request), ct)));
bitacoraApi.MapGet("/historias", async (HttpContext http, Visal.Application.Revision.Bitacora.IBitacoraIaService svc, CancellationToken ct)
    => Results.Json(await svc.ListarHistoriasAsync(BitacoraTenant(http), BitacoraFiltroDe(http.Request),
        BitacoraInt(http.Request, "page", 1), BitacoraInt(http.Request, "size", 50), ct)));
bitacoraApi.MapGet("/historias/{hc}", async (string hc, HttpContext http, Visal.Application.Revision.Bitacora.IBitacoraIaService svc, CancellationToken ct)
    => await svc.DetalleHistoriaAsync(BitacoraTenant(http), hc, ct) is { } d
        ? Results.Json(d)
        : Results.Json(new { error = "No hay corridas del auditor IA para esa historia." }, statusCode: 404));
bitacoraApi.MapGet("/corridas", async (HttpContext http, Visal.Application.Revision.Bitacora.IBitacoraIaService svc, CancellationToken ct)
    => Results.Json(await svc.ListarCorridasAsync(BitacoraTenant(http), BitacoraFiltroDe(http.Request),
        BitacoraInt(http.Request, "page", 1), BitacoraInt(http.Request, "size", 50), ct)));
bitacoraApi.MapGet("/corridas/{id:guid}", async (Guid id, HttpContext http, Visal.Application.Revision.Bitacora.IBitacoraIaService svc, CancellationToken ct)
    => await svc.CorridaAsync(BitacoraTenant(http), id, ct) is { } d
        ? Results.Json(d)
        : Results.Json(new { error = "Corrida no encontrada." }, statusCode: 404));

// Reproceso (experimento de instrucciones): es la UNICA parte de esta API que consume tokens. Reenvia
// el contexto guardado de cada corrida al agente; no escribe en la HC ni en el ciclo de revision.
bitacoraApi.MapPost("/reprocesos", (Visal.SuperAdmin.Revision.ReprocesoIaBody body, HttpContext http, Visal.SuperAdmin.Revision.ReprocesoIaJobs jobs) =>
{
    var (lote, error) = jobs.Iniciar(BitacoraTenant(http), body.Corridas ?? new List<Guid>(), body.Instrucciones, body.ConMemoria);
    return lote is null
        ? Results.Json(new { error }, statusCode: 400)
        : Results.Json(new { id = lote.Id, total = lote.Total, estado = lote.Estado }, statusCode: 202);
});
bitacoraApi.MapGet("/reprocesos/{id:guid}", (Guid id, HttpContext http, Visal.SuperAdmin.Revision.ReprocesoIaJobs jobs)
    => jobs.Obtener(BitacoraTenant(http), id) is { } l
        ? Results.Json(Visal.SuperAdmin.Revision.ReprocesoIaJobs.Vista(l, http.Request.Query["crudo"] == "1"))
        : Results.Json(new { error = "Lote no encontrado (los lotes viven en memoria 24 h y se pierden si la app se reinicia)." }, statusCode: 404));
bitacoraApi.MapDelete("/reprocesos/{id:guid}", (Guid id, HttpContext http, Visal.SuperAdmin.Revision.ReprocesoIaJobs jobs)
    => jobs.Cancelar(BitacoraTenant(http), id)
        ? Results.Json(new { ok = true })
        : Results.Json(new { error = "Lote no encontrado o ya terminado." }, statusCode: 404));

// Webhook publico de formularios web (WordPress: Contactanos + PQRS). El token va EN LA URL
// porque el webhook de Elementor no envia headers custom de forma fiable; identifica y autentica
// al tenant (TenantFormWebhookConfig, secreto distinto del API key de leads). Crea una tarjeta en
// la etapa "PQRS" del embudo. Acepta application/x-www-form-urlencoded (Elementor) y application/json.
// El token NO se loggea. Ver ADR docs/decisiones/0009.
app.MapPost("/webhooks/formularios/{token}", async (
    string token,
    HttpRequest request,
    Microsoft.Extensions.Caching.Memory.IMemoryCache cache,
    Visal.Application.Tenancy.IFormWebhookService svc,
    CancellationToken ct) =>
{
    // Rate limiting basico: ventana fija por IP (defensa ante flood / adivinanza de token).
    var ip = request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    var bucket = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmm");
    var rlKey = $"formwh-rl:{ip}:{bucket}";
    var count = cache.TryGetValue(rlKey, out var existing) && existing is int c ? c : 0;
    if (count >= 60) { return Results.StatusCode(429); }
    using (var rlEntry = cache.CreateEntry(rlKey))
    {
        rlEntry.Value = count + 1;
        rlEntry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
    }

    // Cuerpo crudo: el servicio decide form-urlencoded vs JSON (no dependemos del binding automatico).
    string bodyText;
    using (var reader = new StreamReader(request.Body, System.Text.Encoding.UTF8))
    {
        bodyText = await reader.ReadToEndAsync(ct);
    }

    var result = await svc.ProcessAsync(token, request.ContentType, bodyText, ct);
    return result.StatusCode switch
    {
        // Elementor Pro 3.0.6 valida estrictamente HTTP == 200: con cualquier otro
        // 2xx (incluido 201) muestra "Webhook Error" al usuario aunque la tarjeta se
        // haya creado. Por eso la creacion exitosa (el servicio devuelve 201) se
        // responde como 200. Body sin cambios. El duplicado ya era 200; los errores
        // (400 sin nombre, 401 token invalido, 429 rate limit) se mantienen.
        201 => Results.Json(new { ok = true, cardId = result.CardId }, statusCode: 200),
        200 => Results.Json(new { ok = true, cardId = result.CardId, duplicate = true }, statusCode: 200),
        401 => Results.Json(new { error = result.Error }, statusCode: 401),
        429 => Results.StatusCode(429),
        _ => Results.Json(new { ok = false, error = result.Error }, statusCode: result.StatusCode),
    };
}).AllowAnonymous().DisableAntiforgery();

// Pagina publica de la cotizacion de un lead (HTML del diseno con los datos del lead). La usa el
// boton "Ver cotizacion" y tambien el render de PDF (Chromium navega aqui). Clave: el id del lead.
app.MapGet("/cotizacion/{leadId:guid}", async (
    Guid leadId,
    [FromQuery] Guid? templateId,
    Visal.Application.Tenancy.IQuoteRenderService render,
    CancellationToken ct) =>
{
    var html = await render.RenderHtmlAsync(leadId, templateId, ct);
    return html is null ? Results.NotFound() : Results.Content(html, "text/html; charset=utf-8");
}).AllowAnonymous();

// PDF de la cotizacion (render headless de la pagina anterior). Para descargar/ver como PDF.
app.MapGet("/cotizacion/{leadId:guid}/pdf", async (
    Guid leadId,
    [FromQuery] Guid? templateId,
    HttpRequest httpReq,
    Visal.Application.Common.IQuotePdfRenderer pdf,
    CancellationToken ct) =>
{
    // Chromium corre en el MISMO contenedor que la app: navega al loopback interno (Kestrel escucha
    // en ASPNETCORE_HTTP_PORTS), no al dominio publico. El contenedor no puede alcanzar su propia URL
    // publica desde adentro (hairpin) y GoToAsync expira. La pagina /cotizacion es AllowAnonymous.
    var port = (Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS") ?? "8080").Split(';', ',')[0].Trim();
    var url = $"http://localhost:{port}/cotizacion/{leadId}" + (templateId is Guid t ? $"?templateId={t}" : "");
    var bytes = await pdf.RenderUrlToPdfAsync(url, ct);
    return bytes.Length == 0 ? Results.NotFound() : Results.File(bytes, "application/pdf", $"cotizacion-{leadId}.pdf");
}).AllowAnonymous();

// Descarga del comprobante de pago (PDF). Solo pagos aprobados; el usuario de agencia solo
// puede descargar comprobantes de su propio tenant; el operador de plataforma puede cualquiera.
app.MapGet("/comprobante/{paymentId:guid}", async (
    Guid paymentId,
    HttpContext http,
    Visal.Application.Admin.IPaymentReceiptService receipts) =>
{
    var receipt = await receipts.GenerateAsync(paymentId);
    if (receipt is null)
    {
        return Results.NotFound();
    }

    var isOperator = http.User.FindFirst("platform_role") is not null;
    var ownsTenant = Guid.TryParse(http.User.FindFirst("tenant_id")?.Value, out var tid) && tid == receipt.TenantId;
    if (!isOperator && !ownsTenant)
    {
        return Results.Forbid();
    }

    return Results.File(receipt.Content, "application/pdf", receipt.FileName);
}).RequireAuthorization();

// Mintea un token de un solo uso para renderizar SOLO el formulario de una HC en
// /p/hc-form/{hcId}?t=... (lo usa el generador de Cuenta medica; tambien util para
// validar el render). Solo si la HC existe en el tenant del usuario (query filter).
app.MapGet("/facturacion/hc-print-token/{hcId:guid}", async (
    Guid hcId,
    Visal.Application.Common.ITenantContext tenant,
    Visal.Application.Common.IApplicationDbContext db,
    Visal.SuperAdmin.Facturacion.IHcPrintTokenStore tokens,
    CancellationToken ct) =>
{
    if (tenant.TenantId is not Guid) { return Results.Unauthorized(); }
    var existe = await db.HistoriasClinicas.AsNoTracking()
        .AnyAsync(h => h.Id == hcId, ct);
    if (!existe) { return Results.NotFound(); }
    var token = tokens.Mint(hcId, tenant.TenantId.Value);
    return Results.Json(new { token, url = $"/p/hc-form/{hcId}?t={token}" });
}).RequireAuthorization();

// Webhook crudo de Evolution: traduce el evento, deduce el tenant del nombre de instancia,
// valida un token global y persiste el entrante (con difusion SignalR en este mismo proceso).
app.MapPost("/webhooks/evolution", async (
    HttpRequest request,
    IApplicationDbContext db,
    Visal.Application.Tenancy.IChatIngestService ingest,
    CancellationToken ct) =>
{
    var master = await db.EvolutionMasterConfigs.FirstOrDefaultAsync(ct);
    var expected = master?.WebhookToken
        ?? Environment.GetEnvironmentVariable("VISAL_EVOLUTION_WEBHOOK_TOKEN");
    if (string.IsNullOrEmpty(expected)) { return Results.StatusCode(503); }

    var provided = request.Headers["x-webhook-token"].ToString();
    if (string.IsNullOrEmpty(provided)) { provided = request.Query["token"].ToString(); }
    if (!string.Equals(provided, expected, StringComparison.Ordinal)) { return Results.Unauthorized(); }

    using var doc = await System.Text.Json.JsonDocument.ParseAsync(request.Body, cancellationToken: ct);
    var parsed = Visal.SuperAdmin.RealTime.EvolutionWebhookParser.Parse(doc.RootElement);
    if (parsed is null) { return Results.Ok(new { status = "ignored" }); }

    var result = await ingest.IngestTrustedAsync(parsed.TenantId, parsed.Payload, ct);
    return result == Visal.Application.Tenancy.ChatIngestResult.Duplicate
        ? Results.Ok(new { status = "duplicate" })
        : Results.Accepted();
}).AllowAnonymous().DisableAntiforgery();

// Webhook Gupshup por linea. A diferencia del Evolution (que trae el nombre
// de instancia y valida contra un token global), Gupshup no manda
// identificacion en el payload -- por eso identificamos + autenticamos con
// un token opaco unico por linea en el path: /webhooks/gupshup/{token}.
// Si coincide con WhatsAppLine.InboundToken, la linea nos da el TenantId y
// pasamos a IngestTrustedAsync. Regenerable desde /lineas si se filtra
// (rota sin tocar la App de Gupshup). Ningun error 5xx: acusamos 200/401
// rapido para que Gupshup no reintente ni llene el log.
app.MapPost("/webhooks/gupshup/{token}", async (
    string token,
    HttpRequest request,
    IApplicationDbContext db,
    Visal.Application.Tenancy.IChatIngestService ingest,
    Visal.Application.Tenancy.IFirmaRemotaService firma,
    Visal.Application.Tenancy.Alertas.IAlertaInformeAutoResponder alertaInforme,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(token) || token.Length > 128) { return Results.Unauthorized(); }
    var line = await db.WhatsAppLines
        .IgnoreQueryFilters()
        .FirstOrDefaultAsync(l => l.InboundToken == token, ct);
    if (line is null) { return Results.Unauthorized(); }

    using var doc = await System.Text.Json.JsonDocument.ParseAsync(request.Body, cancellationToken: ct);

    var payload = Visal.SuperAdmin.RealTime.GupshupWebhookParser.Parse(doc.RootElement);
    if (payload is null) { return Results.Ok(new { status = "ignored" }); }

    var result = await ingest.IngestTrustedAsync(line.TenantId, payload, ct);

    // Auto-respuesta a la plantilla de firma remota: si el destinatario respondio
    // al Quick Reply o mando un afirmativo con keyword ("si", "enviar", "enlace",
    // "link") Y tiene una solicitud pendiente, respondemos con el link automatico.
    // El operador no tiene que reabrir el modal "Solicitar firmas".
    // Nota: idempotencia + dedupe viven adentro de AutoResponderConLinkAsync.
    if (result == Visal.Application.Tenancy.ChatIngestResult.Accepted
        && EsRespuestaAfirmativaFirma(payload.MessageType, payload.Body))
    {
        var baseUri = $"{request.Scheme}://{request.Host.Value}";
        var firmaEnviadas = await firma.AutoResponderConLinkAsync(line.TenantId, payload.ContactPhone, line.Id, baseUri, ct);
        // Si no habia una solicitud de firma pendiente, pero el telefono recibio una
        // alerta por WhatsApp reciente, el afirmativo se interpreta como "quiero el
        // informe" y respondemos con el enlace del mini-informe de terapias pendientes.
        if (firmaEnviadas == 0)
        {
            // Un clic de BOTON de nuestra plantilla (button_reply) dispara el enlace
            // aunque el numero no tenga alerta previa en el outbox (funciona con "Enviar
            // test" y con emision a telefono de prueba). Una respuesta de TEXTO sigue
            // exigiendo alerta previa para no responder a chats sueltos.
            var esBoton = string.Equals(payload.MessageType, "button_reply", StringComparison.OrdinalIgnoreCase);
            _ = await alertaInforme.ResponderInformeSiAplicaAsync(line.TenantId, payload.ContactPhone, line.Id, baseUri, exigirAlertaPrevia: !esBoton, ct: ct);
        }
    }

    return result == Visal.Application.Tenancy.ChatIngestResult.Duplicate
        ? Results.Ok(new { status = "duplicate" })
        : Results.Accepted();
}).AllowAnonymous().DisableAntiforgery();

// Webhook de Retell (llamadas de voz IA). Auth por token opaco en la ruta
// (mismo patron que el webhook de Gupshup): /webhooks/retell/{token} debe
// coincidir con RETELL_WEBHOOK_TOKEN. Leemos el raw body (para poder verificar
// x-retell-signature a futuro) y respondemos 200 rapido para no provocar
// reintentos del proveedor. El servicio busca la llamada por call_id.
app.MapPost("/webhooks/retell/{token}", async (
    string token,
    HttpRequest request,
    IApplicationDbContext db,
    Visal.Application.Voz.IVozLlamadaService voz,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(token) || token.Length > 64) { return Results.Unauthorized(); }
    // El token identifica a la agencia (una fila por tenant). Sin filtro de tenant.
    var existe = await db.TenantRetellConfigs.IgnoreQueryFilters()
        .AnyAsync(c => c.WebhookToken == token, ct);
    if (!existe) { return Results.Unauthorized(); }

    string raw;
    using (var reader = new StreamReader(request.Body))
    {
        raw = await reader.ReadToEndAsync(ct);
    }

    var evento = Visal.Application.Voz.RetellWebhookParser.Parse(raw);
    if (evento is null) { return Results.Ok(new { status = "ignored" }); }

    try { await voz.ProcesarWebhookEventoAsync(evento, ct); }
    catch { /* nunca 5xx a Retell: evitamos reintentos en bucle */ }

    return Results.Ok(new { status = "ok" });
}).AllowAnonymous().DisableAntiforgery();

// Heuristica de afirmativo para auto-responder con el link de firma. Cubre:
//   - Quick Reply de plantillas HSM (parser marca messageType=button_reply).
//   - Respuestas de texto libre: "si", "sí", "si enviar", "enviar enlace",
//     "enviar link", "envieme el link", "link por favor", etc.
// Deliberadamente laxo: es mejor auto-responder de mas (el link igual esta
// pendiente para el paciente) que dejarlo esperando.
static bool EsRespuestaAfirmativaFirma(string? messageType, string body)
{
    if (string.Equals(messageType, "button_reply", StringComparison.OrdinalIgnoreCase))
    {
        return true;
    }
    if (string.IsNullOrWhiteSpace(body)) { return false; }
    var norm = body.Trim().ToLowerInvariant();
    // Match por keywords aisladas para no gatillar en "no envien link" o similar.
    string[] keywords = { "enlace", "link", "envienlace", "envieme", "enviar" };
    string[] afirmativos = { "si", "sí", "yes", "ok", "listo", "acepto", "claro" };
    if (keywords.Any(k => norm.Contains(k))) { return true; }
    // "si" solo lo aceptamos como afirmativo si es palabra corta (<=15 chars)
    // para no matchear frases como "no siga con eso" o "prosiga".
    if (norm.Length <= 15 && afirmativos.Any(a => norm == a || norm.StartsWith(a + " ") || norm.StartsWith(a + ","))) { return true; }
    return false;
}

// Endpoint publico que recibe la firma capturada en el celular del paciente.
// La pagina /firma/{token} la sirve la propia app Blazor (componente FirmaPacienteRemota).
// La submission usa este POST API porque persistir desde el Blazor anonimo sin tenant
// scope era enredado: con un POST plano es trivial.
// Plantilla del import de pacientes en /admision. 51 columnas que cubren
// TODOS los campos del SavePacienteRequest. Donde tiene sentido, hay tabs
// auxiliares con dropdowns (Sedes, Aseguradoras, Catalogos por tipo, Pais)
// para evitar errores tipograficos. El parser en Admision.razor resuelve
// nombres a IDs via lookups y deja warnings en el log para los que no
// matchean.
app.MapGet("/api/pacientes/plantilla.xlsx", async (
    Visal.Application.Tenancy.ISucursalService sucSvc,
    Visal.Application.Tenancy.IAseguradoraService aseSvc,
    Visal.Application.Tenancy.ICatalogoPacienteService catSvc,
    Visal.Application.Tenancy.IGeografiaService geoSvc,
    CancellationToken ct) =>
{
    using var wb = new ClosedXML.Excel.XLWorkbook();
    var ws = wb.AddWorksheet("Pacientes");

    // 51 columnas. Agrupadas por seccion: Identificacion, Caracteristicas,
    // Contacto, Geografia, Admin PAD, Clasificacion, Diagnostico, Tutela,
    // Contratos, Sede, Emergencia, Activo.
    var headers = new[]
    {
        // A-H Identificacion (1-8)
        "No documento", "Tipo doc", "Primer Nombre", "Segundo Nombre",
        "Primer Apellido", "Segundo Apellido", "Fecha nacimiento", "Edad",
        // I-O Caracteristicas (9-15)
        "Sexo", "Estado civil", "Grupo Rh", "Zona", "Regimen", "Estrato", "Ocupacion",
        // P-T Contacto (16-20)
        "Cod pais tel", "Telefono", "Email", "Direccion", "Barrio",
        // U-Y Geografia (21-25)
        "Pais residencia", "Pais origen", "Departamento", "Municipio", "Ciudad",
        // Z-AG Admin PAD (26-33)
        "Aseguradora", "IPS Que Comenta", "Codigo aceptacion", "Fecha comentan",
        "Fecha ingreso PAD", "Fecha egreso PAD", "Dias estancia", "Op ingreso dias",
        // AH-AM Clasificacion (34-39)
        "Incapacidad", "Tipo usuario", "Estado", "Clasificacion paciente",
        "Clasificacion grupo patologia", "Med contratado",
        // AN-AO Diagnostico (40-41)
        "CIE codigo", "Diagnostico principal",
        // AP-AQ Tutela (42-43)
        "Tutela", "Tipo tutela",
        // AR-AT Contratos (44-46)
        "Contrato 1", "Contrato 2", "Contrato 3",
        // AU Sede (47)
        "Sede atencion",
        // AV-AX Emergencia (48-50)
        "Emergencia nombre", "Emergencia parentesco", "Emergencia telefono",
        // AY Activo (51)
        "Activo"
    };
    for (var i = 0; i < headers.Length; i++)
    {
        ws.Cell(1, i + 1).Value = headers[i];
        ws.Cell(1, i + 1).Style.Font.Bold = true;
        ws.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#1565C0");
        ws.Cell(1, i + 1).Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
        ws.Cell(1, i + 1).Style.Alignment.WrapText = true;
    }
    ws.Row(1).Height = 30;

    // Cargar catalogos en paralelo (cada uno es una query independiente).
    var sedes = await sucSvc.ListAsync(soloActivas: true, ct);
    var aseguradoras = await aseSvc.ListAseguradorasAsync(ct: ct);
    var tiposUsuario = await catSvc.ListAsync(Visal.Domain.Enums.CatalogoPacienteTipo.TipoUsuario, ct);
    var clasifPac = await catSvc.ListAsync(Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionPaciente, ct);
    var clasifGrp = await catSvc.ListAsync(Visal.Domain.Enums.CatalogoPacienteTipo.ClasificacionGrupoPatologia, ct);
    var tiposTutela = await catSvc.ListAsync(Visal.Domain.Enums.CatalogoPacienteTipo.TipoTutela, ct);
    var medsContratados = await catSvc.ListAsync(Visal.Domain.Enums.CatalogoPacienteTipo.MedContratado, ct);
    var paises = await geoSvc.ListPaisesAsync(ct);

    var primeraSede = sedes.FirstOrDefault()?.Nombre ?? "";
    var primeraAse = aseguradoras.FirstOrDefault()?.Nombre ?? "";
    var primerPais = paises.FirstOrDefault(p => p.Codigo?.Equals("CO", StringComparison.OrdinalIgnoreCase) == true)?.Nombre
                     ?? paises.FirstOrDefault()?.Nombre ?? "COLOMBIA";

    // 3 filas de ejemplo. Solo identificacion + caracteristicas + contacto
    // basico. El resto se deja vacio para que el usuario ponga sus datos.
    var ejemplos = new object?[][]
    {
        new object?[] {
            "1010101010", "CC", "JUAN", "CARLOS", "PEREZ", "MOLINA", "22/11/1978", null,
            "MASCULINO", "CASADO", "O+", "URBANA", "CONTRIBUTIVO", "3", "OPERARIO",
            "+57", "3001234567", "juan.perez@ejemplo.com", "Cra 50 # 12-08 Apt 502", "EL POBLADO",
            primerPais, primerPais, "", "", "CALI",
            primeraAse, primeraAse, "ACE-12345", "10/06/2026",
            "12/06/2026", "", "30", "0",
            "NO", "", "", "", "", "",
            "I50.0", "Insuficiencia cardiaca congestiva",
            "NO", "",
            "", "", "",
            primeraSede,
            "MARIA PEREZ", "ESPOSA", "3001234999",
            "SI"
        },
        new object?[] {
            "38945877", "CC", "GRACIELA", "", "GOMEZ", "GOMEZ", "15/03/1965", null,
            "FEMENINO", "VIUDA", "A+", "URBANA", "SUBSIDIADO", "2", "AMA DE CASA",
            "+57", "3119876543", "g.gomez@ejemplo.com", "Calle 5 # 23-15", "EL PRADO",
            primerPais, primerPais, "", "", "CALI",
            "", "", "", "",
            "", "", "", "",
            "NO", "", "", "", "", "",
            "", "",
            "NO", "",
            "", "", "",
            primeraSede,
            "PEDRO GOMEZ", "HIJO", "3119876544",
            "SI"
        },
        new object?[] {
            "1144099887", "CC", "MARIA", "FERNANDA", "GOMEZ", "", "08/07/1992", null,
            "FEMENINO", "SOLTERA", "B+", "URBANA", "CONTRIBUTIVO", "4", "INGENIERA",
            "+57", "3155551122", "maria.gomez@ejemplo.com", "Av 6N # 45-12", "GRANADA",
            primerPais, primerPais, "", "", "SANTIAGO DE CALI",
            "", "", "", "",
            "", "", "", "",
            "NO", "", "", "", "", "",
            "", "",
            "NO", "",
            "", "", "",
            primeraSede,
            "ANA GOMEZ", "MADRE", "3155551133",
            "SI"
        }
    };
    for (var r = 0; r < ejemplos.Length; r++)
    {
        for (var c = 0; c < ejemplos[r].Length; c++)
        {
            ws.Cell(r + 2, c + 1).Value = ejemplos[r][c]?.ToString();
        }
    }

    // Tabs auxiliares + data validations. Solo se crean si el catalogo tiene
    // contenido para no contaminar el archivo con hojas vacias.
    static void AgregarLookupSheet(ClosedXML.Excel.XLWorkbook workbook,
        ClosedXML.Excel.IXLWorksheet hoja, string nombre, string titulo,
        IReadOnlyList<string> valores, string colLetra)
    {
        if (valores.Count == 0) { return; }
        var aux = workbook.AddWorksheet(nombre);
        aux.Cell(1, 1).Value = titulo;
        aux.Cell(1, 1).Style.Font.Bold = true;
        for (var i = 0; i < valores.Count; i++) { aux.Cell(i + 2, 1).Value = valores[i]; }
        aux.Columns().AdjustToContents();

        var rango = $"{nombre}!$A$2:$A${valores.Count + 1}";
        var val = hoja.Range($"{colLetra}2:{colLetra}500").CreateDataValidation();
        val.List(rango);
        val.IgnoreBlanks = true;
        val.InCellDropdown = true;
        val.ErrorStyle = ClosedXML.Excel.XLErrorStyle.Warning;
        val.ErrorTitle = $"{titulo} no esta en la lista";
        val.ErrorMessage = $"Selecciona un valor de la lista (tab '{nombre}') o ignora si quieres dejarlo vacio.";
    }

    AgregarLookupSheet(wb, ws, "Sedes", "Sedes activas del tenant",
        sedes.Select(s => s.Nombre).ToList(), "AU");
    AgregarLookupSheet(wb, ws, "Aseguradoras", "Aseguradoras del tenant",
        aseguradoras.Select(a => a.Nombre).ToList(), "Z");
    AgregarLookupSheet(wb, ws, "IPS_Comenta", "IPS Que Comenta (mismo catalogo que Aseguradoras)",
        aseguradoras.Select(a => a.Nombre).ToList(), "AA");
    AgregarLookupSheet(wb, ws, "TiposUsuario", "Tipos de usuario",
        tiposUsuario.Select(c => c.Nombre).ToList(), "AI");
    AgregarLookupSheet(wb, ws, "ClasifPaciente", "Clasificacion paciente",
        clasifPac.Select(c => c.Nombre).ToList(), "AK");
    AgregarLookupSheet(wb, ws, "ClasifGrupo", "Clasificacion grupo patologia",
        clasifGrp.Select(c => c.Nombre).ToList(), "AL");
    AgregarLookupSheet(wb, ws, "TiposTutela", "Tipos de tutela",
        tiposTutela.Select(c => c.Nombre).ToList(), "AQ");
    AgregarLookupSheet(wb, ws, "MedContratado", "Medicamentos contratados",
        medsContratados.Select(c => c.Nombre).ToList(), "AM");
    AgregarLookupSheet(wb, ws, "Paises", "Paises",
        paises.Select(p => p.Nombre).ToList(), "U");
    AgregarLookupSheet(wb, ws, "Paises2", "Paises (origen)",
        paises.Select(p => p.Nombre).ToList(), "V");

    // Instrucciones al final de la hoja, debajo de las filas de ejemplo.
    var info = 2 + ejemplos.Length + 1;
    ws.Cell(info, 1).Value = "Instrucciones:";
    ws.Cell(info, 1).Style.Font.Bold = true;
    ws.Cell(info + 1, 1).Value = "1. Una fila por paciente. Las filas de ejemplo pueden borrarse antes de importar.";
    ws.Cell(info + 2, 1).Value = "2. Tipo doc: CC / CE / TI / PA / RC / NIT.";
    ws.Cell(info + 3, 1).Value = "3. Fechas: formato dd/mm/aaaa o celda tipo fecha de Excel.";
    ws.Cell(info + 4, 1).Value = "4. Sexo: MASCULINO / FEMENINO / OTRO. Zona: URBANA / RURAL. Incapacidad/Tutela/Activo: SI / NO.";
    ws.Cell(info + 5, 1).Value = "5. Columnas con dropdown (tabs auxiliares): Aseguradora (Z), IPS Que Comenta (AA), Tipo usuario (AI), Clasif paciente (AK), Clasif grupo (AL), Med contratado (AM), Tipo tutela (AQ), Sede (AU), Paises (U y V).";
    ws.Cell(info + 6, 1).Value = "6. Departamento (W), Municipio (X), Ciudad (Y), Contratos (AR-AT) y CIE codigo (AN): texto libre. Se resuelven por nombre/codigo; los que no matcheen quedan vacios y aparecen en el log.";
    ws.Cell(info + 7, 1).Value = "7. Documento duplicado => upsert (se actualiza el paciente existente).";
    ws.Cell(info + 8, 1).Value = "8. Edad (H): si la dejas vacia se calcula desde la fecha de nacimiento.";

    ws.Columns().AdjustToContents();
    // Forzar ancho minimo a las columnas para que se vea el header en wrap.
    for (var i = 1; i <= headers.Length; i++)
    {
        if (ws.Column(i).Width < 12) { ws.Column(i).Width = 14; }
    }

    using var ms = new MemoryStream();
    wb.SaveAs(ms);
    return Results.File(ms.ToArray(),
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "plantilla-pacientes.xlsx");
}).RequireAuthorization();

// Genera al vuelo un .xlsx con la plantilla esperada por el import de
// profesionales (mismas 12 columnas que CfgProfesionales.OnExcelSelected
// consume). Es minimal: header + una fila de ejemplo + comentario explicativo.
app.MapGet("/api/profesionales/plantilla.xlsx", () =>
{
    using var wb = new ClosedXML.Excel.XLWorkbook();
    var ws = wb.AddWorksheet("Profesionales");

    var headers = new[]
    {
        "No documento", "Tipo documento", "Primer Nombre", "Segundo Nombre",
        "Primer apellido", "Segundo apellido", "Tipo profesional", "Registro medico",
        "Ciudad", "Celular", "SubCategoria", "Firma",
        "Rol"
    };
    for (var i = 0; i < headers.Length; i++)
    {
        ws.Cell(1, i + 1).Value = headers[i];
        ws.Cell(1, i + 1).Style.Font.Bold = true;
        ws.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#1565C0");
        ws.Cell(1, i + 1).Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
    }
    var ejemplo = new object[] {
        "1010101010", "CC", "JUAN", "CARLOS", "PEREZ", "MOLINA",
        "ENFERMERIA", "RM-12345", "CALI", "300 1234567", "AUX ENFERMERIA", "",
        "Coordinador"
    };
    for (var i = 0; i < ejemplo.Length; i++) { ws.Cell(2, i + 1).Value = ejemplo[i]?.ToString(); }

    ws.Cell(4, 1).Value = "Instrucciones:";
    ws.Cell(4, 1).Style.Font.Bold = true;
    ws.Cell(5, 1).Value = "1. Una fila por profesional (la fila 2 es solo un ejemplo, puedes borrarla).";
    ws.Cell(6, 1).Value = "2. 'Tipo profesional' y 'SubCategoria' deben existir en los catalogos del sistema.";
    ws.Cell(7, 1).Value = "3. 'Firma' (col 12): pega la imagen DENTRO de la celda. El importador la extrae como PNG.";
    ws.Cell(8, 1).Value = "4. Documentos repetidos hacen upsert; si la firma viene vacia se preserva la actual.";
    ws.Cell(9, 1).Value = "5. 'Rol' (col 13): nombre EXACTO de un rol existente. Si el rol NO existe, el profesional se importa pero NO se crea usuario de login.";

    ws.Columns().AdjustToContents();

    using var ms = new MemoryStream();
    wb.SaveAs(ms);
    return Results.File(ms.ToArray(),
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "plantilla-profesionales.xlsx");
}).RequireAuthorization();

// Plantilla del import de la Base de datos Diagnosticos. Compatible con el
// Excel TablaReferencia_CUPSRips (usa columna "Tabla" -> Fuente) y con listados
// simples de CIE-10/CIE-11. Requiere Codigo + Nombre; el resto es opcional.
app.MapGet("/api/diagnosticos/plantilla.xlsx", () =>
{
    using var wb = new ClosedXML.Excel.XLWorkbook();
    var ws = wb.AddWorksheet("Diagnosticos");

    var headers = new[] { "Codigo", "Nombre", "Descripcion", "Habilitado", "Fuente" };
    for (var i = 0; i < headers.Length; i++)
    {
        ws.Cell(1, i + 1).Value = headers[i];
        ws.Cell(1, i + 1).Style.Font.Bold = true;
        ws.Cell(1, i + 1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#1565C0");
        ws.Cell(1, i + 1).Style.Font.FontColor = ClosedXML.Excel.XLColor.White;
    }
    var ejemplos = new object[,]
    {
        { "A00.0",  "COLERA DEBIDO A VIBRIO CHOLERAE 01",   "Enfermedades infecciosas intestinales", "SI", "CIE10" },
        { "010100", "PUNCION CISTERNAL SOD",                "SECCION 00 PROCEDIMIENTOS QUIRURGICOS", "SI", "CUPSRips" }
    };
    for (var r = 0; r < ejemplos.GetLength(0); r++)
        for (var c = 0; c < ejemplos.GetLength(1); c++)
            ws.Cell(2 + r, c + 1).Value = ejemplos[r, c]?.ToString();

    ws.Cell(5, 1).Value = "Instrucciones:";
    ws.Cell(5, 1).Style.Font.Bold = true;
    ws.Cell(6, 1).Value = "1. 'Codigo' y 'Nombre' son obligatorios. El resto puede quedar vacio.";
    ws.Cell(7, 1).Value = "2. 'Habilitado' acepta SI/NO, TRUE/FALSE o 1/0. Vacio = SI.";
    ws.Cell(8, 1).Value = "3. 'Fuente' es libre (CIE10, CIE11, CUPSRips, PROPIA...). Sirve para filtrar por tipo.";
    ws.Cell(9, 1).Value = "4. Si un codigo ya existe en la BD se ACTUALIZA; si no existe se INSERTA.";
    ws.Cell(10, 1).Value = "5. Este importador tolera el Excel TablaReferencia_CUPSRips: usa la columna 'Tabla' como Fuente automaticamente.";

    ws.Columns().AdjustToContents();

    using var ms = new MemoryStream();
    wb.SaveAs(ms);
    return Results.File(ms.ToArray(),
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        "plantilla-diagnosticos.xlsx");
}).RequireAuthorization();

// Plantilla del import de catalogos de servicios (Codigo, Nombre). Un solo
// endpoint sirve las 4 (RxImagenologia, Laboratorio, ServicioGeneral, Insumo);
// el header del Excel cambia levemente segun el tipo, pero el parser en la
// pagina solo lee columnas 1 y 2.
app.MapGet("/api/catalogo-servicios/plantilla.xlsx", (Visal.Domain.Enums.TipoCatalogoServicio tipo) =>
{
    using var wb = new ClosedXML.Excel.XLWorkbook();
    var (nombreHoja, titulo) = tipo switch
    {
        Visal.Domain.Enums.TipoCatalogoServicio.RxImagenologia  => ("RX Imagenologia",  "Codigo/Nombre CUPS de imagenologia"),
        Visal.Domain.Enums.TipoCatalogoServicio.Laboratorio     => ("Laboratorios",     "Codigo/Nombre CUPS de laboratorios"),
        Visal.Domain.Enums.TipoCatalogoServicio.ServicioGeneral => ("Servicios",        "Codigo/Nombre CUPS de servicios"),
        Visal.Domain.Enums.TipoCatalogoServicio.Insumo          => ("Insumos",          "Codigo/Nombre del insumo"),
        _ => ("Catalogo", "Codigo/Nombre")
    };
    var ws = wb.AddWorksheet(nombreHoja);
    ws.Cell(1, 1).Value = "Codigo";
    ws.Cell(1, 2).Value = "Nombre";
    ws.Row(1).Style.Font.Bold = true;
    ws.Row(1).Style.Fill.BackgroundColor = ClosedXML.Excel.XLColor.FromHtml("#1565C0");
    ws.Row(1).Style.Font.FontColor = ClosedXML.Excel.XLColor.White;

    ws.Cell(2, 1).Value = "870001";
    ws.Cell(2, 2).Value = "EJEMPLO — reemplaza con tus filas reales";
    ws.Cell(4, 1).Value = "Instrucciones:";
    ws.Cell(4, 1).Style.Font.Bold = true;
    ws.Cell(5, 1).Value = "1. Columna A: codigo unico. Columna B: nombre.";
    ws.Cell(6, 1).Value = "2. La primera fila es el header (no la borres).";
    ws.Cell(7, 1).Value = "3. Codigo duplicado => upsert (actualiza el nombre).";
    ws.Cell(8, 1).Value = $"4. Contenido esperado: {titulo}.";
    ws.Columns().AdjustToContents();
    using var ms = new MemoryStream();
    wb.SaveAs(ms);
    var fileName = tipo switch
    {
        Visal.Domain.Enums.TipoCatalogoServicio.RxImagenologia  => "plantilla-rx-imagenologia.xlsx",
        Visal.Domain.Enums.TipoCatalogoServicio.Laboratorio     => "plantilla-laboratorios.xlsx",
        Visal.Domain.Enums.TipoCatalogoServicio.ServicioGeneral => "plantilla-servicios.xlsx",
        Visal.Domain.Enums.TipoCatalogoServicio.Insumo          => "plantilla-insumos.xlsx",
        _ => "plantilla-catalogo.xlsx"
    };
    return Results.File(ms.ToArray(),
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        fileName);
}).RequireAuthorization();

app.MapPost("/api/firma/{token}/submit", async (
    string token,
    SubmitFirmaPayload payload,
    Visal.Application.Tenancy.IFirmaRemotaService svc,
    CancellationToken ct) =>
{
    var ok = await svc.GuardarFirmaPorTokenAsync(token, payload?.DataUrl ?? string.Empty, ct);
    return ok ? Results.Ok(new { ok = true }) : Results.BadRequest(new { ok = false, error = "Solicitud invalida, ya cerrada o expirada." });
}).AllowAnonymous().DisableAntiforgery();

// Descarga de snapshots de facturacion: xlsx o csv. El tenant se aplica dentro
// del servicio via query filter global — un intento de descargar un snapshot de
// otro tenant devuelve 404.
app.MapGet("/facturacion-clinica/snapshots/{id:guid}/download", async (
    HttpContext http,
    Guid id,
    string? formato,
    bool? ignorarValidacion,
    string? vista,
    Visal.Application.Facturacion.IFacturacionSnapshotService svc,
    CancellationToken ct) =>
{
    var fmt = (formato ?? "xlsx").ToLowerInvariant();
    if (fmt == "json")
    {
        var forzar = ignorarValidacion == true;
        var r = await svc.ExportarJsonRipsAsync(id, forzar, ct);
        if (r.Archivo is not null)
        {
            // En modo forzado, exponemos los warnings como header para trazabilidad
            // (el navegador los descarta al abrir la descarga, pero quedan en devtools/logs).
            // HTTP no permite non-ASCII (0x00-0x7F) — Kestrel lanza si dejamos § o tildes.
            // Los warnings originales conservan sus caracteres; aca solo aplanamos el header.
            if (r.Errores.Count > 0)
            {
                var raw = string.Join(" | ", r.Errores);
                var chars = new System.Text.StringBuilder(raw.Length);
                foreach (var ch in raw) { chars.Append(ch < 0x20 || ch > 0x7E ? '?' : ch); }
                http.Response.Headers["X-Rips-Warnings"] = chars.ToString();
                http.Response.Headers["X-Rips-Warning-Count"] = r.Errores.Count.ToString();
            }
            return Results.File(r.Archivo.Contenido, r.Archivo.MimeType, r.Archivo.NombreArchivo);
        }
        if (r.Errores.Count > 0) { return Results.Problem(string.Join(" | ", r.Errores), statusCode: 422, title: "JSON RIPS invalido"); }
        return Results.NotFound();
    }
    // Orden/agrupacion de la pantalla "Ver" (solo xlsx): llega como JSON url-encoded en
    // `vista`. Si viene corrupto, se ignora y el export sale en orden natural.
    Visal.Application.Facturacion.SnapshotVistaOrden? vistaDto = null;
    if (fmt == "xlsx" && !string.IsNullOrWhiteSpace(vista))
    {
        try
        {
            vistaDto = System.Text.Json.JsonSerializer.Deserialize<Visal.Application.Facturacion.SnapshotVistaOrden>(
                vista, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch { vistaDto = null; }
    }

    Visal.Application.Facturacion.ArchivoExportado? archivo = fmt switch
    {
        "xlsx" => await svc.ExportarExcelAsync(id, vistaDto, ct),
        "csv"  => await svc.ExportarCsvAsync(id, ct),
        _ => null
    };
    if (archivo is null) { return Results.NotFound(); }
    return Results.File(archivo.Contenido, archivo.MimeType, archivo.NombreArchivo);
}).RequireAuthorization();

// Descarga del ZIP de una tipologia/archivo de la cuenta medica para TODOS los
// pacientes del snapshot (un PDF por paciente, nombrado con el patron configurado).
// Generacion SINCRONA (legacy): se mantiene por compatibilidad, pero la UI usa el flujo
// en background (job) + descarga del resultado, para no morir por timeout en archivos grandes.
app.MapGet("/facturacion-clinica/snapshots/{id:guid}/tipologia/{itemId:guid}/zip", async (
    Guid id,
    Guid itemId,
    Visal.SuperAdmin.Facturacion.ITipologiaZipService zipSvc,
    CancellationToken ct) =>
{
    var archivo = await zipSvc.GenerarZipArchivoAsync(id, itemId, progreso: null, ct: ct);
    if (archivo is null) { return Results.NotFound(); }
    return Results.File(archivo.Contenido, archivo.MimeType, archivo.NombreArchivo);
}).RequireAuthorization();

// Descarga del ZIP ya generado por un job en background (solo sirve los bytes cacheados;
// la generacion ya ocurrio desacoplada del request). La UI llama aqui cuando el job termina.
app.MapGet("/facturacion-clinica/snapshots/{id:guid}/tipologia/{itemId:guid}/zip/result/{jobId:guid}", (
    Guid id,
    Guid itemId,
    Guid jobId,
    Visal.SuperAdmin.Facturacion.ITipologiaZipJobService jobs) =>
{
    var r = jobs.TomarResultado(jobId);
    if (r is null) { return Results.NotFound(); }
    // El nombre ya trae la extension correcta (.pdf cuando el archivo es "PDF unico",
    // .zip cuando es un PDF por paciente); inferimos el content-type de ahi.
    var mime = r.Value.Nombre.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
        ? "application/pdf" : "application/zip";
    return Results.File(r.Value.Bytes, mime, r.Value.Nombre);
}).RequireAuthorization();

// Excel (.xlsx) de pacientes del snapshot para los que un archivo/tipologia de la cuenta
// medica NO se genero (no se encontro contenido). Sincrono: es solo una lista de pacientes
// (no renderiza PDFs), misma regla que el contador de la tarjeta.
app.MapGet("/facturacion-clinica/snapshots/{id:guid}/tipologia/{itemId:guid}/faltantes.xlsx", async (
    Guid id,
    Guid itemId,
    Visal.SuperAdmin.Facturacion.ITipologiaZipService zipSvc,
    CancellationToken ct) =>
{
    var archivo = await zipSvc.GenerarExcelFaltantesAsync(id, itemId, ct);
    if (archivo is null) { return Results.NotFound(); }
    return Results.File(archivo.Contenido, archivo.MimeType, archivo.NombreArchivo);
}).RequireAuthorization();

// Simulacion (dry-run) de la generacion de un archivo de cuenta medica: corre solo la
// planeacion (no renderiza PDFs) y entrega un .txt que lista, por cada PDF que saldria, el
// orden REAL de sus partes (HC-xxxxxx / [AUT] / [FIRMA] / [ANEXO]) y marca las historias que
// se repiten dentro del mismo archivo. Sirve para validar rapido cada snapshot y cazar fallas.
app.MapGet("/facturacion-clinica/snapshots/{id:guid}/tipologia/{itemId:guid}/simulacion.txt", async (
    Guid id,
    Guid itemId,
    Visal.SuperAdmin.Facturacion.ITipologiaZipService zipSvc,
    CancellationToken ct) =>
{
    var archivo = await zipSvc.SimularGeneracionAsync(id, itemId, ct);
    if (archivo is null) { return Results.NotFound(); }
    return Results.File(archivo.Contenido, archivo.MimeType, archivo.NombreArchivo);
}).RequireAuthorization();

// Export XLSX del detalle de un cierre de periodo (Coordinacion > Historicos de cierres).
// Trae todos los datos del paciente/servicio (identificacion, EPS, contrato, CUP, profesional,
// autorizacion, fechas, cantidades). El servicio aplica el global query filter por tenant.
app.MapGet("/coordinacion/cierres/{id:guid}/detalle.xlsx", async (
    Guid id,
    Visal.Application.Tenancy.ICierrePeriodoService cierreSvc,
    CancellationToken ct) =>
{
    var archivo = await cierreSvc.GenerarExcelDetalleAsync(id, ct);
    if (archivo is null) { return Results.NotFound(); }
    return Results.File(archivo.Contenido, archivo.MimeType, archivo.NombreArchivo);
}).RequireAuthorization();

// Export XLSX del listado /ordenes (todas las filas visibles con los filtros
// aplicados). Reusa BuscarAsync + global query filter por tenant, asi que la
// respuesta esta siempre acotada al tenant activo.
app.MapGet("/ordenes/export.xlsx", async (
    string? paciente,
    DateOnly? desde,
    DateOnly? hasta,
    string? especialista,
    Guid? aseguradoraId,
    Guid? sucursalId,
    string? estado,
    string? formatoCodigo,
    string? codigoAsignacion,
    string? codigoAutorizacion,
    string? servicioTexto,
    DateOnly? asigDesde,
    DateOnly? asigHasta,
    Visal.Application.Tenancy.IOrdenesClinicasService svc,
    CancellationToken ct) =>
{
    var f = new Visal.Application.Tenancy.OrdenesClinicasFiltro(
        PacienteTexto: string.IsNullOrWhiteSpace(paciente) ? null : paciente.Trim(),
        Desde: desde,
        Hasta: hasta,
        Especialista: string.IsNullOrWhiteSpace(especialista) ? null : especialista,
        SoloCerradas: string.Equals(estado, "Cerrada", StringComparison.OrdinalIgnoreCase),
        AseguradoraId: aseguradoraId,
        SucursalId: sucursalId,
        FormatoCodigo: string.IsNullOrWhiteSpace(formatoCodigo) ? null : formatoCodigo,
        CodigoAsignacion: string.IsNullOrWhiteSpace(codigoAsignacion) ? null : codigoAsignacion.Trim(),
        CodigoAutorizacion: string.IsNullOrWhiteSpace(codigoAutorizacion) ? null : codigoAutorizacion.Trim(),
        ServicioTexto: string.IsNullOrWhiteSpace(servicioTexto) ? null : servicioTexto.Trim(),
        AsigDesde: asigDesde,
        AsigHasta: asigHasta);
    var archivo = await svc.ExportarExcelAsync(f, ct);
    return Results.File(archivo.Contenido, archivo.MimeType, archivo.NombreArchivo);
}).RequireAuthorization();

// Ola 7 RC7b — Export CSV del tab Archivo de /ordenes. Los filtros van en
// query string. El servicio aplica el global query filter por tenant, asi que
// otro tenant recibe solo sus propias archivadas o vacio.
app.MapGet("/revision/archivo/export.csv", (
    string? paciente,
    string? sabor,
    DateOnly? desde,
    DateOnly? hasta,
    Visal.Application.Revision.IRevisionKanbanService kanbanSvc,
    CancellationToken ct) =>
{
    Visal.Domain.Entities.RevisionEstadoAgregado? saborFiltro = sabor switch
    {
        "ArchivadaOk" => Visal.Domain.Entities.RevisionEstadoAgregado.ArchivadaOk,
        "Inactivada" => Visal.Domain.Entities.RevisionEstadoAgregado.Inactivada,
        _ => null,
    };
    var filtro = new Visal.Application.Revision.RevisionArchivoFiltro(
        PacienteTexto: string.IsNullOrWhiteSpace(paciente) ? null : paciente.Trim(),
        Sabor: saborFiltro,
        FechaDesde: desde,
        FechaHasta: hasta);
    var nombre = $"revision-archivo-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
    // Ola 9 RC9b — streaming. Escribimos BOM UTF-8 primero para que Excel lea
    // tildes; luego una linea por row desde el cursor pgSQL.
    return Results.Stream(async output =>
    {
        var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        await using var sw = new StreamWriter(output, utf8);
        await foreach (var linea in kanbanSvc.ExportarArchivoCsvLineasAsync(filtro, ct))
        {
            await sw.WriteLineAsync(linea);
        }
        await sw.FlushAsync(ct);
    }, "text/csv; charset=utf-8", nombre);
}).RequireAuthorization();

// Ola 9 RC9a — Export CSV del panel /admin/ai-usage. Los filtros espejan los
// del grid. El global query filter por tenant sigue aplicando; el gate por
// rol Owner/SuperAdmin se aplica en la UI (endpoint solo requiere autenticar
// porque los datos ya estan tenant-scoped y no exponen otros tenants).
app.MapGet("/admin/ai-usage/export.csv", async (
    Guid? agentId,
    string? source,
    DateTimeOffset? desde,
    DateTimeOffset? hasta,
    string? exito,
    Visal.Application.Tenancy.IAiUsageService usageSvc,
    CancellationToken ct) =>
{
    bool? successFiltro = exito switch
    {
        "ok" => true,
        "fail" => false,
        _ => null,
    };
    var filtro = new Visal.Application.Tenancy.AiUsageExportFiltro(
        AgentId: agentId,
        Source: string.IsNullOrWhiteSpace(source) ? null : source.Trim(),
        Desde: desde,
        Hasta: hasta,
        Success: successFiltro);
    var bytes = await usageSvc.ExportarCsvAsync(filtro, ct);
    var nombre = $"ai-usage-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
    return Results.File(bytes, "text/csv; charset=utf-8", nombre);
}).RequireAuthorization();

// Capa 20 Ola 1 (doc 4 seccion 8.3): export CSV del tab "Auditoria de lectura" del centro de operaciones.
// Gate FAIL-CLOSED en el propio endpoint (Owner/Admin/SuperAdmin o plataforma.auditoria_lectura): son datos de
// quien leyo que historia. Al terminar el streaming deja su propia fila de Exportacion (filtros + filas exportadas).
app.MapGet("/admin/plataforma/auditoria-lectura/export.csv", (
    HttpContext http,
    DateOnly desde,
    DateOnly hasta,
    Guid? pacienteId,
    Guid? usuarioId,
    int? objeto,
    int? accion,
    int? finalidad,
    bool? soloSinRelacion,
    bool? soloEmergencia,
    Guid? accesoEmergenciaId,
    string? pantalla,
    Guid? sucursalId,
    Visal.Application.Plataforma.Acceso.IAuditLecturaConsultaService consulta,
    Visal.Application.Plataforma.Acceso.IClinicalReadAuditor auditor,
    CancellationToken ct) =>
{
    if (!Visal.Application.Plataforma.Acceso.PlataformaPermisos.Desde(http.User).AuditoriaLectura)
    {
        return Results.Forbid();
    }
    var bogota = TimeSpan.FromHours(-5);
    var filtro = new Visal.Application.Plataforma.Acceso.AuditLecturaFiltro(
        PacienteId: pacienteId,
        UsuarioId: usuarioId,
        ObjetoTipo: objeto is int o ? (Visal.Domain.Entities.ObjetoClinicoTipo)o : null,
        Accion: accion is int a ? (Visal.Domain.Entities.AccesoClinicoAccion)a : null,
        Finalidad: finalidad is int f ? (Visal.Domain.Entities.AccesoClinicoFinalidad)f : null,
        SoloSinRelacion: soloSinRelacion == true,
        SoloBajoEmergencia: soloEmergencia == true,
        AccesoEmergenciaId: accesoEmergenciaId,
        Pantalla: string.IsNullOrWhiteSpace(pantalla) ? null : pantalla.Trim(),
        Fuente: Visal.Application.Plataforma.Acceso.AuditLecturaFuente.AuditLectura,
        SucursalId: sucursalId,
        Texto: null,
        Desde: new DateTimeOffset(desde.ToDateTime(TimeOnly.MinValue), bogota).ToUniversalTime(),
        Hasta: new DateTimeOffset(hasta.ToDateTime(TimeOnly.MaxValue), bogota).ToUniversalTime());
    if (filtro.Hasta < filtro.Desde
        || (filtro.Hasta - filtro.Desde).TotalDays > Visal.Application.Plataforma.Acceso.AuditLecturaConsultaService.MaxDiasPorConsulta)
    {
        return Results.BadRequest("El rango maximo por consulta es de 93 dias y la fecha final debe ser posterior a la inicial.");
    }
    var filtrosJson = System.Text.Json.JsonSerializer.Serialize(new
    {
        desde = desde.ToString("yyyy-MM-dd"), hasta = hasta.ToString("yyyy-MM-dd"), pacienteId, usuarioId, objeto, accion, finalidad,
        soloSinRelacion = soloSinRelacion == true, soloEmergencia = soloEmergencia == true, accesoEmergenciaId, pantalla = filtro.Pantalla, sucursalId,
    });
    // O3 (veredicto Ola 1): hora Colombia en el nombre, no la del servidor.
    var nombre = $"auditoria-lectura-{DateTimeOffset.UtcNow.ToOffset(bogota):yyyyMMdd-HHmmss}.csv";
    return Results.Stream(async output =>
    {
        var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        var filas = 0;
        await using (var sw = new StreamWriter(output, utf8))
        {
            var encabezado = true;
            await foreach (var linea in consulta.ExportarCsvAsync(filtro, ct))
            {
                await sw.WriteLineAsync(linea);
                if (encabezado) { encabezado = false; } else { filas++; }
            }
            await sw.FlushAsync(ct);
        }
        await auditor.RegistrarExportacionAsync(new Visal.Application.Plataforma.Acceso.ExportacionClinicaCmd(
            pacienteId, Visal.Domain.Entities.ObjetoClinicoTipo.Exportacion,
            "GET /admin/plataforma/auditoria-lectura/export.csv", filas, filtrosJson), CancellationToken.None);
    }, "text/csv; charset=utf-8", nombre);
}).RequireAuthorization();

// Capa 8 Ola 7B (K1, K2): export CSV de la Lista de urgencias. Gate FAIL-CLOSED con urgencias (Ver) en el propio endpoint,
// 403 ANTES de llamar al servicio; alcance y rango se validan antes de escribir (400 con el mensaje fijo). Sin texto de
// busqueda en la URL (nombre/documento = PHI en logs e historial). Destino "Reservado" sin urgencias.ver_casos_sensibles.
// Streaming con BOM; la fila de Exportacion de la Capa 20 la escribe el servicio al terminar o si el cliente corta.
app.MapGet(Visal.Application.Urgencias.UrgenciasExportHttp.Ruta, async (
    HttpContext http,
    Visal.Application.Urgencias.IUrgenciasFeature urgFeature,
    Guid? sucursalId,
    Guid? unidadId,
    string? estado,
    int? nivelMin,
    int? nivelMax,
    DateOnly? desde,
    DateOnly? hasta,
    bool? soloAbiertos,
    bool? soloDesastre,
    Visal.Application.Urgencias.IUrgenciasKpiService kpis,
    TimeProvider clock,
    CancellationToken ct) =>
{
    if (!urgFeature.Habilitado) { return Results.NotFound(); } // IMP-106: Urgencias apagado en este entorno
    var consulta = new Visal.Application.Urgencias.UrgenciasExportConsulta(sucursalId, unidadId, estado, nivelMin, nivelMax, desde, hasta,
        soloAbiertos == true, soloDesastre == true);
    var ahora = clock.GetUtcNow();
    var plan = Visal.Application.Urgencias.UrgenciasExportHttp.Preparar(
        Visal.Application.Urgencias.UrgenciasPermisos.Desde(http.User), consulta, ahora);
    if (plan.Resultado != Visal.Application.Urgencias.UrgenciasExportResultado.Ok || plan.Filtro is null)
    {
        return Results.Text(plan.Mensaje, "text/plain; charset=utf-8", statusCode: (int)plan.Resultado);
    }
    var filtro = plan.Filtro;
    var nombre = Visal.Application.Urgencias.UrgenciasExportHttp.NombreArchivo(await kpis.EtiquetaExportAsync(filtro, ct), consulta, ahora);
    return Results.Stream(output => Visal.Application.Urgencias.UrgenciasKpiService.EscribirCsvAsync(output,
        kpis.ExportarEpisodiosCsvAsync(filtro, true, plan.TieneSensibles, ct), ct), "text/csv; charset=utf-8", nombre);
}).RequireAuthorization();

// Capa 8 Ola 8E (U13, R7): CSV agregado de indicadores. Plan puro (403 sin urgencias.kpis, 400 rango) ANTES de escribir.
app.MapGet(Visal.Application.Urgencias.UrgenciasKpiExportHttp.Ruta, async (
    HttpContext http,
    Visal.Application.Urgencias.IUrgenciasFeature urgFeature,
    Guid? unidadId,
    DateOnly? desde,
    DateOnly? hasta,
    Visal.Application.Urgencias.IUrgenciasKpiService kpis,
    TimeProvider clock,
    CancellationToken ct) =>
{
    if (!urgFeature.Habilitado) { return Results.NotFound(); } // IMP-106: Urgencias apagado en este entorno
    var ahora = clock.GetUtcNow();
    var plan = Visal.Application.Urgencias.UrgenciasKpiExportHttp.Preparar(
        Visal.Application.Urgencias.UrgenciasPermisos.Desde(http.User),
        new Visal.Application.Urgencias.UrgenciasKpiExportConsulta(unidadId, desde, hasta), ahora);
    if (plan.Resultado != Visal.Application.Urgencias.UrgenciasExportResultado.Ok)
    {
        return Results.Text(plan.Mensaje, "text/plain; charset=utf-8", statusCode: (int)plan.Resultado);
    }
    var etiqueta = await kpis.EtiquetaExportAsync(new Visal.Application.Urgencias.UrgenciasFiltro(null, plan.UnidadId, null, null, null, null, null, null), ct);
    var nombre = Visal.Application.Urgencias.UrgenciasKpiExportHttp.NombreArchivo(etiqueta, plan.Desde, plan.Hasta, ahora);
    return Results.Stream(output => Visal.Application.Urgencias.UrgenciasKpiService.EscribirCsvAsync(output,
        kpis.ExportarIndicadoresCsvAsync(plan.UnidadId, plan.Desde, plan.Hasta, true, ct), ct), "text/csv; charset=utf-8", nombre);
}).RequireAuthorization();

// Capa 9 Ola 7: CSV de la Lista y de la Limpieza de Hospitalizacion. Plan puro (403 sin permiso, 400 sede/rango/estado)
// ANTES de escribir; sin texto de busqueda en la URL (nombre/documento = PHI). Streaming con BOM. La Lista deja la fila de
// Exportacion de la Capa 20 al terminar; la Limpieza no lleva datos de pacientes.
app.MapGet(Visal.Application.Hospitalizacion.HospitalizacionExportHttp.RutaLista, (
    HttpContext http,
    Visal.Application.Hospitalizacion.IHospitalizacionFeature hosFeature,
    Guid? sucursalId,
    Guid? unidadId,
    string? estado,
    string? servicio,
    DateOnly? desde,
    DateOnly? hasta,
    bool? soloAbiertos,
    Visal.Application.Hospitalizacion.IHospitalizacionKpiService kpis,
    TimeProvider clock,
    CancellationToken ct) =>
{
    if (!hosFeature.Habilitado) { return Results.NotFound(); }
    var plan = Visal.Application.Hospitalizacion.HospitalizacionExportHttp.PrepararLista(
        Visal.Application.Hospitalizacion.HospitalizacionPermisos.Desde(http.User),
        new Visal.Application.Hospitalizacion.HospitalizacionExportConsulta(sucursalId, unidadId, estado, servicio, desde, hasta, soloAbiertos == true));
    if (plan.Resultado != Visal.Application.Urgencias.UrgenciasExportResultado.Ok || plan.Filtro is null)
    {
        return Results.Text(plan.Mensaje, "text/plain; charset=utf-8", statusCode: (int)plan.Resultado);
    }
    var permisos = Visal.Application.Hospitalizacion.HospitalizacionPermisos.Desde(http.User);
    var nombre = Visal.Application.Hospitalizacion.HospitalizacionExportHttp.NombreArchivo("lista", clock.GetUtcNow());
    return Results.Stream(output => Visal.Application.Urgencias.UrgenciasKpiService.EscribirCsvAsync(output,
        kpis.ExportarEpisodiosCsvAsync(plan.Filtro, permisos, ct), ct), "text/csv; charset=utf-8", nombre);
}).RequireAuthorization();

app.MapGet(Visal.Application.Hospitalizacion.HospitalizacionExportHttp.RutaLimpieza, (
    HttpContext http,
    Visal.Application.Hospitalizacion.IHospitalizacionFeature hosFeature,
    Guid? sucursalId,
    Guid? unidadId,
    DateOnly? desde,
    DateOnly? hasta,
    Visal.Application.Hospitalizacion.IHospitalizacionKpiService kpis,
    TimeProvider clock,
    CancellationToken ct) =>
{
    if (!hosFeature.Habilitado) { return Results.NotFound(); }
    var permisos = Visal.Application.Hospitalizacion.HospitalizacionPermisos.Desde(http.User);
    var ahora = clock.GetUtcNow();
    var plan = Visal.Application.Hospitalizacion.HospitalizacionExportHttp.PrepararLimpieza(permisos, sucursalId, unidadId, desde, hasta, ahora);
    if (plan.Resultado != Visal.Application.Urgencias.UrgenciasExportResultado.Ok)
    {
        return Results.Text(plan.Mensaje, "text/plain; charset=utf-8", statusCode: (int)plan.Resultado);
    }
    var nombre = Visal.Application.Hospitalizacion.HospitalizacionExportHttp.NombreArchivo("limpieza", ahora);
    return Results.Stream(output => Visal.Application.Urgencias.UrgenciasKpiService.EscribirCsvAsync(output,
        kpis.ExportarLimpiezaCsvAsync(plan.SucursalId, plan.UnidadId, plan.Desde, plan.Hasta, permisos, ct), ct), "text/csv; charset=utf-8", nombre);
}).RequireAuthorization();

// Descarga de un RDA evento. ?format=json -> solo el bundle FHIR. ?format=zip
// (default cuando el evento esta Rechazado/Error) -> ZIP con envio/rda-<id>.json
// y error/error-<id>.json separados, listo para adjuntar al ticket de MinSalud
// sin tener que armar los archivos a mano.
app.MapGet("/interoperabilidad/rda/{id:guid}/download", async (
    Guid id,
    string? format,
    Visal.Application.Tenancy.IRdaConsoleService svc,
    CancellationToken ct) =>
{
    var det = await svc.ObtenerAsync(id, ct);
    if (det is null) { return Results.NotFound(); }

    var tieneError = !string.IsNullOrWhiteSpace(det.ErroresJson);
    var fmt = (format ?? (tieneError ? "zip" : "json")).ToLowerInvariant();

    if (fmt == "json")
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(det.BundleJson);
        return Results.File(bytes, "application/json; charset=utf-8", $"rda-{id:N}.json");
    }

    using var ms = new MemoryStream();
    using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
    {
        var envioEntry = zip.CreateEntry($"envio/rda-{id:N}.json", System.IO.Compression.CompressionLevel.Optimal);
        using (var w = new StreamWriter(envioEntry.Open(), System.Text.Encoding.UTF8)) { await w.WriteAsync(det.BundleJson); }

        if (tieneError)
        {
            var errEntry = zip.CreateEntry($"error/error-{id:N}.json", System.IO.Compression.CompressionLevel.Optimal);
            using var w = new StreamWriter(errEntry.Open(), System.Text.Encoding.UTF8);
            await w.WriteAsync(det.ErroresJson);
        }

        // Un README corto para que el destinatario ubique rapido cada carpeta.
        var readme = zip.CreateEntry("README.txt", System.IO.Compression.CompressionLevel.Optimal);
        using (var w = new StreamWriter(readme.Open(), System.Text.Encoding.UTF8))
        {
            await w.WriteLineAsync($"RDA Evento {id}");
            await w.WriteLineAsync($"Estado: {det.Estado}");
            await w.WriteLineAsync($"Bundle hash: {det.BundleHash}");
            await w.WriteLineAsync($"Intentos: {det.Intentos}");
            if (det.FechaEnvio is not null) { await w.WriteLineAsync($"Ultimo envio: {det.FechaEnvio:O}"); }
            await w.WriteLineAsync();
            await w.WriteLineAsync("envio/  - Bundle FHIR enviado al IHCE de MinSalud.");
            if (tieneError) { await w.WriteLineAsync("error/  - Respuesta de error recibida (OperationOutcome + contexto)."); }
        }
    }
    return Results.File(ms.ToArray(), "application/zip", $"rda-{id:N}.zip");
}).RequireAuthorization();

// ============================================================================
// DEV-ONLY: endpoint para disparar RDA Consulta contra sandbox MinSalud sin UI.
// Uso: soporte del ticket 2027403652 con MinSalud (bitacora Correo03). Permite
// reejecutar N pruebas identicas y capturar el request+response completo para
// adjuntar al ticket. NO SE REGISTRA fuera de Development.
// ============================================================================
if (app.Environment.IsDevelopment())
{
    app.MapPost("/api/dev/rda-consulta/enviar/{hcId:guid}", async (
        Guid hcId,
        Guid tenantId,
        Visal.Application.Tenancy.IRdaConsultaBuilderService builder,
        Visal.Application.Tenancy.IIhceSenderService sender,
        CancellationToken ct) =>
    {
        var actor = Guid.NewGuid();
        using var _ = Visal.Application.Common.TenantAmbient.Scope(tenantId, actor, null);
        try
        {
            var build = await builder.ConstruirAsync(hcId, actor, ct: ct);
            var envio = await sender.EnviarRdaAsync(build.RdaEventoId, actor, ct: ct);
            return Results.Json(new
            {
                hcId,
                tenantId,
                rdaEventoId = build.RdaEventoId,
                bundleHash = build.BundleHash,
                yaExistia = build.YaExistia,
                recursos = build.RecursosCount,
                estadoFinal = envio.NuevoEstado.ToString(),
                httpStatus = envio.Call?.HttpStatus ?? 0,
                elapsedMs = envio.Call?.ElapsedMs ?? 0,
                responseBody = envio.Call?.ResponseBody,
                referenciaMinsalud = envio.ReferenciaMinsalud,
                mensaje = envio.Call?.Mensaje
            });
        }
        catch (Exception ex)
        {
            return Results.Json(new { hcId, error = ex.GetType().Name, message = ex.Message }, statusCode: 500);
        }
    }).AllowAnonymous();
}

// ===================== Modulo Copias de Seguridad =====================
// Descarga de una copia COMPLETA de la base: contiene datos de TODAS las agencias,
// por eso SOLO el Super Admin de plataforma puede bajarla. Auditado.
app.MapGet("/plataforma/copias/descargar", async (
    HttpContext http,
    string? file,
    Visal.SuperAdmin.Infra.IBackupsService backups,
    Visal.Application.Common.IApplicationDbContextFactory dbf,
    Visal.Application.Common.ITenantContext tc,
    CancellationToken ct) =>
{
    if (http.User.FindFirst("platform_role")?.Value is not "SuperAdmin") { return Results.Forbid(); }
    if (string.IsNullOrWhiteSpace(file)) { return Results.BadRequest(); }
    var ruta = backups.RutaSegura(file);
    if (ruta is null) { return Results.NotFound(); }
    try
    {
        using var db = dbf.Create();
        db.SuperAdminAuditLogs.Add(new Visal.Domain.Entities.SuperAdminAuditLog
        {
            ActorUserId = tc.UserId ?? Guid.Empty,
            ActorType = Visal.Domain.Enums.AuditActorType.Human,
            ActionName = "BackupDescargar",
            EntityName = "Backup",
            TenantId = tc.TenantId,
            NewValue = System.Text.Json.JsonSerializer.Serialize(new { file })
        });
        await db.SaveChangesAsync(ct);
    }
    catch { }
    return Results.File(System.IO.File.OpenRead(ruta), "application/octet-stream", System.IO.Path.GetFileName(ruta));
}).RequireAuthorization();

// Export de autoservicio: UNICAMENTE los datos de la agencia activa (tenant-safe).
// Lo pueden correr los admins de agencia (Owner/Admin/Administrador) o el Super Admin.
app.MapGet("/plataforma/export-tenant", async (
    HttpContext http,
    Visal.SuperAdmin.Infra.ITenantExportService exportSvc,
    Visal.Application.Common.IApplicationDbContextFactory dbf,
    Visal.Application.Common.ITenantContext tc,
    CancellationToken ct) =>
{
    var pr = http.User.FindFirst("platform_role")?.Value ?? "";
    var rol = http.User.FindFirst("tenant_role")?.Value ?? "";
    var rolNombre = http.User.FindFirst("rol_nombre")?.Value ?? "";
    var esAdmin = pr.Equals("SuperAdmin", StringComparison.OrdinalIgnoreCase)
        || rol.Equals("Owner", StringComparison.OrdinalIgnoreCase)
        || rol.Equals("Admin", StringComparison.OrdinalIgnoreCase)
        || rolNombre.Equals("Administrador", StringComparison.OrdinalIgnoreCase);
    if (!esAdmin) { return Results.Forbid(); }
    if (tc.TenantId is not Guid tid) { return Results.BadRequest("Sin agencia activa."); }
    var zip = await exportSvc.ExportarZipAsync(tid, ct);
    try
    {
        using var db = dbf.Create();
        db.SuperAdminAuditLogs.Add(new Visal.Domain.Entities.SuperAdminAuditLog
        {
            ActorUserId = tc.UserId ?? Guid.Empty,
            ActorType = Visal.Domain.Enums.AuditActorType.Human,
            ActionName = "ExportTenant",
            EntityName = "Tenant",
            EntityId = tid,
            TenantId = tid,
            NewValue = System.Text.Json.JsonSerializer.Serialize(new { bytes = zip.Length })
        });
        await db.SaveChangesAsync(ct);
    }
    catch { }
    var nombre = $"export-agencia-{DateTime.Now:yyyyMMdd-HHmm}.zip";
    return Results.File(zip, "application/zip", nombre);
}).RequireAuthorization();

try
{
    app.Run();
}
finally
{
    // Vaciar buffers de Serilog al apagar (sino se pueden perder los ultimos
    // eventos, incluidos los que expliquen POR QUE el proceso murio).
    Log.CloseAndFlush();
}

// Payload del POST publico de firma (queda al fondo del file porque Program.cs es top-level).
record SubmitFirmaPayload(string DataUrl);

// Capa 8 Ola 8A (U16): visible para WebApplicationFactory<Program> en tests/Visal.SuperAdmin.Tests.
public partial class Program;
