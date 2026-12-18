namespace Visal.Domain.Hospitalizacion;

/// <summary>
/// Capa 9 doc 3 seccion 9: codigos de <c>AlertaClinica.Tipo</c> que emite Hospitalizacion, siempre con
/// <c>AlertaModulo.Hospitalizacion</c>.
/// </summary>
public static class HospitalizacionAlertaTipos
{
    public const string SolicitudSinCama = "hos.solicitud_sin_cama";
    public const string EstanciaProlongada = "hos.estancia_prolongada";
    public const string PermisoSalidaVencido = "hos.permiso_salida_vencido";
    public const string LimpiezaDemorada = "hos.limpieza_demorada";
    public const string DiscrepanciaFisica = "hos.discrepancia_fisica";
    public const string SinEvolucion24h = "hos.sin_evolucion_24h";
    public const string InterconsultaSinRespuesta = "hos.interconsulta_sin_respuesta";
    /// <summary>Decision del usuario 2026-12-17: aviso a quienes responden interconsultas, al pedirla.</summary>
    public const string InterconsultaSolicitada = "hos.interconsulta_solicitada";
    public const string AltaPrevistaVencida = "hos.alta_prevista_vencida";
    /// <summary>Alta medica sin salida fisica pasadas SalidaTrasAltaHoras (O3 del veredicto de la ola 6: tipo propio, no el de alta prevista).</summary>
    public const string AltaSinSalida = "hos.alta_sin_salida";
    public const string EpicrisisPendiente = "hos.epicrisis_pendiente";
    public const string ContingenciaActiva = "hos.contingencia_activa";
    public const string ConteoFisicoPendiente = "hos.conteo_fisico_pendiente";
    public const string CodigoActivado = "hos.codigo_activado";
    public const string EgresoSinCierreAdministrativo = "hos.egreso_sin_cierre_administrativo";
    public const string AutorizacionVencida = "hos.autorizacion_vencida";
    /// <summary>Fuga, abandono o no retorno (Critica si el paciente tenia RiesgoFuga).</summary>
    public const string Fuga = "hos.fuga";
    public const string PlanCuidadoVencido = "hos.plan_cuidado_vencido";
    public const string ReporteDiario = "hos.reporte_diario";
    /// <summary>Reserva sin ingreso: primero avisa y despues dice que la cama se libero sola.</summary>
    public const string ReservaVencida = "hos.reserva_vencida";
    public const string TrasladoSinRecibir = "hos.traslado_sin_recibir";
    /// <summary>Aviso al comite de infecciones (D30).</summary>
    public const string AislamientoDeclarado = "hos.aislamiento_declarado";
}
