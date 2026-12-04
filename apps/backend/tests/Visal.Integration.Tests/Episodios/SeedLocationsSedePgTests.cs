using Microsoft.EntityFrameworkCore;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence.Etl;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// Fase 8.1 Ola 4 (doc 5): seed del Location Sede por sucursal en Postgres real. Una raiz por sucursal activa,
/// codigo normalizado salvo colision (dos sucursales que normalizan igual o codigo ya usado por otra location),
/// codigos independientes por tenant, inactivas y sedes ya creadas intactas, segunda corrida sin cambios.
/// </summary>
public sealed class SeedLocationsSedePgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    [Fact]
    public async Task Seed_crea_una_sede_por_sucursal_activa_sin_duplicar_y_respeta_colisiones()
    {
        var ta = await fx.NuevoTenantAsync();
        var tb = await fx.NuevoTenantAsync();
        Guid sCl, sClBis, med, pas, arm, xyz, bScl, armSedeId;
        await using (var a = fx.NewContext(ta))
        {
            var s1 = new Sucursal { TenantId = ta, Codigo = "s-cl", Nombre = "CALI NORTE" };
            var s2 = new Sucursal { TenantId = ta, Codigo = "SCL", Nombre = "CALI SUR" };
            var s3 = new Sucursal { TenantId = ta, Codigo = " MED ", Nombre = "MEDELLIN" };
            var s4 = new Sucursal { TenantId = ta, Codigo = "PAS", Nombre = "PASTO", Activo = false };
            var s5 = new Sucursal { TenantId = ta, Codigo = "ARM", Nombre = "ARMENIA" };
            var s6 = new Sucursal { TenantId = ta, Codigo = "XYZ", Nombre = "OTRA" };
            a.Sucursales.AddRange(s1, s2, s3, s4, s5, s6);
            await a.SaveChangesAsync();
            // ARMENIA ya tiene su sede (creada por la app) y una unidad que usa el codigo "XYZ".
            var sedeArm = new Location { TenantId = ta, Nivel = LocationNivel.Sede, Nombre = "ARMENIA", Codigo = "ARM", SucursalId = s5.Id };
            a.Locations.Add(sedeArm);
            await a.SaveChangesAsync();
            a.Locations.Add(new Location { TenantId = ta, ParentId = sedeArm.Id, Nivel = LocationNivel.Unidad, Nombre = "Urgencias", Codigo = "XYZ" });
            await a.SaveChangesAsync();
            (sCl, sClBis, med, pas, arm, xyz, armSedeId) = (s1.Id, s2.Id, s3.Id, s4.Id, s5.Id, s6.Id, sedeArm.Id);
        }
        await using (var b = fx.NewContext(tb))
        {
            var s = new Sucursal { TenantId = tb, Codigo = "SCL", Nombre = "CALI" };
            b.Sucursales.Add(s);
            await b.SaveChangesAsync();
            bScl = s.Id;
        }

        await using (var db = fx.NewContext(null))
            Assert.True(await db.Database.ExecuteSqlRawAsync(SeedLocationsSede.Script) >= 5);

        await using (var a = fx.NewContext(ta))
        {
            var sedes = await a.Locations.AsNoTracking().Where(l => l.Nivel == LocationNivel.Sede).ToListAsync();
            Assert.Equal(5, sedes.Count); // s1, s2, s3, s6 nuevas + ARMENIA previa; PASTO inactiva no
            Location Sede(Guid suc) => Assert.Single(sedes, l => l.SucursalId == suc);
            Assert.Null(Sede(sCl).Codigo);      // "s-cl" y "SCL" normalizan igual: ninguna se queda el codigo
            Assert.Null(Sede(sClBis).Codigo);
            Assert.Equal("MED", Sede(med).Codigo);
            Assert.Equal("MEDELLIN", Sede(med).Nombre);
            Assert.Null(Sede(xyz).Codigo);      // "XYZ" ya lo usa la unidad de ARMENIA
            Assert.Equal(armSedeId, Sede(arm).Id);
            Assert.DoesNotContain(sedes, l => l.SucursalId == pas);
            Assert.All(sedes, l =>
            {
                Assert.Null(l.ParentId);
                Assert.Equal(LocationEstado.Disponible, l.Estado);
                Assert.True(l.Activo);
            });
        }
        await using (var b = fx.NewContext(tb))
        {
            var sede = Assert.Single(await b.Locations.AsNoTracking().ToListAsync());
            Assert.Equal(bScl, sede.SucursalId);
            Assert.Equal("SCL", sede.Codigo); // el codigo es unico por tenant, no global
        }

        await using (var db = fx.NewContext(null))
            Assert.Equal(0, await db.Database.ExecuteSqlRawAsync(SeedLocationsSede.Script));
    }
}
