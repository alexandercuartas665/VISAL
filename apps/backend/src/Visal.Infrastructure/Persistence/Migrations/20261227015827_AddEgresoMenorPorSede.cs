using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEgresoMenorPorSede : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "egreso_menor_exige_codigo",
                table: "urgencias_policies",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "egreso_menor_exige_documento",
                table: "hospitalizacion_policies",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "egreso_menor_exige_codigo",
                table: "urgencias_policies");

            migrationBuilder.DropColumn(
                name: "egreso_menor_exige_documento",
                table: "hospitalizacion_policies");
        }
    }
}
