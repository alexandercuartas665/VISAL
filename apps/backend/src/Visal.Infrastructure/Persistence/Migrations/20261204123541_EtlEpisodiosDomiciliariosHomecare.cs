using Microsoft.EntityFrameworkCore.Migrations;
using Visal.Infrastructure.Persistence.Etl;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Migracion de datos de la Fase 8.1 Ola 3 parte B (D9, D10, D14 confirmada por el usuario 2026-12-04, D15):
    /// un episodio Domiciliario por cada Asignacion con sede resoluble, enlace de asignaciones, HC y notas, y
    /// sincronizacion de consecutivos. El SQL vive en <see cref="EtlEpisodiosHomecare"/> (probado con
    /// Testcontainers) y es idempotente: solo toca filas sin episodio_id. Fecha de corte: hoy en Bogota.
    /// </summary>
    public partial class EtlEpisodiosDomiciliariosHomecare : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(EtlEpisodiosHomecare.Script());
        }

        /// <summary>
        /// Sin reverso de datos: nunca se borra fisicamente (los episodios quedan). Revertir el esquema con
        /// AddEpisodioIdAHistoriaNotaAsignacion quita los enlaces.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
