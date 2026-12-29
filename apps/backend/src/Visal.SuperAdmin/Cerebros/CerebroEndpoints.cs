using System.IO.Compression;
using System.Text;
using Visal.Application.Cerebros;

namespace Visal.SuperAdmin.Cerebros;

/// <summary>
/// Endpoints HTTP del modulo Cerebros (portado de ECOREX MaquetaCerebroEndpoints): adjuntos (imagenes/PDF embebidos en
/// las notas) y descarga del vault de Obsidian. GET con la SESION del usuario (cookie). Un endpoint y no JS interop
/// porque el ZIP y los binarios no deben viajar por el circuito de Blazor.
/// AISLAMIENTO: el cerebro se busca por slug con el filtro global del tenant de la sesion (CookieUserContext), asi que
/// nadie lee el cerebro de otra entidad (404). PERMISO: fail-closed con la clave del menu "cerebros" (403) ANTES de
/// llamar al servicio. SEGURIDAD: solo las imagenes rasterizadas se sirven inline; el resto (PDF o cualquier tipo
/// inesperado) va como descarga, siempre con X-Content-Type-Options: nosniff y una CSP sandbox.
/// </summary>
public static class CerebroEndpoints
{
    public const string RutaAdjunto = "/cerebros/{slug}/adjuntos/{id:guid}";
    public const string RutaExportar = "/cerebros/{slug}/exportar";
    public const string RutaMapa = "/cerebros/{slug}/mapa";

    /// <summary>Tipos que se sirven inline (rasterizados, sin contenido activo). SVG/HTML nunca.</summary>
    private static readonly HashSet<string> ImagenesInline = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp"
    };

    public static string UrlAdjunto(string slug, Guid id) => $"/cerebros/{Uri.EscapeDataString(slug)}/adjuntos/{id:D}";

    public static string UrlExportar(string slug) => $"/cerebros/{Uri.EscapeDataString(slug)}/exportar";

    public static string UrlMapa(string slug) => $"/cerebros/{Uri.EscapeDataString(slug)}/mapa";

    /// <summary>true si el tipo se puede mostrar inline; el resto se fuerza como descarga.</summary>
    public static bool SeSirveInline(string? tipoMime) => tipoMime is not null && ImagenesInline.Contains(tipoMime);

    public static void MapCerebroEndpoints(WebApplication app)
    {
        app.MapGet(RutaAdjunto, async (string slug, Guid id, HttpContext http, ICerebroNotasService notas, CancellationToken ct) =>
        {
            if (!CerebroSesion.PuedeVer(http.User)) { return SinPermiso(); }
            var adjunto = await notas.LeerAdjuntoAsync(slug, id, ct);
            if (adjunto is null) { return Results.NotFound(); }

            // El tipo sale del NOMBRE (lista blanca de CerebroAdjuntos), no solo de lo guardado: un tipo inesperado
            // nunca se sirve inline.
            var tipo = CerebroAdjuntos.TipoMimePara(adjunto.Nombre);
            if (tipo is null || !string.Equals(tipo, adjunto.TipoMime, StringComparison.OrdinalIgnoreCase)) { tipo = "application/octet-stream"; }
            EncabezadosSeguros(http);
            http.Response.Headers.CacheControl = "private, max-age=3600";
            return SeSirveInline(tipo)
                ? Results.File(adjunto.Contenido, tipo)
                : Results.File(adjunto.Contenido, tipo, fileDownloadName: adjunto.Nombre);
        }).RequireAuthorization();

        app.MapGet(RutaExportar, async (string slug, HttpContext http, ICerebroNotasService notas, ILoggerFactory logs, CancellationToken ct) =>
        {
            if (!CerebroSesion.PuedeVer(http.User)) { return SinPermiso(); }
            var actor = CerebroSesion.Actor(http.User);
            if (actor is null) { return SinPermiso(); }
            try
            {
                var res = await notas.ExportarVaultAsync(slug, actor, ct);
                if (!res.EsOk || res.Valor is null)
                {
                    return res.Estado == CerebroEstado.Forbidden
                        ? Results.Text(res.Mensaje ?? "Sin permiso.", "text/plain; charset=utf-8", statusCode: StatusCodes.Status403Forbidden)
                        : Results.NotFound();
                }
                EncabezadosSeguros(http);
                http.Response.Headers.CacheControl = "no-store";
                return Results.File(res.Valor.Zip, "application/zip", fileDownloadName: $"{slug}-cerebro.zip");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logs.CreateLogger("Visal.Cerebros").LogError(ex, "Fallo al exportar el cerebro {Slug} del tenant {TenantId}", slug, actor.TenantId);
                return Results.Problem("No se pudo exportar el cerebro.");
            }
        }).RequireAuthorization();

        // Mapa por partes (NDJSON): cada linea se envia apenas sale para que el navegador pinte sin esperar el resto.
        app.MapGet(RutaMapa, async (string slug, HttpContext http, ICerebroNotasService notas, CancellationToken ct) =>
        {
            if (!CerebroSesion.PuedeVer(http.User)) { return SinPermiso(); }
            var grafo = await notas.ObtenerGrafoAsync(slug, ct);
            if (grafo is null) { return Results.NotFound(); }
            EncabezadosSeguros(http);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Accel-Buffering"] = "no";
            http.Response.Headers.Vary = "Accept-Encoding";
            http.Response.ContentType = "application/x-ndjson; charset=utf-8";
            var comprimir = http.Request.Headers.AcceptEncoding.ToString().Contains("gzip", StringComparison.OrdinalIgnoreCase);
            if (comprimir) { http.Response.Headers.ContentEncoding = "gzip"; }
            var salida = comprimir ? new GZipStream(http.Response.Body, CompressionLevel.Fastest, leaveOpen: true) : http.Response.Body;
            try
            {
                foreach (var linea in CerebroMapa.Lineas(grafo))
                {
                    await salida.WriteAsync(Encoding.UTF8.GetBytes(linea + "\n"), ct);
                    await salida.FlushAsync(ct);
                }
            }
            finally
            {
                if (comprimir) { await salida.DisposeAsync(); }
            }
            return Results.Empty;
        }).RequireAuthorization();
    }

    private static IResult SinPermiso()
        => Results.Text("No tienes el permiso \"Cerebros\" (cerebros). Pidelo al administrador de la entidad.", "text/plain; charset=utf-8",
            statusCode: StatusCodes.Status403Forbidden);

    private static void EncabezadosSeguros(HttpContext http)
    {
        http.Response.Headers["X-Content-Type-Options"] = "nosniff";
        http.Response.Headers["Content-Security-Policy"] = "default-src 'none'; img-src 'self'; style-src 'unsafe-inline'; sandbox";
    }
}
