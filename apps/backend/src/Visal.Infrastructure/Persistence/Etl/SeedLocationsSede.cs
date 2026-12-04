namespace Visal.Infrastructure.Persistence.Etl;

/// <summary>
/// SQL idempotente de la Fase 8.1 Ola 4 (doc 5): crea el <c>Location</c> raiz de nivel Sede para cada
/// sucursal activa que aun no lo tiene (D2: <c>Location.SucursalId</c> UNIQUE parcial). Es el equivalente en
/// SQL de <c>ILocationService.AsegurarSedeAsync</c>: nombre = nombre de la sucursal; codigo = codigo de la
/// sucursal normalizado (mayusculas, sin espacios ni guiones) o NULL si queda vacio, si ya lo usa otra
/// location del tenant o si dos sucursales del tenant normalizan al mismo codigo. Estado Disponible (0),
/// nivel Sede (0). Lo ejecuta la migracion <c>SeedLocationSedeDesdeSucursal</c> y los tests de integracion.
/// Volver a correrlo no duplica: solo inserta sucursales sin location.
/// </summary>
public static class SeedLocationsSede
{
    public const string Script = """
INSERT INTO locations (id, tenant_id, parent_id, nivel, nombre, codigo, sucursal_id, estado, es_contingencia,
                       orden, activo, estado_desde, created_at)
SELECT gen_random_uuid(), x.tenant_id, NULL, 0, left(x.nombre, 200),
       CASE WHEN x.codigo IS NULL OR x.repetido > 1
                 OR EXISTS (SELECT 1 FROM locations l2 WHERE l2.tenant_id = x.tenant_id AND l2.codigo = x.codigo)
            THEN NULL ELSE x.codigo END,
       x.id, 0, false, 0, true, now(), now()
FROM (
    SELECT s.id, s.tenant_id, s.nombre,
           NULLIF(upper(regexp_replace(COALESCE(s.codigo, ''), '[\s-]', '', 'g')), '') AS codigo,
           count(*) OVER (PARTITION BY s.tenant_id,
                          NULLIF(upper(regexp_replace(COALESCE(s.codigo, ''), '[\s-]', '', 'g')), '')) AS repetido
    FROM sucursales s
    WHERE s.activo
) x
WHERE NOT EXISTS (SELECT 1 FROM locations l WHERE l.tenant_id = x.tenant_id AND l.sucursal_id = x.id);
""";
}
