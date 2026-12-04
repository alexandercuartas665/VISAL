using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Episodios;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence.Etl;

namespace Visal.Integration.Tests.Episodios;

/// <summary>
/// Fase 8.1 Ola 3 (doc 5): ETL homecare en Postgres real con fecha de corte fija (2026-12-03) y cierre diario D15.
/// Tenant A tiene 2 sedes (SCL, BOG) para probar la huerfana de sede; tenant B una sola (fallback por unica sede).
/// </summary>
public sealed class EtlEpisodiosHomecarePgTests(EpisodiosPgFixture fx) : IClassFixture<EpisodiosPgFixture>
{
    private const string Hoy = "DATE '2026-12-03'";

    private sealed class Reloj(DateTimeOffset ahora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => ahora;
    }

    private sealed record Semilla(Guid TenantA, Guid TenantB, Guid SclId, Guid Vencida, Guid Vigente, Guid Futura, Guid Anomalia,
        Guid SinMatch, Guid PreviaApp, Guid AsigB, Guid HcSesion, Guid HcSuelta, Guid NotaTurno, Guid NotaHc);

    private static DateTimeOffset Bogota(int y, int m, int d) => new DateTimeOffset(y, m, d, 0, 0, 0, TimeSpan.FromHours(-5)).ToUniversalTime();

