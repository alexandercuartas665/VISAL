using Visal.Application.Cerebros;
using Visal.Domain.Entities;
using Visal.Domain.Enums;

namespace Visal.Application.Tests.Cerebros;

/// <summary>
/// Cerebros plantilla de plataforma (portado de ECOREX, ADR-0200 ola 3): reglas PURAS de la siembra. Emparejar las
/// notas por titulo normalizado (crear, actualizar, archivar) y elegir las agencias destino (todas, por plan vigente,
/// elegidas) con el motivo de las apuntadas que no se siembran.
/// </summary>
public class CerebroPlantillaReglasTests
{
    private static readonly Guid N1 = Guid.CreateVersion7();
    private static readonly Guid N2 = Guid.CreateVersion7();
    private static readonly Guid N3 = Guid.CreateVersion7();

    [Fact]
    public void Planificar_crea_actualiza_archiva_y_deja_igual_lo_que_no_cambio()
    {
        var existentes = new[]
        {
            new CerebroSyncNotaExistente(N1, "triaje", "Triaje", "v1"),
            new CerebroSyncNotaExistente(N2, "escalas", "Escalas", "igual"),
            new CerebroSyncNotaExistente(N3, "glosario", "Glosario", "se va"),
        };
        var plantilla = new[]
        {
            new CerebroSyncNotaPlantilla("Triaje", "v2"),
            new CerebroSyncNotaPlantilla("  escalas ", "igual"),   // misma llave, titulo distinto: se actualiza el titulo
            new CerebroSyncNotaPlantilla("Codigo azul", "nueva\r\nlinea"),
        };

        var plan = CerebroPlantillaReglas.Planificar(existentes, plantilla);

        var crear = Assert.Single(plan.Crear);
        Assert.Equal(("codigo azul", "Codigo azul", "nueva\nlinea"), (crear.Clave, crear.Titulo, crear.Cuerpo));
        Assert.Equal(2, plan.Actualizar.Count);
        Assert.Contains(plan.Actualizar, u => u.NotaId == N1 && u.Cuerpo == "v2");
        Assert.Contains(plan.Actualizar, u => u.NotaId == N2 && u.Titulo == "escalas");
        Assert.Equal(new[] { N3 }, plan.Archivar);
        Assert.Equal(0, plan.SinCambios);
    }

    [Fact]
    public void Planificar_sin_cambios_no_toca_nada_e_ignora_titulos_invalidos_o_repetidos()
    {
        var existentes = new[] { new CerebroSyncNotaExistente(N1, "triaje", "Triaje", "cuerpo") };
        var plantilla = new[]
        {
            new CerebroSyncNotaPlantilla("Triaje", "cuerpo"),
            new CerebroSyncNotaPlantilla("TRIAJE", "otro cuerpo"),   // repetida: se ignora (gana la primera)
            new CerebroSyncNotaPlantilla("Mal [titulo]", "x"),        // caracteres reservados
            new CerebroSyncNotaPlantilla("   ", "x"),                 // vacio
        };

        var plan = CerebroPlantillaReglas.Planificar(existentes, plantilla);

        Assert.Empty(plan.Crear);
        Assert.Empty(plan.Actualizar);
        Assert.Empty(plan.Archivar);
        Assert.Equal(1, plan.SinCambios);
        Assert.Equal(3, plan.Invalidas);
    }

    [Fact]
    public void Planificar_plantilla_vacia_archiva_todo_y_cerebro_nuevo_crea_todo()
    {
        var existentes = new[] { new CerebroSyncNotaExistente(N1, "a", "A", "x"), new CerebroSyncNotaExistente(N2, "b", "B", "y") };
        Assert.Equal(2, CerebroPlantillaReglas.Planificar(existentes, Array.Empty<CerebroSyncNotaPlantilla>()).Archivar.Count);

        var nuevo = CerebroPlantillaReglas.Planificar(Array.Empty<CerebroSyncNotaExistente>(),
            new[] { new CerebroSyncNotaPlantilla("A", "x"), new CerebroSyncNotaPlantilla("B", "y") });
        Assert.Equal(2, nuevo.Crear.Count);
        Assert.Empty(nuevo.Archivar);
    }

    // ------------------------------------------------------------------ destinos

    private static readonly CerebroSiembraAgencia Activa = new(Guid.CreateVersion7(), "Activa", TenantStatus.Active);
    private static readonly CerebroSiembraAgencia Prueba = new(Guid.CreateVersion7(), "Prueba", TenantStatus.Trial);
    private static readonly CerebroSiembraAgencia Morosa = new(Guid.CreateVersion7(), "Morosa", TenantStatus.PastDue);
    private static readonly CerebroSiembraAgencia Suspendida = new(Guid.CreateVersion7(), "Suspendida", TenantStatus.Suspended);
    private static readonly CerebroSiembraAgencia Archivada = new(Guid.CreateVersion7(), "Archivada", TenantStatus.Archived);
    private static readonly CerebroSiembraAgencia[] Agencias = { Activa, Prueba, Morosa, Suspendida, Archivada };

