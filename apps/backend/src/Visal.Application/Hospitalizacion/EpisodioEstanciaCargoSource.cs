using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>
/// Una noche de cama ocupada (dia-cama) con la forma de <c>HechoFacturable</c> de la Capa 17 (doc 4 seccion 3). Lo que
/// resuelve la Capa 17 (contrato, servicio, CUPS) no viaja aqui.
/// </summary>
/// <param name="OrigenId">Guid v5 de (EpisodioUbicacionId, FechaNoche): la misma noche siempre da el mismo origen.</param>
/// <param name="FechaNoche">Fecha local en que empieza la noche.</param>
/// <param name="FechaHecho">Medianoche local (America/Bogota) que cierra la noche, en UTC.</param>
public sealed record HechoEstanciaNoche(Guid OrigenId, Guid PacienteId, Guid SucursalId, Guid EpisodioId, Guid? HistoriaClinicaId,
    Guid EpisodioUbicacionId, Guid LocationId, DateOnly FechaNoche, DateTimeOffset FechaHecho, decimal Cantidad, string Descripcion,
    string? DiagnosticoPrincipal, string? CodigoAutorizacionTexto, string DatosOrigenJson);

/// <summary>
/// D22 (Capa 9 doc 3 seccion 7.1): dia-cama de hospitalizacion para la Capa 17. Lee EpisodioUbicacion y EgresoHospitalario;
/// no crea tabla. Solo publica estancias con cierre administrativo y egreso no anulado (HOS-RN-04).
/// NO implementa ICargoSource ni se registra en DI: la Capa 17 todavia no existe. Cuando llegue, su Ola 1 agrega la
/// interfaz y el registro a proposito (nota en el doc 6 y prueba que lo fija); no debe arrancar sola.
/// </summary>
public sealed class EpisodioEstanciaCargoSource(IApplicationDbContextFactory dbFactory)
{
    /// <summary>CargoOrigenTipo.EpisodioEstancia de la Capa 17.</summary>
    public const int OrigenTipo = 10;

    private static readonly Guid Espacio = new("6f1c2a4e-9b3d-5c7e-8a10-0b2d4f6a8c9e");

    public async IAsyncEnumerable<HechoEstanciaNoche> DescubrirAsync(Guid? sucursalId, DateOnly desde, DateOnly hasta, Guid? pacienteId,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var cerrados = await (from g in db.EgresosHospitalarios.AsNoTracking()
                              join e in db.Episodios.AsNoTracking() on g.EpisodioId equals e.Id
                              where !g.Anulado && g.CierreAdministrativoEn != null && g.SalidaFisicaEn != null && e.Tipo == EpisodioTipo.Hospitalizacion
                                  && (sucursalId == null || e.SucursalId == sucursalId) && (pacienteId == null || e.PacienteId == pacienteId)
                              select new { Egreso = g, Episodio = e }).ToListAsync(ct);
        if (cerrados.Count == 0) yield break;
        var ids = cerrados.Select(x => x.Episodio.Id).ToList();
        var ubicaciones = await db.EpisodioUbicaciones.AsNoTracking().Where(u => ids.Contains(u.EpisodioId) && !u.EsReserva).ToListAsync(ct);
        var ingresos = await db.HospitalizacionIngresos.AsNoTracking().Where(i => ids.Contains(i.EpisodioId)).ToDictionaryAsync(i => i.EpisodioId, ct);
        var historias = (await db.HistoriasClinicas.AsNoTracking().Where(h => h.EpisodioId != null && ids.Contains(h.EpisodioId.Value))
                .Select(h => new { EpisodioId = h.EpisodioId!.Value, h.Id, h.FechaApertura }).ToListAsync(ct))
            .GroupBy(h => h.EpisodioId).ToDictionary(g => g.Key, g => g.OrderBy(h => h.FechaApertura).First().Id);
        var nodos = await db.Locations.AsNoTracking().ToDictionaryAsync(l => l.Id, ct);

        foreach (var c in cerrados.OrderBy(x => x.Episodio.FechaInicio))
        {
            var ingreso = ingresos.GetValueOrDefault(c.Episodio.Id);
            foreach (var u in ubicaciones.Where(x => x.EpisodioId == c.Episodio.Id).OrderBy(x => x.Desde))
            {
                var fin = u.Hasta ?? c.Egreso.SalidaFisicaEn!.Value;
                var cama = nodos.GetValueOrDefault(u.LocationId);
                var unidad = Unidad(nodos, cama);
                foreach (var (noche, hecho) in Noches(u.Desde, fin))
                {
                    var fechaHecho = DateOnly.FromDateTime(HospitalizacionHora.Local(hecho).DateTime);
                    if (fechaHecho < desde || fechaHecho > hasta) continue;
                    ct.ThrowIfCancellationRequested();
                    var datos = JsonSerializer.Serialize(new
                    {
                        episodioUbicacionId = u.Id, locationId = u.LocationId, locationCodigo = cama?.Codigo, unidadId = unidad?.Id, unidadNombre = unidad?.Nombre,
                        servicioTratante = ingreso?.ServicioTratante, fechaNoche = noche.ToString("yyyy-MM-dd"), desde = u.Desde, hasta = fin,
                        esContingencia = cama?.EsContingencia ?? false, aislamiento = ingreso?.AislamientoRequerido?.ToString(),
                    });
                    yield return new HechoEstanciaNoche(OrigenIdDe(u.Id, noche), c.Episodio.PacienteId, c.Episodio.SucursalId, c.Episodio.Id,
                        historias.TryGetValue(c.Episodio.Id, out var hc) ? hc : null, u.Id, u.LocationId, noche, hecho, 1m,
                        $"Dia-cama {unidad?.Nombre ?? "hospitalizacion"} {cama?.Codigo ?? cama?.Nombre} noche {noche:yyyy-MM-dd}",
                        c.Egreso.DiagnosticoEgresoCodigo ?? ingreso?.DiagnosticoIngresoCodigo, ingreso?.AutorizacionNumero, datos);
                }
            }
        }
    }

