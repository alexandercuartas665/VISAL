using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEpisodioIdAHistoriaNotaAsignacion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "episodio_id",
                table: "notas_medicas",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "episodio_id",
                table: "historias_clinicas",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "episodio_id",
                table: "asignaciones",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_notas_medicas_episodio_id",
                table: "notas_medicas",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_notas_medicas_tenant_id_episodio_id",
                table: "notas_medicas",
                columns: new[] { "tenant_id", "episodio_id" });

            migrationBuilder.CreateIndex(
                name: "ix_historias_clinicas_episodio_id",
                table: "historias_clinicas",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_historias_clinicas_tenant_id_episodio_id",
                table: "historias_clinicas",
                columns: new[] { "tenant_id", "episodio_id" });

            migrationBuilder.CreateIndex(
                name: "ix_asignaciones_episodio_id",
                table: "asignaciones",
                column: "episodio_id");

            migrationBuilder.CreateIndex(
                name: "ix_asignaciones_tenant_id_episodio_id",
                table: "asignaciones",
                columns: new[] { "tenant_id", "episodio_id" },
                unique: true,
                filter: "episodio_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_asignaciones_episodios_episodio_id",
                table: "asignaciones",
                column: "episodio_id",
                principalTable: "episodios",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_historias_clinicas_episodios_episodio_id",
                table: "historias_clinicas",
                column: "episodio_id",
                principalTable: "episodios",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_notas_medicas_episodios_episodio_id",
                table: "notas_medicas",
                column: "episodio_id",
                principalTable: "episodios",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_asignaciones_episodios_episodio_id",
                table: "asignaciones");

            migrationBuilder.DropForeignKey(
                name: "fk_historias_clinicas_episodios_episodio_id",
                table: "historias_clinicas");

            migrationBuilder.DropForeignKey(
                name: "fk_notas_medicas_episodios_episodio_id",
                table: "notas_medicas");

            migrationBuilder.DropIndex(
                name: "ix_notas_medicas_episodio_id",
                table: "notas_medicas");

            migrationBuilder.DropIndex(
                name: "ix_notas_medicas_tenant_id_episodio_id",
                table: "notas_medicas");

            migrationBuilder.DropIndex(
                name: "ix_historias_clinicas_episodio_id",
                table: "historias_clinicas");

            migrationBuilder.DropIndex(
                name: "ix_historias_clinicas_tenant_id_episodio_id",
                table: "historias_clinicas");

            migrationBuilder.DropIndex(
                name: "ix_asignaciones_episodio_id",
                table: "asignaciones");

            migrationBuilder.DropIndex(
                name: "ix_asignaciones_tenant_id_episodio_id",
                table: "asignaciones");

            migrationBuilder.DropColumn(
                name: "episodio_id",
                table: "notas_medicas");

            migrationBuilder.DropColumn(
                name: "episodio_id",
                table: "historias_clinicas");

            migrationBuilder.DropColumn(
                name: "episodio_id",
                table: "asignaciones");
        }
    }
}
