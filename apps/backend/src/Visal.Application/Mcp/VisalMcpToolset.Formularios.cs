using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Tenancy;
using Visal.Application.Tenancy.Forms;

namespace Visal.Application.Mcp;

/// <summary>IMP-146: herramientas de Formularios (permiso "formularios"). Nunca borran un formulario.</summary>
public sealed partial class VisalMcpToolset
{
    private const string ArgFormulario = "\"formulario\":{\"type\":\"string\",\"description\":\"Id, codigo (ej. HC-FO-08) o codigo secundario del formulario\"}";
    private const string PrefillVacio = "{\"routes\":[]}";
    private const string ArgMotivo = "\"motivo\":{\"type\":\"string\",\"description\":\"Por que se hace el cambio (queda en la version y en la auditoria)\"}";

    private IEnumerable<Herramienta> HerramientasFormularios()
    {
        yield return new Herramienta(new McpToolSpec("listar_formularios",
            "Lista los formularios (historias clinicas, notas, formatos) de la entidad con codigo, nombre, version, tipo y si estan activos.",
            """{"type":"object","properties":{"buscar":{"type":"string","description":"Texto en codigo o nombre"},"tipo":{"type":"string"},"solo_activos":{"type":"boolean"}}}""",
            ReadOnly: true), PermisoFormularios, ListarFormulariosAsync);

        yield return new Herramienta(new McpToolSpec("ver_formulario",
            "Devuelve un formulario completo: propiedades, schema_json (arbol de secciones y campos) y prefill_routes_json (rutas de prellenado).",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"incluir_esquema\":{\"type\":\"boolean\",\"description\":\"Por defecto true\"}},\"required\":[\"formulario\"]}",
            ReadOnly: true), PermisoFormularios, VerFormularioAsync);

        yield return new Herramienta(new McpToolSpec("ver_campos",
            "Lista plana de los nodos del formulario (secciones, campos, textos) con id, tipo, name, etiqueta, ruta y sus propiedades. Usa el id o el name para editar.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + "},\"required\":[\"formulario\"]}",
            ReadOnly: true), PermisoFormularios, VerCamposAsync);

        yield return new Herramienta(new McpToolSpec("describir_componentes",
            "Catalogo auto-descriptivo del motor de formularios: propiedades validas de un nodo (campo/seccion/texto), de columnas de tabla, de reglas visibleWhen y del encabezado; valores usados hoy en la entidad (fieldType, catalog, etc.) y fuentes de prellenado (prefill) con sus campos.",
            """{"type":"object","properties":{}}""", ReadOnly: true), PermisoFormularios, DescribirComponentesAsync);

        yield return new Herramienta(new McpToolSpec("crear_formulario",
            "Crea un formulario nuevo (version 1.0). Por defecto queda INACTIVO hasta que lo actives.",
            "{\"type\":\"object\",\"properties\":{\"codigo\":{\"type\":\"string\"},\"nombre\":{\"type\":\"string\"},\"tipo\":{\"type\":\"string\"},\"codigo_secundario\":{\"type\":\"string\"},\"activo\":{\"type\":\"boolean\"},\"schema_json\":{\"type\":\"string\",\"description\":\"Arbol JSON {header?, children:[...]}; opcional\"},\"prefill_routes_json\":{\"type\":\"string\"},\"formato_evolucion_codigo\":{\"type\":\"string\"},\"meses_puente\":{\"type\":\"integer\"}," + ArgMotivo + "},\"required\":[\"codigo\",\"nombre\",\"motivo\"]}",
            ReadOnly: false), PermisoFormularios, CrearFormularioAsync);

        yield return new Herramienta(new McpToolSpec("editar_propiedades_formulario",
            "Cambia propiedades del formulario: nombre, codigo, codigo_secundario, tipo, activo (activar/inactivar), formato_evolucion_codigo, meses_puente. Sube la version.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"nombre\":{\"type\":\"string\"},\"codigo\":{\"type\":\"string\"},\"codigo_secundario\":{\"type\":\"string\"},\"tipo\":{\"type\":\"string\"},\"activo\":{\"type\":\"boolean\"},\"formato_evolucion_codigo\":{\"type\":\"string\",\"description\":\"Vacio para quitarlo\"},\"meses_puente\":{\"type\":\"integer\",\"description\":\"0 para quitarlo\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"motivo\"]}",
            ReadOnly: false), PermisoFormularios, EditarPropiedadesAsync);

        yield return new Herramienta(new McpToolSpec("reemplazar_esquema",
            "Reemplaza el schema_json completo del formulario (header + children). Valida el arbol antes de guardar. Sube la version; la anterior queda guardada.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"schema_json\":{\"type\":\"string\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"schema_json\",\"motivo\"]}",
            ReadOnly: false, Destructive: true), PermisoFormularios, ReemplazarEsquemaAsync);

