using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Capa 9 Ola 2, decisiones 5 y 6: cuatro plazos por sede (las filas existentes toman el valor por defecto) y la
    /// aprobacion de cada formato clinico.
    /// </summary>
    public partial class AddHospitalizacionPolicyPlazos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "caida_reciente_horas",
                table: "hospitalizacion_policies",
                type: "integer",
                nullable: false,
                defaultValue: 24);

            migrationBuilder.AddColumn<int>(
                name: "fallecimiento_tardio_horas",
                table: "hospitalizacion_policies",
                type: "integer",
                nullable: false,
                defaultValue: 6);

            migrationBuilder.AddColumn<string>(
                name: "formatos_aprobados_json",
                table: "hospitalizacion_policies",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "reserva_cohorte_horas",
                table: "hospitalizacion_policies",
                type: "integer",
                nullable: false,
                defaultValue: 4);

            migrationBuilder.AddColumn<int>(
                name: "traslado_sin_recibir_min",
                table: "hospitalizacion_policies",
                type: "integer",
                nullable: false,
                defaultValue: 60);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "caida_reciente_horas",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "fallecimiento_tardio_horas",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "formatos_aprobados_json",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "reserva_cohorte_horas",
                table: "hospitalizacion_policies");

            migrationBuilder.DropColumn(
                name: "traslado_sin_recibir_min",
                table: "hospitalizacion_policies");
        }
    }
}
