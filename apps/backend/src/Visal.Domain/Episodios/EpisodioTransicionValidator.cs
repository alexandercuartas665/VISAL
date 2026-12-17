using Visal.Domain.Entities;

namespace Visal.Domain.Episodios;

/// <summary>
/// Maquina de estados del Episodio por tipo (Fase 8.1 doc 3 seccion 2). Puro y sin BD.
/// Los permisos (episodios.anular, episodios.reabrir) y los motivos los exige el servicio;
/// aqui solo se decide si la transicion existe para el tipo.
/// </summary>
/// <remarks>
/// Urgencias incluye ademas Arrived -> InProgress (critico atendido sin triaje previo) y
/// Arrived -> Finished (fallecido al llegar), por la decision D46 de la Capa 8 (usuario 2026-11-21),
/// confirmada para la Fase 8.1 por el usuario el 2026-12-03.
/// Hospitalizacion incluye Arrived -> Finished (el paciente fallece, se fuga o abandona antes de que enfermeria lo
/// reciba): decision 4 del plan de la Capa 9. ValidarEgreso limita las causas y el servicio exige el motivo.
/// Hospitalizacion Arrived -> Cancelled es el ingreso hecho por error que se anula antes de recibir (IMP-135, usuario
/// 2026-12-17). Lo usa solo IHospitalizacionEstanciaService.AnularIngresoAsync, que ademas cierra la solicitud.
/// Finished -> InProgress es la reapertura (ADT A13): valida aqui, el servicio exige permiso y motivo.
/// </remarks>
public static class EpisodioTransicionValidator
{
    private static readonly IReadOnlyDictionary<EpisodioTipo, (EpisodioEstado Desde, EpisodioEstado Hacia)[]> Tabla =
        new Dictionary<EpisodioTipo, (EpisodioEstado, EpisodioEstado)[]>
        {
            [EpisodioTipo.Urgencias] =
            [
                (EpisodioEstado.Planned, EpisodioEstado.Arrived),
                (EpisodioEstado.Planned, EpisodioEstado.Cancelled),
                (EpisodioEstado.Arrived, EpisodioEstado.Triaged),
                (EpisodioEstado.Arrived, EpisodioEstado.Cancelled),
                (EpisodioEstado.Arrived, EpisodioEstado.InProgress),
                (EpisodioEstado.Arrived, EpisodioEstado.Finished),
                (EpisodioEstado.Triaged, EpisodioEstado.InProgress),
                (EpisodioEstado.Triaged, EpisodioEstado.Finished),
                (EpisodioEstado.InProgress, EpisodioEstado.Finished),
            ],
            [EpisodioTipo.Hospitalizacion] =
            [
                (EpisodioEstado.Planned, EpisodioEstado.Arrived),
                (EpisodioEstado.Planned, EpisodioEstado.Cancelled),
                (EpisodioEstado.Arrived, EpisodioEstado.InProgress),
                (EpisodioEstado.Arrived, EpisodioEstado.Finished),
                (EpisodioEstado.Arrived, EpisodioEstado.Cancelled),
                (EpisodioEstado.InProgress, EpisodioEstado.OnLeave),
                (EpisodioEstado.OnLeave, EpisodioEstado.InProgress),
                (EpisodioEstado.InProgress, EpisodioEstado.Finished),
                (EpisodioEstado.OnLeave, EpisodioEstado.Finished),
            ],
            [EpisodioTipo.Uci] = Intramural(),
            [EpisodioTipo.Quirofano] = Intramural(),
            [EpisodioTipo.Observacion] = Intramural(),
            [EpisodioTipo.ConsultaExterna] = Intramural(),
            [EpisodioTipo.Domiciliario] =
            [
                (EpisodioEstado.Planned, EpisodioEstado.InProgress),
                (EpisodioEstado.InProgress, EpisodioEstado.Finished),
                (EpisodioEstado.Planned, EpisodioEstado.Cancelled),
            ],
        };

    private static (EpisodioEstado, EpisodioEstado)[] Intramural() =>
    [
        (EpisodioEstado.Planned, EpisodioEstado.Arrived),
        (EpisodioEstado.Planned, EpisodioEstado.Cancelled),
        (EpisodioEstado.Arrived, EpisodioEstado.InProgress),
        (EpisodioEstado.Arrived, EpisodioEstado.Cancelled),
        (EpisodioEstado.InProgress, EpisodioEstado.Finished),
    ];

    /// <summary>Devuelve null si la transicion es valida; mensaje en espanol si no.</summary>
    public static string? Validar(EpisodioTipo tipo, EpisodioEstado desde, EpisodioEstado hacia)
    {
        if (desde == hacia)
            return $"El episodio ya esta en estado {Nombre(hacia)}.";

        if (desde == EpisodioEstado.Finished && hacia == EpisodioEstado.InProgress)
            return null; // reapertura (permiso episodios.reabrir + motivo en el servicio)

        if (EsTerminal(desde))
            return $"El episodio esta {Nombre(desde)} y no admite cambios de estado.";

        if (hacia == EpisodioEstado.EnteredInError)
            return null; // cualquier no terminal (permiso episodios.anular + motivo en el servicio)

        if (!Tabla.TryGetValue(tipo, out var transiciones))
            return $"Tipo de episodio no soportado: {tipo}.";

        foreach (var (d, h) in transiciones)
            if (d == desde && h == hacia)
                return null;

        return $"Un episodio de {NombreTipo(tipo)} no puede pasar de {Nombre(desde)} a {Nombre(hacia)}.";
    }

