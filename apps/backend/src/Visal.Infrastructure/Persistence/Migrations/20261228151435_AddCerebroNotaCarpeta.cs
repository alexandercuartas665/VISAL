using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCerebroNotaCarpeta : Migration
    {
        /// <summary>
        /// Recupera la carpeta de las notas ya importadas: su ruta en el ZIP quedo en importado_de. Quita el nombre del
        /// archivo y la carpeta que envolvia todo el vault (primer segmento, si es el mismo en todas las del cerebro).
        /// </summary>
        public const string RellenarCarpetasSql = """
            WITH raiz AS (
                SELECT cerebro_id, min(split_part(importado_de, '/', 1)) AS nombre
                FROM cerebro_notas
                WHERE importado_de IS NOT NULL AND importado_de <> 'plantilla' AND length(importado_de) < 400
                GROUP BY cerebro_id
                HAVING count(DISTINCT split_part(importado_de, '/', 1)) = 1
            ), calculada AS (
                SELECT n.id, translate(regexp_replace(
                    CASE WHEN r.nombre IS NOT NULL THEN substr(n.importado_de, length(r.nombre) + 2) ELSE n.importado_de END,
                    '/?[^/]*$', ''), '[]|#^:*?"<>', '-----------') AS carpeta
                FROM cerebro_notas n
                LEFT JOIN raiz r ON r.cerebro_id = n.cerebro_id
                WHERE n.carpeta IS NULL AND strpos(n.importado_de, '/') > 0 AND length(n.importado_de) < 400
            )
            UPDATE cerebro_notas n SET carpeta = c.carpeta
            FROM calculada c
            WHERE c.id = n.id AND c.carpeta <> '' AND length(c.carpeta) <= 300;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "carpeta",
                table: "cerebro_notas",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.Sql(RellenarCarpetasSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "carpeta",
                table: "cerebro_notas");
        }
    }
}