    private async Task<Semilla> SembrarAsync()
    {
        var ta = await fx.NuevoTenantAsync();
        var tb = await fx.NuevoTenantAsync();
        Guid scl, vencida, vigente, futura, anomalia, sinMatch, previa, asigB, hcSesion, hcSuelta, notaTurno, notaHc;
        await using (var a = fx.NewContext(ta))
        {
            var sedeScl = new Sucursal { TenantId = ta, Codigo = "S-CL", Nombre = "SANTIAGO DE CALI" };
            a.Sucursales.AddRange(sedeScl, new Sucursal { TenantId = ta, Codigo = "BOG", Nombre = "BOGOTA" });
            var pac = new Paciente { TenantId = ta, NumeroDocumento = "100", TipoDocumento = "CC", NombreCompleto = "PACIENTE DOM" };
            var prof = new Profesional { TenantId = ta, NumeroDocumento = "P1", NombreCompleto = "PROFESIONAL DOM" };
            var form = new FormDefinition { Codigo = "HC-DOM", Nombre = "HC DOM", Tipo = "HC" };
            a.Pacientes.Add(pac); a.Profesionales.Add(prof); a.FormDefinitions.Add(form);
            await a.SaveChangesAsync();
            scl = sedeScl.Id;
            var lote = new AsignacionLote { TenantId = ta, PacienteId = pac.Id, Sucursal = "SANTIAGO DE CALI", ContratoCodigo = "C1" };
            a.AsignacionLotes.Add(lote);
            await a.SaveChangesAsync();
            Asignacion Asig(string sede, DateOnly ini, DateOnly fin) => new()
            {
                TenantId = ta, LoteId = lote.Id, PacienteId = pac.Id, Sucursal = sede, ServicioId = "S1", NombreServicio = "TERAPIA",
                TipoServicio = "TERAPIA", ContratoCodigo = "C1", Cantidad = 1, FechaInicio = ini, FechaFinal = fin,
            };
            var aVen = Asig("SANTIAGO DE CALI", new(2026, 10, 1), new(2026, 11, 30));
            var aVig = Asig(" santiago de cali ", new(2026, 11, 15), new(2026, 12, 31));
            var aFut = Asig("SANTIAGO DE CALI", new(2026, 12, 20), new(2027, 1, 20));
            var aAno = Asig("SANTIAGO DE CALI", new(2026, 9, 10), new(2026, 9, 1));
            var aSin = Asig("SEDE QUE NO EXISTE", new(2026, 11, 1), new(2026, 12, 31));
            var aPre = Asig("SANTIAGO DE CALI", new(2026, 11, 20), new(2027, 2, 1));
            a.Asignaciones.AddRange(aVen, aVig, aFut, aAno, aSin, aPre);
            await a.SaveChangesAsync();
            (vencida, vigente, futura, anomalia, sinMatch, previa) = (aVen.Id, aVig.Id, aFut.Id, aAno.Id, aSin.Id, aPre.Id);

            var turnoVig = new AsignacionTurno { TenantId = ta, AsignacionId = aVig.Id, ProfesionalId = prof.Id, Cantidad = 1 };
            var turnoVen = new AsignacionTurno { TenantId = ta, AsignacionId = aVen.Id, ProfesionalId = prof.Id, Cantidad = 1 };
            a.AsignacionTurnos.AddRange(turnoVig, turnoVen);
            await a.SaveChangesAsync();
            var sesion = new AsignacionTurnoSesion { TenantId = ta, AsignacionTurnoId = turnoVig.Id, SessionNo = 1, FechaAtencion = new(2026, 11, 16) };
            a.AsignacionTurnoSesiones.Add(sesion);
            var hc1 = new HistoriaClinica { TenantId = ta, PacienteId = pac.Id, FormDefinitionId = form.Id, FechaApertura = Bogota(2026, 11, 16) };
            var hc2 = new HistoriaClinica { TenantId = ta, PacienteId = pac.Id, FormDefinitionId = form.Id, FechaApertura = Bogota(2026, 11, 17) };
            a.HistoriasClinicas.AddRange(hc1, hc2);
            await a.SaveChangesAsync();
            a.AsignacionTurnoSesionHcs.Add(new AsignacionTurnoSesionHc { TenantId = ta, SesionId = sesion.Id, HistoriaClinicaId = hc1.Id });
            var nTurno = new NotaMedica { TenantId = ta, PacienteId = pac.Id, HistoriaClinicaId = hc2.Id, AsignacionTurnoId = turnoVen.Id, FechaNota = new(2026, 11, 2) };
            var nHc = new NotaMedica { TenantId = ta, PacienteId = pac.Id, HistoriaClinicaId = hc1.Id, FechaNota = new(2026, 11, 16) };
            a.NotasMedicas.AddRange(nTurno, nHc);
            await a.SaveChangesAsync();
            (hcSesion, hcSuelta, notaTurno, notaHc) = (hc1.Id, hc2.Id, nTurno.Id, nHc.Id);
        }
        await using (var b = fx.NewContext(tb))
        {
            b.Sucursales.Add(new Sucursal { TenantId = tb, Codigo = "MED", Nombre = "MEDELLIN" });
            var pac = new Paciente { TenantId = tb, NumeroDocumento = "200", TipoDocumento = "CC", NombreCompleto = "PACIENTE B" };
            b.Pacientes.Add(pac);
            await b.SaveChangesAsync();
            var lote = new AsignacionLote { TenantId = tb, PacienteId = pac.Id, Sucursal = "OTRO NOMBRE", ContratoCodigo = "C2" };
            b.AsignacionLotes.Add(lote);
            await b.SaveChangesAsync();
            var asig = new Asignacion
            {
                TenantId = tb, LoteId = lote.Id, PacienteId = pac.Id, Sucursal = "OTRO NOMBRE", ServicioId = "S2", NombreServicio = "TERAPIA",
                TipoServicio = "TERAPIA", ContratoCodigo = "C2", Cantidad = 1, FechaInicio = new(2026, 11, 1), FechaFinal = new(2026, 12, 15),
            };
            b.Asignaciones.Add(asig);
            await b.SaveChangesAsync();
            asigB = asig.Id;
        }
        return new Semilla(ta, tb, scl, vencida, vigente, futura, anomalia, sinMatch, previa, asigB, hcSesion, hcSuelta, notaTurno, notaHc);
    }

    private async Task CorrerEtlAsync()
    {
        await using var db = fx.NewContext(null);
        await db.Database.ExecuteSqlRawAsync(EtlEpisodiosHomecare.Script(Hoy));
    }

