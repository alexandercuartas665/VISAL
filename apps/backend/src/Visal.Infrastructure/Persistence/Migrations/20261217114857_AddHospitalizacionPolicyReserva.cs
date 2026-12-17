using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddHospitalizacionPolicyReserva : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "reserva_aviso_min",
                table: "hospitalizacion_policies",
                type: "integer",
                nullable: false,
                defaultValue: 120);

            migrationBuilder.AddColumn<int>(
                name: "reserva_libera_min",
                table: "hospitalizacion_policies",
                type: "integer",
                nullable: false,
                defaultValue: 240);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "reserva_aviso_min",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "reserva_libera_min",
                table: "hospitalizacion_policies");
        }
    }
}
