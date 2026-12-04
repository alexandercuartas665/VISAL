namespace Visal.Infrastructure.Persistence.Etl;

/// <summary>
/// SQL idempotente de la Capa 8 Ola 1 (doc 3 seccion 7.1): siembra los 7 <c>CodigoActivacionTipo</c> de fabrica en
/// cada tenant existente (Azul, Ictus, Iam, Sepsis, Trauma, Obstetrico, Desastre; Desastre con RequiereEpisodio =
/// false), todos EsSeed = true y Activo = true, sin color (neutro: el tenant lo elige en /config/urgencias). Solo
/// inserta los codigos que el tenant no tiene: volver a correrlo no duplica. Lo ejecuta la migracion
/// <c>AddUrgenciasDominio</c> y los tests de integracion. Los tenants nuevos se siembran en la Ola 2 (P2, fila IMP).
/// </summary>
public static class SeedCodigoActivacionTipos
{
    /// <summary>Un solo tenant (onboarding, IMP-90): mismo SQL que <see cref="Script"/> con el universo de tenants acotado.</summary>
    public static string ScriptPara(Guid tenantId) =>
        Script.Replace("FROM tenants t", $"FROM (SELECT id FROM tenants WHERE id = '{tenantId:D}') t", StringComparison.Ordinal);

    public const string Script = """
INSERT INTO codigo_activacion_tipos (id, tenant_id, codigo, nombre, color, activo, es_seed, requiere_episodio, orden, created_at)
SELECT gen_random_uuid(), t.id, s.codigo, s.nombre, NULL, true, true, s.requiere_episodio, s.orden, now()
FROM tenants t
CROSS JOIN (VALUES
    ('Azul',       'Codigo azul (paro cardiorrespiratorio)',      true,  1),
    ('Ictus',      'Codigo ictus (ataque cerebrovascular)',       true,  2),
    ('Iam',        'Codigo IAM (infarto agudo de miocardio)',     true,  3),
    ('Sepsis',     'Codigo sepsis',                               true,  4),
    ('Trauma',     'Codigo trauma',                               true,  5),
    ('Obstetrico', 'Codigo obstetrico',                           true,  6),
    ('Desastre',   'Codigo desastre (multiples victimas)',        false, 7)
) AS s(codigo, nombre, requiere_episodio, orden)
WHERE NOT EXISTS (SELECT 1 FROM codigo_activacion_tipos c WHERE c.tenant_id = t.id AND c.codigo = s.codigo);
""";
}
