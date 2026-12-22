using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Application.Tenancy.Reportes;
using Visal.Infrastructure.Persistence;
using Xunit;

namespace Visal.Application.Tests.Reportes;

/// <summary>
/// Valida el plano del CENSO (Ola 4): que sus cuatro hojas referencian solo campos/cruces
/// que existen en el modelo semantico y producen SQL valido (con filtro de tenant). Es la
/// red de seguridad contra typos en las keys del blueprint. No toca la BD.
/// </summary>
public sealed class CensoBlueprintTests
{
    private static ReporteSqlGenerator Generador()
    {
        var opts = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql("Host=localhost;Database=visal_test;Username=x;Password=y")
            .UseSnakeCaseNamingConvention()
            .Options;
        var db = new VisalDbContext(opts, new FakeTenant { TenantId = Guid.NewGuid() });
        return new ReporteSqlGenerator(db, new ReportSemanticModel(), new FakeReporteCamposDinamicos());
    }

    [Fact]
    public void Las_cuatro_hojas_del_censo_generan_sql_valido_con_filtro_de_tenant()
    {
        var req = CensoBlueprint.Crear();
        Assert.Equal("Censo 2026", req.Nombre);
        Assert.Equal(6, req.Hojas.Count);

        var gen = Generador();
        foreach (var hoja in req.Hojas)
        {
            var q = gen.Generar(hoja); // lanza si alguna key no existe en el catalogo
            Assert.Contains("@_tenantId", q.Sql);
            Assert.NotEmpty(q.Columnas);
        }
    }

    [Fact]
    public void El_censo_declara_parametros_de_sede_y_rango_de_fechas()
    {
        var req = CensoBlueprint.Crear();
        Assert.NotNull(req.Parametros);
        Assert.Contains(req.Parametros!, p => p.Clave == "sede" && p.Fuente == ReporteParametroFuente.Sedes);
        Assert.Contains(req.Parametros!, p => p.Clave == "rango_fecha" && p.Tipo == ReporteParametroTipo.RangoFecha);
    }

    [Fact]
    public void Los_filtros_parametrizados_se_omiten_sin_valor_y_aplican_al_resolver()
    {
        var req = CensoBlueprint.Crear();
        var gen = Generador();

        // Sin resolver: los filtros enlazados a parametro se omiten (solo el filtro de tenant).
        var baseSinParams = req.Hojas.Single(h => h.Nombre == "Base de Pacientes");
        Assert.DoesNotContain("BETWEEN", gen.Generar(baseSinParams).Sql);

        // Al resolver con valores: aparece el rango y la condicion de sede. El rango de atendidos
        // es sobre historia.fecha_atencion (DateTime): hora local y tope exclusivo, sin BETWEEN.
        var valores = new Dictionary<string, IReadOnlyList<string>>
        {
            ["sede"] = [Guid.NewGuid().ToString()],
            ["rango_fecha"] = ["2026-01-01", "2026-01-31"],
        };
        var resuelto = ReporteParametros.Resolver(new ReportePackDef(req.Nombre, req.Hojas), valores);
        var baseConParams = resuelto.Hojas.Single(h => h.Nombre == "Base de Pacientes");
        var sql = gen.Generar(baseConParams).Sql;
        Assert.Contains("\"fecha_atencion\" >= @", sql);
        Assert.Contains("\"fecha_atencion\" < @", sql);
        Assert.DoesNotContain("BETWEEN", sql);
        Assert.Contains("sede_atencion_id", sql);
    }

