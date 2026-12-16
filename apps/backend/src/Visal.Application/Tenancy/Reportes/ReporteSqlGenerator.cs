using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Visal.Application.Common;
using Visal.Domain.Common;

namespace Visal.Application.Tenancy.Reportes;

/// <summary>Un parametro de comando producido por el generador (valor + tipo).</summary>
public sealed record ReporteSqlParam(string Name, object? Value, DbType Type);

/// <summary>SQL generado para una hoja: la sentencia, sus parametros y las columnas de salida.</summary>
public sealed record ReporteSqlConsulta(
    string Sql,
    IReadOnlyList<ReporteSqlParam> Parametros,
    IReadOnlyList<string> Columnas);

public interface IReporteSqlGenerator
{
    /// <summary>
    /// Traduce la definicion VISUAL de una hoja a un SELECT parametrizado de Postgres.
    /// Valida cada campo/cruce contra el modelo semantico (whitelist) e inyecta SIEMPRE
    /// el filtro por tenant sobre la tabla base. El token de tenant se referencia como
    /// <c>@_tenantId</c> y lo liga el ejecutor (que conoce el tenant real).
    /// </summary>
    ReporteSqlConsulta Generar(ReporteHojaDef hoja);
}

/// <summary>
/// Generador de SQL del constructor de reportes. El usuario nunca escribe SQL: elige
/// entidades, campos, cruces y filtros, y esta clase arma el SELECT. Los unicos
/// identificadores que entran al SQL salen del metamodelo de EF (nombres fisicos de
/// tabla/columna resueltos desde tipos CLR declarados en el modelo semantico); los
/// valores de filtro van siempre como parametros. El filtro por <c>tenant_id</c> es
/// obligatorio sobre la tabla base (regla bloqueante multi-tenant).
/// </summary>
public sealed class ReporteSqlGenerator(
    IApplicationDbContext db,
    IReportSemanticModel semantic,
    IReporteCamposDinamicos dinamicos) : IReporteSqlGenerator
{
    private const string EntidadPaciente = "paciente";

    // Salvaguardas: igual que el motor de reportes de 1 hoja.
    private const int DefaultLimite = 10000;
    private const int HardCapLimite = 50000;
    private const string TenantParam = "@_tenantId";
    private const string TenantProperty = nameof(ITenantScoped.TenantId);

    private IModel Model => ((DbContext)db).Model;

    public ReporteSqlConsulta Generar(ReporteHojaDef hoja)
    {
        var baseEntity = semantic.Find(hoja.EntidadKey)
            ?? throw new InvalidOperationException($"Entidad reportable desconocida: '{hoja.EntidadKey}'.");

        // Asigna alias a cada cruce usado en la hoja (t1, t2, ...). t0 es la base.
        var relAliases = AsignarAliasDeCruces(baseEntity, hoja);

        var parametros = new List<ReporteSqlParam>();
        var columnas = new List<string>();
        var sb = new StringBuilder();

        // ---- SELECT ----
        sb.Append("SELECT ");
        if (hoja.Modo == ReporteHojaModo.Detalle)
        {
            if (hoja.Columnas.Count == 0)
            {
                throw new InvalidOperationException($"La hoja '{hoja.Nombre}' (detalle) no tiene columnas.");
            }
            var sel = new List<string>();
            foreach (var col in hoja.Columnas)
            {
                var r = Resolver(baseEntity, relAliases, col.CampoRef);
                var titulo = string.IsNullOrWhiteSpace(col.Titulo) ? r.Field.Label : col.Titulo!;
                sel.Add($"{r.Expr} AS {Q(titulo)}");
                columnas.Add(titulo);
            }
            sb.Append(string.Join(", ", sel));
        }
        else
        {
            if (hoja.GroupBy.Count == 0 && hoja.Agregados.Count == 0)
            {
                throw new InvalidOperationException($"La hoja '{hoja.Nombre}' (agregado) no tiene group-by ni agregados.");
            }
            var sel = new List<string>();
            foreach (var g in hoja.GroupBy)
            {
                var r = Resolver(baseEntity, relAliases, g.CampoRef);
                var titulo = string.IsNullOrWhiteSpace(g.Titulo) ? r.Field.Label : g.Titulo!;
                sel.Add($"{r.Expr} AS {Q(titulo)}");
                columnas.Add(titulo);
            }
            foreach (var a in hoja.Agregados)
            {
                var (expr, tituloDefault) = ExprAgregado(baseEntity, relAliases, a);
                var titulo = string.IsNullOrWhiteSpace(a.Titulo) ? tituloDefault : a.Titulo!;
                sel.Add($"{expr} AS {Q(titulo)}");
                columnas.Add(titulo);
            }
            sb.Append(string.Join(", ", sel));
        }

        // ---- FROM + JOINs ----
        var baseEt = Et(baseEntity.ClrType);
        sb.Append($" FROM {TableRef(baseEt)} AS t0");
        // Los cruces van en orden de ruta (el padre antes que el hijo): "paciente" antes de
        // "paciente.sede". Cada uno se une a su PADRE (t0 para los de primer nivel).
        foreach (var c in relAliases.EnOrden)
        {
            var rel = c.Relacion;
            var parentEt = Et(c.Padre.ClrType);
            var targetEt = Et(c.Destino.ClrType);
            var localCol = Col(parentEt, rel.LocalPropertyName);
            var targetCol = Col(targetEt, rel.TargetKeyPropertyName);
            var tenantCond = EsTenantScoped(c.Destino) ? $" AND {{0}}.{Q(TenantColumn(targetEt))} = {TenantParam}" : "";
            if (rel.Inversa)
            {
                // Cruce INVERSO 1:1 (el destino guarda la FK hacia el padre). Para no multiplicar filas
                // se toma SOLO el destino mas reciente (created_at) via LATERAL ... LIMIT 1.
                var orden = targetEt.FindProperty("CreatedAt") is not null
                    ? $" ORDER BY {{0}}.{Q(Col(targetEt, "CreatedAt"))} DESC" : "";
                var inner = c.Alias + "i";
                sb.Append($" LEFT JOIN LATERAL (SELECT {inner}.* FROM {TableRef(targetEt)} AS {inner}" +
                          $" WHERE {inner}.{Q(targetCol)} = {c.AliasPadre}.{Q(localCol)}" +
                          string.Format(tenantCond, inner) + string.Format(orden, inner) +
                          $" LIMIT 1) AS {c.Alias} ON TRUE");
            }
            else
            {
                sb.Append($" LEFT JOIN {TableRef(targetEt)} AS {c.Alias} ON {c.Alias}.{Q(targetCol)} = {c.AliasPadre}.{Q(localCol)}");
                sb.Append(string.Format(tenantCond, c.Alias));
            }
        }

        // ---- WHERE: tenant (obligatorio) + filtros ----
        var condiciones = new List<string>();
        if (!EsTenantScoped(baseEntity))
        {
            throw new InvalidOperationException(
                $"La entidad base '{baseEntity.Key}' no es tenant-scoped; no se puede garantizar el aislamiento.");
        }
        condiciones.Add($"t0.{Q(TenantColumn(baseEt))} = {TenantParam}");

        var pIdx = 0;
        foreach (var f in hoja.Filtros)
        {
            // Un filtro aun enlazado a un parametro (ParamClave) no fue resuelto: se omite
            // (equivale a parametro sin valor). El flujo real lo resuelve antes via
            // ReporteParametros.Resolver; esto cubre preview y generacion directa sin valores.
            if (!string.IsNullOrWhiteSpace(f.ParamClave)) { continue; }
            var r = Resolver(baseEntity, relAliases, f.CampoRef);
            condiciones.Add(Condicion(r, f, ref pIdx, parametros));
        }

        // Filtros de EXISTENCIA (semi-join): "la base tiene al menos un relacionado". No multiplican
        // filas (el EXISTS no entra al FROM). Un rango aun enlazado a parametro (sin resolver) se
        // ignora; la existencia en si SIEMPRE se aplica (p.ej. CENSO: solo pacientes atendidos).
        var exIdx = 0;
        foreach (var ex in hoja.Existencias ?? [])
        {
            condiciones.Add(ConstruirExiste(baseEntity, baseEt, ex, exIdx++, ref pIdx, parametros));
        }

        sb.Append(" WHERE ").Append(string.Join(" AND ", condiciones));

        // ---- GROUP BY ----
        if (hoja.Modo == ReporteHojaModo.Agregado && hoja.GroupBy.Count > 0)
        {
            var grp = hoja.GroupBy.Select(g => Resolver(baseEntity, relAliases, g.CampoRef).Expr);
            sb.Append(" GROUP BY ").Append(string.Join(", ", grp));
        }

        // ---- ORDER BY ----
        if (hoja.Orden.Count > 0)
        {
            var ord = new List<string>();
            foreach (var o in hoja.Orden)
            {
                // En agregado, permitir ordenar por un agregado referenciado por titulo de salida.
                var expr = ResolverOrden(baseEntity, relAliases, hoja, o.CampoRef);
                ord.Add($"{expr}{(o.Desc ? " DESC" : " ASC")}");
            }
            sb.Append(" ORDER BY ").Append(string.Join(", ", ord));
        }

        // ---- LIMIT ----
        var limite = Math.Clamp(hoja.LimiteFilas ?? DefaultLimite, 1, HardCapLimite);
        sb.Append(" LIMIT ").Append(limite.ToString(CultureInfo.InvariantCulture));

        return new ReporteSqlConsulta(sb.ToString(), parametros, columnas);
    }

    // ================= resolucion de referencias =================

    private sealed record Resuelto(string Expr, ReportableFieldDef Field, bool EsBase);

    private Resuelto Resolver(ReportableEntityDef baseEntity, Cruces relAliases, string campoRef)
    {
        var (relPath, fieldKey) = PartirRef(campoRef);
        if (relPath is null)
        {
            var field = FindFieldAug(baseEntity, fieldKey)
                ?? throw new InvalidOperationException($"Campo desconocido '{fieldKey}' en la entidad '{baseEntity.Key}'.");
            return new Resuelto(Expr("t0", baseEntity.ClrType, field), field, true);
        }
        else
        {
            if (!relAliases.PorRuta.TryGetValue(relPath, out var c))
            {
                throw new InvalidOperationException($"Cruce desconocido '{relPath}' en la entidad '{baseEntity.Key}'.");
            }
            var field = FindFieldAug(c.Destino, fieldKey)
                ?? throw new InvalidOperationException($"Campo desconocido '{fieldKey}' en el cruce '{relPath}'.");
            return new Resuelto(Expr(c.Alias, c.Destino.ClrType, field), field, false);
        }
    }

    // Busca un campo en la entidad; si es la entidad paciente y no esta en el catalogo
    // estatico, lo busca en los campos dinamicos del tenant (ruta jsonb).
    private ReportableFieldDef? FindFieldAug(ReportableEntityDef entity, string fieldKey)
    {
        var field = entity.FindField(fieldKey);
        if (field is not null) { return field; }
        if (string.Equals(entity.Key, EntidadPaciente, StringComparison.OrdinalIgnoreCase))
        {
            return dinamicos.CamposPaciente.FirstOrDefault(
                c => string.Equals(c.Key, fieldKey, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    // Zona horaria local (Colombia, fija -05, sin DST). Se usa para derivar partes de fechas
    // almacenadas como timestamptz (DateTimeOffset) a hora de pared local.
    private const string ZonaLocal = "America/Bogota";

    // Expresion SQL de un campo: columna CLR directa, lectura por clave si es jsonb, o parte
    // derivada (mes/hora/minuto) de una fecha. La columna siempre sale del metamodelo de EF.
    private string Expr(string alias, Type clrType, ReportableFieldDef field)
    {
        // Campo computado (subconsulta correlacionada curada): no es columna de la tabla.
        if (field.Computed == ReportComputed.ContratoPrincipal)
        {
            return SubqueryContratoPrincipal(alias, clrType);
        }
        var col = Col(Et(clrType), field.PropertyName);
        string baseExpr;
        if (field.JsonKey is { } jk)
        {
            baseExpr = $"({alias}.{Q(col)} ->> '{jk.Replace("'", "''")}')";
        }
        else
        {
            baseExpr = $"{alias}.{Q(col)}";
        }

        return field.Derivacion switch
        {
            ReportDerivacion.AnioMes => $"to_char({baseExpr} AT TIME ZONE '{ZonaLocal}', 'YYYYMM')",
            ReportDerivacion.Hora24 => $"EXTRACT(HOUR FROM {baseExpr} AT TIME ZONE '{ZonaLocal}')::int",
            ReportDerivacion.Minuto => $"EXTRACT(MINUTE FROM {baseExpr} AT TIME ZONE '{ZonaLocal}')::int",
            // Pregunta 5 (recomendacion NPS): ordinal int 1..5 -> etiqueta de lista. Las etiquetas
            // son constantes de la plataforma (no texto del usuario); el ordinal sale del metamodelo.
            ReportDerivacion.RecomendacionNps =>
                $"CASE {baseExpr} WHEN 5 THEN 'Definitivamente Si' WHEN 4 THEN 'Probablemente Si' " +
                "WHEN 3 THEN 'Ni Probable Ni Improbable' WHEN 2 THEN 'Probablemente No' " +
                "WHEN 1 THEN 'Definitivamente NO' ELSE NULL END",
            ReportDerivacion.SiNo => $"CASE WHEN {baseExpr} = 'true' THEN 'Si' ELSE 'No' END",
            _ => baseExpr,
        };
    }

    // Subconsulta escalar: codigo del contrato PRINCIPAL del paciente (orden=1) desde la lista
    // paciente_contratos -> contratos_aseguradora. Correlaciona por el Id del paciente en el
    // alias dado ({alias}.id) y filtra por tenant en ambas tablas. No multiplica filas (LIMIT 1).
    // Tablas/columnas resueltas del metamodelo de EF (nunca texto). Aliases locales pcon/caseg.
    private string SubqueryContratoPrincipal(string alias, Type pacienteClrType)
    {
        var pcEt = Et(typeof(Visal.Domain.Entities.PacienteContrato));
        var caEt = Et(typeof(Visal.Domain.Entities.ContratoAseguradora));
        var pacienteIdCol = Col(Et(pacienteClrType), nameof(Visal.Domain.Entities.Paciente.Id));
        var pcPacienteId = Col(pcEt, nameof(Visal.Domain.Entities.PacienteContrato.PacienteId));
        var pcContratoId = Col(pcEt, nameof(Visal.Domain.Entities.PacienteContrato.ContratoAseguradoraId));
        var pcOrden = Col(pcEt, nameof(Visal.Domain.Entities.PacienteContrato.Orden));
        var pcTenant = TenantColumn(pcEt);
        var caId = Col(caEt, nameof(Visal.Domain.Entities.ContratoAseguradora.Id));
        var caCodigo = Col(caEt, nameof(Visal.Domain.Entities.ContratoAseguradora.CodigoContrato));
        var caTenant = TenantColumn(caEt);
        return
            $"(SELECT caseg.{Q(caCodigo)} FROM {TableRef(pcEt)} AS pcon " +
            $"JOIN {TableRef(caEt)} AS caseg ON caseg.{Q(caId)} = pcon.{Q(pcContratoId)} " +
            $"AND caseg.{Q(caTenant)} = {TenantParam} " +
            $"WHERE pcon.{Q(pcPacienteId)} = {alias}.{Q(pacienteIdCol)} " +
            $"AND pcon.{Q(pcTenant)} = {TenantParam} " +
            $"ORDER BY pcon.{Q(pcOrden)} LIMIT 1)";
    }

    private (string Expr, string TituloDefault) ExprAgregado(
        ReportableEntityDef baseEntity, Cruces relAliases, ReporteAgregadoDef a)
    {
        if (a.Func == ReporteAgregadoFunc.Count && a.CampoRef is null)
        {
            return ("COUNT(*)", "Cantidad");
        }
        // Indice % del total: participacion de cada grupo sobre el gran total de la hoja.
        // Es una agregacion-de-agregacion con ventana vacia -> suma sobre todos los grupos.
        // Sin campo => share por conteo de filas; con campo => share por suma del campo.
        if (a.Func == ReporteAgregadoFunc.PctTotal)
        {
            if (a.CampoRef is null)
            {
                return (
                    "ROUND((COUNT(*) * 100.0) / NULLIF(SUM(COUNT(*)) OVER (), 0), 2)",
                    "% del total");
            }
            var rp = Resolver(baseEntity, relAliases, a.CampoRef);
            return (
                $"ROUND((SUM({rp.Expr}) * 100.0) / NULLIF(SUM(SUM({rp.Expr})) OVER (), 0), 2)",
                $"% {rp.Field.Label}");
        }
        if (a.CampoRef is null)
        {
            throw new InvalidOperationException($"El agregado {a.Func} requiere un campo.");
        }
        var r = Resolver(baseEntity, relAliases, a.CampoRef);
        var fn = a.Func switch
        {
            ReporteAgregadoFunc.Count => $"COUNT({r.Expr})",
            ReporteAgregadoFunc.CountDistinct => $"COUNT(DISTINCT {r.Expr})",
            ReporteAgregadoFunc.Sum => $"SUM({r.Expr})",
            ReporteAgregadoFunc.Avg => $"AVG({r.Expr})",
            ReporteAgregadoFunc.Min => $"MIN({r.Expr})",
            ReporteAgregadoFunc.Max => $"MAX({r.Expr})",
            _ => throw new InvalidOperationException($"Funcion de agregado no soportada: {a.Func}.")
        };
        var titulo = a.Func switch
        {
            ReporteAgregadoFunc.Count or ReporteAgregadoFunc.CountDistinct => $"Cantidad {r.Field.Label}",
            _ => $"{a.Func} {r.Field.Label}"
        };
        return (fn, titulo);
    }

    private string ResolverOrden(
        ReportableEntityDef baseEntity, Cruces relAliases, ReporteHojaDef hoja, string campoRef)
    {
        // Si el ref coincide con el titulo de un agregado de la hoja, ordenar por ese alias.
        if (hoja.Modo == ReporteHojaModo.Agregado)
        {
            foreach (var a in hoja.Agregados)
            {
                var (_, tituloDefault) = ExprAgregado(baseEntity, relAliases, a);
                var titulo = string.IsNullOrWhiteSpace(a.Titulo) ? tituloDefault : a.Titulo!;
                if (string.Equals(titulo, campoRef, StringComparison.OrdinalIgnoreCase))
                {
                    return Q(titulo);
                }
            }
        }
        return Resolver(baseEntity, relAliases, campoRef).Expr;
    }

    // Construye una condicion EXISTS (SELECT 1 FROM target WHERE target.fk = base.local [AND tenant]
    // [AND target.fecha BETWEEN ...]). La tabla y columnas salen del metamodelo de EF; el alias del
    // subselect (x0, x1, ...) es local al EXISTS y no choca con los alias de cruce (t0, t1, ...).
    private string ConstruirExiste(
        ReportableEntityDef baseEntity, IEntityType baseEt, ReporteExisteDef ex,
        int exIdx, ref int pIdx, List<ReporteSqlParam> parametros)
    {
        var target = semantic.Find(ex.TargetEntityKey)
            ?? throw new InvalidOperationException($"La existencia apunta a una entidad desconocida: '{ex.TargetEntityKey}'.");
        var targetEt = Et(target.ClrType);
        var alias = "x" + exIdx;
        var fkCol = Col(targetEt, ex.TargetProperty);
        var localCol = Col(baseEt, ex.LocalProperty);

        var sb = new StringBuilder();
        sb.Append($"EXISTS (SELECT 1 FROM {TableRef(targetEt)} AS {alias} WHERE {alias}.{Q(fkCol)} = t0.{Q(localCol)}");
        if (EsTenantScoped(target))
        {
            sb.Append($" AND {alias}.{Q(TenantColumn(targetEt))} = {TenantParam}");
        }
        // Rango de fecha (opcional): solo si el parametro ya fue resuelto a 2 valores concretos.
        if (ex.FechaCampoRef is { } fechaRef && string.IsNullOrWhiteSpace(ex.ParamClave)
            && ex.Valores is { Count: >= 2 } vals)
        {
            var field = FindFieldAug(target, fechaRef)
                ?? throw new InvalidOperationException($"Campo de fecha desconocido '{fechaRef}' en la existencia '{ex.TargetEntityKey}'.");
            var expr = Expr(alias, target.ClrType, field);
            // Mismo criterio que los filtros: DateTime con fechas sin hora -> hora local Colombia
            // y tope exclusivo del dia siguiente (el ultimo dia queda completo).
            sb.Append($" AND {CondicionRango(expr, field.Kind, vals, 0, 1, ref pIdx, parametros)}");
        }
        // Restriccion por FORMATO relacionado (opcional): el destino (p.ej. la HC) debe haberse
        // diligenciado con un formato que, en Relaciones de formularios, apunte como ORIGEN a un
        // FormDefinition con este Codigo (p.ej. "PP-FO-46" = Barthel). Subconsulta tenant-scoped,
        // relaciones activas, cualquier tipo. Alias r{idx}/d{idx} para no chocar entre existencias.
        if (!string.IsNullOrWhiteSpace(ex.FormatoRelDestinoCodigo))
        {
            var relEt = Et(typeof(Visal.Domain.Entities.RelacionFormulario));
            var formEt = Et(typeof(Visal.Domain.Entities.FormDefinition));
            var formDefCol = Col(targetEt, nameof(Visal.Domain.Entities.HistoriaClinica.FormDefinitionId));
            var origenCol = Col(relEt, nameof(Visal.Domain.Entities.RelacionFormulario.FormularioOrigenId));
            var destinoCol = Col(relEt, nameof(Visal.Domain.Entities.RelacionFormulario.FormularioDestinoId));
            var activoCol = Col(relEt, nameof(Visal.Domain.Entities.RelacionFormulario.Activo));
            var relTenantCol = TenantColumn(relEt);
            var formIdCol = Col(formEt, nameof(Visal.Domain.Entities.FormDefinition.Id));
            var codigoCol = Col(formEt, nameof(Visal.Domain.Entities.FormDefinition.Codigo));
            var formTenantCol = TenantColumn(formEt);
            var rAlias = "r" + exIdx;
            var dAlias = "d" + exIdx;
            var pCode = $"@p{pIdx++}";
            parametros.Add(new ReporteSqlParam(pCode[1..], ex.FormatoRelDestinoCodigo!, DbType.String));
            sb.Append(
                $" AND {alias}.{Q(formDefCol)} IN (SELECT {rAlias}.{Q(origenCol)} " +
                $"FROM {TableRef(relEt)} AS {rAlias} " +
                $"JOIN {TableRef(formEt)} AS {dAlias} ON {dAlias}.{Q(formIdCol)} = {rAlias}.{Q(destinoCol)} " +
                $"WHERE {dAlias}.{Q(codigoCol)} = {pCode} AND {rAlias}.{Q(activoCol)} = TRUE " +
                $"AND {rAlias}.{Q(relTenantCol)} = {TenantParam} AND {dAlias}.{Q(formTenantCol)} = {TenantParam})");
        }
        sb.Append(')');
        return sb.ToString();
    }

    private string Condicion(Resuelto r, ReporteFiltroDef f, ref int pIdx, List<ReporteSqlParam> parametros)
    {
        switch (f.Op)
        {
            case ReporteFiltroOp.IsNull:
                return $"{r.Expr} IS NULL";
            case ReporteFiltroOp.NotNull:
                return $"{r.Expr} IS NOT NULL";
        }

        var valores = f.Valores ?? [];
        switch (f.Op)
        {
            case ReporteFiltroOp.Eq:
                return $"{r.Expr} = {AddParam(valores, 0, r.Field.Kind, ref pIdx, parametros)}";
            case ReporteFiltroOp.Neq:
                return $"{r.Expr} <> {AddParam(valores, 0, r.Field.Kind, ref pIdx, parametros)}";
            case ReporteFiltroOp.Gte:
                // DateTime con fecha sin hora: limite inferior en hora local (00:00 del dia).
                return r.Field.Kind == ReportFieldKind.DateTime && FechaSola(valores, 0)
                    ? $"{r.Expr} >= {AddParam(valores, 0, r.Field.Kind, ref pIdx, parametros, RangoLimite.InicioDia)}"
                    : $"{r.Expr} >= {AddParam(valores, 0, r.Field.Kind, ref pIdx, parametros)}";
            case ReporteFiltroOp.Lte:
                // DateTime con fecha sin hora: tope EXCLUSIVO del dia siguiente (incluye el dia completo).
                return r.Field.Kind == ReportFieldKind.DateTime && FechaSola(valores, 0)
                    ? $"{r.Expr} < {AddParam(valores, 0, r.Field.Kind, ref pIdx, parametros, RangoLimite.FinDiaExclusivo)}"
                    : $"{r.Expr} <= {AddParam(valores, 0, r.Field.Kind, ref pIdx, parametros)}";
            case ReporteFiltroOp.Contains:
                {
                    var p = $"@p{pIdx++}";
                    var raw = valores.Count > 0 ? valores[0] : "";
                    parametros.Add(new ReporteSqlParam(p[1..], $"%{raw}%", DbType.String));
                    return $"{r.Expr} ILIKE {p}";
                }
            case ReporteFiltroOp.Between:
                {
                    if (valores.Count < 2)
                    {
                        throw new InvalidOperationException("El filtro BETWEEN requiere dos valores.");
                    }
                    return CondicionRango(r.Expr, r.Field.Kind, valores, 0, 1, ref pIdx, parametros);
                }
            case ReporteFiltroOp.In:
                {
                    if (valores.Count == 0)
                    {
                        throw new InvalidOperationException("El filtro IN requiere al menos un valor.");
                    }
                    var ps = new List<string>();
                    for (var i = 0; i < valores.Count; i++)
                    {
                        ps.Add(AddParam(valores, i, r.Field.Kind, ref pIdx, parametros));
                    }
                    return $"{r.Expr} IN ({string.Join(", ", ps)})";
                }
            default:
                throw new InvalidOperationException($"Operador de filtro no soportado: {f.Op}.");
        }
    }

    // Emite la condicion de rango sobre expr. Para un campo DateTime con AMBOS limites en fecha SIN
    // hora, usa hora local Colombia y tope superior EXCLUSIVO (dia siguiente), de modo que el ultimo
    // dia quede COMPLETO: expr >= @desde AND expr < @hasta. En cualquier otro caso (campos Date, o
    // fechas con hora explicita), conserva el BETWEEN inclusivo de siempre.
    private static string CondicionRango(
        string expr, ReportFieldKind kind, IReadOnlyList<string> valores, int idxDesde, int idxHasta,
        ref int pIdx, List<ReporteSqlParam> parametros)
    {
        if (kind == ReportFieldKind.DateTime && FechaSola(valores, idxDesde) && FechaSola(valores, idxHasta))
        {
            var desde = AddParam(valores, idxDesde, kind, ref pIdx, parametros, RangoLimite.InicioDia);
            var hasta = AddParam(valores, idxHasta, kind, ref pIdx, parametros, RangoLimite.FinDiaExclusivo);
            return $"{expr} >= {desde} AND {expr} < {hasta}";
        }
        var p0 = AddParam(valores, idxDesde, kind, ref pIdx, parametros);
        var p1 = AddParam(valores, idxHasta, kind, ref pIdx, parametros);
        return $"{expr} BETWEEN {p0} AND {p1}";
    }

    // Un valor de filtro es "fecha sin hora" si no trae componente horaria (sin ':'), p.ej.
    // "2026-10-01". Esos valores, sobre un campo DateTime, se anclan a la hora local (ver CondicionRango).
    private static bool FechaSola(IReadOnlyList<string> valores, int idx) =>
        idx < valores.Count && !string.IsNullOrWhiteSpace(valores[idx]) && !valores[idx].Contains(':');

    private static string AddParam(
        IReadOnlyList<string> valores, int idx, ReportFieldKind kind, ref int pIdx, List<ReporteSqlParam> parametros,
        RangoLimite limite = RangoLimite.Exacto)
    {
        if (idx >= valores.Count)
        {
            throw new InvalidOperationException("Faltan valores para el filtro.");
        }
        var name = $"p{pIdx++}";
        var (value, type) = Coerce(kind, valores[idx], limite);
        parametros.Add(new ReporteSqlParam(name, value, type));
        return "@" + name;
    }

    // Limite de un valor de filtro de fecha/hora. Para un campo DateTime con fecha SIN hora, decide
    // como se ancla a la hora local: inicio del dia (00:00 local) o inicio del dia SIGUIENTE (tope
    // superior EXCLUSIVO), de modo que un rango incluya el ultimo dia COMPLETO. Exacto = comparacion
    // puntual (se conserva el comportamiento previo).
    private enum RangoLimite { Exacto, InicioDia, FinDiaExclusivo }

    // Offset fijo de Colombia (America/Bogota, sin horario de verano). Coincide con ZonaLocal usado
    // en las derivaciones SQL. Se usa para interpretar en hora LOCAL las fechas de filtro (que llegan
    // SIN zona, p.ej. "2026-10-01") antes de compararlas contra columnas timestamptz (en UTC).
    private static readonly TimeSpan OffsetLocal = TimeSpan.FromHours(-5);

    private static (object? Value, DbType Type) Coerce(ReportFieldKind kind, string raw, RangoLimite limite = RangoLimite.Exacto)
    {
        raw = raw?.Trim() ?? "";
        return kind switch
        {
            ReportFieldKind.Integer => (long.Parse(raw, CultureInfo.InvariantCulture), DbType.Int64),
            ReportFieldKind.Number => (decimal.Parse(raw, CultureInfo.InvariantCulture), DbType.Decimal),
            ReportFieldKind.Bool => (ParseBool(raw), DbType.Boolean),
            ReportFieldKind.Guid => (Guid.Parse(raw), DbType.Guid),
            ReportFieldKind.Date => (DateOnly.Parse(raw, CultureInfo.InvariantCulture), DbType.Date),
            ReportFieldKind.DateTime => (CoerceDateTime(raw, limite), DbType.DateTime),
            _ => (raw, DbType.String),
        };
    }

    // Convierte un valor de filtro a un instante UTC para comparar contra una columna DateTime
    // (timestamptz, almacenada en UTC). Si el valor trae fecha SIN hora, se interpreta en hora LOCAL
    // Colombia (-05:00): inicio = 00:00 local del dia; fin exclusivo = 00:00 local del dia SIGUIENTE
    // (para que el ultimo dia quede completo). Si trae hora explicita, o la comparacion es puntual
    // (Exacto), se conserva el comportamiento previo (se asume UTC).
    private static DateTime CoerceDateTime(string raw, RangoLimite limite)
    {
        var tieneHora = raw.Contains(':');
        if (!tieneHora && limite != RangoLimite.Exacto)
        {
            var d = DateOnly.Parse(raw, CultureInfo.InvariantCulture);
            if (limite == RangoLimite.FinDiaExclusivo) { d = d.AddDays(1); }
            return new DateTimeOffset(d.Year, d.Month, d.Day, 0, 0, 0, OffsetLocal).UtcDateTime;
        }
        return DateTime.Parse(raw, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }

    private static bool ParseBool(string raw) => raw.ToLowerInvariant() switch
    {
        "true" or "1" or "si" or "sí" or "yes" or "t" => true,
        _ => false,
    };

    // ================= alias de cruces =================

    /// <summary>Un cruce usado por la hoja: ruta ("paciente" o "paciente.sede"), su alias SQL, el alias
    /// del padre al que se une (t0 = base) y las entidades padre/destino.</summary>
    private sealed record Cruce(string Ruta, string Alias, string AliasPadre, ReportableRelationDef Relacion,
        ReportableEntityDef Padre, ReportableEntityDef Destino);

    /// <summary>Cruces de una hoja: en orden de ruta (padre antes que hijo) y por ruta.</summary>
    private sealed class Cruces
    {
        public List<Cruce> EnOrden { get; } = new();
        public Dictionary<string, Cruce> PorRuta { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private Cruces AsignarAliasDeCruces(ReportableEntityDef baseEntity, ReporteHojaDef hoja)
    {
        var refs = new List<string>();
        refs.AddRange(hoja.Columnas.Select(c => c.CampoRef));
        refs.AddRange(hoja.GroupBy.Select(c => c.CampoRef));
        refs.AddRange(hoja.Filtros.Select(c => c.CampoRef));
        refs.AddRange(hoja.Orden.Select(c => c.CampoRef));
        refs.AddRange(hoja.Agregados.Where(a => a.CampoRef is not null).Select(a => a.CampoRef!));

        var cruces = new Cruces();
        var i = 1;
        foreach (var rf in refs)
        {
            var (relPath, _) = PartirRef(rf);
            if (relPath is null)
            {
                continue;
            }
            // Recorre la ruta nivel por nivel ("paciente", luego "paciente.sede"), validando cada
            // cruce sobre la entidad alcanzada y dando alias solo a los que aun no lo tienen.
            var padre = baseEntity;
            var aliasPadre = "t0";
            var ruta = "";
            foreach (var relKey in relPath.Split('.'))
            {
                ruta = ruta.Length == 0 ? relKey : ruta + "." + relKey;
                if (!cruces.PorRuta.TryGetValue(ruta, out var c))
                {
                    var rel = padre.FindRelation(relKey)
                        ?? throw new InvalidOperationException($"Cruce desconocido '{ruta}' en la entidad '{baseEntity.Key}'.");
                    var destino = semantic.Find(rel.TargetEntityKey)
                        ?? throw new InvalidOperationException($"El cruce '{ruta}' apunta a una entidad desconocida: '{rel.TargetEntityKey}'.");
                    c = new Cruce(ruta, "t" + i++, aliasPadre, rel, padre, destino);
                    cruces.PorRuta[ruta] = c;
                    cruces.EnOrden.Add(c);
                }
                padre = c.Destino;
                aliasPadre = c.Alias;
            }
        }
        return cruces;
    }

    // "campo" -> (null, campo); "paciente.nombre" -> ("paciente", nombre);
    // "paciente.sede.nombre" -> ("paciente.sede", nombre): la ruta es todo menos el ultimo segmento.
    private static (string? RelPath, string FieldKey) PartirRef(string campoRef)
    {
        if (string.IsNullOrWhiteSpace(campoRef))
        {
            throw new InvalidOperationException("Referencia de campo vacia.");
        }
        var dot = campoRef.LastIndexOf('.');
        return dot < 0 ? (null, campoRef) : (campoRef[..dot], campoRef[(dot + 1)..]);
    }

    // ================= metamodelo EF (nombres fisicos) =================

    private IEntityType Et(Type clr) =>
        Model.FindEntityType(clr)
        ?? throw new InvalidOperationException($"El tipo {clr.Name} no esta mapeado en el modelo de EF.");

    private static string TableRef(IEntityType et)
    {
        var table = et.GetTableName()
            ?? throw new InvalidOperationException($"La entidad {et.Name} no tiene tabla mapeada.");
        var schema = et.GetSchema();
        return string.IsNullOrEmpty(schema) ? Q(table) : $"{Q(schema)}.{Q(table)}";
    }

    private static string Col(IEntityType et, string propertyName)
    {
        var prop = et.FindProperty(propertyName)
            ?? throw new InvalidOperationException($"La propiedad {propertyName} no existe en {et.Name}.");
        var table = et.GetTableName()!;
        var so = StoreObjectIdentifier.Table(table, et.GetSchema());
        return prop.GetColumnName(so)
            ?? throw new InvalidOperationException($"No se pudo resolver la columna de {et.Name}.{propertyName}.");
    }

    private string TenantColumn(IEntityType et) => Col(et, TenantProperty);

    private static bool EsTenantScoped(ReportableEntityDef e) =>
        typeof(ITenantScoped).IsAssignableFrom(e.ClrType);

    private static string Q(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
}
