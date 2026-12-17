namespace Visal.Domain.Urgencias;

/// <summary>Capa 8 doc 3 seccion 6: codigos de <c>AlertaClinica.Tipo</c> que emite Urgencias.</summary>
public static class UrgenciasAlertaTipos
{
    public const string ReevaluacionVencida = "urg.reevaluacion_vencida";
    public const string TiempoObjetivoExcedido = "urg.tiempo_objetivo_excedido";
    public const string CriticoSinUbicacion = "urg.critico_sin_ubicacion";
    public const string CodigoActivado = "urg.codigo_activado";
    public const string SaturacionCambio = "urg.saturacion_cambio";
    public const string NnProlongado = "urg.nn_prolongado";
    public const string PrealertaSinLlegada = "urg.prealerta_sin_llegada";
    public const string MenorSinAcompanante = "urg.menor_sin_acompanante";
    public const string NotificacionObligatoria = "urg.notificacion_obligatoria";
    /// <summary>8G (cierre de la Ola 8): al cerrar o cancelar el Desastre, abreviado vigente sin triaje completo.</summary>
    public const string TriajeCompletoPendiente = "urg.triaje_completo_pendiente";
    /// <summary>IMP-133 (Capa 9, D28): hospitalizacion cancelo o rechazo la cama; el paciente sigue en atencion en urgencias.</summary>
    public const string IngresoDevuelto = "urg.ingreso_devuelto";
    /// <summary>IMP-135: se anulo un ingreso a cama hecho por error; el paciente vuelve a urgencias sin box.</summary>
    public const string IngresoAnulado = "urg.ingreso_anulado";
}
