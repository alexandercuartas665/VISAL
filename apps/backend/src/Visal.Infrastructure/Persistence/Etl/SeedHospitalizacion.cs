using static Visal.Infrastructure.Persistence.Etl.SeedProtocolosTriaje;

namespace Visal.Infrastructure.Persistence.Etl;

/// <summary>
/// SQL idempotente de la Capa 9 Ola 2 (doc 3 secciones 10.2 y 13, migracion <c>SeedHospitalizacionFormulariosYPolicy</c>).
/// Por tenant: formatos PLAN_CUIDADO y EPICRISIS inactivos, politica en Borrador sin habilitar y lista de egreso v1 en
/// Borrador. Nada queda aprobado ni activo. Lo usan la migracion (todos los tenants) y el onboarding de un tenant nuevo.
/// </summary>
public static class SeedHospitalizacion
{
    public const string FormPlanCuidado = "SEED-PLAN-CUIDADO-V1";
    public const string FormEpicrisis = "SEED-EPICRISIS-V1";

    /// <summary>Valores propuestos en la maqueta aprobada; el cliente los calibra por sede.</summary>
    public const string KpiUmbrales = """{"ocupacionP75Pct":{"objetivoMin":75,"objetivoMax":90,"alertaMin":50,"alertaMax":95},"giroCamaMes":{"objetivoMin":3,"objetivoMax":5,"alerta":7},"estanciaSobreHistoricoPct":{"objetivo":0,"alerta":25},"limpiezaP75Min":{"objetivo":60,"alerta":120},"solicitudesSinCama":{"objetivo":0,"alerta":2},"reingreso30dPct":{"objetivo":5,"alerta":10},"solicitudCamaP75Min":{"objetivo":120,"alerta":240},"interconsultasATiempoPct":{"objetivo":90,"alerta":75},"altasAntes12Pct":{"objetivo":50,"alerta":30},"discrepanciasTurno":{"objetivo":0,"alerta":1}}""";

    /// <summary>Doc 3 seccion 10.2.</summary>
    public const string ChecklistEgreso = """
[{"clave":"epicrisis","etiqueta":"Epicrisis cerrada","obligatorio":true,"automatico":"EpicrisisDocumentoId"},
{"clave":"hc_cerrada","etiqueta":"HC de ingreso cerrada","obligatorio":false,"automatico":"HistoriaClinica.Estado"},
{"clave":"conciliacion","etiqueta":"Conciliacion de medicamentos realizada","obligatorio":false,"automatico":"ConciliacionMedicamentosConfirmada"},
{"clave":"formula","etiqueta":"Formula medica de egreso entregada","obligatorio":true},
{"clave":"citas_control","etiqueta":"Citas de control definidas","obligatorio":true,"automatico":"CitasControlJson"},
{"clave":"incapacidad","etiqueta":"Incapacidad emitida si aplica","obligatorio":false},
{"clave":"educacion","etiqueta":"Educacion al paciente y cuidador","obligatorio":true,"automatico":"EducacionPacienteRegistrada"},
{"clave":"dispositivos","etiqueta":"Dispositivos retirados","obligatorio":true,"automatico":"DispositivosRetirados"},
{"clave":"pertenencias","etiqueta":"Pertenencias devueltas","obligatorio":false},
{"clave":"brazalete","etiqueta":"Brazalete retirado","obligatorio":false},
{"clave":"documentos","etiqueta":"Documentos entregados y firmados","obligatorio":true,"automatico":"DocumentosEntregadosJson"}]
""";

    // Declarados ANTES de los esquemas: los inicializadores estaticos corren en orden textual.
    private static readonly string[] SiNo = ["Si", "No"];

    public static readonly string SchemaPlanCuidado = Schema(
        Seccion("h9a10001", "Diagnosticos de enfermeria",
        [
            Tabla("h9a00001", "diagnosticos_enfermeria", "Diagnosticos de enfermeria", true,
                Columna("h9a0c001", "diagnostico", "Diagnostico"), Columna("h9a0c002", "objetivo", "Objetivo"), Columna("h9a0c003", "intervencion", "Intervencion")),
        ]),
        Seccion("h9a10002", "Riesgos",
        [
            Campo("h9a00002", "riesgo_caidas", "Riesgo de caidas", "select", true, 6, SiNo),
            Campo("h9a00003", "riesgo_ulceras", "Riesgo de ulceras por presion", "select", true, 6, SiNo),
        ]),
        Seccion("h9a10003", "Cuidados",
        [
            Tabla("h9a00004", "dispositivos", "Dispositivos", false,
                Columna("h9a0c004", "dispositivo", "Dispositivo"), Columna("h9a0c005", "fecha", "Fecha de insercion", "date"), Columna("h9a0c006", "observacion", "Observacion")),
            Campo("h9a00005", "cuidados_especiales", "Cuidados especiales", "textarea", false, 12),
            Campo("h9a00006", "dieta", "Dieta", "text", false, 4),
            Campo("h9a00007", "movilidad", "Movilidad", "select", false, 4, ["Independiente", "Con ayuda", "Reposo en cama"]),
            Campo("h9a00008", "aislamiento", "Aislamiento", "select", false, 4, ["Ninguno", "Contacto", "Gotas", "Aerosoles", "Protector"]),
            Campo("h9a00009", "educacion", "Educacion al paciente y cuidador", "textarea", false, 12),
        ]));

