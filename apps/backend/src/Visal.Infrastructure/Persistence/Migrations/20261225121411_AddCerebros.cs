using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Visal.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCerebros : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "cerebro_categorias",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    nombre = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    color = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    orden = table.Column<int>(type: "integer", nullable: false),
                    archivado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archivado_por = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cerebro_categorias", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cerebro_plantillas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    nombre = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    descripcion = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    categoria_nombre = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    categoria_color = table.Column<string>(type: "character varying(9)", maxLength: 9, nullable: true),
                    bloqueado = table.Column<bool>(type: "boolean", nullable: false),
                    destino_modo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    destino_ids_json = table.Column<string>(type: "text", nullable: true),
                    version_publicada = table.Column<int>(type: "integer", nullable: false),
                    publicada_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archivada = table.Column<bool>(type: "boolean", nullable: false),
                    es_guia_mcp = table.Column<bool>(type: "boolean", nullable: false),
                    tema_guia = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cerebro_plantillas", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "cerebros",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    nombre = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    descripcion = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                    categoria_id = table.Column<Guid>(type: "uuid", nullable: true),
                    creado_por_nombre = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    plantilla_origen_id = table.Column<Guid>(type: "uuid", nullable: true),
                    bloqueado = table.Column<bool>(type: "boolean", nullable: false),
                    version_plantilla = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    archivado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archivado_por = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cerebros", x => x.id);
                    table.ForeignKey(
                        name: "fk_cerebros_cerebro_categorias_categoria_id",
                        column: x => x.categoria_id,
                        principalTable: "cerebro_categorias",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "cerebro_plantilla_notas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    plantilla_id = table.Column<Guid>(type: "uuid", nullable: false),
                    titulo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    titulo_clave = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    cuerpo = table.Column<string>(type: "text", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cerebro_plantilla_notas", x => x.id);
                    table.ForeignKey(
                        name: "fk_cerebro_plantilla_notas_cerebro_plantillas_plantilla_id",
                        column: x => x.plantilla_id,
                        principalTable: "cerebro_plantillas",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "ai_agent_cerebros",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    agent_id = table.Column<Guid>(type: "uuid", nullable: false),
                    cerebro_id = table.Column<Guid>(type: "uuid", nullable: false),
                    modo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false, defaultValue: "contexto"),
                    max_tokens_contexto = table.Column<int>(type: "integer", nullable: false, defaultValue: 6000),
                    orden = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ai_agent_cerebros", x => x.id);
                    table.ForeignKey(
                        name: "fk_ai_agent_cerebros_ai_agents_agent_id",
                        column: x => x.agent_id,
                        principalTable: "ai_agents",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_ai_agent_cerebros_cerebros_cerebro_id",
                        column: x => x.cerebro_id,
                        principalTable: "cerebros",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "cerebro_adjuntos",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cerebro_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nombre = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    tipo_mime = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    tamano = table.Column<long>(type: "bigint", nullable: false),
                    contenido = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cerebro_adjuntos", x => x.id);
                    table.ForeignKey(
                        name: "fk_cerebro_adjuntos_cerebros_cerebro_id",
                        column: x => x.cerebro_id,
                        principalTable: "cerebros",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cerebro_notas",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cerebro_id = table.Column<Guid>(type: "uuid", nullable: false),
                    titulo = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    titulo_clave = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    cuerpo = table.Column<string>(type: "text", nullable: false),
                    autor_usuario_id = table.Column<Guid>(type: "uuid", nullable: true),
                    autor_nombre = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    actualizado_por_nombre = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                    importado_de = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    archivado_en = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    archivado_por = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cerebro_notas", x => x.id);
                    table.ForeignKey(
                        name: "fk_cerebro_notas_cerebros_cerebro_id",
                        column: x => x.cerebro_id,
                        principalTable: "cerebros",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "cerebro_nota_enlaces",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    cerebro_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nota_origen_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tipo_destino = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    clave_destino = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    etiqueta = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: true),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    updated_by = table.Column<Guid>(type: "uuid", nullable: true),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_cerebro_nota_enlaces", x => x.id);
                    table.ForeignKey(
                        name: "fk_cerebro_nota_enlaces_cerebro_notas_nota_origen_id",
                        column: x => x.nota_origen_id,
                        principalTable: "cerebro_notas",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_ai_agent_cerebros_cerebro_id",
                table: "ai_agent_cerebros",
                column: "cerebro_id");

            migrationBuilder.CreateIndex(
                name: "ix_ai_agent_cerebros_tenant_id_agent_id_orden",
                table: "ai_agent_cerebros",
                columns: new[] { "tenant_id", "agent_id", "orden" });

            migrationBuilder.CreateIndex(
                name: "ux_ai_agent_cerebros_agente_cerebro",
                table: "ai_agent_cerebros",
                columns: new[] { "agent_id", "cerebro_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cerebro_adjuntos_tenant_id",
                table: "cerebro_adjuntos",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "ux_cerebro_adjuntos_nombre",
                table: "cerebro_adjuntos",
                columns: new[] { "cerebro_id", "nombre" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_cerebro_categorias_nombre",
                table: "cerebro_categorias",
                columns: new[] { "tenant_id", "nombre" },
                unique: true,
                filter: "archivado_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_cerebro_nota_enlaces_cerebro_id_tipo_destino_clave_destino",
                table: "cerebro_nota_enlaces",
                columns: new[] { "cerebro_id", "tipo_destino", "clave_destino" });

            migrationBuilder.CreateIndex(
                name: "ix_cerebro_nota_enlaces_nota_origen_id",
                table: "cerebro_nota_enlaces",
                column: "nota_origen_id");

            migrationBuilder.CreateIndex(
                name: "ix_cerebro_notas_tenant_id_cerebro_id",
                table: "cerebro_notas",
                columns: new[] { "tenant_id", "cerebro_id" });

            migrationBuilder.CreateIndex(
                name: "ux_cerebro_notas_titulo",
                table: "cerebro_notas",
                columns: new[] { "cerebro_id", "titulo_clave" },
                unique: true,
                filter: "archivado_en IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_cerebro_plantilla_notas_titulo",
                table: "cerebro_plantilla_notas",
                columns: new[] { "plantilla_id", "titulo_clave" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_cerebros_categoria_id",
                table: "cerebros",
                column: "categoria_id");

            migrationBuilder.CreateIndex(
                name: "ix_cerebros_tenant_id_plantilla_origen_id",
                table: "cerebros",
                columns: new[] { "tenant_id", "plantilla_origen_id" });

            migrationBuilder.CreateIndex(
                name: "ux_cerebros_slug",
                table: "cerebros",
                columns: new[] { "tenant_id", "slug" },
                unique: true,
                filter: "archivado_en IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ai_agent_cerebros");

            migrationBuilder.DropTable(
                name: "cerebro_adjuntos");

            migrationBuilder.DropTable(
                name: "cerebro_nota_enlaces");

            migrationBuilder.DropTable(
                name: "cerebro_plantilla_notas");

            migrationBuilder.DropTable(
                name: "cerebro_notas");

            migrationBuilder.DropTable(
                name: "cerebro_plantillas");

            migrationBuilder.DropTable(
                name: "cerebros");

            migrationBuilder.DropTable(
                name: "cerebro_categorias");
        }
    }
}
