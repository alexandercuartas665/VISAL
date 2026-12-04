using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Episodios;

/// <summary>
/// Numero visible del episodio "{PREFIJO}-{SEDE}-{yyyy}-{00000}" (Fase 8.1 doc 3 seccion 9). SEDE es el
/// codigo de la sucursal normalizado COMPLETO (mayusculas, sin espacios ni guiones; nunca truncado).
/// </summary>
public sealed partial class EpisodioNumeroService(IApplicationDbContextFactory dbFactory, IConsecutivoService consecutivos) : IEpisodioNumeroService
{
    public async Task<string> SiguienteAsync(EpisodioTipo tipo, Guid sucursalId, int anio, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var n = await SiguienteAsync(db, tipo, sucursalId, anio, ct);
        await tx.CommitAsync(ct);
        return n;
    }

    public async Task<string> SiguienteAsync(IApplicationDbContext db, EpisodioTipo tipo, Guid sucursalId, int anio, CancellationToken ct = default)
    {
        EpisodiosDb.RequerirTransaccion(db);
        var codigo = await db.Sucursales.AsNoTracking().Where(s => s.Id == sucursalId).Select(s => s.Codigo).FirstOrDefaultAsync(ct)
            ?? throw new InvalidOperationException("La sede del episodio no existe.");
        var sede = NormalizarSede(codigo);
        if (string.IsNullOrEmpty(sede))
            throw new InvalidOperationException("La sede no tiene codigo; configuralo antes de abrir episodios.");
        var prefijo = Prefijo(tipo);
        var valor = await consecutivos.SiguienteAsync(db, $"episodio:{prefijo}:{sede}:{anio}", ct);
        return $"{prefijo}-{sede}-{anio}-{valor:00000}";
    }

    public static string Prefijo(EpisodioTipo tipo) => tipo switch
    {
        EpisodioTipo.Domiciliario => "DOM",
        EpisodioTipo.ConsultaExterna => "CEX",
        EpisodioTipo.Urgencias => "URG",
        EpisodioTipo.Hospitalizacion => "HOS",
        EpisodioTipo.Uci => "UCI",
        EpisodioTipo.Quirofano => "QX",
        EpisodioTipo.Observacion => "OBS",
        _ => throw new InvalidOperationException($"Tipo de episodio sin prefijo: {tipo}."),
    };

    /// <summary>Equivalente a upper(regexp_replace(codigo, '[\s-]', '', 'g')).</summary>
    public static string NormalizarSede(string? codigo) =>
        string.IsNullOrWhiteSpace(codigo) ? "" : EspaciosYGuiones().Replace(codigo, "").ToUpperInvariant();

    [GeneratedRegex(@"[\s-]")]
    private static partial Regex EspaciosYGuiones();
}
