using Visal.Domain.Common;

namespace Visal.Domain.Entities;

/// <summary>
/// Capa 9 doc 3 seccion 7 (D9, HOS-RN-04): egreso en tres hitos separados con fecha y responsable propios: alta medica
/// (clinico), salida fisica (cierra el Episodio y libera la cama) y cierre administrativo (puerta a facturacion). Uno
/// vigente por episodio; reabrir el episodio lo anula. Las reglas viven en
/// <c>Visal.Domain.Hospitalizacion.EgresoValidator</c>.
/// </summary>
public class EgresoHospitalario : TenantEntity
{
    public Guid EpisodioId { get; set; }
    public Episodio? Episodio { get; set; }

    // 1) Alta medica (orden de egreso).
    public DateTimeOffset? AltaMedicaEn { get; set; }
    public Guid? MedicoAltaProfesionalId { get; set; }
    /// <summary>Mismo enum de Episodio; se copia a Episodio al cerrar.</summary>
    public EpisodioTipoEgreso TipoEgreso { get; set; }
    /// <summary>Obligatorio en Traslado y Remision.</summary>
    public string? DestinoEgreso { get; set; }
    public string? DiagnosticoEgresoCodigo { get; set; }
    public string? DiagnosticoEgresoNombre { get; set; }
    /// <summary>[{"codigo","nombre"}].</summary>
    public string? DiagnosticosRelacionadosJson { get; set; }
    /// <summary>Valor de policy.CondicionesEgresoJson.</summary>
    public string? CondicionEgreso { get; set; }

    // Fallecimiento. El certificado DANE es un documento externo adjunto.
    public string? CausaMuerteCodigo { get; set; }
    public string? CausaMuerteNombre { get; set; }
    public Guid? MedicoCertificanteProfesionalId { get; set; }
    public string? CertificadoDefuncionNumero { get; set; }
    public bool RequiereMedicinaLegal { get; set; }

    /// <summary>Hora real del fallecimiento (D40); el registro tardio exige <see cref="RegistroTardioMotivo"/>.</summary>
    public DateTimeOffset? FallecidoEn { get; set; }

    /// <summary>Alta voluntaria: HistoriaClinicaDocumento CONSENTIMIENTO firmado.</summary>
    public Guid? AltaVoluntariaDocumentoId { get; set; }
    /// <summary>Un adulto con capacidad firma por si mismo (D35).</summary>
    public AltaVoluntariaFirmante? AltaVoluntariaFirmante { get; set; }
    /// <summary>Obligatorio en alta voluntaria, con el medico que la valoro (D35, D36).</summary>
    public CapacidadDecidir? CapacidadDecidir { get; set; }
    public Guid? CapacidadValoradaPorProfesionalId { get; set; }
    public DateTimeOffset? CapacidadValoradaEn { get; set; }
    /// <summary>Documento de la historia que soporta la incapacidad cuando firma el representante de un adulto.</summary>
    public Guid? IncapacidadDocumentoId { get; set; }
    /// <summary>Los representantes discrepan: se registra y se avisa a Trabajo Social y Direccion Medica.</summary>
    public bool RepresentantesEnDesacuerdo { get; set; }
    // Salud mental sin capacidad: la salida voluntaria se bloquea con este aval (D36).
    public Guid? AvalDireccionPorUsuarioId { get; set; }
    public DateTimeOffset? AvalDireccionEn { get; set; }
    public string? AvalDireccionNota { get; set; }

    // Menor de edad (D29): acudiente identificado o codigo de segunda persona con el consentimiento firmado.
    public string? AcudienteNombre { get; set; }
    public string? AcudienteDocumento { get; set; }
    public string? AcudienteParentesco { get; set; }
    /// <summary>Token de Autorizaciones consumido (IMP-34). Nunca se copia el codigo.</summary>
    public Guid? AutorizacionMenorId { get; set; }
    public Guid? AutorizacionMenorDocumentoId { get; set; }

    // 2) Documentacion y continuidad.
    /// <summary>HistoriaClinicaDocumento Tipo = "EPICRISIS" cerrado (D8).</summary>
    public Guid? EpicrisisDocumentoId { get; set; }
    /// <summary>Confirmacion manual hasta la Capa 14 (D17).</summary>
    public bool ConciliacionMedicamentosConfirmada { get; set; }
    public string? ConciliacionMedicamentosNota { get; set; }
    public Guid? ConciliacionReferenciaId { get; set; }
    public string? CitasControlJson { get; set; }
    public string? DocumentosEntregadosJson { get; set; }
    /// <summary>Version de la que se congelo el checklist al registrar el alta.</summary>
    public Guid? ChecklistVersionId { get; set; }
    public EgresoChecklistVersion? ChecklistVersion { get; set; }
    public string? ChecklistJson { get; set; }
    /// <summary>Calculado al validar la salida; cache para Altas previstas.</summary>
    public bool ChecklistCompleto { get; set; }
    public bool EducacionPacienteRegistrada { get; set; }
    public bool DispositivosRetirados { get; set; }
    /// <summary>Lo que queda abierto: resultados, remisiones, epicrisis de un fallecimiento o una fuga.</summary>
    public string? PendientesJson { get; set; }

    // 3) Salida fisica (= Episodio.Finished; libera la cama a Limpieza).
    /// <summary>Hora real de la salida (D39).</summary>
    public DateTimeOffset? SalidaFisicaEn { get; set; }
    /// <summary>Solo si se registro tarde.</summary>
    public DateTimeOffset? SalidaRegistradaEn { get; set; }
    /// <summary>Motivo del registro tardio de la salida o del fallecimiento.</summary>
    public string? RegistroTardioMotivo { get; set; }
    public Guid? SalidaRegistradaPorUsuarioId { get; set; }
    public string? MedioSalida { get; set; }
    /// <summary>Motivo obligatorio en fuga y abandono.</summary>
    public string? SalidaNota { get; set; }
    /// <summary>Solo con ubicaciones.saltar_limpieza y motivo (auditado).</summary>
    public bool SaltoLimpieza { get; set; }
    public string? SaltoLimpiezaMotivo { get; set; }

    // 4) Cierre administrativo (puerta a la Capa 17). No cambia el Episodio.
    public DateTimeOffset? CierreAdministrativoEn { get; set; }
    public Guid? CierreAdministrativoPorUsuarioId { get; set; }
    public string? CierreAdministrativoNota { get; set; }

    public bool Anulado { get; set; }
    public string? AnuladoMotivo { get; set; }
}

public enum CapacidadDecidir { Conservada = 0, NoConservada = 1 }
public enum AltaVoluntariaFirmante { Paciente = 0, Representante = 1 }