    [Fact]
    public void Destinos_todas_son_las_sembrables_sin_listar_las_demas()
    {
        var d = CerebroPlantillaReglas.ResolverDestinos(CerebroPlantillaDestinos.Todas, Array.Empty<Guid>(), Agencias,
            Array.Empty<CerebroSiembraSuscripcion>());

        Assert.Equal(new[] { "Activa", "Morosa", "Prueba" }, d.Sembrar.Select(a => a.Nombre));
        Assert.Empty(d.Omitidas);
    }

    [Fact]
    public void Destinos_agencias_elegidas_reporta_las_no_sembrables_con_motivo()
    {
        var d = CerebroPlantillaReglas.ResolverDestinos(CerebroPlantillaDestinos.Agencias, new[] { Activa.Id, Suspendida.Id, Guid.CreateVersion7() },
            Agencias, Array.Empty<CerebroSiembraSuscripcion>());

        Assert.Equal(new[] { Activa.Id }, d.Sembrar.Select(a => a.Id));
        var omitida = Assert.Single(d.Omitidas);
        Assert.Equal(Suspendida.Id, omitida.Agencia.Id);
        Assert.Contains("suspendida", omitida.Motivo);
    }

    [Fact]
    public void Destinos_por_plan_usan_el_plan_vigente_no_cancelado_mas_reciente()
    {
        var p1 = Guid.CreateVersion7();
        var p2 = Guid.CreateVersion7();
        var hoy = DateTimeOffset.UtcNow;
        var suscripciones = new[]
        {
            new CerebroSiembraSuscripcion(Activa.Id, p1, SubscriptionStatus.Active, hoy.AddDays(-10)),
            // Prueba: estuvo en P1, hoy esta en P2 -> no es de P1.
            new CerebroSiembraSuscripcion(Prueba.Id, p1, SubscriptionStatus.Active, hoy.AddDays(-60)),
            new CerebroSiembraSuscripcion(Prueba.Id, p2, SubscriptionStatus.Trialing, hoy.AddDays(-5)),
            // Morosa: la mas reciente es P2 pero CANCELADA -> su plan vigente sigue siendo P1.
            new CerebroSiembraSuscripcion(Morosa.Id, p1, SubscriptionStatus.PastDue, hoy.AddDays(-30)),
            new CerebroSiembraSuscripcion(Morosa.Id, p2, SubscriptionStatus.Cancelled, hoy.AddDays(-1)),
            // Suspendida en P1: apuntada pero no sembrable.
            new CerebroSiembraSuscripcion(Suspendida.Id, p1, SubscriptionStatus.Suspended, hoy.AddDays(-3)),
        };

        var d = CerebroPlantillaReglas.ResolverDestinos(CerebroPlantillaDestinos.Planes, new[] { p1 }, Agencias, suscripciones);

        Assert.Equal(new[] { "Activa", "Morosa" }, d.Sembrar.Select(a => a.Nombre));
        Assert.Equal(new[] { Suspendida.Id }, d.Omitidas.Select(o => o.Agencia.Id));
    }

    [Fact]
    public void Ids_de_destino_ida_y_vuelta_y_json_invalido_es_vacio()
    {
        var ids = new[] { Guid.CreateVersion7(), Guid.CreateVersion7() };
        var json = CerebroPlantillaReglas.EscribirIds(CerebroPlantillaDestinos.Agencias, ids.Concat(ids));
        Assert.Equal(ids, CerebroPlantillaReglas.LeerIds(json));
        Assert.Null(CerebroPlantillaReglas.EscribirIds(CerebroPlantillaDestinos.Todas, ids));
        Assert.Null(CerebroPlantillaReglas.EscribirIds(CerebroPlantillaDestinos.Planes, Array.Empty<Guid>()));
        Assert.Empty(CerebroPlantillaReglas.LeerIds("no es json"));
        Assert.Empty(CerebroPlantillaReglas.LeerIds(null));
    }

    [Theory]
    [InlineData(null, "general")]
    [InlineData("  ", "general")]
    [InlineData(" Formularios ", "formularios")]
    [InlineData("guia_mcp-2", "guia_mcp-2")]
    [InlineData("con espacio", null)]
    [InlineData("tilde-\u00e1", null)]
    [InlineData("a/b", null)]
    public void Tema_de_guia_mcp_se_normaliza_y_valida(string? tema, string? esperado)
    {
        Assert.Equal(esperado, CerebroPlantillaReglas.NormalizarTemaGuia(tema));
        // guia_visal usa la misma regla.
        Assert.Equal(esperado, Visal.Application.Mcp.VisalMcpToolset.TemaGuiaNormalizado(tema));
    }

    [Fact]
    public void Tema_de_guia_mcp_tiene_tope_de_largo()
    {
        Assert.NotNull(CerebroPlantillaReglas.NormalizarTemaGuia(new string('a', CerebroPlantillaReglas.MaxTemaGuiaLength)));
        Assert.Null(CerebroPlantillaReglas.NormalizarTemaGuia(new string('a', CerebroPlantillaReglas.MaxTemaGuiaLength + 1)));
    }
}
