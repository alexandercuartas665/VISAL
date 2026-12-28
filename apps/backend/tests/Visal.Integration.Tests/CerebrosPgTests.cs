using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using Visal.Application.Cerebros;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence;
using Visal.Infrastructure.Persistence.Interceptors;
using Visal.Infrastructure.Persistence.Migrations;

namespace Visal.Integration.Tests;

/// <summary>
/// Cerebros (portado de ECOREX) contra Postgres REAL (Testcontainers + migraciones): aislamiento entre tenants,
/// renombrar reescribe enlaces, archivar/restaurar (papelera), candado de los sembrados bloqueados, ida y vuelta del
/// vault (notas + adjuntos), duplicar, categorias y vinculo agente IA - cerebro.
/// </summary>
public sealed class CerebrosPgTests(CerebrosPgFixture fx) : IClassFixture<CerebrosPgFixture>, IAsyncLifetime
{
    // Tenants y usuarios NUEVOS por prueba: el contenedor (y las migraciones) se comparten en la clase.
    private readonly Guid _tenantA = Guid.CreateVersion7();
    private readonly Guid _tenantB = Guid.CreateVersion7();
    private readonly Guid _usuarioAdminA = Guid.CreateVersion7();
    private readonly Guid _usuarioEditorA = Guid.CreateVersion7();
    private readonly Guid _usuarioAdminB = Guid.CreateVersion7();