    [Fact]
    public void Base_de_pacientes_solo_atendidos_via_existencia_de_historia_clinica()
    {
        var req = CensoBlueprint.Crear();
        var baseHoja = req.Hojas.Single(h => h.Nombre == "Base de Pacientes");

        // Solo atendidos: existencia (EXISTS) hacia la Historia Clinica, acotable por fecha_atencion.
        var ex = Assert.Single(baseHoja.Existencias!, e => e.FechaCampoRef == "fecha_atencion");
        Assert.Equal("historia", ex.TargetEntityKey);
        Assert.Equal("fecha_atencion", ex.FechaCampoRef);
        Assert.Equal("rango_fecha", ex.ParamClave);

        // Ya NO se filtra por fecha_ingreso (ni por un campo de fecha del propio paciente).
        Assert.DoesNotContain(baseHoja.Filtros, f => f.CampoRef == "fecha_ingreso" && f.Op == ReporteFiltroOp.Between);

        // Sin rango: EXISTS sobre historias_clinicas, sin BETWEEN (todo lo atendido).
        var sqlSinRango = Generador().Generar(baseHoja).Sql;
        Assert.Contains("EXISTS", sqlSinRango);
        Assert.Contains("historias_clinicas", sqlSinRango);
        Assert.DoesNotContain("BETWEEN", sqlSinRango);

        // Con rango resuelto: el rango aparece DENTRO del EXISTS (acota por fecha de atencion).
        // fecha_atencion es DateTime -> hora local Colombia y tope EXCLUSIVO del dia siguiente,
        // para que el ultimo dia del rango quede completo (mismo criterio que los filtros).
        var valores = new Dictionary<string, IReadOnlyList<string>>
        {
            ["rango_fecha"] = ["2026-01-01", "2026-01-31"],
        };
        var resuelto = ReporteParametros.Resolver(new ReportePackDef(req.Nombre, req.Hojas), valores);
        var baseConRango = resuelto.Hojas.Single(h => h.Nombre == "Base de Pacientes");
        var sqlConRango = Generador().Generar(baseConRango).Sql;
        Assert.Contains("EXISTS", sqlConRango);
        Assert.Contains("\"fecha_atencion\" >= @", sqlConRango);
        Assert.Contains("\"fecha_atencion\" < @", sqlConRango);
        Assert.DoesNotContain("BETWEEN", sqlConRango);
        var q = Generador().Generar(baseConRango);
        Assert.Contains(q.Parametros, p => p.Value is DateTime d && d == new DateTime(2026, 1, 1, 5, 0, 0, DateTimeKind.Utc));
        Assert.Contains(q.Parametros, p => p.Value is DateTime d && d == new DateTime(2026, 2, 1, 5, 0, 0, DateTimeKind.Utc));
    }

    [Fact]
    public void La_hoja_de_mortalidad_cuenta_fallecidos_por_mes()
    {
        var hoja = CensoBlueprint.Crear().Hojas.Single(h => h.Nombre == "Indice de Mortalidad");
        Assert.Equal(ReporteHojaModo.Agregado, hoja.Modo);
        Assert.Contains(hoja.GroupBy, g => g.CampoRef == "mes_fallecimiento");
        Assert.Contains(hoja.Agregados, a => a.Func == ReporteAgregadoFunc.Count);
        Assert.Contains(hoja.Filtros, f => f.CampoRef == "estado" && f.Op == ReporteFiltroOp.Eq);
        // Genera SQL valido con el filtro de tenant.
        var sql = Generador().Generar(hoja).Sql;
        Assert.Contains("@_tenantId", sql);
    }

    [Fact]
    public void El_consolidado_es_una_matriz_de_encuesta_fiel()
    {
        var consolidado = CensoBlueprint.Crear().Hojas.Single(h => h.Nombre == "Consolidado Encuesta");
        Assert.Null(consolidado.Pivote);
        Assert.NotNull(consolidado.Matriz);

        // La consulta base trae (mes, pregunta4, pregunta5) en ese orden, acotada a llamadas efectivas.
        Assert.Equal(ReporteHojaModo.Detalle, consolidado.Modo);
        Assert.Equal(["mes", "pregunta4", "pregunta5"], consolidado.Columnas.Select(c => c.CampoRef));
        Assert.Contains(consolidado.Filtros, f => f.CampoRef == "estado" && f.Op == ReporteFiltroOp.Eq);

        var m = consolidado.Matriz!;
        Assert.Equal(0, m.ColMes);
        Assert.Equal(1, m.ColP4);
        Assert.Equal(2, m.ColP5);
        Assert.Equal(5, m.BloqueP4.Cubos.Count);
        Assert.Equal(5, m.BloqueP5.Cubos.Count);
        Assert.Equal("Definitivamente Si", m.BloqueP5.Cubos[0].Etiqueta);
        Assert.Equal("Llamadas Efectivas", m.TituloTotal);
    }