        yield return new Herramienta(new McpToolSpec("editar_campo",
            "Cambia propiedades de UN nodo (campo, seccion o texto) buscado por id o name. 'propiedades' es un objeto: cada clave se asigna; null la quita. Ej: {\"required\":true,\"permiteFechaFutura\":true,\"options\":[\"SI\",\"NO\"]}. Para mover o agregar hijos usa mover_campo / agregar_campo.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"campo\":{\"type\":\"string\",\"description\":\"id o name del nodo\"},\"propiedades\":{\"type\":\"object\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"campo\",\"propiedades\",\"motivo\"]}",
            ReadOnly: false), PermisoFormularios, EditarCampoAsync);

        yield return new Herramienta(new McpToolSpec("agregar_campo",
            "Agrega un nodo nuevo (campo, seccion o texto) dentro de una seccion (o en la raiz). 'nodo' es el objeto con sus propiedades (type, label, name, fieldType...). Si no trae id se genera.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"padre\":{\"type\":\"string\",\"description\":\"id o name de la seccion destino; vacio = raiz\"},\"posicion\":{\"type\":\"integer\",\"description\":\"Indice 0..n; vacio = al final\"},\"nodo\":{\"type\":\"object\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"nodo\",\"motivo\"]}",
            ReadOnly: false), PermisoFormularios, AgregarCampoAsync);

        yield return new Herramienta(new McpToolSpec("mover_campo",
            "Mueve un nodo a otra seccion o a otra posicion.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"campo\":{\"type\":\"string\"},\"padre\":{\"type\":\"string\",\"description\":\"seccion destino; vacio = raiz\"},\"posicion\":{\"type\":\"integer\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"campo\",\"motivo\"]}",
            ReadOnly: false), PermisoFormularios, MoverCampoAsync);

        yield return new Herramienta(new McpToolSpec("quitar_campo",
            "Quita un nodo (y sus hijos) del formulario. Las historias ya diligenciadas conservan sus valores. Avisa si el campo tenia prellenado o reglas que lo usan.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"campo\":{\"type\":\"string\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"campo\",\"motivo\"]}",
            ReadOnly: false, Destructive: true), PermisoFormularios, QuitarCampoAsync);

        yield return new Herramienta(new McpToolSpec("actualizar_prefill",
            "Reemplaza las rutas de prellenado (prefill_routes_json: {routes:[{name, sourceModule, mappings:[{source, target, columnMappings?, includeCategories?}]}]}). 'target' es el name del campo. Fuentes y campos en describir_componentes. Vacio = quitar todo el prellenado.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"prefill_routes_json\":{\"type\":\"string\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"motivo\"]}",
            ReadOnly: false), PermisoFormularios, ActualizarPrefillAsync);

        yield return new Herramienta(new McpToolSpec("copiar_secciones",
            "Copia secciones de otro formulario (con sus campos y su prellenado) al final del formulario destino. Usa ver_campos del origen para los ids de seccion.",
            "{\"type\":\"object\",\"properties\":{\"destino\":{\"type\":\"string\"},\"origen\":{\"type\":\"string\"},\"secciones\":{\"type\":\"array\",\"items\":{\"type\":\"string\"},\"description\":\"ids de seccion del origen\"}," + ArgMotivo + "},\"required\":[\"destino\",\"origen\",\"secciones\",\"motivo\"]}",
            ReadOnly: false), PermisoFormularios, CopiarSeccionesAsync);

