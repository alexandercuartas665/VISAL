using Microsoft.Extensions.Caching.Memory;
using Visal.Application.Episodios;
using Visal.Application.Hospitalizacion;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;
using H = Visal.Application.Tests.Hospitalizacion.HospitalizacionOperacionKit;

namespace Visal.Application.Tests.Hospitalizacion;

/// <summary>
/// Capa 9 ola 9 (doc 3 seccion 17.6): cada cambio de estado de una ubicacion deja su fila en el historial, el historial
/// respeta el tenant y el denominador de ocupacion lo lee por instante de muestreo.
/// </summary>
public sealed class HospitalizacionHistorialEstadosTests
{
    private static readonly DateOnly Hoy = new(2026, 12, 5);
    private static readonly HospitalizacionPermisos P = H.Todo with { Kpis = true };
    private static readonly LocationOperacionContexto Bloquea = new(true, false);

    private sealed class AuditorNulo : IClinicalReadAuditor
    {
        public Task RegistrarLecturaAsync(LecturaClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarExportacionAsync(ExportacionClinicaCmd cmd, CancellationToken ct = default) => Task.CompletedTask;
        public Task RegistrarBusquedaAsync(Guid usuarioId, string textoBusquedaHash, int resultados, string pantalla, CancellationToken ct = default) =>
            Task.CompletedTask;
    }

    private static List<LocationEstadoHistorial> Historial(H h, Guid location)
    {
        var filas = new List<LocationEstadoHistorial>();
        h.Editar(db => filas = db.LocationEstadosHistorial.Where(x => x.LocationId == location).ToList()
            .OrderBy(x => x.Desde).ThenBy(x => x.CreatedAt).ToList());
        return filas;
    }

    [Fact]
    public async Task Cada_cambio_de_estado_deja_su_fila_encadenada()
    {
        var h = await H.CrearAsync();
        var ep = await h.IngresadoAsync("9201", "101A");
        await h.EgresadoAsync(ep);
        await h.K.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(h.Camas["102A"], LocationEstado.Bloqueada, "Sin colchon"), Bloquea);
        Guid habitacion103 = Guid.Empty;
        h.Editar(db => habitacion103 = db.Locations.Single(l => l.Id == h.Camas["103"]).ParentId!.Value);
        await h.K.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(habitacion103, LocationEstado.Mantenimiento, "Pintura"), Bloquea);

        var cama = Historial(h, h.Camas["101A"]);
        Assert.Null(cama[0].EstadoAnterior);
        Assert.Equal(LocationEstado.Disponible, cama[0].EstadoNuevo);
        Assert.Contains(cama, f => f.EstadoNuevo == LocationEstado.Ocupada);
        Assert.Equal(LocationEstado.Limpieza, cama[^1].EstadoNuevo);
        for (var i = 1; i < cama.Count; i++) Assert.Equal(cama[i - 1].EstadoNuevo, cama[i].EstadoAnterior);
        Assert.All(cama, f => Assert.Equal(h.Suc.Id, f.SucursalId));