    [Fact]
    public void La_matriz_arma_conteo_y_porcentaje_por_mes()
    {
        var consolidado = CensoBlueprint.Crear().Hojas.Single(h => h.Nombre == "Consolidado Encuesta");
        // Marzo 2026 (202603): 3 llamadas -> P4: dos "5" y un "4"; P5: tres "Definitivamente Si" (5).
        var crudo = new ReporteHojaResultado(
            "Consolidado Encuesta",
            ["Mes", "P4", "P5"],
            new List<IReadOnlyList<object?>>
            {
                new object?[] { 202603, 5, 5 },
                new object?[] { 202603, 5, 5 },
                new object?[] { 202603, 4, 5 },
            });

        var r = ReporteMatrizEncuesta.Aplicar(consolidado, crudo);

        // Cabecera de dos niveles: grupo (esquina + 2 bloques + total) y columnas.
        Assert.NotNull(r.GruposColumna);
        Assert.Equal(4, r.GruposColumna!.Count);
        Assert.Equal(10, r.GruposColumna[1].Span); // bloque P4 = 5 cubos * (conteo+%)
        // Columnas: Mes + 10 (P4) + 10 (P5) + total vacio = 22.
        Assert.Equal(22, r.Columnas.Count);

        var fila = Assert.Single(r.Filas);
        Assert.Equal("Marzo 2026", fila[0]);
        Assert.Equal(2, fila[1]);                 // conteo "5" de P4
        Assert.Equal(66.7, (double)fila[2]!);     // 2/3
        Assert.Equal(1, fila[3]);                 // conteo "4" de P4
        Assert.Equal(3, fila[^1]);                // Llamadas Efectivas
    }

