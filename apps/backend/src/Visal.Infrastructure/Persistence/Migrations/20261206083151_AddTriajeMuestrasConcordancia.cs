using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTriajeMuestrasConcordancia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "triaje_muestras_concordancia",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: false),
                    triaje_id = table.Column<Guid>(type: "uuid", nullable: false),
                    unidad_location_id = table.Column<Guid>(type: "uuid", nullable: false),
                    muestreada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    muestreada_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nivel_ciego = table.Column<int>(type: "integer", nullable: true),
                    nivel_original = table.Column<int>(type: "integer", nullable: true),
                    evaluador_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    evaluada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_triaje_muestras_concordancia", x => x.id);
                    table.ForeignKey(
                        name: "fk_triaje_muestras_concordancia_episodios_episodio_id",
                        column: x => x.episodio_id,
                        principalTable: "episodios",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_triaje_muestras_concordancia_locations_unidad_location_id",
                        column: x => x.unidad_location_id,
                        principalTable: "locations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_triaje_muestras_concordancia_triajes_triaje_id",
                        column: x => x.triaje_id,
                        principalTable: "triajes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_triaje_muestras_concordancia_episodio_id",
                table: "triaje_muestras_concordancia",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_triaje_muestras_concordancia_tenant_id_unidad_location_id_e",
                table: "triaje_muestras_concordancia",
                columns: new[] { "tenant_id", "unidad_location_id", "evaluada_en" });

            migrationBuilder.CreateIndex(
                name: "ix_triaje_muestras_concordancia_triaje_id",
                table: "triaje_muestras_concordancia",
                column: "triaje_id");

            migrationBuilder.CreateIndex(
                name: "ix_triaje_muestras_concordancia_unidad_location_id",
                table: "triaje_muestras_concordancia",
                column: "unidad_location_id");

            migrationBuilder.CreateIndex(
                name: "ux_triaje_muestras_concordancia_triaje",
                table: "triaje_muestras_concordancia",
                columns: new[] { "tenant_id", "triaje_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "triaje_muestras_concordancia");
        }
    }
}
