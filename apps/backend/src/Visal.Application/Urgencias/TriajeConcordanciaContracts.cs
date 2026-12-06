namespace Visal.Application.Urgencias;

/// <summary>
/// Capa 8 Ola 8E (U12, L10, R1-R5): concordancia entre observadores del triaje. Calidad toma al azar triajes Inicial de
/// episodios terminados (sin casos sensibles) y un evaluador asigna su nivel SIN ver el original. Todos los metodos piden
/// urgencias.kappa (explicito, fail-closed). Nada de lo que devuelve antes de registrar trae nivel, paciente ni episodio.
/// </summary>
public interface ITriajeConcordanciaService
{
    /// <summary>
    /// Muestra aleatoria de la unidad (+ Observacion de su sede) entre los episodios llegados en el rango (dias de Colombia,
    /// maximo 93). Cantidad 1..50 (por defecto 10). Excluye casos sensibles y triajes ya muestreados.
    /// </summary>
    Task<MuestraGeneradaDto> GenerarMuestraAsync(Guid unidadLocationId, DateOnly desde, DateOnly hasta, int cantidad, bool tienePermisoKappa,
        CancellationToken ct = default);

    /// <summary>Pendientes de la unidad (sin episodio, paciente ni nivel) y fecha de la ultima muestra.</summary>
    Task<ConcordanciaPanelDto> PanelAsync(Guid unidadLocationId, bool tienePermisoKappa, CancellationToken ct = default);

    /// <summary>
    /// R3: solo el formato y las respuestas del triaje, recortadas por lista blanca a los campos del formato. Deja la lectura
    /// en la Capa 20 (finalidad Auditoria); el paciente se resuelve aqui y nunca se devuelve.
    /// </summary>
    Task<MuestraCiegaDto> ParaEvaluarAsync(Guid muestraId, bool tienePermisoKappa, CancellationToken ct = default);

    /// <summary>
    /// R4: registra el nivel ciego (1..5) una sola vez; rechaza al profesional del triaje original. Solo despues devuelve el
    /// nivel original.
    /// </summary>
    Task<MuestraResultadoDto> RegistrarAsync(Guid muestraId, int nivelCiego, bool tienePermisoKappa, CancellationToken ct = default);

    /// <summary>Q-8E-8: borra una muestra PENDIENTE con motivo obligatorio y auditoria. Una evaluada no se descarta.</summary>
    Task DescartarAsync(Guid muestraId, string motivo, bool tienePermisoKappa, CancellationToken ct = default);
}

public sealed record MuestraGeneradaDto(int Pedidas, int Creadas, int Disponibles);

public sealed record MuestraPendienteDto(Guid Id, int Orden, DateTimeOffset MuestreadaEn);

public sealed record ConcordanciaPanelDto(IReadOnlyList<MuestraPendienteDto> Pendientes, DateTimeOffset? UltimaMuestra, int Evaluadas);

/// <summary>R3: sin ninguna propiedad de nivel, profesional, fecha del triaje, secuencia, episodio ni paciente.</summary>
public sealed record MuestraCiegaDto(Guid Id, string SchemaJson, string RespuestasJson);

/// <summary>Q-8E-5: se muestra solo DESPUES de registrar el nivel ciego.</summary>
public sealed record MuestraResultadoDto(int NivelCiego, int NivelOriginal, int Diferencia);

/// <summary>Resultado del kappa ponderado lineal (R5). Kappa null con Nota "sin datos" (n 0) o "indeterminado" (Pe = 1).</summary>
public sealed record KappaResultado(decimal? Kappa, int N, int FueraDeEscala, IReadOnlyList<IReadOnlyList<int>> Matriz, string? Nota);
