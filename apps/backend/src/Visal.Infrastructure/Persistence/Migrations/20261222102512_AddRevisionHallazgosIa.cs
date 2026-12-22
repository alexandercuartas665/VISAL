using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRevisionHallazgosIa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "revision_hallazgos_ia",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    revision_agente_log_id = table.Column<Guid>(type: "uuid", nullable: false),
                    historia_clinica_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profesional_id = table.Column<Guid>(type: "uuid", nullable: true),
                    sucursal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    origen = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    resultado = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    es_observacion = table.Column<bool>(type: "boolean", nullable: false),
                    orden = table.Column<int>(type: "integer", nullable: false),
                    tipo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    campo_etiqueta = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    campo_nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    campo_citado = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    texto = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_revision_hallazgos_ia", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_revision_hallazgos_ia_revision_agente_log_id",
                table: "revision_hallazgos_ia",
                column: "revision_agente_log_id");

            migrationBuilder.CreateIndex(
                name: "ix_revision_hallazgos_ia_tenant_id_created_at",
                table: "revision_hallazgos_ia",
                columns: new[] { "tenant_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_revision_hallazgos_ia_tenant_id_form_definition_id_created_",
                table: "revision_hallazgos_ia",
                columns: new[] { "tenant_id", "form_definition_id", "created_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "revision_hallazgos_ia");
        }
    }
}
