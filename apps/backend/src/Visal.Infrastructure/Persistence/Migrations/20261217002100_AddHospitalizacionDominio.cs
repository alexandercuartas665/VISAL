using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHospitalizacionDominio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "conteos_fisicos_camas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    unidad_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    turno = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    fecha = table.Column<DateOnly>(type: "date", nullable: false),
                    iniciado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cerrado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    realizado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    items_json = table.Column<string>(type: "jsonb", nullable: false),
                    total_camas = table.Column<int>(type: "integer", nullable: false),
                    discrepancias = table.Column<int>(type: "integer", nullable: false),
                    resolucion_json = table.Column<string>(type: "jsonb", nullable: true),
                    resuelto = table.Column<bool>(type: "boolean", nullable: false),
                    alerta_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_conteos_fisicos_camas", x => x.id);
                    table.ForeignKey(
                        name: "fk_conteos_fisicos_camas_locations_unidad_location_id",
                        column: x => x.unidad_location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "egreso_checklist_versiones",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false),
                    nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    servicio_tratante = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    items_json = table.Column<string>(type: "jsonb", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    vigente_desde = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    vigente_hasta = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    aprobado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    aprobado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    evidencia_aprobacion_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    notas = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    es_seed = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_egreso_checklist_versiones", x => x.id);
                    table.ForeignKey(
                        name: "fk_egreso_checklist_versiones_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_egreso_checklist_versiones_tenant_users_aprobado_por_usuari",
                        column: x => x.aprobado_por_usuario_id,
                        principalTable: "tenant_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "hospitalizacion_policies",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    aprobado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    aprobado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    evidencia_aprobacion_url = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    es_seed = table.Column<bool>(type: "boolean", nullable: false),
                    habilitado_produccion = table.Column<bool>(type: "boolean", nullable: false),
                    kpi_umbrales_json = table.Column<string>(type: "jsonb", nullable: false),
                    horas_plan_cuidado_vencido = table.Column<int>(type: "integer", nullable: false),
                    horas_epicrisis_vencida = table.Column<int>(type: "integer", nullable: false),
                    minutos_limpieza_vencida = table.Column<int>(type: "integer", nullable: false),
                    horas_cierre_administrativo_vencido = table.Column<int>(type: "integer", nullable: false),
                    horas_aviso_autorizacion_vence = table.Column<int>(type: "integer", nullable: false),
                    minutos_conteo_fisico_tras_turno = table.Column<int>(type: "integer", nullable: false),
                    hora_reporte_diario = table.Column<TimeOnly>(type: "time without time zone", nullable: true),
                    solicitud_sin_cama_alerta_min = table.Column<int>(type: "integer", nullable: false),
                    permitir_ingreso_directo_sin_solicitud = table.Column<bool>(type: "boolean", nullable: false),
                    permitir_contingencia = table.Column<bool>(type: "boolean", nullable: false),
                    max_contingencia_por_unidad = table.Column<int>(type: "integer", nullable: false),
                    aislamiento_bloquea_hermanas = table.Column<bool>(type: "boolean", nullable: false),
                    exigir_plan_cuidado_para_recibir = table.Column<bool>(type: "boolean", nullable: false),
                    exigir_brazalete_para_recibir = table.Column<bool>(type: "boolean", nullable: false),
                    estancia_prolongada_dias = table.Column<int>(type: "integer", nullable: false),
                    estancia_critica_dias = table.Column<int>(type: "integer", nullable: false),
                    evolucion_sin_registro_horas = table.Column<int>(type: "integer", nullable: false),
                    interconsulta_objetivo_horas_json = table.Column<string>(type: "jsonb", nullable: false),
                    interconsulta_permite_respuesta_texto = table.Column<bool>(type: "boolean", nullable: false),
                    permiso_salida_max_horas = table.Column<int>(type: "integer", nullable: false),
                    permiso_salida_libera_cama = table.Column<bool>(type: "boolean", nullable: false),
                    permiso_salida_exige_consentimiento = table.Column<bool>(type: "boolean", nullable: false),
                    limpieza_alerta_min = table.Column<int>(type: "integer", nullable: false),
                    limpieza_requiere_verificacion_enfermeria = table.Column<bool>(type: "boolean", nullable: false),
                    limpieza_checklist_json = table.Column<string>(type: "jsonb", nullable: true),
                    exigir_epicrisis_para_salida = table.Column<bool>(type: "boolean", nullable: false),
                    exigir_cierre_hc_para_salida = table.Column<bool>(type: "boolean", nullable: false),
                    exigir_conciliacion_para_salida = table.Column<bool>(type: "boolean", nullable: false),
                    salida_tras_alta_horas = table.Column<int>(type: "integer", nullable: false),
                    condiciones_egreso_json = table.Column<string>(type: "jsonb", nullable: false),
                    notificar_alta_whats_app = table.Column<bool>(type: "boolean", nullable: false),
                    conteo_fisico_por_turno = table.Column<bool>(type: "boolean", nullable: false),
                    turnos_json = table.Column<string>(type: "jsonb", nullable: false),
                    escalar_alerta_sin_acuse_min = table.Column<int>(type: "integer", nullable: false),
                    escalar_alerta_a_rol_id = table.Column<Guid>(type: "uuid", nullable: true),
                    worker_intervalo_seg = table.Column<int>(type: "integer", nullable: false),
                    tablero_refresco_seg = table.Column<int>(type: "integer", nullable: false),
                    mapa_signos_riesgo_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hospitalizacion_policies", x => x.id);
                    table.ForeignKey(
                        name: "fk_hospitalizacion_policies_roles_escalar_alerta_a_rol_id",
                        column: x => x.escalar_alerta_a_rol_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hospitalizacion_policies_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hospitalizacion_policies_tenant_users_aprobado_por_usuario_",
                        column: x => x.aprobado_por_usuario_id,
                        principalTable: "tenant_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "interconsultas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    especialidad_codigo = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    especialidad_nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    prioridad = table.Column<int>(type: "integer", nullable: false),
                    motivo = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    resumen_clinico = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    solicitada_por_profesional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    solicitada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    vence_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    interconsultor_profesional_id = table.Column<Guid>(type: "uuid", nullable: true),
                    aceptada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    respondida_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    respuesta_historia_clinica_id = table.Column<Guid>(type: "uuid", nullable: true),
                    respuesta_documento_id = table.Column<Guid>(type: "uuid", nullable: true),
                    respuesta_resumen = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    cerrada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cierre_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    alerta_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_interconsultas", x => x.id);
                    table.ForeignKey(
                        name: "fk_interconsultas_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_interconsultas_profesionales_interconsultor_profesional_id",
                        column: x => x.interconsultor_profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_interconsultas_profesionales_solicitada_por_profesional_id",
                        column: x => x.solicitada_por_profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "permisos_salida",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    salida_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    retorno_esperado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    retorno_real_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    motivo = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    autorizado_por_profesional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    registrado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    acompanante_nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    acompanante_documento = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    consentimiento_documento_id = table.Column<Guid>(type: "uuid", nullable: true),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    cama_liberada = table.Column<bool>(type: "boolean", nullable: false),
                    alerta_vencido_id = table.Column<Guid>(type: "uuid", nullable: true),
                    nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_permisos_salida", x => x.id);
                    table.ForeignKey(
                        name: "fk_permisos_salida_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_permisos_salida_profesionales_autorizado_por_profesional_id",
                        column: x => x.autorizado_por_profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "planes_cuidado_enfermeria",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    secuencia = table.Column<int>(type: "integer", nullable: false),
                    plan_previo_id = table.Column<Guid>(type: "uuid", nullable: true),
                    valores_json = table.Column<string>(type: "jsonb", nullable: false),
                    turno = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    resumen_cuidados = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    riesgo_caidas = table.Column<bool>(type: "boolean", nullable: false),
                    riesgo_ulceras = table.Column<bool>(type: "boolean", nullable: false),
                    vigente = table.Column<bool>(type: "boolean", nullable: false),
                    profesional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ocurrido_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    anulado = table.Column<bool>(type: "boolean", nullable: false),
                    anulado_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_planes_cuidado_enfermeria", x => x.id);
                    table.ForeignKey(
                        name: "fk_planes_cuidado_enfermeria_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_planes_cuidado_enfermeria_form_definitions_form_definition_",
                        column: x => x.form_definition_id,
                        principalTable: "form_definitions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_planes_cuidado_enfermeria_planes_cuidado_enfermeria_plan_pr",
                        column: x => x.plan_previo_id,
                        principalTable: "planes_cuidado_enfermeria",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_planes_cuidado_enfermeria_profesionales_profesional_id",
                        column: x => x.profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "solicitudes_ingreso",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    paciente_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    origen = table.Column<int>(type: "integer", nullable: false),
                    episodio_origen_id = table.Column<Guid>(type: "uuid", nullable: true),
                    referencia_externa = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    prioridad = table.Column<int>(type: "integer", nullable: false),
                    servicio_solicitado = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    unidad_solicitada_id = table.Column<Guid>(type: "uuid", nullable: true),
                    aislamiento_requerido = table.Column<int>(type: "integer", nullable: true),
                    sexo_paciente = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    requiere_monitoreo = table.Column<bool>(type: "boolean", nullable: false),
                    motivo_ingreso = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    diagnostico_codigo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    diagnostico_nombre = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    solicitada_por_profesional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    solicitada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    programada_para = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    cama_asignada_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cama_asignada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cama_asignada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ingresada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cerrada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cierre_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    alerta_sin_cama_id = table.Column<Guid>(type: "uuid", nullable: true),
                    nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_solicitudes_ingreso", x => x.id);
                    table.ForeignKey(
                        name: "fk_solicitudes_ingreso_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_solicitudes_ingreso_episodios_episodio_origen_id",
                        column: x => x.episodio_origen_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_solicitudes_ingreso_locations_cama_asignada_id",
                        column: x => x.cama_asignada_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_solicitudes_ingreso_locations_unidad_solicitada_id",
                        column: x => x.unidad_solicitada_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_solicitudes_ingreso_profesionales_solicitada_por_profesiona",
                        column: x => x.solicitada_por_profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_solicitudes_ingreso_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "tareas_limpieza",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unidad_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_origen_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tipo = table.Column<int>(type: "integer", nullable: false),
                    aislamiento_previo = table.Column<int>(type: "integer", nullable: true),
                    solicitada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    asignada_a_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    asignada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    iniciada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    terminada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    terminada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    verificada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    verificada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    checklist_json = table.Column<string>(type: "jsonb", nullable: true),
                    observacion = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    cancelada_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    alerta_demora_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_tareas_limpieza", x => x.id);
                    table.ForeignKey(
                        name: "fk_tareas_limpieza_episodios_episodio_origen_id",
                        column: x => x.episodio_origen_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tareas_limpieza_locations_location_id",
                        column: x => x.location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_tareas_limpieza_locations_unidad_location_id",
                        column: x => x.unidad_location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "egresos_hospitalarios",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    alta_medica_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    medico_alta_profesional_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tipo_egreso = table.Column<int>(type: "integer", nullable: false),
                    destino_egreso = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    diagnostico_egreso_codigo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    diagnostico_egreso_nombre = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    diagnosticos_relacionados_json = table.Column<string>(type: "jsonb", nullable: true),
                    condicion_egreso = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    causa_muerte_codigo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    causa_muerte_nombre = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    medico_certificante_profesional_id = table.Column<Guid>(type: "uuid", nullable: true),
                    certificado_defuncion_numero = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    requiere_medicina_legal = table.Column<bool>(type: "boolean", nullable: false),
                    alta_voluntaria_documento_id = table.Column<Guid>(type: "uuid", nullable: true),
                    epicrisis_documento_id = table.Column<Guid>(type: "uuid", nullable: true),
                    conciliacion_medicamentos_confirmada = table.Column<bool>(type: "boolean", nullable: false),
                    conciliacion_medicamentos_nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    conciliacion_referencia_id = table.Column<Guid>(type: "uuid", nullable: true),
                    citas_control_json = table.Column<string>(type: "jsonb", nullable: true),
                    documentos_entregados_json = table.Column<string>(type: "jsonb", nullable: true),
                    checklist_version_id = table.Column<Guid>(type: "uuid", nullable: true),
                    checklist_json = table.Column<string>(type: "jsonb", nullable: true),
                    checklist_completo = table.Column<bool>(type: "boolean", nullable: false),
                    educacion_paciente_registrada = table.Column<bool>(type: "boolean", nullable: false),
                    dispositivos_retirados = table.Column<bool>(type: "boolean", nullable: false),
                    pendientes_json = table.Column<string>(type: "jsonb", nullable: true),
                    salida_fisica_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    salida_registrada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    medio_salida = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    salida_nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    salto_limpieza = table.Column<bool>(type: "boolean", nullable: false),
                    salto_limpieza_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    cierre_administrativo_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cierre_administrativo_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cierre_administrativo_nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    anulado = table.Column<bool>(type: "boolean", nullable: false),
                    anulado_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_egresos_hospitalarios", x => x.id);
                    table.ForeignKey(
                        name: "fk_egresos_hospitalarios_egreso_checklist_versiones_checklist_",
                        column: x => x.checklist_version_id,
                        principalTable: "egreso_checklist_versiones",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_egresos_hospitalarios_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_egresos_hospitalarios_profesionales_medico_alta_profesional",
                        column: x => x.medico_alta_profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_egresos_hospitalarios_profesionales_medico_certificante_pro",
                        column: x => x.medico_certificante_profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "hospitalizacion_ingresos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    solicitud_ingreso_id = table.Column<Guid>(type: "uuid", nullable: true),
                    servicio_tratante = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    unidad_destino_id = table.Column<Guid>(type: "uuid", nullable: true),
                    diagnostico_ingreso_codigo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    diagnostico_ingreso_nombre = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    aislamiento_requerido = table.Column<int>(type: "integer", nullable: true),
                    aislamiento_motivo = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    requiere_monitoreo = table.Column<bool>(type: "boolean", nullable: false),
                    requiere_acompanante_permanente = table.Column<bool>(type: "boolean", nullable: false),
                    brazalete_verificado = table.Column<bool>(type: "boolean", nullable: false),
                    brazalete_verificado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    brazalete_verificado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    riesgo_caidas = table.Column<bool>(type: "boolean", nullable: false),
                    riesgo_ulceras = table.Column<bool>(type: "boolean", nullable: false),
                    riesgo_fuga = table.Column<bool>(type: "boolean", nullable: false),
                    monitoreo_intensivo_en_piso = table.Column<bool>(type: "boolean", nullable: false),
                    acompanante_nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    acompanante_parentesco = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    acompanante_telefono = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    autorizacion_numero = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    dias_autorizados = table.Column<int>(type: "integer", nullable: true),
                    autorizacion_vence_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    alta_prevista_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    alta_prevista_nota = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    pertenencias_json = table.Column<string>(type: "jsonb", nullable: true),
                    observaciones = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_hospitalizacion_ingresos", x => x.id);
                    table.ForeignKey(
                        name: "fk_hospitalizacion_ingresos_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hospitalizacion_ingresos_locations_unidad_destino_id",
                        column: x => x.unidad_destino_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_hospitalizacion_ingresos_solicitudes_ingreso_solicitud_ingr",
                        column: x => x.solicitud_ingreso_id,
                        principalTable: "solicitudes_ingreso",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_conteos_fisicos_camas_sin_resolver",
                table: "conteos_fisicos_camas",
                columns: new[] { "tenant_id", "resuelto" },
                filter: "NOT resuelto");

            migrationBuilder.CreateIndex(
                name: "ix_conteos_fisicos_camas_unidad_location_id",
                table: "conteos_fisicos_camas",
                column: "unidad_location_id");

            migrationBuilder.CreateIndex(
                name: "ux_conteos_fisicos_camas_turno",
                table: "conteos_fisicos_camas",
                columns: new[] { "tenant_id", "unidad_location_id", "fecha", "turno" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_egreso_checklist_versiones_aprobado_por_usuario_id",
                table: "egreso_checklist_versiones",
                column: "aprobado_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "ix_egreso_checklist_versiones_sucursal_id",
                table: "egreso_checklist_versiones",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ux_egreso_checklist_versiones_activo",
                table: "egreso_checklist_versiones",
                columns: new[] { "tenant_id", "sucursal_id", "servicio_tratante" },
                unique: true,
                filter: "estado = 2")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ux_egreso_checklist_versiones_version",
                table: "egreso_checklist_versiones",
                columns: new[] { "tenant_id", "sucursal_id", "servicio_tratante", "version" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_checklist_version_id",
                table: "egresos_hospitalarios",
                column: "checklist_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_episodio_id",
                table: "egresos_hospitalarios",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_medico_alta_profesional_id",
                table: "egresos_hospitalarios",
                column: "medico_alta_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_medico_certificante_profesional_id",
                table: "egresos_hospitalarios",
                column: "medico_certificante_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_sin_cierre",
                table: "egresos_hospitalarios",
                columns: new[] { "tenant_id", "salida_fisica_en" },
                filter: "cierre_administrativo_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_sin_salida",
                table: "egresos_hospitalarios",
                columns: new[] { "tenant_id", "alta_medica_en" },
                filter: "salida_fisica_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_egresos_hospitalarios_vigente",
                table: "egresos_hospitalarios",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true,
                filter: "NOT anulado");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_ingresos_alta_prevista",
                table: "hospitalizacion_ingresos",
                columns: new[] { "tenant_id", "alta_prevista_en" },
                filter: "alta_prevista_en IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_ingresos_episodio_id",
                table: "hospitalizacion_ingresos",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_ingresos_solicitud_ingreso_id",
                table: "hospitalizacion_ingresos",
                column: "solicitud_ingreso_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_ingresos_unidad_destino_id",
                table: "hospitalizacion_ingresos",
                column: "unidad_destino_id");

            migrationBuilder.CreateIndex(
                name: "ux_hospitalizacion_ingresos_episodio",
                table: "hospitalizacion_ingresos",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_aprobado_por_usuario_id",
                table: "hospitalizacion_policies",
                column: "aprobado_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_escalar_alerta_a_rol_id",
                table: "hospitalizacion_policies",
                column: "escalar_alerta_a_rol_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_sucursal_id",
                table: "hospitalizacion_policies",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ux_hospitalizacion_policies_sede",
                table: "hospitalizacion_policies",
                columns: new[] { "tenant_id", "sucursal_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_interconsultas_episodio_id",
                table: "interconsultas",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_interconsultas_interconsultor",
                table: "interconsultas",
                columns: new[] { "tenant_id", "interconsultor_profesional_id" },
                filter: "estado IN (1)");

            migrationBuilder.CreateIndex(
                name: "ix_interconsultas_interconsultor_profesional_id",
                table: "interconsultas",
                column: "interconsultor_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_interconsultas_por_vencer",
                table: "interconsultas",
                columns: new[] { "tenant_id", "estado", "vence_en" },
                filter: "estado IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "ix_interconsultas_solicitada_por_profesional_id",
                table: "interconsultas",
                column: "solicitada_por_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_interconsultas_tenant_id_episodio_id_solicitada_en",
                table: "interconsultas",
                columns: new[] { "tenant_id", "episodio_id", "solicitada_en" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_permisos_salida_autorizado_por_profesional_id",
                table: "permisos_salida",
                column: "autorizado_por_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_permisos_salida_episodio_id",
                table: "permisos_salida",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_permisos_salida_por_vencer",
                table: "permisos_salida",
                columns: new[] { "tenant_id", "estado", "retorno_esperado_en" },
                filter: "estado = 0");

            migrationBuilder.CreateIndex(
                name: "ux_permisos_salida_abierto",
                table: "permisos_salida",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true,
                filter: "estado IN (0, 2)");

            migrationBuilder.CreateIndex(
                name: "ix_planes_cuidado_enfermeria_episodio_id",
                table: "planes_cuidado_enfermeria",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_planes_cuidado_enfermeria_form_definition_id",
                table: "planes_cuidado_enfermeria",
                column: "form_definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_planes_cuidado_enfermeria_plan_previo_id",
                table: "planes_cuidado_enfermeria",
                column: "plan_previo_id");

            migrationBuilder.CreateIndex(
                name: "ix_planes_cuidado_enfermeria_profesional_id",
                table: "planes_cuidado_enfermeria",
                column: "profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_planes_cuidado_enfermeria_tenant_id_profesional_id_ocurrido",
                table: "planes_cuidado_enfermeria",
                columns: new[] { "tenant_id", "profesional_id", "ocurrido_en" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ux_planes_cuidado_enfermeria_secuencia",
                table: "planes_cuidado_enfermeria",
                columns: new[] { "tenant_id", "episodio_id", "secuencia" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_planes_cuidado_enfermeria_vigente",
                table: "planes_cuidado_enfermeria",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true,
                filter: "vigente");

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_cama_asignada_id",
                table: "solicitudes_ingreso",
                column: "cama_asignada_id");

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_cola",
                table: "solicitudes_ingreso",
                columns: new[] { "tenant_id", "sucursal_id", "estado", "prioridad", "solicitada_en" },
                descending: new[] { false, false, false, true, false },
                filter: "estado IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_episodio_id",
                table: "solicitudes_ingreso",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_episodio_origen_id",
                table: "solicitudes_ingreso",
                column: "episodio_origen_id");

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_solicitada_por_profesional_id",
                table: "solicitudes_ingreso",
                column: "solicitada_por_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_sucursal_id",
                table: "solicitudes_ingreso",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_tenant_id_paciente_id",
                table: "solicitudes_ingreso",
                columns: new[] { "tenant_id", "paciente_id" });

            migrationBuilder.CreateIndex(
                name: "ix_solicitudes_ingreso_unidad_solicitada_id",
                table: "solicitudes_ingreso",
                column: "unidad_solicitada_id");

            migrationBuilder.CreateIndex(
                name: "ux_solicitudes_ingreso_episodio",
                table: "solicitudes_ingreso",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_tareas_limpieza_episodio_origen_id",
                table: "tareas_limpieza",
                column: "episodio_origen_id");

            migrationBuilder.CreateIndex(
                name: "ix_tareas_limpieza_location_id",
                table: "tareas_limpieza",
                column: "location_id");

            migrationBuilder.CreateIndex(
                name: "ix_tareas_limpieza_tenant_id_unidad_location_id_estado_solicit",
                table: "tareas_limpieza",
                columns: new[] { "tenant_id", "unidad_location_id", "estado", "solicitada_en" });

            migrationBuilder.CreateIndex(
                name: "ix_tareas_limpieza_unidad_location_id",
                table: "tareas_limpieza",
                column: "unidad_location_id");

            migrationBuilder.CreateIndex(
                name: "ux_tareas_limpieza_abierta",
                table: "tareas_limpieza",
                columns: new[] { "tenant_id", "location_id" },
                unique: true,
                filter: "estado IN (0, 1)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "conteos_fisicos_camas");

            migrationBuilder.DropTable(
                name: "egresos_hospitalarios");

            migrationBuilder.DropTable(
                name: "hospitalizacion_ingresos");

            migrationBuilder.DropTable(
                name: "hospitalizacion_policies");

            migrationBuilder.DropTable(
                name: "interconsultas");

            migrationBuilder.DropTable(
                name: "permisos_salida");

            migrationBuilder.DropTable(
                name: "planes_cuidado_enfermeria");

            migrationBuilder.DropTable(
                name: "tareas_limpieza");

            migrationBuilder.DropTable(
                name: "egreso_checklist_versiones");

            migrationBuilder.DropTable(
                name: "solicitudes_ingreso");
        }
    }
}
