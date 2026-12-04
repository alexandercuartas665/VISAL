using Microsoft.EntityFrameworkCore.Migrations;
using Visal.Infrastructure.Persistence.Etl;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Migracion de datos de la Fase 8.1 Ola 4 (doc 5): crea el Location raiz de nivel Sede de cada sucursal
    /// activa que no lo tiene. El SQL vive en <see cref="SeedLocationsSede"/> (probado con Testcontainers) y es
    /// idempotente. Las sucursales que se creen despues obtienen su sede con ILocationService.AsegurarSedeAsync.
    /// </summary>
    public partial class SeedLocationSedeDesdeSucursal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(SeedLocationsSede.Script);
        }

        /// <summary>Sin reverso de datos: nunca se borra fisicamente (las sedes se desactivan desde la UI).</summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