    /// <summary>Una noche por cada medianoche local en (desde, hasta]: el limite exacto cuenta para la cama que se deja.</summary>
    public static IEnumerable<(DateOnly Noche, DateTimeOffset Hecho)> Noches(DateTimeOffset desde, DateTimeOffset hasta)
    {
        var local = HospitalizacionHora.Local(desde);
        var dia = DateOnly.FromDateTime(local.DateTime).AddDays(1);
        while (true)
        {
            var medianoche = Medianoche(dia);
            if (medianoche > hasta) yield break;
            if (medianoche > desde) yield return (dia.AddDays(-1), medianoche);
            dia = dia.AddDays(1);
        }
    }

    private static DateTimeOffset Medianoche(DateOnly dia)
    {
        var t = dia.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(t, HospitalizacionHora.Bogota.GetUtcOffset(t)).ToUniversalTime();
    }

    private static Location? Unidad(IReadOnlyDictionary<Guid, Location> nodos, Location? nodo)
    {
        for (var n = nodo; n is not null; n = n.ParentId is Guid p ? nodos.GetValueOrDefault(p) : null)
            if (n.Nivel == LocationNivel.Unidad) return n;
        return null;
    }

    /// <summary>UUID v5 (RFC 4122, SHA-1) sobre un espacio propio de esta capa.</summary>
    public static Guid OrigenIdDe(Guid episodioUbicacionId, DateOnly noche)
    {
        var espacio = Espacio.ToByteArray();
        Invertir(espacio);
        var nombre = Encoding.UTF8.GetBytes($"{episodioUbicacionId:N}|{noche:yyyy-MM-dd}");
        var hash = SHA1.HashData([.. espacio, .. nombre]);
        var b = hash[..16];
        b[6] = (byte)((b[6] & 0x0F) | 0x50);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        Invertir(b);
        return new Guid(b);
    }

    /// <summary>Guid guarda los tres primeros campos en little-endian; el RFC los quiere en orden de red.</summary>
    private static void Invertir(byte[] g)
    {
        (g[0], g[1], g[2], g[3]) = (g[3], g[2], g[1], g[0]);
        (g[4], g[5]) = (g[5], g[4]);
        (g[6], g[7]) = (g[7], g[6]);
    }
}