        var bloqueada = Historial(h, h.Camas["102A"])[^1];
        Assert.Equal((LocationEstado.Disponible, LocationEstado.Bloqueada, "Sin colchon"), (bloqueada.EstadoAnterior, bloqueada.EstadoNuevo, bloqueada.Motivo));
        Assert.NotNull(bloqueada.UsuarioId);
        // Cascada: la cama libre de la habitacion en mantenimiento tambien deja su fila.
        Assert.Equal(LocationEstado.Mantenimiento, Historial(h, h.Camas["103"])[^1].EstadoNuevo);
    }

    [Fact]
    public async Task El_historial_no_cruza_tenants()
    {
        var nombre = "hist-" + Guid.NewGuid();
        var a = await H.CrearAsync(db: nombre);
        var b = await H.CrearAsync(db: nombre, tenantId: Guid.NewGuid());
        await b.K.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(b.Camas["101A"], LocationEstado.Bloqueada, "Otro tenant"), Bloquea);

        var ajenas = 0;
        a.Editar(db => ajenas = db.LocationEstadosHistorial.Count(x => x.LocationId == b.Camas["101A"]));
        Assert.Equal(0, ajenas);
        Assert.Equal(LocationEstado.Bloqueada, Historial(b, b.Camas["101A"])[^1].EstadoNuevo);

        // Otra sede del mismo tenant: sus filas llevan su sede y no entran en el denominador de la primera.
        var otra = a.K.Sucursal("OTR", "OTRA SEDE");
        var sede = await a.K.Locations.AsegurarSedeAsync(otra.Id);
        var unidad = (await a.K.Locations.GuardarAsync(new GuardarLocationCmd(null, sede, LocationNivel.Unidad, "Piso otra", "HOTR", null,
            LocationServicio.Hospitalizacion, null, null, null, false, 1))).Id;
        var hab = (await a.K.Locations.GuardarAsync(new GuardarLocationCmd(null, unidad, LocationNivel.Habitacion, "901", "H901", null, null, null, null, null, false, 1))).Id;
        var camaOtra = (await a.K.Locations.GuardarAsync(new GuardarLocationCmd(null, hab, LocationNivel.Cama, "901A", "901A", null, null, null, null, null, false, 1))).Id;
        await a.K.Locations.CambiarEstadoAsync(new CambiarEstadoLocationCmd(camaOtra, LocationEstado.Bloqueada, "Otra sede"), Bloquea);
        Assert.All(Historial(a, camaOtra), f => Assert.Equal(otra.Id, f.SucursalId));
        var deLaPrimera = new List<Guid>();
        a.Editar(db => deLaPrimera = db.LocationEstadosHistorial.Where(x => x.SucursalId == a.Suc.Id).Select(x => x.LocationId).Distinct().ToList());
        Assert.DoesNotContain(camaOtra, deLaPrimera);
        var kpis = new HospitalizacionKpiService(a.K.Factory, a.K.Tenant, a.K.Clock, new MemoryCache(new MemoryCacheOptions()), a.Politicas, a.Servicio,
            new AuditorNulo());
        Assert.Equal("5 camas activas hoy", (await kpis.GetResumenAsync(a.Suc.Id, null, Hoy, Hoy, P)).Operativos.Single(x => x.Clave == "ocupacionP75Pct").Denominador);
    }

    [Fact]
    public async Task La_ocupacion_sigue_dos_cambios_de_la_misma_cama_y_una_cama_creada_a_mitad_del_dia()
    {
        var h = await H.CrearAsync();
        var a = await h.IngresadoAsync("9221", "101A");
        var b = await h.IngresadoAsync("9222", "101B");
        var d0 = new DateTimeOffset(2026, 12, 5, 5, 0, 0, TimeSpan.Zero);   // 00:00 de Colombia
        Guid habitacion103 = Guid.Empty;
        h.Editar(db =>
        {
            foreach (var u in db.EpisodioUbicaciones.Where(u => u.EpisodioId == a || u.EpisodioId == b).ToList()) u.Desde = d0;
            db.EpisodioUbicaciones.Single(u => u.EpisodioId == b && u.Hasta == null).Hasta = d0.AddHours(8);
            foreach (var l in db.Locations.ToList()) l.CreatedAt = d0.AddDays(-1);
            foreach (var x in db.LocationEstadosHistorial.ToList()) x.Desde = d0.AddDays(-1);
            habitacion103 = db.Locations.Single(l => l.Id == h.Camas["103"]).ParentId!.Value;
        });
        void Estado(string cama, LocationEstado e, int hora) => h.Editar(db =>
        {
            var l = db.Locations.Single(x => x.Id == h.Camas[cama]);
            (l.Estado, l.EstadoDesde, l.EstadoMotivo) = (e, d0.AddHours(hora), "Prueba ola 9");
        });
        // 101B: ocupada hasta las 8, limpieza a las 8 y disponible a las 9 (dos cambios: sigue contando).
        Estado("101B", LocationEstado.Limpieza, 8);
        Estado("101B", LocationEstado.Disponible, 9);
        // 102A: mantenimiento de 6 a 12 (dos cambios: sale y vuelve).
        Estado("102A", LocationEstado.Mantenimiento, 6);
        Estado("102A", LocationEstado.Disponible, 12);
        // 104: cama nueva desde las 18.
        Guid nueva = Guid.Empty;
        h.Editar(db =>
        {
            var l = new Location { TenantId = h.K.Tenant.TenantId!.Value, ParentId = habitacion103, Nivel = LocationNivel.Cama, Nombre = "104", Codigo = "104", Estado = LocationEstado.Disponible,
                EstadoDesde = d0.AddHours(18), Activo = true, Capacidad = 1 };
            db.Locations.Add(l);
            nueva = l.Id;
        });
        h.Editar(db => db.Locations.Single(l => l.Id == nueva).CreatedAt = d0.AddHours(18));
        h.Avanzar(TimeSpan.FromDays(1));

        var kpis = new HospitalizacionKpiService(h.K.Factory, h.K.Tenant, h.K.Clock, new MemoryCache(new MemoryCacheOptions()), h.Politicas, h.Servicio,
            new AuditorNulo());
        var o = (await kpis.GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P)).Operativos.Single(f => f.Clave == "ocupacionP75Pct");

        // h0-5: 2/5 = 40 %; h6-7: 2/4 = 50 %; h8-11: 1/4 = 25 %; h12-17: 1/5 = 20 %; h18-23: 1/6. Promedio del dia: 27,5 %.
        Assert.Equal((27.5m, "6 camas activas hoy"), (o.ValorNumerico!.Value, o.Denominador));
        Assert.Equal([LocationEstado.Ocupada, LocationEstado.Limpieza, LocationEstado.Disponible],
            Historial(h, h.Camas["101B"]).Select(x => x.EstadoNuevo).TakeLast(3).ToArray());
    }

    [Fact]
    public async Task La_ocupacion_usa_el_estado_de_cada_cama_en_cada_hora()
    {
        var h = await H.CrearAsync();
        var a = await h.IngresadoAsync("9211", "101A");
        var b = await h.IngresadoAsync("9212", "101B");
        var inicioDia = new DateTimeOffset(2026, 12, 5, 5, 0, 0, TimeSpan.Zero);   // 00:00 de Colombia
        h.Editar(db =>
        {
            foreach (var u in db.EpisodioUbicaciones.Where(u => new[] { a, b }.Contains(u.EpisodioId)).ToList()) u.Desde = inicioDia;
            // Las camas existen desde ayer: su fila inicial del historial tambien.
            foreach (var l in db.Locations.ToList()) l.CreatedAt = inicioDia.AddDays(-1);
            foreach (var x in db.LocationEstadosHistorial.ToList()) x.Desde = inicioDia.AddDays(-1);
            var cama = db.Locations.Single(l => l.Id == h.Camas["102A"]);
            (cama.Estado, cama.EstadoDesde, cama.EstadoMotivo) = (LocationEstado.Bloqueada, inicioDia.AddHours(12), "Bloqueo a mediodia");
        });
        h.Avanzar(TimeSpan.FromDays(1));

        var kpis = new HospitalizacionKpiService(h.K.Factory, h.K.Tenant, h.K.Clock, new MemoryCache(new MemoryCacheOptions()), h.Politicas, h.Servicio,
            new AuditorNulo());
        var o = (await kpis.GetResumenAsync(h.Suc.Id, null, Hoy, Hoy, P)).Operativos.Single(f => f.Clave == "ocupacionP75Pct");

        // 2 ocupadas; 12 horas con 5 camas activas (40 %) y 12 con 4 (50 %): 45 %. Con el estado de hoy daria 50 %.
        Assert.Equal((45m, "4 camas activas hoy"), (o.ValorNumerico!.Value, o.Denominador));
        Assert.Contains("historial de estados", o.Nota);
    }
}
