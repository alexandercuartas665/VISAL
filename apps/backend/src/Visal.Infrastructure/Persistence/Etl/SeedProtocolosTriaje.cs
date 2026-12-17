using System.Text;

namespace Visal.Infrastructure.Persistence.Etl;

/// <summary>
/// SQL idempotente de la Capa 8 Ola 2 (doc 3 seccion 12, migracion <c>SeedProtocolosTriajeNoAprobados</c>; ajuste A1
/// de nivel4): por cada tenant siembra
/// <list type="bullet">
/// <item>2 <c>FormDefinition</c> con Tipo TRIAJE: <c>TRIAJE-ADULTO</c> y <c>TRIAJE-PEDIATRIA</c> (estructura del
/// disenador de /formularios: secciones con campos <c>type = field</c>);</item>
/// <item><c>SET</c> v1 y <c>ESI</c> v1, ambos <c>Poblacion = General</c> con <c>TRIAJE-ADULTO</c>, SucursalId NULL,
/// Estado Borrador, EsSeed, sin aprobador; DefinicionJson = ejemplo del doc 3 seccion 2.1 (NO aprobado: la sede lo
/// copia, ajusta y aprueba). <c>TRIAJE-PEDIATRIA</c> queda sin protocolo sembrado;</item>
/// <item>la <c>UrgenciasPolicy</c> del tenant (SucursalId NULL, Borrador, EsSeed, HabilitadoProduccion = false,
/// PermitirProtocoloNoAprobado = false, defaults del doc 3 seccion 9).</item>
/// </list>
/// Solo inserta lo que falta (por tenant + codigo / codigo + poblacion + version / sede NULL): volver a correrlo no
/// duplica. Si el tenant ya tiene <c>TRIAJE-ADULTO</c> con otro Tipo, no se toca y los protocolos no se siembran.
/// Lo usan la migracion (todos los tenants) y el onboarding de un tenant nuevo (<see cref="ScriptPara"/>, IMP-90).
/// </summary>
public static class SeedProtocolosTriaje
{
    public const string FormAdulto = "TRIAJE-ADULTO";
    public const string FormPediatria = "TRIAJE-PEDIATRIA";

    private const string Tenants = "FROM tenants t";
    private const string JsonVacio = "{}";

    /// <summary>
    /// Capa 8 Ola 4A (Q12 nivel4, IMP-90): <c>KpiUmbralesJson</c> sembrado SOLO en la politica del tenant NUEVO
    /// (onboarding). Valores del doc 2 seccion 15.1 / doc 3 seccion 9; el cliente los ajusta por pantalla. La migracion
    /// sigue sembrando <c>{}</c> (no cambia lo ya migrado).
    /// Ola 8D (U7, P7, IMP-90 ampliada): las claves de la seccion 15 que tienen valor en el requerimiento. Verde y Roja de
    /// saturacion llevan alerta = objetivo porque el requerimiento solo da el objetivo (Q-8D-6: sin franja intermedia);
    /// overridesDesviaciones usa la alerta como k desviaciones. No se siembran estanciaP75Min ni
    /// observacionEstanciaP75Min (sin valor), sobretriajePct (sin tiposDocumento no se calcula) ni hitos ni bundles de
    /// codigos (el requerimiento da tiempos, no porcentajes).
    /// </summary>
    public const string KpiTenantNuevo = """{"llegadaTriajeP75Min":{"objetivo":10,"alerta":15},"triajeMedicoAlertaPct":{"objetivo":0,"alerta":50},"reevaluacionesATiempoPct":{"objetivo":95,"alerta":90},"abandonoPct":{"objetivo":2,"alerta":5},"ocupacionBoxP95Pct":{"objetivo":85,"alerta":95},"reingreso72hPct":{"objetivo":3,"alerta":5},"overridesDesviaciones":{"objetivo":2,"alerta":2},"saturacionNegraMin":{"objetivo":0,"alerta":0},"saturacionVerdePct":{"objetivo":90,"alerta":90},"saturacionRojaPct":{"objetivo":2,"alerta":2},"concordanciaKappa":{"objetivo":0.70,"alerta":0.70}}""";

