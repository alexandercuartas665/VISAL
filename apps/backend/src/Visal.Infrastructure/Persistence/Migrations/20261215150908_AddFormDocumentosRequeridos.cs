using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddFormDocumentosRequeridos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "form_documentos_requeridos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tipologia_archivo_id = table.Column<Guid>(type: "uuid", nullable: false),
                    subcategoria_ids_json = table.Column<string>(type: "text", nullable: true),
                    momento = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_form_documentos_requeridos", x => x.id);
                    table.ForeignKey(
                        name: "fk_form_documentos_requeridos_form_definitions_form_definition",
                        column: x => x.form_definition_id,
                        principalTable: "form_definitions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_form_documentos_requeridos_tipologia_archivos_tipologia_arc",
                        column: x => x.tipologia_archivo_id,
                        principalTable: "tipologia_archivos",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_form_documentos_requeridos_form_definition_id",
                table: "form_documentos_requeridos",
                column: "form_definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_form_documentos_requeridos_tenant_id_form_definition_id",
                table: "form_documentos_requeridos",
                columns: new[] { "tenant_id", "form_definition_id" });

            migrationBuilder.CreateIndex(
                name: "ix_form_documentos_requeridos_tipologia_archivo_id",
                table: "form_documentos_requeridos",
                column: "tipologia_archivo_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "form_documentos_requeridos");
        }
    }
}
