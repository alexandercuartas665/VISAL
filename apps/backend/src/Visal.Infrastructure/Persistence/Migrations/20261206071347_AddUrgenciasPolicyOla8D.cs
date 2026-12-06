using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddUrgenciasPolicyOla8D : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "codigos_whatsapp_destinatarios_json",
                table: "urgencias_policies",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "reserva_trauma_min",
                table: "urgencias_policies",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_calidad_id",
                table: "urgencias_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_psiquiatria_id",
                table: "urgencias_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "rol_trabajo_social_id",
                table: "urgencias_policies",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "saturacion_checklist_json",
                table: "urgencias_policies",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_policies_rol_calidad_id",
                table: "urgencias_policies",
                column: "rol_calidad_id");

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_policies_rol_psiquiatria_id",
                table: "urgencias_policies",
                column: "rol_psiquiatria_id");

            migrationBuilder.CreateIndex(
                name: "ix_urgencias_policies_rol_trabajo_social_id",
                table: "urgencias_policies",
                column: "rol_trabajo_social_id");

            migrationBuilder.AddForeignKey(
                name: "fk_urgencias_policies_roles_rol_calidad_id",
                table: "urgencias_policies",
                column: "rol_calidad_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_urgencias_policies_roles_rol_psiquiatria_id",
                table: "urgencias_policies",
                column: "rol_psiquiatria_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_urgencias_policies_roles_rol_trabajo_social_id",
                table: "urgencias_policies",
                column: "rol_trabajo_social_id",
                principalTable: "roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_urgencias_policies_roles_rol_calidad_id",
                table: "urgencias_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_urgencias_policies_roles_rol_psiquiatria_id",
                table: "urgencias_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_urgencias_policies_roles_rol_trabajo_social_id",
                table: "urgencias_policies");

            migrationBuilder.DropIndex(
                name: "ix_urgencias_policies_rol_calidad_id",
                table: "urgencias_policies");

            migrationBuilder.DropIndex(
                name: "ix_urgencias_policies_rol_psiquiatria_id",
                table: "urgencias_policies");

            migrationBuilder.DropIndex(
                name: "ix_urgencias_policies_rol_trabajo_social_id",
                table: "urgencias_policies");

            migrationBuilder.DropColumn(
                name: "codigos_whatsapp_destinatarios_json",
                table: "urgencias_policies");

            migrationBuilder.DropColumn(
                name: "reserva_trauma_min",
                table: "urgencias_policies");

            migrationBuilder.DropColumn(
                name: "rol_calidad_id",
                table: "urgencias_policies");

            migrationBuilder.DropColumn(
                name: "rol_psiquiatria_id",
                table: "urgencias_policies");

            migrationBuilder.DropColumn(
                name: "rol_trabajo_social_id",
                table: "urgencias_policies");

            migrationBuilder.DropColumn(
                name: "saturacion_checklist_json",
                table: "urgencias_policies");
        }
    }
}