    [Fact]
    public async Task Etl_crea_un_episodio_por_asignacion_enlaza_hc_y_notas_y_es_idempotente()
    {
        var s = await SembrarAsync();
        // Un episodio domiciliario abierto antes por la app (consume el consecutivo DOM-SCL-2026 = 1).
        var app = fx.Para(s.TenantA, new Reloj(new DateTimeOffset(2026, 11, 20, 15, 0, 0, TimeSpan.Zero)));
        await using (var c = fx.NewContext(s.TenantA))
        {
            var pac = await c.Pacientes.FirstAsync();
            var previo = await app.Episodios.AbrirAsync(new AbrirEpisodioCmd(pac.Id, EpisodioTipo.Domiciliario, s.SclId, EpisodioEstado.InProgress,
                EpisodioPrioridad.Electivo, null, EpisodioTipoIngreso.Domiciliario, null, s.PreviaApp, false, null, null, null));
            Assert.Equal("DOM-SCL-2026-00001", previo.Numero);
            Assert.Equal(previo.Id, (await c.Asignaciones.AsNoTracking().FirstAsync(x => x.Id == s.PreviaApp)).EpisodioId);
        }

        await CorrerEtlAsync();
        await VerificarAsync(s);
        await CorrerEtlAsync(); // idempotente
        await VerificarAsync(s);

        await using var r = fx.NewContext(null);
        var reporte = await r.Database.SqlQueryRaw<FilaReporte>(EtlEpisodiosHomecare.Reporte).ToListAsync();
        Assert.Contains(reporte, f => f.tenant_id == s.TenantA && f.metrica.StartsWith("a1") && f.cantidad == 1);
        Assert.Contains(reporte, f => f.tenant_id == s.TenantA && f.metrica.StartsWith("b ") && f.cantidad == 1);
        Assert.DoesNotContain(reporte, f => f.tenant_id == s.TenantA && f.metrica.StartsWith("c "));
        Assert.Contains(reporte, f => f.tenant_id == s.TenantA && f.metrica == "e anomalias fin antes de inicio" && f.cantidad == 1);
    }

    private async Task VerificarAsync(Semilla s)
    {
        await using var a = fx.NewContext(s.TenantA);
        var eps = await a.Episodios.AsNoTracking().Where(e => e.Tipo == EpisodioTipo.Domiciliario).ToListAsync();
        Assert.Equal(5, eps.Count); // 4 del ETL + el previo de la app; la huerfana de sede no tiene
        Episodio De(Guid asig) => eps.Single(e => e.AsignacionId == asig);

        var ven = De(s.Vencida);
        Assert.Equal(EpisodioEstado.Finished, ven.Estado);
        Assert.Equal(Bogota(2026, 11, 30), ven.FechaFin);
        Assert.Equal(EpisodioTipoEgreso.CierreContractual, ven.TipoEgreso);
        var vig = De(s.Vigente);
        Assert.Equal(EpisodioEstado.InProgress, vig.Estado);
        Assert.Null(vig.FechaFin);
        Assert.Equal(Bogota(2026, 11, 15), vig.FechaInicio);
        Assert.Equal("2026-12-31", JsonDocument.Parse(vig.DatosExtraJson).RootElement.GetProperty("fechaFinContractual").GetString());
        Assert.Equal(EpisodioEstado.Planned, De(s.Futura).Estado);
        var ano = De(s.Anomalia);
        Assert.Equal(EpisodioEstado.Finished, ano.Estado);
        Assert.Equal(Bogota(2026, 9, 10), ano.FechaFin);
        Assert.True(JsonDocument.Parse(ano.DatosExtraJson).RootElement.GetProperty("anomaliaFinAntesInicio").GetBoolean());
        Assert.DoesNotContain(eps, e => e.AsignacionId == s.SinMatch);

        // Numeracion por sede (codigo normalizado S-CL -> SCL) continuando el consecutivo de la app.
        Assert.Equal(new[] { "DOM-SCL-2026-00001", "DOM-SCL-2026-00002", "DOM-SCL-2026-00003", "DOM-SCL-2026-00004", "DOM-SCL-2026-00005" },
            eps.Select(e => e.Numero).OrderBy(n => n).ToArray());
        Assert.Equal("DOM-SCL-2026-00002", ano.Numero); // orden por fecha de inicio
        Assert.Equal(5, (await a.Consecutivos.AsNoTracking().SingleAsync(c => c.Clave == "episodio:DOM:SCL:2026")).Valor);

        var asigs = await a.Asignaciones.AsNoTracking().ToListAsync();
        Assert.All(asigs.Where(x => x.Id != s.SinMatch), x => Assert.Equal(De(x.Id).Id, x.EpisodioId));
        Assert.Null(asigs.Single(x => x.Id == s.SinMatch).EpisodioId);

        Assert.Equal(vig.Id, (await a.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == s.HcSesion)).EpisodioId);
        Assert.Null((await a.HistoriasClinicas.AsNoTracking().SingleAsync(h => h.Id == s.HcSuelta)).EpisodioId);
        Assert.Equal(ven.Id, (await a.NotasMedicas.AsNoTracking().SingleAsync(n => n.Id == s.NotaTurno)).EpisodioId);
        Assert.Equal(vig.Id, (await a.NotasMedicas.AsNoTracking().SingleAsync(n => n.Id == s.NotaHc)).EpisodioId);

