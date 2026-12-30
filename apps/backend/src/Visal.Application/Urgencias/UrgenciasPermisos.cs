using System.Security.Claims;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 2B: gate de /config/urgencias y /config/aprobadores-clinicos, leido del ClaimsPrincipal del servidor
/// (AE-7). FAIL-CLOSED, igual que <c>PlataformaPermisos</c>: sin claim "perms" y sin rol administrativo no hay acceso.
/// Separacion de funciones (ADR-001 seccion 3): <c>cfg-urgencias</c> edita y NO aprueba. Para aprobar hace falta el
/// permiso EXPLICITO <c>urgencias.protocolo_aprobar</c> (ni Owner/Admin ni SuperAdmin lo tienen implicito) y ademas
/// una fila activa en aprobadores_clinicos para el ambito y la sede, que el servicio vuelve a validar.
/// Ola 3A (B5): operacion del tablero con el mismo criterio fail-closed. Ver = urgencias; prealerta, llegada y datos =
/// urgencias.admitir; box = urgencias.ubicar; reconciliacion NN = episodios.reconciliar_nn (solicita) y
/// episodios.autorizar_reconciliar_nn (confirma). Owner/Admin/SuperAdmin los tienen implicitos (criterio de la 8.1 en
/// IRolService); la separacion de la reconciliacion la garantiza el servicio (quien confirma es otro usuario).
/// Ola 4A (C18): triaje, previsualizar y signos = urgencias.triaje; cambio de nivel = urgencias.override; acuse de
/// alertas = urgencias.alertas; causa de la notificacion obligatoria (D33, C9) = urgencias.ver_casos_sensibles.
/// Ola 5A: iniciar atencion y abrir HC = urgencias.atender; codigos = urgencias.codigos; declarar saturacion =
/// urgencias.saturacion. La Negra ademas requiere el codigo de Direccion Medica (D35), aun no disponible (F6).
/// Ola 6B: cerrar con destino = urgencias.cerrar; egreso del menor sin acompanante = urgencias.egreso_menor_autorizar;
/// dejar el box disponible sin limpieza = ubicaciones.saltar_limpieza (excepcional). Pasar a observacion = urgencias.ubicar.
/// Ola 7A (J1): indicadores (incluye la tabla por profesional) = urgencias.kpis; el export de la Lista pide Ver.
/// Ola 8B-2 (Q3, Q7, N9): levantar una Negra = urgencias.autorizar_saturacion_negra (Direccion Medica); habilitar la politica en
/// produccion = urgencias.habilitar_produccion. Ambos EXPLICITOS (claim perms), sin implicito por rol, como ProtocoloAprobar.
/// Ola 8E (U12, R2): muestreo y evaluacion ciega de concordancia = urgencias.kappa, EXPLICITO (claim perms) como los anteriores.
/// </summary>
public sealed record UrgenciasPermisos(bool EsAdmin, bool CfgUrgencias, bool CfgAprobadoresClinicos, bool ProtocoloAprobar,
    bool Ver = false, bool Admitir = false, bool Ubicar = false, bool ReconciliarNn = false, bool AutorizarReconciliarNn = false,
    bool Triaje = false, bool Override = false, bool Alertas = false, bool VerCasosSensibles = false,
    bool Atender = false, bool Codigos = false, bool Saturacion = false,
    bool Cerrar = false, bool EgresoMenor = false, bool SaltarLimpieza = false,
    bool Kpis = false,
    bool AutorizarSaturacionNegra = false, bool HabilitarProduccion = false,
    bool Kappa = false)
{
    /// <summary>
    /// IMP-159 (USUARIO 2026-12-30): el motivo de consulta de un episodio con violencia o conducta suicida lo ven quien tiene
    /// ver_casos_sensibles y quien atiende (triaje o atencion); los demas ven "Reservado". Igual con las observaciones del
    /// ingreso y el resumen de la prealerta.
    /// </summary>
    public bool VerMotivoReservado => VerCasosSensibles || Triaje || Atender;

    public const string PermCfgUrgencias = "cfg-urgencias";
    public const string PermCfgAprobadoresClinicos = "cfg-aprobadores-clinicos";
    public const string PermProtocoloAprobar = "urgencias.protocolo_aprobar";
    public const string PermVer = "urgencias";
    public const string PermAdmitir = "urgencias.admitir";
    public const string PermUbicar = "urgencias.ubicar";
    public const string PermReconciliarNn = "episodios.reconciliar_nn";
    public const string PermAutorizarReconciliarNn = "episodios.autorizar_reconciliar_nn";
    public const string PermTriaje = "urgencias.triaje";
    public const string PermOverride = "urgencias.override";
    public const string PermAlertas = "urgencias.alertas";
    public const string PermVerCasosSensibles = "urgencias.ver_casos_sensibles";
    public const string PermAtender = "urgencias.atender";
    public const string PermCodigos = "urgencias.codigos";
    public const string PermSaturacion = "urgencias.saturacion";
    public const string PermCerrar = "urgencias.cerrar";
    public const string PermEgresoMenor = "urgencias.egreso_menor_autorizar";
    public const string PermSaltarLimpieza = "ubicaciones.saltar_limpieza";
    public const string PermKpis = "urgencias.kpis";
    public const string PermAutorizarSaturacionNegra = "urgencias.autorizar_saturacion_negra";
    public const string PermHabilitarProduccion = "urgencias.habilitar_produccion";
    public const string PermKappa = "urgencias.kappa";

    public static UrgenciasPermisos Desde(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        static bool Igual(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        var esAdmin = Igual(user.FindFirst("platform_role")?.Value, "SuperAdmin")
            || Igual(user.FindFirst("tenant_role")?.Value, "Owner")
            || Igual(user.FindFirst("tenant_role")?.Value, "Admin")
            || Igual(user.FindFirst("rol_nombre")?.Value, "Administrador");
        var perms = new HashSet<string>(
            (user.FindFirst("perms")?.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        return new UrgenciasPermisos(
            EsAdmin: esAdmin,
            CfgUrgencias: esAdmin || perms.Contains(PermCfgUrgencias),
            CfgAprobadoresClinicos: esAdmin || perms.Contains(PermCfgAprobadoresClinicos),
            ProtocoloAprobar: perms.Contains(PermProtocoloAprobar),
            Ver: esAdmin || perms.Contains(PermVer),
            Admitir: esAdmin || perms.Contains(PermAdmitir),
            Ubicar: esAdmin || perms.Contains(PermUbicar),
            ReconciliarNn: esAdmin || perms.Contains(PermReconciliarNn),
            AutorizarReconciliarNn: esAdmin || perms.Contains(PermAutorizarReconciliarNn),
            Triaje: esAdmin || perms.Contains(PermTriaje),
            Override: esAdmin || perms.Contains(PermOverride),
            Alertas: esAdmin || perms.Contains(PermAlertas),
            VerCasosSensibles: esAdmin || perms.Contains(PermVerCasosSensibles),
            Atender: esAdmin || perms.Contains(PermAtender),
            Codigos: esAdmin || perms.Contains(PermCodigos),
            Saturacion: esAdmin || perms.Contains(PermSaturacion),
            Cerrar: esAdmin || perms.Contains(PermCerrar),
            EgresoMenor: esAdmin || perms.Contains(PermEgresoMenor),
            SaltarLimpieza: esAdmin || perms.Contains(PermSaltarLimpieza),
            Kpis: esAdmin || perms.Contains(PermKpis),
            AutorizarSaturacionNegra: perms.Contains(PermAutorizarSaturacionNegra),
            HabilitarProduccion: perms.Contains(PermHabilitarProduccion),
            Kappa: perms.Contains(PermKappa));
    }
}