    /// <summary>
    /// Ola 8D (U15, Q-8D-7): checklist de saturacion del requerimiento (seccion 12.5) sembrado SOLO en la politica del
    /// tenant nuevo; editable (la politica nace en Borrador). El demo y las filas existentes no cambian.
    /// </summary>
    public const string SaturacionChecklistTenantNuevo = """{"Amarilla":["Alertar al coordinador de urgencias","Revisar altas pendientes"],"Roja":["Suspender electivos de urgencias","Activar refuerzo de personal"],"Negra":["Cerrar a ambulancias nuevas (con Direccion Medica)","Desviar a hospital de red"]}""";

    // Declarados ANTES de los esquemas: los inicializadores estaticos corren en orden textual.
    private static readonly string[] SiNo = { "Si", "No" };

    private static readonly string[] Tep =
    {
        "Estable", "Disfuncion del SNC", "Dificultad respiratoria", "Fallo respiratorio",
        "Shock compensado", "Shock descompensado", "Fallo cardiopulmonar",
    };

    public static readonly string SchemaAdulto = Schema(pediatria: false);
    public static readonly string SchemaPediatria = Schema(pediatria: true);

    /// <summary>Ejemplo del doc 3 seccion 2.1 (sin la nota de diseno). El mismo para SET v1 y ESI v1.</summary>
    public const string DefinicionEjemplo = """
{"niveles":[
{"nivel":1,"nombre":"Reanimacion","color":"#dc2626","tiempoObjetivoMin":0,"reevaluacionCadaMin":0,"circuito":"Reanimacion"},
{"nivel":2,"nombre":"Emergencia","color":"#ea580c","tiempoObjetivoMin":15,"reevaluacionCadaMin":15,"circuito":"Reanimacion"},
{"nivel":3,"nombre":"Urgencia","color":"#ca8a04","tiempoObjetivoMin":30,"reevaluacionCadaMin":30,"circuito":"Consulta"},
{"nivel":4,"nombre":"Menos urgente","color":"#16a34a","tiempoObjetivoMin":60,"reevaluacionCadaMin":60,"circuito":"Rapido"},
{"nivel":5,"nombre":"No urgente","color":"#2563eb","tiempoObjetivoMin":120,"reevaluacionCadaMin":120,"circuito":"Rapido"}],
"reglas":[
{"id":"R01","nivel":1,"cuando":{"campo":"glasgow","op":"<=","valor":8},"etiqueta":"Glasgow <= 8"},
{"id":"R02","nivel":1,"cuando":{"campo":"paro_cardiorrespiratorio","op":"==","valor":true},"etiqueta":"PCR"},
{"id":"R10","nivel":2,"cuando":{"campo":"spo2","op":"<","valor":90},"etiqueta":"SpO2 < 90%"},
{"id":"R11","nivel":2,"cuando":{"all":[{"campo":"fc","op":">","valor":130},{"campo":"pas","op":"<","valor":90}]},"etiqueta":"Shock"},
{"id":"R20","nivel":3,"cuando":{"campo":"dolor_eva","op":">=","valor":7},"etiqueta":"Dolor severo"},
{"id":"R90","nivel":5,"cuando":{"default":true},"etiqueta":"Sin discriminador"}],
"modoResolucion":"nivelMasUrgente",
"camposObligatorios":["motivo_consulta","fc","fr","pas","pad","spo2","temp","dolor_eva","glasgow"],
"codigosSugeridos":[
{"codigo":"Sepsis","cuando":{"all":[{"campo":"qsofa","op":">=","valor":2},{"campo":"sospecha_infeccion","op":"==","valor":true}]}},
{"codigo":"Ictus","cuando":{"all":[{"campo":"deficit_neurologico","op":"==","valor":true},{"campo":"horas_inicio_sintomas","op":"<","valor":4.5}]}}]}
""";

