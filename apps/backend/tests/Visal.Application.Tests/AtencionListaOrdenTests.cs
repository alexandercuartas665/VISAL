using Visal.Application.Tenancy;
using Xunit;

namespace Visal.Application.Tests;

/// <summary>IMP-105: en Atencion, por defecto primero el paciente y luego el numero de sesion 1, 2, 3...</summary>
public sealed class AtencionListaOrdenTests
{
    private static readonly Guid PacA = Guid.NewGuid();
    private static readonly Guid PacB = Guid.NewGuid();
    private static readonly Guid TerapiaA = Guid.NewGuid();
    private static readonly Guid ValoracionA = Guid.NewGuid();
    private static readonly Guid TerapiaB = Guid.NewGuid();

    private static MiServicioAsignadoDto Fila(Guid pac, string paciente, Guid asig, string servicio, int sesion, int diasAtras) =>
        new(Guid.NewGuid(), asig, 1, 1, "Terapia", servicio, "", "",
            DateOnly.FromDateTime(DateTime.Today).AddDays(-diasAtras), 0,
            "CC", "1", paciente, pac, false, null, NumeroSesionMostrar: sesion, TotalSesionesAsignacion: 3);

    [Fact]
    public void Ordena_por_paciente_y_luego_numero_de_sesion()
    {
        var filas = new[]
        {
            Fila(PacB, "Beatriz", TerapiaB, "Terapia fisica", 2, 1),
            Fila(PacA, "Ana", TerapiaA, "Terapia fisica", 3, 0),
            Fila(PacA, "Ana", ValoracionA, "Consulta", 2, 5),
            Fila(PacA, "Ana", TerapiaA, "Terapia fisica", 1, 9),
            Fila(PacB, "Beatriz", TerapiaB, "Terapia fisica", 1, 2),
            Fila(PacA, "Ana", TerapiaA, "Terapia fisica", 2, 4),
        };

        var orden = AtencionListaOrden.OrdenarPorSesion(filas)
            .Select(f => $"{f.NombrePaciente}|{f.NombreServicio}|{f.NumeroSesionMostrar}")
            .ToList();

        Assert.Equal(
        [
            "Ana|Terapia fisica|1",
            "Ana|Consulta|2",
            "Ana|Terapia fisica|2",
            "Ana|Terapia fisica|3",
            "Beatriz|Terapia fisica|1",
            "Beatriz|Terapia fisica|2",
        ], orden);
    }
}
