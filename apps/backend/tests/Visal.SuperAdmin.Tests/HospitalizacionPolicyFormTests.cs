using Visal.Application.Hospitalizacion;
using Visal.Domain.Entities;
using Visal.Infrastructure.Persistence.Etl;
using Visal.SuperAdmin.Components.Hospitalizacion;

namespace Visal.SuperAdmin.Tests;

/// <summary>Capa 9 Ola 2: el borrador de /config/hospitalizacion no cambia lo que nadie toco y traduce las filas a JSON.</summary>
public class HospitalizacionPolicyFormTests
{
    [Fact]
    public void Abrir_y_guardar_sin_tocar_nada_no_cambia_la_politica()
    {
        var dto = HospitalizacionPolicyDto.Defaults() with { KpiUmbralesJson = SeedHospitalizacion.KpiUmbrales };
        var (armado, error) = new HospitalizacionPolicyForm(dto).Armar(null);
        Assert.Null(error);
        Assert.True(HospitalizacionPolicyDto.MismosValores(dto, armado));
    }

    [Fact]
    public void Las_filas_editadas_llegan_al_dto()
    {
        var sede = Guid.NewGuid();
        var f = new HospitalizacionPolicyForm(HospitalizacionPolicyDto.Defaults()) { Condiciones = "Mejorado\n\n Fallecido " };
        f.Turnos.RemoveAt(2);
        f.Turnos[0].Inicio = new TimeOnly(6, 30);
        f.Limpieza[TareaLimpiezaTipo.Terminal].Add(new ItemFila { Clave = "ropa ", Etiqueta = "Cambio de ropa", Obligatorio = true });
        f.Interconsultas[InterconsultaPrioridad.Urgente] = 2;
        f.Kpis.Single(k => k.Kpi.Clave == "limpiezaP75Min").Objetivo = "60";
        f.Kpis.Single(k => k.Kpi.Clave == "limpiezaP75Min").Alerta = "120";

        var (dto, error) = f.Armar(sede);

        Assert.Null(error);
        Assert.Equal(sede, dto.SucursalId);
        Assert.Equal("""[{"nombre":"Manana","inicio":"06:30"},{"nombre":"Tarde","inicio":"13:00"}]""", dto.TurnosJson);
        Assert.Equal("""{"Terminal":[{"clave":"ropa","etiqueta":"Cambio de ropa","obligatorio":true}]}""", dto.LimpiezaChecklistJson);
        Assert.Equal("""["Mejorado","Fallecido"]""", dto.CondicionesEgresoJson);
        Assert.Contains("\"Urgente\":2", dto.InterconsultaObjetivoHorasJson);
        Assert.Equal("""{"limpiezaP75Min":{"objetivo":60,"alerta":120}}""", dto.KpiUmbralesJson);

        f.Kpis[0].Objetivo = "mucho";
        Assert.NotNull(f.Armar(sede).Error);
    }
}