    /// <summary>
    /// Para <c>ExecuteSqlRaw</c> (seeder y tests): EF lee las llaves como marcadores de formato aunque no haya
    /// parametros, asi que el JSON del seed se duplica a <c>{{ }}</c>. <c>migrationBuilder.Sql</c> no lo necesita.
    /// </summary>
    public static string ParaSqlRaw(string sql) => sql.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal);

    /// <summary>Todos los tenants (migracion).</summary>
    public static string Script => Construir(Tenants, JsonVacio);

    /// <summary>Un solo tenant (onboarding, IMP-90; con <see cref="KpiTenantNuevo"/>). El Guid se formatea, no se concatena texto libre.</summary>
    public static string ScriptPara(Guid tenantId) => Construir($"FROM (SELECT id FROM tenants WHERE id = '{tenantId:D}') t", KpiTenantNuevo)
        // Ola 8D (U15): UPDATE aparte para no tocar el INSERT que comparte la migracion antigua (corre antes de la columna).
        + $"""

UPDATE urgencias_policies SET saturacion_checklist_json = '{SaturacionChecklistTenantNuevo}'::jsonb
WHERE tenant_id = '{tenantId:D}' AND sucursal_id IS NULL AND es_seed AND updated_at IS NULL AND saturacion_checklist_json IS NULL;
""";

    /// <summary>
    /// Down de la migracion (A5 nivel4): borra solo lo sembrado que nadie toco: protocolos y policy con EsSeed = true,
    /// sin aprobador y sin edicion (updated_at NULL), protocolos sin triajes; formatos TRIAJE sin edicion y que ya no
    /// usa ningun protocolo.
    /// </summary>
    public const string ScriptDown = """
DELETE FROM protocolos_triaje_version p
WHERE p.es_seed AND p.aprobado_por_usuario_id IS NULL AND p.updated_at IS NULL AND p.sucursal_id IS NULL
  AND p.codigo IN ('SET', 'ESI') AND p.version = 1
  AND NOT EXISTS (SELECT 1 FROM triajes x WHERE x.protocolo_version_id = p.id);
DELETE FROM urgencias_policies u
WHERE u.es_seed AND u.aprobado_por_usuario_id IS NULL AND u.updated_at IS NULL AND u.sucursal_id IS NULL;
DELETE FROM form_definitions f
WHERE f.codigo IN ('TRIAJE-ADULTO', 'TRIAJE-PEDIATRIA') AND f.tipo = 'TRIAJE' AND f.updated_at IS NULL
  AND NOT EXISTS (SELECT 1 FROM protocolos_triaje_version p WHERE p.form_definition_id = f.id);
""";

    private static string Construir(string tenants, string kpiUmbralesJson) => $"""
INSERT INTO form_definitions (id, tenant_id, codigo, nombre, version, tipo, schema_json, activo, created_at)
SELECT gen_random_uuid(), t.id, s.codigo, s.nombre, '1', 'TRIAJE', s.schema_json::jsonb, true, now()
{tenants}
CROSS JOIN (VALUES
    ('{FormAdulto}', 'Triaje adulto general', $schema${SchemaAdulto}$schema$),
    ('{FormPediatria}', 'Triaje pediatria', $schema${SchemaPediatria}$schema$)
) AS s(codigo, nombre, schema_json)
WHERE NOT EXISTS (SELECT 1 FROM form_definitions f WHERE f.tenant_id = t.id AND f.codigo = s.codigo);

INSERT INTO protocolos_triaje_version (id, tenant_id, sucursal_id, codigo, version, nombre, poblacion, form_definition_id,
    definicion_json, estado, es_seed, created_at)
SELECT gen_random_uuid(), t.id, NULL, s.codigo, 1, s.nombre, 0, f.id, $def${DefinicionEjemplo}$def$::jsonb, 0, true, now()
{tenants}
JOIN form_definitions f ON f.tenant_id = t.id AND f.codigo = '{FormAdulto}' AND f.tipo = 'TRIAJE'
CROSS JOIN (VALUES
    ('SET', 'SET v1 (ejemplo de fabrica, no aprobado)'),
    ('ESI', 'ESI v1 (ejemplo de fabrica, no aprobado)')
) AS s(codigo, nombre)
WHERE NOT EXISTS (SELECT 1 FROM protocolos_triaje_version p
    WHERE p.tenant_id = t.id AND p.sucursal_id IS NULL AND p.codigo = s.codigo AND p.poblacion = 0 AND p.version = 1);

INSERT INTO urgencias_policies (id, tenant_id, sucursal_id, estado, es_seed, habilitado_produccion, permitir_protocolo_no_aprobado,
    nivel_critico_max, critico_sin_ubicacion_min, orden_niveles_ascendente, kpi_umbrales_json, override_requiere_segundo_usuario,
    override_min_chars, escalar_alerta_sin_acuse_min, nn_prolongado_horas, prealerta_sin_llegada_min, seguir_reevaluando_en_atencion,
    saturacion_amarilla_pct, saturacion_roja_pct, saturacion_negra_pct, saturacion_automatica, worker_intervalo_seg,
    notificar_codigos_whats_app, tablero_refresco_seg, created_at)
SELECT gen_random_uuid(), t.id, NULL, 0, true, false, false,
    2, 5, true, '{kpiUmbralesJson}'::jsonb, false,
    10, 10, 24, 60, false,
    70, 85, 95, false, 60,
    false, 10, now()
{tenants}
WHERE NOT EXISTS (SELECT 1 FROM urgencias_policies u WHERE u.tenant_id = t.id AND u.sucursal_id IS NULL);
""";

    private static string Schema(bool pediatria)
    {
        var motivo = new List<string>
        {
            Campo("t8a00001", "motivo_consulta", "Motivo de consulta", "textarea", true, 12),
        };
        if (pediatria)
        {
            motivo.Add(Campo("t8a00002", "peso", "Peso (kg)", "number", false, 4));
            motivo.Add(Campo("t8a00003", "triangulo_evaluacion_pediatrica", "Triangulo de evaluacion pediatrica", "select", false, 8, Tep));
        }
        var signos = new[]
        {
            Campo("t8a00011", "fc", "Frecuencia cardiaca (lpm)", "number", true, 3),
            Campo("t8a00012", "fr", "Frecuencia respiratoria (rpm)", "number", true, 3),
            Campo("t8a00013", "pas", "Presion sistolica (mmHg)", "number", true, 3),
            Campo("t8a00014", "pad", "Presion diastolica (mmHg)", "number", true, 3),
            Campo("t8a00015", "spo2", "Saturacion de oxigeno (%)", "number", true, 3),
            Campo("t8a00016", "temp", "Temperatura (C)", "number", true, 3),
            Campo("t8a00017", "dolor_eva", "Dolor (EVA 0-10)", "number", true, 3),
            Campo("t8a00018", "glasgow", "Glasgow (3-15)", "number", true, 3),
        };
        var discriminadores = new[]
        {
            Campo("t8a00021", "paro_cardiorrespiratorio", "Paro cardiorrespiratorio", "select", false, 4, SiNo),
            Campo("t8a00022", "sospecha_infeccion", "Sospecha de infeccion", "select", false, 4, SiNo),
            Campo("t8a00023", "qsofa", "qSOFA (0-3)", "number", false, 4),
            Campo("t8a00024", "deficit_neurologico", "Deficit neurologico agudo", "select", false, 4, SiNo),
            Campo("t8a00025", "horas_inicio_sintomas", "Horas desde el inicio de los sintomas", "number", false, 4),
        };
        var sb = new StringBuilder("{\"children\":[");
        sb.Append(Seccion("t8a10001", "Motivo de consulta", motivo)).Append(',');
        sb.Append(Seccion("t8a10002", "Signos vitales", signos)).Append(',');
        sb.Append(Seccion("t8a10003", "Discriminadores", discriminadores));
        sb.Append("]}");
        return sb.ToString();
    }

    internal static string Seccion(string id, string label, IEnumerable<string> hijos) =>
        "{\"id\":\"" + id + "\",\"type\":\"section\",\"label\":\"" + label + "\",\"isText\":false,\"isTable\":false,\"isSection\":true,"
        + "\"required\":false,\"widthColumns\":12,\"children\":[" + string.Join(',', hijos) + "]}";

    internal static string Campo(string id, string name, string label, string fieldType, bool required, int ancho, string[]? opciones = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\"id\":\"").Append(id).Append("\",\"type\":\"field\",\"name\":\"").Append(name)
          .Append("\",\"label\":\"").Append(label).Append("\",\"fieldType\":\"").Append(fieldType)
          .Append("\",\"required\":").Append(required ? "true" : "false")
          .Append(",\"widthColumns\":").Append(ancho)
          .Append(",\"isText\":false,\"isTable\":false,\"isSection\":false,\"showCode\":true");
        if (opciones is not null)
        {
            sb.Append(",\"catalog\":\"estatico\",\"options\":[").Append(string.Join(',', opciones.Select(o => "\"" + o + "\""))).Append(']');
        }
        return sb.Append('}').ToString();
    }
}
