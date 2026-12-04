using Microsoft.EntityFrameworkCore.Migrations;
using Visal.Infrastructure.Persistence.Etl;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Capa 8 Ola 2 (doc 3 seccion 12; A1 y A5 de nivel4): solo DATOS, sin cambios de esquema. Por tenant existente:
    /// 2 formatos TRIAJE, SET v1 y ESI v1 (General, Borrador, EsSeed) y la UrgenciasPolicy del tenant (Borrador,
    /// produccion apagada). Idempotente. Down borra solo lo sembrado que nadie toco.
    /// </summary>
    public partial class SeedProtocolosTriajeNoAprobados : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SeedProtocolosTriaje.Script);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SeedProtocolosTriaje.ScriptDown);
        }
    }
}
