using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LinkIngresoReferenciaYContratoEvento : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "contrato_aseguradora_id",
                table: "paciente_referencias",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "referencia_id",
                table: "paciente_ingresos_pad",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_paciente_ingresos_pad_referencia_id",
                table: "paciente_ingresos_pad",
                column: "referencia_id");

            migrationBuilder.AddForeignKey(
                name: "fk_paciente_ingresos_pad_paciente_referencias_referencia_id",
                table: "paciente_ingresos_pad",
                column: "referencia_id",
                principalTable: "paciente_referencias",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            // Enlace de los ingresos YA existentes a su referencia (mismo paciente y tenant): la
            // referencia con la Fecha Comentan mas reciente que no sea posterior a la fecha efectiva
            // del ingreso (Fecha Ingreso o, si no tiene, la de registro en hora Colombia); si ninguna
            // cumple, la referencia mas antigua del paciente. Con 1 referencia + 1 ingreso (el caso de
            // la copia automatica de IMP-81) quedan enlazados entre si.
            migrationBuilder.Sql("""
                UPDATE paciente_ingresos_pad i
                SET referencia_id = COALESCE(
                    (SELECT r.id FROM paciente_referencias r
                      WHERE r.paciente_id = i.paciente_id AND r.tenant_id = i.tenant_id
                        AND r.fecha_comentan IS NOT NULL
                        AND (r.fecha_comentan AT TIME ZONE 'America/Bogota')::date
                            <= COALESCE(i.fecha_ingreso, (i.created_at AT TIME ZONE 'America/Bogota')::date)
                      ORDER BY r.fecha_comentan DESC, r.created_at DESC LIMIT 1),
                    (SELECT r.id FROM paciente_referencias r
                      WHERE r.paciente_id = i.paciente_id AND r.tenant_id = i.tenant_id
                      ORDER BY r.fecha_comentan ASC NULLS LAST, r.created_at ASC LIMIT 1))
                WHERE i.referencia_id IS NULL;
                """);

            // Contrato del evento para las referencias existentes: la aseguradora actual del paciente
            // (la referencia que hay hoy salio de la copia de su ficha). Solo pacientes con UNA referencia;
            // con varias no se adivina cual contrato tenia cada una.
            migrationBuilder.Sql("""
                UPDATE paciente_referencias r
                SET contrato_aseguradora_id = p.aseguradora_id
                FROM pacientes p
                WHERE p.id = r.paciente_id AND r.contrato_aseguradora_id IS NULL AND p.aseguradora_id IS NOT NULL
                  AND (SELECT count(*) FROM paciente_referencias r2 WHERE r2.paciente_id = r.paciente_id) = 1;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_paciente_ingresos_pad_paciente_referencias_referencia_id",
                table: "paciente_ingresos_pad");

            migrationBuilder.DropIndex(
                name: "ix_paciente_ingresos_pad_referencia_id",
                table: "paciente_ingresos_pad");

            migrationBuilder.DropColumn(
                name: "contrato_aseguradora_id",
                table: "paciente_referencias");

            migrationBuilder.DropColumn(
                name: "referencia_id",
                table: "paciente_ingresos_pad");
        }
    }
}