        yield return new Herramienta(new McpToolSpec("listar_versiones",
            "Versiones guardadas de un formulario (maximo 20, la mas reciente primero), con fecha, version y motivo.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + "},\"required\":[\"formulario\"]}",
            ReadOnly: true), PermisoFormularios, ListarVersionesAsync);

        yield return new Herramienta(new McpToolSpec("ver_version",
            "Contenido completo de una version guardada (schema_json y prefill).",
            """{"type":"object","properties":{"version_id":{"type":"string"}},"required":["version_id"]}""",
            ReadOnly: true), PermisoFormularios, VerVersionAsync);

        yield return new Herramienta(new McpToolSpec("restaurar_version",
            "Vuelve el formulario al contenido de una version guardada (esquema, prefill, nombre, tipo, activo). Se guarda como version NUEVA; la actual queda guardada.",
            "{\"type\":\"object\",\"properties\":{" + ArgFormulario + ",\"version_id\":{\"type\":\"string\"}," + ArgMotivo + "},\"required\":[\"formulario\",\"version_id\",\"motivo\"]}",
            ReadOnly: false, Destructive: true), PermisoFormularios, RestaurarVersionAsync);
    }

    // ---------------------------------------------------------------------------------------------
    // Lectura
    // ---------------------------------------------------------------------------------------------

    private async Task<McpToolResult> ListarFormulariosAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var buscar = a.Texto("buscar");
        var tipo = a.Texto("tipo");
        var soloActivos = a.Bool("solo_activos") ?? false;
        var lista = (await forms.ListAsync(ct))
            .Where(f => !soloActivos || f.Activo)
            .Where(f => tipo is null || string.Equals(f.Tipo, tipo, StringComparison.OrdinalIgnoreCase))
            .Where(f => buscar is null
                || f.Codigo.Contains(buscar, StringComparison.OrdinalIgnoreCase)
                || f.Nombre.Contains(buscar, StringComparison.OrdinalIgnoreCase)
                || (f.CodigoSecundario?.Contains(buscar, StringComparison.OrdinalIgnoreCase) ?? false))
            .OrderBy(f => f.Codigo)
            .Select(f => new { f.Id, f.Codigo, f.Nombre, f.Version, f.Tipo, f.Activo, codigo_secundario = f.CodigoSecundario, actualizado = f.UpdatedAt })
            .ToList();
        return Ok(new { total = lista.Count, formularios = lista });
    }

    private async Task<McpToolResult> VerFormularioAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var conEsquema = a.Bool("incluir_esquema") ?? true;
        return Ok(new
        {
            f.Id, f.Codigo, f.Nombre, f.Version, f.Tipo, f.Activo,
            codigo_secundario = f.CodigoSecundario,
            formato_evolucion_codigo = f.FormatoEvolucionCodigo,
            meses_puente = f.MesesPuente,
            schema_json = conEsquema ? f.SchemaJson : null,
            prefill_routes_json = f.PrefillRoutesJson
        });
    }

    private async Task<McpToolResult> VerCamposAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var raiz = ParsearEsquema(f.SchemaJson);
        var salida = new List<object>();
        void Recorrer(JsonArray? hijos, string ruta, string? padre)
        {
            if (hijos is null) { return; }
            var i = 0;
            foreach (var h in hijos)
            {
                if (h is not JsonObject n) { i++; continue; }
                var etiqueta = n["label"]?.ToString();
                var props = new JsonObject();
                foreach (var kv in n)
                {
                    if (kv.Key is "children" or "id" or "type" or "label" or "name") { continue; }
                    props[kv.Key] = kv.Value?.DeepClone();
                }
                salida.Add(new
                {
                    id = n["id"]?.ToString(),
                    type = n["type"]?.ToString(),
                    name = n["name"]?.ToString(),
                    label = etiqueta,
                    padre,
                    posicion = i,
                    ruta,
                    hijos = (n["children"] as JsonArray)?.Count,
                    propiedades = props
                });
                Recorrer(n["children"] as JsonArray, ruta + " > " + (etiqueta ?? n["id"]?.ToString()), n["id"]?.ToString());
                i++;
            }
        }
        Recorrer(raiz["children"] as JsonArray, f.Codigo, null);
        return Ok(new { formulario = f.Codigo, f.Version, nodos = salida, header = raiz["header"] });
    }

    private async Task<McpToolResult> DescribirComponentesAsync(Args a, McpActor actor, CancellationToken ct)
    {
        // Valores usados hoy en la entidad (para no inventar fieldType/catalog que el visor no conoce).
        var usos = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        string[] propsEnumeradas = { "type", "fieldType", "catalog", "textStyle", "textAlign", "qrSource" };
        foreach (var dto in await forms.ListAsync(ct))
        {
            var f = await forms.GetAsync(dto.Id, ct);
            if (f is null) { continue; }
            JsonObject raiz;
            try { raiz = ParsearEsquema(f.SchemaJson); } catch (ArgumentException) { continue; }
            foreach (var n in Nodos(raiz))
            {
                foreach (var p in propsEnumeradas)
                {
                    if (n[p] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                    {
                        if (!usos.TryGetValue(p, out var d)) { usos[p] = d = new Dictionary<string, int>(StringComparer.Ordinal); }
                        d[s] = d.GetValueOrDefault(s) + 1;
                    }
                }
                if (n["visibleWhen"]?["operator"] is JsonValue ov && ov.TryGetValue<string>(out var op))
                {
                    if (!usos.TryGetValue("visibleWhen.operator", out var d)) { usos["visibleWhen.operator"] = d = new Dictionary<string, int>(StringComparer.Ordinal); }
                    d[op] = d.GetValueOrDefault(op) + 1;
                }
            }
        }

        return Ok(new
        {
            esquema = "schema_json = {\"header\": {...}?, \"children\": [nodo, ...]}. Un nodo es una seccion (type=section, con children), un texto (type=text, con content) o un campo (type=field, con fieldType y name). El 'name' es la llave con que se guarda el valor en la historia y el destino del prellenado: no lo cambies en un formulario con historias si no es necesario.",
            nodo = PropiedadesDe(typeof(FormNode)),
            columna_de_tabla = PropiedadesDe(typeof(FormColumn)),
            regla_visible_when = PropiedadesDe(typeof(VisibleWhenRule)),
            encabezado = PropiedadesDe(typeof(FormHeader)),
            valores_usados_en_la_entidad = usos.ToDictionary(k => k.Key, v => v.Value.OrderByDescending(x => x.Value).ToDictionary(x => x.Key, x => x.Value)),
            prefill = new
            {
                forma = "{\"routes\":[{\"name\":\"Datos del paciente\",\"sourceModule\":\"paciente\",\"mappings\":[{\"source\":\"nombreCompleto\",\"target\":\"<name del campo>\"}]}]}",
                fuentes = PrefillSourceCatalog.Campos
            },
            version = "Cada guardado por este servidor sube la version (1.3 -> 1.4) y guarda la anterior (maximo 20 por formulario)."
        });
    }

    private async Task<McpToolResult> ListarVersionesAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var lista = await versiones.ListarAsync(f.Id, ct);
        return Ok(new
        {
            formulario = f.Codigo,
            version_actual = f.Version,
            versiones = lista.Select(v => new { version_id = v.Id, v.Version, v.Nombre, v.Activo, fecha = v.SnapshotAt, v.Motivo })
        });
    }

    private async Task<McpToolResult> VerVersionAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var v = await versiones.ObtenerAsync(a.GuidObligatorio("version_id"), ct)
            ?? throw new InvalidOperationException("Esa version no existe en esta entidad.");
        return Ok(new { version_id = v.Id, formulario_id = v.FormDefinitionId, v.Codigo, v.Nombre, v.Version, v.Tipo, v.Activo, fecha = v.SnapshotAt, v.Motivo, schema_json = v.SchemaJson, prefill_routes_json = v.PrefillRoutesJson });
    }

    // ---------------------------------------------------------------------------------------------
    // Escritura (todas suben la version y marcan la copia anterior)
    // ---------------------------------------------------------------------------------------------

    private async Task<McpToolResult> CrearFormularioAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var motivo = a.Motivo();
        var schema = a.Texto("schema_json");
        var advertencias = new List<string>();
        if (schema is not null) { schema = ValidarEsquema(ParsearEsquema(schema), advertencias); }
        var prefill = a.Texto("prefill_routes_json");
        if (prefill is not null) { prefill = ValidarPrefill(prefill); }
        var req = new SaveFormDefinitionRequest(
            null, a.TextoObligatorio("codigo"), a.TextoObligatorio("nombre"), "1.0", a.Texto("tipo"),
            schema ?? "{\"children\":[]}", a.Bool("activo") ?? false, prefill, a.Texto("codigo_secundario"),
            a.Texto("formato_evolucion_codigo"), a.Entero("meses_puente"));
        var creado = await forms.SaveAsync(req, actor.PlatformUserId, ct)
            ?? throw new InvalidOperationException("No se pudo crear el formulario.");
        return Ok(new { ok = true, creado.Id, creado.Codigo, creado.Version, creado.Activo, advertencias },
            despues: new { creado.Codigo, creado.Nombre, creado.Version, motivo });
    }

    private async Task<McpToolResult> EditarPropiedadesAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        var req = BaseRequest(f) with
        {
            Nombre = a.Texto("nombre") ?? f.Nombre,
            Codigo = a.Texto("codigo") ?? f.Codigo,
            CodigoSecundario = a.Tiene("codigo_secundario") ? a.Texto("codigo_secundario") : f.CodigoSecundario,
            Tipo = a.Tiene("tipo") ? a.Texto("tipo") : f.Tipo,
            Activo = a.Bool("activo") ?? f.Activo,
            FormatoEvolucionCodigo = a.Tiene("formato_evolucion_codigo") ? a.Texto("formato_evolucion_codigo") : f.FormatoEvolucionCodigo,
            MesesPuente = a.Tiene("meses_puente") ? a.Entero("meses_puente") : f.MesesPuente
        };
        return await GuardarAsync(f, req, actor, motivo, new List<string>(), ct);
    }

    private async Task<McpToolResult> ReemplazarEsquemaAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        var advertencias = new List<string>();
        var schema = ValidarEsquema(ParsearEsquema(a.TextoObligatorio("schema_json")), advertencias);
        AdvertirNamesPerdidos(f, schema, advertencias);
        return await GuardarAsync(f, BaseRequest(f) with { SchemaJson = schema }, actor, motivo, advertencias, ct);
    }

    private async Task<McpToolResult> EditarCampoAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        if (a.Nodo("propiedades") is not JsonObject props || props.Count == 0) { throw new ArgumentException("'propiedades' debe ser un objeto con al menos una clave."); }
        var raiz = ParsearEsquema(f.SchemaJson);
        var (nodo, _, _) = BuscarNodo(raiz, a.TextoObligatorio("campo"));
        var advertencias = new List<string>();
        foreach (var kv in props)
        {
            if (kv.Key == "children") { throw new ArgumentException("Para cambiar los hijos usa agregar_campo, mover_campo o quitar_campo."); }
            if (kv.Value is null) { nodo.Remove(kv.Key); }
            else { nodo[kv.Key] = kv.Value.DeepClone(); }
        }
        var schema = ValidarEsquema(raiz, advertencias);
        AdvertirNamesPerdidos(f, schema, advertencias);
        return await GuardarAsync(f, BaseRequest(f) with { SchemaJson = schema }, actor, motivo, advertencias, ct);
    }

    private async Task<McpToolResult> AgregarCampoAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        if (a.Nodo("nodo") is not JsonObject nodo) { throw new ArgumentException("'nodo' debe ser un objeto JSON."); }
        var nuevo = (JsonObject)nodo.DeepClone();
        var raiz = ParsearEsquema(f.SchemaJson);
        if (nuevo["id"] is null) { nuevo["id"] = Guid.NewGuid().ToString("N")[..8]; }
        if (nuevo["type"] is null) { nuevo["type"] = "field"; }
        var destino = HijosDestino(raiz, a.Texto("padre"));
        Insertar(destino, nuevo, a.Entero("posicion"));
        var advertencias = new List<string>();
        var schema = ValidarEsquema(raiz, advertencias);
        var r = await GuardarAsync(f, BaseRequest(f) with { SchemaJson = schema }, actor, motivo, advertencias, ct, extra: new { id_nuevo = nuevo["id"]?.ToString() });
        return r;
    }

    private async Task<McpToolResult> MoverCampoAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        var raiz = ParsearEsquema(f.SchemaJson);
        var (nodo, padreActual, _) = BuscarNodo(raiz, a.TextoObligatorio("campo"));
        var destino = HijosDestino(raiz, a.Texto("padre"));
        if (Nodos(nodo).Any(n => ReferenceEquals(n["children"], destino))) { throw new ArgumentException("No puedes mover una seccion dentro de si misma."); }
        padreActual.Remove(nodo);
        Insertar(destino, nodo, a.Entero("posicion"));
        var advertencias = new List<string>();
        var schema = ValidarEsquema(raiz, advertencias);
        return await GuardarAsync(f, BaseRequest(f) with { SchemaJson = schema }, actor, motivo, advertencias, ct);
    }

    private async Task<McpToolResult> QuitarCampoAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        var raiz = ParsearEsquema(f.SchemaJson);
        var (nodo, padre, _) = BuscarNodo(raiz, a.TextoObligatorio("campo"));
        padre.Remove(nodo);
        var advertencias = new List<string>();
        var schema = ValidarEsquema(raiz, advertencias);
        AdvertirNamesPerdidos(f, schema, advertencias);
        return await GuardarAsync(f, BaseRequest(f) with { SchemaJson = schema }, actor, motivo, advertencias, ct,
            antesExtra: new { quitado = nodo.ToJsonString() });
    }

    private async Task<McpToolResult> ActualizarPrefillAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        var texto = a.Texto("prefill_routes_json");
        var prefill = texto is null ? "" : ValidarPrefill(texto);
        var advertencias = new List<string>();
        if (prefill.Length > 0)
        {
            var names = NamesDe(ParsearEsquema(f.SchemaJson));
            foreach (var m in PrefillRouteSet.FromJson(prefill).Routes.SelectMany(r => r.Mappings))
            {
                if (!string.IsNullOrWhiteSpace(m.Target) && !names.Contains(m.Target)) { advertencias.Add($"El target '{m.Target}' no es el name de ningun campo del formulario."); }
            }
        }
        // Sin rutas = {"routes":[]} (no null: SaveAsync deja igual el prellenado cuando llega null).
        return await GuardarAsync(f, BaseRequest(f) with { PrefillRoutesJson = prefill.Length == 0 ? PrefillVacio : prefill }, actor, motivo, advertencias, ct);
    }

    private async Task<McpToolResult> CopiarSeccionesAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var destino = await ResolverFormularioAsync(a.TextoObligatorio("destino"), ct);
        var origen = await ResolverFormularioAsync(a.TextoObligatorio("origen"), ct);
        var motivo = a.Motivo();
        var secciones = a.Lista("secciones");
        if (secciones.Count == 0) { throw new ArgumentException("Indica al menos una seccion del origen."); }
        var nueva = SiguienteVersion(destino.Version);
        var desde = DateTimeOffset.UtcNow.AddMinutes(-1);
        var res = await forms.CopiarSeccionesAsync(destino.Id, origen.Id, secciones, actor.PlatformUserId, ct, nueva)
            ?? throw new InvalidOperationException("No se pudo copiar.");
        await MarcarVersionAnteriorAsync(destino.Id, desde, actor, motivo, ct);
        return Ok(new
        {
            ok = true, formulario = destino.Codigo, version_anterior = destino.Version, version_nueva = nueva,
            secciones_copiadas = res.SeccionesCopiadas, campos_copiados = res.CamposCopiados,
            rutas_prefill_copiadas = res.RutasPrefillCopiadas, rutas_prefill_omitidas = res.RutasPrefillOmitidasPorConflicto,
            names_duplicados = res.NombresDuplicados
        }, antes: new { destino.Version }, despues: new { version = nueva, origen = origen.Codigo, secciones, motivo });
    }

    private async Task<McpToolResult> RestaurarVersionAsync(Args a, McpActor actor, CancellationToken ct)
    {
        var f = await ResolverFormularioAsync(a.TextoObligatorio("formulario"), ct);
        var motivo = a.Motivo();
        var v = await versiones.ObtenerAsync(a.GuidObligatorio("version_id"), ct)
            ?? throw new InvalidOperationException("Esa version no existe en esta entidad.");
        if (v.FormDefinitionId != f.Id) { throw new InvalidOperationException("Esa version es de otro formulario."); }
        var req = BaseRequest(f) with
        {
            Codigo = v.Codigo, Nombre = v.Nombre, Tipo = v.Tipo, SchemaJson = v.SchemaJson,
            PrefillRoutesJson = v.PrefillRoutesJson ?? PrefillVacio, Activo = v.Activo
        };
        return await GuardarAsync(f, req, actor, $"restaura {v.Version ?? "sin version"} del {v.SnapshotAt:yyyy-MM-dd HH:mm}: {motivo}", new List<string>(), ct);
    }

    // ---------------------------------------------------------------------------------------------
    // Guardado con version
    // ---------------------------------------------------------------------------------------------

    private static SaveFormDefinitionRequest BaseRequest(FormDefinitionDetailDto f)
        => new(f.Id, f.Codigo, f.Nombre, f.Version, f.Tipo, f.SchemaJson, f.Activo, f.PrefillRoutesJson,
            f.CodigoSecundario, f.FormatoEvolucionCodigo, f.MesesPuente);

    private async Task<McpToolResult> GuardarAsync(
        FormDefinitionDetailDto actual, SaveFormDefinitionRequest req, McpActor actor, string motivo,
        List<string> advertencias, CancellationToken ct, object? extra = null, object? antesExtra = null)
    {
        var nueva = SiguienteVersion(actual.Version);
        var desde = DateTimeOffset.UtcNow.AddMinutes(-1);
        var guardado = await forms.SaveAsync(req with { Version = nueva }, actor.PlatformUserId, ct)
            ?? throw new InvalidOperationException("El formulario ya no existe.");
        await MarcarVersionAnteriorAsync(actual.Id, desde, actor, motivo, ct);
        return Ok(new
        {
            ok = true, formulario = guardado.Codigo, guardado.Id,
            version_anterior = actual.Version, version_nueva = guardado.Version,
            guardado.Activo, advertencias, extra
        },
        antes: new { actual.Codigo, actual.Nombre, actual.Version, actual.Activo, detalle = antesExtra },
        despues: new { guardado.Codigo, guardado.Nombre, guardado.Version, guardado.Activo, motivo });
    }

    /// <summary>La copia de la version anterior la crea el trigger de la BD con motivo "auto-trigger"; aqui se marca
    /// como cambio por IA con el usuario. Si la BD no tiene el trigger (pruebas) no hay nada que marcar.</summary>
    private async Task MarcarVersionAnteriorAsync(Guid formId, DateTimeOffset desde, McpActor actor, string motivo, CancellationToken ct)
    {
        using var db = dbFactory.Create();
        var copia = await db.FormDefinitionSnapshots
            .Where(s => s.FormDefinitionId == formId && s.Motivo == "auto-trigger" && s.SnapshotAt >= desde)
            .OrderByDescending(s => s.SnapshotAt)
            .FirstOrDefaultAsync(ct);
        if (copia is null) { return; }
        copia.Motivo = Recortar($"IA ({actor.Nombre}): {motivo}", 80);
        copia.SnapshotBy = actor.PlatformUserId;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>"1.3" -> "1.4", "1.9" -> "1.10", "v2" -> "v3", "07" -> "08"; sin numero agrega ".1"; vacio -> "1.0".</summary>
    public static string SiguienteVersion(string? actual)
    {
        if (string.IsNullOrWhiteSpace(actual)) { return "1.0"; }
        var t = actual.Trim();
        var m = Regex.Match(t, @"^(.*?)(\d+)(\D*)$");
        string r;
        if (!m.Success) { r = t + ".1"; }
        else
        {
            var digitos = m.Groups[2].Value;
            var n = long.TryParse(digitos, out var x) ? x + 1 : 1;
            r = m.Groups[1].Value + n.ToString().PadLeft(digitos.Length, '0') + m.Groups[3].Value;
        }
        return r.Length <= 20 ? r : r[^20..];
    }

    // ---------------------------------------------------------------------------------------------
    // Esquema: parseo, busqueda, validacion
    // ---------------------------------------------------------------------------------------------

    private async Task<FormDefinitionDetailDto> ResolverFormularioAsync(string clave, CancellationToken ct)
    {
        if (Guid.TryParse(clave, out var id))
        {
            return await forms.GetAsync(id, ct) ?? throw new InvalidOperationException("No existe un formulario con ese id en esta entidad.");
        }
        var lista = await forms.ListAsync(ct);
        var dto = lista.FirstOrDefault(f => string.Equals(f.Codigo, clave, StringComparison.OrdinalIgnoreCase))
            ?? lista.FirstOrDefault(f => string.Equals(f.CodigoSecundario, clave, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException($"No existe el formulario '{clave}'. Usa listar_formularios.");
        return await forms.GetAsync(dto.Id, ct) ?? throw new InvalidOperationException("El formulario ya no existe.");
    }

    private static JsonObject ParsearEsquema(string? json)
    {
        JsonNode? n;
        try { n = JsonNode.Parse(string.IsNullOrWhiteSpace(json) ? "{\"children\":[]}" : json); }
        catch (JsonException ex) { throw new ArgumentException("schema_json no es un JSON valido: " + ex.Message); }
        if (n is not JsonObject o) { throw new ArgumentException("schema_json debe ser un objeto {header?, children:[...]}."); }
        if (o["children"] is null) { o["children"] = new JsonArray(); }
        if (o["children"] is not JsonArray) { throw new ArgumentException("schema_json.children debe ser una lista."); }
        return o;
    }

    private static IEnumerable<JsonObject> Nodos(JsonObject raiz)
    {
        if (raiz["children"] is not JsonArray hijos) { yield break; }
        foreach (var h in hijos)
        {
            if (h is not JsonObject n) { continue; }
            yield return n;
            foreach (var x in Nodos(n)) { yield return x; }
        }
    }

    private static (JsonObject Nodo, JsonArray Padre, int Indice) BuscarNodo(JsonObject raiz, string clave)
    {
        (JsonObject, JsonArray, int)? porName = null;
        var porNameCount = 0;
        (JsonObject, JsonArray, int)? Buscar(JsonArray hijos)
        {
            for (var i = 0; i < hijos.Count; i++)
            {
                if (hijos[i] is not JsonObject n) { continue; }
                if (string.Equals(n["id"]?.ToString(), clave, StringComparison.Ordinal)) { return (n, hijos, i); }
                if (string.Equals(n["name"]?.ToString(), clave, StringComparison.OrdinalIgnoreCase)) { porName ??= (n, hijos, i); porNameCount++; }
                if (n["children"] is JsonArray sub && Buscar(sub) is { } r) { return r; }
            }
            return null;
        }
        if (Buscar((JsonArray)raiz["children"]!) is { } porId) { return porId; }
        if (porNameCount > 1) { throw new ArgumentException($"Hay {porNameCount} nodos con name '{clave}'. Usa el id (ver_campos)."); }
        return porName ?? throw new ArgumentException($"No hay ningun nodo con id o name '{clave}'. Usa ver_campos.");
    }

    private static JsonArray HijosDestino(JsonObject raiz, string? padre)
    {
        if (string.IsNullOrWhiteSpace(padre)) { return (JsonArray)raiz["children"]!; }
        var (n, _, _) = BuscarNodo(raiz, padre);
        if (!string.Equals(n["type"]?.ToString(), "section", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"'{padre}' no es una seccion; solo las secciones tienen campos adentro.");
        }
        if (n["children"] is not JsonArray hijos) { n["children"] = hijos = new JsonArray(); }
        return hijos;
    }

    private static void Insertar(JsonArray destino, JsonNode nodo, int? posicion)
    {
        var p = posicion is int x ? Math.Clamp(x, 0, destino.Count) : destino.Count;
        destino.Insert(p, nodo);
    }

    private static HashSet<string> NamesDe(JsonObject raiz)
        => Nodos(raiz).Select(n => n["name"]?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Valida el arbol y devuelve el JSON a guardar. Errores bloquean; advertencias se informan.</summary>
    private static string ValidarEsquema(JsonObject raiz, List<string> advertencias)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var validasNodo = NombresJson(typeof(FormNode));
        foreach (var n in Nodos(raiz))
        {
            var id = n["id"]?.ToString();
            if (string.IsNullOrWhiteSpace(id)) { n["id"] = id = Guid.NewGuid().ToString("N")[..8]; }
            if (!ids.Add(id)) { throw new ArgumentException($"El id '{id}' esta repetido; cada nodo necesita un id unico."); }
            var tipo = n["type"]?.ToString();
            if (tipo is not ("section" or "field" or "text")) { advertencias.Add($"Nodo {id}: type '{tipo}' no es section, field ni text."); }
            if (tipo == "field" && string.IsNullOrWhiteSpace(n["name"]?.ToString())) { advertencias.Add($"Campo {id} ('{n["label"]}') no tiene name: su valor no se podra guardar ni prellenar."); }
            if (n["name"]?.ToString() is { Length: > 0 } nm) { names[nm] = names.GetValueOrDefault(nm) + 1; }
            foreach (var kv in n)
            {
                if (!validasNodo.Contains(kv.Key)) { advertencias.Add($"Nodo {id}: la propiedad '{kv.Key}' no la conoce el motor de formularios (se perdera al editar desde la pantalla)."); }
            }
        }
        foreach (var kv in names.Where(x => x.Value > 1)) { advertencias.Add($"El name '{kv.Key}' esta en {kv.Value} campos."); }
        var json = raiz.ToJsonString();
        try
        {
            if (JsonSerializer.Deserialize<FormSchema>(json, FormSchema.JsonOptions) is null) { throw new ArgumentException("schema_json vacio."); }
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("El esquema no tiene la forma que espera el motor de formularios: " + ex.Message);
        }
        return json;
    }

    private static void AdvertirNamesPerdidos(FormDefinitionDetailDto f, string nuevoSchema, List<string> advertencias)
    {
        var antes = NamesDe(ParsearEsquema(f.SchemaJson));
        var despues = NamesDe(ParsearEsquema(nuevoSchema));
        var perdidos = antes.Where(n => !despues.Contains(n)).ToList();
        if (perdidos.Count == 0) { return; }
        advertencias.Add("Campos que ya no estan en el formulario (las historias viejas conservan su valor, pero no se veran al editar): " + string.Join(", ", perdidos));
        var prefill = PrefillRouteSet.FromJson(f.PrefillRoutesJson);
        var rotos = prefill.Routes.SelectMany(r => r.Mappings).Where(m => perdidos.Contains(m.Target, StringComparer.OrdinalIgnoreCase)).Select(m => m.Target).Distinct().ToList();
        if (rotos.Count > 0) { advertencias.Add("El prellenado apunta a campos que ya no existen: " + string.Join(", ", rotos) + ". Ajustalo con actualizar_prefill."); }
    }

    private static string ValidarPrefill(string json)
    {
        try
        {
            var set = JsonSerializer.Deserialize<PrefillRouteSet>(json, PrefillRouteSet.JsonOptions)
                ?? throw new ArgumentException("prefill_routes_json vacio.");
            foreach (var r in set.Routes)
            {
                var fuente = r.SourceModule ?? "";
                var baseFuente = PrefillSourceCatalog.Campos.Keys.FirstOrDefault(k => fuente.StartsWith(k, StringComparison.OrdinalIgnoreCase));
                if (baseFuente is null && !fuente.StartsWith("firmaAcompanante", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ArgumentException($"sourceModule '{fuente}' no existe. Fuentes validas: {string.Join(", ", PrefillSourceCatalog.Campos.Keys)}.");
                }
            }
            return set.ToJson();
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("prefill_routes_json no es valido: " + ex.Message);
        }
    }

    private static HashSet<string> NombresJson(Type t)
        => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null)
            .Select(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name))
            .ToHashSet(StringComparer.Ordinal);

    private static IReadOnlyList<object> PropiedadesDe(Type t)
        => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null)
            .Select(p => (object)new
            {
                nombre = p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name),
                tipo = NombreTipo(p.PropertyType)
            })
            .ToList();

    private static string NombreTipo(Type t)
    {
        var u = Nullable.GetUnderlyingType(t) ?? t;
        if (u == typeof(string)) { return "texto"; }
        if (u == typeof(bool)) { return "si/no"; }
        if (u == typeof(int) || u == typeof(long)) { return "entero"; }
        if (u.IsGenericType && u.GetGenericTypeDefinition() == typeof(List<>)) { return "lista de " + NombreTipo(u.GetGenericArguments()[0]); }
        if (u.IsGenericType && u.GetGenericTypeDefinition() == typeof(Dictionary<,>)) { return "objeto"; }
        return u.Name switch { "FormNode" => "nodo", "FormColumn" => "columna", "VisibleWhenRule" => "regla visibleWhen", "FormHeaderField" => "campo de encabezado", _ => u.Name };
    }
}
