using Microsoft.EntityFrameworkCore.Migrations;
using Visal.Infrastructure.Persistence.Etl;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Capa 9 Ola 2 (doc 3 seccion 13): solo DATOS. Por tenant existente: formatos de plan de cuidados y epicrisis
    /// inactivos, politica en Borrador sin habilitar y lista de egreso v1 en Borrador. Idempotente. Down borra solo lo
    /// sembrado que nadie toco.
    /// </summary>
    public partial class SeedHospitalizacionFormulariosYPolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SeedHospitalizacion.Script);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SeedHospitalizacion.ScriptDown);
        }
    }
}
