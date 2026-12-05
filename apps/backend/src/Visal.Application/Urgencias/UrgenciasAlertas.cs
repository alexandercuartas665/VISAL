using System.Text.Json;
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
        Guid? referenciaId = null, string? referenciaTipo = null, object? payload = null) =>
        new(AlertaModulo.Urgencias, tipo, severidad, titulo, detalle, e.Id, e.PacienteId, e.UnidadActualId, referenciaId, referenciaTipo,
            payload is null ? null : JsonSerializer.Serialize(payload), null, null);

    /// <summary>
    /// Alertas que dependen de los flags del ingreso: menor sin acompanante (abre/cierra con el flag) y notificacion
    /// obligatoria (violencia o conducta suicida; solo abre, se cierra al egreso o al cancelar el episodio).
    /// </summary>
    internal static async Task SincronizarIngresoAsync(IAlertaClinicaService alertas, IApplicationDbContext db, Episodio e, UrgenciasIngreso i,
        CancellationToken ct)
    {
        if (i.MenorSinAcompanante)
            await alertas.CrearSiNoExisteAsync(db, Cmd(UrgenciasAlertaTipos.MenorSinAcompanante, AlertaSeveridad.Advertencia,
                $"Menor sin acompanante - {e.Numero}", "Activar el protocolo de menor sin acompanante.", e), ct);
        else
            await alertas.CerrarPorEpisodioAsync(db, e.Id, AlertaModulo.Urgencias, [UrgenciasAlertaTipos.MenorSinAcompanante], "Acompanante registrado", ct);

        if (i.SospechaViolencia || i.ConductaSuicida)
        {
            // E2 (Ola 4B): si ya estaba abierta, la causa se actualiza a los flags que quedan.
            var cmd = Cmd(UrgenciasAlertaTipos.NotificacionObligatoria, AlertaSeveridad.Advertencia, TituloNotificacion, TituloNotificacion, e,
                payload: new { causa = Causa(i) });
            var r = await alertas.CrearSiNoExisteAsync(db, cmd, ct);
            if (!r.Creada) await alertas.ActualizarPayloadAsync(db, r.AlertaId, cmd.PayloadJson, ct);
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