    /// <summary>Contenido minimo de la Resolucion 1995 de 1999.</summary>
    public static readonly string SchemaEpicrisis = Schema(
        Seccion("h9b10001", "Estancia",
        [
            Campo("h9b00001", "motivo_ingreso", "Motivo de ingreso", "textarea", true, 12),
            Campo("h9b00002", "resumen_evolucion", "Resumen de la evolucion", "textarea", true, 12),
            Tabla("h9b00003", "procedimientos", "Procedimientos realizados", false,
                Columna("h9b0c001", "procedimiento", "Procedimiento"), Columna("h9b0c002", "fecha", "Fecha", "date")),
        ]),
        Seccion("h9b10002", "Egreso",
        [
            Tabla("h9b00004", "diagnosticos_egreso", "Diagnosticos de egreso", true,
                Columna("h9b0c003", "diagnostico", "Diagnostico", "autocomplete", "cie11"),
                Columna("h9b0c004", "tipo", "Tipo", "select", "estatico", ["Principal", "Relacionado"])),
            Campo("h9b00005", "condicion_egreso", "Condicion de egreso", "select", true, 6, ["Mejorado", "Igual", "Empeorado", "Fallecido"]),
            Campo("h9b00006", "plan_manejo", "Plan de manejo", "textarea", true, 12),
            Tabla("h9b00007", "medicamentos_egreso", "Medicamentos de egreso", false,
                Columna("h9b0c005", "medicamento", "Medicamento"), Columna("h9b0c006", "dosis", "Dosis"), Columna("h9b0c007", "frecuencia", "Frecuencia"),
                Columna("h9b0c008", "duracion", "Duracion")),
            Campo("h9b00008", "recomendaciones", "Recomendaciones y signos de alarma", "textarea", true, 12),
            Tabla("h9b00009", "citas_control", "Citas de control", false,
                Columna("h9b0c009", "servicio", "Servicio"), Columna("h9b0c010", "fecha", "Fecha", "date"), Columna("h9b0c011", "observacion", "Observacion")),
            Campo("h9b00010", "pendientes", "Pendientes al egreso", "textarea", false, 12),
        ]));

    /// <summary>Todos los tenants (migracion).</summary>
    public static string Script => Construir("FROM tenants t");

    /// <summary>Un solo tenant (onboarding). El Guid se formatea, no se concatena texto libre.</summary>
    public static string ScriptPara(Guid tenantId) => Construir($"FROM (SELECT id FROM tenants WHERE id = '{tenantId:D}') t");

    /// <summary>Down: borra solo lo sembrado que nadie edito, aprobo ni uso.</summary>
    public const string ScriptDown = """
DELETE FROM egreso_checklist_versiones v
WHERE v.es_seed AND v.aprobado_por_usuario_id IS NULL AND v.updated_at IS NULL AND v.sucursal_id IS NULL AND v.version = 1
  AND NOT EXISTS (SELECT 1 FROM egresos_hospitalarios e WHERE e.checklist_version_id = v.id);
DELETE FROM hospitalizacion_policies p
WHERE p.es_seed AND p.aprobado_por_usuario_id IS NULL AND p.updated_at IS NULL AND p.sucursal_id IS NULL;
DELETE FROM form_definitions f
WHERE f.codigo IN ('SEED-PLAN-CUIDADO-V1', 'SEED-EPICRISIS-V1') AND NOT f.activo AND f.updated_at IS NULL
  AND NOT EXISTS (SELECT 1 FROM planes_cuidado_enfermeria x WHERE x.form_definition_id = f.id)
  AND NOT EXISTS (SELECT 1 FROM historia_clinica_documentos x WHERE x.form_definition_id = f.id);
""";

