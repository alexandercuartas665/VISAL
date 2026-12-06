using Visal.Application.Common;
using Visal.Application.Plataforma.Acceso;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 8A (item 11, Q4 de nivel4): guard de la Capa 20 al abrir el episodio de urgencias. Evalua el acceso del
/// usuario al paciente del episodio con <see cref="IClinicalAccessGuard"/>; si es Permitido registra la lectura
/// (pantalla urgencias.episodio, finalidad AtencionDirecta) con <see cref="IClinicalReadAuditor"/>, que solo escribe si
/// la politica lo pide y nunca lanza. Si no es Permitido no registra lectura: la UI bloquea los tabs clinicos y ofrece el
/// acceso de emergencia. No escribe en el log nada del paciente.
/// </summary>
public interface IUrgenciasAccesoClinicoService
{
    Task<UrgenciasAccesoClinicoDto> AbrirEpisodioAsync(Guid episodioId, CancellationToken ct = default);
}

public sealed record UrgenciasAccesoClinicoDto(AccesoClinicoResultado Resultado, string? Mensaje, Guid PacienteId, Guid? AccesoEmergenciaActivoId,
    bool TieneRelacionAsistencial)
{
    public bool Permitido => Resultado == AccesoClinicoResultado.Permitido;
}

public sealed class UrgenciasAccesoClinicoService(
    IApplicationDbContextFactory dbFactory,
    ITenantContext tenant,
    IClinicalAccessGuard guard,
    IClinicalReadAuditor auditor) : IUrgenciasAccesoClinicoService
{
    public const string Pantalla = "urgencias.episodio";
    public const string MsgSinUsuario = "No hay un usuario activo.";

    public async Task<UrgenciasAccesoClinicoDto> AbrirEpisodioAsync(Guid episodioId, CancellationToken ct = default)
    {
        _ = tenant.TenantId ?? throw new InvalidOperationException("No hay un tenant activo.");
        var usuarioId = tenant.UserId ?? throw new InvalidOperationException(MsgSinUsuario);
        Guid pacienteId;
        string? numero;
        using (var db = dbFactory.Create())
        {
            var e = await UrgenciasEpisodioService.EpisodioUrgenciasAsync(db, episodioId, ct);
            pacienteId = e.PacienteId;
            numero = e.Numero;
        }

        var d = await guard.EvaluarAsync(usuarioId, pacienteId, ObjetoClinicoTipo.Episodio, ct);
        if (d.Resultado == AccesoClinicoResultado.Permitido)
        {
            await auditor.RegistrarLecturaAsync(new LecturaClinicaCmd(pacienteId, ObjetoClinicoTipo.Episodio, episodioId, numero, Pantalla,
                AccesoClinicoFinalidad.AtencionDirecta, episodioId, d.AccesoEmergenciaActivoId, null), ct);
        }
        return new UrgenciasAccesoClinicoDto(d.Resultado, d.Mensaje, pacienteId, d.AccesoEmergenciaActivoId, d.TieneRelacionAsistencial);
    }
}
