using Visal.Domain.Entities;

namespace Visal.Domain.Hospitalizacion;

/// <summary>Hechos del egreso que arma el servicio (Capa 9 doc 4 seccion 2).</summary>
/// <param name="ChecklistObligatorioCompleto">Todos los items obligatorios del checklist congelado cumplidos.</param>
/// <param name="TieneHijosAbiertos">Episodio hijo (UCI, Quirofano) sin cerrar.</param>
/// <param name="EsNoRetorno">La salida se registra como fuga o abandono (no retorno de un permiso o fuga directa).</param>
/// <param name="TienePermisoNoRetorno">El usuario tiene hospitalizacion.egreso_no_retorno.</param>
public sealed record EgresoContexto(
    EpisodioTipoEgreso? TipoEgreso = null,
    bool AltaMedicaRegistrada = false,
    bool TieneDiagnosticoEgreso = false,
    bool TieneMedicoAlta = false,
    bool EpicrisisCerrada = false,
    bool HcIngresoCerrada = false,
    bool ConciliacionConfirmada = false,
    bool ChecklistObligatorioCompleto = false,
    bool TieneHijosAbiertos = false,
    bool TienePermisoSalidaVigente = false,
    bool TieneDestino = false,
    bool TieneCausaMuerte = false,
    bool TieneCertificante = false,
    bool TieneAltaVoluntariaFirmada = false,
    bool EsNoRetorno = false,
    bool TienePermisoNoRetorno = false,
    bool TieneMotivoNoRetorno = false);

/// <summary>Lo que la politica de la sede exige para la salida fisica.</summary>
public sealed record EgresoExigencias(bool Epicrisis, bool CierreHc, bool Conciliacion)
{
    public static EgresoExigencias Desde(HospitalizacionPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new(policy.ExigirEpicrisisParaSalida, policy.ExigirCierreHcParaSalida, policy.ExigirConciliacionParaSalida);
    }
}

/// <summary>
/// Reglas del egreso hospitalario (Capa 9 doc 3 seccion 7, HOS-RN-04 y HOS-RN-08). Puras; devuelven todos los motivos
/// juntos para que la pantalla los muestre de una vez. Lista vacia = valido.
/// </summary>
public static class EgresoValidator
{
    /// <summary>Fuga y abandono: nadie ordena el alta, asi que no se exige.</summary>
    public static bool EsFugaOAbandono(EpisodioTipoEgreso? tipo) =>
        tipo is EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono;

    /// <summary>Solo el fallecimiento, la fuga y el abandono salen con la epicrisis pendiente (HOS-PA-08: la voluntaria no).</summary>
    public static bool AdmiteEpicrisisPendiente(EpisodioTipoEgreso? tipo) =>
        tipo == EpisodioTipoEgreso.Fallecimiento || EsFugaOAbandono(tipo);

    public static IReadOnlyList<string> ValidarAltaMedica(EgresoContexto ctx)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        var errores = new List<string>();
        switch (ctx.TipoEgreso)
        {
            case null:
                errores.Add("Indica el tipo de egreso.");
                break;
            case EpisodioTipoEgreso.Hospitalizacion or EpisodioTipoEgreso.CierreContractual:
                errores.Add("Ese tipo de egreso no aplica a una hospitalizacion.");
                break;
            case EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono:
                errores.Add("La fuga y el abandono no llevan alta medica; registralos como no retorno.");
                break;
        }
        if (!ctx.TieneDiagnosticoEgreso) errores.Add("Registra el diagnostico de egreso.");
        if (!ctx.TieneMedicoAlta) errores.Add("Indica el medico que da el alta.");
        ValidarDatosPorTipo(ctx, errores);
        return errores;
    }

    /// <summary>
    /// Excepcion explicita: fuga y abandono no exigen alta medica, epicrisis, HC cerrada, conciliacion, checklist ni
    /// permiso de salida cerrado; exigen el permiso de no retorno y el motivo. En todos los casos ningun hijo abierto.
    /// </summary>
    public static IReadOnlyList<string> ValidarSalidaFisica(EgresoContexto ctx, EgresoExigencias exigencias)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(exigencias);
        var errores = new List<string>();
        if (ctx.TieneHijosAbiertos)
            errores.Add("El paciente tiene un episodio de UCI o cirugia abierto; cierralo primero.");

        if (EsFugaOAbandono(ctx.TipoEgreso))
        {
            if (!ctx.TienePermisoNoRetorno) errores.Add("No tienes permiso para cerrar por fuga o abandono.");
            if (!ctx.TieneMotivoNoRetorno) errores.Add("Indica el motivo de la fuga o del abandono.");
            return errores;
        }
        if (ctx.EsNoRetorno)
            errores.Add("Un paciente que no retorna solo puede cerrarse por fuga o abandono.");

        if (!ctx.AltaMedicaRegistrada) errores.Add("Falta el alta medica.");
        if (ctx.TipoEgreso is null) errores.Add("Indica el tipo de egreso.");
        ValidarDatosPorTipo(ctx, errores);
        if (exigencias.Epicrisis && !ctx.EpicrisisCerrada && !AdmiteEpicrisisPendiente(ctx.TipoEgreso))
            errores.Add("La epicrisis no esta cerrada.");
        if (exigencias.CierreHc && !ctx.HcIngresoCerrada) errores.Add("La historia clinica de ingreso no esta cerrada.");
        if (exigencias.Conciliacion && !ctx.ConciliacionConfirmada) errores.Add("Falta confirmar la conciliacion de medicamentos.");
        if (!ctx.ChecklistObligatorioCompleto) errores.Add("Faltan items obligatorios de la lista de egreso.");
        if (ctx.TienePermisoSalidaVigente) errores.Add("El paciente tiene un permiso de salida abierto; registra el retorno primero.");
        return errores;
    }

    private static void ValidarDatosPorTipo(EgresoContexto ctx, List<string> errores)
    {
        switch (ctx.TipoEgreso)
        {
            case EpisodioTipoEgreso.Fallecimiento:
                if (!ctx.TieneCausaMuerte) errores.Add("Registra la causa de la muerte.");
                if (!ctx.TieneCertificante) errores.Add("Indica el medico que certifica el fallecimiento.");
                break;
            case EpisodioTipoEgreso.AltaVoluntaria:
                if (!ctx.TieneAltaVoluntariaFirmada) errores.Add("Falta el documento firmado de alta voluntaria.");
                break;
            case EpisodioTipoEgreso.Traslado or EpisodioTipoEgreso.Remision:
                if (!ctx.TieneDestino) errores.Add("Indica la institucion o el destino del paciente.");
                break;
        }
    }
}
