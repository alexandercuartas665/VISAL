using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLocationsYEpisodios : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "consecutivos",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    clave = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    valor = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_consecutivos", x => new { x.tenant_id, x.clave });
                });

            migrationBuilder.CreateTable(
                name: "episodios",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    paciente_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tipo = table.Column<int>(type: "integer", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    prioridad = table.Column<int>(type: "integer", nullable: false),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unidad_actual_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ubicacion_actual_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fecha_inicio = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    fecha_fin = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    motivo_consulta = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    tipo_ingreso = table.Column<int>(type: "integer", nullable: true),
                    tipo_egreso = table.Column<int>(type: "integer", nullable: true),
                    destino_egreso = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    episodio_padre_id = table.Column<Guid>(type: "uuid", nullable: true),
                    asignacion_id = table.Column<Guid>(type: "uuid", nullable: true),
                    numero = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    nn_temporal_id = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    es_nn = table.Column<bool>(type: "boolean", nullable: false),
                    nn_reconciliado_desde_paciente_id = table.Column<Guid>(type: "uuid", nullable: true),
                    nn_reconciliado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    nn_reconciliado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    datos_extra_json = table.Column<string>(type: "jsonb", nullable: false, defaultValueSql: "'{}'::jsonb"),
                    motivo_cancelacion = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    activo = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_episodios", x => x.id);
                    table.ForeignKey(
                        name: "fk_episodios_asignaciones_asignacion_id",
                        column: x => x.asignacion_id,
                        principalTable: "asignaciones",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_episodios_episodios_episodio_padre_id",
                        column: x => x.episodio_padre_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_episodios_pacientes_paciente_id",
                        column: x => x.paciente_id,
                        principalTable: "pacientes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_episodios_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "locations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_id = table.Column<Guid>(type: "uuid", nullable: true),
                    nivel = table.Column<int>(type: "integer", nullable: false),
                    nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    codigo = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    servicio = table.Column<int>(type: "integer", nullable: true),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    aislamiento_tipo = table.Column<int>(type: "integer", nullable: true),
                    sexo_cohorte = table.Column<int>(type: "integer", nullable: true),
                    capacidad = table.Column<int>(type: "integer", nullable: true),
                    es_contingencia = table.Column<bool>(type: "boolean", nullable: false),
                    atributos_json = table.Column<string>(type: "jsonb", nullable: true),
                    orden = table.Column<int>(type: "integer", nullable: false),
                    activo = table.Column<bool>(type: "boolean", nullable: false),
                    estado_desde = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    estado_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    estado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_locations", x => x.id);
                    table.ForeignKey(
                        name: "fk_locations_locations_parent_id",
                        column: x => x.parent_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_locations_sucursales_sucursal_id",
                        column: x => x.sucursal_id,
                        principalTable: "sucursales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "episodio_participantes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profesional_id = table.Column<Guid>(type: "uuid", nullable: false),
                    rol = table.Column<int>(type: "integer", nullable: false),
                    desde = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    hasta = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_episodio_participantes", x => x.id);
                    table.ForeignKey(
                        name: "fk_episodio_participantes_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_episodio_participantes_profesionales_profesional_id",
                        column: x => x.profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "episodio_ubicaciones",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    desde = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    hasta = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    motivo = table.Column<int>(type: "integer", nullable: false),
                    nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    responsable_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    es_reserva = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_episodio_ubicaciones", x => x.id);
                    table.ForeignKey(
                        name: "fk_episodio_ubicaciones_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_episodio_ubicaciones_locations_location_id",
                        column: x => x.location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_episodio_participantes_activos",
                table: "episodio_participantes",
                columns: new[] { "tenant_id", "episodio_id" },
                filter: "hasta IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_participantes_episodio_id",
                table: "episodio_participantes",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_participantes_profesional_id",
                table: "episodio_participantes",
                column: "profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_participantes_tenant_id_episodio_id_profesional_id",
                table: "episodio_participantes",
                columns: new[] { "tenant_id", "episodio_id", "profesional_id", "rol", "desde" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_episodio_ubicaciones_episodio_id",
                table: "episodio_ubicaciones",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_ubicaciones_location_id",
                table: "episodio_ubicaciones",
                column: "location_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodio_ubicaciones_tenant_id_episodio_id_desde",
                table: "episodio_ubicaciones",
                columns: new[] { "tenant_id", "episodio_id", "desde" });

            migrationBuilder.CreateIndex(
                name: "ux_episodio_ubicaciones_episodio_abierta",
                table: "episodio_ubicaciones",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true,
                filter: "hasta IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_episodio_ubicaciones_location_abierta",
                table: "episodio_ubicaciones",
                columns: new[] { "tenant_id", "location_id" },
                unique: true,
                filter: "hasta IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_asignacion_id",
                table: "episodios",
                column: "asignacion_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_episodio_padre_id",
                table: "episodios",
                column: "episodio_padre_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_paciente_id",
                table: "episodios",
                column: "paciente_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_sucursal_id",
                table: "episodios",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_tenant_id_asignacion_id",
                table: "episodios",
                columns: new[] { "tenant_id", "asignacion_id" },
                unique: true,
                filter: "asignacion_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_tenant_id_nn_temporal_id",
                table: "episodios",
                columns: new[] { "tenant_id", "nn_temporal_id" },
                unique: true,
                filter: "nn_temporal_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_tenant_id_numero",
                table: "episodios",
                columns: new[] { "tenant_id", "numero" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_episodios_tenant_id_paciente_id_fecha_inicio",
                table: "episodios",
                columns: new[] { "tenant_id", "paciente_id", "fecha_inicio" },
                descending: new[] { false, false, true });

            migrationBuilder.CreateIndex(
                name: "ix_episodios_tenant_id_sucursal_id_tipo_estado",
                table: "episodios",
                columns: new[] { "tenant_id", "sucursal_id", "tipo", "estado" },
                filter: "fecha_fin IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_episodios_tenant_id_tipo_estado",
                table: "episodios",
                columns: new[] { "tenant_id", "tipo", "estado" },
                filter: "activo");

            migrationBuilder.CreateIndex(
                name: "ix_locations_parent_id",
                table: "locations",
                column: "parent_id");

            migrationBuilder.CreateIndex(
                name: "ix_locations_sucursal_id",
                table: "locations",
                column: "sucursal_id");

            migrationBuilder.CreateIndex(
                name: "ix_locations_tenant_id_codigo",
                table: "locations",
                columns: new[] { "tenant_id", "codigo" },
                unique: true,
                filter: "codigo IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_locations_tenant_id_nivel_estado",
                table: "locations",
                columns: new[] { "tenant_id", "nivel", "estado" },
                filter: "activo");

            migrationBuilder.CreateIndex(
                name: "ix_locations_tenant_id_parent_id",
                table: "locations",
                columns: new[] { "tenant_id", "parent_id" });

            migrationBuilder.CreateIndex(
                name: "ix_locations_tenant_id_sucursal_id",
                table: "locations",
                columns: new[] { "tenant_id", "sucursal_id" },
                unique: true,
                filter: "sucursal_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "consecutivos");

            migrationBuilder.DropTable(
                name: "episodio_participantes");

            migrationBuilder.DropTable(
                name: "episodio_ubicaciones");

            migrationBuilder.DropTable(
                name: "episodios");

            migrationBuilder.DropTable(
                name: "locations");
        }
    }
}
