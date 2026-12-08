using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 4A: alertas de urgencias por evento (Q9/C9) y cierres por evento, siempre dentro de la transaccion de la
/// accion que las origina (sobrecargas db del servicio compartido). Los titulos no llevan datos del paciente; la
/// notificacion obligatoria es NEUTRA y su causa solo va en PayloadJson (D33).
/// </summary>
internal static class UrgenciasAlertas
{
    internal const string TituloNotificacion = "Notificacion obligatoria pendiente";

    internal static CrearAlertaCmd Cmd(string tipo, AlertaSeveridad severidad, string titulo, string? detalle, Episodio e,
        Guid? referenciaId = null, string? referenciaTipo = null, object? payload = null, DestinoAlerta? destino = null) =>
        new(AlertaModulo.Urgencias, tipo, severidad, titulo, detalle, e.Id, e.PacienteId, e.UnidadActualId, referenciaId, referenciaTipo,
            Payload(payload, destino), destino?.Rol, null);

    /// <summary>Ola 8D (U9): rol del tenant que recibe la alerta (DestinatarioRol de la Capa 20 + payload.rolId / payload.rol).</summary>
    internal sealed record DestinoAlerta(Guid RolId, string Rol);

    private static string? Payload(object? payload, DestinoAlerta? destino)
    {
        if (destino is null) return payload is null ? null : JsonSerializer.Serialize(payload);
        var nodo = (payload is null ? null : JsonSerializer.SerializeToNode(payload) as JsonObject) ?? [];
        nodo["rolId"] = destino.RolId;
        nodo["rol"] = destino.Rol;
        return nodo.ToJsonString();
    }

    /// <summary>
    /// Ola 8D (U9, P3): rol configurado en la politica de la sede para el destino (TrabajoSocial, Psiquiatria, Calidad).
    /// null = alerta de la unidad, como antes. Un rol inactivado despues de guardarse sigue recibiendo la alerta con su
    /// nombre; el log solo lleva el id del rol.
    /// </summary>
    internal static async Task<DestinoAlerta?> DestinoAsync(IApplicationDbContext db, UrgenciasPolicyDto politica, string para, ILogger? log,
        CancellationToken ct)
    {
        if (politica.RolDestino(para) is not Guid rolId) return null;
        var rol = await db.Roles.AsNoTracking().Where(r => r.Id == rolId).Select(r => new { r.Nombre, r.Activo }).FirstOrDefaultAsync(ct);
        if (rol is null)
        {
            log?.LogWarning("Urgencias: el rol destino {RolId} ({Para}) no existe; la alerta queda de la unidad.", rolId, para);
            return null;
        }
        if (!rol.Activo) log?.LogInformation("Urgencias: el rol destino {RolId} ({Para}) esta inactivo; la alerta se le asigna igual.", rolId, para);
        return new DestinoAlerta(rolId, rol.Nombre);
    }

    /// <summary>
    /// Alertas que dependen de los flags del ingreso: menor sin acompanante (abre/cierra con el flag) y notificacion
    /// obligatoria (violencia o conducta suicida; solo abre, se cierra al egreso o al cancelar el episodio).
    /// </summary>
    internal static async Task SincronizarIngresoAsync(IAlertaClinicaService alertas, IApplicationDbContext db, Episodio e, UrgenciasIngreso i,
        CancellationToken ct)
    {
        if (i.MenorSinAcompanante)
        {
            // R-fix H-R-6: con el aviso a la autoridad del menor ya registrado la alerta quedo cerrada por el aviso; editar
            // otros datos del ingreso no la reabre.
            if (!UrgenciasDatosExtra.TieneAviso(UrgenciasDatosExtra.Leer(e.DatosExtraJson), AvisoAutoridadMotivo.MenorSinAcompanante))
                await alertas.CrearSiNoExisteAsync(db, Cmd(UrgenciasAlertaTipos.MenorSinAcompanante, AlertaSeveridad.Advertencia,
                    $"Menor sin acompanante - {e.Numero}", "Activar el protocolo de menor sin acompanante.", e), ct);
        }
        else
            await alertas.CerrarPorEpisodioAsync(db, e.Id, AlertaModulo.Urgencias, [UrgenciasAlertaTipos.MenorSinAcompanante], "Acompanante registrado", ct);

        if (i.SospechaViolencia || i.ConductaSuicida)
        {
            // E2 (Ola 4B): si ya estaba abierta, la causa se actualiza a los flags que quedan.
            var cmd = Cmd(UrgenciasAlertaTipos.NotificacionObligatoria, AlertaSeveridad.Advertencia, TituloNotificacion, TituloNotificacion, e,
                payload: new { causa = Causa(i) });
            if (UrgenciasDatosExtra.TieneAviso(UrgenciasDatosExtra.Leer(e.DatosExtraJson), AvisoAutoridadMotivo.Violencia))
            {
                // S1-fix H-S1-1 (misma guarda que H-R-6): con el aviso a la autoridad ya registrado (un aviso cubre violencia y
                // conducta suicida) la alerta quedo cerrada por el aviso; guardar casillas o editar el ingreso no la reabre.
                // Si aun hubiera una abierta, solo se actualiza la causa.
                var abierta = await db.AlertasClinicas
                    .Where(a => a.EpisodioId == e.Id && a.Modulo == AlertaModulo.Urgencias && a.Tipo == UrgenciasAlertaTipos.NotificacionObligatoria
                        && a.Estado != AlertaEstado.Cerrada)
                    .Select(a => a.Id).FirstOrDefaultAsync(ct);
                if (abierta != Guid.Empty) await alertas.ActualizarPayloadAsync(db, abierta, cmd.PayloadJson, ct);
            }
            else
            {
                var r = await alertas.CrearSiNoExisteAsync(db, cmd, ct);
                if (!r.Creada) await alertas.ActualizarPayloadAsync(db, r.AlertaId, cmd.PayloadJson, ct);
            }
        }
        else
            // Q2 (Ola 4B): apagar AMBOS flags (captura erronea) cierra la notificacion; el cierre queda auditado.
            await alertas.CerrarPorEpisodioAsync(db, e.Id, AlertaModulo.Urgencias, [UrgenciasAlertaTipos.NotificacionObligatoria], MotivoDesmarcado, ct);
    }

    internal const string MotivoDesmarcado = "Desmarcado en datos de ingreso";

    internal static string Causa(UrgenciasIngreso i) =>
        i.ConductaSuicida && i.SospechaViolencia ? "violencia,conducta_suicida" : i.ConductaSuicida ? "conducta_suicida" : "violencia";

    internal static Task<int> CerrarAsync(IAlertaClinicaService alertas, IApplicationDbContext db, Guid episodioId, string motivo, CancellationToken ct,
        params string[] tipos) =>
        alertas.CerrarPorEpisodioAsync(db, episodioId, AlertaModulo.Urgencias, tipos.Length == 0 ? null : tipos, motivo, ct);
}
