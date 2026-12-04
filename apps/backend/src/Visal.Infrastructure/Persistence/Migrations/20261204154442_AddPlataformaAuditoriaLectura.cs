using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddPlataformaAuditoriaLectura : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Capa 20 Ola 1 (doc 3 seccion 1): tabla append-only particionada por mes sobre ocurrido_en.
            // EF no la crea (ExcludeFromMigrations); PK compuesta porque la clave de particion debe estar en la PK.
            migrationBuilder.Sql(@"
CREATE TABLE audit_lecturas_hc (
    id uuid NOT NULL,
    tenant_id uuid NOT NULL,
    usuario_id uuid NOT NULL,
    profesional_id uuid NULL,
    paciente_id uuid NOT NULL,
    episodio_id uuid NULL,
    objeto_tipo integer NOT NULL,
    objeto_id uuid NOT NULL,
    objeto_numero character varying(60) NULL,
    accion integer NOT NULL,
    finalidad integer NOT NULL,
    pantalla character varying(200) NOT NULL,
    tenia_relacion_asistencial boolean NOT NULL,
    acceso_emergencia_id uuid NULL,
    justificacion character varying(2000) NULL,
    sesion_id character varying(100) NULL,
    correlation_id character varying(100) NULL,
    ip_address character varying(64) NULL,
    ocurrido_en timestamp with time zone NOT NULL,
    filas_exportadas integer NULL,
    detalle_json jsonb NULL,
    created_at timestamp with time zone NOT NULL,
    created_by uuid NULL,
    updated_at timestamp with time zone NULL,
    updated_by uuid NULL,
    CONSTRAINT pk_audit_lecturas_hc PRIMARY KEY (id, ocurrido_en)
) PARTITION BY RANGE (ocurrido_en);

CREATE TABLE audit_lecturas_hc_default PARTITION OF audit_lecturas_hc DEFAULT;

CREATE INDEX ix_audit_lecturas_hc_tenant_paciente ON audit_lecturas_hc (tenant_id, paciente_id, ocurrido_en DESC);
CREATE INDEX ix_audit_lecturas_hc_tenant_usuario ON audit_lecturas_hc (tenant_id, usuario_id, ocurrido_en DESC);
CREATE INDEX ix_audit_lecturas_hc_sin_relacion ON audit_lecturas_hc (tenant_id, ocurrido_en DESC) WHERE tenia_relacion_asistencial = false;
CREATE INDEX ix_audit_lecturas_hc_acceso_emergencia ON audit_lecturas_hc (tenant_id, acceso_emergencia_id) WHERE acceso_emergencia_id IS NOT NULL;
");

            // Particiones del mes actual y del siguiente (segun la fecha en que corre la migracion). Las de los meses
            // siguientes las crea el worker de mantenimiento de la plataforma (doc 4 paso 6, ola posterior).
            migrationBuilder.Sql(@"
DO $$
DECLARE
    m date;
    i int;
BEGIN
    FOR i IN 0..1 LOOP
        m := (date_trunc('month', now() AT TIME ZONE 'UTC') + make_interval(months => i))::date;
        EXECUTE format(
            'CREATE TABLE IF NOT EXISTS %I PARTITION OF audit_lecturas_hc FOR VALUES FROM (%L) TO (%L)',
            'audit_lecturas_hc_' || to_char(m, 'YYYY_MM'),
            (m::timestamp AT TIME ZONE 'UTC'),
            ((m + interval '1 month')::timestamp AT TIME ZONE 'UTC'));
    END LOOP;
END $$;
");

            migrationBuilder.CreateTable(
                name: "politicas_acceso_clinico",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    habilitado_produccion = table.Column<bool>(type: "boolean", nullable: false),
                    auditar_lectura_habilitada = table.Column<bool>(type: "boolean", nullable: false),
                    auditar_busquedas_paciente = table.Column<bool>(type: "boolean", nullable: false),
                    retencion_audit_lectura_meses = table.Column<int>(type: "integer", nullable: false),
                    alertar_lecturas_no_asignadas_por_usuario_dia = table.Column<int>(type: "integer", nullable: false),
                    exigir_relacion_asistencial = table.Column<bool>(type: "boolean", nullable: false),
                    break_the_glass_habilitado = table.Column<bool>(type: "boolean", nullable: false),
                    break_the_glass_duracion_min = table.Column<int>(type: "integer", nullable: false),
                    break_the_glass_justificacion_min_chars = table.Column<int>(type: "integer", nullable: false),
                    break_the_glass_revision_max_horas = table.Column<int>(type: "integer", nullable: false),
                    break_the_glass_notificar_owner_email = table.Column<bool>(type: "boolean", nullable: false),
                    mfa_obligatoria_owner_admin = table.Column<bool>(type: "boolean", nullable: false),
                    mfa_obligatoria_permisos_csv = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    mfa_gracia_dias = table.Column<int>(type: "integer", nullable: false),
                    mfa_recordar_dispositivo_dias = table.Column<bool>(type: "boolean", nullable: false),
                    sesion_max_horas = table.Column<int>(type: "integer", nullable: false),
                    sesion_inactividad_min = table.Column<int>(type: "integer", nullable: false),
                    sesiones_concurrentes_max = table.Column<int>(type: "integer", nullable: false),
                    login_intentos_max = table.Column<int>(type: "integer", nullable: false),
                    login_bloqueo_min = table.Column<int>(type: "integer", nullable: false),
                    cerrar_sesiones_al_cambiar_rol = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_politicas_acceso_clinico", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "ix_politicas_acceso_clinico_tenant_id",
                table: "politicas_acceso_clinico",
                column: "tenant_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "politicas_acceso_clinico");

            // Borra el padre y todas sus particiones.
            migrationBuilder.Sql("DROP TABLE IF EXISTS audit_lecturas_hc CASCADE;");
        }
    }
}
