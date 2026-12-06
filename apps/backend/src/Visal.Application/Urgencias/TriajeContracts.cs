using Visal.Domain.Entities;
using Visal.Domain.Urgencias;

namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 4A (doc 4 seccion 3, alcance aprobado por nivel4 2026-12-05 con C1-C18). Triaje append-only (inicial,
/// reevaluacion, override), signos vitales y reevaluaciones programadas. Los permisos llegan como bool (patron 8.1 y
/// del override del doc 4): triaje, previsualizar y signos exigen urgencias.triaje (C18); override, urgencias.override.
/// </summary>
public interface ITriajeService
{
    /// <summary>
    /// Evalua con TriajeRuleEngine y persiste Triaje + SignoVital extraidos + ReevaluacionProgramada. El inicial mueve
    /// Arrived -> Triaged y agrega el participante Triador. Tipo Override no entra aqui (OverrideAsync).
    /// </summary>
    Task<TriajeDto> RegistrarAsync(RegistrarTriajeCmd cmd, bool tienePermisoTriaje, CancellationToken ct = default);

    /// <summary>
    /// Nueva fila Tipo=Override: copia respuestas y NivelCalculado del vigente; cambia NivelFinal con motivo (minimo de
    /// la politica). Ola 8B-2 (D22, N5): con OverrideRequiereSegundoUsuario exige cmd.CodigoAutorizacion (IMP-34, operacion
    /// urgencias.override_triaje) generado por OTRA persona, lo consume en la misma transaccion con ref = id del triaje nuevo y
    /// OverrideAutorizadoPorUsuarioId = quien genero el codigo (cmd.AutorizadoPorUsuarioId se ignora). Sin la regla, un paso
    /// como antes: el codigo, si viene, se ignora y no se consume. Reprograma la reevaluacion pendiente con la cadencia del NivelFinal (C7).
    /// </summary>
    Task<TriajeDto> OverrideAsync(OverrideTriajeCmd cmd, bool tienePermisoOverride, CancellationToken ct = default);

    /// <summary>
    /// Cierre de la Ola 8, 8G (D39 parcial): triaje abreviado por colores, solo con el codigo Desastre activo en la unidad
    /// del episodio y como primer triaje (mismos estados que el inicial). Nivel = el del color (Q-C-5 a); tiempo objetivo y
    /// cadencia = los del nivel mapeado en el protocolo, salvo negro (sin objetivo ni reevaluacion, Q-C-6 / Q-8G-2).
    /// Permiso urgencias.triaje. El triaje completo posterior es una reevaluacion normal.
    /// </summary>
    Task<TriajeDto> RegistrarAbreviadoAsync(RegistrarAbreviadoCmd cmd, bool tienePermisoTriaje, CancellationToken ct = default);

    /// <summary>8G: true si el episodio no tiene triaje y su unidad tiene un Desastre activo (el panel ofrece el abreviado).</summary>
    Task<bool> AbreviadoDisponibleAsync(Guid episodioId, CancellationToken ct = default);

    Task<IReadOnlyList<TriajeDto>> ListarPorEpisodioAsync(Guid episodioId, CancellationToken ct = default);
    /// <summary>Ultimo por Secuencia.</summary>
    Task<TriajeDto?> GetVigenteAsync(Guid episodioId, CancellationToken ct = default);

    /// <summary>Solo evalua (nivel en vivo en la UI). No persiste.</summary>
    Task<TriajeEvaluacion> PrevisualizarAsync(Guid protocoloVersionId, string respuestasJson, bool tienePermisoTriaje, CancellationToken ct = default);

    /// <summary>
    /// O1 (Ola 4B): nivel en vivo del tab Triaje con la politica de la sede de la UNIDAD del episodio (la misma que usa
    /// RegistrarAsync), asi lo previsualizado coincide con lo guardado.
    /// </summary>
    Task<TriajeEvaluacion> PrevisualizarAsync(Guid episodioId, Guid protocoloVersionId, string respuestasJson, bool tienePermisoTriaje,
        CancellationToken ct = default);

    /// <summary>Niveles de la version (select del override, M4), en el orden de la politica de la sede de la unidad del episodio.</summary>
    Task<IReadOnlyList<TriajeNivelDto>> NivelesAsync(Guid episodioId, Guid protocoloVersionId, CancellationToken ct = default);

    /// <summary>Protocolos activos que el triador puede usar para el episodio (C4): uno por poblacion resoluble en la sede de la unidad.</summary>
    Task<IReadOnlyList<ProtocoloTriajeVersionDto>> ProtocolosDisponiblesAsync(Guid episodioId, CancellationToken ct = default);

    Task<IReadOnlyList<SignoVitalDto>> ListarSignosAsync(Guid episodioId, CancellationToken ct = default);
    Task<SignoVitalDto> RegistrarSignoAsync(RegistrarSignoCmd cmd, bool tienePermisoTriaje, CancellationToken ct = default);
    Task AnularSignoAsync(Guid signoId, string motivo, bool tienePermisoTriaje, CancellationToken ct = default);
}

public sealed record RegistrarTriajeCmd(Guid EpisodioId, Guid ProtocoloVersionId, string RespuestasJson, Guid ProfesionalId, DateTimeOffset? OcurridoEn, TriajeTipo Tipo);

/// <summary>8G: triaje abreviado del Desastre (color obligatorio, nota opcional de maximo 500).</summary>
public sealed record RegistrarAbreviadoCmd(Guid EpisodioId, Guid ProtocoloVersionId, ColorAbreviado Color, string? Nota, Guid ProfesionalId,
    DateTimeOffset? OcurridoEn);

/// <summary>
/// Ola 8B-2 (N5): con OverrideRequiereSegundoUsuario el autorizante sale del codigo (su generador) y AutorizadoPorUsuarioId se
/// ignora; sin la regla se guarda tal cual (antes siempre null). CodigoAutorizacion: codigo de Autorizaciones (opcional al final).
/// </summary>
public sealed record OverrideTriajeCmd(Guid EpisodioId, int NivelFinal, string Motivo, Guid ProfesionalId, Guid? AutorizadoPorUsuarioId,
    string? CodigoAutorizacion = null);

/// <summary>Signo suelto (C11): valor &gt;= 0, unidad por tipo, TomadoEn no futuro ni anterior a la llegada.</summary>
public sealed record RegistrarSignoCmd(Guid EpisodioId, SignoVitalTipo Tipo, decimal Valor, DateTimeOffset? TomadoEn, Guid ProfesionalId);

public sealed record TriajeDto(Guid Id, Guid EpisodioId, Guid ProtocoloVersionId, string ProtocoloCodigo, int ProtocoloVersion, PoblacionTriaje Poblacion,
    int Secuencia, Guid? TriajePrevioId, TriajeTipo Tipo, string RespuestasJson,
    int NivelCalculado, IReadOnlyList<ReglaDisparada> ReglasDisparadas, int NivelFinal, string? NivelNombre, string? NivelColor,
    bool EsOverride, string? OverrideMotivo, Guid? OverrideAutorizadoPorUsuarioId,
    Guid ProfesionalId, string? ProfesionalNombre, DateTimeOffset OcurridoEn, int TiempoObjetivoMin, string? Circuito,
    IReadOnlyList<string> CodigosSugeridos);

public sealed record SignoVitalDto(Guid Id, Guid EpisodioId, Guid? TriajeId, SignoVitalTipo Tipo, decimal Valor, string Unidad, DateTimeOffset TomadoEn,
    SignoVitalFuente Fuente, Guid? ProfesionalId, string? ProfesionalNombre, bool Anulado, string? AnuladoMotivo);

public sealed record TriajeNivelDto(int Nivel, string? Nombre, string? Color, int TiempoObjetivoMin, int ReevaluacionCadaMin, string? Circuito);

/// <summary>
/// Resumen del nivel vigente para listas y cabeceras (doc 7: NivelColor, NivelNombre). 8G (V3): Abreviado = color del triaje
/// abreviado vigente (null si no lo es); el color manda en la UI, el nivel solo ordena la cola.
/// </summary>
public sealed record UrgenciasNivelDto(int NivelFinal, string? Nombre, string? Color, DateTimeOffset OcurridoEn, int TiempoObjetivoMin, bool EsOverride,
    ColorAbreviado? Abreviado = null);