    private static string Construir(string tenants) => $"""
INSERT INTO form_definitions (id, tenant_id, codigo, nombre, version, tipo, schema_json, activo, created_at)
SELECT gen_random_uuid(), t.id, s.codigo, s.nombre, '1', s.tipo, s.schema_json::jsonb, false, now()
{tenants}
CROSS JOIN (VALUES
    ('{FormPlanCuidado}', 'Plan de cuidados de enfermeria v1 (precargado, sin aprobar)', 'PLAN_CUIDADO', $schema${SchemaPlanCuidado}$schema$),
    ('{FormEpicrisis}', 'Epicrisis v1 (precargada, sin aprobar)', 'EPICRISIS', $schema${SchemaEpicrisis}$schema$)
) AS s(codigo, nombre, tipo, schema_json)
WHERE NOT EXISTS (SELECT 1 FROM form_definitions f WHERE f.tenant_id = t.id AND f.codigo = s.codigo);

INSERT INTO hospitalizacion_policies (id, tenant_id, sucursal_id, estado, es_seed, habilitado_produccion, kpi_umbrales_json,
    horas_plan_cuidado_vencido, horas_epicrisis_vencida, minutos_limpieza_vencida, horas_cierre_administrativo_vencido,
    horas_aviso_autorizacion_vence, minutos_conteo_fisico_tras_turno, hora_reporte_diario,
    caida_reciente_horas, reserva_cohorte_horas, fallecimiento_tardio_horas, traslado_sin_recibir_min,
    solicitud_sin_cama_alerta_min, permitir_ingreso_directo_sin_solicitud, permitir_contingencia, max_contingencia_por_unidad,
    aislamiento_bloquea_hermanas, exigir_plan_cuidado_para_recibir, exigir_brazalete_para_recibir,
    estancia_prolongada_dias, estancia_critica_dias, evolucion_sin_registro_horas, interconsulta_objetivo_horas_json,
    interconsulta_permite_respuesta_texto, permiso_salida_max_horas, permiso_salida_libera_cama, permiso_salida_exige_consentimiento,
    limpieza_alerta_min, limpieza_requiere_verificacion_enfermeria,
    exigir_epicrisis_para_salida, exigir_cierre_hc_para_salida, exigir_conciliacion_para_salida, salida_tras_alta_horas,
    condiciones_egreso_json, notificar_alta_whats_app, conteo_fisico_por_turno, turnos_json,
    escalar_alerta_sin_acuse_min, worker_intervalo_seg, tablero_refresco_seg, created_at)
SELECT gen_random_uuid(), t.id, NULL, 0, true, false, '{KpiUmbrales}'::jsonb,
    48, 24, 60, 48,
    24, 60, '07:00',
    24, 4, 6, 60,
    120, false, true, 2,
    true, true, true,
    10, 20, 24, '{Interconsultas}'::jsonb,
    false, 12, false, true,
    120, false,
    true, false, false, 6,
    '["Mejorado","Igual","Empeorado","Fallecido"]'::jsonb, false, true, '{Turnos}'::jsonb,
    15, 60, 15, now()
{tenants}
WHERE NOT EXISTS (SELECT 1 FROM hospitalizacion_policies p WHERE p.tenant_id = t.id AND p.sucursal_id IS NULL);

INSERT INTO egreso_checklist_versiones (id, tenant_id, sucursal_id, servicio_tratante, version, nombre, items_json, estado, es_seed, created_at)
SELECT gen_random_uuid(), t.id, NULL, NULL, 1, 'Lista de egreso general v1 (precargada, sin aprobar)', '{ChecklistEgreso}'::jsonb, 0, true, now()
{tenants}
WHERE NOT EXISTS (SELECT 1 FROM egreso_checklist_versiones v WHERE v.tenant_id = t.id AND v.sucursal_id IS NULL AND v.servicio_tratante IS NULL);
""";

    private const string Interconsultas = """{"Normal":24,"Prioritaria":6,"Urgente":1}""";
    private const string Turnos = """[{"nombre":"Manana","inicio":"07:00"},{"nombre":"Tarde","inicio":"13:00"},{"nombre":"Noche","inicio":"19:00"}]""";

    private static string Schema(params string[] secciones) => "{\"children\":[" + string.Join(',', secciones) + "]}";

    private static string Tabla(string id, string name, string label, bool required, params string[] columnas) =>
        $$"""{"id":"{{id}}","type":"field","name":"{{name}}","label":"{{label}}","fieldType":"table","required":{{(required ? "true" : "false")}},"widthColumns":12,"isText":false,"isTable":true,"isSection":false,"columns":[{{string.Join(',', columnas)}}]}""";

    private static string Columna(string id, string name, string label, string fieldType = "text", string? catalog = null, string[]? opciones = null) =>
        $$"""{"id":"{{id}}","name":"{{name}}","label":"{{label}}","fieldType":"{{fieldType}}"{{(catalog is null ? "" : $",\"catalog\":\"{catalog}\"")}}{{(opciones is null ? "" : $",\"options\":[{string.Join(',', opciones.Select(o => "\"" + o + "\""))}]")}}}""";
}