    public static bool EsTerminal(EpisodioEstado estado) =>
        estado is EpisodioEstado.Finished or EpisodioEstado.Cancelled or EpisodioEstado.EnteredInError;

    /// <summary>Estados a los que se puede ir desde <paramref name="desde"/> (incluye anulacion y reapertura).</summary>
    public static IReadOnlyList<EpisodioEstado> SiguientesPermitidos(EpisodioTipo tipo, EpisodioEstado desde) =>
        Enum.GetValues<EpisodioEstado>().Where(h => Validar(tipo, desde, h) is null).ToList();

    /// <summary>
    /// Reglas de datos para pasar a Finished (doc 3 seccion 2 + D46 Capa 8): exige TipoEgreso y,
    /// para Traslado/Remision, DestinoEgreso. Algunas transiciones solo admiten ciertos egresos:
    /// Urgencias Triaged -> Finished solo Abandono; Urgencias Arrived -> Finished solo Fallecimiento;
    /// Hospitalizacion OnLeave -> Finished solo Fuga o Abandono; Hospitalizacion Arrived -> Finished solo
    /// Fallecimiento, Fuga o Abandono. Devuelve null si es valido.
    /// </summary>
    public static string? ValidarEgreso(EpisodioTipo tipo, EpisodioEstado desde, EpisodioTipoEgreso? tipoEgreso, string? destinoEgreso)
    {
        if (tipoEgreso is null)
            return "Para cerrar el episodio indica el tipo de egreso.";

        if (tipoEgreso is EpisodioTipoEgreso.Traslado or EpisodioTipoEgreso.Remision
            && string.IsNullOrWhiteSpace(destinoEgreso))
            return "Para un traslado o una remision indica la institucion o el destino.";

        // Cierre de la Ola 8 (C1, D21): el egreso a hospitalizacion (ingreso a cama) solo existe para urgencias.
        if (tipoEgreso == EpisodioTipoEgreso.Hospitalizacion && tipo != EpisodioTipo.Urgencias)
            return "El egreso a hospitalizacion (ingreso a cama) solo aplica a un episodio de urgencias.";

        if (tipo == EpisodioTipo.Urgencias && desde == EpisodioEstado.Triaged
            && tipoEgreso != EpisodioTipoEgreso.Abandono)
            return "Un paciente de urgencias que no ha entrado a atencion solo puede cerrarse por abandono.";

        if (tipo == EpisodioTipo.Urgencias && desde == EpisodioEstado.Arrived
            && tipoEgreso != EpisodioTipoEgreso.Fallecimiento)
            return "Un paciente de urgencias recien llegado solo puede cerrarse por fallecimiento al llegar.";

        if (tipo == EpisodioTipo.Hospitalizacion && desde == EpisodioEstado.OnLeave
            && tipoEgreso is not (EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono))
            return "Un paciente en permiso de salida que no retorna solo puede cerrarse por fuga o abandono.";

        if (tipo == EpisodioTipo.Hospitalizacion && desde == EpisodioEstado.Arrived
            && tipoEgreso is not (EpisodioTipoEgreso.Fallecimiento or EpisodioTipoEgreso.Fuga or EpisodioTipoEgreso.Abandono))
            return "Un paciente que enfermeria aun no ha recibido solo puede cerrarse por fallecimiento, fuga o abandono.";

        return null;
    }

    public static string Nombre(EpisodioEstado estado) => estado switch
    {
        EpisodioEstado.Planned => "Planeado",
        EpisodioEstado.Arrived => "Llego",
        EpisodioEstado.Triaged => "Triado",
        EpisodioEstado.InProgress => "En atencion",
        EpisodioEstado.OnLeave => "En permiso",
        EpisodioEstado.Finished => "Cerrado",
        EpisodioEstado.Cancelled => "Cancelado",
        EpisodioEstado.EnteredInError => "Anulado",
        _ => estado.ToString(),
    };

    public static string NombreTipo(EpisodioTipo tipo) => tipo switch
    {
        EpisodioTipo.Domiciliario => "atencion domiciliaria",
        EpisodioTipo.ConsultaExterna => "consulta externa",
        EpisodioTipo.Urgencias => "urgencias",
        EpisodioTipo.Hospitalizacion => "hospitalizacion",
        EpisodioTipo.Uci => "UCI",
        EpisodioTipo.Quirofano => "cirugia",
        EpisodioTipo.Observacion => "observacion",
        _ => tipo.ToString(),
    };
}
