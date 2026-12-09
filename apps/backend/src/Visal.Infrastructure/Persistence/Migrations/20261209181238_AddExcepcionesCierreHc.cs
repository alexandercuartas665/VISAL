using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddExcepcionesCierreHc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "excepciones_cierre_hc",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    profesional_id = table.Column<Guid>(type: "uuid", nullable: true),
                    tipo_servicio_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cup = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: true),
                    servicio_nombre = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_excepciones_cierre_hc", x => x.id);
                    table.ForeignKey(
                        name: "fk_excepciones_cierre_hc_catalogos_tipo_servicio_tipo_servicio",
                        column: x => x.tipo_servicio_id,
                        principalTable: "catalogos_tipo_servicio",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_excepciones_cierre_hc_profesionales_profesional_id",
                        column: x => x.profesional_id,
                        principalTable: "profesionales",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_excepciones_cierre_hc_profesional_id",
                table: "excepciones_cierre_hc",
                column: "profesional_id");

            migrationBuilder.CreateIndex(
                name: "ix_excepciones_cierre_hc_tenant_id_profesional_id",
                table: "excepciones_cierre_hc",
                columns: new[] { "tenant_id", "profesional_id" },
                unique: true,
                filter: "profesional_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_excepciones_cierre_hc_tenant_id_tipo_servicio_id_cup",
                table: "excepciones_cierre_hc",
                columns: new[] { "tenant_id", "tipo_servicio_id", "cup" },
                unique: true,
                filter: "cup IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_excepciones_cierre_hc_tipo_servicio_id",
                table: "excepciones_cierre_hc",
                column: "tipo_servicio_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "excepciones_cierre_hc");
        }
    }
}
