namespace Visal.Infrastructure.Persistence.Etl;

/// <summary>
/// SQL idempotente del ETL homecare de la Fase 8.1 Ola 3 (doc 5, decisiones D9, D10, D14, D15): un episodio
/// Domiciliario por cada Asignacion sin episodio, enlace de Asignacion, HC (via sesiones) y notas (via turno o
/// HC), y sincronizacion de <c>consecutivos</c>. Lo ejecuta la migracion de datos
/// <c>EtlEpisodiosDomiciliariosHomecare</c> y los tests de integracion. Los enteros son los valores de los
/// enums (D7): EpisodioTipo.Domiciliario=0; EpisodioEstado Planned=0, InProgress=3, Finished=5;
/// EpisodioPrioridad.Electivo=0; EpisodioTipoIngreso.Domiciliario=5; EpisodioTipoEgreso.CierreContractual=7.
/// Volver a correrlo no duplica: solo toca asignaciones, HC y notas sin <c>episodio_id</c>.
/// </summary>
public static class EtlEpisodiosHomecare
{
    /// <summary>Fecha de corte por defecto: hoy en Bogota.</summary>
    public const string HoyBogota = "(now() AT TIME ZONE 'America/Bogota')::date";

    /// <param name="hoySql">Expresion SQL de tipo date para el corte (los tests pasan una fecha fija).</param>
    public static string Script(string hoySql = HoyBogota) => Plantilla.Replace("{hoy}", hoySql);

    private const string Plantilla = """
DROP TABLE IF EXISTS etl_asig_sede;

-- 0) sede de cada asignacion: por NOMBRE (sin distinguir mayusculas ni espacios de borde; si hay dos sucursales
--    con el mismo nombre gana la activa); si no hay match y el tenant tiene UNA sola sede activa, esa; si no, NULL.
CREATE TEMP TABLE etl_asig_sede AS
SELECT a.id AS asignacion_id, a.tenant_id,
       COALESCE(sn.id, su.id) AS sucursal_id,
       NULLIF(upper(regexp_replace(COALESCE(sn.codigo, su.codigo, ''), '[\s-]', '', 'g')), '') AS prefijo_sede
FROM asignaciones a
LEFT JOIN LATERAL (
    SELECT s.id, s.codigo FROM sucursales s
    WHERE s.tenant_id = a.tenant_id AND upper(btrim(s.nombre)) = upper(btrim(a.sucursal))
    ORDER BY s.activo DESC, s.id
    LIMIT 1
) sn ON true
LEFT JOIN LATERAL (
    SELECT s.id, s.codigo FROM sucursales s
    WHERE s.tenant_id = a.tenant_id AND s.activo
      AND (SELECT count(*) FROM sucursales s2 WHERE s2.tenant_id = a.tenant_id AND s2.activo) = 1
) su ON sn.id IS NULL
WHERE a.episodio_id IS NULL;

-- 1) un episodio Domiciliario por asignacion sin episodio (solo las que resolvieron sede con codigo).
--    El consecutivo continua desde consecutivos (corridas anteriores o episodios creados por la app).
INSERT INTO episodios (id, tenant_id, paciente_id, tipo, estado, prioridad, sucursal_id, fecha_inicio, fecha_fin,
                       tipo_ingreso, tipo_egreso, asignacion_id, numero, es_nn, datos_extra_json, activo, created_at)
SELECT gen_random_uuid(), a.tenant_id, a.paciente_id, 0,
       CASE WHEN a.fecha_final < {hoy} THEN 5
            WHEN a.fecha_inicio > {hoy} THEN 0
            ELSE 3 END,
       0, x.sucursal_id,
       (a.fecha_inicio::timestamp AT TIME ZONE 'America/Bogota'),
       CASE WHEN a.fecha_final < {hoy}
            THEN (GREATEST(a.fecha_final, a.fecha_inicio)::timestamp AT TIME ZONE 'America/Bogota') END,
       5,
       CASE WHEN a.fecha_final < {hoy} THEN 7 END,
       a.id,
       'DOM-' || x.prefijo_sede || '-' || to_char(a.fecha_inicio, 'YYYY') || '-' ||
         lpad((COALESCE(c.valor, 0) + row_number() OVER (
                 PARTITION BY a.tenant_id, x.prefijo_sede, to_char(a.fecha_inicio, 'YYYY')
                 ORDER BY a.fecha_inicio, a.created_at, a.id))::text, 5, '0'),
       false,
       jsonb_build_object('fechaFinContractual', a.fecha_final, 'loteId', a.lote_id,
                          'anomaliaFinAntesInicio', COALESCE(a.fecha_final < a.fecha_inicio, false)),
       true, now()
FROM asignaciones a
JOIN etl_asig_sede x ON x.asignacion_id = a.id AND x.sucursal_id IS NOT NULL AND x.prefijo_sede IS NOT NULL
LEFT JOIN consecutivos c ON c.tenant_id = a.tenant_id
     AND c.clave = 'episodio:DOM:' || x.prefijo_sede || ':' || to_char(a.fecha_inicio, 'YYYY')
WHERE a.episodio_id IS NULL
  AND NOT EXISTS (SELECT 1 FROM episodios e WHERE e.asignacion_id = a.id);

-- 2) enlazar asignacion
UPDATE asignaciones a SET episodio_id = e.id
FROM episodios e
WHERE e.asignacion_id = a.id AND e.tenant_id = a.tenant_id AND a.episodio_id IS NULL;

-- 3) HC via sesiones (asignacion_turno_sesion_hcs -> asignacion_turno_sesiones -> asignacion_turnos -> asignaciones)
UPDATE historias_clinicas hc SET episodio_id = a.episodio_id
FROM asignacion_turno_sesion_hcs sh
JOIN asignacion_turno_sesiones ss ON ss.id = sh.sesion_id
JOIN asignacion_turnos t ON t.id = ss.asignacion_turno_id
JOIN asignaciones a ON a.id = t.asignacion_id
WHERE hc.id = sh.historia_clinica_id AND hc.tenant_id = a.tenant_id
  AND hc.episodio_id IS NULL AND a.episodio_id IS NOT NULL;

-- 4) notas via turno (notas_medicas.asignacion_turno_id -> asignacion_turnos.asignacion_id)
UPDATE notas_medicas n SET episodio_id = a.episodio_id
FROM asignacion_turnos t
JOIN asignaciones a ON a.id = t.asignacion_id
WHERE n.asignacion_turno_id = t.id AND n.tenant_id = a.tenant_id
  AND n.episodio_id IS NULL AND a.episodio_id IS NOT NULL;

-- 4b) notas sin turno resoluble pero con HC ya enlazada: heredan hc.episodio_id
UPDATE notas_medicas n SET episodio_id = hc.episodio_id
FROM historias_clinicas hc
WHERE n.historia_clinica_id = hc.id AND n.tenant_id = hc.tenant_id
  AND n.episodio_id IS NULL AND hc.episodio_id IS NOT NULL;

-- 5) sincronizar consecutivos con el maximo generado por clave episodio:DOM:<SEDE>:<anio>
INSERT INTO consecutivos (tenant_id, clave, valor)
SELECT e.tenant_id,
       'episodio:DOM:' || split_part(e.numero, '-', 2) || ':' || split_part(e.numero, '-', 3),
       max(split_part(e.numero, '-', 4)::bigint)
FROM episodios e
WHERE e.tipo = 0 AND e.asignacion_id IS NOT NULL
GROUP BY e.tenant_id, split_part(e.numero, '-', 2), split_part(e.numero, '-', 3)
ON CONFLICT (tenant_id, clave) DO UPDATE SET valor = GREATEST(consecutivos.valor, EXCLUDED.valor);

DROP TABLE etl_asig_sede;
""";

