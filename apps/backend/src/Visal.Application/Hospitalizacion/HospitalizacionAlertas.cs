using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Visal.Application.AlertasClinicas;
using Visal.Application.Common;
using Visal.Domain.Entities;
using Visal.Domain.Hospitalizacion;

namespace Visal.Application.Hospitalizacion;

/// <summary>Alertas del modulo. Los titulos no llevan datos del paciente: solo el numero del episodio y la cama.</summary>
internal static class HospitalizacionAlertas
{
    internal static CrearAlertaCmd Cmd(string tipo, AlertaSeveridad severidad, string titulo, string? detalle, Episodio e, Guid? referenciaId = null,
        string? referenciaTipo = null, object? payload = null, Guid? unidadId = null, string? rol = null) =>
        new(AlertaModulo.Hospitalizacion, tipo, severidad, titulo, detalle, e.Id, e.PacienteId, unidadId ?? e.UnidadActualId, referenciaId, referenciaTipo,
            payload is null ? null : JsonSerializer.Serialize(payload), rol, null);

    internal static Task<AlertaCreacion> ContingenciaAsync(IAlertaClinicaService alertas, IApplicationDbContext db, Guid episodioId, Guid pacienteId, Guid unidadId,
        Location cama, CancellationToken ct) =>
        alertas.CrearSiNoExisteAsync(db, new CrearAlertaCmd(AlertaModulo.Hospitalizacion, HospitalizacionAlertaTipos.ContingenciaActiva, AlertaSeveridad.Advertencia,
            "Paciente en un espacio de contingencia", $"Ocupa {cama.Codigo ?? cama.Nombre}; debe pasar a una cama habilitada.", episodioId, pacienteId,
            unidadId, null, null, null, null, null), ct);

    internal static Task<int> CerrarAsync(IAlertaClinicaService alertas, IApplicationDbContext db, Guid episodioId, string motivo, CancellationToken ct, params string[] tipos) =>
        alertas.CerrarPorEpisodioAsync(db, episodioId, AlertaModulo.Hospitalizacion, tipos, motivo, ct);

    /// <summary>Nombre del rol que recibe el aviso; null = es de la unidad (sin rol configurado, o ya no existe).</summary>
    internal static async Task<string?> RolAsync(IApplicationDbContext db, Guid? rolId, CancellationToken ct) =>
        rolId is Guid id ? await db.Roles.AsNoTracking().Where(r => r.Id == id).Select(r => r.Nombre).FirstOrDefaultAsync(ct) : null;
}
