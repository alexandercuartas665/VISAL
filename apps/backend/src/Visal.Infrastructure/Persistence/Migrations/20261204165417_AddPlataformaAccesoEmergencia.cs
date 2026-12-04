using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlataformaAccesoEmergencia : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "accesos_emergencia",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    usuario_id = table.Column<Guid>(type: "uuid", nullable: false),
                    profesional_id = table.Column<Guid>(type: "uuid", nullable: true),
                    paciente_id = table.Column<Guid>(type: "uuid", nullable: false),
                    episodio_id = table.Column<Guid>(type: "uuid", nullable: true),
                    motivo = table.Column<int>(type: "integer", nullable: false),
                    justificacion = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    solicitado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    vence_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    estado = table.Column<int>(type: "integer", nullable: false),
                    revocado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revocado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revocado_motivo = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    revisado_por_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    revisado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    revision = table.Column<int>(type: "integer", nullable: false),
                    revision_nota = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    revision_vence_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    lecturas_registradas = table.Column<int>(type: "integer", nullable: false),
                    alerta_id = table.Column<Guid>(type: "uuid", nullable: true),
                    ip_address = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_accesos_emergencia", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_accesos_emergencia_revision_pendiente",
                table: "accesos_emergencia",
                columns: new[] { "tenant_id", "revision", "revision_vence_en" },
                filter: "revision = 0");

            migrationBuilder.CreateIndex(
                name: "ix_accesos_emergencia_vencimiento",
                table: "accesos_emergencia",
                columns: new[] { "tenant_id", "estado", "vence_en" },
                filter: "estado = 0");

            migrationBuilder.CreateIndex(
                name: "ux_accesos_emergencia_activo",
                table: "accesos_emergencia",
                columns: new[] { "tenant_id", "usuario_id", "paciente_id" },
                unique: true,
                filter: "estado = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "accesos_emergencia");
        }
    }
}
