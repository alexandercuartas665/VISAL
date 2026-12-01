using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueSesionPorTurno : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_asignacion_turno_sesiones_asignacion_turno_id",
                table: "asignacion_turno_sesiones");

            migrationBuilder.CreateIndex(
                name: "ux_asignacion_turno_sesiones_turno_no",
                table: "asignacion_turno_sesiones",
                columns: new[] { "asignacion_turno_id", "session_no" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_asignacion_turno_sesiones_turno_no",
                table: "asignacion_turno_sesiones");

            migrationBuilder.CreateIndex(
                name: "ix_asignacion_turno_sesiones_asignacion_turno_id",
                table: "asignacion_turno_sesiones",
                column: "asignacion_turno_id");
        }
    }
}
