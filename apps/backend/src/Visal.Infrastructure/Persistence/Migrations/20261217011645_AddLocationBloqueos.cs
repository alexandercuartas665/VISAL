using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLocationBloqueos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "location_bloqueos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tipo = table.Column<int>(type: "integer", nullable: false),
                    motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    origen_location_id = table.Column<Guid>(type: "uuid", nullable: true),
                    episodio_origen_id = table.Column<Guid>(type: "uuid", nullable: true),
                    requiere_limpieza = table.Column<bool>(type: "boolean", nullable: false),
                    desde = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    bloqueado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    vence_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    hasta = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    levantado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    levantado_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_location_bloqueos", x => x.id);
                    table.ForeignKey(
                        name: "fk_location_bloqueos_episodios_episodio_origen_id",
                        column: x => x.episodio_origen_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_location_bloqueos_locations_location_id",
                        column: x => x.location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_location_bloqueos_locations_origen_location_id",
                        column: x => x.origen_location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_location_bloqueos_episodio_origen_id",
                table: "location_bloqueos",
                column: "episodio_origen_id");

            migrationBuilder.CreateIndex(
                name: "ix_location_bloqueos_location_id",
                table: "location_bloqueos",
                column: "location_id");

            migrationBuilder.CreateIndex(
                name: "ix_location_bloqueos_origen_location_id",
                table: "location_bloqueos",
                column: "origen_location_id");

            migrationBuilder.CreateIndex(
                name: "ix_location_bloqueos_por_vencer",
                table: "location_bloqueos",
                columns: new[] { "tenant_id", "vence_en" },
                filter: "hasta IS NULL AND vence_en IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ux_location_bloqueos_vigente",
                table: "location_bloqueos",
                columns: new[] { "tenant_id", "location_id", "tipo", "origen_location_id" },
                unique: true,
                filter: "hasta IS NULL")
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "location_bloqueos");
        }
    }
}
