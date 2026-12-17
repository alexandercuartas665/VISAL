using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHospitalizacionTrasladosYBitacora : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "registro_tardio_motivo",
                table: "tareas_limpieza",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "terminada_registrada_en",
                table: "tareas_limpieza",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "acompanante_parentesco",
                table: "permisos_salida",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "aval_psiquiatria_en",
                table: "permisos_salida",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "aval_psiquiatria_por_profesional_id",
                table: "permisos_salida",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_calidad_id",
                table: "hospitalizacion_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_comite_infecciones_id",
                table: "hospitalizacion_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_coordinacion_camas_id",
                table: "hospitalizacion_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_direccion_medica_id",
                table: "hospitalizacion_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_psiquiatria_id",
                table: "hospitalizacion_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_trabajo_social_id",
                table: "hospitalizacion_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "acudiente_documento",
                table: "egresos_hospitalarios",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "acudiente_nombre",
                table: "egresos_hospitalarios",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "acudiente_parentesco",
                table: "egresos_hospitalarios",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "alta_voluntaria_firmante",
                table: "egresos_hospitalarios",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "autorizacion_menor_documento_id",
                table: "egresos_hospitalarios",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "autorizacion_menor_id",
                table: "egresos_hospitalarios",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "aval_direccion_en",
                table: "egresos_hospitalarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "aval_direccion_nota",
                table: "egresos_hospitalarios",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "aval_direccion_por_usuario_id",
                table: "egresos_hospitalarios",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "capacidad_decidir",
                table: "egresos_hospitalarios",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "capacidad_valorada_en",
                table: "egresos_hospitalarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "capacidad_valorada_por_profesional_id",
                table: "egresos_hospitalarios",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "fallecido_en",
                table: "egresos_hospitalarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "incapacidad_documento_id",
                table: "egresos_hospitalarios",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "registro_tardio_motivo",
                table: "egresos_hospitalarios",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "representantes_en_desacuerdo",
                table: "egresos_hospitalarios",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "salida_registrada_en",
                table: "egresos_hospitalarios",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "episodio_bitacora",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tipo = table.Column<int>(type: "integer", nullable: false),
                    ocurrido_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    registrado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    detalle = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    persona_nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    persona_parentesco = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    canal = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    referencia = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    referencia_id = table.Column<Guid>(type: "uuid", nullable: true),
                    alerta_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sensible = table.Column<bool>(type: "boolean", nullable: false),
                    es_pendiente = table.Column<bool>(type: "boolean", nullable: false),
                    resuelto_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resuelto_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    resolucion_nota = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    corrige_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_episodio_bitacora", x => x.id);
                    table.ForeignKey(
                        name: "fk_episodio_bitacora_episodio_bitacora_corrige_id",
                        column: x => x.corrige_id,
                        principalTable: "episodio_bitacora",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_episodio_bitacora_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "traslados_pendientes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    location_origen_id = table.Column<Guid>(type: "uuid", nullable: false),
                    location_destino_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unidad_destino_id = table.Column<Guid>(type: "uuid", nullable: false),
                    motivo = table.Column<int>(type: "integer", nullable: false),
                    justificacion = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    cadena_id = table.Column<Guid>(type: "uuid", nullable: true),
                    orden_en_cadena = table.Column<int>(type: "integer", nullable: true),
                    solicitado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    solicitado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    iniciado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    vence_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recibido_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recibido_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recibido_registrado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recibido_tarde_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    cerrado_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    alerta_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_traslados_pendientes", x => x.id);
                    table.ForeignKey(
                        name: "fk_traslados_pendientes_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslados_pendientes_locations_location_destino_id",
                        column: x => x.location_destino_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslados_pendientes_locations_location_origen_id",
                        column: x => x.location_origen_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_traslados_pendientes_locations_unidad_destino_id",
                        column: x => x.unidad_destino_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_permisos_salida_aval_psiquiatria_por_profesional_id",
                table: "permisos_salida",
                column: "aval_psiquiatria_por_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_rol_calidad_id",
                table: "hospitalizacion_policies",
                column: "rol_calidad_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_rol_comite_infecciones_id",
                table: "hospitalizacion_policies",
                column: "rol_comite_infecciones_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_rol_coordinacion_camas_id",
                table: "hospitalizacion_policies",
                column: "rol_coordinacion_camas_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_rol_direccion_medica_id",
                table: "hospitalizacion_policies",
                column: "rol_direccion_medica_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_rol_psiquiatria_id",
                table: "hospitalizacion_policies",
                column: "rol_psiquiatria_id");

            migrationBuilder.CreateIndex(
                name: "ix_hospitalizacion_policies_rol_trabajo_social_id",
                table: "hospitalizacion_policies",
                column: "rol_trabajo_social_id");

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_autorizacion_menor_id",
                table: "egresos_hospitalarios",
                column: "autorizacion_menor_id");

            migrationBuilder.CreateIndex(
                name: "ix_egresos_hospitalarios_capacidad_valorada_por_profesional_id",
                table: "egresos_hospitalarios",
                column: "capacidad_valorada_por_profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_bitacora_corrige_id",
                table: "episodio_bitacora",
                column: "corrige_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_bitacora_episodio_id",
                table: "episodio_bitacora",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_bitacora_tenant_id_episodio_id_ocurrido_en",
                table: "episodio_bitacora",
                columns: new[] { "tenant_id", "episodio_id", "ocurrido_en" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ux_episodio_bitacora_pendiente",
                table: "episodio_bitacora",
                columns: new[] { "tenant_id", "episodio_id", "tipo" },
                unique: true,
                filter: "es_pendiente AND resuelto_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_traslados_pendientes_episodio_id",
                table: "traslados_pendientes",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslados_pendientes_location_destino_id",
                table: "traslados_pendientes",
                column: "location_destino_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslados_pendientes_location_origen_id",
                table: "traslados_pendientes",
                column: "location_origen_id");

            migrationBuilder.CreateIndex(
                name: "ix_traslados_pendientes_por_vencer",
                table: "traslados_pendientes",
                columns: new[] { "tenant_id", "vence_en" },
                filter: "estado IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "ix_traslados_pendientes_unidad_destino_id",
                table: "traslados_pendientes",
                column: "unidad_destino_id");

            migrationBuilder.CreateIndex(
                name: "ux_traslados_pendientes_destino",
                table: "traslados_pendientes",
                columns: new[] { "tenant_id", "location_destino_id" },
                unique: true,
                filter: "estado IN (0, 1)");

            migrationBuilder.CreateIndex(
                name: "ux_traslados_pendientes_episodio",
                table: "traslados_pendientes",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true,
                filter: "estado IN (0, 1)");

            migrationBuilder.AddForeignKey(
                name: "fk_egresos_hospitalarios_autorizacion_tokens_autorizacion_meno",
                table: "egresos_hospitalarios",
                column: "autorizacion_menor_id",
                principalTable: "autorizacion_tokens",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_egresos_hospitalarios_profesionales_capacidad_valorada_por_",
                table: "egresos_hospitalarios",
                column: "capacidad_valorada_por_profesional_id",
                principalTable: "profesionales",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_calidad_id",
                table: "hospitalizacion_policies",
                column: "rol_calidad_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_comite_infecciones_id",
                table: "hospitalizacion_policies",
                column: "rol_comite_infecciones_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_coordinacion_camas_id",
                table: "hospitalizacion_policies",
                column: "rol_coordinacion_camas_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_direccion_medica_id",
                table: "hospitalizacion_policies",
                column: "rol_direccion_medica_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_psiquiatria_id",
                table: "hospitalizacion_policies",
                column: "rol_psiquiatria_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_trabajo_social_id",
                table: "hospitalizacion_policies",
                column: "rol_trabajo_social_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_permisos_salida_profesionales_aval_psiquiatria_por_profesio",
                table: "permisos_salida",
                column: "aval_psiquiatria_por_profesional_id",
                principalTable: "profesionales",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_egresos_hospitalarios_autorizacion_tokens_autorizacion_meno",
                table: "egresos_hospitalarios");

            migrationBuilder.DropForeignKey(
                name: "fk_egresos_hospitalarios_profesionales_capacidad_valorada_por_",
                table: "egresos_hospitalarios");

            migrationBuilder.DropForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_calidad_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_comite_infecciones_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_coordinacion_camas_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_direccion_medica_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_psiquiatria_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_hospitalizacion_policies_roles_rol_trabajo_social_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_permisos_salida_profesionales_aval_psiquiatria_por_profesio",
                table: "permisos_salida");

            migrationBuilder.DropTable(
                name: "episodio_bitacora");

            migrationBuilder.DropTable(
                name: "traslados_pendientes");

            migrationBuilder.DropIndex(
                name: "ix_permisos_salida_aval_psiquiatria_por_profesional_id",
                table: "permisos_salida");

            migrationBuilder.DropIndex(
                name: "ix_hospitalizacion_policies_rol_calidad_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropIndex(
                name: "ix_hospitalizacion_policies_rol_comite_infecciones_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropIndex(
                name: "ix_hospitalizacion_policies_rol_coordinacion_camas_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropIndex(
                name: "ix_hospitalizacion_policies_rol_direccion_medica_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropIndex(
                name: "ix_hospitalizacion_policies_rol_psiquiatria_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropIndex(
                name: "ix_hospitalizacion_policies_rol_trabajo_social_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropIndex(
                name: "ix_egresos_hospitalarios_autorizacion_menor_id",
                table: "egresos_hospitalarios");

            migrationBuilder.DropIndex(
                name: "ix_egresos_hospitalarios_capacidad_valorada_por_profesional_id",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "registro_tardio_motivo",
                table: "tareas_limpieza");

            migrationBuilder.DropColumn(
                name: "terminada_registrada_en",
                table: "tareas_limpieza");

            migrationBuilder.DropColumn(
                name: "acompanante_parentesco",
                table: "permisos_salida");

            migrationBuilder.DropColumn(
                name: "aval_psiquiatria_en",
                table: "permisos_salida");

            migrationBuilder.DropColumn(
                name: "aval_psiquiatria_por_profesional_id",
                table: "permisos_salida");

            migrationBuilder.DropColumn(
                name: "rol_calidad_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "rol_comite_infecciones_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "rol_coordinacion_camas_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "rol_direccion_medica_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "rol_psiquiatria_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "rol_trabajo_social_id",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "acudiente_documento",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "acudiente_nombre",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "acudiente_parentesco",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "alta_voluntaria_firmante",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "autorizacion_menor_documento_id",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "autorizacion_menor_id",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "aval_direccion_en",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "aval_direccion_nota",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "aval_direccion_por_usuario_id",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "capacidad_decidir",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "capacidad_valorada_en",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "capacidad_valorada_por_profesional_id",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "fallecido_en",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "incapacidad_documento_id",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "registro_tardio_motivo",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "representantes_en_desacuerdo",
                table: "egresos_hospitalarios");

            migrationBuilder.DropColumn(
                name: "salida_registrada_en",
                table: "egresos_hospitalarios");
        }
    }
}