    private static readonly byte[] Png = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13 };

    private CerebroActor AdminA => new(_tenantA, _usuarioAdminA, "Admin A", PuedeEditar: true, EsAdmin: true);
    private CerebroActor EditorA => new(_tenantA, _usuarioEditorA, "Editor A", PuedeEditar: true, EsAdmin: false);
    private CerebroActor LectorA => new(_tenantA, Guid.CreateVersion7(), "Lector A", PuedeEditar: false, EsAdmin: false);
    private CerebroActor AdminB => new(_tenantB, _usuarioAdminB, "Admin B", PuedeEditar: true, EsAdmin: true);

    public async Task InitializeAsync()
    {
        await using var seed = CreateContext(null);
        seed.Tenants.Add(new Tenant { Id = _tenantA, Name = "Agencia A " + _tenantA.ToString("N")[..8] });
        seed.Tenants.Add(new Tenant { Id = _tenantB, Name = "Agencia B " + _tenantB.ToString("N")[..8] });
        await seed.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // ------------------------------------------------------------------ aislamiento

    [Fact]
    public async Task Tenant_B_no_ve_ni_edita_el_cerebro_ni_las_notas_del_tenant_A()
    {
        var (cerebrosA, notasA) = Servicios(_tenantA);
        var creado = await cerebrosA.CrearAsync("Criterios de auditoria", "Reglas del auditor", null, AdminA);
        Assert.True(creado.EsOk, creado.Mensaje);
        var slug = creado.Valor!.Slug;
        var nota = await notasA.GuardarNotaAsync(slug, null, "Regla 1", "Ver [[Regla 2]] #auditoria", null, AdminA);
        Assert.True(nota.EsOk, nota.Mensaje);

        var (cerebrosB, notasB) = Servicios(_tenantB);
        Assert.Empty(await cerebrosB.ListarAsync());
        Assert.Null(await cerebrosB.ObtenerAsync(slug));
        Assert.Empty(await notasB.ListarNotasAsync(slug));
        Assert.Null(await notasB.ObtenerNotaAsync(slug, nota.Valor!.Id));
        Assert.Null(await notasB.ObtenerGrafoAsync(slug));
        Assert.Equal(CerebroEstado.NotFound, (await notasB.GuardarNotaAsync(slug, nota.Valor.Id, "Hackeada", "x", null, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await notasB.ArchivarNotaAsync(slug, nota.Valor.Id, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await cerebrosB.EditarAsync(creado.Valor.Id, "Hackeado", null, null, 0, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await cerebrosB.ArchivarAsync(creado.Valor.Id, AdminB)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await cerebrosB.DuplicarAsync(slug, null, AdminB)).Estado);

        // Un actor de A sobre la sesion de B se rechaza (defensa: las filas nuevas llevan el TenantId del actor).
        Assert.Equal(CerebroEstado.Forbidden, (await cerebrosB.CrearAsync("Intruso", null, null, AdminA)).Estado);

        // El mismo slug es valido en otro tenant (unico por tenant).
        var enB = await cerebrosB.CrearAsync("Criterios de auditoria", null, null, AdminB);
        Assert.True(enB.EsOk, enB.Mensaje);
        Assert.Equal(slug, enB.Valor!.Slug);

        // A sigue intacto.
        var deA = await notasA.ObtenerNotaAsync(slug, null, "regla 1");
        Assert.NotNull(deA);
        Assert.Equal("Ver [[Regla 2]] #auditoria", deA!.Cuerpo);
        await using var raw = CreateContext(null);
        var cerebroIdA = creado.Valor.Id;
        Assert.Equal(_tenantA, (await raw.CerebroNotas.IgnoreQueryFilters().SingleAsync(n => n.CerebroId == cerebroIdA)).TenantId);
        var enlaces = await raw.CerebroNotaEnlaces.IgnoreQueryFilters().Where(l => l.CerebroId == cerebroIdA).ToListAsync();
        Assert.Equal(2, enlaces.Count);
        Assert.All(enlaces, l => Assert.Equal(_tenantA, l.TenantId));
    }

    // ------------------------------------------------------------------ notas

    [Fact]
    public async Task Guardar_con_renombre_reescribe_los_enlaces_de_las_demas_notas()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Glosario", null, null, AdminA)).Valor!.Slug;
        var vieja = (await notas.GuardarNotaAsync(slug, null, "Glosa", "Definicion", null, EditorA)).Valor!;
        var otra = (await notas.GuardarNotaAsync(slug, null, "Indice", "Ver [[Glosa]] y [[glosa#Uso|aqui]] y `[[Glosa]]`", null, EditorA)).Valor!;
        Assert.Single(otra.Enlaces, e => e.Clave == "glosa" && e.Existe);
        Assert.Single((await notas.ObtenerNotaAsync(slug, vieja.Id))!.Referencias);

        // Version vieja = conflicto.
        var conflicto = await notas.GuardarNotaAsync(slug, vieja.Id, "Glosa medica", "Definicion", vieja.Version + 7, EditorA);
        Assert.Equal(CerebroEstado.Conflict, conflicto.Estado);

        var renombrada = await notas.GuardarNotaAsync(slug, vieja.Id, "Glosa medica", "Definicion", vieja.Version, EditorA);
        Assert.True(renombrada.EsOk, renombrada.Mensaje);
        Assert.Equal(vieja.Version + 1, renombrada.Valor!.Version);
        Assert.Single(renombrada.Valor.Referencias, r => r.Id == otra.Id);

        var indice = (await notas.ObtenerNotaAsync(slug, otra.Id))!;
        Assert.Equal("Ver [[Glosa medica]] y [[Glosa medica#Uso|aqui]] y `[[Glosa]]`", indice.Cuerpo);
        Assert.Equal(otra.Version + 1, indice.Version);
        Assert.Contains(indice.Enlaces, e => e.Clave == "glosa medica" && e.Existe);

        // Titulo repetido = conflicto; lector sin permiso = prohibido.
        Assert.Equal(CerebroEstado.Conflict, (await notas.GuardarNotaAsync(slug, null, "glosa  MEDICA", "x", null, EditorA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.GuardarNotaAsync(slug, null, "Nueva", "x", null, LectorA)).Estado);

        var grafo = (await notas.ObtenerGrafoAsync(slug))!;
        Assert.Equal(2, grafo.Nodos.Count(n => n.Tipo == "note"));
        Assert.Single(grafo.Aristas);
        var lista = await notas.ListarNotasAsync(slug, "medica");
        Assert.Contains(lista, n => n.Id == vieja.Id && n.EnlacesEntrantes == 1);
    }

    [Fact]
    public async Task Historial_guarda_lo_reemplazado_con_origen_y_motivo_y_permite_restaurar()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Historial", null, null, AdminA)).Valor!.Slug;
        var v0 = (await notas.GuardarNotaAsync(slug, null, "Glasgow", "Texto original", null, EditorA)).Valor!;
        var indice = (await notas.GuardarNotaAsync(slug, null, "Indice", "Ver [[Glasgow]]", null, EditorA)).Valor!;
        Assert.Empty(await notas.ListarVersionesAsync(slug, v0.Id));

        // Guardar sin cambios no ensucia el historial.
        var igual = (await notas.GuardarNotaAsync(slug, v0.Id, "Glasgow", "Texto original", v0.Version, EditorA)).Valor!;
        Assert.Empty(await notas.ListarVersionesAsync(slug, v0.Id));

        // Una IA la reemplaza y le cambia el titulo: queda la anterior con quien, por donde y por que.
        var ia = (await notas.GuardarNotaAsync(slug, v0.Id, "Escala de Glasgow", "Texto de la IA", igual.Version, AdminA,
            new CerebroCambio(CerebroCambioOrigenes.Ia, "Ampliar criterios"))).Valor!;
        var anterior = Assert.Single(await notas.ListarVersionesAsync(slug, v0.Id));
        Assert.Equal((igual.Version, "Glasgow", "Editor A", "Admin A", "ia", "Ampliar criterios", "Texto original".Length),
            (anterior.Version, anterior.Titulo, anterior.EscritaPorNombre, anterior.ReemplazadaPorNombre, anterior.Origen, anterior.Motivo, anterior.Caracteres));
        Assert.Equal("Texto original", (await notas.ObtenerVersionAsync(slug, v0.Id, anterior.Id))!.Cuerpo);

        // El renombre reescribio el indice: su texto anterior tambien queda.
        Assert.Equal("renombrar", Assert.Single(await notas.ListarVersionesAsync(slug, indice.Id)).Origen);
        // La version es de SU nota: no se lee por otra.
        Assert.Null(await notas.ObtenerVersionAsync(slug, indice.Id, anterior.Id));

        // Restaurar: exige permiso y la version que se estaba viendo; un rechazo no deja rastro.
        Assert.Equal(CerebroEstado.Forbidden, (await notas.RestaurarVersionAsync(slug, v0.Id, anterior.Id, ia.Version, LectorA)).Estado);
        Assert.Equal(CerebroEstado.Conflict, (await notas.RestaurarVersionAsync(slug, v0.Id, anterior.Id, igual.Version, EditorA)).Estado);
        Assert.Single(await notas.ListarVersionesAsync(slug, v0.Id));
        var restaurada = await notas.RestaurarVersionAsync(slug, v0.Id, anterior.Id, ia.Version, EditorA);
        Assert.True(restaurada.EsOk, restaurada.Mensaje);
        Assert.Equal(("Glasgow", "Texto original"), (restaurada.Valor!.Titulo, restaurada.Valor.Cuerpo));
        Assert.Equal("Ver [[Glasgow]]", (await notas.ObtenerNotaAsync(slug, indice.Id))!.Cuerpo);

        // Restaurar no pierde lo de la IA: se puede volver.
        var historial = await notas.ListarVersionesAsync(slug, v0.Id);
        Assert.Equal(new[] { "Escala de Glasgow", "Glasgow" }, historial.Select(h => h.Titulo));
        Assert.Equal("restaurar", historial[0].Origen);

        // Otro tenant no ve el historial ni restaura.
        var (_, notasB) = Servicios(_tenantB);
        Assert.Empty(await notasB.ListarVersionesAsync(slug, v0.Id));
        Assert.Null(await notasB.ObtenerVersionAsync(slug, v0.Id, anterior.Id));
        Assert.Equal(CerebroEstado.NotFound, (await notasB.RestaurarVersionAsync(slug, v0.Id, anterior.Id, restaurada.Valor.Version, AdminB)).Estado);
        await using var raw = CreateContext(null);
        Assert.All(await raw.CerebroNotaVersiones.IgnoreQueryFilters().Where(x => x.NotaId == v0.Id).ToListAsync(), x => Assert.Equal(_tenantA, x.TenantId));
    }

    [Fact]
    public async Task Historial_guarda_lo_que_sobrescribe_una_importacion()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Historial importado", null, null, AdminA)).Valor!.Slug;
        var nota = (await notas.GuardarNotaAsync(slug, null, "Norma", "Antes", null, AdminA)).Valor!;
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using var e = zip.CreateEntry("Norma.md").Open();
            await e.WriteAsync(Encoding.UTF8.GetBytes("Despues"));
        }
        var res = await notas.ImportarVaultAsync(slug, ms.ToArray(), sobrescribir: true, AdminA);
        Assert.True(res.EsOk, res.Mensaje);
        Assert.Equal("Despues", (await notas.ObtenerNotaAsync(slug, nota.Id))!.Cuerpo);
        var v = Assert.Single(await notas.ListarVersionesAsync(slug, nota.Id));
        Assert.Equal("importar", v.Origen);
        Assert.Equal("Antes", (await notas.ObtenerVersionAsync(slug, nota.Id, v.Id))!.Cuerpo);
    }

    [Fact]
    public async Task Archivar_y_restaurar_nota_respeta_autor_y_titulo_ocupado()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Papelera", null, null, AdminA)).Valor!.Slug;
        var nota = (await notas.GuardarNotaAsync(slug, null, "Idea", "Ver [[Otra]]", null, AdminA)).Valor!;

        // Un editor que no es el autor no archiva; el autor/admin si.
        Assert.Equal(CerebroEstado.Forbidden, (await notas.ArchivarNotaAsync(slug, nota.Id, EditorA)).Estado);
        Assert.True((await notas.ArchivarNotaAsync(slug, nota.Id, AdminA)).EsOk);
        Assert.Empty(await notas.ListarNotasAsync(slug));
        Assert.Null(await notas.ObtenerNotaAsync(slug, nota.Id));

        // Otra nota toma el titulo; al restaurar vuelve como "Idea (restaurada)".
        Assert.True((await notas.GuardarNotaAsync(slug, null, "Idea", "nueva", null, EditorA)).EsOk);
        var papelera = await notas.ListarArchivadasAsync(slug, AdminA);
        var enPapelera = Assert.Single(papelera);
        Assert.True(enPapelera.TituloOcupado);
        Assert.True(enPapelera.PuedeRestaurar);
        Assert.False(Assert.Single(await notas.ListarArchivadasAsync(slug, EditorA)).PuedeRestaurar);

        var restaurada = await notas.RestaurarNotaAsync(slug, nota.Id, AdminA);
        Assert.True(restaurada.EsOk, restaurada.Mensaje);
        Assert.Equal("Idea (restaurada)", restaurada.Valor!.Titulo);
        Assert.Single(restaurada.Valor.Enlaces, e => e.Clave == "otra");
        Assert.Equal(2, (await notas.ListarNotasAsync(slug)).Count);
        Assert.Empty(await notas.ListarArchivadasAsync(slug, AdminA));
    }

    // ------------------------------------------------------------------ candado

    [Fact]
    public async Task Cerebro_bloqueado_es_solo_lectura_pero_se_puede_duplicar()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var creado = (await cerebros.CrearAsync("Sembrado", null, null, AdminA)).Valor!;
        var nota = (await notas.GuardarNotaAsync(creado.Slug, null, "Norma", "Ver [[Anexo]]", null, AdminA)).Valor!;
        Assert.True((await notas.SubirAdjuntoAsync(creado.Slug, "foto.png", Png, AdminA)).EsOk);
        await using (var ctx = CreateContext(_tenantA))
        {
            var c = await ctx.Cerebros.SingleAsync(x => x.Id == creado.Id);
            c.Bloqueado = true;
            await ctx.SaveChangesAsync();
        }

        Assert.Equal(CerebroEstado.Forbidden, (await notas.GuardarNotaAsync(creado.Slug, null, "Nueva", "x", null, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.GuardarNotaAsync(creado.Slug, nota.Id, "Norma", "cambio", nota.Version, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.ArchivarNotaAsync(creado.Slug, nota.Id, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.ImportarVaultAsync(creado.Slug, Zip(("v/A.md", "x")), true, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.SubirAdjuntoAsync(creado.Slug, "otra.png", Png, AdminA)).Estado);
        var adjunto = Assert.Single(await notas.ListarAdjuntosAsync(creado.Slug));
        Assert.Equal(CerebroEstado.Forbidden, (await notas.BorrarAdjuntoAsync(creado.Slug, adjunto.Id, AdminA)).Estado);
        var detalle = (await cerebros.ObtenerAsync(creado.Slug))!;
        Assert.True(detalle.Bloqueado);
        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.EditarAsync(creado.Id, "Otro", null, null, detalle.Version, AdminA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.ArchivarAsync(creado.Id, AdminA)).Estado);

        // Lectura y exportacion siguen.
        Assert.Equal("Ver [[Anexo]]", (await notas.ObtenerNotaAsync(creado.Slug, nota.Id))!.Cuerpo);
        Assert.True((await notas.ExportarVaultAsync(creado.Slug, LectorA)).EsOk);

        // Duplicar como propio: copia editable con notas y enlaces, sin adjuntos ni candado.
        var copia = await cerebros.DuplicarAsync(creado.Slug, null, EditorA);
        Assert.True(copia.EsOk, copia.Mensaje);
        Assert.False(copia.Valor!.Bloqueado);
        Assert.Null(copia.Valor.PlantillaOrigenId);
        Assert.Equal("Copia de Sembrado", copia.Valor.Nombre);
        Assert.NotEqual(creado.Slug, copia.Valor.Slug);
        var notaCopia = (await notas.ObtenerNotaAsync(copia.Valor.Slug, null, "Norma"))!;
        Assert.Equal("Ver [[Anexo]]", notaCopia.Cuerpo);
        Assert.Single(notaCopia.Enlaces, e => e.Clave == "anexo" && !e.Existe);
        Assert.Empty(await notas.ListarAdjuntosAsync(copia.Valor.Slug));
        Assert.Equal(1, await EnlacesGuardadosAsync(copia.Valor.Id));
        Assert.True((await notas.GuardarNotaAsync(copia.Valor.Slug, notaCopia.Id, "Norma", "editable", notaCopia.Version, EditorA)).EsOk);
        Assert.Equal(0, await EnlacesGuardadosAsync(copia.Valor.Id));
    }

    // ------------------------------------------------------------------ vault

    [Fact]
    public async Task Importar_y_exportar_vault_ida_y_vuelta_con_adjuntos()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var origen = (await cerebros.CrearAsync("Vault origen", null, null, AdminA)).Valor!.Slug;
        var zip = ZipBytes(
            ("Vault/Inicio.md", Encoding.UTF8.GetBytes("Hola [[Ideas]] #tema\n![[foto.png|200]]")),
            ("Vault/Sub/Ideas.md", Encoding.UTF8.GetBytes("- [[Inicio]]")),
            ("Vault/img/foto.png", Png),
            ("Vault/.obsidian/app.json", Encoding.UTF8.GetBytes("{}")));

        var imp = await notas.ImportarVaultAsync(origen, zip, sobrescribir: false, EditorA);
        Assert.True(imp.EsOk, imp.Mensaje);
        Assert.Equal(2, imp.Valor!.Creadas);
        Assert.Equal(1, imp.Valor.AdjuntosCreados);
        Assert.Equal(3, imp.Valor.Enlaces);

        // Reimportar sin sobrescribir omite; con sobrescribir actualiza notas y reemplaza el adjunto.
        var otraVez = (await notas.ImportarVaultAsync(origen, zip, sobrescribir: false, EditorA)).Valor!;
        Assert.Equal((0, 2, 1), (otraVez.Creadas, otraVez.Omitidas, otraVez.AdjuntosOmitidos));
        var pisando = (await notas.ImportarVaultAsync(origen, zip, sobrescribir: true, EditorA)).Valor!;
        Assert.Equal((2, 1), (pisando.Actualizadas, pisando.AdjuntosReemplazados));

        var adjuntos = await notas.ListarAdjuntosAsync(origen, conUso: true);
        var foto = Assert.Single(adjuntos);
        Assert.Equal(new[] { "Inicio" }, foto.UsadoEn);
        var bin = await notas.LeerAdjuntoAsync(origen, foto.Id);
        Assert.Equal(Png, bin!.Contenido);
        Assert.Equal("image/png", bin.TipoMime);

        var exp = await notas.ExportarVaultAsync(origen, AdminA);
        Assert.True(exp.EsOk, exp.Mensaje);
        Assert.Equal((2, 1), (exp.Valor!.Notas, exp.Valor.Adjuntos));

        var destino = (await cerebros.CrearAsync("Vault destino", null, null, AdminA)).Valor!.Slug;
        var vuelta = await notas.ImportarVaultAsync(destino, exp.Valor.Zip, sobrescribir: false, AdminA);
        Assert.True(vuelta.EsOk, vuelta.Mensaje);
        Assert.Equal((2, 1), (vuelta.Valor!.Creadas, vuelta.Valor.AdjuntosCreados));
        var a = (await notas.ListarNotasAsync(origen)).Select(n => n.Titulo).OrderBy(t => t);
        var b = (await notas.ListarNotasAsync(destino)).Select(n => n.Titulo).OrderBy(t => t);
        Assert.Equal(a, b);
        Assert.Equal("Hola [[Ideas]] #tema\n![[foto.png|200]]", (await notas.ObtenerNotaAsync(destino, null, "Inicio"))!.Cuerpo);
        Assert.Equal(Png, (await notas.LeerAdjuntoAsync(destino, Assert.Single(await notas.ListarAdjuntosAsync(destino)).Id))!.Contenido);

        // Solo el admin borra adjuntos.
        Assert.Equal(CerebroEstado.Forbidden, (await notas.BorrarAdjuntoAsync(origen, foto.Id, EditorA)).Estado);
        Assert.True((await notas.BorrarAdjuntoAsync(origen, foto.Id, AdminA)).EsOk);
        Assert.Empty(await notas.ListarAdjuntosAsync(origen));
    }

    // ------------------------------------------------------------------ carpetas (IMP-155)

    [Fact]
    public async Task Carpetas_se_importan_se_mueven_se_renombran_y_se_exportan()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var cerebro = (await cerebros.CrearAsync("Con carpetas", null, null, AdminA)).Valor!;
        var slug = cerebro.Slug;
        var imp = await notas.ImportarVaultAsync(slug, Zip(
            ("Vault/00 Inicio.md", "[[Acuerdo 91]]"),
            ("Vault/Normas/2015/Decreto 58.md", "texto"),
            ("Vault/Normas/2020/Resolucion 1.md", "---\nestado: derogada\n---\ntexto"),
            ("Vault/Derogadas/1998/Acuerdo 91.md", "texto")), false, EditorA);
        Assert.True(imp.EsOk, imp.Mensaje);
        Assert.Equal(new[] { "00 Inicio|", "Acuerdo 91|Derogadas/1998", "Decreto 58|Normas/2015", "Resolucion 1|Normas/2020" }, await CarpetasAsync(notas, slug));
        var lista = (await notas.ListarNotasAsync(slug)).ToDictionary(n => n.Titulo);
        Assert.Equal(new[] { "Acuerdo 91", "Resolucion 1" }, lista.Values.Where(n => n.Derogada).Select(n => n.Titulo).OrderBy(t => t));
        var nodo = (await notas.ObtenerGrafoAsync(slug))!.Nodos.Single(n => n.Etiqueta == "Resolucion 1");
        Assert.Equal(("Normas/2020", true), (nodo.Carpeta!, nodo.Derogada));

        // Mover una nota: no cambia su version ni crea historial (quien la este editando no choca).
        var decreto = lista["Decreto 58"].Id;
        Assert.Equal(1, (await notas.MoverNotasAsync(slug, new[] { decreto }, " Temas / UPC ", EditorA)).Valor);
        Assert.Equal(0, (await notas.MoverNotasAsync(slug, new[] { decreto }, "Temas/UPC", EditorA)).Valor);
        var movida = (await notas.ObtenerNotaAsync(slug, decreto))!;
        Assert.Equal("Temas/UPC", movida.Carpeta);
        Assert.Empty(await notas.ListarVersionesAsync(slug, decreto));
        var editada = await notas.GuardarNotaAsync(slug, decreto, "Decreto 58", "otro texto", movida.Version, EditorA);
        Assert.True(editada.EsOk, editada.Mensaje);
        Assert.Equal("Temas/UPC", editada.Valor!.Carpeta);

        // Renombrar una carpeta arrastra las subcarpetas; no se puede meter dentro de si misma.
        Assert.Equal(1, (await notas.MoverCarpetaAsync(slug, "Normas", "Vigentes", EditorA)).Valor);
        Assert.Equal(CerebroEstado.Invalid, (await notas.MoverCarpetaAsync(slug, "Vigentes", "Vigentes/Dentro", EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await notas.MoverCarpetaAsync(slug, "Vigentes", " ", EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await notas.MoverNotasAsync(slug, new[] { decreto }, "a|b", EditorA)).Estado);

        // Nota nueva en una carpeta, y duplicar / exportar conservan el lugar.
        Assert.Equal("Temas", (await notas.GuardarNotaAsync(slug, null, "Tema UPC", "x", null, EditorA, null, "Temas")).Valor!.Carpeta);
        var esperado = new[] { "00 Inicio|", "Acuerdo 91|Derogadas/1998", "Decreto 58|Temas/UPC", "Resolucion 1|Vigentes/2020", "Tema UPC|Temas" };
        Assert.Equal(esperado, await CarpetasAsync(notas, slug));
        var copia = (await cerebros.DuplicarAsync(slug, "Copia", AdminA)).Valor!.Slug;
        Assert.Equal(esperado, await CarpetasAsync(notas, copia));
        var destino = (await cerebros.CrearAsync("Destino", null, null, AdminA)).Valor!.Slug;
        Assert.True((await notas.ImportarVaultAsync(destino, (await notas.ExportarVaultAsync(slug, AdminA)).Valor!.Zip, false, AdminA)).EsOk);
        Assert.Equal(esperado, await CarpetasAsync(notas, destino));

        // Permisos: lector, otro tenant y cerebro bloqueado no mueven nada.
        Assert.Equal(CerebroEstado.Forbidden, (await notas.MoverNotasAsync(slug, new[] { decreto }, null, LectorA)).Estado);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.MoverCarpetaAsync(slug, "Temas", "X", LectorA)).Estado);
        Assert.Equal(CerebroEstado.NotFound, (await Servicios(_tenantB).Notas.MoverNotasAsync(slug, new[] { decreto }, null, AdminB)).Estado);
        await using (var raw = CreateContext(_tenantA))
        {
            (await raw.Cerebros.SingleAsync(c => c.Id == cerebro.Id)).Bloqueado = true;
            await raw.SaveChangesAsync();
        }
        Assert.Equal(CerebroEstado.Forbidden, (await notas.MoverCarpetaAsync(slug, "Temas", "X", AdminA)).Estado);
        Assert.Equal(esperado, await CarpetasAsync(notas, slug));
    }

    [Fact]
    public async Task La_migracion_recupera_las_carpetas_de_lo_ya_importado()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var conRaiz = (await cerebros.CrearAsync("Con contenedora", null, null, AdminA)).Valor!;
        var sinRaiz = (await cerebros.CrearAsync("Sin contenedora", null, null, AdminA)).Valor!;
        await using (var raw = CreateContext(_tenantA))
        {
            void Agregar(Guid cerebroId, string titulo, string? origen)
                => raw.CerebroNotas.Add(new CerebroNota { CerebroId = cerebroId, Titulo = titulo, TituloClave = titulo.ToLowerInvariant(), Cuerpo = "x", ImportadoDe = origen });
            Agregar(conRaiz.Id, "Inicio", "Salud - EPS/00 Inicio.md");
            Agregar(conRaiz.Id, "Acuerdo", "Salud - EPS/Derogadas/1998/Acuerdo (CNSSS).md");
            Agregar(conRaiz.Id, "Escrita a mano", null);
            Agregar(conRaiz.Id, "Rara", "Salud - EPS/Normas: 2015/Rara.md");
            Agregar(sinRaiz.Id, "Raiz", "Raiz.md");
            Agregar(sinRaiz.Id, "Norma", "Normas/Norma.md");
            Agregar(sinRaiz.Id, "Sembrada", "plantilla");
            await raw.SaveChangesAsync();
        }

        await using (var raw = CreateContext(null)) { await raw.Database.ExecuteSqlRawAsync(AddCerebroNotaCarpeta.RellenarCarpetasSql); }

        Assert.Equal(new[] { "Acuerdo|Derogadas/1998", "Escrita a mano|", "Inicio|", "Rara|Normas- 2015" }, await CarpetasAsync(notas, conRaiz.Slug));
        Assert.Equal(new[] { "Norma|Normas", "Raiz|", "Sembrada|" }, await CarpetasAsync(notas, sinRaiz.Slug));
    }

    private static async Task<string[]> CarpetasAsync(ICerebroNotasService notas, string slug)
        => (await notas.ListarNotasAsync(slug)).Select(n => $"{n.Titulo}|{n.Carpeta}").OrderBy(x => x, StringComparer.Ordinal).ToArray();

    [Fact]
    public async Task Subir_adjunto_valida_tipo_firma_y_numera_repetidos()
    {
        var (cerebros, notas) = Servicios(_tenantA);
        var slug = (await cerebros.CrearAsync("Adjuntos", null, null, AdminA)).Valor!.Slug;

        Assert.Equal(CerebroEstado.Invalid, (await notas.SubirAdjuntoAsync(slug, "logo.svg", Encoding.UTF8.GetBytes("<svg/>"), EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await notas.SubirAdjuntoAsync(slug, "falso.png", Encoding.UTF8.GetBytes("<html>x</html>"), EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await notas.SubirAdjuntoAsync(slug, "grande.png", new byte[CerebroAdjuntos.MaxBytes + 1], EditorA)).Estado);
        Assert.Equal("foto.png", (await notas.SubirAdjuntoAsync(slug, "foto.png", Png, EditorA)).Valor!.Nombre);
        Assert.Equal("FOTO (2).png", (await notas.SubirAdjuntoAsync(slug, "FOTO.png", Png, EditorA)).Valor!.Nombre);
        Assert.Equal(CerebroEstado.Forbidden, (await notas.SubirAdjuntoAsync(slug, "x.png", Png, LectorA)).Estado);
    }

    // ------------------------------------------------------------------ catalogo

    [Fact]
    public async Task Categorias_archivar_deja_los_cerebros_sin_categoria_y_restaurar_cerebro_libera_slug()
    {
        var (cerebros, _) = Servicios(_tenantA);
        var cat = await cerebros.GuardarCategoriaAsync(null, "Auditoria", "#1A2B3C", EditorA);
        Assert.True(cat.EsOk, cat.Mensaje);
        Assert.Equal(CerebroEstado.Conflict, (await cerebros.GuardarCategoriaAsync(null, "auditoria", null, EditorA)).Estado);
        Assert.Equal(CerebroEstado.Invalid, (await cerebros.GuardarCategoriaAsync(null, "Otra", "rojo", EditorA)).Estado);
        var cerebro = (await cerebros.CrearAsync("Manual del auditor", null, cat.Valor!.Id, EditorA)).Valor!;
        Assert.Equal("Auditoria", cerebro.CategoriaNombre);
        Assert.Equal(1, Assert.Single(await cerebros.ListarCategoriasAsync()).Cerebros);

        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.ArchivarCategoriaAsync(cat.Valor.Id, EditorA)).Estado);
        Assert.True((await cerebros.ArchivarCategoriaAsync(cat.Valor.Id, AdminA)).EsOk);
        Assert.Empty(await cerebros.ListarCategoriasAsync());
        var sinCategoria = (await cerebros.ObtenerAsync(cerebro.Slug))!;
        Assert.Null(sinCategoria.CategoriaId);
        Assert.Equal(cerebro.Version + 1, sinCategoria.Version);

        // Editar con version vieja = conflicto; con la vigente pasa.
        Assert.Equal(CerebroEstado.Conflict, (await cerebros.EditarAsync(cerebro.Id, "X", null, null, cerebro.Version, EditorA)).Estado);
        var editado = await cerebros.EditarAsync(cerebro.Id, "Manual del auditor v2", "desc", null, sinCategoria.Version, EditorA);
        Assert.True(editado.EsOk, editado.Mensaje);

        // Archivar (solo admin) libera el slug; restaurar con el slug tomado asigna otro.
        Assert.Equal(CerebroEstado.Forbidden, (await cerebros.ArchivarAsync(cerebro.Id, EditorA)).Estado);
        Assert.True((await cerebros.ArchivarAsync(cerebro.Id, AdminA)).EsOk);
        Assert.Empty(await cerebros.ListarAsync());
        Assert.Single(await cerebros.ListarArchivadosAsync());
        var mismoSlug = (await cerebros.CrearAsync("Manual del auditor", null, null, EditorA)).Valor!;
        Assert.Equal(cerebro.Slug, mismoSlug.Slug);
        var restaurado = await cerebros.RestaurarAsync(cerebro.Id, AdminA);
        Assert.True(restaurado.EsOk, restaurado.Mensaje);
        Assert.Equal(cerebro.Slug + "-2", restaurado.Valor!.Slug);
        Assert.Equal(2, (await cerebros.ListarAsync()).Count);
    }

    [Fact]
    public async Task Vinculo_agente_cerebro_es_unico_y_tenant_scoped()
    {
        var (cerebros, _) = Servicios(_tenantA);
        var cerebro = (await cerebros.CrearAsync("Para el auditor", null, null, AdminA)).Valor!;
        await using (var ctx = CreateContext(_tenantA))
        {
            var agente = new AiAgent { Name = "Auditor IA" };
            ctx.AiAgents.Add(agente);
            await ctx.SaveChangesAsync();
            ctx.AiAgentCerebros.Add(new AiAgentCerebro { AgentId = agente.Id, CerebroId = cerebro.Id });
            await ctx.SaveChangesAsync();
            var vinculo = await ctx.AiAgentCerebros.AsNoTracking().SingleAsync();
            Assert.Equal((AiAgentCerebroModos.Contexto, 6000, _tenantA), (vinculo.Modo, vinculo.MaxTokensContexto, vinculo.TenantId));

            ctx.ChangeTracker.Clear();
            ctx.AiAgentCerebros.Add(new AiAgentCerebro { AgentId = agente.Id, CerebroId = cerebro.Id });
            await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        }
        await using (var ctxB = CreateContext(_tenantB))
        {
            Assert.Empty(await ctxB.AiAgentCerebros.ToListAsync());
        }
    }

    // ------------------------------------------------------------------ infraestructura del test

    private (ICerebroService Cerebros, ICerebroNotasService Notas) Servicios(Guid tenantId)
    {
        var factory = new Factory(this, tenantId);
        var tenant = new FixedTenantContext(tenantId);
        // El AuditWriter escribe en el contexto que recibe por parametro (overload con db).
        var audit = new AuditWriter(CreateContext(tenantId));
        return (new CerebroService(factory, tenant, audit), new CerebroNotasService(factory, tenant, audit));
    }

    private async Task<int> EnlacesGuardadosAsync(Guid cerebroId)
    {
        await using var ctx = CreateContext(null);
        return await ctx.CerebroNotaEnlaces.IgnoreQueryFilters().CountAsync(l => l.CerebroId == cerebroId);
    }

    private VisalDbContext CreateContext(Guid? tenantId)
    {
        var tenantContext = new FixedTenantContext(tenantId);
        var options = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(fx.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new AuditableTenantInterceptor(tenantContext, TimeProvider.System))
            .Options;
        return new VisalDbContext(options, tenantContext);
    }

    private sealed class FixedTenantContext(Guid? tenantId) : ITenantContext
    {
        public Guid? TenantId { get; } = tenantId;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }

    private sealed class Factory(CerebrosPgTests owner, Guid tenantId) : IApplicationDbContextFactory
    {
        public IApplicationDbContext Create() => owner.CreateContext(tenantId);
    }

    private static byte[] Zip(params (string Ruta, string Contenido)[] entradas)
        => ZipBytes(entradas.Select(e => (e.Ruta, Encoding.UTF8.GetBytes(e.Contenido))).ToArray());

    private static byte[] ZipBytes(params (string Ruta, byte[] Contenido)[] entradas)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (ruta, contenido) in entradas)
            {
                using var s = archive.CreateEntry(ruta).Open();
                s.Write(contenido);
            }
        }
        return ms.ToArray();
    }
}

/// <summary>Un Postgres (Testcontainers) migrado para toda la clase <see cref="CerebrosPgTests"/>.</summary>
public sealed class CerebrosPgFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public string ConnectionString => _db.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _db.StartAsync();
        var options = new DbContextOptionsBuilder<VisalDbContext>()
            .UseNpgsql(ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        await using var ctx = new VisalDbContext(options, new SinTenant());
        await ctx.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private sealed class SinTenant : ITenantContext
    {
        public Guid? TenantId => null;
        public Guid? UserId => null;
        public Guid? SucursalId => null;
    }
}
