using Visal.Application.Common;
using Visal.Domain.Entities;

namespace Visal.Application.Urgencias;

/// <summary>
/// IMP-133 (Capa 9, D28): gancho DENTRO de la transaccion del egreso comun de urgencias, despues de validar y antes de
/// cerrar el episodio en la 8.1. Lo usa Hospitalizacion para cancelar la solicitud de cama de un paciente que muere, se
/// remite o se va mientras espera. No corre en el cierre por ingreso a cama. Si lanza, el egreso no se registra.
/// </summary>
public interface IUrgenciasCierreHook
{
    Task AntesDeCerrarAsync(IApplicationDbContext db, Guid episodioId, EpisodioTipoEgreso tipoEgreso, CancellationToken ct);
}
