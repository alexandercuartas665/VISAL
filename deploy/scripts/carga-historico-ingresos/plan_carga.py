# -*- coding: utf-8 -*-
"""
Carga UNICA del historico de referencias + ingresos PAD desde el Excel
"Censo 2026 ACTUALIZADO.xlsx" (hoja "Ingreso De Pacientes") - encargo 2026-12-14.

Uso (solo lee; escribe el plan y el SQL en --out):
  python -I plan_carga.py --excel <xlsx> --snapshot <dir_csv> --tenant <uuid> --out <dir>

--snapshot es una carpeta con CSV exportados de la BD destino (ver export_snapshot.sh). El SQL
resultante (carga.sql) se ejecuta en UNA transaccion y es idempotente frente a lo ya cargado:
vuelve a calcular "lo que falta" a partir del snapshot.

Decisiones del usuario (AskUserQuestion 2026-12-14):
- Personas que no existen -> se crean (sede por Departamento: Valle -> SANTIAGO DE CALI, Cauca -> POPAYAN;
  estado por el ultimo evento: NO -> SIN INGRESO, SI -> ACTIVO, PENDIENTE -> vacio; admision Abierta).
- Pacientes existentes: solo se AGREGA el historial que falte (referencia = mismo paciente + misma
  fecha de Fecha Comentan) y se llenan SOLO los datos de ficha vacios.
- Cada fila = una referencia + su ingreso (ingreso.referencia_id). Contrato del evento = aseguradora.
- Motivo de no ingreso = solo el motivo de la lista (se descarta la observacion).
- Fecha Ingreso PAD: SI = fecha de respuesta; NO/PENDIENTE sin fecha, con created_at = Fecha Comentan
  para que el orden del "vigente" respete la cronologia.
- IPS que comenta: 5 clinicas nuevas como aseguradora tipo IPS; "Pacientes iniciales" = vacio.
"""
import argparse
import csv
import datetime as dt
import json
import os
import sys
import unicodedata
import uuid
import warnings
from collections import Counter, defaultdict

import openpyxl

warnings.filterwarnings("ignore")
BOG = dt.timezone(dt.timedelta(hours=-5))


def norm(s):
    if s is None:
        return ""
    s = str(s).strip()
    s = unicodedata.normalize("NFKD", s)
    s = "".join(c for c in s if not unicodedata.combining(c))
    return " ".join(s.upper().split())


def txt(v):
    if v is None:
        return None
    s = " ".join(str(v).split())
    return s or None


def doc_de(v):
    if v is None:
        return None
    if isinstance(v, float) and v.is_integer():
        v = int(v)
    s = str(v).strip().replace(".", "").replace(",", "")
    return s or None


# ---------- mapeos (valores del Excel normalizados -> nombre de aseguradora en el sistema) ----------
ASEG_MAP = {
    "NUEVA EPS": "NUEVA EPS",
    "COOSALUD": "COOSALUD EPS-S",
    "FOMAG": "FIDEICOMISOS PATRIMONIOS AUTONOMOS FIDUCIARIA LA PREVISORA SA",
    "FOMAG VALLE DEL CAUCA": "FIDEICOMISOS PATRIMONIOS AUTONOMOS FIDUCIARIA LA PREVISORA SA",
    "FOMAG CAUCA": "FIDEICOMISOS PATRIMONIOS AUTONOMOS FIDUCIARIA LA PREVISORA SA",
    "COSMITET": "COSMITET",
    "COLMEDICA": "COLMEDICA MEDICINA PREPAGADA",
    "FAMISANAR": "FAMISANAR",
    "ALLIANZ": "ALLIANZ SEGURO DE VIDA S.A",
    "MEDPLUS": "MEDPLUS MEDICINA PREPAGADA S.A.",
    "ALIANSALUD": "ALIANSALUD EPS",
    "PARTICULAR": "PARTICULAR",
    "PACIENTES INICIALES": None,
}
# Clinicas que comentan y no existen como aseguradora: se crean tipo IPS (codigo propio, sin choque).
CLINICAS = {
    "CLINICA REY DAVID": ("IPS-REYDAVID", "Clinica Rey David"),
    "CLINICA NUESTRA SENORA DE LOS REMEDIOS": ("IPS-REMEDIOS", "Clinica Nuestra Senora de los Remedios"),
    "CLINICA IMBANACO": ("IPS-IMBANACO", "Clinica Imbanaco"),
    "HOSPITAL UNIVERSITARIO DEL VALLE EVARISTO GARCIA": ("IPS-HUV", "Hospital Universitario del Valle Evaristo Garcia"),
    "CLINICA DE OCCIDENTE": ("IPS-OCCIDENTE", "Clinica de Occidente"),
}
SEDE_POR_DEPTO = {"VALLE": "SANTIAGO DE CALI", "CAUCA": "POPAYAN"}
ESTADO_POR_INGRESO = {True: "SIN INGRESO", False: "ACTIVO"}  # clave = (ingreso == False)
CLASIF_MAP = {"CRONICO": "CRONICO", "AGUDO": "AGUDO", "VENTILADO": "CRONICO CON VENTILADOR", "PALIATIVO": "PALIATIVO"}
# Clasificaciones que se crean en el catalogo (tipo 1 = ClasificacionPaciente) si no existen.
CLASIF_NUEVAS = {"PALIATIVO": "PAL"}
# Responsables del Excel -> usuario de la plataforma (display_name); ambiguos/no encontrados quedan solo con nombre.
RESP_MAP = {
    "CHRISTIAN LINARES": "CHRISTIAN LINARES GOMEZ",
    "LUISA TORO": "LUISA TORO",
    "CAROLINA CHAPARRO": "CAROLINA CAROLINA CHAPARRO CHAPARRO",
    "NOREYI FERNANDEZ": "NOREYI FERNANDEZ RINCON",
}
DEPTO_RESID = {"VALLE DEL CAUCA": "VALLE DEL CAUCA", "CAUCA": "CAUCA"}


