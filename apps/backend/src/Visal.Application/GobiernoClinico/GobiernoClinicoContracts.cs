using Microsoft.Extensions.DependencyInjection;
using Visal.Application.Common;
using Visal.Domain.Common;
using Visal.Domain.GobiernoClinico;

namespace Visal.Application.GobiernoClinico;

/// <summary>
/// Capa 8 Ola 2 (doc 4 seccion 3.1, ajuste A4 de nivel4): UNICO traductor del usuario de plataforma
/// (<c>ITenantContext.UserId</c>) al usuario del tenant (<c>TenantUser.Id</c>, la FK de aprobadores y aprobaciones).
/// Nadie mas traduce ids; la UI nunca lo hace.
/// </summary>
public interface IUsuarioTenantActual
{
    /// <summary><c>TenantUser</c> ACTIVO del tenant del contexto para el usuario actual; null si no hay.</summary>
    Task<Guid?> TenantUserIdAsync(CancellationToken ct = default);
}

/// <summary>Doc 4 seccion 3.1 (COMPARTIDO con Capas 9+): quien puede aprobar y la aprobacion misma.</summary>
public interface IAprobacionClinicaService
{
    /// <summary>
    /// true si <paramref name="usuarioId"/> (= <c>TenantUser.Id</c>, aclaracion A4) tiene fila ACTIVA en
    /// aprobadores_clinicos con ese ambito y (SucursalId == sucursalId o SucursalId == null).
    /// </summary>
    Task<bool> PuedeAprobarAsync(Guid usuarioId, string ambito, Guid? sucursalId, CancellationToken ct = default);

    /// <summary>Igual que <see cref="PuedeAprobarAsync"/> para el usuario actual (la traduccion la hace el servicio).</summary>
    Task<bool> PuedeAprobarUsuarioActualAsync(string ambito, Guid? sucursalId, CancellationToken ct = default);

    /// <summary>
    /// Borrador -> Aprobado del objeto del ambito. El aprobador es SIEMPRE el usuario actual (nunca un parametro); lanza
    /// <see cref="InvalidOperationException"/> si no es aprobador clinico del ambito y la sede del objeto. Escribe
    /// Estado, AprobadoPorUsuarioId, AprobadoEn y EvidenciaAprobacionUrl y audita <c>gobierno_clinico.aprobar</c>.
    /// </summary>
    Task AprobarAsync(string ambito, Guid objetoId, Guid? sucursalId, string? evidenciaUrl, CancellationToken ct = default);
}

/// <summary>CRUD de /config/aprobadores-clinicos (permiso cfg-aprobadores-clinicos). Nunca DELETE; todo auditado.</summary>
public interface IAprobadorClinicoService
{
    Task<IReadOnlyList<AprobadorClinicoDto>> ListarAsync(string? ambito, Guid? sucursalId, bool incluirInactivos, CancellationToken ct = default);
    /// <summary>Alta (Id vacio) o edicion; UNIQUE (usuario, ambito, sede) con mensaje en espanol.</summary>
    Task<AprobadorClinicoDto> GuardarAsync(AprobadorClinicoDto dto, CancellationToken ct = default);
    Task InactivarAsync(Guid id, string motivo, CancellationToken ct = default);
    /// <summary>Ambitos registrados por las capas + los ya usados en el tenant.</summary>
    Task<IReadOnlyList<string>> ListarAmbitosAsync(CancellationToken ct = default);
    /// <summary>Usuarios activos del tenant para el buscador de la pantalla (Id = TenantUser.Id).</summary>
    Task<IReadOnlyList<UsuarioTenantOpcion>> ListarUsuariosAsync(string? texto, CancellationToken ct = default);
}

public sealed record AprobadorClinicoDto(Guid Id, Guid? SucursalId, string? SucursalNombre, Guid UsuarioId, string UsuarioNombre,
    string Ambito, string? Cargo, bool Activo);

public sealed record UsuarioTenantOpcion(Guid TenantUserId, string Nombre, string Email);

/// <summary>Ambitos de esta capa (doc 3 seccion 2.2).</summary>
public static class AmbitosAprobacion
{
    public const string TriajeProtocolo = "triaje.protocolo";
    public const string UrgenciasPolicy = "urgencias.policy";
    // Capa 9.
    public const string HospitalizacionPolicy = "hospitalizacion.policy";
    public const string HospitalizacionChecklistEgreso = "hospitalizacion.checklist_egreso";
    /// <summary>Formatos clinicos. No es una version aprobable: la aprobacion la guarda la politica de la capa que lo usa.</summary>
    public const string FormularioClinico = "formulario.clinico";
}

/// <summary>Mapeo ambito -> entidad aprobable (doc 4 seccion 3.1). Una capa lo registra con AddAprobacionAmbito.</summary>
public sealed class AmbitoAprobacion(string ambito, Func<IApplicationDbContext, Guid, CancellationToken, Task<IVersionClinicaAprobable?>> cargar)
{
    public string Ambito { get; } = ambito;
    public Func<IApplicationDbContext, Guid, CancellationToken, Task<IVersionClinicaAprobable?>> Cargar { get; } = cargar;
}

public interface IAmbitoAprobacionRegistry
{
    IReadOnlyCollection<string> Ambitos { get; }
    AmbitoAprobacion? Buscar(string ambito);
}

public sealed class AmbitoAprobacionRegistry(IEnumerable<AmbitoAprobacion> ambitos) : IAmbitoAprobacionRegistry
{
    private readonly Dictionary<string, AmbitoAprobacion> _porAmbito = ambitos.ToDictionary(a => a.Ambito, StringComparer.Ordinal);
    public IReadOnlyCollection<string> Ambitos => _porAmbito.Keys;
    public AmbitoAprobacion? Buscar(string ambito) => _porAmbito.GetValueOrDefault(ambito);
}

public static class AprobacionAmbitoServiceCollectionExtensions
{
    /// <summary>
    /// Registra un ambito aprobable. <paramref name="set"/> elige el DbSet (con el query filter del tenant), p. ej.
    /// <c>db =&gt; db.ProtocolosTriajeVersion</c>.
    /// </summary>
    public static IServiceCollection AddAprobacionAmbito<T>(this IServiceCollection services, string ambito,
        Func<IApplicationDbContext, IQueryable<T>> set) where T : BaseEntity, IVersionClinicaAprobable
    {
        services.AddSingleton(new AmbitoAprobacion(ambito, async (db, id, ct) =>
            await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(set(db), x => x.Id == id, ct)));
        return services;
    }
}
