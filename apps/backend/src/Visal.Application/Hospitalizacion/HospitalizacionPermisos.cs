using System.Security.Claims;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Permisos de Hospitalizacion leidos del ClaimsPrincipal del servidor, con el criterio de <c>UrgenciasPermisos</c>: sin
/// claim "perms" y sin rol administrativo no hay acceso. <c>cfg-hospitalizacion</c> edita y NO aprueba: aprobar y habilitar
/// la sede piden <c>hospitalizacion.policy_aprobar</c> explicito (ni el administrador lo tiene implicito). Los servicios de
/// la operacion reciben este objeto y vuelven a exigir el permiso: no basta con ocultar el boton.
/// </summary>
/// <param name="VerNombre">Ve nombre, documento y datos clinicos; sin el, solo iniciales y numero de episodio.</param>
/// <param name="AtenderUrgencias">Con Solicitar, permite pedir cama desde un episodio de urgencias (decision 8).</param>
public sealed record HospitalizacionPermisos(bool EsAdmin, bool Configurar, bool PolicyAprobar,
    bool Ver = false, bool Solicitar = false, bool AsignarCama = false, bool Ingresar = false, bool VerNombre = false,
    bool AtenderUrgencias = false, bool VerUrgencias = false,
    bool OperarUbicaciones = false, bool BloquearUbicaciones = false, bool SaltarLimpieza = false,
    bool Trasladar = false, bool CambiarTratante = false, bool PlanCuidado = false, bool Interconsulta = false, bool ResponderInterconsulta = false,
    bool PermisoSalida = false, bool Alertas = false, bool LevantarAislamiento = false, bool Historias = false,
    bool Limpieza = false, bool ConteoFisico = false, bool Codigos = false,
    bool AltaMedica = false, bool Egresar = false, bool EgresoNoRetorno = false, bool CierreAdministrativo = false, bool Kpis = false,
    bool VerCasosSensibles = false)
{
    /// <summary>
    /// IMP-159 (USUARIO 2026-12-30): el motivo que viene de un caso sensible de urgencias lo ven quien tiene
    /// ver_casos_sensibles y quien atiende (plan de cuidados, interconsultas, alta medica o atencion de urgencias, que lo escribe).
    /// </summary>
    public bool VerMotivoReservado => VerCasosSensibles || PlanCuidado || Interconsulta || ResponderInterconsulta || AltaMedica || AtenderUrgencias;

    public const string PermVerCasosSensibles = "hospitalizacion.ver_casos_sensibles";
    public const string PermConfigurar = "cfg-hospitalizacion";
    public const string PermPolicyAprobar = "hospitalizacion.policy_aprobar";
    public const string PermVer = "hospitalizacion";
    public const string PermSolicitar = "hospitalizacion.solicitar";
    public const string PermAsignarCama = "hospitalizacion.asignar_cama";
    public const string PermIngresar = "hospitalizacion.ingresar";
    public const string PermTrasladar = "hospitalizacion.trasladar";
    public const string PermCambiarTratante = "hospitalizacion.cambiar_tratante";
    public const string PermPlanCuidado = "hospitalizacion.plan_cuidado";
    public const string PermInterconsulta = "hospitalizacion.interconsulta";
    public const string PermResponderInterconsulta = "hospitalizacion.interconsulta.responder";
    public const string PermPermisoSalida = "hospitalizacion.permiso_salida";
    public const string PermAlertas = "hospitalizacion.alertas";
    public const string PermLevantarAislamiento = "hospitalizacion.levantar_aislamiento";
    public const string PermLimpieza = "hospitalizacion.limpieza";
    public const string PermConteoFisico = "hospitalizacion.conteo_fisico";
    public const string PermCodigos = "hospitalizacion.codigos";
    public const string PermAltaMedica = "hospitalizacion.alta_medica";
    public const string PermEgresar = "hospitalizacion.egresar";
    public const string PermEgresoNoRetorno = "hospitalizacion.egreso_no_retorno";
    public const string PermCierreAdministrativo = "hospitalizacion.cierre_administrativo";
    public const string PermKpis = "hospitalizacion.kpis";

    public static HospitalizacionPermisos Desde(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        // Misma regla de administrador que Urgencias (una sola definicion).
        var urgencias = Urgencias.UrgenciasPermisos.Desde(user);
        var perms = new HashSet<string>(
            (user.FindFirst("perms")?.Value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        bool Tiene(string clave) => urgencias.EsAdmin || perms.Contains(clave);
        return new HospitalizacionPermisos(urgencias.EsAdmin, Tiene(PermConfigurar), perms.Contains(PermPolicyAprobar),
            Ver: Tiene(PermVer), Solicitar: Tiene(PermSolicitar), AsignarCama: Tiene(PermAsignarCama), Ingresar: Tiene(PermIngresar),
            // Quien recibe al paciente tiene que poder identificarlo aunque no abra historias.
            VerNombre: Tiene("historias") || Tiene(PermIngresar),
            AtenderUrgencias: urgencias.Atender, VerUrgencias: urgencias.Ver,
            OperarUbicaciones: Tiene("ubicaciones.operar"), BloquearUbicaciones: Tiene("ubicaciones.bloquear"),
            SaltarLimpieza: urgencias.SaltarLimpieza,
            Trasladar: Tiene(PermTrasladar), CambiarTratante: Tiene(PermCambiarTratante), PlanCuidado: Tiene(PermPlanCuidado),
            Interconsulta: Tiene(PermInterconsulta), ResponderInterconsulta: Tiene(PermResponderInterconsulta),
            PermisoSalida: Tiene(PermPermisoSalida), Alertas: Tiene(PermAlertas), LevantarAislamiento: Tiene(PermLevantarAislamiento), Historias: Tiene("historias"),
            Limpieza: Tiene(PermLimpieza), ConteoFisico: Tiene(PermConteoFisico), Codigos: Tiene(PermCodigos),
            AltaMedica: Tiene(PermAltaMedica), Egresar: Tiene(PermEgresar), EgresoNoRetorno: Tiene(PermEgresoNoRetorno),
            CierreAdministrativo: Tiene(PermCierreAdministrativo), Kpis: Tiene(PermKpis),
            VerCasosSensibles: Tiene(PermVerCasosSensibles));
    }

    /// <summary>Verifica la limpieza terminada (enfermeria): quien recibe pacientes u opera las ubicaciones.</summary>
    public bool VerificarLimpieza => Ingresar || OperarUbicaciones;

    internal static void Exigir(bool permiso, string accion, string clave)
    {
        if (!permiso) throw new InvalidOperationException($"{accion} requiere el permiso {clave}.");
    }
}