def read_csv(path):
    with open(path, encoding="utf-8", newline="") as f:
        return list(csv.DictReader(f))


def fecha_hora(d, h, m):
    if not isinstance(d, (dt.datetime, dt.date)):
        return None
    if isinstance(d, dt.datetime):
        d = d.date()
    try:
        hh = int(h) if h not in (None, "") else 0
        mm = int(m) if m not in (None, "") else 0
    except (TypeError, ValueError):
        hh, mm = 0, 0
    hh = min(max(hh, 0), 23)
    mm = min(max(mm, 0), 59)
    return dt.datetime(d.year, d.month, d.day, hh, mm, tzinfo=BOG)


def q(v):
    """Literal SQL seguro (valores escapados; nunca vienen de fuera del Excel/BD)."""
    if v is None:
        return "NULL"
    if isinstance(v, bool):
        return "TRUE" if v else "FALSE"
    if isinstance(v, int):
        return str(v)
    if isinstance(v, dt.datetime):
        return "'" + v.astimezone(dt.timezone.utc).strftime("%Y-%m-%d %H:%M:%S+00") + "'"
    if isinstance(v, dt.date):
        return "'" + v.isoformat() + "'"
    return "'" + str(v).replace("'", "''") + "'"


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--excel", required=True)
    ap.add_argument("--snapshot", required=True)
    ap.add_argument("--tenant", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--tag", default=dt.date.today().strftime("%Y%m%d"), help="sufijo de las tablas de respaldo bk_*")
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    T = a.tenant
    hoy = dt.datetime.now(BOG).date()

    snap = lambda n: read_csv(os.path.join(a.snapshot, n + ".csv"))
    pacientes = {p["numero_documento"].strip(): p for p in snap("pacientes")}
    aseg = {norm(x["nombre"]): x["id"] for x in snap("aseguradoras")}
    aseg_cod = {norm(x["codigo"]) for x in snap("aseguradoras")}
    sedes = {norm(x["nombre"]): x["id"] for x in snap("sucursales")}
    clasif = {norm(x["nombre"]): x["id"] for x in snap("clasificaciones")}
    clasif_nuevas = {}
    for nom, cod in CLASIF_NUEVAS.items():
        if nom not in clasif:
            clasif[nom] = str(uuid.uuid4())
            clasif_nuevas[nom] = (clasif[nom], cod)
    deptos = {norm(x["nombre"]): x["id"] for x in snap("departamentos")}
    munis = defaultdict(dict)
    for x in snap("municipios"):
        munis[x["departamento_id"]][norm(x["nombre"])] = x["id"]
    users = {norm(x["display_name"]): x["id"] for x in snap("usuarios")}
    refs_by_pac = defaultdict(list)
    for r in snap("referencias"):
        refs_by_pac[r["paciente_id"]].append(r)
    ings_by_pac = defaultdict(list)
    for i in snap("ingresos"):
        ings_by_pac[i["paciente_id"]].append(i)

    # ---------- leer Excel ----------
    wb = openpyxl.load_workbook(a.excel, read_only=True, data_only=True)
    ws = wb["Ingreso De Pacientes"]
    filas = []
    excluidas = []
    for n, r in enumerate(ws.iter_rows(min_row=7, values_only=True), start=7):
        r = list(r) + [None] * (28 - len(r))
        if not any(v is not None for v in r[:28]):
            continue
        doc = doc_de(r[18])
        fc = fecha_hora(r[2], r[3], r[4])
        fr = fecha_hora(r[5], r[6], r[7])
        motivo_excl = None
        if not doc:
            motivo_excl = "sin ID"
        elif fc is None:
            motivo_excl = "sin Fecha Comentan"
        elif not (2024 <= fc.year <= hoy.year):
            motivo_excl = f"Fecha Comentan fuera de rango ({fc.date()})"
        if fr is not None and not (2024 <= fr.year <= hoy.year):
            fr = None  # respuesta con anio imposible: se deja vacia
        if motivo_excl:
            excluidas.append({"fila": n, "motivo": motivo_excl, "id": doc, "fecha_comentan": str(r[2])})
            continue
        ing_txt = norm(r[14])
        ingreso = True if ing_txt == "SI" else False if ing_txt == "NO" else None
        filas.append({
            "fila": n, "doc": doc, "tipo": norm(r[17]) or "CC", "fc": fc, "fr": fr,
            "ips": norm(r[8]), "resp": txt(r[9]), "depto_op": norm(r[10]), "contrato": norm(r[11]),
            "clasif": norm(r[12]), "condicion": txt(r[13]), "ingreso": ingreso, "ingreso_txt": ing_txt,
            "motivo_no": txt(r[15]) if ingreso is False else None,
            "ape1": txt(r[19]), "ape2": txt(r[20]), "nom1": txt(r[21]), "nom2": txt(r[22]),
            "dir": txt(r[23]), "barrio": txt(r[24]), "tel": txt(r[25]), "depto_res": norm(r[26]), "ciudad": txt(r[27]),
        })

    # duplicados exactos dentro del Excel (mismo doc + misma fecha/hora comentan + mismo ingreso)
    vistos = set()
    unicas = []
    duplicadas = 0
    for f in filas:
        k = (f["doc"], f["fc"], f["ingreso_txt"])
        if k in vistos:
            duplicadas += 1
            excluidas.append({"fila": f["fila"], "motivo": "duplicada en el Excel", "id": f["doc"], "fecha_comentan": str(f["fc"])})
            continue
        vistos.add(k)
        unicas.append(f)
    filas = unicas

    # ---------- aseguradoras (IPS que comenta / contrato) ----------
    nuevas_aseg = {}  # norm -> (id, codigo, nombre)
    sin_mapeo = Counter()

    def aseg_id(valor_norm, permitir_clinica):
        if not valor_norm:
            return None
        if valor_norm in ASEG_MAP:
            destino = ASEG_MAP[valor_norm]
            if destino is None:
                return None
            if norm(destino) in aseg:
                return aseg[norm(destino)]
            sin_mapeo[valor_norm] += 1
            return None
        if permitir_clinica and valor_norm in CLINICAS:
            if norm(CLINICAS[valor_norm][1]) in aseg:
                return aseg[norm(CLINICAS[valor_norm][1])]
            if valor_norm not in nuevas_aseg:
                cod, nom = CLINICAS[valor_norm]
                if norm(cod) in aseg_cod:
                    raise SystemExit(f"El codigo {cod} ya existe en aseguradoras")
                nuevas_aseg[valor_norm] = (str(uuid.uuid4()), cod, nom)
            return nuevas_aseg[valor_norm][0]
        sin_mapeo[valor_norm] += 1
        return None

    for f in filas:
        f["ips_id"] = aseg_id(f["ips"], True)
        f["contrato_id"] = aseg_id(f["contrato"], False)
        rn = norm(f["resp"])
        disp = RESP_MAP.get(rn)
        f["resp_id"] = users.get(norm(disp)) if disp else None
        f["resp_nombre"] = disp if f["resp_id"] else f["resp"]

    # ---------- por paciente ----------
    por_doc = defaultdict(list)
    for f in filas:
        por_doc[f["doc"]].append(f)

    sql = []
    stats = Counter()
    nuevos_pac = []
    refs_nuevas = []
    ings_nuevos = []
    refs_completar = []   # (ref_id, contrato_id) referencias existentes sin contrato
    refs_llenar = []      # (ref_id, ips_id, fecha_respuesta) referencias existentes: completar SOLO vacios
    ings_llenar = []      # (ing_id, evento) ingresos existentes enlazados: completar SOLO vacios
    ficha_updates = []    # (pac_id, {col: val})
    afectados = set()

    for doc, evs in por_doc.items():
        evs.sort(key=lambda e: e["fc"])
        ult = evs[-1]
        pac = pacientes.get(doc)
        if pac is None:
            pid = str(uuid.uuid4())
            depto_res_id = deptos.get(DEPTO_RESID.get(ult["depto_res"], "")) if ult["depto_res"] else None
            muni_id = munis.get(depto_res_id, {}).get(norm(ult["ciudad"])) if depto_res_id else None
            nombre = " ".join(x for x in [ult["nom1"], ult["nom2"], ult["ape1"], ult["ape2"]] if x) or doc
            sede = sedes.get(SEDE_POR_DEPTO.get(ult["depto_op"], ""))
            estado = None if ult["ingreso"] is None else ESTADO_POR_INGRESO[ult["ingreso"] is False]
            nuevos_pac.append({
                "id": pid, "doc": doc, "tipo": ult["tipo"], "nom1": ult["nom1"], "nom2": ult["nom2"],
                "ape1": ult["ape1"], "ape2": ult["ape2"], "nombre": nombre, "dir": ult["dir"], "barrio": ult["barrio"],
                "tel": ult["tel"], "ciudad": ult["ciudad"], "depto_id": depto_res_id, "muni_id": muni_id,
                "sede_id": sede, "aseg_id": ult["contrato_id"], "clasif_id": clasif.get(CLASIF_MAP.get(ult["clasif"], "")),
                "estado": estado,
            })
            stats["pacientes_nuevos"] += 1
            existentes_refs = []
        else:
            pid = pac["id"]
            existentes_refs = refs_by_pac.get(pid, [])
            # llenar SOLO vacios de la ficha con el ultimo evento
            upd = {}
            # Los NOMBRES no se tocan: en la BD hay fichas con las partes del nombre desordenadas
            # (p.ej. primer_apellido = el nombre de pila) y completar una parte las dejaria peor.
            for col, val in [("direccion", ult["dir"]), ("barrio", ult["barrio"]),
                             ("telefono", ult["tel"]), ("ciudad", ult["ciudad"])]:
                if val and not (pac.get(col) or "").strip():
                    upd[col] = val
            if not (pac.get("departamento_id") or "").strip() and ult["depto_res"]:
                d_id = deptos.get(DEPTO_RESID.get(ult["depto_res"], ""))
                if d_id:
                    upd["departamento_id"] = d_id
            if upd:
                ficha_updates.append((pid, upd))
                stats["fichas_completadas"] += 1
                for c in upd:
                    stats["ficha_campo_" + c] += 1

        fechas_exist = {}
        for r in existentes_refs:
            if r["fecha_local"]:
                fechas_exist.setdefault(r["fecha_local"], r)
        for e in evs:
            clave = e["fc"].date().isoformat()
            ya = fechas_exist.get(clave)
            if ya is not None:
                stats["filas_ya_estaban"] += 1
                if not ya["contrato_aseguradora_id"] and e["contrato_id"]:
                    refs_completar.append((ya["id"], e["contrato_id"]))
                    ya["contrato_aseguradora_id"] = e["contrato_id"]
                    stats["refs_existentes_contrato_completado"] += 1
                # Completar SOLO vacios (decision del usuario 2026-12-14): la referencia existente toma IPS
                # y Fecha Respuesta del Excel si no las tiene; su ingreso, Ingreso/motivo/responsable/condicion.
                if ya.get("id") and "ips_comenta_id" in ya:
                    falta_ips = not ya["ips_comenta_id"] and e["ips_id"]
                    falta_resp = ya["tiene_respuesta"] == "f" and e["fr"] is not None
                    if falta_ips or falta_resp:
                        refs_llenar.append((ya["id"], e["ips_id"] if falta_ips else None, e["fr"] if falta_resp else None))
                        stats["refs_existentes_completadas"] += 1
                        afectados.add(pid)
                    if ya["tiene_ingreso"] == "t" and ya.get("ing_id"):
                        falta = ((ya["ing_ingreso"] == "" and e["ingreso"] is not None)
                                 or (not (ya["ing_usuario"] or "").strip() and e["resp_nombre"])
                                 or (not (ya["ing_condicion"] or "").strip() and e["condicion"])
                                 or (e["ingreso"] is False and ya["ing_ingreso"] in ("", "f") and not (ya["ing_motivo"] or "").strip() and e["motivo_no"]))
                        if falta:
                            ings_llenar.append((ya["ing_id"], e))
                            stats["ingresos_existentes_completados"] += 1
                            afectados.add(pid)
                        ya["ing_id"] = None  # una sola fila del Excel completa cada ingreso
                if ya["tiene_ingreso"] == "f":
                    ings_nuevos.append((str(uuid.uuid4()), pid, ya["id"], e))
                    ya["tiene_ingreso"] = "t"
                    stats["ingresos_agregados_a_ref_existente"] += 1
                    afectados.add(pid)
                continue
            rid = str(uuid.uuid4())
            refs_nuevas.append((rid, pid, e))
            ings_nuevos.append((str(uuid.uuid4()), pid, rid, e))
            fechas_exist[clave] = {"id": rid, "contrato_aseguradora_id": e["contrato_id"], "tiene_ingreso": "t"}
            stats["referencias_nuevas"] += 1
            afectados.add(pid)

    stats["filas_excel_validas"] = len(filas)
    stats["filas_excluidas"] = len(excluidas)
    stats["duplicadas_en_excel"] = duplicadas
    stats["ingresos_nuevos"] = len(ings_nuevos)
    stats["aseguradoras_ips_nuevas"] = len(nuevas_aseg)
    stats["pacientes_afectados"] = len(afectados)

    # ---------- simulacion del "vigente" para pacientes EXISTENTES afectados ----------
    cambios = Counter()
    ejemplos = []
    nuevos_ids = {p["id"] for p in nuevos_pac}
    pac_by_id = {p["id"]: p for p in pacientes.values()}
    for pid in afectados - nuevos_ids:
        p = pac_by_id[pid]
        cand = [(r["fecha_comentan_utc"] or "", r["created_at"]) for r in refs_by_pac.get(pid, [])]
        cand += [(q(e["fc"]).strip("'"), "9999") for (_, pp, e) in refs_nuevas if pp == pid]
        ings = [(i["fecha_ingreso"] or i["created_local"], i["created_at"], i["ingreso"], i["fecha_ingreso"]) for i in ings_by_pac.get(pid, [])]
        for (_, pp, _, e) in ings_nuevos:
            if pp != pid:
                continue
            fi = e["fr"].astimezone(BOG).date().isoformat() if (e["ingreso"] is True and e["fr"]) else None
            ings.append((fi or e["fc"].date().isoformat(), "x", {True: "t", False: "f", None: ""}[e["ingreso"]], fi or ""))
        vig_i = max(ings, key=lambda x: (x[0], x[1])) if ings else None
        antes_ing = p.get("ingreso") or ""
        antes_fi = p.get("fecha_ingreso_pad") or ""
        if vig_i is not None and (vig_i[2] != antes_ing or (vig_i[3] or "") != antes_fi):
            cambios["ficha_cambia_ingreso_vigente"] += 1
            if vig_i[2] == "f" and antes_ing == "t":
                cambios["ficha_pasa_de_SI_a_NO"] += 1
                if len(ejemplos) < 15:
                    ejemplos.append({"doc": p["numero_documento"], "antes_ingreso": antes_ing, "antes_fecha_ingreso": antes_fi,
                                     "despues_ingreso": vig_i[2], "despues_fecha_ingreso": vig_i[3]})
            if antes_fi and not vig_i[3]:
                cambios["ficha_pierde_fecha_ingreso_pad"] += 1
        vig_r = max(cand, key=lambda x: (x[0] != "", x[0], x[1])) if cand else None
        if vig_r is not None and vig_r[0][:10] != (p.get("fecha_comentan_utc") or "")[:10]:
            cambios["ficha_cambia_fecha_comentan_vigente"] += 1

    # ---------- SQL ----------
    sql.append("-- Carga historico referencias + ingresos PAD (Excel Censo 2026 ACTUALIZADO) - generado por plan_carga.py")
    sql.append("BEGIN;")
    bk = f"bk_carga_historico_{a.tag}"
    existentes_tocados = sorted((afectados - nuevos_ids) | {pid for pid, _ in ficha_updates})
    # Respaldo para deshacer: estado previo de las fichas existentes que se tocan, contratos completados
    # y los ids creados por la carga (tabla, id).
    sql.append(f"CREATE TABLE {bk}_pac AS SELECT id, direccion, barrio, telefono, ciudad, departamento_id, ips_comenta_id, "
               "codigo_aceptacion, fecha_comentan, fecha_atencion, sla_ingreso_minutos, ingreso, motivo_no_ingreso, fecha_ingreso_pad, "
               "fecha_egreso_pad, dias_estancia, op_ingreso_dias, motivo_ingreso_id, usuario_ingreso_id, usuario_ingreso_nombre, condicion "
               "FROM pacientes WHERE false;")
    for k in range(0, len(existentes_tocados), 500):
        lote = ", ".join(q(x) for x in existentes_tocados[k:k + 500])
        sql.append(f"INSERT INTO {bk}_pac SELECT id, direccion, barrio, telefono, ciudad, departamento_id, ips_comenta_id, codigo_aceptacion, "
                   "fecha_comentan, fecha_atencion, sla_ingreso_minutos, ingreso, motivo_no_ingreso, fecha_ingreso_pad, fecha_egreso_pad, "
                   f"dias_estancia, op_ingreso_dias, motivo_ingreso_id, usuario_ingreso_id, usuario_ingreso_nombre, condicion FROM pacientes WHERE id IN ({lote});")
    sql.append(f"CREATE TABLE {bk}_ids (tabla text NOT NULL, id uuid NOT NULL);")
    creados = ([("aseguradoras", v[0]) for v in nuevas_aseg.values()] + [("catalogos_paciente", v[0]) for v in clasif_nuevas.values()]
               + [("pacientes", p["id"]) for p in nuevos_pac] + [("paciente_referencias", r[0]) for r in refs_nuevas]
               + [("paciente_ingresos_pad", i[0]) for i in ings_nuevos]
               + [("paciente_referencias.contrato", rid) for rid, _ in refs_completar])
    for k in range(0, len(creados), 500):
        sql.append(f"INSERT INTO {bk}_ids VALUES " + ", ".join(f"({q(t)}, {q(i)})" for t, i in creados[k:k + 500]) + ";")
    for nom, (cid, cod) in clasif_nuevas.items():
        sql.append(f"INSERT INTO catalogos_paciente (id, tenant_id, tipo, codigo, nombre, activo, created_at) VALUES ({q(cid)}, {q(T)}, 1, {q(cod)}, {q(nom)}, TRUE, now());")
    for norm_v, (aid, cod, nom) in nuevas_aseg.items():
        sql.append(f"INSERT INTO aseguradoras (id, tenant_id, codigo, tipo, nombre, created_at) VALUES ({q(aid)}, {q(T)}, {q(cod)}, 'IPS', {q(nom)}, now());")
    for p in nuevos_pac:
        sql.append(
            "INSERT INTO pacientes (id, tenant_id, numero_documento, tipo_documento, primer_nombre, segundo_nombre, primer_apellido, "
            "segundo_apellido, nombre_completo, direccion, barrio, telefono, codigo_pais_telefono, ciudad, departamento_id, municipio_id, "
            "sede_atencion_id, aseguradora_id, clasificacion_paciente_id, estado, activo, estado_admision, es_prueba, created_at) VALUES ("
            + ", ".join(q(x) for x in [p["id"], T, p["doc"], p["tipo"], p["nom1"], p["nom2"], p["ape1"], p["ape2"], p["nombre"],
                                        p["dir"], p["barrio"], p["tel"], "+57", p["ciudad"], p["depto_id"], p["muni_id"], p["sede_id"],
                                        p["aseg_id"], p["clasif_id"], p["estado"]])
            + ", TRUE, 'Abierto', FALSE, now());")
    for pid, upd in ficha_updates:
        sets = ", ".join(f"{c} = {q(v)}" for c, v in upd.items())
        conds = " AND ".join(f"({c} IS NULL OR btrim({c}::text) = '')" for c in upd)
        sql.append(f"UPDATE pacientes SET {sets}, updated_at = now() WHERE id = {q(pid)} AND tenant_id = {q(T)} AND {conds};")
    for rid, cid in refs_completar:
        sql.append(f"UPDATE paciente_referencias SET contrato_aseguradora_id = {q(cid)}, updated_at = now() WHERE id = {q(rid)} AND contrato_aseguradora_id IS NULL;")
    if refs_llenar or ings_llenar:
        sql.append(f"CREATE TABLE {bk}_refs AS SELECT id, ips_comenta_id, fecha_respuesta, sla_minutos FROM paciente_referencias WHERE false;")
        sql.append(f"CREATE TABLE {bk}_ings AS SELECT id, ingreso, motivo_no_ingreso, usuario_ingreso_id, usuario_ingreso_nombre, condicion FROM paciente_ingresos_pad WHERE false;")
    for rid, ips_id, fr in refs_llenar:
        sql.append(f"INSERT INTO {bk}_refs SELECT id, ips_comenta_id, fecha_respuesta, sla_minutos FROM paciente_referencias WHERE id = {q(rid)};")
        sets = []
        if ips_id:
            sets.append(f"ips_comenta_id = COALESCE(ips_comenta_id, {q(ips_id)})")
        if fr is not None:
            sets.append(f"fecha_respuesta = COALESCE(fecha_respuesta, {q(fr)})")
            sets.append(f"sla_minutos = COALESCE(sla_minutos, CASE WHEN fecha_comentan IS NULL THEN NULL "
                        f"ELSE GREATEST(0, ROUND(EXTRACT(EPOCH FROM ({q(fr)}::timestamptz - fecha_comentan)) / 60))::int END)")
        sql.append(f"UPDATE paciente_referencias SET {', '.join(sets)}, updated_at = now() WHERE id = {q(rid)};")
    for iid, e in ings_llenar:
        sql.append(f"INSERT INTO {bk}_ings SELECT id, ingreso, motivo_no_ingreso, usuario_ingreso_id, usuario_ingreso_nombre, condicion FROM paciente_ingresos_pad WHERE id = {q(iid)};")
        sets = [f"ingreso = COALESCE(ingreso, {q(e['ingreso'])})"]
        if e["ingreso"] is False and e["motivo_no"]:
            sets.append(f"motivo_no_ingreso = CASE WHEN COALESCE(ingreso, FALSE) = FALSE AND COALESCE(btrim(motivo_no_ingreso), '') = '' "
                        f"THEN {q(e['motivo_no'])} ELSE motivo_no_ingreso END")
            sets.append("dias_estancia = CASE WHEN ingreso IS NULL THEN NULL ELSE dias_estancia END")
        if e["resp_nombre"]:
            sets.append(f"usuario_ingreso_id = CASE WHEN COALESCE(btrim(usuario_ingreso_nombre), '') = '' AND usuario_ingreso_id IS NULL THEN {q(e['resp_id'])} ELSE usuario_ingreso_id END")
            sets.append(f"usuario_ingreso_nombre = CASE WHEN COALESCE(btrim(usuario_ingreso_nombre), '') = '' AND usuario_ingreso_id IS NULL THEN {q(e['resp_nombre'])} ELSE usuario_ingreso_nombre END")
        if e["condicion"]:
            sets.append(f"condicion = CASE WHEN COALESCE(btrim(condicion), '') = '' THEN {q(e['condicion'][:120])} ELSE condicion END")
        sql.append(f"UPDATE paciente_ingresos_pad SET {', '.join(sets)}, updated_at = now() WHERE id = {q(iid)};")
    for rid, pid, e in refs_nuevas:
        sla = None
        if e["fr"] is not None:
            sla = max(0, round((e["fr"] - e["fc"]).total_seconds() / 60))
        sql.append(
            "INSERT INTO paciente_referencias (id, tenant_id, paciente_id, ips_comenta_id, codigo_aceptacion, fecha_comentan, fecha_respuesta, "
            "sla_minutos, contrato_aseguradora_id, created_at) VALUES ("
            + ", ".join(q(x) for x in [rid, T, pid, e["ips_id"], None, e["fc"], e["fr"], sla, e["contrato_id"]]) + ", now());")
    for iid, pid, rid, e in ings_nuevos:
        fi = e["fr"].astimezone(BOG).date() if (e["ingreso"] is True and e["fr"] is not None) else None
        dias = None
        if e["ingreso"] is not False and fi is not None:
            dias = (hoy - fi).days + 1
        creado = "now()" if fi is not None else q(e["fc"])
        sql.append(
            "INSERT INTO paciente_ingresos_pad (id, tenant_id, paciente_id, referencia_id, ingreso, motivo_no_ingreso, fecha_ingreso, "
            "dias_estancia, usuario_ingreso_id, usuario_ingreso_nombre, condicion, created_at) VALUES ("
            + ", ".join(q(x) for x in [iid, T, pid, rid, e["ingreso"], e["motivo_no"], fi, dias, e["resp_id"], e["resp_nombre"],
                                        (e["condicion"] or "")[:120] or None]) + f", {creado});")

    # espejo del vigente (mismo criterio que PacienteHistorialService.EspejarAsync) para los afectados
    ids = sorted(afectados | nuevos_ids)
    if ids:
        sql.append("CREATE TEMP TABLE _carga_afectados (id uuid PRIMARY KEY) ON COMMIT DROP;")
        for k in range(0, len(ids), 500):
            sql.append("INSERT INTO _carga_afectados VALUES " + ", ".join(f"({q(x)})" for x in ids[k:k + 500]) + ";")
        sql.append(ESPEJO_SQL.replace("{T}", T))
    audit = {"pacientes_nuevos": len(nuevos_pac), "referencias_nuevas": len(refs_nuevas), "ingresos_nuevos": len(ings_nuevos),
             "referencias_contrato_completado": len(refs_completar), "fichas_contacto_completadas": len(ficha_updates),
             "referencias_existentes_completadas": len(refs_llenar), "ingresos_existentes_completados": len(ings_llenar),
             "fichas_existentes_recalculadas": len(afectados - nuevos_ids), "respaldo": f"{bk}_pac / {bk}_ids"}
    sql.append("INSERT INTO super_admin_audit_logs (id, actor_user_id, actor_type, action_name, entity_name, tenant_id, new_value, reason, created_at) "
               f"VALUES (gen_random_uuid(), '00000000-0000-0000-0000-000000000000', 'System', 'paciente.carga-historico-ingresos', 'Paciente', {q(T)}, "
               f"{q(json.dumps(audit, ensure_ascii=False))}::jsonb, 'Carga autorizada por el usuario 2026-12-14 desde Excel Censo 2026 ACTUALIZADO (hoja Ingreso De Pacientes)', now());")
    sql.append("-- COMMIT lo agrega quien ejecuta, tras revisar los conteos.")

    with open(os.path.join(a.out, "carga.sql"), "w", encoding="utf-8") as f:
        f.write("\n".join(sql) + "\n")
    resumen = {"stats": dict(stats), "simulacion_vigente": dict(cambios), "ejemplos_SI_a_NO": ejemplos,
               "aseguradoras_nuevas": [v[2] for v in nuevas_aseg.values()], "sin_mapeo": dict(sin_mapeo),
               "excluidas": excluidas}
    with open(os.path.join(a.out, "resumen.json"), "w", encoding="utf-8") as f:
        json.dump(resumen, f, ensure_ascii=False, indent=1, default=str)
    print(json.dumps({k: v for k, v in resumen.items() if k != "excluidas"}, ensure_ascii=False, indent=1, default=str))
    print("excluidas:", Counter(x["motivo"].split(" (")[0] for x in excluidas))


ESPEJO_SQL = """
WITH vr AS (
  SELECT DISTINCT ON (r.paciente_id) r.paciente_id, r.ips_comenta_id, r.codigo_aceptacion, r.fecha_comentan, r.fecha_respuesta, r.sla_minutos
  FROM paciente_referencias r JOIN _carga_afectados a ON a.id = r.paciente_id
  ORDER BY r.paciente_id, (r.fecha_comentan IS NOT NULL) DESC, r.fecha_comentan DESC, r.created_at DESC
)
UPDATE pacientes p SET ips_comenta_id = vr.ips_comenta_id, codigo_aceptacion = vr.codigo_aceptacion,
  fecha_comentan = vr.fecha_comentan, fecha_atencion = vr.fecha_respuesta, sla_ingreso_minutos = vr.sla_minutos, updated_at = now()
FROM vr WHERE p.id = vr.paciente_id AND p.tenant_id = '{T}';
WITH vi AS (
  SELECT DISTINCT ON (i.paciente_id) i.*
  FROM paciente_ingresos_pad i JOIN _carga_afectados a ON a.id = i.paciente_id
  ORDER BY i.paciente_id, COALESCE(i.fecha_ingreso, (i.created_at AT TIME ZONE 'America/Bogota')::date) DESC, i.created_at DESC
)
UPDATE pacientes p SET ingreso = vi.ingreso, motivo_no_ingreso = vi.motivo_no_ingreso,
  fecha_ingreso_pad = vi.fecha_ingreso, fecha_egreso_pad = vi.fecha_egreso,
  dias_estancia = CASE WHEN vi.ingreso = FALSE THEN NULL
                       WHEN vi.fecha_ingreso IS NULL THEN vi.dias_estancia
                       ELSE (COALESCE(vi.fecha_egreso, (now() AT TIME ZONE 'America/Bogota')::date) - vi.fecha_ingreso) + 1 END,
  op_ingreso_dias = vi.op_ingreso_dias, motivo_ingreso_id = vi.motivo_ingreso_id, usuario_ingreso_id = vi.usuario_ingreso_id,
  usuario_ingreso_nombre = vi.usuario_ingreso_nombre, condicion = vi.condicion, updated_at = now()
FROM vi WHERE p.id = vi.paciente_id AND p.tenant_id = '{T}';
"""

if __name__ == "__main__":
    main()
