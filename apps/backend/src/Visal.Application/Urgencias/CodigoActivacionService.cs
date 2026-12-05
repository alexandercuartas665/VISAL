using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Application.Episodios;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 doc 3 seccion 7.1 y doc 4 seccion 3 (D17): catalogo de tipos de codigo del tenant. Ola 2: solo listar y
/// guardar. Nunca DELETE (Activo = false). El Codigo es la clave de la FK compuesta (tenant_id, tipo): no cambia
/// una vez creado (A5). Ola 5A: operacion de los codigos en CodigoActivacionOperacion.cs.
/// </summary>
public sealed partial class CodigoActivacionService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IAuditWriter audit,
    TimeProvider clock,
    IUrgenciasPolicyService politicas,
    IAlertaClinicaService alertas,
    IEpisodioUbicacionService ubicaciones,
    ICodigoActivacionNotifier notifier,
    ILogger<CodigoActivacionService> log) : ICodigoActivacionService
{
    public const int CodigoMaxLength = 40;
    public const int NombreMaxLength = 200;

    [GeneratedRegex("^[A-Za-z0-9_-]+$")]
    private static partial Regex CodigoValido();

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex ColorValido();

    public async Task<IReadOnlyList<CodigoActivacionTipoDto>> ListarTiposAsync(bool soloActivos, CancellationToken ct = default)
    {
        using var db = dbFactory.Create();
        var q = db.CodigoActivacionTipos.AsNoTracking().AsQueryable();
        if (soloActivos) { q = q.Where(t => t.Activo); }
        return await q.OrderBy(t => t.Orden).ThenBy(t => t.Nombre)
            .Select(t => new CodigoActivacionTipoDto(t.Id, t.Codigo, t.Nombre, t.Color, t.Activo, t.EsSeed, t.RequiereEpisodio, t.Orden))
            .ToListAsync(ct);
    }

    public async Task<CodigoActivacionTipoDto> GuardarTipoAsync(CodigoActivacionTipoDto dto, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        if (tenant.TenantId is not Guid tid) { throw new InvalidOperationException("Sin empresa activa para guardar el tipo de codigo."); }
        if (tenant.UserId is not Guid actor) { throw new InvalidOperationException("Sin usuario activo para guardar el tipo de codigo."); }
        var nombre = (dto.Nombre ?? "").Trim();
        if (nombre.Length == 0) { throw new InvalidOperationException("Indica el nombre del tipo de codigo."); }
        if (nombre.Length > NombreMaxLength) { throw new InvalidOperationException($"El nombre admite maximo {NombreMaxLength} caracteres."); }
        var color = string.IsNullOrWhiteSpace(dto.Color) ? null : dto.Color.Trim();
        if (color is not null && !ColorValido().IsMatch(color)) { throw new InvalidOperationException("El color debe tener el formato #RRGGBB."); }

        using var db = dbFactory.Create();
        CodigoActivacionTipo fila;
        object? antes = null;
        if (dto.Id == Guid.Empty)
        {
            var codigo = (dto.Codigo ?? "").Trim();
            if (codigo.Length == 0) { throw new InvalidOperationException("Indica el codigo (clave) del tipo."); }
            if (codigo.Length > CodigoMaxLength || !CodigoValido().IsMatch(codigo))
            {
                throw new InvalidOperationException($"El codigo admite solo letras, numeros, guion y guion bajo (maximo {CodigoMaxLength}).");
            }
            if (await db.CodigoActivacionTipos.AnyAsync(t => t.Codigo.ToLower() == codigo.ToLower(), ct))
            {
                throw new InvalidOperationException($"Ya existe un tipo de codigo \"{codigo}\" en esta empresa.");
            }
            fila = new CodigoActivacionTipo { TenantId = tid, Codigo = codigo, EsSeed = false };
            db.CodigoActivacionTipos.Add(fila);
        }
        else
        {
            fila = await db.CodigoActivacionTipos.FirstOrDefaultAsync(t => t.Id == dto.Id, ct) ?? throw new InvalidOperationException("El tipo de codigo no existe.");
            if (!string.Equals(fila.Codigo, (dto.Codigo ?? "").Trim(), StringComparison.Ordinal))
            {
                throw new InvalidOperationException("El codigo (clave) de un tipo no se cambia: crea un tipo nuevo e inactiva este.");
            }
            antes = Foto(fila);
        }
        fila.Nombre = nombre;
        fila.Color = color;
        fila.Activo = dto.Activo;
        fila.RequiereEpisodio = dto.RequiereEpisodio;
        fila.Orden = dto.Orden;
        audit.Write(db, actor, "urgencias.codigo_tipo.guardar", nameof(CodigoActivacionTipo), fila.Id, antes, Foto(fila), tenantId: tid);
        await db.SaveChangesAsync(ct);
        return new CodigoActivacionTipoDto(fila.Id, fila.Codigo, fila.Nombre, fila.Color, fila.Activo, fila.EsSeed, fila.RequiereEpisodio, fila.Orden);
    }

    private static object Foto(CodigoActivacionTipo t) => new { t.Codigo, t.Nombre, t.Color, t.Activo, t.RequiereEpisodio, t.Orden };
}