    /// <summary>
    /// Reporte post-ETL (solo lectura, para la Consola SQL y el doc 6): una fila por metrica, por tenant.
    /// Huerfana de sede = <c>asignaciones.sucursal</c> sin match por nombre y el tenant no tiene exactamente
    /// una sede activa; sin codigo = la sede resuelta no tiene <c>codigo</c>.
    /// </summary>
    public const string Reporte = """
WITH sede AS (
    SELECT a.id, a.tenant_id,
           EXISTS (SELECT 1 FROM sucursales s WHERE s.tenant_id = a.tenant_id AND upper(btrim(s.nombre)) = upper(btrim(a.sucursal))) AS match_nombre,
           (SELECT count(*) FROM sucursales s WHERE s.tenant_id = a.tenant_id AND s.activo) AS sedes_activas
    FROM asignaciones a WHERE a.episodio_id IS NULL
)
SELECT tenant_id, 'a1 asignaciones sin episodio - huerfana de sede' AS metrica, count(*) AS cantidad
FROM sede WHERE NOT match_nombre AND sedes_activas <> 1 GROUP BY tenant_id
UNION ALL
SELECT tenant_id, 'a2 asignaciones sin episodio - otra causa (sede sin codigo, etc.)', count(*)
FROM sede WHERE match_nombre OR sedes_activas = 1 GROUP BY tenant_id
UNION ALL
SELECT tenant_id, 'b historias clinicas sin episodio', count(*) FROM historias_clinicas WHERE episodio_id IS NULL GROUP BY tenant_id
UNION ALL
SELECT tenant_id, 'c notas medicas sin episodio', count(*) FROM notas_medicas WHERE episodio_id IS NULL GROUP BY tenant_id
UNION ALL
SELECT tenant_id, 'd episodios domiciliarios ' || CASE estado WHEN 0 THEN 'Planned' WHEN 3 THEN 'InProgress' WHEN 5 THEN 'Finished' ELSE estado::text END, count(*)
FROM episodios WHERE tipo = 0 GROUP BY tenant_id, estado
UNION ALL
SELECT tenant_id, 'e anomalias fin antes de inicio', count(*)
FROM episodios WHERE tipo = 0 AND (datos_extra_json ->> 'anomaliaFinAntesInicio')::boolean GROUP BY tenant_id
ORDER BY 1, 2;
""";
}
