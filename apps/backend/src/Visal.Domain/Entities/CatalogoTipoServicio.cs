using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Catalogo dinamico de "modulos" o tipos de servicio contratado (CONSULTA,
/// TERAPIA, ENFERMERIA, EQUIPOS, INSUMOS, ...). Antes vivia como cadena libre
/// en <c>servicios_contrato.modulo</c> y en columnas boolean hardcodeadas
/// (CoordinaTerapias, CoordinaConsultas, ...), lo que impedia agregar tipos
/// nuevos sin tocar codigo. Este catalogo es la unica fuente de verdad:
///
/// - Import Excel de servicios de contrato valida contra Codigo.
/// - Coordinacion filtra por Codigo (via tabla N:N tenant_user_tipos_coordinados).
/// - Menu HC por tipo (/config/menu-hc) renderiza una columna por fila activa.
/// - Wizard de asignacion (/asignacion) pobla el dropdown desde este catalogo.
///
/// Cada tenant administra su propia lista. Valores canonicos por convencion:
/// CODIGO en MAYUSCULAS, sin tildes, singular (CONSULTA, no CONSULTAS).
/// </summary>
public class CatalogoTipoServicio : TenantEntity
{
    /// <summary>Codigo canonico usado como llave logica en servicios_contrato.modulo
    /// y asignaciones.modulo. En MAYUSCULAS, sin tildes, unico por tenant.</summary>
    public string Codigo { get; set; } = null!;

    /// <summary>Etiqueta que se muestra en la UI. Puede tener acentos y minusculas.</summary>
    public string Nombre { get; set; } = null!;

    /// <summary>Orden de visualizacion en columnas/dropdowns. Menor primero.</summary>
    public int Orden { get; set; }

    /// <summary>Si esta apagado no aparece en dropdowns nuevos; los datos historicos
    /// que lo referencien siguen validos.</summary>
    public bool Activo { get; set; } = true;

    /// <summary>
    /// Tipo de archivo RIPS al que corresponde este modulo. Valores conocidos:
    /// AC (Consultas), AP (Procedimientos), AT (Otros servicios), AM (Medicamentos).
    /// Se guarda como texto libre en MAYUSCULAS (2 chars) para permitir agregar
    /// tipos futuros sin migracion de enum. Null = sin clasificar.
    /// </summary>
    public string? TipoArchivoRips { get; set; }

    /// <summary>
    /// Tiempo maximo (en DIAS) que puede transcurrir entre la fecha de coordinacion
    /// y la fecha de atencion de la PRIMERA sesion de una asignacion de este tipo.
    /// Null = sin limite configurado (no se controla). Ej: 4 => la primera atencion
    /// debe quedar a mas tardar 4 dias despues de coordinada.
    /// </summary>
    public int? LimiteDiasPrimeraSesion { get; set; }

    /// <summary>
    /// Tiempo maximo (en HORAS) que puede transcurrir entre una sesion y la siguiente
    /// (de la segunda sesion en adelante) para asignaciones de este tipo.
    /// Null = sin limite configurado (no se controla).
    /// </summary>
    public int? LimiteHorasSesionesSiguientes { get; set; }

    /// <summary>
    /// Patron de cierre de la historia clinica para asignaciones de este tipo (ver
    /// <see cref="PatronCierreHc"/>): LIBRE, MISMO_DIA, HORAS_ATENCION u OPORTUNIDAD.
    /// Cada agencia (tenant) define el suyo por tipo. Null = comportamiento historico:
    /// OPORTUNIDAD si hay limites configurados, si no LIBRE.
    /// </summary>
    public string? PatronCierre { get; set; }

    /// <summary>Horas maximas entre la fecha de atencion y el registro/cierre de la HC, para
    /// el patron HORAS_ATENCION. Null/0 = sin control.</summary>
    public int? HorasLimiteCierre { get; set; }

    /// <summary>IMP-110: si es false, las HC de asignaciones de este tipo NO se pueden descartar
    /// (inactivar) desde Atencion, salvo Owner/Admin/rol Administrador/Super Admin o el permiso
    /// "historias.descartar-bloqueado". Por defecto true (comportamiento historico).</summary>
    public bool PermiteDescartarHc { get; set; } = true;
}

/// <summary>Patrones de cierre de HC configurables por tipo de servicio (por agencia).</summary>
public static class PatronCierreHc
{
    /// <summary>Sin control: la HC se cierra cuando sea.</summary>
    public const string Libre = "LIBRE";
    /// <summary>La HC debe cerrarse el mismo dia (hora Colombia) de la fecha de atencion.</summary>
    public const string MismoDia = "MISMO_DIA";
    /// <summary>La HC debe registrarse/cerrarse a mas tardar N horas despues de la fecha de atencion.</summary>
    public const string HorasAtencion = "HORAS_ATENCION";
    /// <summary>Limites de oportunidad: 1a sesion N dias desde la coordinacion; siguientes N horas.</summary>
    public const string Oportunidad = "OPORTUNIDAD";

    public static readonly IReadOnlyList<string> Todos = new[] { Libre, MismoDia, HorasAtencion, Oportunidad };

    /// <summary>Patron efectivo: el configurado si es valido; si no (null/legado), OPORTUNIDAD
    /// cuando hay limites de oportunidad y LIBRE en otro caso.</summary>
    public static string Efectivo(string? patron, int? limiteDias, int? limiteHoras)
    {
        var p = (patron ?? "").Trim().ToUpperInvariant();
        if (Todos.Contains(p)) { return p; }
        return (limiteDias is not null || limiteHoras is not null) ? Oportunidad : Libre;
    }
}

