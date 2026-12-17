using Visal.Domain.Entities;

namespace Visal.Domain.Episodios;

/// <summary>
/// Maquina de estados y jerarquia de Location (Fase 8.1 doc 3 seccion 1). Puro y sin BD.
/// Los motivos obligatorios (Bloqueada, Mantenimiento, saltar limpieza) los exige el servicio.
/// </summary>
public static class LocationTransicionValidator
{
    /// <summary>Niveles que reciben pacientes (los unicos que aparecen en EpisodioUbicacion).</summary>
    public static bool EsOcupable(LocationNivel nivel) =>
        nivel is LocationNivel.Cama or LocationNivel.Box or LocationNivel.Quirofano
            or LocationNivel.Consultorio or LocationNivel.SalonProcedimiento;

    /// <summary>Estados con paciente (ocupacion o reserva) sobre el recurso.</summary>
    public static bool TienePaciente(LocationEstado estado) =>
        estado is LocationEstado.Ocupada or LocationEstado.Reservada or LocationEstado.Aislamiento;

    /// <summary>Devuelve null si la transicion es valida; mensaje en espanol si no.</summary>
    /// <param name="operacionSistema">
    /// Capa 9 (D25, D30): habilita Aislamiento a Ocupada (levantar el aislamiento) y Bloqueada a Limpieza (limpieza
    /// terminal de la cama hermana). Solo las ejecuta un servicio; con el valor por defecto la regla no cambia.
    /// </param>
    public static string? Validar(LocationNivel nivel, LocationEstado desde, LocationEstado hacia,
        bool tienePermisoBloquear, bool tienePermisoSaltarLimpieza, bool operacionSistema = false)
    {
        if (desde == hacia)
            return $"El recurso ya esta en estado {Nombre(hacia)}.";

        if (!EsOcupable(nivel))
        {
            if (hacia is not (LocationEstado.Disponible or LocationEstado.Bloqueada or LocationEstado.Mantenimiento)
                || desde is not (LocationEstado.Disponible or LocationEstado.Bloqueada or LocationEstado.Mantenimiento))
                return $"Un nodo de nivel {nivel} solo puede estar Disponible, Bloqueado o en Mantenimiento.";
            return tienePermisoBloquear ? null : SinPermisoBloquear;
        }

        if (operacionSistema && (desde, hacia) is (LocationEstado.Aislamiento, LocationEstado.Ocupada)
                or (LocationEstado.Bloqueada, LocationEstado.Limpieza))
            return null;

        // Bloqueo / mantenimiento: solo sin paciente.
        if (hacia is LocationEstado.Bloqueada or LocationEstado.Mantenimiento)
        {
            if (TienePaciente(desde))
                return "No se puede bloquear ni poner en mantenimiento un recurso con paciente o reserva.";
            return tienePermisoBloquear ? null : SinPermisoBloquear;
        }

        // Liberar desde bloqueo / mantenimiento.
        if (desde is LocationEstado.Bloqueada or LocationEstado.Mantenimiento)
        {
            if (hacia != LocationEstado.Disponible)
                return $"Un recurso {Nombre(desde)} solo puede volver a Disponible.";
            return tienePermisoBloquear ? null : SinPermisoBloquear;
        }

        switch (desde, hacia)
        {
            case (LocationEstado.Disponible, LocationEstado.Reservada):
            case (LocationEstado.Disponible, LocationEstado.Ocupada):
            case (LocationEstado.Reservada, LocationEstado.Ocupada):
            case (LocationEstado.Reservada, LocationEstado.Disponible): // cancelacion de la reserva
            case (LocationEstado.Ocupada, LocationEstado.Limpieza):
            case (LocationEstado.Ocupada, LocationEstado.Aislamiento):
            case (LocationEstado.Aislamiento, LocationEstado.Limpieza):
            case (LocationEstado.Limpieza, LocationEstado.Disponible):
                return null;
            case (LocationEstado.Ocupada, LocationEstado.Disponible):
                return tienePermisoSaltarLimpieza
                    ? null
                    : "Liberar un recurso sin pasar por limpieza requiere el permiso excepcional de saltar limpieza.";
        }

        return $"Un recurso no puede pasar de {Nombre(desde)} a {Nombre(hacia)}.";
    }

    /// <summary>Valida que un nodo de nivel <paramref name="nivelHijo"/> pueda colgar de uno de nivel <paramref name="nivelPadre"/> (null = raiz).</summary>
    public static string? ValidarJerarquia(LocationNivel? nivelPadre, LocationNivel nivelHijo)
    {
        var valido = nivelPadre switch
        {
            null => nivelHijo == LocationNivel.Sede,
            LocationNivel.Sede => nivelHijo == LocationNivel.Unidad,
            LocationNivel.Unidad => nivelHijo is LocationNivel.Habitacion or LocationNivel.Box
                or LocationNivel.Quirofano or LocationNivel.Consultorio
                or LocationNivel.SalonProcedimiento or LocationNivel.Cama,
            LocationNivel.Habitacion => nivelHijo == LocationNivel.Cama,
            _ => false,
        };
        if (valido) return null;

        return nivelPadre is null
            ? "En la raiz del arbol solo pueden ir sedes."
            : $"Un nodo de nivel {nivelHijo} no puede ir dentro de un nodo de nivel {nivelPadre}.";
    }

    public static string Nombre(LocationEstado estado) => estado switch
    {
        LocationEstado.Disponible => "Disponible",
        LocationEstado.Reservada => "Reservado",
        LocationEstado.Ocupada => "Ocupado",
        LocationEstado.Limpieza => "En limpieza",
        LocationEstado.Aislamiento => "En aislamiento",
        LocationEstado.Mantenimiento => "En mantenimiento",
        LocationEstado.Bloqueada => "Bloqueado",
        _ => estado.ToString(),
    };

    private const string SinPermisoBloquear = "Bloquear, poner en mantenimiento o liberar un recurso requiere el permiso de bloqueo de ubicaciones.";
}
