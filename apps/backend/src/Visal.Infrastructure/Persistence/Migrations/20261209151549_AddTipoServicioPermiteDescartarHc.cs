using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTipoServicioPermiteDescartarHc : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "permite_descartar_hc",
                table: "catalogos_tipo_servicio",
                type: "boolean",
                nullable: false,
                // IMP-110: las filas existentes quedan PERMITIENDO descartar (comportamiento historico).
                defaultValue: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "permite_descartar_hc",
                table: "catalogos_tipo_servicio");
        }
    }
}
