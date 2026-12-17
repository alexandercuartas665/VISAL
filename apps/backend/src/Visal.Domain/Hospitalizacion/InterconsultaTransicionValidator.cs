using System.Text.Json;
using Visal.Domain.Entities;

namespace Visal.Domain.Hospitalizacion;

/// <summary>Ciclo de una interconsulta (Capa 9 doc 3 seccion 4). Puro.</summary>
public static class InterconsultaTransicionValidator
{
    /// <summary>null si es valida; mensaje en espanol si no.</summary>
    public static string? Validar(InterconsultaEstado desde, InterconsultaEstado hacia) => (desde, hacia) switch
    {
        (InterconsultaEstado.Solicitada, InterconsultaEstado.Aceptada or InterconsultaEstado.Rechazada or InterconsultaEstado.Cancelada) => null,
        (InterconsultaEstado.Aceptada, InterconsultaEstado.Respondida or InterconsultaEstado.Cancelada) => null,
        (InterconsultaEstado.Respondida, InterconsultaEstado.Cerrada) => null,
        (InterconsultaEstado.Solicitada, InterconsultaEstado.Respondida) => "Acepta la interconsulta antes de responderla.",
        _ => $"La interconsulta esta {Nombre(desde)} y no puede pasar a {Nombre(hacia)}.",
    };

    /// <summary>Todavia espera una respuesta: es la que puede vencer.</summary>
    public static bool EsperaRespuesta(InterconsultaEstado estado) => estado is InterconsultaEstado.Solicitada or InterconsultaEstado.Aceptada;

    /// <summary>Horas para responder segun <c>HospitalizacionPolicy.InterconsultaObjetivoHorasJson</c>.</summary>
    public static double Horas(string objetivosJson, InterconsultaPrioridad prioridad)
    {
        using var doc = JsonDocument.Parse(objetivosJson);
        return doc.RootElement.GetProperty(prioridad.ToString()).GetDouble();
    }

    public static string Nombre(InterconsultaEstado estado) => estado switch
    {
        InterconsultaEstado.Solicitada => "solicitada",
        InterconsultaEstado.Aceptada => "aceptada",
        InterconsultaEstado.Respondida => "respondida",
        InterconsultaEstado.Cerrada => "cerrada",
        InterconsultaEstado.Rechazada => "rechazada",
        InterconsultaEstado.Cancelada => "cancelada",
        _ => estado.ToString(),
    };
}
