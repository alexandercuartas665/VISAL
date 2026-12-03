using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPacienteReferenciasIngresosPad : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "paciente_ingresos_pad",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    paciente_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ingreso = table.Column<bool>(type: "boolean", nullable: true),
                    motivo_no_ingreso = table.Column<string>(type: "text", nullable: true),
                    fecha_ingreso = table.Column<DateOnly>(type: "date", nullable: true),
                    fecha_egreso = table.Column<DateOnly>(type: "date", nullable: true),
                    dias_estancia = table.Column<int>(type: "integer", nullable: true),
                    op_ingreso_dias = table.Column<int>(type: "integer", nullable: true),
                    motivo_ingreso_id = table.Column<Guid>(type: "uuid", nullable: true),
                    usuario_ingreso_id = table.Column<Guid>(type: "uuid", nullable: true),
                    usuario_ingreso_nombre = table.Column<string>(type: "text", nullable: true),
                    condicion = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_paciente_ingresos_pad", x => x.id);
                    table.ForeignKey(
                        name: "fk_paciente_ingresos_pad_pacientes_paciente_id",
                        column: x => x.paciente_id,
                        principalTable: "pacientes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "paciente_referencias",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    paciente_id = table.Column<Guid>(type: "uuid", nullable: false),
                    ips_comenta_id = table.Column<Guid>(type: "uuid", nullable: true),
                    codigo_aceptacion = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                    fecha_comentan = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    fecha_respuesta = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sla_minutos = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_paciente_referencias", x => x.id);
                    table.ForeignKey(
                        name: "fk_paciente_referencias_pacientes_paciente_id",
                        column: x => x.paciente_id,
                        principalTable: "pacientes",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_paciente_ingresos_pad_paciente_id",
                table: "paciente_ingresos_pad",
                column: "paciente_id");

            migrationBuilder.CreateIndex(
                name: "ix_paciente_ingresos_pad_tenant_id_fecha_ingreso",
                table: "paciente_ingresos_pad",
                columns: new[] { "tenant_id", "fecha_ingreso" });

            migrationBuilder.CreateIndex(
                name: "ix_paciente_ingresos_pad_tenant_id_paciente_id",
                table: "paciente_ingresos_pad",
                columns: new[] { "tenant_id", "paciente_id" });

            migrationBuilder.CreateIndex(
                name: "ix_paciente_referencias_paciente_id",
                table: "paciente_referencias",
                column: "paciente_id");

            migrationBuilder.CreateIndex(
                name: "ix_paciente_referencias_tenant_id_fecha_comentan",
                table: "paciente_referencias",
                columns: new[] { "tenant_id", "fecha_comentan" });

            migrationBuilder.CreateIndex(
                name: "ix_paciente_referencias_tenant_id_paciente_id",
                table: "paciente_referencias",
                columns: new[] { "tenant_id", "paciente_id" });

            // IMP-81: siembra 1 referencia y 1 ingreso por paciente desde los campos actuales
            // (que quedan como copia del registro vigente). Solo pacientes con algun dato.
            // Ingreso SI/NO y motivo de no ingreso van en el INGRESO (decision del usuario 2026-12-02).
            migrationBuilder.Sql(@"
INSERT INTO paciente_referencias (id, paciente_id, ips_comenta_id, codigo_aceptacion, fecha_comentan, fecha_respuesta,
    sla_minutos, created_at, created_by, tenant_id)
SELECT gen_random_uuid(), p.id, p.ips_comenta_id, NULLIF(btrim(p.codigo_aceptacion), ''), p.fecha_comentan, p.fecha_atencion,
    p.sla_ingreso_minutos, now(), NULL, p.tenant_id
FROM pacientes p
WHERE p.ips_comenta_id IS NOT NULL OR NULLIF(btrim(p.codigo_aceptacion), '') IS NOT NULL OR p.fecha_comentan IS NOT NULL
   OR p.fecha_atencion IS NOT NULL;

INSERT INTO paciente_ingresos_pad (id, paciente_id, ingreso, motivo_no_ingreso, fecha_ingreso, fecha_egreso, dias_estancia,
    op_ingreso_dias, motivo_ingreso_id, usuario_ingreso_id, usuario_ingreso_nombre, condicion, created_at, created_by, tenant_id)
SELECT gen_random_uuid(), p.id, p.ingreso, NULLIF(btrim(p.motivo_no_ingreso), ''), p.fecha_ingreso_pad, p.fecha_egreso_pad,
    CASE WHEN p.fecha_ingreso_pad IS NOT NULL AND p.fecha_egreso_pad IS NOT NULL AND p.fecha_egreso_pad >= p.fecha_ingreso_pad
         THEN (p.fecha_egreso_pad - p.fecha_ingreso_pad) + 1 ELSE NULL END,
    p.op_ingreso_dias, p.motivo_ingreso_id, p.usuario_ingreso_id, p.usuario_ingreso_nombre, NULLIF(btrim(p.condicion), ''),
    now(), NULL, p.tenant_id
FROM pacientes p
WHERE p.ingreso IS NOT NULL OR NULLIF(btrim(p.motivo_no_ingreso), '') IS NOT NULL
   OR p.fecha_ingreso_pad IS NOT NULL OR p.fecha_egreso_pad IS NOT NULL OR p.op_ingreso_dias IS NOT NULL
   OR p.motivo_ingreso_id IS NOT NULL OR p.usuario_ingreso_id IS NOT NULL OR NULLIF(btrim(p.condicion), '') IS NOT NULL;
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "paciente_ingresos_pad");

            migrationBuilder.DropTable(
                name: "paciente_referencias");
        }
    }
}
