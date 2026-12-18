using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLocationEstadoHistorial : Migration
    {
        /// <summary>Fila inicial por ubicacion existente; la sede se hereda del nodo sede del arbol. Publica para probarla en Postgres.</summary>
        public const string BackfillSql = """
                WITH RECURSIVE sube (location_id, parent_id, sucursal_id, nivel) AS (
                    SELECT l.id, l.parent_id, l.sucursal_id, 0 FROM locations l
                    UNION ALL
                    SELECT s.location_id, p.parent_id, p.sucursal_id, s.nivel + 1
                    FROM sube s JOIN locations p ON p.id = s.parent_id
                    WHERE s.sucursal_id IS NULL AND s.nivel < 10
                ), sede AS (
                    SELECT DISTINCT ON (location_id) location_id, sucursal_id
                    FROM sube WHERE sucursal_id IS NOT NULL ORDER BY location_id, nivel
                )
                INSERT INTO location_estado_historial
                    (id, tenant_id, sucursal_id, location_id, estado_anterior, estado_nuevo, desde, motivo, usuario_id, created_at)
                SELECT gen_random_uuid(), l.tenant_id, sede.sucursal_id, l.id, NULL, l.estado, COALESCE(l.estado_desde, l.created_at),
                       'Estado al crear el historial', l.estado_por_usuario_id, now()
                FROM locations l LEFT JOIN sede ON sede.location_id = l.id;
                """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "location_estado_historial",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    estado_anterior = table.Column<int>(type: "integer", nullable: true),
                    estado_nuevo = table.Column<int>(type: "integer", nullable: false),
                    desde = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_location_estado_historial", x => x.id);
                    table.ForeignKey(
                        name: "fk_location_estado_historial_locations_location_id",
                        column: x => x.location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_location_estado_historial_location_desde",
                table: "location_estado_historial",
                columns: new[] { "tenant_id", "location_id", "desde" });

            migrationBuilder.CreateIndex(
                name: "ix_location_estado_historial_location_id",
                table: "location_estado_historial",
                column: "location_id");

            // Capa 9 ola 9 (doc 3 seccion 17.6): una fila inicial por ubicacion existente con su estado actual. Desde aqui
            // cada cambio de estado (y cada ubicacion nueva) agrega su fila al guardar.
            migrationBuilder.Sql(BackfillSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "location_estado_historial");
        }
    }
}
