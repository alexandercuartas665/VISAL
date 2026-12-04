using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Visal.Infrastructure.Persistence.Etl;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUrgenciasDominio : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "alertas_clinicas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    modulo = table.Column<int>(type: "integer", nullable: false),
                    tipo = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: true),
                    paciente_id = table.Column<Guid>(type: "uuid", nullable: true),
                    unidad_location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    referencia_id = table.Column<Guid>(type: "uuid", nullable: true),
                    referencia_tipo = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    severidad = table.Column<int>(type: "integer", nullable: false),
                    titulo = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    detalle = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: true),
                    payload_json = table.Column<string>(type: "jsonb", nullable: true),
                    creada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    destinatario_rol = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    destinatario_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    acusada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    acusada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    acuse_nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    escalada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    escalada_a = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    cerrada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cerrada_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_alertas_clinicas", x => x.id);
                    table.ForeignKey(
                        name: "fk_alertas_clinicas_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "aprobadores_clinicos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ambito = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    cargo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    activo = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_aprobadores_clinicos", x => x.id);
                    table.ForeignKey(
                        name: "fk_aprobadores_clinicos_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_aprobadores_clinicos_tenant_users_usuario_id",
                        column: x => x.usuario_id,
                        principalTable: "tenant_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "codigo_activacion_tipos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    codigo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    color = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    activo = table.Column<bool>(type: "boolean", nullable: false),
                    es_seed = table.Column<bool>(type: "boolean", nullable: false),
                    requiere_episodio = table.Column<bool>(type: "boolean", nullable: false),
                    orden = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_codigo_activacion_tipos", x => x.id);
                    table.UniqueConstraint("ux_codigo_activacion_tipos_codigo", x => new { x.tenant_id, x.codigo });
                });

            migrationBuilder.CreateTable(
                name: "eventos_saturacion",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    unidad_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nivel = table.Column<int>(type: "integer", nullable: false),
                    inicio = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fin = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ocupacion_pct_inicio = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    pacientes_en_espera_inicio = table.Column<int>(type: "integer", nullable: false),
                    automatico = table.Column<bool>(type: "boolean", nullable: false),
                    declarado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    motivo = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    acciones_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_eventos_saturacion", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "protocolos_triaje_version",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    codigo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false),
                    nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    poblacion = table.Column<int>(type: "integer", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    definicion_json = table.Column<string>(type: "jsonb", nullable: false),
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
                    table.PrimaryKey("pk_protocolos_triaje_version", x => x.id);
                    table.ForeignKey(
                        name: "fk_protocolos_triaje_version_form_definitions_form_definition_",
                        column: x => x.form_definition_id,
                        principalTable: "form_definitions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_protocolos_triaje_version_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_protocolos_triaje_version_tenant_users_aprobado_por_usuario",
                        column: x => x.aprobado_por_usuario_id,
                        principalTable: "tenant_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reevaluaciones_programadas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    triaje_origen_id = table.Column<Guid>(type: "uuid", nullable: false),
                    vence_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    cumplida_con_triaje_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cumplida_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    vencida_detectada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    alerta_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancelada_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_reevaluaciones_programadas", x => x.id);
                    table.ForeignKey(
                        name: "fk_reevaluaciones_programadas_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "signos_vitales",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    triaje_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tipo = table.Column<int>(type: "integer", nullable: false),
                    valor = table.Column<decimal>(type: "numeric(10,2)", precision: 10, scale: 2, nullable: false),
                    unidad = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    tomado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fuente = table.Column<int>(type: "integer", nullable: false),
                    dispositivo_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    profesional_id = table.Column<Guid>(type: "uuid", nullable: true),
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
                    table.PrimaryKey("pk_signos_vitales", x => x.id);
                    table.ForeignKey(
                        name: "fk_signos_vitales_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "urgencias_ingresos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mecanismo_llegada = table.Column<int>(type: "integer", nullable: false),
                    ambulancia_empresa = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ambulancia_placa = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    institucion_remitente = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    numero_remision = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    prealerta_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    eta_minutos = table.Column<int>(type: "integer", nullable: true),
                    prealerta_resumen = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    llegada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    acompanante_nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    acompanante_parentesco = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    acompanante_telefono = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    menor_sin_acompanante = table.Column<bool>(type: "boolean", nullable: false),
                    paciente_privado_libertad = table.Column<bool>(type: "boolean", nullable: false),
                    custodia_entidad = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    sospecha_violencia = table.Column<bool>(type: "boolean", nullable: false),
                    violencia_tipo = table.Column<int>(type: "integer", nullable: true),
                    conducta_suicida = table.Column<bool>(type: "boolean", nullable: false),
                    circuito = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    observaciones = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_urgencias_ingresos", x => x.id);
                    table.ForeignKey(
                        name: "fk_urgencias_ingresos_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "urgencias_policies",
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
                    permitir_protocolo_no_aprobado = table.Column<bool>(type: "boolean", nullable: false),
                    nivel_critico_max = table.Column<int>(type: "integer", nullable: false),
                    critico_sin_ubicacion_min = table.Column<int>(type: "integer", nullable: false),
                    orden_niveles_ascendente = table.Column<bool>(type: "boolean", nullable: false),
                    kpi_umbrales_json = table.Column<string>(type: "jsonb", nullable: false),
                    override_requiere_segundo_usuario = table.Column<bool>(type: "boolean", nullable: false),
                    override_min_chars = table.Column<int>(type: "integer", nullable: false),
                    escalar_alerta_sin_acuse_min = table.Column<int>(type: "integer", nullable: false),
                    escalar_alerta_a_rol_id = table.Column<Guid>(type: "uuid", nullable: true),
                    nn_prolongado_horas = table.Column<int>(type: "integer", nullable: false),
                    prealerta_sin_llegada_min = table.Column<int>(type: "integer", nullable: false),
                    seguir_reevaluando_en_atencion = table.Column<bool>(type: "boolean", nullable: false),
                    saturacion_amarilla_pct = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    saturacion_roja_pct = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    saturacion_negra_pct = table.Column<decimal>(type: "numeric(5,2)", precision: 5, scale: 2, nullable: false),
                    saturacion_automatica = table.Column<bool>(type: "boolean", nullable: false),
                    worker_intervalo_seg = table.Column<int>(type: "integer", nullable: false),
                    notificar_codigos_whats_app = table.Column<bool>(type: "boolean", nullable: false),
                    codigos_checklist_json = table.Column<string>(type: "jsonb", nullable: true),
                    tablero_refresco_seg = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_urgencias_policies", x => x.id);
                    table.ForeignKey(
                        name: "fk_urgencias_policies_roles_escalar_alerta_a_rol_id",
                        column: x => x.escalar_alerta_a_rol_id,
                        principalTable: "roles",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_urgencias_policies_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_urgencias_policies_tenant_users_aprobado_por_usuario_id",
                        column: x => x.aprobado_por_usuario_id,
                        principalTable: "tenant_users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "codigos_activacion",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: true),
                    unidad_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tipo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    modulo = table.Column<int>(type: "integer", nullable: false),
                    activado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    activado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    motivo_activacion = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    cancelado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    cancelado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    motivo_cancelacion = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    cerrado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resultado = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    hitos_json = table.Column<string>(type: "jsonb", nullable: false),
                    checklist_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_codigos_activacion", x => x.id);
                    table.ForeignKey(
                        name: "fk_codigos_activacion_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_codigos_activacion_tipo",
                        columns: x => new { x.tenant_id, x.tipo },
                        principalTable: "codigo_activacion_tipos",
                        principalColumns: new[] { "tenant_id", "codigo" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "triajes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    protocolo_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    secuencia = table.Column<int>(type: "integer", nullable: false),
                    triaje_previo_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tipo = table.Column<int>(type: "integer", nullable: false),
                    respuestas_json = table.Column<string>(type: "jsonb", nullable: false),
                    nivel_calculado = table.Column<int>(type: "integer", nullable: false),
                    reglas_disparadas_json = table.Column<string>(type: "jsonb", nullable: false),
                    nivel_final = table.Column<int>(type: "integer", nullable: false),
                    es_override = table.Column<bool>(type: "boolean", nullable: false),
                    override_motivo = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    override_autorizado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    profesional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ocurrido_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tiempo_objetivo_min = table.Column<int>(type: "integer", nullable: false),
                    circuito = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    codigos_sugeridos_json = table.Column<string>(type: "jsonb", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_triajes", x => x.id);
                    table.ForeignKey(
                        name: "fk_triajes_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_triajes_profesionales_profesional_id",
                        column: x => x.profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_triajes_protocolos_triaje_version_protocolo_version_id",
                        column: x => x.protocolo_version_id,
                        principalTable: "protocolos_triaje_version",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_alertas_clinicas_bandeja",
                table: "alertas_clinicas",
                columns: new[] { "tenant_id", "modulo", "estado", "severidad", "creada_en" },
                descending: new[] { false, false, false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_alertas_clinicas_episodio_id",
                table: "alertas_clinicas",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_alertas_clinicas_tenant_id_episodio_id",
                table: "alertas_clinicas",
                columns: new[] { "tenant_id", "episodio_id" });

            migrationBuilder.CreateIndex(
                name: "ix_alertas_clinicas_tenant_id_paciente_id",
                table: "alertas_clinicas",
                columns: new[] { "tenant_id", "paciente_id" });

            migrationBuilder.CreateIndex(
                name: "ix_aprobadores_clinicos_activos",
                table: "aprobadores_clinicos",
                columns: new[] { "tenant_id", "ambito", "sucursal_id" },
                filter: "activo");

            migrationBuilder.CreateIndex(
                name: "ix_aprobadores_clinicos_sucursal_id",
                table: "aprobadores_clinicos",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ix_aprobadores_clinicos_usuario_id",
                table: "aprobadores_clinicos",
                column: "usuario_id");

            migrationBuilder.CreateIndex(
                name: "ux_aprobadores_clinicos_usuario_ambito_sede",
                table: "aprobadores_clinicos",
                columns: new[] { "tenant_id", "usuario_id", "ambito", "sucursal_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_codigo_activacion_tipos_tenant_id_activo_orden",
                table: "codigo_activacion_tipos",
                columns: new[] { "tenant_id", "activo", "orden" });

            migrationBuilder.CreateIndex(
                name: "ix_codigos_activacion_episodio_id",
                table: "codigos_activacion",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_codigos_activacion_tenant_id_episodio_id",
                table: "codigos_activacion",
                columns: new[] { "tenant_id", "episodio_id" });

            migrationBuilder.CreateIndex(
                name: "ix_codigos_activacion_tenant_id_tipo",
                table: "codigos_activacion",
                columns: new[] { "tenant_id", "tipo" });

            migrationBuilder.CreateIndex(
                name: "ix_codigos_activacion_tenant_id_unidad_location_id_activado_en",
                table: "codigos_activacion",
                columns: new[] { "tenant_id", "unidad_location_id", "activado_en" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ux_codigos_activacion_activo",
                table: "codigos_activacion",
                columns: new[] { "tenant_id", "episodio_id", "tipo" },
                unique: true,
                filter: "cancelado_en IS NULL AND cerrado_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_eventos_saturacion_tenant_id_unidad_location_id_inicio",
                table: "eventos_saturacion",
                columns: new[] { "tenant_id", "unidad_location_id", "inicio" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ux_eventos_saturacion_vigente",
                table: "eventos_saturacion",
                columns: new[] { "tenant_id", "unidad_location_id" },
                unique: true,
                filter: "fin IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_protocolos_triaje_version_aprobado_por_usuario_id",
                table: "protocolos_triaje_version",
                column: "aprobado_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "ix_protocolos_triaje_version_form_definition_id",
                table: "protocolos_triaje_version",
                column: "form_definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_protocolos_triaje_version_sucursal_id",
                table: "protocolos_triaje_version",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ix_protocolos_triaje_version_tenant_id_estado",
                table: "protocolos_triaje_version",
                columns: new[] { "tenant_id", "estado" });

            migrationBuilder.CreateIndex(
                name: "ux_protocolos_triaje_version_activo",
                table: "protocolos_triaje_version",
                columns: new[] { "tenant_id", "sucursal_id", "poblacion" },
                unique: true,
                filter: "estado = 2")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ux_protocolos_triaje_version_version",
                table: "protocolos_triaje_version",
                columns: new[] { "tenant_id", "sucursal_id", "codigo", "poblacion", "version" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_reevaluaciones_programadas_episodio_id",
                table: "reevaluaciones_programadas",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_reevaluaciones_programadas_pendientes",
                table: "reevaluaciones_programadas",
                columns: new[] { "tenant_id", "estado", "vence_en" },
                filter: "estado = 0");

            migrationBuilder.CreateIndex(
                name: "ix_reevaluaciones_programadas_tenant_id_episodio_id",
                table: "reevaluaciones_programadas",
                columns: new[] { "tenant_id", "episodio_id" });

            migrationBuilder.CreateIndex(
                name: "ix_signos_vitales_episodio_id",
                table: "signos_vitales",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_signos_vitales_tenant_id_episodio_id_tomado_en",
                table: "signos_vitales",
                columns: new[] { "tenant_id", "episodio_id", "tomado_en" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_triajes_episodio_id",
                table: "triajes",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_triajes_profesional_id",
                table: "triajes",
                column: "profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_triajes_protocolo_version_id",
                table: "triajes",
                column: "protocolo_version_id");

            migrationBuilder.CreateIndex(
                name: "ix_triajes_tenant_id_episodio_id_secuencia",
                table: "triajes",
                columns: new[] { "tenant_id", "episodio_id", "secuencia" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_ingresos_episodio_id",
                table: "urgencias_ingresos",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_ingresos_prealertas_pendientes",
                table: "urgencias_ingresos",
                columns: new[] { "tenant_id", "prealerta_en" },
                filter: "llegada_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_ingresos_tenant_id_episodio_id",
                table: "urgencias_ingresos",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_policies_aprobado_por_usuario_id",
                table: "urgencias_policies",
                column: "aprobado_por_usuario_id");

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_policies_escalar_alerta_a_rol_id",
                table: "urgencias_policies",
                column: "escalar_alerta_a_rol_id");

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_policies_sucursal_id",
                table: "urgencias_policies",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ux_urgencias_policies_sede",
                table: "urgencias_policies",
                columns: new[] { "tenant_id", "sucursal_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            // Doc 3 seccion 7.1: los 7 tipos de codigo de activacion de fabrica en cada tenant existente (idempotente).
            migrationBuilder.Sql(SeedCodigoActivacionTipos.Script);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "alertas_clinicas");

            migrationBuilder.DropTable(
                name: "aprobadores_clinicos");

            migrationBuilder.DropTable(
                name: "codigos_activacion");

            migrationBuilder.DropTable(
                name: "eventos_saturacion");

            migrationBuilder.DropTable(
                name: "reevaluaciones_programadas");

            migrationBuilder.DropTable(
                name: "signos_vitales");

            migrationBuilder.DropTable(
                name: "triajes");

            migrationBuilder.DropTable(
                name: "urgencias_ingresos");

            migrationBuilder.DropTable(
                name: "urgencias_policies");

            migrationBuilder.DropTable(
                name: "codigo_activacion_tipos");

            migrationBuilder.DropTable(
                name: "protocolos_triaje_version");
        }
    }
}