        await using var b = fx.NewContext(s.TenantB);
        var eb = await b.Episodios.AsNoTracking().SingleAsync();
        Assert.Equal("DOM-MED-2026-00001", eb.Numero); // unica sede activa del tenant: fallback
        Assert.Equal(s.AsigB, eb.AsignacionId);
    }

    [Fact]
    public async Task Cierre_diario_cierra_vencidos_inicia_planeados_y_respeta_tenant()
    {
        var s = await SembrarAsync();
        await CorrerEtlAsync();

        // 2027-01-01 07:00 Bogota: la vigente (fin 2026-12-31) vencio y la futura (inicio 2026-12-20) ya arranco.
        var reloj = new Reloj(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var r = await fx.Para(s.TenantA, reloj).Cierre.CorrerAsync();
        Assert.Equal(new DateOnly(2027, 1, 1), r.Hoy);
        Assert.Equal(1, r.Cerrados);
        Assert.Equal(1, r.Iniciados);
        Assert.Equal(0, r.Errores);

        await using (var a = fx.NewContext(s.TenantA))
        {
            var vig = await a.Episodios.AsNoTracking().SingleAsync(e => e.AsignacionId == s.Vigente);
            Assert.Equal(EpisodioEstado.Finished, vig.Estado);
            Assert.Equal(EpisodioTipoEgreso.CierreContractual, vig.TipoEgreso);
            Assert.Equal(Bogota(2026, 12, 31), vig.FechaFin);
            Assert.Equal(EpisodioEstado.InProgress, (await a.Episodios.AsNoTracking().SingleAsync(e => e.AsignacionId == s.Futura)).Estado);
            Assert.True(await a.SuperAdminAuditLogs.AnyAsync(l => l.EntityId == vig.Id && l.ActionName == "episodio.cerrar"));
        }
        // Tenant B (fin 2026-12-15, ya vencido) no se toca al correr el de A.
        await using (var b = fx.NewContext(s.TenantB))
            Assert.Equal(EpisodioEstado.InProgress, (await b.Episodios.AsNoTracking().SingleAsync()).Estado);

        var otraVez = await fx.Para(s.TenantA, reloj).Cierre.CorrerAsync(); // idempotente
        Assert.Equal((0, 0, 0), (otraVez.Cerrados, otraVez.Iniciados, otraVez.Errores));
    }

    private sealed record FilaReporte(Guid tenant_id, string metrica, long cantidad);
}
