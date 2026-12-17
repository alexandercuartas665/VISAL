using Visal.Application.Episodios;
using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;

namespace Visal.SuperAdmin.Components.Hospitalizacion;

/// <summary>Capa 9 Ola 3: textos de la operacion de hospitalizacion. Horas y duraciones: <c>UrgenciasUi</c>.</summary>
internal static class HospitalizacionUi
{
    public static string Estado(EpisodioEstado e) => e switch
    {
        EpisodioEstado.Planned => "Espera cama",
        EpisodioEstado.Arrived => "En cama, sin recibir",
        EpisodioEstado.InProgress => "Hospitalizado",
        EpisodioEstado.OnLeave => "Permiso de salida",
        EpisodioEstado.Finished => "Egresado",
        EpisodioEstado.Cancelled => "Cancelado",
        EpisodioEstado.EnteredInError => "Anulado",
        _ => e.ToString(),
    };

    public static string Estado(SolicitudEstado e) => e switch
    {
        SolicitudEstado.CamaAsignada => "Cama reservada",
        _ => e.ToString(),
    };

    public static string Origen(SolicitudOrigen o) => o switch
    {
        SolicitudOrigen.Referencia => "Referencia (otra institucion)",
        SolicitudOrigen.Quirofano => "Cirugia",
        SolicitudOrigen.Uci => "UCI",
        SolicitudOrigen.ConsultaExterna => "Consulta externa",
        _ => o.ToString(),
    };

    /// <summary>Origen de un episodio que llego sin solicitud, segun el episodio del que viene.</summary>
    public static SolicitudOrigen OrigenDe(EpisodioTipo? padre) => padre switch
    {
        EpisodioTipo.Urgencias => SolicitudOrigen.Urgencias,
        EpisodioTipo.Quirofano => SolicitudOrigen.Quirofano,
        EpisodioTipo.Uci => SolicitudOrigen.Uci,
        _ => SolicitudOrigen.Otro,
    };

    /// <summary>Tipo de episodio que exige el origen; null si no necesita ninguno.</summary>
    public static EpisodioTipo? EpisodioQueExige(SolicitudOrigen o) => o switch
    {
        SolicitudOrigen.Urgencias => EpisodioTipo.Urgencias,
        SolicitudOrigen.Quirofano => EpisodioTipo.Quirofano,
        SolicitudOrigen.Uci => EpisodioTipo.Uci,
        _ => null,
    };

    public static string Aislamiento(LocationAislamiento? a) => a?.ToString() ?? "Ninguno";

    public static string Motivo(UbicacionMotivo m) => m == UbicacionMotivo.CambioCama ? "Cambio de cama" : Urgencias.UrgenciasUi.Motivo(m);

    /// <summary>"54 a F"; vacio si no hay edad ni sexo (NN).</summary>
    public static string EdadSexo(int? edad, string? sexo) =>
        string.Join(" ", new[] { edad is int e ? e + " a" : null, string.IsNullOrWhiteSpace(sexo) ? null : sexo[..1] }.Where(x => x is not null));

    public static string Simbolo(LocationEstado e) => e switch
    {
        LocationEstado.Ocupada or LocationEstado.Aislamiento => "#",
        LocationEstado.Reservada => "~",
        LocationEstado.Limpieza => "*",
        LocationEstado.Mantenimiento => "=",
        LocationEstado.Bloqueada => "X",
        _ => "",
    };

    /// <summary>Los componentes de alertas son los de Urgencias; solo miran estos dos permisos.</summary>
    public static Visal.Application.Urgencias.UrgenciasPermisos DeAlertas(HospitalizacionPermisos p) => new(p.EsAdmin, false, false, false, Alertas: p.Alertas);

    public static string Cama(LocationDto c) => c.Codigo ?? c.Nombre;

    /// <summary>"aislamiento: Contacto - monitor".</summary>
    public static string Requisitos(SolicitudIngresoDto s)
    {
        var r = string.Join(" - ", new[] { s.AislamientoRequerido is { } a ? "aislamiento " + a.ToString().ToLowerInvariant() : null, s.RequiereMonitoreo ? "monitor" : null }
            .Where(x => x is not null));
        return r.Length == 0 ? "-" : r;
    }

    public static string TextoSolicitud(SolicitudIngresoDto s) =>
        $"{s.EpisodioNumero} - {s.PacienteNombre} - {s.ServicioSolicitado}{(Requisitos(s) is var r && r == "-" ? "" : " (" + r + ")")}";

    public static readonly IReadOnlyDictionary<string, string> EtiquetasTimeline = new Dictionary<string, string>
    {
        ["hospitalizacion.recibir"] = "Recibido por enfermeria",
        ["hospitalizacion.trasladar"] = "Traslado pedido",
        ["hospitalizacion.traslado_recibir"] = "Traslado recibido",
        ["hospitalizacion.traslado_cancelar"] = "Traslado cancelado",
        ["hospitalizacion.aislamiento_declarar"] = "Aislamiento declarado",
        ["hospitalizacion.aislamiento_levantar"] = "Aislamiento levantado",
        ["hospitalizacion.cambiar_tratante"] = "Cambio de medico tratante",
        ["hospitalizacion.cambiar_servicio"] = "Cambio de servicio tratante",
        ["hospitalizacion.alta_prevista"] = "Alta prevista",
        ["hospitalizacion.ingreso_anular"] = "Ingreso anulado",
    };
}
