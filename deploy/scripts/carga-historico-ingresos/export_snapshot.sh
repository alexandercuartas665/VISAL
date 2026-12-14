#!/usr/bin/env bash
# Exporta (SOLO LECTURA) lo que plan_carga.py necesita de la BD destino, como CSV.
# Uso: export_snapshot.sh <tenant_uuid> <dir_salida> <comando psql...>
#   dev : export_snapshot.sh <T> snap docker exec -i visal-postgres psql -U visal -d visal_dev
#   prod: export_snapshot.sh <T> snap ssh -i KEY root@HOST 'docker exec -i -e PGPASSWORD=... visal-postgres-prod psql -U visal -d visal'
set -euo pipefail
T="$1"; OUT="$2"; shift 2
mkdir -p "$OUT"
ts="'YYYY-MM-DD HH24:MI:SS\"+00\"'"
run() { local name="$1"; local sql="$2"; echo "\\copy ($sql) TO STDOUT WITH CSV HEADER" | "${PSQL[@]}" > "$OUT/$name.csv"; echo "$name: $(($(wc -l < "$OUT/$name.csv")-1))"; }
PSQL=("$@")
run pacientes "select id, numero_documento, primer_nombre, segundo_nombre, primer_apellido, segundo_apellido, direccion, barrio, telefono, ciudad, departamento_id, case when ingreso then 't' when not ingreso then 'f' else '' end as ingreso, fecha_ingreso_pad, to_char(fecha_comentan at time zone 'UTC', $ts) as fecha_comentan_utc from pacientes where tenant_id='$T'"
run aseguradoras "select id, codigo, nombre from aseguradoras where tenant_id='$T'"
run sucursales "select id, nombre from sucursales where tenant_id='$T'"
run clasificaciones "select id, nombre from catalogos_paciente where tenant_id='$T' and tipo=1"
run departamentos "select id, nombre from departamentos"
run municipios "select id, departamento_id, nombre from municipios"
run usuarios "select u.id, u.display_name from platform_users u where exists (select 1 from tenant_users tu where tu.platform_user_id=u.id and tu.tenant_id='$T')"
run referencias "select r.id, r.paciente_id, (r.fecha_comentan at time zone 'America/Bogota')::date as fecha_local, to_char(r.fecha_comentan at time zone 'UTC', $ts) as fecha_comentan_utc, to_char(r.created_at at time zone 'UTC', $ts) as created_at, r.contrato_aseguradora_id, r.ips_comenta_id, case when r.fecha_respuesta is null then 'f' else 't' end as tiene_respuesta, case when li.id is null then 'f' else 't' end as tiene_ingreso, li.id as ing_id, case when li.ingreso then 't' when not li.ingreso then 'f' else '' end as ing_ingreso, li.motivo_no_ingreso as ing_motivo, li.usuario_ingreso_nombre as ing_usuario, li.condicion as ing_condicion from paciente_referencias r left join lateral (select i.* from paciente_ingresos_pad i where i.referencia_id=r.id order by i.created_at desc limit 1) li on true where r.tenant_id='$T'"
run ingresos "select i.paciente_id, i.fecha_ingreso, (i.created_at at time zone 'America/Bogota')::date as created_local, to_char(i.created_at at time zone 'UTC', $ts) as created_at, case when i.ingreso then 't' when not i.ingreso then 'f' else '' end as ingreso from paciente_ingresos_pad i where i.tenant_id='$T'"