    [Fact]
    public void Base_de_pacientes_restringe_siempre_al_programa_barthel_como_condicion_fija()
    {
        var req = CensoBlueprint.Crear();

        // El Barthel NO es un parametro opcional: no existe ningun parametro booleano de ejecucion.
        Assert.DoesNotContain(req.Parametros!, p => p.Clave == "solo_barthel");

        // La hoja "Base de Pacientes" trae la existencia Barthel como condicion FIJA: destino PP-FO-46,
        // SIN toggle (siempre aplica) y SIN fecha (en la vida).
        var baseHoja = req.Hojas.Single(h => h.Nombre == "Base de Pacientes");
        var barthel = Assert.Single(baseHoja.Existencias!, e => e.FormatoRelDestinoCodigo == "PP-FO-46");
        Assert.Null(barthel.ToggleParamClave);
        Assert.Null(barthel.FechaCampoRef);

        // SIN resolver ningun parametro: la condicion ya esta en el SQL (subconsulta a
        // relaciones_formulario + form_definitions) y el codigo Barthel viaja parametrizado.
        var qSinParams = Generador().Generar(baseHoja);
        Assert.Contains("relaciones_formulario", qSinParams.Sql);
        Assert.Contains("form_definitions", qSinParams.Sql);
        Assert.Contains(qSinParams.Parametros, p => Equals(p.Value, "PP-FO-46"));

        // Tras resolver sede + rango: la condicion Barthel sigue presente (no se descarta nunca).
        var resuelto = ReporteParametros.Resolver(
            new ReportePackDef(req.Nombre, req.Hojas),
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["sede"] = [Guid.NewGuid().ToString()],
                ["rango_fecha"] = ["2026-01-01", "2026-01-31"],
            });
        var q = Generador().Generar(resuelto.Hojas.Single(h => h.Nombre == "Base de Pacientes"));
        Assert.Contains("relaciones_formulario", q.Sql);
        Assert.Contains(q.Parametros, p => Equals(p.Value, "PP-FO-46"));
    }

    [Fact]
    public void La_columna_contrato_sale_del_contrato_principal_de_la_lista_no_del_escalar_en_desuso()
    {
        // El campo contrato_principal de paciente NO lee la columna escalar (en desuso / nula): trae
        // el codigo del contrato principal (orden=1) via subconsulta a paciente_contratos ->
        // contratos_aseguradora, acotada por tenant. ("Ingreso de Pacientes" muestra el contrato DEL
        // EVENTO de cada referencia: ver La_hoja_de_ingreso_sale_del_historico_de_referencias.)
        var hoja = ReporteHojaDef.Detalle("Contratos", "paciente", [new("contrato_principal", "Contrato")], []);
        var sql = Generador().Generar(hoja).Sql;
        Assert.Contains("paciente_contratos", sql);
        Assert.Contains("contratos_aseguradora", sql);
        Assert.Contains("codigo_contrato", sql);      // codigo del contrato (ContratoAseguradora)
        Assert.Contains("LIMIT 1", sql);              // un solo contrato por fila (no multiplica)
        // Ya no lee el escalar en desuso Paciente.ContratoPrincipal.
        Assert.DoesNotContain("contrato_principal", sql);
    }

    [Fact]
    public void Base_de_pacientes_no_lleva_mes_de_ingreso_ni_contrato()
    {
        var hoja = CensoBlueprint.Crear().Hojas.Single(h => h.Nombre == "Base de Pacientes");
        Assert.Equal(["numero_documento", "fecha_ingreso", "fecha_egreso", "estado", "ips_comenta.nombre"],
            hoja.Columnas.Take(5).Select(c => c.CampoRef));
        Assert.DoesNotContain(hoja.Columnas, c => c.CampoRef is "mes_ingreso" or "contrato_principal");
    }

    [Fact]
    public void La_hoja_de_ingreso_sale_del_historico_de_referencias()
    {
        // Una fila por EVENTO: base = paciente_referencias; su ingreso por cruce inverso 1:1 (LATERAL,
        // el mas reciente) y los datos del paciente / su sede por cruces de 2 niveles. Cada join va
        // acotado por tenant y el contrato es el del evento (contrato_aseguradora_id), no el de la ficha.
        var hoja = CensoBlueprint.Crear().Hojas.Single(h => h.Nombre == "Ingreso de Pacientes");
        Assert.Equal("referencia_paciente", hoja.EntidadKey);
        Assert.Equal("sla_minutos", hoja.Columnas[0].CampoRef); // la hoja arranca en Mins: sin la columna "Mes"
        Assert.DoesNotContain(hoja.Columnas, c => c.CampoRef == "mes_comentan");
        var sql = Generador().Generar(hoja).Sql;

        Assert.Contains("FROM \"paciente_referencias\" AS t0", sql);
        Assert.Contains("LEFT JOIN LATERAL (SELECT", sql);
        Assert.Contains("\"paciente_ingresos_pad\"", sql);
        Assert.Contains("\"referencia_id\" = t0.\"id\"", sql);
        Assert.Contains("\"contrato_aseguradora_id\"", sql);
        Assert.Contains("\"sede_atencion_id\"", sql);
        Assert.Contains("t0.\"tenant_id\" = @_tenantId", sql);
        Assert.DoesNotContain("paciente_contratos", sql);
        // 8 cruces (paciente, sede, ips, contrato, clasificacion, ingreso, motivo, departamento): todos
        // los de tablas de tenant llevan su filtro; solo "departamento" es catalogo global (DIVIPOLA).
        // Base + 7 cruces de tenant = 8 filtros: ninguna fuga entre agencias por los cruces anidados.
        var joins = System.Text.RegularExpressions.Regex.Matches(sql, "JOIN").Count;
        var tenants = System.Text.RegularExpressions.Regex.Matches(sql, "\"tenant_id\" = @_tenantId").Count;
        Assert.Equal(8, joins);
        Assert.Equal(8, tenants);
    }

    [Fact]
    public void El_bloque_p5_del_consolidado_usa_exactamente_las_opciones_nps()
    {
        var consolidado = CensoBlueprint.Crear().Hojas.Single(h => h.Nombre == "Consolidado Encuesta");
        var cubos = consolidado.Matriz!.BloqueP5.Cubos;

        // El bloque P5 del Consolidado (ordinal crudo -> etiqueta) debe coincidir EXACTO con la fuente
        // unica NpsRecomendacion.Opciones, la misma que alimenta el CASE de pregunta5_texto en la hoja
        // de Satisfaccion. Asi las tres representaciones de la pregunta 5 no pueden divergir.
        var esperado = Visal.Application.Voz.NpsRecomendacion.Opciones;
        Assert.Equal(esperado.Length, cubos.Count);
        for (var i = 0; i < esperado.Length; i++)
        {
            Assert.Equal(esperado[i].Valor, cubos[i].Valor);
            Assert.Equal(esperado[i].Etiqueta, cubos[i].Etiqueta);
        }
    }

    private sealed class FakeTenant : ITenantContext
    {
        public Guid? TenantId { get; set; }
        public Guid? UserId { get; set; }
        public Guid? SucursalId { get; set; }
    }
}
